using System.Globalization;
using System.Text;
using KadrPress.Core.Models;

namespace KadrPress.Core.Services;

public sealed record FfmpegPass(
    int PassNumber,
    int TotalPasses,
    IReadOnlyList<string> Arguments);

public sealed record FfmpegExecutionPlan(
    IReadOnlyList<FfmpegPass> Passes,
    string TempOutputPath,
    string FinalDesiredPath,
    string PassLogPrefix,
    string DisplayCommand,
    CompatibilityResult Compatibility,
    SizeEstimateResult Estimate);

public static class FfmpegCommandBuilder
{
    public static string GetDefaultDedicatedFolder() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "КадрПресс");

    public static string ResolveCopyOutputDirectory(VideoProbeInfo probe, CompressionSettings settings)
    {
        var sourceDir = Path.GetDirectoryName(probe.FilePath) ?? Environment.CurrentDirectory;
        return settings.OutputFolderMode switch
        {
            OutputFolderMode.DedicatedFolder => GetDefaultDedicatedFolder(),
            OutputFolderMode.CustomFolder when !string.IsNullOrWhiteSpace(settings.CustomOutputFolder) => settings.CustomOutputFolder.Trim(),
            OutputFolderMode.CustomFolder => GetDefaultDedicatedFolder(),
            OutputFolderMode.SameFolder => sourceDir,
            _ => GetDefaultDedicatedFolder()
        };
    }

    public static string ResolveDesiredFinalPath(VideoProbeInfo probe, CompressionSettings settings, OutputContainer container)
    {
        var ext = CodecCompatibility.GetContainerExtension(container);
        var sourceDir = Path.GetDirectoryName(probe.FilePath) ?? Environment.CurrentDirectory;

        var stem = Path.GetFileNameWithoutExtension(probe.FilePath);
        if (settings.OutputAction == OutputAction.ReplaceOriginal)
        {
            return Path.Combine(sourceDir, $"{stem}{ext}");
        }

        var outDir = ResolveCopyOutputDirectory(probe, settings);
        var suffix = string.IsNullOrWhiteSpace(settings.CopySuffix) ? "_compressed" : settings.CopySuffix.Trim();
        return Path.Combine(outDir, $"{stem}{suffix}{ext}");
    }

    public static FfmpegExecutionPlan Build(
        VideoProbeInfo probe,
        CompressionSettings inputSettings,
        HardwareCapabilities caps,
        string? tempDirectory = null)
    {
        var compat = CodecCompatibility.Normalize(inputSettings, caps);
        var s = compat.NormalizedSettings;
        var encoder = compat.Encoder;
        var estimate = BitrateEstimator.Estimate(probe, s, encoder);

        var finalDesired = ResolveDesiredFinalPath(probe, s, s.Container);
        var ext = CodecCompatibility.GetContainerExtension(s.Container);

        var workDir = !string.IsNullOrWhiteSpace(tempDirectory)
            ? tempDirectory
            : (Path.GetDirectoryName(finalDesired) ?? Path.GetTempPath());

        var uniqueId = Guid.NewGuid().ToString("N")[..10];
        var tempOut = Path.Combine(workDir, $".kadrpress_tmp_{uniqueId}{ext}");
        var passLogPrefix = Path.Combine(Path.GetTempPath(), $"kadrpress_pass_{uniqueId}");

        bool isTargetedBitrateMode = s.Mode is CompressionMode.TargetSizeMb
            or CompressionMode.TargetPercent
            or CompressionMode.ManualBitrateKbps;

        // CPU x264 / x265 / vp9 use genuine 2-pass for exact TargetSize / TargetPercent;
        // NVENC uses single-pass VBR + multipass fullres; SVT-AV1 uses single-pass ABR/CRF.
        bool useTwoPassCpu = !encoder.IsHardware
            && (s.Mode is CompressionMode.TargetSizeMb or CompressionMode.TargetPercent)
            && encoder.FfmpegEncoderName is "libx264" or "libx265" or "libvpx-vp9";

        var passes = new List<FfmpegPass>();
        if (useTwoPassCpu)
        {
            passes.Add(new FfmpegPass(1, 2, BuildPassArgs(probe, s, encoder, estimate, tempOut, passLogPrefix, passNumber: 1, totalPasses: 2)));
            passes.Add(new FfmpegPass(2, 2, BuildPassArgs(probe, s, encoder, estimate, tempOut, passLogPrefix, passNumber: 2, totalPasses: 2)));
        }
        else
        {
            passes.Add(new FfmpegPass(1, 1, BuildPassArgs(probe, s, encoder, estimate, tempOut, passLogPrefix, passNumber: 1, totalPasses: 1)));
        }

        var displayParts = passes.Select(p => $"ffmpeg {JoinForDisplay(p.Arguments)}");
        var displayCommand = string.Join("\n", displayParts);

        return new FfmpegExecutionPlan(
            Passes: passes,
            TempOutputPath: tempOut,
            FinalDesiredPath: finalDesired,
            PassLogPrefix: passLogPrefix,
            DisplayCommand: displayCommand,
            Compatibility: compat,
            Estimate: estimate);
    }

    private static List<string> BuildPassArgs(
        VideoProbeInfo probe,
        CompressionSettings s,
        ResolvedEncoder encoder,
        SizeEstimateResult estimate,
        string tempOutputPath,
        string passLogPrefix,
        int passNumber,
        int totalPasses)
    {
        var args = new List<string>
        {
            "-hide_banner",
            "-y",
            "-progress", "pipe:1",
            "-nostats",
            "-loglevel", "error"
        };

        var rawDur = Math.Max(0.1, probe.DurationSeconds);
        double? trimStart = s.TrimStartSeconds is > 0.01 ? Math.Clamp(s.TrimStartSeconds.Value, 0, rawDur - 0.1) : null;
        double? trimEnd = s.TrimEndSeconds is > 0 && s.TrimEndSeconds.Value < rawDur - 0.01
            ? Math.Clamp(s.TrimEndSeconds.Value, (trimStart ?? 0) + 0.1, rawDur)
            : null;

        if (trimStart.HasValue)
        {
            args.Add("-ss");
            args.Add(trimStart.Value.ToString("0.###", CultureInfo.InvariantCulture));
        }

        args.Add("-i");
        args.Add(probe.FilePath);

        if (trimEnd.HasValue || trimStart.HasValue)
        {
            var dur = (trimEnd ?? rawDur) - (trimStart ?? 0.0);
            if (dur > 0.05 && dur < rawDur - 0.05)
            {
                args.Add("-t");
                args.Add(dur.ToString("0.###", CultureInfo.InvariantCulture));
            }
        }

        // Stream mapping
        args.Add("-map");
        args.Add("0:v:0");

        if (totalPasses == 2 && passNumber == 1)
        {
            args.Add("-an");
            args.Add("-sn");
        }
        else
        {
            if (s.AudioMode == AudioMode.Mute || probe.AudioStreams.Count == 0)
            {
                args.Add("-an");
            }
            else
            {
                int audioIdx = Math.Clamp(s.AudioStreamIndex, 0, Math.Max(0, probe.AudioStreams.Count - 1));
                args.Add("-map");
                args.Add($"0:a:{audioIdx}?");
            }

            if (s.StripSubtitles)
                args.Add("-sn");
        }

        // Video filtergraph
        var vf = BuildVideoFilterChain(probe, s, encoder);
        if (!string.IsNullOrEmpty(vf))
        {
            args.Add("-vf");
            args.Add(vf);
        }

        // Video encoder & rate control
        args.Add("-c:v");
        args.Add(encoder.FfmpegEncoderName);

        AppendVideoEncoderParams(args, s, encoder, estimate, passNumber, totalPasses, passLogPrefix);

        // Pixel format (if not already set by HDR tonemap filter)
        if (!s.HdrToSdr)
        {
            args.Add("-pix_fmt");
            args.Add(GetPixelFormat(s.BitDepth, encoder));
        }

        // Two-pass flags
        if (totalPasses == 2)
        {
            args.Add("-pass");
            args.Add(passNumber.ToString(CultureInfo.InvariantCulture));
            args.Add("-passlogfile");
            args.Add(passLogPrefix);
        }

        // Pass 1 writes to NUL
        if (totalPasses == 2 && passNumber == 1)
        {
            args.Add("-f");
            args.Add("null");
            args.Add("NUL");
            return args;
        }

        // Audio encoding
        if (s.AudioMode != AudioMode.Mute && probe.AudioStreams.Count > 0)
        {
            if (s.AudioMode == AudioMode.Copy)
            {
                args.Add("-c:a");
                args.Add("copy");
            }
            else
            {
                args.Add("-c:a");
                args.Add(GetAudioEncoderName(s.AudioCodec));
                args.Add("-b:a");
                args.Add($"{s.AudioBitrateKbps}k");

                if (s.AudioChannels == AudioChannelsMode.Stereo)
                {
                    args.Add("-ac");
                    args.Add("2");
                }
                else if (s.AudioChannels == AudioChannelsMode.Mono)
                {
                    args.Add("-ac");
                    args.Add("1");
                }

                if (s.NormalizeAudio)
                {
                    args.Add("-af");
                    args.Add("loudnorm=I=-16:TP=-1.5:LRA=11");
                }

                if (s.AudioCodec == AudioCodec.Opus && s.Container == OutputContainer.Mp4)
                {
                    args.Add("-strict");
                    args.Add("-2");
                }
            }
        }

        if (s.StripMetadata)
        {
            args.Add("-map_metadata");
            args.Add("-1");
        }

        if (s.Container == OutputContainer.Mp4 && s.FastStart)
        {
            args.Add("-movflags");
            args.Add("+faststart");
        }

        args.Add(tempOutputPath);
        return args;
    }

    private static string BuildVideoFilterChain(VideoProbeInfo probe, CompressionSettings s, ResolvedEncoder encoder)
    {
        var filters = new List<string>();

        switch (s.Rotation)
        {
            case RotationMode.Cw90:
                filters.Add("transpose=1");
                break;
            case RotationMode.Ccw90:
                filters.Add("transpose=2");
                break;
            case RotationMode.Rot180:
                filters.Add("transpose=1,transpose=1");
                break;
        }

        if (s.FlipHorizontal) filters.Add("hflip");
        if (s.FlipVertical) filters.Add("vflip");

        if (s.Resolution != ResolutionPreset.Original)
        {
            var (w, h) = BitrateEstimator.ComputeTargetDimensions(probe, s);
            if (s.Resolution == ResolutionPreset.Custom)
            {
                filters.Add($"scale={w}:{h}:flags=lanczos");
            }
            else
            {
                filters.Add($"scale=-2:{h}:flags=lanczos");
            }
        }
        else if (probe.Width % 2 != 0 || probe.Height % 2 != 0)
        {
            filters.Add("scale=trunc(iw/2)*2:trunc(ih/2)*2");
        }

        if (s.FpsMode == FpsMode.Exact)
        {
            filters.Add($"fps={s.TargetFps}");
        }
        else if (s.FpsMode == FpsMode.Cap && probe.Fps > s.TargetFps + 0.5)
        {
            filters.Add($"fps={s.TargetFps}");
        }

        if (s.Denoise == DenoiseLevel.Light)
            filters.Add("hqdn3d=1.5:1.5:6:6");
        else if (s.Denoise == DenoiseLevel.Medium)
            filters.Add("hqdn3d=3.0:3.0:8:8");

        if (s.HdrToSdr)
        {
            filters.Add("zscale=t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,tonemap=tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv,format=yuv420p");
        }

        return string.Join(",", filters);
    }

    private static void AppendVideoEncoderParams(
        List<string> args,
        CompressionSettings s,
        ResolvedEncoder encoder,
        SizeEstimateResult estimate,
        int passNumber,
        int totalPasses,
        string passLogPrefix)
    {
        bool isTargetedBitrate = s.Mode is CompressionMode.TargetSizeMb
            or CompressionMode.TargetPercent
            or CompressionMode.ManualBitrateKbps;

        string enc = encoder.FfmpegEncoderName;

        if (enc is "h264_nvenc" or "hevc_nvenc" or "av1_nvenc")
        {
            args.Add("-preset");
            args.Add(s.Speed switch
            {
                EncodingSpeed.Fastest => "p1",
                EncodingSpeed.Fast => "p2",
                EncodingSpeed.Balanced => "p4",
                EncodingSpeed.Slow => "p6",
                EncodingSpeed.Best => "p7",
                _ => "p4"
            });
            args.Add("-tune");
            args.Add("hq");
            args.Add("-rc");
            args.Add("vbr");
            args.Add("-spatial-aq");
            args.Add("1");
            args.Add("-temporal-aq");
            args.Add("1");
            args.Add("-rc-lookahead");
            args.Add("20");

            if (isTargetedBitrate)
            {
                int vKbps = estimate.TargetVideoBitrateKbps;
                int maxRate = (int)Math.Round(vKbps * 1.45);
                int bufSize = (int)Math.Round(vKbps * 2.0);
                args.Add("-b:v");
                args.Add($"{vKbps}k");
                args.Add("-maxrate");
                args.Add($"{maxRate}k");
                args.Add("-bufsize");
                args.Add($"{bufSize}k");
                args.Add("-multipass");
                args.Add("fullres");
            }
            else
            {
                int cq = MapQualityToCrf(s.QualityLevel, s.VideoCodec);
                args.Add("-cq");
                args.Add(cq.ToString(CultureInfo.InvariantCulture));
                args.Add("-b:v");
                args.Add("0");
            }
            return;
        }

        if (enc is "h264_qsv" or "hevc_qsv" or "av1_qsv")
        {
            args.Add("-preset");
            args.Add(s.Speed switch
            {
                EncodingSpeed.Fastest => "veryfast",
                EncodingSpeed.Fast => "faster",
                EncodingSpeed.Balanced => "medium",
                EncodingSpeed.Slow => "slow",
                EncodingSpeed.Best => "veryslow",
                _ => "medium"
            });
            if (isTargetedBitrate)
            {
                args.Add("-b:v");
                args.Add($"{estimate.TargetVideoBitrateKbps}k");
            }
            else
            {
                args.Add("-global_quality");
                args.Add(MapQualityToCrf(s.QualityLevel, s.VideoCodec).ToString(CultureInfo.InvariantCulture));
            }
            return;
        }

        if (enc is "h264_amf" or "hevc_amf" or "av1_amf")
        {
            args.Add("-quality");
            args.Add(s.Speed is EncodingSpeed.Fastest or EncodingSpeed.Fast ? "speed" : s.Speed == EncodingSpeed.Balanced ? "balanced" : "quality");
            if (isTargetedBitrate)
            {
                args.Add("-rc");
                args.Add("vbr_peak");
                args.Add("-b:v");
                args.Add($"{estimate.TargetVideoBitrateKbps}k");
            }
            else
            {
                int qp = MapQualityToCrf(s.QualityLevel, s.VideoCodec);
                args.Add("-rc");
                args.Add("cqp");
                args.Add("-qp_i");
                args.Add(qp.ToString(CultureInfo.InvariantCulture));
                args.Add("-qp_p");
                args.Add(qp.ToString(CultureInfo.InvariantCulture));
            }
            return;
        }

        if (enc is "libx264" or "libx265")
        {
            args.Add("-preset");
            args.Add(s.Speed switch
            {
                EncodingSpeed.Fastest => "veryfast",
                EncodingSpeed.Fast => "faster",
                EncodingSpeed.Balanced => "medium",
                EncodingSpeed.Slow => "slow",
                EncodingSpeed.Best => "slower",
                _ => "medium"
            });

            if (isTargetedBitrate)
            {
                args.Add("-b:v");
                args.Add($"{estimate.TargetVideoBitrateKbps}k");
                if (enc == "libx265" && totalPasses == 2)
                {
                    args.Add("-x265-params");
                    args.Add($"pass={passNumber}:stats={passLogPrefix}.log:log-level=error");
                }
            }
            else
            {
                args.Add("-crf");
                args.Add(MapQualityToCrf(s.QualityLevel, s.VideoCodec).ToString(CultureInfo.InvariantCulture));
            }
            return;
        }

        if (enc == "libsvtav1")
        {
            args.Add("-preset");
            args.Add(s.Speed switch
            {
                EncodingSpeed.Fastest => "10",
                EncodingSpeed.Fast => "8",
                EncodingSpeed.Balanced => "6",
                EncodingSpeed.Slow => "4",
                EncodingSpeed.Best => "3",
                _ => "6"
            });
            if (isTargetedBitrate)
            {
                args.Add("-b:v");
                args.Add($"{estimate.TargetVideoBitrateKbps}k");
            }
            else
            {
                args.Add("-crf");
                args.Add(MapQualityToCrf(s.QualityLevel, VideoCodec.Av1).ToString(CultureInfo.InvariantCulture));
            }
            return;
        }

        if (enc == "libvpx-vp9")
        {
            args.Add("-cpu-used");
            args.Add(s.Speed switch
            {
                EncodingSpeed.Fastest => "5",
                EncodingSpeed.Fast => "4",
                EncodingSpeed.Balanced => "2",
                EncodingSpeed.Slow => "1",
                EncodingSpeed.Best => "0",
                _ => "2"
            });
            args.Add("-row-mt");
            args.Add("1");
            if (isTargetedBitrate)
            {
                args.Add("-b:v");
                args.Add($"{estimate.TargetVideoBitrateKbps}k");
            }
            else
            {
                args.Add("-b:v");
                args.Add("0");
                args.Add("-crf");
                args.Add(MapQualityToCrf(s.QualityLevel, VideoCodec.Vp9).ToString(CultureInfo.InvariantCulture));
            }
        }
    }

    public static int MapQualityToCrf(int qualityLevel, VideoCodec codec)
    {
        double q = Math.Clamp(qualityLevel, 0, 100) / 100.0;
        return codec switch
        {
            VideoCodec.H264 => (int)Math.Round(40.0 - (q * 24.0)), // 40..16
            VideoCodec.H265 => (int)Math.Round(42.0 - (q * 24.0)), // 42..18
            VideoCodec.Av1 => (int)Math.Round(56.0 - (q * 36.0)),  // 56..20
            VideoCodec.Vp9 => (int)Math.Round(52.0 - (q * 32.0)),  // 52..20
            _ => 26
        };
    }

    private static string GetPixelFormat(BitDepthMode bitDepth, ResolvedEncoder encoder)
    {
        if (bitDepth == BitDepthMode.Bit10)
        {
            return encoder.IsHardware ? "p010le" : "yuv420p10le";
        }
        return "yuv420p";
    }

    private static string GetAudioEncoderName(AudioCodec codec) => codec switch
    {
        AudioCodec.Opus => "libopus",
        AudioCodec.Mp3 => "libmp3lame",
        _ => "aac"
    };

    private static string JoinForDisplay(IReadOnlyList<string> args)
    {
        var sb = new StringBuilder();
        foreach (var arg in args)
        {
            if (sb.Length > 0) sb.Append(' ');
            if (arg.Contains(' ') || arg.Contains('\t') || arg.Length == 0)
                sb.Append('"').Append(arg).Append('"');
            else
                sb.Append(arg);
        }
        return sb.ToString();
    }
}
