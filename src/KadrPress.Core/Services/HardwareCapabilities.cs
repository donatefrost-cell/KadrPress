using System.Diagnostics;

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

    public static async Task<HardwareCapabilities> DetectAsync(string ffmpegPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ffmpegPath) || !File.Exists(ffmpegPath))
            return new HardwareCapabilities { GpuDisplayName = "FFmpeg не найден" };

        var encodersOutput = await RunQuickOutputAsync(ffmpegPath, "-hide_banner -encoders", ct);
        var versionOutput = await RunQuickOutputAsync(ffmpegPath, "-version", ct);
        var firstLine = versionOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
        var gpuName = await DetectGpuNameAsync(ct);

        // Verify NVENC actually has an NVIDIA GPU present (ffmpeg always lists *_nvenc encoders compiled in)
        var hasNvidia = gpuName.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase);
        var caps = ParseEncodersOutput(encodersOutput, gpuName, firstLine);

        if (!hasNvidia)
        {
            return new HardwareCapabilities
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

        return caps;
    }

    private static async Task<string> DetectGpuNameAsync(CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powershell",
                Arguments = "-NoProfile -Command \"(Get-CimInstance Win32_VideoController | Select-Object -ExpandProperty Name) -join '|'\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc != null)
            {
                var text = await proc.StandardOutput.ReadToEndAsync(ct);
                await proc.WaitForExitAsync(ct);
                var names = text.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var nvidia = names.FirstOrDefault(n => n.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrWhiteSpace(nvidia)) return nvidia;
                var amd = names.FirstOrDefault(n => n.Contains("AMD", StringComparison.OrdinalIgnoreCase) || n.Contains("Radeon", StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrWhiteSpace(amd)) return amd;
                if (names.Length > 0) return names[0];
            }
        }
        catch
        {
            // Fallback silently to CPU label
        }

        return "CPU";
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
}
