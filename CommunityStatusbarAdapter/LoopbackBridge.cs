using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace CommunityStatusbarAdapter;

// A small bounded state transport. Successful bodies contain JSON as plain
// text so Seelen does not proxy nested data before sandbox scope sanitization. Application actions use the authenticated user-only pipe.
internal sealed class LoopbackBridge : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim clients = new(4);
    private readonly List<Task> connections = [];
    private readonly Func<string, Task<byte[]?>> route;
    private readonly Task accept;
    internal string Token { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    internal string Endpoint => "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port;
    private static readonly HashSet<string> origins = ["http://tauri.localhost", "https://tauri.localhost", "tauri://localhost"];
    internal LoopbackBridge(Func<string, Task<byte[]?>> route) { this.route = route; listener.Start(); accept = Task.Run(Accept); }
    private async Task Accept()
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(lifetime.Token);
                if (!clients.Wait(0)) { client.Dispose(); continue; }
                lock (connections) { connections.RemoveAll(t => t.IsCompleted); connections.Add(Serve(client)); }
            }
        }
        catch (Exception error) when (error is OperationCanceledException or SocketException) { }
    }
    private async Task Serve(TcpClient client)
    {
        using (client)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                using var stream = client.GetStream(); var buffer = new byte[8192]; var offset = 0;
                while (offset < buffer.Length)
                {
                    var n = await stream.ReadAsync(buffer.AsMemory(offset), timeout.Token); if (n == 0) return; offset += n;
                    if (buffer.AsSpan(0, offset).IndexOf("\r\n\r\n"u8) >= 0) break;
                }
                if (offset == buffer.Length) return;
                var lines = Encoding.ASCII.GetString(buffer, 0, offset).Split("\r\n"); var first = lines[0].Split(' ');
                if (first.Length != 3 || first[2] != "HTTP/1.1") return;
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var line in lines.Skip(1).TakeWhile(x => x.Length != 0)) { var colon = line.IndexOf(':'); if (colon <= 0 || !headers.TryAdd(line[..colon].Trim(), line[(colon + 1)..].Trim())) return; }
                var origin = headers.GetValueOrDefault("Origin");
                if (headers.GetValueOrDefault("Host") != new Uri(Endpoint).Authority || (origin != null && !origins.Contains(origin))) { await Reply(stream, 403, "{}"u8.ToArray(), null, timeout.Token); return; }
                if (first[0] == "OPTIONS") { await Reply(stream, 204, [], origin, timeout.Token); return; }
                if (first[0] != "GET" || headers.ContainsKey("Transfer-Encoding") || headers.GetValueOrDefault("Content-Length", "0") != "0") { await Reply(stream, 405, "{}"u8.ToArray(), origin, timeout.Token); return; }
                var supplied = Encoding.UTF8.GetBytes(headers.GetValueOrDefault("Authorization", "")); var expected = Encoding.UTF8.GetBytes("Bearer " + Token);
                if (!CryptographicOperations.FixedTimeEquals(supplied, expected)) { await Reply(stream, 401, "{}"u8.ToArray(), origin, timeout.Token); return; }
                var payload = await route(first[1]).WaitAsync(timeout.Token);
                await Reply(stream, payload == null ? 404 : 200, payload ?? "{}"u8.ToArray(), origin, timeout.Token);
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or SocketException or TimeoutException) { }
            finally { clients.Release(); }
        }
    }
    private static async Task Reply(Stream stream, int code, byte[] data, string? origin, CancellationToken token)
    {
        var cors = origin == null ? "" : "Access-Control-Allow-Origin: " + origin + "\r\nAccess-Control-Allow-Headers: Authorization\r\nAccess-Control-Allow-Methods: GET, OPTIONS\r\nAccess-Control-Allow-Private-Network: true\r\nVary: Origin\r\n";
        // Seelen stores remote JSON in a reactive proxy. Its sandbox recursively
        // writes scope properties while sanitizing them, which Svelte forbids in
        // derived evaluation. Keep the transport scalar; parse in the template.
        var mime = code == 200 ? "text/plain; charset=utf-8" : "application/json";
        var header = Encoding.ASCII.GetBytes($"HTTP/1.1 {code} Response\r\nContent-Type: {mime}\r\nContent-Length: {data.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n{cors}\r\n");
        await stream.WriteAsync(header, token); await stream.WriteAsync(data, token);
    }
    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel(); listener.Stop(); await accept;
        Task[] pending; lock (connections) pending = connections.ToArray(); await Task.WhenAll(pending);
        clients.Dispose(); lifetime.Dispose();
    }
}
