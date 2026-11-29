namespace KadrPress.Core.Services;

public readonly record struct ByteRangeResult(
    long Start,
    long End,
    bool IsPartial,
    bool IsUnsatisfiable);

/// <summary>
/// Parses HTTP Range headers and caps open-ended streams into chunked 206 responses
/// so Chromium/WebView2 can seek cleanly without abort stalls on huge files.
/// </summary>
public static class HttpRangeHelper
{
    public const long DefaultMaxOpenEndedChunkBytes = 4L * 1024 * 1024;

    public static ByteRangeResult Parse(
        string? rangeHeader,
        long totalLength,
        long maxOpenEndedChunkBytes = DefaultMaxOpenEndedChunkBytes)
    {
        if (totalLength <= 0)
            return new ByteRangeResult(0, -1, false, false);

        if (string.IsNullOrWhiteSpace(rangeHeader) ||
            !rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            return new ByteRangeResult(0, totalLength - 1, false, false);
        }

        var spec = rangeHeader["bytes=".Length..].Split(',')[0].Trim();
        var parts = spec.Split('-');
        if (parts.Length != 2)
            return new ByteRangeResult(0, totalLength - 1, false, false);

        // Suffix range: bytes=-512
        if (string.IsNullOrWhiteSpace(parts[0]))
        {
            if (!long.TryParse(parts[1], out var suffix) || suffix <= 0)
                return new ByteRangeResult(0, 0, true, true);

            long start = Math.Max(0, totalLength - suffix);
            return new ByteRangeResult(start, totalLength - 1, true, false);
        }

        if (!long.TryParse(parts[0], out var parsedStart))
            return new ByteRangeResult(0, totalLength - 1, false, false);

        if (parsedStart < 0 || parsedStart >= totalLength)
            return new ByteRangeResult(0, 0, true, true);

        // Open-ended range: bytes=start-
        if (string.IsNullOrWhiteSpace(parts[1]))
        {
            long end = maxOpenEndedChunkBytes > 0
                ? Math.Min(totalLength - 1, parsedStart + maxOpenEndedChunkBytes - 1)
                : totalLength - 1;
            return new ByteRangeResult(parsedStart, end, true, false);
        }

        if (!long.TryParse(parts[1], out var parsedEnd))
            return new ByteRangeResult(0, totalLength - 1, false, false);

        if (parsedEnd < parsedStart)
            return new ByteRangeResult(0, 0, true, true);

        long clampedEnd = Math.Min(totalLength - 1, parsedEnd);
        return new ByteRangeResult(parsedStart, clampedEnd, true, false);
    }
}
