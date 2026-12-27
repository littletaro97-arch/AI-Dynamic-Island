using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading.Channels;

namespace YoyoClawCompanion.Plugins;

// Only lifecycle metadata. No snapshots, notification text, arguments or window titles.
internal sealed class PresentationLog
{
    private record Transition(DateTimeOffset At, string Stage, string? Plugin, bool ViewCreated, bool Visible);
    private readonly Channel<Transition> events = Channel.CreateBounded<Transition>(
        new BoundedChannelOptions(64) { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });

    internal PresentationLog(CancellationToken lifetime, string? directory = null)
    {
        var path = Path.Combine(directory ?? Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData), "YoyoClawCompanion"), "presentation.jsonl");
        _ = Task.Run(async () =>
        {
            using var process = Process.GetCurrentProcess();
            try
            {
                await foreach (var evt in events.Reader.ReadAllAsync(lifetime))
                {
                    try
                    {
                        process.Refresh();
                        var line = JsonSerializer.Serialize(new { evt.At, evt.Stage, evt.Plugin, evt.ViewCreated,
                            evt.Visible, pid = process.Id, sampledAt = DateTimeOffset.UtcNow,
                            privateBytes = process.PrivateMemorySize64, workingSet = process.WorkingSet64 });
                        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                        if (File.Exists(path) && new FileInfo(path).Length >= 262144)
                            File.Move(path, path + ".previous", true);
                        await File.AppendAllTextAsync(path, line + Environment.NewLine, lifetime);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { }
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    internal void Record(string stage, string? plugin, bool viewCreated, bool visible)
        => events.Writer.TryWrite(new(DateTimeOffset.UtcNow, stage, plugin, viewCreated, visible));
}
