using System.IO;
using System.Text.Json;
using System.Windows;
using Island.PluginContracts;
using YoyoClawCompanion.Plugins;
using YoyoClawCompanion.Services;
namespace YoyoClawCompanion;
public partial class MainWindow
{
    private PluginManager? _plugins;
    internal PluginManager? Plugins => _plugins;
    internal bool ExternalPresentationActive => _plugins?.PresentationActive == true;
    internal event EventHandler? PluginPresentationChanged;
    internal event EventHandler? PluginsChanged;
    private RoundedTrayMenu? _pluginMenu;
    private static void LogPlugin(string text) => System.Diagnostics.Trace.WriteLine("Plugin: " + text);
    private async Task InitializePluginsAsync()
    {
        _plugins = new(Dispatcher, PluginDirectory, Path.Combine(AppContext.BaseDirectory, "YoyoClawCompanion.exe"), GitHubUpdateService.CurrentVersion, () => JsonSerializer.Serialize(_settings), HandlePluginRequest);
        _plugins.Changed += (_, _) => PluginsChanged?.Invoke(this, EventArgs.Empty);
        _plugins.PresentationChanged += OnPresentationChanged;
        StatusSnapshotStore.Published += PublishPluginSnapshot;
        _plugins.Lifecycle = (stage,id) => TracePresentation(stage,id);
        await _plugins.InitializeAsync();
    }
    internal void OnPresentationChanged(object? sender, EventArgs args)
    {
        if (_lifetimeCancellation.IsCancellationRequested) return;
        TracePresentation(ExternalPresentationActive ? "acquired" : "released", _plugins?.PresenterId);
        if (_awaitingPresentation)
        {
            _firstLease.TrySetResult();
            PluginPresentationChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (ExternalPresentationActive)
        {
            StopRenderer();
            if (ViewCreated)
            {
                HideIslandForFocusMode(animate: true);
                RestoreReverseHoverIsland();
                if (Island.Visibility == Visibility.Hidden) ParkHostedWindow();
            }
            if (_activeConfirmationNotice != null)
            {
                CancelNotificationHold();
                ClearProviderHighlight();
                _activeConfirmationNotice = null;
                _codexDecisionNoticeId = _deepSeekConfirmationId = _workBuddyConfirmationId = null;
            }
            _readyClockTimer.Stop();
            _passThroughTimer.Stop();
            _fullscreenTimer.Stop();
            _zOrderTimer.Stop();
            // The plugin receives the most recent snapshot during handshake.
            if (!_refreshing) _ = RefreshStatusAsync();
        }
        else
        {
            ClosePluginMenu();
            if (IsRenderHost)
            {
                EnsureRenderer();
                NotifyStatusChangedFromExternalRequest();
                PluginPresentationChanged?.Invoke(this, EventArgs.Empty);
                return;
            }
            if (_deferredWindow)
            {
                EnsureIslandView();
                _deferredWindow = false;
                ShowActivated = false;
                Show();
                PluginPresentationChanged?.Invoke(this, EventArgs.Empty);
                return;
            }
            if (_parked)
            {
                _parked = false;
                ShowActivated = false;
                Show();
            }
            ResumeOrdinaryPresentation();
        }
        PluginPresentationChanged?.Invoke(this, EventArgs.Empty);
    }
    private bool _parked;
    private void ParkHostedWindow()
    {
        if (!ExternalPresentationActive || !IsVisible || _lifetimeCancellation.IsCancellationRequested) return;
        // Drop row controls and click closures, never the underlying toast queue.
        // UpdateRecentNotice reconstructs the batch before the return fade.
        NotificationBatchPanel.Children.Clear();
        _notificationRowsKey = null;
        _renderedSystemToasts = [];
        if (!_islandMenu.IsOpen) _islandMenu.Items.Clear();
        // Hiding an owner also hides its settings window. Leave it alone in that case.
        if (OwnedWindows.Count != 0) return;
        _parked = true;
        Hide();
        TracePresentation("parked", _plugins?.PresenterId);
    }

    private void ResumeOrdinaryPresentation()
    {
        _fullscreenOverrideActive = _settings.EnableFullscreenActiveOnly && IsLoaded &&
            Services.NativeWindow.IsForegroundWindowFullscreen(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        _zOrderTimer.Start();
        if (_settings.EnableFullscreenActiveOnly) _fullscreenTimer.Start();
        UpdateRecentNotice();
        _animateHandback = true;
        try { UpdateDisplayMode(); }
        finally { _animateHandback = false; }
        // A poll can have passed the point where it updates ordinary controls.
        NotifyStatusChangedFromExternalRequest();
    }

    private bool _animateHandback;
    private bool _awaitingPresentation, _deferredWindow, _servicesStarted;
    private readonly TaskCompletionSource _firstLease = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static string PluginDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YoyoClawCompanion", "plugins");
    internal string StartupRoute { get; private set; } = "ordinary";
    private static async Task<(bool Installed, bool Expected)> InspectStartupAsync(string directory)
    {
        var entries = await new PluginStore(directory).ReadAsync().ConfigureAwait(false);
        return (entries.Count > 0, entries.Any(e => e.Preference.Enabled &&
            e.Manifest.StartupProcess is { Length: >0 and <=128 } process && ApplicationLocator.IsProcessRunning(process)));
    }

    private PresentationLog? _presentationLog;
    private void TracePresentation(string stage, string? plugin = null)
        => _presentationLog?.Record(stage, plugin, ViewCreated, IsVisible);

    internal async Task StartPresentationAsync()
    {
        _presentationLog = new PresentationLog(_lifetimeCancellation.Token);
        TracePresentation("start");
        await StartPresentationAsync(PluginDirectory, InitializePluginsAsync,
            Path.Combine(AppContext.BaseDirectory, "YoyoClawCompanion.exe"));
        TracePresentation(StartupRoute, _plugins?.PresenterId);
    }

    internal async Task StartPresentationAsync(string directory, Func<Task> initialize, string? rendererExe = null)
    {
        var expected = false;
        // A slow or invalid registry must not force a graphics allocation in
        // the controller. Skip the extra process for an empty installation.
        var installed = true;
        try { (installed, expected) = await InspectStartupAsync(directory).WaitAsync(TimeSpan.FromMilliseconds(300)); }
        catch (Exception error) { LogPlugin(error.Message); }
        if (installed && rendererExe != null) EnableRenderer(rendererExe);
        if (_lifetimeCancellation.IsCancellationRequested) return;
        if (!expected)
        {
            if (IsRenderHost)
            {
                _ = ObserveStartupAsync(initialize);
                StartRenderHost();
            }
            else { EnsureIslandView(); Show(); }
            return;
        }
        await StartWithPresenterAsync(initialize);
    }

    internal async Task StartWithPresenterAsync(Func<Task> initialize)
    {
        _awaitingPresentation = true;
        // A timeout can complete off-thread. Make the decision against the current
        // lease on the window dispatcher, including acquire/release in one turn.
        var timeout = Task.Delay(1600, _lifetimeCancellation.Token);
        _ = ObserveStartupAsync(initialize);
        await Task.WhenAny(_firstLease.Task, timeout).ConfigureAwait(false);
        await Dispatcher.InvokeAsync(WaitForMountOrFinishAsync).Task.Unwrap();
    }

    private async Task WaitForMountOrFinishAsync()
    {
        // A published manifest alone is not consent. Only a connected surface
        // gets grace, bounded across disconnects and repeated progress packets.
        if (!_firstLease.Task.IsCompleted && !_lifetimeCancellation.IsCancellationRequested &&
            _plugins?.WaitingForMount == true)
        {
            TracePresentation("mount-grace");
            var manager = _plugins;
            var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void EndWait() => ended.TrySetResult();
            manager.MountWaitEnded += EndWait;
            try { await Task.WhenAny(_firstLease.Task, ended.Task, Task.Delay(2000, _lifetimeCancellation.Token)); }
            finally { manager.MountWaitEnded -= EndWait; }
        }
        FinishPresentationStartup();
    }

    private void FinishPresentationStartup()
    {
        _awaitingPresentation = false;
        if (_lifetimeCancellation.IsCancellationRequested) return;
        if (!ExternalPresentationActive)
        {
            StartupRoute = "fallback";
            if (IsRenderHost) { StartRenderHost(); return; }
            EnsureIslandView();
            Show();
            return;
        }
        StartupRoute = "direct";
        _rendererReturning = true;
        _deferredWindow = true;
        if (ViewCreated) HideIslandForFocusMode();
        ApplySettings(_settings, false);
        StartServices();
    }

    private async Task ObserveStartupAsync(Func<Task> initialize)
    {
        try { await initialize(); }
        catch (Exception error) { LogPlugin(error.Message); _firstLease.TrySetResult(); }
    }

    private void StartServices()
    {
        if (_servicesStarted) return;
        _servicesStarted = true;
        if (_settings.EnableSystemNotifications) _ = ConfigureSystemNotificationsAsync();
        _ = RefreshStatusAsync();
        _refreshTimer.Start();
        if (_settings.AutoCheckForUpdates) _ = _updateService.CheckAsync();
    }

    private void PublishPluginSnapshot(string json) => _plugins?.BroadcastSnapshot(json);
    private void UpdatePluginSettings() => _plugins?.Configure();
    private void StopPlugins() { StatusSnapshotStore.Published -= PublishPluginSnapshot; ClosePluginMenu(); _plugins?.Close(); }
    private async Task HandlePluginRequest(PluginSession session, PluginPacket packet)
    {
        switch (packet.Type)
        {
            case "provider": if (_settings.EnableAppLaunch) { var name = packet.Read<ProviderRequest>().Name; OpenProviderFromMenu(ProviderKey(name)); } break;
            case "settings": OpenHome(); break;
            case "menu": if (ExternalPresentationActive && _plugins?.PresenterId == session.Installed.Manifest.Id) { var menu = packet.Read<MenuRequest>(); OpenPluginContextMenu(menu.Selected, menu.X, menu.Y); } break;
            case "open-notice": var result = await NotificationAppLauncher.OpenAsync(packet.Read<NoticeOpenRequest>().AppId); var feedback = NotificationAppLauncher.Feedback(result); session.Reply(packet.RequestId, feedback == null, feedback); break;
            case "mute-notice": var notice = packet.Read<NoticeMuteRequest>(); await IgnoreNotificationRuleAsync(new NotificationTitleRule(notice.AppId, notice.Title.Trim(), notice.Source)); session.Reply(packet.RequestId, true); break;
        }
    }
    private static string ProviderKey(string name) => name switch { "Codex" => "codex", "WorkBuddy" => "workbuddy", "YOYO" or "YOYO Claw" => "yoyo", "DeepSeek Harness" => "deepseek", "豆包工作" => "doubao", "千问办公" => "qwen", _ => name };
    private PopupDismissObserver? _pluginMenuDismiss;
    private void ClosePluginMenu()
    {
        _pluginMenuDismiss?.Dispose();
        _pluginMenuDismiss = null;
        var menu = _pluginMenu;
        _pluginMenu = null;
        menu?.Close();
    }

    // Use physical screen coordinates directly. A hosted island may have no
    // presentation source at all, or a hidden owner on another monitor.
    private RoundedTrayMenu BuildPluginMenu(string selected)
    {
        var light = IsLightTheme;
        var menu = new RoundedTrayMenu
        {
            ShowImageMargin = true, ShowCheckMargin = false, DropShadowEnabled = false,
            Renderer = new TrayMenuRenderer(light),
            Font = new System.Drawing.Font("Microsoft YaHei UI", 9.5f)
        };
        var secondary = light ? System.Drawing.Color.DimGray : System.Drawing.Color.Silver;
        var provider = ProviderKey(selected);
        foreach (var entry in GetProviderMenuEntries().OrderByDescending(e => e.Key == provider))
        {
            var item = App.CreateTrayItem("打开 " + entry.Label, TrayMenuGraphics.Dot(App.ParseColor(entry.Color)),
                (_, _) => Dispatcher.BeginInvoke(() => OpenProviderFromMenu(entry.Key)));
            item.Enabled = entry.CanLaunch && _settings.EnableAppLaunch;
            item.ShortcutKeyDisplayString = entry.CanLaunch ? "↗" : "未找到";
            menu.Items.Add(item);
        }
        if (menu.Items.Count > 0) menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add(App.CreateTrayItem("设置", TrayMenuGraphics.LineIcon("home", secondary),
            (_, _) => Dispatcher.BeginInvoke(OpenHome)));
        var presenter = _plugins?.PresenterId;
        var disable = App.CreateTrayItem("停用呈现插件", TrayMenuGraphics.LineIcon("exit", secondary),
            (_, _) => Dispatcher.BeginInvoke(() => { if (presenter != null && presenter == _plugins?.PresenterId) _plugins.DisablePresenter(); }));
        disable.Tag = "danger";
        menu.Items.Add(disable);
        menu.MeasureRows();
        return menu;
    }

    private void OpenPluginContextMenu(string selected, int x, int y)
    {
        if (!ExternalPresentationActive) return;
        ClosePluginMenu();
        var menu = BuildPluginMenu(selected);
        _pluginMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (_pluginMenu == menu)
            {
                _pluginMenu = null;
                _pluginMenuDismiss?.Dispose();
                _pluginMenuDismiss = null;
            }
            Dispatcher.BeginInvoke(() => menu.Dispose());
        };
        var anchor = new System.Drawing.Point(x, y);
        var area = System.Windows.Forms.Screen.FromPoint(anchor).WorkingArea;
        var size = menu.GetPreferredSize(System.Drawing.Size.Empty);
        anchor.X = Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - Math.Max(size.Width,menu.MinimumSize.Width)));
        anchor.Y = Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - size.Height));
        try { menu.Show(anchor); }
        catch (Exception error)
        {
            LogPlugin("menu display failed: " + error.GetType().Name);
            if (_pluginMenu == menu) _pluginMenu = null;
            menu.Dispose();
            return;
        }
        if (_pluginMenu != menu) return;
        if (!menu.Visible) { _pluginMenu = null; menu.Dispose(); return; }
        try
        {
            _pluginMenuDismiss = new(() => new PopupDismissObserver.Region(menu.Left, menu.Top, menu.Width, menu.Height, 13 * menu.DeviceDpi / 96d),
                action => Dispatcher.BeginInvoke(action), () => { if (_pluginMenu == menu) menu.Close(); });
        }
        catch (System.ComponentModel.Win32Exception error) { LogPlugin(error.Message); } // AutoClose remains available.
    }
}
