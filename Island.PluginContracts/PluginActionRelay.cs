using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Island.PluginContracts;

// Optional shell-action transport shared by presentation plugins. No registry/protocol
// installation, shell command strings or arbitrary executable paths are accepted here.
public sealed class PluginActionRelay : IAsyncDisposable
{
    public string PipeName { get; } = "IslandAction-" + Guid.NewGuid().ToString("N");
    public string Token { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private readonly CancellationTokenSource lifetime = new();
    private readonly Func<string, Task> handle;
    private readonly Task reader;
    public PluginActionRelay(Func<string, Task> handle) { this.handle = handle; reader = Task.Run(ReadLoop); }
    private async Task ReadLoop()
    {
        while (!lifetime.IsCancellationRequested)
        {
            using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await pipe.WaitForConnectionAsync(lifetime.Token);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                deadline.CancelAfter(TimeSpan.FromSeconds(6));
                var header = new byte[4]; await pipe.ReadExactlyAsync(header, deadline.Token);
                var length = BinaryPrimitives.ReadInt32LittleEndian(header);
                if (length is < 1 or > 1024) continue;
                var payload = new byte[length]; await pipe.ReadExactlyAsync(payload, deadline.Token);
                var message = JsonSerializer.Deserialize<ActionMessage>(payload);
                if (message == null || message.Token == null || message.Action == null || !ValidAction(message.Action) ||
                    !CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(message.Token), System.Text.Encoding.UTF8.GetBytes(Token))) continue;
                await handle(message.Action).WaitAsync(deadline.Token);
                await pipe.WriteAsync(new byte[] { 1 }, deadline.Token);
            }
            catch (Exception error) when (error is not OutOfMemoryException) { }
        }
    }
    public static bool ValidAction(string value) => Regex.IsMatch(value, "^[a-z][a-z0-9-]{0,47}$");
    public static async Task<bool> SendAsync(string name, string token, string action)
    {
        if (!Regex.IsMatch(name, "^IslandAction-[a-f0-9]{32}$") || !Regex.IsMatch(token, "^[A-F0-9]{64}$") || !ValidAction(action)) return false;
        try
        {
            using var timeout = new CancellationTokenSource(6000);
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(1500, timeout.Token);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new ActionMessage(token, action));
            var header = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(header, bytes.Length);
            await pipe.WriteAsync(header, timeout.Token); await pipe.WriteAsync(bytes, timeout.Token);
            var answer = new byte[1]; await pipe.ReadExactlyAsync(answer, timeout.Token); return answer[0] == 1;
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or TimeoutException) { return false; }
    }
    public async ValueTask DisposeAsync() { lifetime.Cancel(); await reader; lifetime.Dispose(); }
    private sealed record ActionMessage(string Token, string Action);
}
