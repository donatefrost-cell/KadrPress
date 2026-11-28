using KadrPress.Core.Models;
using KadrPress.Core.Services;
using Xunit;

namespace KadrPress.Core.Tests;

public class BitrateEstimatorAndCompatibilityTests
{
    private static readonly HardwareCapabilities RtxCaps = new()
    {
        HasH264Nvenc = true,
        HasHevcNvenc = true,
        HasAv1Nvenc = true,
        GpuDisplayName = "NVIDIA GeForce RTX 4070 Laptop GPU"
    };

    private static VideoProbeInfo Sample1080p60(long bytes = 150_000_000, double duration = 60.0) => new(
        FilePath: @"C:\Videos\clip.mp4",
        FileName: "clip.mp4",
        FileSizeBytes: bytes,
        DurationSeconds: duration,
        Width: 1920,
        Height: 1080,
        Fps: 60.0,
        VideoCodec: "h264",
        VideoBitrateKbps: 19_000,
        PixelFormat: "yuv420p",
        IsHdr: false,
        ContainerFormat: "mov,mp4,m4a,3gp,3g2,mj2",
        AudioStreams: new[] { new AudioStreamInfo(0, "aac", 2, 192, "rus", "Main") },
        SubtitleStreamCount: 0);

    [Fact]
    public void TargetSize10Mb_RespectsHeadroom_AndFitsUnderTarget()
    {
        var probe = Sample1080p60(bytes: 150_000_000, duration: 60.0);
        var settings = new CompressionSettings
        {
            Mode = CompressionMode.TargetSizeMb,
            TargetSizeMb = 9.6,
            VideoCodec = VideoCodec.H264,
            AudioBitrateKbps = 96
        };

        var compat = CodecCompatibility.Normalize(settings, RtxCaps);
        var est = BitrateEstimator.Estimate(probe, compat.NormalizedSettings, compat.Encoder);

        Assert.InRange(est.TargetVideoBitrateKbps, 1100, 1250);
        Assert.True(est.EstimatedOutputBytes < 10 * 1024 * 1024);
        Assert.True(est.DeltaPercent < -90.0);
        Assert.True(est.SavedBytes > 135_000_000);
    }

    [Fact]
    public void TrimWindow_ShortensEffectiveDuration_AndIncreasesAvailableBitrate()
    {
        var probe = Sample1080p60(bytes: 100_000_000, duration: 100.0);
        var full = new CompressionSettings { Mode = CompressionMode.TargetSizeMb, TargetSizeMb = 10.0, AudioBitrateKbps = 96 };
        var trimmed = full.Clone();
        trimmed.TrimStartSeconds = 10.0;
        trimmed.TrimEndSeconds = 30.0; // 20s

        var enc = new ResolvedEncoder("h264_nvenc", true, "H.264");
        var estFull = BitrateEstimator.Estimate(probe, full, enc);
        var estTrim = BitrateEstimator.Estimate(probe, trimmed, enc);

        Assert.Equal(20.0, estTrim.EffectiveDurationSeconds, 1);
        Assert.True(estTrim.TargetVideoBitrateKbps > estFull.TargetVideoBitrateKbps * 4);
    }

    [Fact]
    public void WebmContainer_AutoSwitchesH265AndAacToVp9AndOpus()
    {
        var settings = new CompressionSettings
        {
            Container = OutputContainer.Webm,
            VideoCodec = VideoCodec.H265,
            AudioMode = AudioMode.Encode,
            AudioCodec = AudioCodec.Aac
        };

        var compat = CodecCompatibility.Normalize(settings, RtxCaps);

        Assert.Equal(VideoCodec.Vp9, compat.NormalizedSettings.VideoCodec);
        Assert.Equal(AudioCodec.Opus, compat.NormalizedSettings.AudioCodec);
        Assert.False(compat.NormalizedSettings.FastStart);
        Assert.True(compat.Notices.Count >= 2);
    }

    [Fact]
    public void H264Nvenc_Forces8Bit_When10BitRequested()
    {
        var settings = new CompressionSettings
        {
            VideoCodec = VideoCodec.H264,
            Acceleration = HardwareAcceleration.AutoGpu,
            BitDepth = BitDepthMode.Bit10
        };

        var compat = CodecCompatibility.Normalize(settings, RtxCaps);

        Assert.Equal(BitDepthMode.Bit8, compat.NormalizedSettings.BitDepth);
        Assert.Equal("h264_nvenc", compat.Encoder.FfmpegEncoderName);
        Assert.Contains(compat.Notices, n => n.Contains("8-bit"));
    }

    [Fact]
    public void PreventUpscale_KeepsSource720p_When1080pSelected()
    {
        var probe = new VideoProbeInfo(
            @"C:\Videos\small.mp4", "small.mp4", 10_000_000, 15.0,
            1280, 720, 30.0, "h264", 5000, "yuv420p", false, "mp4",
            Array.Empty<AudioStreamInfo>(), 0);

        var settings = new CompressionSettings { Resolution = ResolutionPreset.P1080, PreventUpscale = true };
        var (w, h) = BitrateEstimator.ComputeTargetDimensions(probe, settings);

        Assert.Equal(1280, w);
        Assert.Equal(720, h);
    }

    [Fact]
    public void VeryLowBitrateFor4K60_TriggersCriticalHealthWithSuggestedResolution()
    {
        var probe = new VideoProbeInfo(
            @"C:\Videos\4k.mp4", "4k.mp4", 500_000_000, 300.0,
            3840, 2160, 60.0, "h264", 13_000, "yuv420p", false, "mp4",
            new[] { new AudioStreamInfo(0, "aac", 2, 128, null, null) }, 0);

        var settings = new CompressionSettings
        {
            Mode = CompressionMode.TargetSizeMb,
            TargetSizeMb = 8.0,
            VideoCodec = VideoCodec.H264
        };

        var est = BitrateEstimator.Estimate(probe, settings, new ResolvedEncoder("h264_nvenc", true, "H.264"));

        Assert.Equal(BitrateHealth.Critical, est.Health);
        Assert.NotNull(est.SuggestedResolution);
        Assert.Equal(ResolutionPreset.P1080, est.SuggestedResolution);
    }
}
