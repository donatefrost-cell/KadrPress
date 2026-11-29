using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using KadrPress.Core.Services;

namespace KadrPress.App.Services;

public sealed class LocalMediaServer : IDisposable
{
    private readonly HttpListener _listener;
    private readonly string _token;
    private readonly ConcurrentDictionary<string, string> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte[]> _thumbCache = new();
    private readonly CancellationTokenSource _cts = new();
    private string? _ffmpegPath;

    public LocalMediaServer()
    {
        int port = FindFreePort();
        BaseUrl = $"http://127.0.0.1:{port}";
        _token = Guid.NewGuid().ToString("N");
        _listener = new HttpListener();
        _listener.Prefixes.Add($"{BaseUrl}/");
        _listener.Start();
        _ = Task.Run(ListenLoopAsync);
    }

    public string BaseUrl { get; }
    public string Token => _token;

    public void SetFfmpegPath(string? ffmpegPath) => _ffmpegPath = ffmpegPath;

    public void RegisterFile(string id, string filePath)
    {
        _files[id] = filePath;
    }

    public void UnregisterFile(string id)
    {
        _files.TryRemove(id, out _);
        var prefix = $"{id}_";
        foreach (var key in _thumbCache.Keys)
        {
            if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                _thumbCache.TryRemove(key, out _);
        }
    }

    public string GetMediaUrl(string id) => $"{BaseUrl}/media?id={Uri.EscapeDataString(id)}&token={_token}";
    public string GetThumbUrl(string id, double seconds) =>
        $"{BaseUrl}/thumb?id={Uri.EscapeDataString(id)}&t={seconds.ToString("0.##", CultureInfo.InvariantCulture)}&token={_token}";

    private async Task ListenLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            HttpListenerContext? ctx = null;
            try
            {
                ctx = await _listener.GetContextAsync();
                _ = Task.Run(() => HandleRequestAsync(ctx));
            }
            catch
            {
                if (_cts.IsCancellationRequested) break;
            }
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var resp = ctx.Response;
        try
        {
            var token = req.QueryString["token"];
            if (!string.Equals(token, _token, StringComparison.Ordinal))
            {
                resp.StatusCode = 403;
                resp.Close();
                return;
            }

            var id = req.QueryString["id"] ?? "";
            if (!_files.TryGetValue(id, out var filePath) || !File.Exists(filePath))
            {
                resp.StatusCode = 404;
                resp.Close();
                return;
            }

            var path = req.Url?.AbsolutePath ?? "";
            if (path.Equals("/thumb", StringComparison.OrdinalIgnoreCase))
            {
                await HandleThumbAsync(req, resp, id, filePath);
                return;
            }

            if (path.Equals("/media", StringComparison.OrdinalIgnoreCase))
            {
                await HandleMediaStreamAsync(req, resp, filePath);
                return;
            }

            resp.StatusCode = 404;
            resp.Close();
        }
        catch
        {
            try { resp.Abort(); } catch { }
        }
    }

    private async Task HandleThumbAsync(HttpListenerRequest req, HttpListenerResponse resp, string id, string filePath)
    {
        if (!double.TryParse(req.QueryString["t"], NumberStyles.Float, CultureInfo.InvariantCulture, out var t))
            t = 0.0;
        t = Math.Max(0.0, t);

        var cacheKey = $"{id}_{Math.Round(t, 1):0.0}";
        if (!_thumbCache.TryGetValue(cacheKey, out var jpegBytes))
        {
            if (string.IsNullOrWhiteSpace(_ffmpegPath) || !File.Exists(_ffmpegPath))
            {
                resp.StatusCode = 503;
                resp.Close();
                return;
            }

            var psi = new ProcessStartInfo
            {
                FileName = _ffmpegPath,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-hide_banner");
            psi.ArgumentList.Add("-loglevel");
            psi.ArgumentList.Add("error");
            psi.ArgumentList.Add("-ss");
            psi.ArgumentList.Add(t.ToString("0.###", CultureInfo.InvariantCulture));
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add(filePath);
            psi.ArgumentList.Add("-frames:v");
            psi.ArgumentList.Add("1");
            psi.ArgumentList.Add("-vf");
            psi.ArgumentList.Add("scale=960:-2");
            psi.ArgumentList.Add("-f");
            psi.ArgumentList.Add("image2");
            psi.ArgumentList.Add("-vcodec");
            psi.ArgumentList.Add("mjpeg");
            psi.ArgumentList.Add("-q:v");
            psi.ArgumentList.Add("4");
            psi.ArgumentList.Add("pipe:1");

            using var proc = Process.Start(psi);
            if (proc == null)
            {
                resp.StatusCode = 500;
                resp.Close();
                return;
            }

            using var thumbCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            thumbCts.CancelAfter(TimeSpan.FromSeconds(10));

            using var ms = new MemoryStream();
            var stderrTask = proc.StandardError.ReadToEndAsync(thumbCts.Token);
            try
            {
                await proc.StandardOutput.BaseStream.CopyToAsync(ms, thumbCts.Token);
                await proc.WaitForExitAsync(thumbCts.Token);
                await stderrTask;
            }
            catch (OperationCanceledException) when (!_cts.IsCancellationRequested)
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                resp.StatusCode = 504;
                resp.Close();
                return;
            }

            jpegBytes = ms.ToArray();
            if (jpegBytes.Length > 0)
            {
                if (_thumbCache.Count > 120) _thumbCache.Clear();
                _thumbCache[cacheKey] = jpegBytes;
            }
        }

        if (jpegBytes.Length == 0)
        {
            resp.StatusCode = 404;
            resp.Close();
            return;
        }

        resp.ContentType = "image/jpeg";
        resp.ContentLength64 = jpegBytes.Length;
        resp.AddHeader("Cache-Control", "max-age=60");
        try
        {
            await resp.OutputStream.WriteAsync(jpegBytes, _cts.Token);
            resp.Close();
        }
        catch (Exception ex) when (ex is HttpListenerException or IOException or OperationCanceledException)
        {
            // Client navigated away or canceled request
        }
    }

    private async Task HandleMediaStreamAsync(HttpListenerRequest req, HttpListenerResponse resp, string filePath)
    {
        const int StreamBufferBytes = 262144;
        var fi = new FileInfo(filePath);
        long total = fi.Length;
        var range = HttpRangeHelper.Parse(
            req.Headers["Range"],
            total,
            HttpRangeHelper.DefaultMaxOpenEndedChunkBytes);

        resp.ContentType = GetMimeType(Path.GetExtension(filePath));
        resp.AddHeader("Accept-Ranges", "bytes");
        resp.AddHeader("Access-Control-Allow-Origin", "*");
        resp.AddHeader("Cache-Control", "no-store");

        if (range.IsUnsatisfiable)
        {
            resp.StatusCode = 416;
            resp.AddHeader("Content-Range", $"bytes */{total}");
            resp.Close();
            return;
        }

        long length = total == 0 ? 0 : Math.Max(0, range.End - range.Start + 1);

        if (range.IsPartial)
        {
            resp.StatusCode = 206;
            resp.AddHeader("Content-Range", $"bytes {range.Start}-{range.End}/{total}");
        }
        else
        {
            resp.StatusCode = 200;
        }
        resp.ContentLength64 = length;

        if (string.Equals(req.HttpMethod, "HEAD", StringComparison.OrdinalIgnoreCase) || length == 0)
        {
            resp.Close();
            return;
        }

        await using var fs = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            StreamBufferBytes,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (range.Start > 0)
            fs.Seek(range.Start, SeekOrigin.Begin);

        byte[] buffer = ArrayPool<byte>.Shared.Rent(StreamBufferBytes);
        try
        {
            long remaining = length;
            while (remaining > 0 && !_cts.IsCancellationRequested)
            {
                int toRead = (int)Math.Min(buffer.Length, remaining);
                int read = await fs.ReadAsync(buffer.AsMemory(0, toRead), _cts.Token);
                if (read <= 0) break;
                await resp.OutputStream.WriteAsync(buffer.AsMemory(0, read), _cts.Token);
                remaining -= read;
            }
            resp.Close();
        }
        catch (Exception ex) when (ex is HttpListenerException or IOException or OperationCanceledException)
        {
            // Normal when WebView2 aborts a range request during seeking
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static string GetMimeType(string ext) => ext.ToLowerInvariant() switch
    {
        ".mp4" or ".m4v" => "video/mp4",
        ".webm" => "video/webm",
        ".ogv" => "video/ogg",
        ".mov" => "video/quicktime",
        ".mkv" => "video/x-matroska",
        ".avi" => "video/x-msvideo",
        _ => "application/octet-stream"
    };

    private static int FindFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        try { _listener.Close(); } catch { }
        _cts.Dispose();
    }
}
