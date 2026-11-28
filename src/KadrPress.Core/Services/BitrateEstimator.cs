using KadrPress.Core.Models;

namespace KadrPress.Core.Services;

public enum BitrateHealth
{
    Good,
    Warning,
    Critical
}

public sealed record SizeEstimateResult(
    double EffectiveDurationSeconds,
    int TargetVideoBitrateKbps,
    int TargetAudioBitrateKbps,
    long EstimatedOutputBytes,
    double DeltaPercent,
    long SavedBytes,
    int TargetWidth,
    int TargetHeight,
    BitrateHealth Health,
    string HealthMessage,
    ResolutionPreset? SuggestedResolution,
    string? SuggestedResolutionLabel);

public static class BitrateEstimator
{
    public static double GetEffectiveDuration(VideoProbeInfo probe, CompressionSettings settings)
    {
        var rawDuration = Math.Max(0.1, probe.DurationSeconds);
        var start = Math.Clamp(settings.TrimStartSeconds ?? 0.0, 0.0, rawDuration);
        var end = Math.Clamp(settings.TrimEndSeconds ?? rawDuration, start, rawDuration);
        var effective = end - start;
        return effective >= 0.1 ? effective : rawDuration;
    }

    public static (int Width, int Height) ComputeTargetDimensions(VideoProbeInfo probe, CompressionSettings settings)
    {
        var srcW = Math.Max(2, probe.Width);
        var srcH = Math.Max(2, probe.Height);

        if (settings.Rotation is RotationMode.Cw90 or RotationMode.Ccw90)
        {
            (srcW, srcH) = (srcH, srcW);
        }

        int targetW = srcW;
        int targetH = srcH;

        int? presetHeight = settings.Resolution switch
        {
            ResolutionPreset.P2160 => 2160,
            ResolutionPreset.P1440 => 1440,
            ResolutionPreset.P1080 => 1080,
            ResolutionPreset.P720 => 720,
            ResolutionPreset.P480 => 480,
            ResolutionPreset.P360 => 360,
            _ => null
        };

        if (presetHeight.HasValue)
        {
            int desiredH = settings.PreventUpscale ? Math.Min(srcH, presetHeight.Value) : presetHeight.Value;
            targetH = MakeEven(desiredH);
            targetW = MakeEven((int)Math.Round(srcW * (targetH / (double)srcH)));
        }
        else if (settings.Resolution == ResolutionPreset.Custom && settings.CustomHeight is > 0 && settings.CustomWidth is > 0)
        {
            targetW = MakeEven(settings.PreventUpscale ? Math.Min(srcW, settings.CustomWidth.Value) : settings.CustomWidth.Value);
            targetH = MakeEven(settings.PreventUpscale ? Math.Min(srcH, settings.CustomHeight.Value) : settings.CustomHeight.Value);
        }
        else
        {
            targetW = MakeEven(srcW);
            targetH = MakeEven(srcH);
        }

        return (Math.Max(2, targetW), Math.Max(2, targetH));
    }

    public static SizeEstimateResult Estimate(VideoProbeInfo probe, CompressionSettings settings, ResolvedEncoder encoder)
    {
        var duration = GetEffectiveDuration(probe, settings);
        var (targetW, targetH) = ComputeTargetDimensions(probe, settings);
        var sourceFps = probe.Fps > 0 ? probe.Fps : 30.0;
        var targetFps = settings.FpsMode switch
        {
            FpsMode.Cap => Math.Min(sourceFps, settings.TargetFps),
            FpsMode.Exact => settings.TargetFps,
            _ => sourceFps
        };

        int audioKbps = settings.AudioMode switch
        {
            AudioMode.Mute => 0,
            AudioMode.Copy => probe.AudioStreams.Count == 0 ? 0 : (probe.PrimaryAudioBitrateKbps ?? 128),
            _ => probe.AudioStreams.Count == 0 ? 0 : settings.AudioBitrateKbps
        };

        int videoKbps;
        long estimatedBytes;

        switch (settings.Mode)
        {
            case CompressionMode.TargetSizeMb:
            {
                // 3.5% muxing & rate-control headroom so target MB limits (Discord 10MB, TG 25MB) are respected safely
                var totalKilobits = settings.TargetSizeMb * 8192.0 * 0.965;
                videoKbps = Math.Max(64, (int)Math.Floor((totalKilobits / duration) - audioKbps));
                estimatedBytes = (long)Math.Round(((videoKbps + audioKbps) * duration / 8.0) * 1024.0 * 1.02);
                break;
            }
            case CompressionMode.TargetPercent:
            {
                var targetBytes = Math.Max(65536.0, probe.FileSizeBytes * (settings.TargetPercent / 100.0));
                var targetMb = targetBytes / (1024.0 * 1024.0);
                var totalKilobits = targetMb * 8192.0 * 0.965;
                videoKbps = Math.Max(64, (int)Math.Floor((totalKilobits / duration) - audioKbps));
                estimatedBytes = (long)Math.Round(((videoKbps + audioKbps) * duration / 8.0) * 1024.0 * 1.02);
                break;
            }
            case CompressionMode.ManualBitrateKbps:
            {
                videoKbps = Math.Max(64, settings.ManualBitrateKbps);
                estimatedBytes = (long)Math.Round(((videoKbps + audioKbps) * duration / 8.0) * 1024.0 * 1.025);
                break;
            }
            default: // QualityCrf
            {
                videoKbps = EstimateQualityModeVideoBitrateKbps(probe, settings, targetW, targetH, targetFps);
                estimatedBytes = (long)Math.Round(((videoKbps + audioKbps) * duration / 8.0) * 1024.0 * 1.025);
                break;
            }
        }

        // Pro-rated original size if trimmed
        var origBytes = Math.Max(1L, probe.FileSizeBytes);
        var savedBytes = origBytes - estimatedBytes;
        var deltaPercent = ((estimatedBytes - origBytes) / (double)origBytes) * 100.0;

        var (health, message, suggestedRes, suggestedLabel) = EvaluateBitrateHealth(
            videoKbps, targetW, targetH, targetFps, settings.VideoCodec, encoder.IsHardware);

        return new SizeEstimateResult(
            EffectiveDurationSeconds: duration,
            TargetVideoBitrateKbps: videoKbps,
            TargetAudioBitrateKbps: audioKbps,
            EstimatedOutputBytes: estimatedBytes,
            DeltaPercent: Math.Round(deltaPercent, 1),
            SavedBytes: savedBytes,
            TargetWidth: targetW,
            TargetHeight: targetH,
            Health: health,
            HealthMessage: message,
            SuggestedResolution: suggestedRes,
            SuggestedResolutionLabel: suggestedLabel);
    }

    private static int EstimateQualityModeVideoBitrateKbps(
        VideoProbeInfo probe,
        CompressionSettings settings,
        int targetW,
        int targetH,
        double targetFps)
    {
        double codecFactor = settings.VideoCodec switch
        {
            VideoCodec.H264 => 1.00,
            VideoCodec.H265 => 0.64,
            VideoCodec.Vp9 => 0.61,
            VideoCodec.Av1 => 0.50,
            _ => 0.75
        };

        // QualityLevel 0..100 -> bpp curve ~ 0.020 .. 0.24
        double qNorm = Math.Clamp(settings.QualityLevel / 100.0, 0.0, 1.0);
        double baseBpp = 0.018 * Math.Pow(13.5, qNorm);
        double pixelRate = (double)targetW * targetH * Math.Max(10.0, targetFps);
        double estKbps = (pixelRate * baseBpp * codecFactor) / 1000.0;

        if (settings.Denoise == DenoiseLevel.Light) estKbps *= 0.90;
        else if (settings.Denoise == DenoiseLevel.Medium) estKbps *= 0.82;

        if (probe.VideoBitrateKbps > 0)
        {
            // Keep high-quality estimates realistic relative to source complexity
            double sourceRatio = (targetW * (double)targetH) / Math.Max(1.0, probe.Width * (double)probe.Height);
            double sourceAdjusted = probe.VideoBitrateKbps * sourceRatio * codecFactor * (0.35 + 0.95 * qNorm);
            estKbps = (estKbps * 0.55) + (sourceAdjusted * 0.45);
        }

        return Math.Clamp((int)Math.Round(estKbps), 90, 80_000);
    }

    private static (BitrateHealth Health, string Message, ResolutionPreset? Suggested, string? Label) EvaluateBitrateHealth(
        int videoKbps,
        int width,
        int height,
        double fps,
        VideoCodec codec,
        bool isHardware)
    {
        double pixelsPerSec = Math.Max(1.0, (double)width * height * Math.Max(1.0, fps));
        double bpp = (videoKbps * 1000.0) / pixelsPerSec;

        double codecEfficiency = codec switch
        {
            VideoCodec.Av1 => 1.55,
            VideoCodec.H265 => 1.38,
            VideoCodec.Vp9 => 1.35,
            _ => 1.0
        };
        if (isHardware) codecEfficiency *= 0.93;

        double effectiveBpp = bpp * codecEfficiency;

        if (effectiveBpp < 0.022)
        {
            var (sug, lbl) = SuggestLowerResolution(height);
            return (BitrateHealth.Critical,
                $"Очень низкий битрейт ({videoKbps} кбит/с) для {width}×{height} — возможны сильные квадраты. Рекомендуется снизить разрешение{(lbl != null ? $" до {lbl}" : "")}.",
                sug, lbl);
        }

        if (effectiveBpp < 0.040)
        {
            var (sug, lbl) = SuggestLowerResolution(height);
            return (BitrateHealth.Warning,
                $"Битрейт {videoKbps} кбит/с на грани для {width}×{height}.{(lbl != null ? $" Для чёткой картинки лучше снизить до {lbl}." : "")}",
                sug, lbl);
        }

        return (BitrateHealth.Good,
            $"Хорошая плотность потока ({videoKbps} кбит/с) — детали сохранятся чисто.",
            null, null);
    }

    private static (ResolutionPreset? Preset, string? Label) SuggestLowerResolution(int currentHeight)
    {
        if (currentHeight > 1080) return (ResolutionPreset.P1080, "1080p");
        if (currentHeight > 720) return (ResolutionPreset.P720, "720p");
        if (currentHeight > 480) return (ResolutionPreset.P480, "480p");
        if (currentHeight > 360) return (ResolutionPreset.P360, "360p");
        return (null, null);
    }

    private static int MakeEven(int value)
    {
        var rounded = (value / 2) * 2;
        return Math.Max(2, rounded);
    }
}
