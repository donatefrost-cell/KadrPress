using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using KadrPress.Core.Models;

namespace KadrPress.Core.Services;

public sealed class FfprobeService
{
    public async Task<VideoProbeInfo> ProbeAsync(string ffprobePath, string filePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ffprobePath) || !File.Exists(ffprobePath))
            throw new FileNotFoundException("Не найден ffprobe.exe", ffprobePath);
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            throw new FileNotFoundException("Видеофайл не найден", filePath);

        var psi = new ProcessStartInfo
        {
            FileName = ffprobePath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("quiet");
        psi.ArgumentList.Add("-print_format");
        psi.ArgumentList.Add("json");
        psi.ArgumentList.Add("-show_format");
        psi.ArgumentList.Add("-show_streams");
        psi.ArgumentList.Add(filePath);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Не удалось запустить ffprobe.");
        var jsonTask = proc.StandardOutput.ReadToEndAsync(ct);
        var errTask = proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);

        var json = await jsonTask;
        var err = await errTask;

        if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(json))
            throw new InvalidOperationException($"ffprobe вернул ошибку ({proc.ExitCode}): {err}");

        return ParseFfprobeJson(filePath, new FileInfo(filePath).Length, json);
    }

    public static VideoProbeInfo ParseFfprobeJson(string filePath, long fileSizeBytes, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        double duration = 0;
        string containerFormat = "";
        int formatBitrateKbps = 0;

        if (root.TryGetProperty("format", out var fmt))
        {
            if (fmt.TryGetProperty("duration", out var dProp))
                duration = ParseDouble(dProp);
            if (fmt.TryGetProperty("format_name", out var fProp))
                containerFormat = fProp.GetString() ?? "";
            if (fmt.TryGetProperty("bit_rate", out var bProp))
                formatBitrateKbps = (int)Math.Round(ParseDouble(bProp) / 1000.0);
        }

        int width = 0, height = 0, videoBitrateKbps = 0, subtitleCount = 0;
        double fps = 30.0;
        string videoCodec = "unknown", pixelFormat = "yuv420p";
        bool isHdr = false;
        var audioStreams = new List<AudioStreamInfo>();
        bool foundVideo = false;

        if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
        {
            int audioOrdinal = 0;
            foreach (var st in streams.EnumerateArray())
            {
                var codecType = st.TryGetProperty("codec_type", out var ctProp) ? ctProp.GetString() : "";
                if (codecType == "video" && !foundVideo)
                {
                    // Skip attached cover art pictures
                    if (st.TryGetProperty("disposition", out var disp)
                        && disp.TryGetProperty("attached_pic", out var ap)
                        && ap.ValueKind == JsonValueKind.Number
                        && ap.GetInt32() == 1)
                    {
                        continue;
                    }

                    foundVideo = true;
                    width = st.TryGetProperty("width", out var wProp) ? wProp.GetInt32() : 0;
                    height = st.TryGetProperty("height", out var hProp) ? hProp.GetInt32() : 0;
                    videoCodec = st.TryGetProperty("codec_name", out var cnProp) ? (cnProp.GetString() ?? "unknown") : "unknown";
                    pixelFormat = st.TryGetProperty("pix_fmt", out var pfProp) ? (pfProp.GetString() ?? "yuv420p") : "yuv420p";

                    if (st.TryGetProperty("bit_rate", out var vbProp))
                        videoBitrateKbps = (int)Math.Round(ParseDouble(vbProp) / 1000.0);

                    if (duration <= 0 && st.TryGetProperty("duration", out var sdProp))
                        duration = ParseDouble(sdProp);

                    var fpsStr = st.TryGetProperty("avg_frame_rate", out var afr) ? afr.GetString() : null;
                    if (string.IsNullOrWhiteSpace(fpsStr) || fpsStr == "0/0")
                        fpsStr = st.TryGetProperty("r_frame_rate", out var rfr) ? rfr.GetString() : null;
                    fps = ParseFraction(fpsStr);

                    var transfer = st.TryGetProperty("color_transfer", out var trProp) ? trProp.GetString() : null;
                    var primaries = st.TryGetProperty("color_primaries", out var cpProp) ? cpProp.GetString() : null;
                    isHdr = transfer is "smpte2084" or "arib-std-b67" || primaries == "bt2020";
                }
                else if (codecType == "audio")
                {
                    var aCodec = st.TryGetProperty("codec_name", out var acProp) ? (acProp.GetString() ?? "audio") : "audio";
                    var channels = st.TryGetProperty("channels", out var chProp) ? chProp.GetInt32() : 2;
                    var aBitrate = st.TryGetProperty("bit_rate", out var abProp) ? (int)Math.Round(ParseDouble(abProp) / 1000.0) : 0;
                    string? lang = null;
                    string? title = null;
                    if (st.TryGetProperty("tags", out var tags))
                    {
                        if (tags.TryGetProperty("language", out var lProp)) lang = lProp.GetString();
                        if (tags.TryGetProperty("title", out var tProp)) title = tProp.GetString();
                    }
                    audioStreams.Add(new AudioStreamInfo(audioOrdinal++, aCodec, channels, aBitrate, lang, title));
                }
                else if (codecType == "subtitle")
                {
                    subtitleCount++;
                }
            }
        }

        if (!foundVideo || width <= 0 || height <= 0)
            throw new InvalidOperationException("В файле не обнаружена корректная видеодорожка.");

        if (videoBitrateKbps <= 0 && duration > 0 && fileSizeBytes > 0)
        {
            int totalKbps = formatBitrateKbps > 0
                ? formatBitrateKbps
                : (int)Math.Round((fileSizeBytes * 8.0 / 1000.0) / duration);
            int sumAudio = audioStreams.Sum(a => a.BitrateKbps);
            videoBitrateKbps = Math.Max(64, totalKbps - sumAudio);
        }

        return new VideoProbeInfo(
            FilePath: filePath,
            FileName: Path.GetFileName(filePath),
            FileSizeBytes: fileSizeBytes,
            DurationSeconds: Math.Max(0.1, duration),
            Width: width,
            Height: height,
            Fps: fps > 0 ? Math.Round(fps, 2) : 30.0,
            VideoCodec: videoCodec,
            VideoBitrateKbps: videoBitrateKbps,
            PixelFormat: pixelFormat,
            IsHdr: isHdr,
            ContainerFormat: containerFormat,
            AudioStreams: audioStreams,
            SubtitleStreamCount: subtitleCount);
    }

    public async Task<(bool IsValid, string? ErrorMessage)> VerifyEncodedFileAsync(string ffprobePath, string outputPath, CancellationToken ct = default)
    {
        if (!File.Exists(outputPath))
            return (false, "Выходной файл не создан.");

        var fi = new FileInfo(outputPath);
        if (fi.Length < 512)
            return (false, "Выходной файл пуст или повреждён.");

        try
        {
            var probe = await ProbeAsync(ffprobePath, outputPath, ct);
            if (probe.DurationSeconds <= 0 || probe.Width <= 0 || probe.Height <= 0)
                return (false, "Сжатый файл не прошёл проверку целостности ffprobe.");
            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static double ParseDouble(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var d))
            return d;
        if (el.ValueKind == JsonValueKind.String && double.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var ds))
            return ds;
        return 0;
    }

    private static double ParseFraction(string? fraction)
    {
        if (string.IsNullOrWhiteSpace(fraction)) return 30.0;
        var parts = fraction.Split('/');
        if (parts.Length == 2
            && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var num)
            && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var den)
            && den > 0)
        {
            return num / den;
        }
        if (double.TryParse(fraction, NumberStyles.Float, CultureInfo.InvariantCulture, out var single) && single > 0)
            return single;
        return 30.0;
    }
}
