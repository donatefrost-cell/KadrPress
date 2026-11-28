using System.Globalization;

namespace KadrPress.Core.Services;

public sealed record EncodingProgress(
    double Percent,
    int PassNumber,
    int TotalPasses,
    long CurrentSizeBytes,
    double SpeedMultiplier,
    double Fps,
    double OutTimeSeconds,
    double? EtaSeconds);

public sealed class FfmpegProgressParser
{
    private readonly double _totalDurationSeconds;
    private readonly int _passNumber;
    private readonly int _totalPasses;

    private long _outTimeUs;
    private long _totalSizeBytes;
    private double _speedMultiplier;
    private double _fps;

    public FfmpegProgressParser(double totalDurationSeconds, int passNumber = 1, int totalPasses = 1)
    {
        _totalDurationSeconds = Math.Max(0.1, totalDurationSeconds);
        _passNumber = Math.Max(1, passNumber);
        _totalPasses = Math.Max(1, totalPasses);
    }

    public EncodingProgress? ParseLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return null;

        var eq = line.IndexOf('=');
        if (eq <= 0)
            return null;

        var key = line[..eq].Trim();
        var val = line[(eq + 1)..].Trim();

        switch (key)
        {
            case "out_time_us":
                if (long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var us) && us >= 0)
                    _outTimeUs = us;
                return null;

            case "out_time_ms":
                // Note: ffmpeg's out_time_ms key actually reports microseconds in many builds; prefer out_time_us when present
                if (_outTimeUs == 0 && long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms) && ms >= 0)
                    _outTimeUs = ms;
                return null;

            case "total_size":
                if (long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sz) && sz >= 0)
                    _totalSizeBytes = sz;
                return null;

            case "fps":
                if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && f >= 0)
                    _fps = f;
                return null;

            case "speed":
                var cleanSpeed = val.TrimEnd('x', 'X', ' ');
                if (double.TryParse(cleanSpeed, NumberStyles.Float, CultureInfo.InvariantCulture, out var spd) && spd >= 0)
                    _speedMultiplier = spd;
                return null;

            case "progress":
            {
                double outSec = _outTimeUs / 1_000_000.0;
                double passFraction = val.Equals("end", StringComparison.OrdinalIgnoreCase)
                    ? 1.0
                    : Math.Clamp(outSec / _totalDurationSeconds, 0.0, 0.995);

                double globalPercent;
                if (_totalPasses == 2)
                {
                    // Pass 1 takes 0..35%, Pass 2 takes 35..100%
                    globalPercent = _passNumber == 1
                        ? passFraction * 35.0
                        : 35.0 + (passFraction * 65.0);
                }
                else
                {
                    globalPercent = passFraction * 100.0;
                }

                double? eta = null;
                if (_speedMultiplier > 0.01 && !val.Equals("end", StringComparison.OrdinalIgnoreCase))
                {
                    double remainingMediaSec = Math.Max(0, _totalDurationSeconds - outSec);
                    eta = remainingMediaSec / _speedMultiplier;
                    if (_totalPasses == 2 && _passNumber == 1)
                        eta += _totalDurationSeconds / Math.Max(0.5, _speedMultiplier);
                }
                else if (val.Equals("end", StringComparison.OrdinalIgnoreCase) && _passNumber == _totalPasses)
                {
                    eta = 0;
                }

                return new EncodingProgress(
                    Percent: Math.Round(Math.Clamp(globalPercent, 0.0, 100.0), 1),
                    PassNumber: _passNumber,
                    TotalPasses: _totalPasses,
                    CurrentSizeBytes: _totalSizeBytes,
                    SpeedMultiplier: Math.Round(_speedMultiplier, 2),
                    Fps: Math.Round(_fps, 1),
                    OutTimeSeconds: Math.Round(outSec, 2),
                    EtaSeconds: eta.HasValue ? Math.Round(eta.Value, 1) : null);
            }

            default:
                return null;
        }
    }
}
