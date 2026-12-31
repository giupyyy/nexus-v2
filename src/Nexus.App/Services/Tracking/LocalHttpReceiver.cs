using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Nexus.App.Services.Tracking;

/// <summary>
/// Minimal local-only HTTP receiver (127.0.0.1) for game state integrations.
/// Uses a plain TCP socket so it works without admin rights or URL reservations.
/// </summary>
public sealed class LocalHttpReceiver : IDisposable
{
    private readonly int _port;
    private readonly CancellationTokenSource _cts = new();
    private TcpListener? _listener;
    private Task? _loop;

    public int Port => _port;
    public bool IsRunning { get; private set; }
    public string? LastError { get; private set; }

    public event Action<string>? PayloadReceived;

    public LocalHttpReceiver(int port)
    {
        _port = port;
    }

    public void Start()
    {
        if (IsRunning) return;
        try
        {
            _listener = new TcpListener(IPAddress.Loopback, _port);
            _listener.Start();
            IsRunning = true;
            LastError = null;
            _loop = Task.Run(() => AcceptLoopAsync(_cts.Token));
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            IsRunning = false;
        }
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener != null)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                if (ct.IsCancellationRequested) break;
            }
            catch
            {
                // Ignore a single bad connection
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 5000;
                client.SendTimeout = 5000;
                using var stream = client.GetStream();

                // Read headers
                var buffer = new byte[8192];
                using var headerMem = new MemoryStream();
                int headerEnd = -1;
                while (headerEnd < 0)
                {
                    int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
                    if (read <= 0) break;
                    headerMem.Write(buffer, 0, read);
                    var text = Encoding.ASCII.GetString(headerMem.GetBuffer(), 0, (int)headerMem.Length);
                    headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    if (headerMem.Length > 64 * 1024) break;
                }

                if (headerEnd < 0)
                {
                    await WriteResponseAsync(stream, 400, ct).ConfigureAwait(false);
                    return;
                }

                var all = Encoding.ASCII.GetString(headerMem.GetBuffer(), 0, (int)headerMem.Length);
                var headerPart = all[..headerEnd];
                var bodySoFar = all[(headerEnd + 4)..];

                var lines = headerPart.Split("\r\n");
                var requestLine = lines.Length > 0 ? lines[0] : string.Empty;
                var parts = requestLine.Split(' ');
                var method = parts.Length > 0 ? parts[0] : "GET";

                int contentLength = 0;
                foreach (var line in lines.Skip(1))
                {
                    var idx = line.IndexOf(':');
                    if (idx <= 0) continue;
                    if (string.Equals(line[..idx].Trim(), "Content-Length", StringComparison.OrdinalIgnoreCase) &&
                        int.TryParse(line[(idx + 1)..].Trim(), out var cl))
                    {
                        contentLength = Math.Clamp(cl, 0, 4 * 1024 * 1024);
                    }
                }

                var bodyBytes = new MemoryStream();
                var prefixBytes = Encoding.UTF8.GetBytes(bodySoFar);
                bodyBytes.Write(prefixBytes, 0, prefixBytes.Length);

                while (bodyBytes.Length < contentLength)
                {
                    int toRead = (int)Math.Min(buffer.Length, contentLength - bodyBytes.Length);
                    int read = await stream.ReadAsync(buffer.AsMemory(0, toRead), ct).ConfigureAwait(false);
                    if (read <= 0) break;
                    bodyBytes.Write(buffer, 0, read);
                }

                await WriteResponseAsync(stream, 200, ct).ConfigureAwait(false);

                if (method.Equals("POST", StringComparison.OrdinalIgnoreCase) && contentLength > 0)
                {
                    var body = Encoding.UTF8.GetString(bodyBytes.GetBuffer(), 0, Math.Min((int)bodyBytes.Length, contentLength));
                    try { PayloadReceived?.Invoke(body); }
                    catch { }
                }
            }
            catch
            {
                // Ignore connection errors from the game
            }
        }
    }

    private static async Task WriteResponseAsync(NetworkStream stream, int status, CancellationToken ct)
    {
        var reason = status == 200 ? "OK" : "Bad Request";
        var response = $"HTTP/1.1 {status} {reason}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
        var bytes = Encoding.ASCII.GetBytes(response);
        await stream.WriteAsync(bytes.AsMemory(0, bytes.Length), ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        IsRunning = false;
        try { _cts.Dispose(); } catch { }
    }
}
