namespace Island.NativeSettings;

public sealed class NativeSettingsPresenter(Action<NativeSettingsCommand> execute) : IDisposable
{
    private readonly object gate = new();
    private SettingsWindow? window;
    private Thread? thread;
    private NativeSettingsSnapshot? latest;
    private string? reveal;
    private bool disposed;
    private bool closing, reopen;
    private long sequence;
    public event Action? Closed;
    public event Action<Exception>? Failed;
    internal bool ShowWindows { get; init; } = true;
    internal bool LoadApplicationIcons { get; init; } = true;
    internal nint NativeHandle { get { lock (gate) return window?.Handle ?? 0; } }
    public nint WindowHandle => NativeHandle;
    public bool IsOpen { get { lock (gate) return thread is not null; } }
    public void Open(NativeSettingsSnapshot snapshot, string? revealField = null)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            latest = snapshot; reveal = revealField;
            if (window is not null && !closing && !window.Closing) { window.PostHostState(snapshot, revealField, ShowWindows); return; }
            if (thread is not null) { if (closing || window?.Closing == true) reopen = true; return; }
            closing = false; reopen = false;
            thread = new Thread(Run) { IsBackground = true, Name = "AI Dynamic Island native settings" };
            thread.SetApartmentState(ApartmentState.STA); thread.Start();
        }
    }
    public void Update(NativeSettingsSnapshot snapshot)
    {
        lock (gate) { if (disposed) return; latest = snapshot; window?.PostHostState(snapshot); }
    }
    public void Close()
    { lock (gate) { closing = true; reopen = false; if (window is not null) Native.PostMessageW(window.Handle, Native.Close, 0, 0); } }
    private void Run()
    {
        SettingsWindow? owned = null;
        var previousDpi = Native.SetThreadDpiAwarenessContext(-4);
        if (previousDpi == 0) previousDpi = Native.SetThreadDpiAwarenessContext(-3);
        try
        {
            NativeSettingsSnapshot snapshot; string? field;
            lock (gate) { snapshot = latest!; field = reveal; }
            var values = new SessionValues(); values.LoadHost(snapshot);
            owned = new SettingsWindow(values, !ShowWindows, LoadApplicationIcons);
            owned.HostRequest += (kind, key, value) =>
            { var next = Interlocked.Increment(ref sequence); execute(new(next, kind, key, value)); return next; };
            lock (gate)
            {
                if (disposed || closing) return;
                window = owned; owned.PostHostState(latest!, reveal);
            }
            if (field is not null) owned.RevealField(field);
            if (ShowWindows) owned.Show();
            if (owned.MessageLoop() != 0) throw new InvalidOperationException(owned.FatalError ?? "Native settings message loop failed.");
        }
        catch (Exception exception) { Failed?.Invoke(exception); }
        finally
        {
            owned?.Dispose();
            if (previousDpi != 0) Native.SetThreadDpiAwarenessContext(previousDpi);
            NativeSettingsSnapshot? again; string? field;
            lock (gate) { window = null; thread = null; again = reopen && !disposed ? latest : null; field = reveal; reopen = false; closing = false; }
            Closed?.Invoke();
            if (again is not null) Open(again, field);
        }
    }
    public void Dispose() { lock (gate) { if (disposed) return; disposed = true; Close(); } }
}
