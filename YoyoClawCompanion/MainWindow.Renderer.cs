using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using YoyoClawCompanion.Services;

namespace YoyoClawCompanion;

public partial class MainWindow
{
    private RenderLink? _renderOutput;
    private readonly TaskCompletionSource _renderLoaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _renderStopping;

    internal static async Task RunRendererAsync(App app, int parentId)
    {
        try
        {
            using var parent = Process.GetProcessById(parentId);
            if (!Console.IsInputRedirected || !Console.IsOutputRedirected || parent.HasExited || parentId == Environment.ProcessId)
                throw new InvalidOperationException();
            parent.EnableRaisingEvents = true;
            parent.Exited += (_, _) => Environment.Exit(0);
            if (parent.HasExited) { app.Shutdown(); return; }
            using var input = new StreamReader(Console.OpenStandardInput(), RenderLink.Utf8);
            var output = new RenderLink(new StreamWriter(Console.OpenStandardOutput(), RenderLink.Utf8) { AutoFlush = true });
            _ = Task.Run(output.WriteAsync);
            var first = await Task.Run(() => input.ReadLine()).WaitAsync(TimeSpan.FromSeconds(6));
            if (JsonSerializer.Deserialize<RenderMessage>(first ?? "") is not { Kind: "start", Settings: { } settings } init)
                throw new InvalidDataException();
            RenderOptions.ProcessRenderMode = settings.UseSoftwareRendering ? RenderMode.SoftwareOnly : RenderMode.Default;
            var view = new MainWindow(settings, deferView: true)
            {
                _renderOutput = output, _renderOffscreen = init.Offscreen, ShowActivated = false
            };
            app.MainWindow = view;
            view.EnsureIslandView();
            view.ApplyInstalled(init.Installed);
            view.Opacity = 0;
            if (init.Offscreen)
            {
                view.Left = SystemParameters.VirtualScreenLeft - 4000;
                view.Top = SystemParameters.VirtualScreenTop - 3000;
                view.IsHitTestVisible = false;
            }
            view.Show();
            await view._renderLoaded.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (init.State != null) view.ApplyRenderState(init.State);
            if (init.Animate) view.FadeRenderer(true);
            else view.Opacity = 1;
            output.Send(new RenderReply("ready"));
            await Task.Run(() => RenderLink.ReadAsync<RenderMessage>(input, app.Dispatcher, view.HandleRenderMessage));
            if (view._renderStopping) await Task.Delay(160);
            output.Complete();
            app.Shutdown();
        }
        catch (Exception error)
        {
            Trace.WriteLine("Island renderer stopped: " + error.GetType().Name);
            app.Shutdown(2);
        }
    }

    private void FadeRenderer(bool show)
    {
        var target = show ? 1d : 0d;
        var animation = new DoubleAnimation(Opacity, target, TimeSpan.FromMilliseconds(120))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop };
        Opacity = target;
        BeginAnimation(OpacityProperty, animation);
    }

    private void ApplyInstalled(string[]? keys)
    {
        if (keys == null) return;
        _codexInstalled = keys.Contains("codex");
        _workBuddyInstalled = keys.Contains("workbuddy");
        _yoyoInstalled = keys.Contains("yoyo");
        _deepSeekInstalled = keys.Contains("deepseek");
        _doubaoInstalled = keys.Contains("doubao");
        _qwenInstalled = keys.Contains("qwen");
    }

    private void HandleRenderMessage(RenderMessage message)
    {
        if (_renderStopping) return;
        switch (message.Kind)
        {
            case "probe-width" when _renderOffscreen:
                _renderOutput!.Send(new RenderReply("probe", Value: Island.ActualWidth.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                break;
            case "probe" when _renderOffscreen:
                // No text or user data: only state required by the isolated harness.
                var flags = new[] { Island.IsVisible, ((FrameworkElement)FindName("IslandShadowLayer")).CacheMode != null,
                    _anyBusy, _activeConfirmationNotice != null, _activeWindowsToast != null,
                    _activeCompletionNotice != null, _refreshTimer.IsEnabled, _servicesStarted,
                    Left + Width < SystemParameters.VirtualScreenLeft, Opacity > .95, _expanded };
                _renderOutput!.Send(new RenderReply("probe", Value: string.Concat(flags.Select(flag => flag ? '1' : '0'))));
                break;
            case "stop":
                _renderStopping = true;
                _islandMenu.IsOpen = false;
                StopWindowTimers();
                IsHitTestVisible = false;
                FadeRenderer(false);
                break;
            case "settings":
            case "preset":
                ApplyInstalled(message.Installed);
                _suppressedProviders.Clear();
                var next = message.Settings!;
                if (message.Kind == "settings")
                {
                    // The renderer is authoritative while placement is in flight.
                    next.X = _settings.X; next.Y = _settings.Y;
                    next.PositionPreset = _settings.PositionPreset;
                    next.PreferredDisplayId = _settings.PreferredDisplayId;
                    next.PrimaryDisplayPosition = _settings.PrimaryDisplayPosition;
                    next.SecondaryDisplayPositions = _settings.SecondaryDisplayPositions;
                }
                _settings = next;
                InitializeProviderSuppression();
                if (!_settings.EnableCompletionNotifications) _pendingCompletions.Clear();
                if (message.Kind == "preset") ApplyPresetSettings(_settings);
                else ApplySettings(_settings, false);
                break;
            case "move":
            case "nudge":
            case "display":
                var display = ConnectedDisplays.FirstOrDefault(d => d.Id == message.Display);
                if (display == null) return;
                if (message.Kind == "move") MoveToDisplayPreset(message.Text!, display);
                else if (message.Kind == "nudge") NudgeDisplayPosition(display, message.X, message.Y);
                else GoToDisplay(display);
                break;
            case "error":
                HeadlineText.Text = "状态刷新失败";
                HeadlineText.Foreground = ErrorBrush;
                SetPlainSummary(message.Text!);
                break;
            case "codex": ApplyCodexVisualState(message.Codex!, provisional: true); break;
            case "state": ApplyRenderState(message.State!); break;
            case "batch":
                foreach (var toast in message.Batch!) ReceiveSystemToast(toast);
                break;
            case "system": ShowSystemNotice(message.Provider!, message.Text!); break;
            case "completion":
                if (_pendingCompletions.Count >= 64) _pendingCompletions.Dequeue();
                _pendingCompletions.Enqueue(new(message.Provider!, message.Text!, DateTimeOffset.UtcNow));
                ShowPendingCompletion();
                break;
            case "wake": WakeFromTray(); break;
            case "reset": _ = ResetAndRefreshStatusAsync(); break;
        }
    }

    private void ShowPendingCompletion()
    {
        if (_activeCompletionNotice == null && _activeConfirmationNotice == null &&
            _activeWindowsToast == null && _pendingCompletions.Count > 0 && _settings.EnableCompletionNotifications)
            ShowCompletionNotice(_pendingCompletions.Dequeue());
    }

    private void ApplyRenderState(RenderState frame)
    {
        var (status, codex, buddy, credits, deep, doubao, qwen) = frame;
        _deepSeekStatus = deep;
        _doubao = doubao;
        _qwen = qwen;
        _providerRunning["doubao"] = doubao.running;
        _providerRunning["qwen"] = qwen.running;
        _menuBusy = (codex.IsBusy, buddy.IsBusy, status.IsBusy);
        UpdateSuppressedProviders(status.IsYoyoRunning, codex.IsRunning, buddy.IsRunning, deep.IsRunning);
        ApplyOrdinaryRows(status, codex, buddy, credits);
        _codexDecisionStatus = codex;
        UpdateConfirmationNotice(buddy);
        UpdateRecentNotice();
        UpdateBusyState(status, codex, buddy);
        UpdateInactivityState(status, codex, buddy, credits);
        UpdateHeadline(status, codex, buddy, credits);
        ShowPendingCompletion();
        UpdateDisplayMode();
        TryShowNextSystemToast();
    }
}
