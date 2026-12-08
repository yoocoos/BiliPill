using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;

namespace BiliPill.Services;

/// <summary>
/// Ultra-lightweight loopback HTTP/1.1 streaming proxy using TcpListener (no admin rights required).
/// Injects Bilibili Referer/User-Agent/Cookie and normalizes Content-Type to audio/mp4 so Windows Media Foundation
/// streams DASH .m4s audio directly with minimal memory overhead.
/// </summary>
public class LocalAudioProxy : IDisposable
{
    private readonly TcpListener _listener;
    private readonly HttpClient _http;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<string, StreamTarget> _targets = new();

    public int Port { get; }

    private sealed record StreamTarget(List<string> Urls, string CookieHeader);

    public LocalAudioProxy()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            AutomaticDecompression = DecompressionMethods.None,
            UseCookies = false
        };
        _http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(25)
        };

        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;

        _ = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    public string RegisterTrack(List<string> candidateUrls, string cookieHeader)
    {
        // Keep dictionary tiny: clear older entries when switching tracks
        while (_targets.Count > 4)
        {
            var oldest = _targets.Keys.FirstOrDefault();
            if (oldest != null) _targets.TryRemove(oldest, out _);
            else break;
        }

        var token = Guid.NewGuid().ToString("N");
        _targets[token] = new StreamTarget(candidateUrls, cookieHeader);
        return $"http://127.0.0.1:{Port}/stream/{token}.m4a";
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Keep listening
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            client.NoDelay = true;
            using var netStream = client.GetStream();
            var headerLines = await ReadHttpRequestHeadersAsync(netStream, ct);
            if (headerLines.Count == 0)
                return;

            var requestLineParts = headerLines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (requestLineParts.Length < 2)
                return;

            var method = requestLineParts[0].ToUpperInvariant();
            var path = requestLineParts[1];
            if (!path.StartsWith("/stream/", StringComparison.OrdinalIgnoreCase))
            {
                await WriteSimpleErrorAsync(netStream, "404 Not Found", ct);
                return;
            }

            var tokenPart = path["/stream/".Length..];
            var dotIdx = tokenPart.IndexOf('.');
            var token = dotIdx >= 0 ? tokenPart[..dotIdx] : tokenPart;

            if (!_targets.TryGetValue(token, out var target) || target.Urls.Count == 0)
            {
                await WriteSimpleErrorAsync(netStream, "404 Not Found", ct);
                return;
            }

            string? rangeHeader = null;
            for (int i = 1; i < headerLines.Count; i++)
            {
                var line = headerLines[i];
                var colon = line.IndexOf(':');
                if (colon > 0)
                {
                    var name = line[..colon].Trim();
                    if (name.Equals("Range", StringComparison.OrdinalIgnoreCase))
                    {
                        rangeHeader = line[(colon + 1)..].Trim();
                        break;
                    }
                }
            }

            HttpResponseMessage? upstreamResp = null;
            foreach (var upstreamUrl in target.Urls)
            {
                try
                {
                    var upReq = new HttpRequestMessage(
                        method == "HEAD" ? HttpMethod.Head : HttpMethod.Get,
                        upstreamUrl);
                    upReq.Headers.TryAddWithoutValidation("User-Agent", BiliApiService.DefaultUserAgent);
                    upReq.Headers.TryAddWithoutValidation("Referer", "https://www.bilibili.com/");
                    if (!string.IsNullOrWhiteSpace(target.CookieHeader))
                        upReq.Headers.TryAddWithoutValidation("Cookie", target.CookieHeader);
                    if (!string.IsNullOrWhiteSpace(rangeHeader))
                        upReq.Headers.TryAddWithoutValidation("Range", rangeHeader);

                    var resp = await _http.SendAsync(upReq, HttpCompletionOption.ResponseHeadersRead, ct);
                    if ((int)resp.StatusCode is >= 200 and < 300)
                    {
                        upstreamResp = resp;
                        break;
                    }
                    resp.Dispose();
                }
                catch
                {
                    // Try next backup CDN URL.
                }
            }

            if (upstreamResp == null)
            {
                await WriteSimpleErrorAsync(netStream, "502 Bad Gateway", ct);
                return;
            }

            using (upstreamResp)
            {
                var sb = new StringBuilder();
                var statusCode = (int)upstreamResp.StatusCode;
                var reason = upstreamResp.ReasonPhrase ?? (statusCode == 206 ? "Partial Content" : "OK");
                sb.Append($"HTTP/1.1 {statusCode} {reason}\r\n");
                sb.Append("Content-Type: audio/mp4\r\n");
                sb.Append("Accept-Ranges: bytes\r\n");
                sb.Append("Connection: close\r\n");

                if (upstreamResp.Content.Headers.ContentLength.HasValue)
                    sb.Append($"Content-Length: {upstreamResp.Content.Headers.ContentLength.Value}\r\n");

                if (upstreamResp.Content.Headers.ContentRange != null)
                    sb.Append($"Content-Range: {upstreamResp.Content.Headers.ContentRange}\r\n");

                sb.Append("\r\n");
                var respHeaderBytes = Encoding.ASCII.GetBytes(sb.ToString());
                await netStream.WriteAsync(respHeaderBytes, ct);

                if (method != "HEAD")
                {
                    await using var upstreamStream = await upstreamResp.Content.ReadAsStreamAsync(ct);
                    await upstreamStream.CopyToAsync(netStream, 32768, ct);
                }

                await netStream.FlushAsync(ct);
            }
        }
    }

    private static async Task<List<string>> ReadHttpRequestHeadersAsync(NetworkStream stream, CancellationToken ct)
    {
        var lines = new List<string>();
        var buffer = new byte[4096];
        var ms = new MemoryStream();
        int matched = 0;

        while (ms.Length < 16384)
        {
            var single = new byte[1];
            int n = await stream.ReadAsync(single, ct);
            if (n == 0) break;

            ms.WriteByte(single[0]);
            byte b = single[0];
            if ((matched == 0 || matched == 2) && b == '\r') matched++;
            else if ((matched == 1 || matched == 3) && b == '\n') matched++;
            else matched = (b == '\r') ? 1 : 0;

            if (matched == 4) break;
        }

        var text = Encoding.ASCII.GetString(ms.ToArray());
        foreach (var raw in text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
            lines.Add(raw);

        return lines;
    }

    private static async Task WriteSimpleErrorAsync(NetworkStream stream, string status, CancellationToken ct)
    {
        var bytes = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        try
        {
            await stream.WriteAsync(bytes, ct);
            await stream.FlushAsync(ct);
        }
        catch
        {
            // Ignore broken pipe
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        _http.Dispose();
        _cts.Dispose();
    }
}
