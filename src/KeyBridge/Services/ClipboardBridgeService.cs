using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace KeyBridge.Services;

public sealed class ClipboardBridgeService : IDisposable
{
    private readonly DiagnosticLogger _log;
    private readonly Func<string?> _getClipboardText;
    private readonly Action<string> _setClipboardText;
    private readonly object _gate = new();

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private string _token = string.Empty;
    private int _port = 52817;

    public event Action<int>? ClipboardReceivedFromNetwork;

    public ClipboardBridgeService(
        DiagnosticLogger log,
        Func<string?> getClipboardText,
        Action<string> setClipboardText)
    {
        _log = log;
        _getClipboardText = getClipboardText;
        _setClipboardText = setClipboardText;
    }

    public bool IsLanBridgeRunning => _listener != null;
    public int ActivePort => _port;

    public void ConfigureLanBridge(bool enabled, int port, string token)
    {
        lock (_gate)
        {
            StopLocked();
            if (!enabled) return;

            _port = port is > 1024 and < 65535 ? port : 52817;
            _token = token ?? string.Empty;

            try
            {
                _listener = new TcpListener(IPAddress.Any, _port);
                _listener.Start();
                _cts = new CancellationTokenSource();
                var ct = _cts.Token;
                _ = Task.Run(() => AcceptLoopAsync(_listener, ct), ct);
                _log.Info("Clipboard", $"LAN Clipboard Bridge listening on port {_port}.");
            }
            catch (Exception ex)
            {
                _log.Error("Clipboard", $"Failed to start LAN Clipboard Bridge on port {_port}: {ex.Message}");
                StopLocked();
            }
        }
    }

    public static IReadOnlyList<string> GetLanIpAddresses()
    {
        var ips = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                    {
                        ips.Add(ua.Address.ToString());
                    }
                }
            }
        }
        catch
        {
            // Ignore network enumeration issues.
        }
        return ips;
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                {
                    _log.Warn("Clipboard", $"LAN accept error: {ex.Message}");
                }
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            client.ReceiveTimeout = 5000;
            client.SendTimeout = 5000;
            using var stream = client.GetStream();

            var headerBuffer = new byte[8192];
            int totalRead = 0;
            int headerEndIndex = -1;

            while (totalRead < headerBuffer.Length)
            {
                int read = await stream.ReadAsync(headerBuffer.AsMemory(totalRead, headerBuffer.Length - totalRead), ct).ConfigureAwait(false);
                if (read <= 0) break;
                totalRead += read;
                headerEndIndex = FindHeaderEnd(headerBuffer, totalRead);
                if (headerEndIndex >= 0) break;
            }

            if (headerEndIndex < 0)
            {
                await WriteHttpResponseAsync(stream, 400, "Bad Request", ct).ConfigureAwait(false);
                return;
            }

            string headerText = Encoding.UTF8.GetString(headerBuffer, 0, headerEndIndex);
            var lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0)
            {
                await WriteHttpResponseAsync(stream, 400, "Bad Request", ct).ConfigureAwait(false);
                return;
            }

            var reqParts = lines[0].Split(' ');
            if (reqParts.Length < 2)
            {
                await WriteHttpResponseAsync(stream, 400, "Bad Request", ct).ConfigureAwait(false);
                return;
            }

            string method = reqParts[0].ToUpperInvariant();
            string rawTarget = reqParts[1];
            string path = rawTarget;
            string? queryToken = null;
            int qIdx = rawTarget.IndexOf('?');
            if (qIdx >= 0)
            {
                path = rawTarget[..qIdx];
                var qs = rawTarget[(qIdx + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries);
                foreach (var pair in qs)
                {
                    var kv = pair.Split('=', 2);
                    if (kv.Length == 2 && kv[0].Equals("token", StringComparison.OrdinalIgnoreCase))
                    {
                        queryToken = Uri.UnescapeDataString(kv[1]);
                    }
                }
            }

            string? headerToken = null;
            int contentLength = 0;
            foreach (var line in lines.Skip(1))
            {
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                var key = line[..colon].Trim();
                var val = line[(colon + 1)..].Trim();
                if (key.Equals("X-KeyBridge-Token", StringComparison.OrdinalIgnoreCase))
                {
                    headerToken = val;
                }
                else if (key.Equals("Authorization", StringComparison.OrdinalIgnoreCase) && val.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                {
                    headerToken = val[7..].Trim();
                }
                else if (key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    int.TryParse(val, out contentLength);
                }
            }

            var providedToken = headerToken ?? queryToken;
            if (string.IsNullOrEmpty(_token) || !string.Equals(providedToken, _token, StringComparison.Ordinal))
            {
                await WriteHttpResponseAsync(stream, 401, "Unauthorized", ct).ConfigureAwait(false);
                return;
            }

            if (!path.Equals("/clipboard", StringComparison.OrdinalIgnoreCase))
            {
                await WriteHttpResponseAsync(stream, 404, "Not Found", ct).ConfigureAwait(false);
                return;
            }

            if (method == "GET")
            {
                var text = _getClipboardText() ?? string.Empty;
                await WriteHttpResponseAsync(stream, 200, text, ct).ConfigureAwait(false);
                _log.Info("Clipboard", $"Served Windows clipboard over LAN ({text.Length} chars).");
                return;
            }

            if (method == "POST")
            {
                if (contentLength is < 0 or > 1_000_000)
                {
                    await WriteHttpResponseAsync(stream, 413, "Payload Too Large", ct).ConfigureAwait(false);
                    return;
                }

                int bodyStart = headerEndIndex + 4;
                int alreadyReadBody = Math.Max(0, totalRead - bodyStart);
                byte[] bodyBytes = new byte[contentLength];
                if (alreadyReadBody > 0)
                {
                    int toCopy = Math.Min(alreadyReadBody, contentLength);
                    Buffer.BlockCopy(headerBuffer, bodyStart, bodyBytes, 0, toCopy);
                }

                int offset = Math.Min(alreadyReadBody, contentLength);
                while (offset < contentLength)
                {
                    int read = await stream.ReadAsync(bodyBytes.AsMemory(offset, contentLength - offset), ct).ConfigureAwait(false);
                    if (read <= 0) break;
                    offset += read;
                }

                string incoming = Encoding.UTF8.GetString(bodyBytes, 0, offset);
                _setClipboardText(incoming);
                _log.Info("Clipboard", $"Updated Windows clipboard from iPad via LAN ({incoming.Length} chars).");
                ClipboardReceivedFromNetwork?.Invoke(incoming.Length);
                await WriteHttpResponseAsync(stream, 200, "OK", ct).ConfigureAwait(false);
                return;
            }

            await WriteHttpResponseAsync(stream, 405, "Method Not Allowed", ct).ConfigureAwait(false);
        }
    }

    private static int FindHeaderEnd(byte[] buf, int len)
    {
        for (int i = 0; i <= len - 4; i++)
        {
            if (buf[i] == '\r' && buf[i + 1] == '\n' && buf[i + 2] == '\r' && buf[i + 3] == '\n')
            {
                return i;
            }
        }
        return -1;
    }

    private static async Task WriteHttpResponseAsync(NetworkStream stream, int code, string body, CancellationToken ct)
    {
        var bodyBytes = Encoding.UTF8.GetBytes(body);
        var reason = code switch
        {
            200 => "OK",
            400 => "Bad Request",
            401 => "Unauthorized",
            404 => "Not Found",
            405 => "Method Not Allowed",
            413 => "Payload Too Large",
            _ => "Error"
        };
        var header =
            $"HTTP/1.1 {code} {reason}\r\n" +
            "Content-Type: text/plain; charset=utf-8\r\n" +
            $"Content-Length: {bodyBytes.Length}\r\n" +
            "Connection: close\r\n\r\n";
        var headerBytes = Encoding.ASCII.GetBytes(header);
        await stream.WriteAsync(headerBytes, ct).ConfigureAwait(false);
        await stream.WriteAsync(bodyBytes, ct).ConfigureAwait(false);
    }

    private void StopLocked()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _cts?.Dispose();
        _cts = null;
        _listener = null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            StopLocked();
        }
    }
}
