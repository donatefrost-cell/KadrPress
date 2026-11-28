namespace KadrPress.Core.Models;

public sealed record AudioStreamInfo(
    int Index,
    string Codec,
    int Channels,
    int BitrateKbps,
    string? Language,
    string? Title);

public sealed record VideoProbeInfo(
    string FilePath,
    string FileName,
    long FileSizeBytes,
    double DurationSeconds,
    int Width,
    int Height,
    double Fps,
    string VideoCodec,
    int VideoBitrateKbps,
    string PixelFormat,
    bool IsHdr,
    string ContainerFormat,
    IReadOnlyList<AudioStreamInfo> AudioStreams,
    int SubtitleStreamCount)
{
    public int? PrimaryAudioBitrateKbps => AudioStreams.Count > 0 && AudioStreams[0].BitrateKbps > 0
        ? AudioStreams[0].BitrateKbps
        : null;
}
