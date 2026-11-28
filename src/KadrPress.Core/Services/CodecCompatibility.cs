using KadrPress.Core.Models;

namespace KadrPress.Core.Services;

public sealed record ResolvedEncoder(
    string FfmpegEncoderName,
    bool IsHardware,
    string DisplayLabel);

public sealed record CompatibilityResult(
    CompressionSettings NormalizedSettings,
    ResolvedEncoder Encoder,
    IReadOnlyList<string> Notices);

public static class CodecCompatibility
{
    public static CompatibilityResult Normalize(CompressionSettings input, HardwareCapabilities caps)
    {
        var s = input.Clone();
        var notices = new List<string>();

        // 1. Container vs Codec rules
        if (s.Container == OutputContainer.Webm)
        {
            if (s.VideoCodec is VideoCodec.H264 or VideoCodec.H265)
            {
                s.VideoCodec = VideoCodec.Vp9;
                notices.Add("Контейнер WebM не поддерживает H.264/H.265 — видеокодек автоматически переключён на VP9.");
            }
            if (s.AudioMode == AudioMode.Encode && s.AudioCodec != AudioCodec.Opus)
            {
                s.AudioCodec = AudioCodec.Opus;
                notices.Add("Для WebM аудиокодек автоматически переключён на Opus.");
            }
            if (s.AudioMode == AudioMode.Copy)
            {
                s.AudioMode = AudioMode.Encode;
                s.AudioCodec = AudioCodec.Opus;
                notices.Add("Для WebM включено перекодирование аудио в Opus для совместимости контейнера.");
            }
        }
        else if (s.Container == OutputContainer.Mp4)
        {
            if (s.VideoCodec == VideoCodec.Vp9)
            {
                s.Container = OutputContainer.Mkv;
                notices.Add("VP9 надёжнее всего хранится в MKV/WebM — контейнер переключён на MKV.");
            }
        }

        // 2. Encoder resolution (GPU vs CPU)
        var resolved = ResolveEncoder(s.VideoCodec, s.Acceleration, caps);
        if (s.Acceleration == HardwareAcceleration.AutoGpu && !resolved.IsHardware)
        {
            notices.Add($"Аппаратный энкодер для {s.VideoCodec} недоступен — используется процессор ({resolved.FfmpegEncoderName}).");
        }

        // 3. Bit depth rules
        if (s.VideoCodec == VideoCodec.H264 && resolved.IsHardware && s.BitDepth == BitDepthMode.Bit10)
        {
            s.BitDepth = BitDepthMode.Bit8;
            notices.Add("H.264 NVENC поддерживает только 8 бит — переключено на 8-bit.");
        }

        if (s.HdrToSdr && s.BitDepth == BitDepthMode.Bit10)
        {
            s.BitDepth = BitDepthMode.Bit8;
            notices.Add("При преобразовании HDR → SDR глубина цвета установлена на 8-bit (BT.709).");
        }

        // 4. FastStart only applies to MP4
        if (s.Container != OutputContainer.Mp4)
        {
            s.FastStart = false;
        }

        // 5. Sanitize numeric bounds
        s.TargetSizeMb = Math.Clamp(s.TargetSizeMb, 0.5, 100_000);
        s.TargetPercent = Math.Clamp(s.TargetPercent, 5, 95);
        s.ManualBitrateKbps = Math.Clamp(s.ManualBitrateKbps, 64, 150_000);
        s.QualityLevel = Math.Clamp(s.QualityLevel, 0, 100);
        s.AudioBitrateKbps = Math.Clamp(s.AudioBitrateKbps, 32, 512);
        s.TargetFps = Math.Clamp(s.TargetFps, 1, 240);

        return new CompatibilityResult(s, resolved, notices);
    }

    public static ResolvedEncoder ResolveEncoder(VideoCodec codec, HardwareAcceleration accel, HardwareCapabilities caps)
    {
        if (accel == HardwareAcceleration.AutoGpu)
        {
            switch (codec)
            {
                case VideoCodec.H264 when caps.HasH264Nvenc:
                    return new("h264_nvenc", true, "H.264 · NVENC GPU");
                case VideoCodec.H265 when caps.HasHevcNvenc:
                    return new("hevc_nvenc", true, "H.265 · NVENC GPU");
                case VideoCodec.Av1 when caps.HasAv1Nvenc:
                    return new("av1_nvenc", true, "AV1 · NVENC GPU");
                case VideoCodec.H264 when caps.HasH264Qsv:
                    return new("h264_qsv", true, "H.264 · QuickSync");
                case VideoCodec.H265 when caps.HasHevcQsv:
                    return new("hevc_qsv", true, "H.265 · QuickSync");
                case VideoCodec.Av1 when caps.HasAv1Qsv:
                    return new("av1_qsv", true, "AV1 · QuickSync");
                case VideoCodec.H264 when caps.HasH264Amf:
                    return new("h264_amf", true, "H.264 · AMD AMF");
                case VideoCodec.H265 when caps.HasHevcAmf:
                    return new("hevc_amf", true, "H.265 · AMD AMF");
                case VideoCodec.Av1 when caps.HasAv1Amf:
                    return new("av1_amf", true, "AV1 · AMD AMF");
            }
        }

        return codec switch
        {
            VideoCodec.H264 => new("libx264", false, "H.264 · CPU (x264)"),
            VideoCodec.H265 => new("libx265", false, "H.265 · CPU (x265)"),
            VideoCodec.Av1 => new("libsvtav1", false, "AV1 · CPU (SVT-AV1)"),
            VideoCodec.Vp9 => new("libvpx-vp9", false, "VP9 · CPU"),
            _ => new("libx264", false, "H.264 · CPU")
        };
    }

    public static string GetContainerExtension(OutputContainer container) => container switch
    {
        OutputContainer.Mkv => ".mkv",
        OutputContainer.Webm => ".webm",
        _ => ".mp4"
    };
}
