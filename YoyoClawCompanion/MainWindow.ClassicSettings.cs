using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using YoyoClawCompanion.Services;

namespace YoyoClawCompanion;

public partial class MainWindow
{
    internal ClassicSession? Classic { get; private set; }
    private bool classicFailed;

    private void OpenClassicSettings(string? reveal)
    {
        _nativeSettings?.Close();
        if (Classic != null) { Classic.Open(reveal); return; }
        classicFailed = false;
        Classic = new ClassicSession(this);
        Classic.Start(reveal);
    }

    internal sealed class ClassicSession(MainWindow host)
    {
        private Process? process;
        private RenderLink? link;
        private ClassicEvents? events;
        private readonly HashSet<string> changes = [];
        private readonly CancellationTokenSource lifetime = new();
        private bool stopping, reopen, native, closed, finished;
        private string? nextReveal;
        private int activation;
        internal bool Ready { get; private set; }
        internal int? Id => process?.Id;

        internal void Start(string? reveal)
        {
            host.Closed += HostClosed;
            _ = ObserveAsync(reveal);
        }

        private async Task ObserveAsync(string? reveal)
        {
            try
            {
                var executable = host._rendererExe ?? Path.Combine(AppContext.BaseDirectory, "YoyoClawCompanion.exe");
                process = Process.Start(new ProcessStartInfo(executable)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    StandardInputEncoding = RenderLink.Utf8,
                    StandardOutputEncoding = RenderLink.Utf8,
                    ArgumentList = { "--classic-settings", Environment.ProcessId.ToString() }
                }) ?? throw new InvalidOperationException();
                host.TracePresentation("classic-start");
                link = new(process.StandardInput);
                var writer = Task.Run(link.WriteAsync);
                var reader = Task.Run(() => RenderLink.ReadAsync<ClassicCommand>(process.StandardOutput, host.Dispatcher, Receive));
                events = new(host, Changed);
                Send(host.ClassicState("start", reveal));
                var exit = process.WaitForExitAsync();
                await Task.WhenAny(reader, exit, Task.Delay(12000, lifetime.Token));
                if (!Ready && !stopping && !exit.IsCompleted && !reader.IsCompleted)
                    throw new TimeoutException("经典设置启动超时");
                // A child may have exited while its final edits are still in the pipe.
                await Task.WhenAny(reader, exit);
                await reader.WaitAsync(TimeSpan.FromSeconds(4));
                await exit.WaitAsync(TimeSpan.FromSeconds(4));
                link.Complete();
                await writer.WaitAsync(TimeSpan.FromSeconds(2));
                if (!closed || process.ExitCode != 0) host.TracePresentation("classic-abnormal-exit");
            }
            catch (Exception error)
            {
                App.WriteCrashLog("ClassicSession", error);
                Kill();
            }
            finally
            {
                finished = true;
                lifetime.Cancel();
                lifetime.Dispose();
                host.Closed -= HostClosed;
                events?.Dispose();
                link?.Complete();
                if (link != null)
                {
                    process!.StandardOutput.Dispose();
                    link = null;
                }
                process?.Dispose();
                process = null;
                host.Classic = null;
                host.TracePresentation(closed ? "classic-released" : "classic-fault");
                if (!host.Dispatcher.HasShutdownStarted && !host._lifetimeCancellation.IsCancellationRequested)
                {
                    if (native) host.OpenSettingsInterface("native", nextReveal);
                    else if (reopen || activation > 0 && closed) host.OpenClassicSettings(nextReveal);
                    else if (!Ready && !stopping && AppSettings.TestDirectoryOverride == null)
                    {
                        // Keep the controller headless even when WPF cannot initialize.
                        host.classicFailed = true;
                        host.OpenSettingsInterface("native", reveal);
                    }
                }
            }
        }

        private void HostClosed(object? sender, EventArgs e) { stopping = true; Kill(); }
        private void Kill()
        {
            try { if (process is { HasExited: false }) process.Kill(); }
            catch (Exception error) { Trace.WriteLine(error.Message); }
        }
        private void Send(ClassicUpdate update)
        {
            if (finished || closed) return;
            // Freeze mutable data on this dispatcher. The writer performs pipe I/O off-thread.
            if (link?.Send(JsonSerializer.Serialize(update)) != true) Kill();
        }
        private void Changed(string kind)
        {
            if (!host.Dispatcher.CheckAccess()) { host.Dispatcher.BeginInvoke(() => Changed(kind)); return; }
            if (stopping || finished || !changes.Add(kind)) return;
            host.Dispatcher.BeginInvoke(() =>
            {
                changes.Remove(kind);
                if (!stopping && !finished) Send(host.ClassicState(kind));
            }, DispatcherPriority.Background);
        }

        internal void Open(string? reveal)
        {
            native = false;
            nextReveal = reveal;
            if (stopping) { reopen = true; return; }
            Send(new("activate", Reveal: reveal, Sequence: ++activation));
        }

        internal void Close(bool openNative = false, string? reveal = null)
        {
            native = openNative;
            nextReveal = reveal;
            reopen = false;
            activation = 0;
            if (stopping) return;
            stopping = true;
            Send(new("close"));
            _ = WatchCloseAsync();
        }
        private async Task WatchCloseAsync()
        {
            try { await Task.Delay(6000, lifetime.Token); }
            catch (OperationCanceledException) { return; }
            if (!finished) Kill();
        }

        private void Receive(ClassicCommand c)
        {
            if (finished || host._lifetimeCancellation.IsCancellationRequested) return;
            switch (c.Kind)
            {
                case "ready": Ready = true; host.TracePresentation("classic-ready"); return;
                case "activated": if (activation == c.Sequence) activation = 0; return;
                case "closing":
                    if (!stopping) _ = WatchCloseAsync();
                    stopping = true;
                    return;
                case "closed": closed = true; return;
            }
            _ = ExecuteAsync(c);
        }

        private async Task ExecuteAsync(ClassicCommand c)
        {
            try
            {
                bool ok = await host.ExecuteClassicAsync(c);
                if (c.Sequence != 0) Send(new("result", Sequence: c.Sequence, Success: ok));
            }
            catch (Exception error)
            {
                Trace.WriteLine(error);
                if (c.Sequence != 0) Send(new("result", Sequence: c.Sequence, Success: false,
                    Error: c.Kind is "install" or "catalog" or "enable" or "uninstall" or "value" ? error.GetBaseException().Message : null));
            }
        }
    }
}
