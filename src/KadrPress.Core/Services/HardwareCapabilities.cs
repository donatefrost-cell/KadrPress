using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace KadrPress.Core.Services;

public sealed class HardwareCapabilities
{
    public bool HasH264Nvenc { get; init; }
    public bool HasHevcNvenc { get; init; }
    public bool HasAv1Nvenc { get; init; }
    public bool HasH264Qsv { get; init; }
    public bool HasHevcQsv { get; init; }
    public bool HasAv1Qsv { get; init; }
    public bool HasH264Amf { get; init; }
    public bool HasHevcAmf { get; init; }
    public bool HasAv1Amf { get; init; }
    public string GpuDisplayName { get; init; } = "CPU";
    public string FfmpegVersion { get; init; } = "";

    public bool HasAnyNvenc => HasH264Nvenc || HasHevcNvenc || HasAv1Nvenc;
    public bool HasAnyGpu => HasAnyNvenc || HasH264Qsv || HasHevcQsv || HasAv1Qsv || HasH264Amf || HasHevcAmf || HasAv1Amf;

    private sealed class HardwareCacheEntry
    {
        public string FfmpegPath { get; set; } = "";
        public long FfmpegLastWriteUtcTicks { get; set; }
        public string GpuDisplayName { get; set; } = "";
        public HardwareCapabilities Capabilities { get; set; } = new();
    }

    public static HardwareCapabilities ParseEncodersOutput(string encodersText, string gpuDisplayName = "GPU", string ffmpegVersion = "")
    {
        bool Has(string name) => encodersText.Contains(name, StringComparison.OrdinalIgnoreCase);
        return new HardwareCapabilities
        {
            HasH264Nvenc = Has("h264_nvenc"),
            HasHevcNvenc = Has("hevc_nvenc"),
            HasAv1Nvenc = Has("av1_nvenc"),
            HasH264Qsv = Has("h264_qsv"),
            HasHevcQsv = Has("hevc_qsv"),
            HasAv1Qsv = Has("av1_qsv"),
            HasH264Amf = Has("h264_amf"),
            HasHevcAmf = Has("hevc_amf"),
            HasAv1Amf = Has("av1_amf"),
            GpuDisplayName = string.IsNullOrWhiteSpace(gpuDisplayName) ? "CPU" : gpuDisplayName,
            FfmpegVersion = ffmpegVersion
        };
    }

    public static async Task<HardwareCapabilities> DetectAsync(
        string ffmpegPath,
        string? cacheDirectory = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ffmpegPath) || !File.Exists(ffmpegPath))
            return new HardwareCapabilities { GpuDisplayName = "FFmpeg не найден" };

        var gpuName = DetectGpuNameFast();
        long mtimeTicks = 0;
        try { mtimeTicks = File.GetLastWriteTimeUtc(ffmpegPath).Ticks; } catch { }

        var cachePath = GetCacheFilePath(cacheDirectory);
        var cached = TryLoadCache(cachePath, ffmpegPath, mtimeTicks, gpuName);
        if (cached != null)
            return cached;

        var encodersTask = RunQuickOutputAsync(ffmpegPath, "-hide_banner -encoders", ct);
        var versionTask = RunQuickOutputAsync(ffmpegPath, "-version", ct);
        await Task.WhenAll(encodersTask, versionTask);

        var encodersOutput = encodersTask.Result;
        var versionOutput = versionTask.Result;
        var firstLine = versionOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";

        var hasNvidia = gpuName.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase);
        var caps = ParseEncodersOutput(encodersOutput, gpuName, firstLine);

        if (!hasNvidia)
        {
            caps = new HardwareCapabilities
            {
                HasH264Nvenc = false,
                HasHevcNvenc = false,
                HasAv1Nvenc = false,
                HasH264Qsv = caps.HasH264Qsv,
                HasHevcQsv = caps.HasHevcQsv,
                HasAv1Qsv = caps.HasAv1Qsv,
                HasH264Amf = caps.HasH264Amf,
                HasHevcAmf = caps.HasHevcAmf,
                HasAv1Amf = caps.HasAv1Amf,
                GpuDisplayName = gpuName,
                FfmpegVersion = firstLine
            };
        }

        TrySaveCache(cachePath, ffmpegPath, mtimeTicks, gpuName, caps);
        return caps;
    }

    public static string DetectGpuNameFast()
    {
        try
        {
            var names = new List<string>();
            var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
            for (uint i = 0; EnumDisplayDevices(null, i, ref dd, 0); i++)
            {
                if (!string.IsNullOrWhiteSpace(dd.DeviceString))
                    names.Add(dd.DeviceString.Trim());
                dd.cb = Marshal.SizeOf<DISPLAY_DEVICE>();
            }

            var nvidia = names.FirstOrDefault(n => n.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(nvidia)) return nvidia;

            var amd = names.FirstOrDefault(n => n.Contains("AMD", StringComparison.OrdinalIgnoreCase) || n.Contains("Radeon", StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(amd)) return amd;

            var intel = names.FirstOrDefault(n => n.Contains("Intel", StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(intel)) return intel;

            if (names.Count > 0) return names[0];
        }
        catch
        {
            // Fallback silently
        }

        return "CPU";
    }

    private static string GetCacheFilePath(string? cacheDirectory)
    {
        var dir = string.IsNullOrWhiteSpace(cacheDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KadrPress")
            : cacheDirectory;
        return Path.Combine(dir, "hw_cache.json");
    }

    private static HardwareCapabilities? TryLoadCache(string cachePath, string ffmpegPath, long mtimeTicks, string gpuName)
    {
        try
        {
            if (!File.Exists(cachePath)) return null;
            var entry = JsonSerializer.Deserialize<HardwareCacheEntry>(File.ReadAllText(cachePath));
            if (entry == null) return null;
            if (!string.Equals(entry.FfmpegPath, ffmpegPath, StringComparison.OrdinalIgnoreCase)) return null;
            if (entry.FfmpegLastWriteUtcTicks != mtimeTicks) return null;
            if (!string.Equals(entry.GpuDisplayName, gpuName, StringComparison.OrdinalIgnoreCase)) return null;
            return entry.Capabilities;
        }
        catch
        {
            return null;
        }
    }

    private static void TrySaveCache(string cachePath, string ffmpegPath, long mtimeTicks, string gpuName, HardwareCapabilities caps)
    {
        try
        {
            var dir = Path.GetDirectoryName(cachePath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            var entry = new HardwareCacheEntry
            {
                FfmpegPath = ffmpegPath,
                FfmpegLastWriteUtcTicks = mtimeTicks,
                GpuDisplayName = gpuName,
                Capabilities = caps
            };
            File.WriteAllText(cachePath, JsonSerializer.Serialize(entry));
        }
        catch
        {
            // Cache write is optional
        }
    }

    private static async Task<string> RunQuickOutputAsync(string exe, string args, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc == null) return "";
            var output = await proc.StandardOutput.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);
            return output;
        }
        catch
        {
            return "";
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);
}
