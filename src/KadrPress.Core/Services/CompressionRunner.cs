using System.Diagnostics;
using System.Text;
using KadrPress.Core.Models;

namespace KadrPress.Core.Services;

public sealed record CompressionRunResult(
    bool Succeeded,
    bool Cancelled,
    bool FallbackToCpuUsed,
    FinalizeResult? FinalizeResult,
    FfmpegExecutionPlan Plan,
    string? ErrorMessage);

public sealed class CompressionRunner
{
    private readonly FfprobeService _ffprobe;
    private readonly SafeFileFinalizer _finalizer;

    public CompressionRunner(FfprobeService ffprobe, SafeFileFinalizer finalizer)
    {
        _ffprobe = ffprobe;
        _finalizer = finalizer;
    }

    public async Task<CompressionRunResult> RunAsync(
        VideoProbeInfo probe,
        CompressionSettings settings,
        HardwareCapabilities caps,
        FfmpegLocations locations,
        IProgress<EncodingProgress>? progress = null,
        Action<string>? statusMessage = null,
        CancellationToken ct = default)
    {
        if (!locations.IsValid)
            throw new InvalidOperationException("Не найдены ffmpeg.exe или ffprobe.exe.");

        var plan = FfmpegCommandBuilder.Build(probe, settings, caps);
        bool usedCpuFallback = false;

        try
        {
            var tempDir = Path.GetDirectoryName(plan.TempOutputPath);
            if (!string.IsNullOrWhiteSpace(tempDir))
                Directory.CreateDirectory(tempDir);

            var runOk = await ExecutePlanPassesAsync(plan, locations.FfmpegPath!, progress, ct);
            if (!runOk.Success && plan.Compatibility.Encoder.IsHardware && !ct.IsCancellationRequested)
            {
                // Clean up failed temp artifacts and retry cleanly on CPU
                CleanupPlanArtifacts(plan);
                usedCpuFallback = true;
                statusMessage?.Invoke("Аппаратный GPU-энкодер не принял эти параметры — автоматическое переключение на CPU…");

                var cpuSettings = settings.Clone();
                cpuSettings.Acceleration = HardwareAcceleration.CpuOnly;
                plan = FfmpegCommandBuilder.Build(probe, cpuSettings, caps);
                runOk = await ExecutePlanPassesAsync(plan, locations.FfmpegPath!, progress, ct);
            }

            if (ct.IsCancellationRequested)
            {
                CleanupPlanArtifacts(plan);
                return new CompressionRunResult(false, true, usedCpuFallback, null, plan, "Сжатие отменено.");
            }

            if (!runOk.Success)
            {
                CleanupPlanArtifacts(plan);
                return new CompressionRunResult(false, false, usedCpuFallback, null, plan, runOk.ErrorMessage ?? "Ошибка кодирования FFmpeg.");
            }

            var finalized = await _finalizer.FinalizeAsync(
                probe.FilePath,
                plan.TempOutputPath,
                plan.FinalDesiredPath,
                plan.Compatibility.NormalizedSettings,
                locations.FfprobePath!,
                forceReplaceIfLarger: false,
                ct: ct);

            CleanupPassLogs(plan.PassLogPrefix);

            return new CompressionRunResult(
                Succeeded: finalized.Status != FinalizeStatus.ValidationFailed,
                Cancelled: false,
                FallbackToCpuUsed: usedCpuFallback,
                FinalizeResult: finalized,
                Plan: plan,
                ErrorMessage: finalized.Status == FinalizeStatus.ValidationFailed ? finalized.Message : null);
        }
        catch (OperationCanceledException)
        {
            CleanupPlanArtifacts(plan);
            return new CompressionRunResult(false, true, usedCpuFallback, null, plan, "Сжатие отменено.");
        }
        catch (Exception ex)
        {
            CleanupPlanArtifacts(plan);
            return new CompressionRunResult(false, false, usedCpuFallback, null, plan, ex.Message);
        }
    }

    private static async Task<(bool Success, string? ErrorMessage)> ExecutePlanPassesAsync(
        FfmpegExecutionPlan plan,
        string ffmpegPath,
        IProgress<EncodingProgress>? progress,
        CancellationToken ct)
    {
        foreach (var pass in plan.Passes)
        {
            var parser = new FfmpegProgressParser(plan.Estimate.EffectiveDurationSeconds, pass.PassNumber, pass.TotalPasses);
            var psi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            foreach (var arg in pass.Arguments)
                psi.ArgumentList.Add(arg);

            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Не удалось запустить процесс ffmpeg.");
            using var reg = ct.Register(() =>
            {
                try
                {
                    if (!proc.HasExited)
                        proc.Kill(entireProcessTree: true);
                }
                catch
                {
                    // Ignore process kill race
                }
            });

            var stderrBuf = new StringBuilder();
            var stderrTask = Task.Run(async () =>
            {
                while (await proc.StandardError.ReadLineAsync() is { } line)
                {
                    if (!string.IsNullOrWhiteSpace(line))
                        stderrBuf.AppendLine(line);
                }
            }, CancellationToken.None);

            while (await proc.StandardOutput.ReadLineAsync(ct) is { } line)
            {
                var parsed = parser.ParseLine(line);
                if (parsed != null)
                    progress?.Report(parsed);
            }

            await proc.WaitForExitAsync(ct);
            await stderrTask;

            if (proc.ExitCode != 0)
            {
                var err = stderrBuf.ToString().Trim();
                return (false, string.IsNullOrWhiteSpace(err) ? $"FFmpeg завершился с кодом {proc.ExitCode}." : err);
            }
        }

        return (true, null);
    }

    private static void CleanupPlanArtifacts(FfmpegExecutionPlan plan)
    {
        SafeFileFinalizer.TryDeleteFile(plan.TempOutputPath);
        CleanupPassLogs(plan.PassLogPrefix);
    }

    private static void CleanupPassLogs(string prefix)
    {
        if (string.IsNullOrWhiteSpace(prefix)) return;
        try
        {
            var dir = Path.GetDirectoryName(prefix);
            var name = Path.GetFileName(prefix);
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
            foreach (var f in Directory.EnumerateFiles(dir, $"{name}*"))
                SafeFileFinalizer.TryDeleteFile(f);
        }
        catch
        {
            // Ignore cleanup errors
        }
    }
}
