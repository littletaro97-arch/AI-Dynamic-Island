using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using System.Windows.Threading;

namespace YoyoClawCompanion.Services;

// Private, inherited streams. One reader and one writer per direction. No endpoint,
// settings file, command-line payload or fallback to a global service.
internal sealed class RenderLink(StreamWriter output)
{
    private readonly Channel<object> lines = Channel.CreateBounded<object>(new BoundedChannelOptions(96)
        { SingleReader = true, SingleWriter = true });

    public bool Send<T>(T value) where T : class
    {
        // State and notification packets are immutable. Freeze only mutable
        // settings/placements on the dispatcher before handing them to the writer.
        return lines.Writer.TryWrite(value is RenderMessage { Settings: not null } or RenderReply { Placement: not null }
            ? JsonSerializer.Serialize(value) : value);
    }
    public void Complete() => lines.Writer.TryComplete();

    public async Task WriteAsync()
    {
        try
        {
            await foreach (var line in lines.Reader.ReadAllAsync().ConfigureAwait(false))
                await output.WriteLineAsync(line as string ?? JsonSerializer.Serialize(line)).ConfigureAwait(false);
        }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        finally { try { output.Dispose(); } catch (IOException) { } }
    }

    public static async Task ReadAsync<T>(StreamReader input, Dispatcher dispatcher, Action<T> receive) where T : class
    {
        while (await input.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            var value = JsonSerializer.Deserialize<T>(line) ?? throw new InvalidDataException();
            await dispatcher.InvokeAsync(() => receive(value), DispatcherPriority.Normal);
            // A terminal packet is sufficient. Do not wait for a second signal
            // (pipe EOF), which can trail the fade if an inherited handle is open.
            if (value is RenderMessage { Kind: "stop" }) return;
        }
    }

    public static readonly Encoding Utf8 = new UTF8Encoding(false);
}

internal sealed record RenderState(YoyoStatus Yoyo, CodexStatus Codex, WorkBuddyStatus Buddy,
    WorkBuddyCredits Credits, DeepSeekStatus DeepSeek, OfficeAssistantStatus Doubao, OfficeAssistantStatus Qwen);
internal sealed record RenderPlacement(double? X, double? Y, string Preset, string? Preferred,
    DisplayPosition? Primary, Dictionary<string, DisplayPosition> Secondary);
internal sealed record RenderMessage(string Kind, IslandSettings? Settings = null, string[]? Installed = null,
    RenderState? State = null, CodexStatus? Codex = null, SystemToast[]? Batch = null,
    string? Text = null, string? Provider = null, string? Display = null, double X = 0, double Y = 0,
    bool Animate = false, bool Offscreen = false);
internal sealed record RenderReply(string Kind, RenderPlacement? Placement = null, string[]? Hidden = null,
    NotificationTitleRule? Rule = null, string? Value = null);

// All host callbacks are serialized by the owning dispatcher. A stopped worker can
// never deliver an action to a newer ordinary session.
internal sealed class IslandRenderer
{
    private readonly Dispatcher dispatcher;
    private readonly Action<RenderReply> receive;
    private readonly Action<IslandRenderer, bool> exited;
    private readonly string executable;
    private readonly CancellationTokenSource startup = new();
    private readonly CancellationTokenSource stopped = new();
    private Process? process;
    private RenderLink? link;
    internal int? Id => process?.Id;
    internal bool Ready { get; private set; }
    internal bool Stopping { get; private set; }
    internal string? LastProbe { get; private set; }
    internal long StartupMs { get; private set; }
    internal bool StopTimedOut { get; private set; }
    private long started;

    internal IslandRenderer(Dispatcher dispatcher, string executable, Action<RenderReply> receive,
        Action<IslandRenderer, bool> exited)
        => (this.dispatcher, this.executable, this.receive, this.exited) = (dispatcher, executable, receive, exited);

    internal void Start(RenderMessage initial)
    {
        try
        {
            started = Environment.TickCount64;
            process = Process.Start(new ProcessStartInfo(executable)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true,
                StandardInputEncoding = RenderLink.Utf8, StandardOutputEncoding = RenderLink.Utf8,
                ArgumentList = { "--island-renderer", Environment.ProcessId.ToString() }
            }) ?? throw new InvalidOperationException();
            link = new(process.StandardInput);
            _ = ObserveAsync(process, link);
            Send(initial);
            _ = WatchStartupAsync();
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            KillOwnWorker();
            process?.Dispose();
            process = null;
            startup.Dispose();
            dispatcher.BeginInvoke(() => { stopped.Cancel(); stopped.Dispose(); exited(this, Stopping); });
        }
    }

    internal void Send(RenderMessage message)
    {
        if (message.Kind == "probe") LastProbe = null;
        if (!Stopping && link != null && !link.Send(message)) KillOwnWorker();
    }

    private async Task WatchStartupAsync()
    {
        try { await Task.Delay(8000, startup.Token); }
        catch (OperationCanceledException) { return; }
        if (!Ready && !Stopping) KillOwnWorker();
    }

    private async Task ObserveAsync(Process child, RenderLink pipe)
    {
        var writer = Task.Run(pipe.WriteAsync);
        var read = Task.Run(() => RenderLink.ReadAsync<RenderReply>(child.StandardOutput, dispatcher, reply =>
        {
            if (Stopping) return;
            if (reply.Kind == "ready") { StartupMs = Environment.TickCount64 - started; Ready = true; startup.Cancel(); }
            if (reply.Kind == "probe") LastProbe = reply.Value;
            else receive(reply);
        }));
        var exit = child.WaitForExitAsync();
        try
        {
            var first = await Task.WhenAny(exit, read, writer);
            if (first != exit && !Stopping) KillOwnWorker();
            await exit;
        }
        finally
        {
            startup.Cancel();
            pipe.Complete();
            try { await Task.WhenAll(read, writer).WaitAsync(TimeSpan.FromSeconds(1)); }
            catch (Exception) { /* Broken stream, EOF and malformed input all end this session. */ }
            // Reading StandardOutput transfers ownership to us. Process.Dispose
            // alone leaves the pipe handles open until finalization.
            child.StandardOutput.Dispose();
            stopped.Cancel();
            stopped.Dispose();
            child.Dispose();
            process = null;
            startup.Dispose();
            exited(this, Stopping);
        }
    }

    internal void Stop()
    {
        if (Stopping) return;
        Stopping = true;
        // A lease acquired while the window is still booting must not briefly
        // display a stale ordinary view. Already visible windows get their fade.
        if (!Ready) KillOwnWorker();
        else link?.Send(new RenderMessage("stop"));
        link?.Complete();
        _ = StopDeadlineAsync();
    }

    private async Task StopDeadlineAsync()
    {
        try { await Task.Delay(1800, stopped.Token); }
        catch (OperationCanceledException) { return; }
        if (process is not { HasExited: false }) return;
        StopTimedOut = true;
        KillOwnWorker();
    }

    internal void KillOwnWorker()
    {
        try { if (process is { HasExited: false } child) child.Kill(); }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }
}
