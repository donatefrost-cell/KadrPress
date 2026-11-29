using System.Diagnostics;
using KadrPress.Core.Models;
using KadrPress.Core.Services;
using Xunit;

namespace KadrPress.Core.Tests;

public class RealFfmpegIntegrationTests : IDisposable
{
    private readonly string _workDir;

    public RealFfmpegIntegrationTests()
    {
        _workDir = Path.Combine(Path.GetTempPath(), $"KadrPressE2E_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_workDir, recursive: true); } catch { }
    }

    private static async Task GenerateSampleClipAsync(string ffmpegPath, string outPath)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            UseShellExecute = false,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-y");
        psi.ArgumentList.Add("-f"); psi.ArgumentList.Add("lavfi");
        psi.ArgumentList.Add("-i"); psi.ArgumentList.Add("testsrc2=size=1920x1080:rate=60:duration=4");
        psi.ArgumentList.Add("-f"); psi.ArgumentList.Add("lavfi");
        psi.ArgumentList.Add("-i"); psi.ArgumentList.Add("sine=frequency=440:duration=4");
        psi.ArgumentList.Add("-c:v"); psi.ArgumentList.Add("libx264");
        psi.ArgumentList.Add("-preset"); psi.ArgumentList.Add("ultrafast");
        psi.ArgumentList.Add("-crf"); psi.ArgumentList.Add("10");
        psi.ArgumentList.Add("-c:a"); psi.ArgumentList.Add("aac");
        psi.ArgumentList.Add("-b:a"); psi.ArgumentList.Add("192k");
        psi.ArgumentList.Add(outPath);

        using var proc = Process.Start(psi)!;
        var err = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"Failed to generate test clip: {err}");
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task RealFfmpeg_NvencHevc_NvencAv1_NvencTargetSize_And_CpuTwoPass_AllSucceed()
    {
        var loc = FfmpegLocator.Locate();
        Assert.True(loc.IsValid, "ffmpeg.exe and ffprobe.exe must be installed on this machine.");

        var caps = await HardwareCapabilities.DetectAsync(loc.FfmpegPath!);
        Assert.True(caps.HasHevcNvenc, "Expected hevc_nvenc on RTX 4070.");
        Assert.True(caps.HasAv1Nvenc, "Expected av1_nvenc on RTX 4070.");

        var sourceClip = Path.Combine(_workDir, "source_1080p60.mp4");
        await GenerateSampleClipAsync(loc.FfmpegPath!, sourceClip);

        var ffprobe = new FfprobeService();
        var probe = await ffprobe.ProbeAsync(loc.FfprobePath!, sourceClip);
        Assert.Equal(1920, probe.Width);
        Assert.Equal(1080, probe.Height);
        Assert.True(probe.FileSizeBytes > 2_000_000, $"Expected large source clip, got {probe.FileSizeBytes}");

        var finalizer = new SafeFileFinalizer(ffprobe, p => File.Delete(p));
        var runner = new CompressionRunner(ffprobe, finalizer);

        var autoOutDir = Path.Combine(_workDir, "auto_created_out");

        // 1. Balance H.265 NVENC (into not-yet-existing CustomFolder to test auto-creation)
        var h265Settings = PresetCatalog.FindBuiltIn("balance_h265")!.Settings.Clone();
        h265Settings.OutputFolderMode = OutputFolderMode.CustomFolder;
        h265Settings.CustomOutputFolder = autoOutDir;
        h265Settings.CopySuffix = "_h265";
        double maxProgress = 0;
        var rHevc = await runner.RunAsync(probe, h265Settings, caps, loc,
            new Progress<EncodingProgress>(p => maxProgress = Math.Max(maxProgress, p.Percent)));
        Assert.True(rHevc.Succeeded, rHevc.ErrorMessage);
        Assert.False(rHevc.FallbackToCpuUsed);
        Assert.True(maxProgress >= 99.0);
        Assert.True(Directory.Exists(autoOutDir));
        Assert.StartsWith(autoOutDir, rHevc.FinalizeResult!.FinalPath, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(rHevc.FinalizeResult.FinalPath));
        Assert.True(rHevc.FinalizeResult.OutputBytes < probe.FileSizeBytes);

        // 2. Max AV1 NVENC
        var av1Settings = PresetCatalog.FindBuiltIn("max_av1")!.Settings.Clone();
        av1Settings.OutputFolderMode = OutputFolderMode.CustomFolder;
        av1Settings.CustomOutputFolder = autoOutDir;
        av1Settings.CopySuffix = "_av1";
        var rAv1 = await runner.RunAsync(probe, av1Settings, caps, loc);
        Assert.True(rAv1.Succeeded, rAv1.ErrorMessage);
        Assert.False(rAv1.FallbackToCpuUsed);
        Assert.True(rAv1.FinalizeResult!.OutputBytes < probe.FileSizeBytes);

        // 3. TargetSize 1.2 MB with H.264 NVENC multipass
        var targetNvenc = new CompressionSettings
        {
            Mode = CompressionMode.TargetSizeMb,
            TargetSizeMb = 1.2,
            Acceleration = HardwareAcceleration.AutoGpu,
            VideoCodec = VideoCodec.H264,
            AudioBitrateKbps = 96,
            OutputFolderMode = OutputFolderMode.CustomFolder,
            CustomOutputFolder = autoOutDir,
            CopySuffix = "_1200kb_gpu"
        };
        var rTargetGpu = await runner.RunAsync(probe, targetNvenc, caps, loc);
        Assert.True(rTargetGpu.Succeeded, rTargetGpu.ErrorMessage);
        Assert.True(rTargetGpu.FinalizeResult!.OutputBytes <= 1.35 * 1024 * 1024,
            $"NVENC target size exceeded limit: {rTargetGpu.FinalizeResult.OutputBytes}");

        // 4. TargetSize 1.2 MB with CPU 2-pass libx264
        var targetCpu = new CompressionSettings
        {
            Mode = CompressionMode.TargetSizeMb,
            TargetSizeMb = 1.2,
            Acceleration = HardwareAcceleration.CpuOnly,
            VideoCodec = VideoCodec.H264,
            Speed = EncodingSpeed.Fastest,
            AudioBitrateKbps = 96,
            OutputFolderMode = OutputFolderMode.CustomFolder,
            CustomOutputFolder = autoOutDir,
            CopySuffix = "_1200kb_cpu"
        };
        var rTargetCpu = await runner.RunAsync(probe, targetCpu, caps, loc);
        Assert.True(rTargetCpu.Succeeded, rTargetCpu.ErrorMessage);
        Assert.Equal(2, rTargetCpu.Plan.Passes.Count);
        Assert.True(rTargetCpu.FinalizeResult!.OutputBytes <= 1.35 * 1024 * 1024,
            $"CPU 2-pass target size exceeded limit: {rTargetCpu.FinalizeResult.OutputBytes}");

        // 5. LargerThanOriginalWarning protection in ReplaceOriginal mode
        var tinySource = Path.Combine(_workDir, "tiny.mp4");
        File.Copy(rTargetCpu.FinalizeResult.FinalPath, tinySource);
        var tinyProbe = await ffprobe.ProbeAsync(loc.FfprobePath!, tinySource);
        var bloatSettings = new CompressionSettings
        {
            Mode = CompressionMode.ManualBitrateKbps,
            ManualBitrateKbps = 12_000,
            VideoCodec = VideoCodec.H264,
            OutputAction = OutputAction.ReplaceOriginal
        };
        var rWarn = await runner.RunAsync(tinyProbe, bloatSettings, caps, loc);
        Assert.True(rWarn.Succeeded, rWarn.ErrorMessage);
        Assert.Equal(FinalizeStatus.LargerThanOriginalWarning, rWarn.FinalizeResult!.Status);
        Assert.False(rWarn.FinalizeResult.WasReplaced);
        Assert.True(File.Exists(tinySource));
    }
}
