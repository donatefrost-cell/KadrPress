using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace KadrPress.App;

public sealed record LaunchPayload(List<string> Files, string? QuickPreset);

internal static class Program
{
    private const string MutexName = @"Local\KadrPress_SingleInstance_v1";
    private const string PipeName = "KadrPress_IPC_v1";

    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        var payload = ParseArgs(args);

        using var mutex = new Mutex(initiallyOwned: true, MutexName, out bool isPrimary);
        if (!isPrimary)
        {
            TrySendToPrimaryInstance(payload);
            return;
        }

        using var form = new MainForm(payload);
        using var cts = new CancellationTokenSource();
        var pipeTask = RunIpcServerAsync(form, cts.Token);

        Application.Run(form);

        cts.Cancel();
        try { pipeTask.Wait(400); } catch { }
    }

    private static LaunchPayload ParseArgs(string[] args)
    {
        var files = new List<string>();
        string? quickPreset = null;

        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (a.Equals("--files-list", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                var listPath = args[++i];
                try
                {
                    if (File.Exists(listPath))
                    {
                        foreach (var line in File.ReadAllLines(listPath, Encoding.UTF8))
                        {
                            var trimmed = line.Trim();
                            if (!string.IsNullOrWhiteSpace(trimmed) && File.Exists(trimmed))
                                files.Add(Path.GetFullPath(trimmed));
                        }
                        try { File.Delete(listPath); } catch { }
                    }
                }
                catch
                {
                    // Ignore malformed temp list
                }
            }
            else if (a.Equals("--file", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                var p = args[++i];
                if (File.Exists(p)) files.Add(Path.GetFullPath(p));
            }
            else if (a.Equals("--quick-preset", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                quickPreset = args[++i];
            }
            else if (!a.StartsWith("--", StringComparison.Ordinal) && File.Exists(a))
            {
                files.Add(Path.GetFullPath(a));
            }
        }

        return new LaunchPayload(files.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), quickPreset);
    }

    private static void TrySendToPrimaryInstance(LaunchPayload payload)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(1500);
            var json = JsonSerializer.Serialize(payload);
            var bytes = Encoding.UTF8.GetBytes(json);
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
        }
        catch
        {
            // Primary instance may be closing
        }
    }

    private static async Task RunIpcServerAsync(MainForm form, CancellationToken ct)
    {
        var pendingFiles = new List<string>();
        string? pendingPreset = null;
        var gate = new object();
        CancellationTokenSource? flushCts = null;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.In,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(ct);

                using var ms = new MemoryStream();
                await server.CopyToAsync(ms, ct);
                var json = Encoding.UTF8.GetString(ms.ToArray());
                var incoming = JsonSerializer.Deserialize<LaunchPayload>(json);
                if (incoming != null)
                {
                    lock (gate)
                    {
                        foreach (var f in incoming.Files)
                        {
                            if (!pendingFiles.Contains(f, StringComparer.OrdinalIgnoreCase))
                                pendingFiles.Add(f);
                        }
                        if (!string.IsNullOrWhiteSpace(incoming.QuickPreset))
                            pendingPreset = incoming.QuickPreset;

                        flushCts?.Cancel();
                        flushCts?.Dispose();
                        flushCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        var token = flushCts.Token;

                        // Coalesce burst multi-select launches from classic shell verbs over 180ms
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                await Task.Delay(180, token);
                                List<string> batch;
                                string? preset;
                                lock (gate)
                                {
                                    batch = new List<string>(pendingFiles);
                                    preset = pendingPreset;
                                    pendingFiles.Clear();
                                    pendingPreset = null;
                                }
                                form.ReceiveIncomingLaunch(batch, preset);
                            }
                            catch (OperationCanceledException) { }
                        }, token);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(100, ct);
            }
        }
    }
}
