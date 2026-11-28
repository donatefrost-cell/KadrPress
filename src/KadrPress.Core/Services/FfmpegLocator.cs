namespace KadrPress.Core.Services;

public sealed record FfmpegLocations(string? FfmpegPath, string? FfprobePath)
{
    public bool IsValid => !string.IsNullOrWhiteSpace(FfmpegPath) && File.Exists(FfmpegPath)
                        && !string.IsNullOrWhiteSpace(FfprobePath) && File.Exists(FfprobePath);
}

public static class FfmpegLocator
{
    public static FfmpegLocations Locate(string? customFfmpegPath = null, string? customFfprobePath = null)
    {
        var ffmpeg = FindBinary("ffmpeg.exe", customFfmpegPath);
        string? ffprobe = FindBinary("ffprobe.exe", customFfprobePath);

        if (ffprobe == null && ffmpeg != null)
        {
            var sibling = Path.Combine(Path.GetDirectoryName(ffmpeg)!, "ffprobe.exe");
            if (File.Exists(sibling))
                ffprobe = sibling;
        }

        return new FfmpegLocations(ffmpeg, ffprobe);
    }

    private static string? FindBinary(string exeName, string? preferredPath)
    {
        if (!string.IsNullOrWhiteSpace(preferredPath) && File.Exists(preferredPath))
            return Path.GetFullPath(preferredPath);

        var appDirCandidate = Path.Combine(AppContext.BaseDirectory, exeName);
        if (File.Exists(appDirCandidate))
            return appDirCandidate;

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim('"'), exeName);
                if (File.Exists(candidate))
                    return candidate;
            }
            catch
            {
                // Ignore invalid PATH entry
            }
        }

        var wingetLinks = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "WinGet", "Links", exeName);
        if (File.Exists(wingetLinks))
            return wingetLinks;

        return null;
    }
}
