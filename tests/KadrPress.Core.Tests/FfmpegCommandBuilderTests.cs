using KadrPress.Core.Models;
using KadrPress.Core.Services;
using Xunit;

namespace KadrPress.Core.Tests;

public class FfmpegCommandBuilderTests
{
    private static readonly HardwareCapabilities RtxCaps = new()
    {
        HasH264Nvenc = true,
        HasHevcNvenc = true,
        HasAv1Nvenc = true,
        GpuDisplayName = "NVIDIA GeForce RTX 4070 Laptop GPU"
    };

    private static VideoProbeInfo SampleProbe() => new(
        FilePath: @"C:\My Videos\gameplay clip.mp4",
        FileName: "gameplay clip.mp4",
        FileSizeBytes: 80_000_000,
        DurationSeconds: 40.0,
        Width: 1920,
        Height: 1080,
        Fps: 60.0,
        VideoCodec: "h264",
        VideoBitrateKbps: 15_000,
        PixelFormat: "yuv420p",
        IsHdr: false,
        ContainerFormat: "mp4",
        AudioStreams: new[]
        {
            new AudioStreamInfo(0, "aac", 2, 192, "rus", "Voice"),
            new AudioStreamInfo(1, "aac", 2, 128, "eng", "Game")
        },
        SubtitleStreamCount: 1);

    [Fact]
    public void TargetSize_OnCpu_GeneratesTwoPasses_WithPasslogAndNulPass1()
    {
        var settings = new CompressionSettings
        {
            Mode = CompressionMode.TargetSizeMb,
            TargetSizeMb = 10.0,
            Acceleration = HardwareAcceleration.CpuOnly,
            VideoCodec = VideoCodec.H264,
            AudioMode = AudioMode.Encode,
            AudioCodec = AudioCodec.Aac,
            AudioBitrateKbps = 96
        };

        var plan = FfmpegCommandBuilder.Build(SampleProbe(), settings, RtxCaps);

        Assert.Equal(2, plan.Passes.Count);
        Assert.Contains("-pass", plan.Passes[0].Arguments);
        Assert.Contains("1", plan.Passes[0].Arguments);
        Assert.Contains("NUL", plan.Passes[0].Arguments);
        Assert.Contains("-an", plan.Passes[0].Arguments);

        Assert.Contains("-pass", plan.Passes[1].Arguments);
        Assert.Contains("2", plan.Passes[1].Arguments);
        Assert.Contains(plan.TempOutputPath, plan.Passes[1].Arguments);
        Assert.Contains("+faststart", plan.Passes[1].Arguments);
    }

    [Fact]
    public void TargetSize_OnNvenc_UsesSinglePassWithMultipassFullres()
    {
        var settings = new CompressionSettings
        {
            Mode = CompressionMode.TargetSizeMb,
            TargetSizeMb = 10.0,
            Acceleration = HardwareAcceleration.AutoGpu,
            VideoCodec = VideoCodec.H265
        };

        var plan = FfmpegCommandBuilder.Build(SampleProbe(), settings, RtxCaps);

        Assert.Single(plan.Passes);
        var args = plan.Passes[0].Arguments;
        Assert.Contains("hevc_nvenc", args);
        Assert.Contains("-multipass", args);
        Assert.Contains("fullres", args);
        Assert.Contains("-spatial-aq", args);
    }

    [Fact]
    public void Av1QualityMode_UsesWideCqScale_AndValidP010For10Bit()
    {
        var settings = new CompressionSettings
        {
            Mode = CompressionMode.QualityCrf,
            QualityLevel = 50,
            Acceleration = HardwareAcceleration.AutoGpu,
            VideoCodec = VideoCodec.Av1,
            BitDepth = BitDepthMode.Bit10
        };

        var plan = FfmpegCommandBuilder.Build(SampleProbe(), settings, RtxCaps);
        var args = plan.Passes[0].Arguments;

        Assert.Contains("av1_nvenc", args);
        Assert.Contains("p010le", args);
        // QualityLevel 50 for AV1 => 56 - 0.5 * 36 = 38
        int cqIdx = args.ToList().IndexOf("-cq");
        Assert.True(cqIdx >= 0);
        Assert.Equal("38", args[cqIdx + 1]);
    }

    [Fact]
    public void TrimRotationDenoiseAndAudioStreamSelection_AreEncodedIntoArgs()
    {
        var settings = new CompressionSettings
        {
            TrimStartSeconds = 5.5,
            TrimEndSeconds = 20.0,
            Rotation = RotationMode.Cw90,
            FlipHorizontal = true,
            Denoise = DenoiseLevel.Light,
            Resolution = ResolutionPreset.P720,
            AudioStreamIndex = 1,
            NormalizeAudio = true,
            StripMetadata = true,
            StripSubtitles = true
        };

        var plan = FfmpegCommandBuilder.Build(SampleProbe(), settings, RtxCaps);
        var args = plan.Passes[0].Arguments.ToList();

        // -ss must come before -i
        int ssIdx = args.IndexOf("-ss");
        int iIdx = args.IndexOf("-i");
        Assert.True(ssIdx >= 0 && ssIdx < iIdx);
        Assert.Equal("5.5", args[ssIdx + 1]);

        int tIdx = args.IndexOf("-t");
        Assert.True(tIdx > iIdx);
        Assert.Equal("14.5", args[tIdx + 1]);

        Assert.Contains("0:a:1?", args);
        Assert.Contains("-sn", args);
        Assert.Contains("-map_metadata", args);
        Assert.Contains("loudnorm=I=-16:TP=-1.5:LRA=11", args);

        int vfIdx = args.IndexOf("-vf");
        var vf = args[vfIdx + 1];
        Assert.Contains("transpose=1", vf);
        Assert.Contains("hflip", vf);
        Assert.Contains("hqdn3d=1.5:1.5:6:6", vf);
    }

    [Fact]
    public void FpsCap_OnlyAddsFpsFilter_WhenSourceFpsExceedsCap()
    {
        var settings = new CompressionSettings { FpsMode = FpsMode.Cap, TargetFps = 30 };
        var plan60 = FfmpegCommandBuilder.Build(SampleProbe(), settings, RtxCaps);
        Assert.Contains("-vf", plan60.Passes[0].Arguments);

        var settingsCap90 = new CompressionSettings { FpsMode = FpsMode.Cap, TargetFps = 90 };
        var plan90 = FfmpegCommandBuilder.Build(SampleProbe(), settingsCap90, RtxCaps);
        Assert.DoesNotContain("-vf", plan90.Passes[0].Arguments);
    }

    [Fact]
    public void OutputFolderResolution_DefaultsToDedicatedFolder_AndRespectsCustomAndReplaceModes()
    {
        var probe = SampleProbe();
        var def = new CompressionSettings();
        Assert.Equal(OutputFolderMode.DedicatedFolder, def.OutputFolderMode);

        var dedicatedPath = FfmpegCommandBuilder.ResolveDesiredFinalPath(probe, def, OutputContainer.Mp4);
        Assert.Equal(
            Path.Combine(FfmpegCommandBuilder.GetDefaultDedicatedFolder(), "gameplay clip_compressed.mp4"),
            dedicatedPath);

        var custom = new CompressionSettings
        {
            OutputFolderMode = OutputFolderMode.CustomFolder,
            CustomOutputFolder = @"D:\CompressedOut",
            CopySuffix = "_small"
        };
        Assert.Equal(
            @"D:\CompressedOut\gameplay clip_small.mp4",
            FfmpegCommandBuilder.ResolveDesiredFinalPath(probe, custom, OutputContainer.Mp4));

        var same = new CompressionSettings { OutputFolderMode = OutputFolderMode.SameFolder };
        Assert.Equal(
            @"C:\My Videos\gameplay clip_compressed.mp4",
            FfmpegCommandBuilder.ResolveDesiredFinalPath(probe, same, OutputContainer.Mp4));

        var replace = new CompressionSettings
        {
            OutputAction = OutputAction.ReplaceOriginal,
            OutputFolderMode = OutputFolderMode.DedicatedFolder
        };
        Assert.Equal(
            @"C:\My Videos\gameplay clip.mp4",
            FfmpegCommandBuilder.ResolveDesiredFinalPath(probe, replace, OutputContainer.Mp4));
    }
}
