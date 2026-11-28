using System.Text.Json;
using System.Text.Json.Serialization;

namespace KadrPress.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CompressionMode
{
    TargetSizeMb,
    QualityCrf,
    TargetPercent,
    ManualBitrateKbps
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum HardwareAcceleration
{
    AutoGpu,
    CpuOnly
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum VideoCodec
{
    H264,
    H265,
    Av1,
    Vp9
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum OutputContainer
{
    Mp4,
    Mkv,
    Webm
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum EncodingSpeed
{
    Fastest,
    Fast,
    Balanced,
    Slow,
    Best
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ResolutionPreset
{
    Original,
    P2160,
    P1440,
    P1080,
    P720,
    P480,
    P360,
    Custom
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FpsMode
{
    Original,
    Cap,
    Exact
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BitDepthMode
{
    Bit8,
    Bit10
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AudioMode
{
    Encode,
    Copy,
    Mute
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AudioCodec
{
    Aac,
    Opus,
    Mp3
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AudioChannelsMode
{
    Original,
    Stereo,
    Mono
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RotationMode
{
    None,
    Cw90,
    Ccw90,
    Rot180
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DenoiseLevel
{
    Off,
    Light,
    Medium
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum OutputAction
{
    SaveCopy,
    ReplaceOriginal
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum OutputFolderMode
{
    DedicatedFolder,
    CustomFolder,
    SameFolder
}

public sealed class CompressionSettings
{
    public CompressionMode Mode { get; set; } = CompressionMode.QualityCrf;
    public double TargetSizeMb { get; set; } = 24.5;
    public int TargetPercent { get; set; } = 35;
    public int ManualBitrateKbps { get; set; } = 2500;
    public int QualityLevel { get; set; } = 72; // 0 = max compression, 100 = near-lossless

    public HardwareAcceleration Acceleration { get; set; } = HardwareAcceleration.AutoGpu;
    public VideoCodec VideoCodec { get; set; } = VideoCodec.H265;
    public OutputContainer Container { get; set; } = OutputContainer.Mp4;
    public EncodingSpeed Speed { get; set; } = EncodingSpeed.Balanced;

    public ResolutionPreset Resolution { get; set; } = ResolutionPreset.Original;
    public int? CustomWidth { get; set; }
    public int? CustomHeight { get; set; }
    public bool PreventUpscale { get; set; } = true;

    public FpsMode FpsMode { get; set; } = FpsMode.Original;
    public int TargetFps { get; set; } = 30;
    public BitDepthMode BitDepth { get; set; } = BitDepthMode.Bit8;
    public bool HdrToSdr { get; set; }
    public bool FastStart { get; set; } = true;

    public AudioMode AudioMode { get; set; } = AudioMode.Encode;
    public AudioCodec AudioCodec { get; set; } = AudioCodec.Aac;
    public int AudioBitrateKbps { get; set; } = 128;
    public AudioChannelsMode AudioChannels { get; set; } = AudioChannelsMode.Stereo;
    public bool NormalizeAudio { get; set; }
    public int AudioStreamIndex { get; set; }

    public double? TrimStartSeconds { get; set; }
    public double? TrimEndSeconds { get; set; }
    public RotationMode Rotation { get; set; } = RotationMode.None;
    public bool FlipHorizontal { get; set; }
    public bool FlipVertical { get; set; }
    public DenoiseLevel Denoise { get; set; } = DenoiseLevel.Off;
    public bool StripMetadata { get; set; }
    public bool StripSubtitles { get; set; }

    public OutputAction OutputAction { get; set; } = OutputAction.SaveCopy;
    public string CopySuffix { get; set; } = "_compressed";
    public OutputFolderMode OutputFolderMode { get; set; } = OutputFolderMode.DedicatedFolder;
    public string CustomOutputFolder { get; set; } = "";
    public bool RecycleOriginalOnReplace { get; set; } = true;
    public bool AutoCopyToClipboard { get; set; }

    private static readonly JsonSerializerOptions CloneOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public CompressionSettings Clone()
    {
        var json = JsonSerializer.Serialize(this, CloneOptions);
        return JsonSerializer.Deserialize<CompressionSettings>(json, CloneOptions) ?? new CompressionSettings();
    }
}
