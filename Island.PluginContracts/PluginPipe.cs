using System.Buffers.Binary;
using System.Text.Json;
using System.Threading.Channels;
namespace Island.PluginContracts;

// Length-prefixed, bounded IPC. No UI-thread stream writes and no unbounded packet queue.
public sealed class PluginPipe : IAsyncDisposable
{
    public const int MaximumPacketBytes = 2 * 1024 * 1024;
    private readonly Stream stream;
    private readonly Channel<PluginPacket> outbound = Channel.CreateBounded<PluginPacket>(new BoundedChannelOptions(64) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
    private readonly CancellationTokenSource lifetime = new();
    private readonly Task writer;
    private PluginPacket? latestSnapshot;
    public PluginPipe(Stream stream) { this.stream = stream; writer = Task.Run(WriteLoop); }
    public bool Send(PluginPacket packet)
    {
        if (lifetime.IsCancellationRequested) return false;
        if (packet.Type == "snapshot")
        {
            var previous = Interlocked.Exchange(ref latestSnapshot, packet);
            if (previous != null) return true;
            if (outbound.Writer.TryWrite(new("snapshot-marker"))) return true;
            Interlocked.Exchange(ref latestSnapshot, null); return false;
        }
        return outbound.Writer.TryWrite(packet);
    }
    private async Task WriteLoop()
    {
        try
        {
            await foreach (var queued in outbound.Reader.ReadAllAsync(lifetime.Token))
            {
                var packet = queued.Type == "snapshot-marker" ? Interlocked.Exchange(ref latestSnapshot, null) : queued;
                if (packet == null) continue;
                var bytes = JsonSerializer.SerializeToUtf8Bytes(packet, PluginApi.Json);
                if (bytes.Length > MaximumPacketBytes) throw new InvalidDataException("Plugin packet exceeds limit");
                var header = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(header, bytes.Length);
                await stream.WriteAsync(header, lifetime.Token); await stream.WriteAsync(bytes, lifetime.Token); await stream.FlushAsync(lifetime.Token);
            }
        }
        catch (Exception) { lifetime.Cancel(); try { stream.Dispose(); } catch { } }
    }
    public async Task<PluginPacket> ReadAsync(CancellationToken cancellation = default)
    {
        var header = new byte[4]; await stream.ReadExactlyAsync(header, cancellation);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length < 1 || length > MaximumPacketBytes) throw new InvalidDataException("Invalid plugin packet length");
        var bytes = new byte[length]; await stream.ReadExactlyAsync(bytes, cancellation);
        return JsonSerializer.Deserialize<PluginPacket>(bytes, PluginApi.Json) ?? throw new InvalidDataException("Invalid plugin packet");
    }
    // Only used when the worker is already exiting after an error.
    public async Task FinishWritesAsync()
    {
        outbound.Writer.TryComplete();
        try { await writer.WaitAsync(TimeSpan.FromMilliseconds(500)); }
        catch (TimeoutException) { }
    }
    public async ValueTask DisposeAsync() { outbound.Writer.TryComplete(); lifetime.Cancel(); stream.Dispose(); try { await writer; } catch { } lifetime.Dispose(); }
}
