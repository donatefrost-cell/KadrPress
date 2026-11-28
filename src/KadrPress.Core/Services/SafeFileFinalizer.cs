using System.Runtime.InteropServices;
using KadrPress.Core.Models;

namespace KadrPress.Core.Services;

public enum FinalizeStatus
{
    Success,
    LargerThanOriginalWarning,
    ValidationFailed
}

public sealed record FinalizeResult(
    FinalizeStatus Status,
    string FinalPath,
    long OriginalBytes,
    long OutputBytes,
    bool WasReplaced,
    string? Message);

public sealed class SafeFileFinalizer
{
    private readonly FfprobeService _ffprobe;
    private readonly Action<string> _sendToRecycleBin;

    public SafeFileFinalizer(FfprobeService ffprobe, Action<string>? sendToRecycleBin = null)
    {
        _ffprobe = ffprobe;
        _sendToRecycleBin = sendToRecycleBin ?? SendToWindowsRecycleBin;
    }

    public static string GetNonCollidingCopyPath(string desiredPath)
    {
        if (!File.Exists(desiredPath))
            return desiredPath;

        var dir = Path.GetDirectoryName(desiredPath) ?? "";
        var stem = Path.GetFileNameWithoutExtension(desiredPath);
        var ext = Path.GetExtension(desiredPath);

        for (int i = 2; i < 10_000; i++)
        {
            var candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate))
                return candidate;
        }

        return Path.Combine(dir, $"{stem}_{Guid.NewGuid():N}"[..24] + ext);
    }

    public async Task<FinalizeResult> FinalizeAsync(
        string originalPath,
        string tempOutputPath,
        string desiredFinalPath,
        CompressionSettings settings,
        string ffprobePath,
        bool forceReplaceIfLarger = false,
        CancellationToken ct = default)
    {
        var origBytes = File.Exists(originalPath) ? new FileInfo(originalPath).Length : 0L;

        var (isValid, err) = await _ffprobe.VerifyEncodedFileAsync(ffprobePath, tempOutputPath, ct);
        if (!isValid)
        {
            TryDeleteFile(tempOutputPath);
            return new FinalizeResult(
                FinalizeStatus.ValidationFailed,
                "",
                origBytes,
                0,
                false,
                err ?? "Проверка выходного файла не пройдена.");
        }

        var outBytes = new FileInfo(tempOutputPath).Length;

        if (settings.OutputAction == OutputAction.SaveCopy)
        {
            var dir = Path.GetDirectoryName(desiredFinalPath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

            var copyPath = GetNonCollidingCopyPath(desiredFinalPath);
            File.Move(tempOutputPath, copyPath);

            return new FinalizeResult(
                FinalizeStatus.Success,
                copyPath,
                origBytes,
                outBytes,
                WasReplaced: false,
                Message: "Сжатая копия сохранена.");
        }

        // ReplaceOriginal mode
        if (origBytes > 0 && outBytes >= origBytes && !forceReplaceIfLarger)
        {
            // Keep the compressed result safely as a copy instead of throwing away user's encode or overwriting with a larger file
            var ext = Path.GetExtension(tempOutputPath);
            var safeCopyCandidate = Path.Combine(
                Path.GetDirectoryName(originalPath) ?? "",
                $"{Path.GetFileNameWithoutExtension(originalPath)}_compressed{ext}");
            var safeCopyPath = GetNonCollidingCopyPath(safeCopyCandidate);
            File.Move(tempOutputPath, safeCopyPath);

            return new FinalizeResult(
                FinalizeStatus.LargerThanOriginalWarning,
                safeCopyPath,
                origBytes,
                outBytes,
                WasReplaced: false,
                Message: "Сжатый файл получился больше оригинала. Оригинал сохранён нетронутым, результат записан как копия.");
        }

        return MoveIntoOriginalSlot(originalPath, tempOutputPath, desiredFinalPath, origBytes, outBytes, settings.RecycleOriginalOnReplace);
    }

    public FinalizeResult ReplaceOriginalWithExistingCopy(
        string originalPath,
        string compressedCopyPath,
        bool recycleOriginal)
    {
        if (!File.Exists(compressedCopyPath))
            throw new FileNotFoundException("Сжатый файл не найден.", compressedCopyPath);

        var origBytes = File.Exists(originalPath) ? new FileInfo(originalPath).Length : 0L;
        var outBytes = new FileInfo(compressedCopyPath).Length;
        var origDir = Path.GetDirectoryName(originalPath) ?? "";
        var origStem = Path.GetFileNameWithoutExtension(originalPath);
        var newExt = Path.GetExtension(compressedCopyPath);
        var targetSlot = Path.Combine(origDir, $"{origStem}{newExt}");

        return MoveIntoOriginalSlot(originalPath, compressedCopyPath, targetSlot, origBytes, outBytes, recycleOriginal);
    }

    private FinalizeResult MoveIntoOriginalSlot(
        string originalPath,
        string sourceCompressedPath,
        string targetSlotPath,
        long origBytes,
        long outBytes,
        bool recycleOriginal)
    {
        if (File.Exists(originalPath))
        {
            if (recycleOriginal)
                _sendToRecycleBin(originalPath);
            else
                File.Delete(originalPath);
        }

        // If container extension changed (e.g. .mov -> .mp4) and targetSlotPath already belongs to a separate file, avoid silent overwrite
        var finalPath = File.Exists(targetSlotPath)
            ? GetNonCollidingCopyPath(targetSlotPath)
            : targetSlotPath;

        File.Move(sourceCompressedPath, finalPath);

        return new FinalizeResult(
            FinalizeStatus.Success,
            finalPath,
            origBytes,
            outBytes,
            WasReplaced: true,
            Message: recycleOriginal
                ? "Оригинал перемещён в Корзину и заменён сжатым файлом."
                : "Оригинал заменён сжатым файлом.");
    }

    public static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Ignore cleanup errors
        }
    }

    private static void SendToWindowsRecycleBin(string path)
    {
        var shf = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = path + '\0' + '\0',
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI
        };

        int result = SHFileOperation(ref shf);
        if (result != 0 || shf.fAnyOperationsAborted)
        {
            throw new IOException($"Не удалось отправить файл в Корзину Windows (код 0x{result:X}).");
        }
    }

    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);
}
