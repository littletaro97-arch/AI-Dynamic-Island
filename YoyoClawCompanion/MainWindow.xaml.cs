using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using YoyoClawCompanion.Services;
using Brush = System.Windows.Media.Brush;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;
using Size = System.Windows.Size;
using Application = System.Windows.Application;
using Cursors = System.Windows.Input.Cursors;
using NativeWindow = YoyoClawCompanion.Services.NativeWindow;
using TextBlock = System.Windows.Controls.TextBlock;
using Canvas = System.Windows.Controls.Canvas;

namespace YoyoClawCompanion;

public partial class MainWindow : Window
{
    private const double IslandMargin = 16;
    private const double DefaultHostWidth = 456;
    private const double ShadowHorizontalMargin = 24;
    private static readonly Brush OnlineBrush = Brush("#3ED598"), BusyBrush = Brush("#F2C94C"), OfflineBrush = Brush("#727C90"), ErrorBrush = Brush("#F2686F"), AccentBrush = Brush("#8FA0FF");
    private readonly YoyoStatusService _statusService = new();
    private readonly WorkBuddyStatusService _workBuddyStatusService = new();
    private readonly WorkBuddyCreditsService _workBuddyCreditsService = new();
    private readonly CodexStatusService _codexStatusService = new();
    private readonly YoyoCheckinService _yoyoCheckinService = new();
    private readonly GitHubUpdateService _updateService = new();
    private ContextMenu _islandMenu = null!; // Created with the ordinary view.
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private CancellationTokenSource? _checkinCancellation;
    private YoyoCheckinSchedule _yoyoCheckinSchedule = new();
    private (bool Doubao, bool Qwen)? _officeVisibility;
    private readonly OfficeAssistantReader _officeReader = new();
    private OfficeAssistantStatus _doubao = new(false, 0, false), _qwen = new(false, 0, false);
    private readonly LatestSnapshotQueue<object> _statusSnapshots = new(StatusSnapshotStore.Write);
    private bool? _appliedLightTheme;
    private bool _hasAsyncSettingsSave;
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly DispatcherTimer _holdTimer = new() { Interval = TimeSpan.FromMilliseconds(420) };
    private readonly DispatcherTimer _enterTimer = new() { Interval = TimeSpan.FromMilliseconds(70) };
    private readonly DispatcherTimer _leaveTimer = new() { Interval = TimeSpan.FromMilliseconds(140) };
    private readonly DispatcherTimer _completionTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private readonly DispatcherTimer _passThroughTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly DispatcherTimer _fullscreenTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _zOrderTimer = new() { Interval = TimeSpan.FromMilliseconds(750) };
    private readonly DispatcherTimer _readyClockTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private string? _plainSummaryText;
    private Brush? _plainSummaryBrush;
    private bool _plainSummaryScroll;
    private IslandSettings _settings;
    private bool _holdArmed, _dragging, _dragMoved, _refreshing, _expanded, _finishingGesture;
    private bool _manualCollapseUntilPointerExit, _refreshAfterCurrent, _fullResetAfterCurrent;
    private bool _collapseHandlePressed, _suppressCollapseHandleClick;
    private bool _completionBaselineReady, _notificationHoldActive;
    private string? _activeCompletionNotice;
    private string? _activeSystemNotice;
    private string? _activeConfirmationNotice, _workBuddyConfirmationId;
    private string _latestCombinedResult = "尚未检测到任务结果";
    private Brush _secondaryTextBrush = Brush("#9AA5BC");
    private bool _isBalanceSummary, _focusModeHidden, _expandUp;
    private bool _anyBusy;
    private string? _balanceSummaryKey;
    private string? _appliedProviderOrder;
    private bool _reverseHoverHidden;
    private Rect _reverseHoverBoundsPixels;
    private bool _fullscreenOverrideActive, _islandAnimationInProgress;
    private bool _inactivityHidden;
    private bool _trayWakeActive;
    private DateTimeOffset _trayWakeIgnoreDeactivateUntil;
    private bool _taskbarTopmostOverride;
    private bool _horizontalExpansionCompensated;
    private bool _positionInitialized;
    private int _islandAnimationVersion, _reverseFadeVersion, _focusAnimationVersion;
    private double _collapsedAnchorTop;
    private double _collapsedLeftBeforeExpansion;
    private Point _dragStartCursorPixels;
    private double _dragStartWindowLeft, _dragStartWindowTop;
    private string? _stateFingerprint;
    private DateTimeOffset _lastStateChangeAt = DateTimeOffset.Now;
    private bool _appliedUnchangedAutoHide;
    private double _appliedUnchangedAutoHideMinutes;
    private DateTimeOffset _lastPathCapture = DateTimeOffset.MinValue;
    private bool _summaryMarqueeUpdatePending;
    private AnimationClock? _summaryMarqueeClock;
    private double _summaryMarqueeBaseSpeed;
    private (string Text, double Width, double Viewport, double Speed)? _summaryMarqueeKey;
    private readonly Lazy<Task<CodexResetReminderTracker>> _codexResetReminders =
        new(() => Task.Run(() => CodexResetReminderTracker.Load(CodexResetReminderTracker.StatePath)));
    private string? _highlightedProvider;
    private bool _doubaoInstalled, _qwenInstalled, _yoyoInstalled, _codexInstalled, _workBuddyInstalled;
    private readonly Dictionary<string, DateTimeOffset> _headlineBusySeenAt = new(StringComparer.OrdinalIgnoreCase);

    public MainWindow() : this(AppSettings.Load()) { }

    internal bool ViewCreated { get; private set; }

    // No HWND or XAML is needed to publish snapshots. Materialize once, before
    // first Show or a user action which needs a WPF owner/menu.
    private void EnsureIslandView([System.Runtime.CompilerServices.CallerMemberName] string reason = "")
    {
        if (ViewCreated) return;
        TracePresentation("create-" + reason, _plugins?.PresenterId);
        InitializeComponent();
        IslandShadowLayer.Attach(Island, (System.Windows.Media.Effects.Effect)FindResource("IslandShadow"));
        SummaryViewport.SizeChanged += (_, _) => ScheduleSummaryMarquee();
        Icon = App.CreateWindowIcon();
        ConfigureIslandMenu();
        ViewCreated = true;
        if (_deferredWindow)
        {
            HideIslandForFocusMode();
            if (ExternalPresentationActive) ApplySettings(_settings, false);
        }
    }

    internal MainWindow(IslandSettings settings, bool deferView = false)
    {
        _settings = settings;
        if (!deferView) EnsureIslandView();
        InitializeProviderSuppression();
        InitializeSystemNotifications();
        Loaded += OnLoaded;
        SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(WindowProc);
        _refreshTimer.Tick += async (_, _) => await RefreshStatusAsync();
        _holdTimer.Tick += (_, _) => ArmDrag();
        _enterTimer.Tick += (_, _) => { _enterTimer.Stop(); ExpandIsland(); };
        _leaveTimer.Tick += (_, _) => TryCollapseAfterPointerExit();
        _completionTimer.Tick += (_, _) => NotificationHold_Tick();
        _passThroughTimer.Tick += (_, _) => CheckReverseHoverExit();
        _fullscreenTimer.Tick += (_, _) => UpdateFullscreenOverride();
        _zOrderTimer.Tick += (_, _) => EnsureTaskbarZOrder();
        _readyClockTimer.Tick += (_, _) => UpdateReadyClockText();
        _codexStatusService.LimitsUpdated += CodexLimitsUpdated;
        Deactivated += MainWindow_Deactivated;
        SystemEvents.UserPreferenceChanged += SystemThemeChanged;
        Closed += (_, _) => { StopPlugins(); _statusSnapshots.Stop(); if (_hasAsyncSettingsSave) AppSettings.Save(_settings); _checkinCancellation?.Cancel(); _checkinCancellation?.Dispose(); _lifetimeCancellation.Cancel(); _lifetimeCancellation.Dispose(); StopSummaryMarquee(); StopWindowTimers(); _codexStatusService.LimitsUpdated -= CodexLimitsUpdated; _codexStatusService.Dispose(); _workBuddyStatusService.Dispose(); _deepSeekStatusService.Dispose(); SystemEvents.UserPreferenceChanged -= SystemThemeChanged; };
    }

    private void StopWindowTimers()
    {
        CancelNotificationHold();
        foreach (var timer in new[] { _refreshTimer, _holdTimer, _enterTimer, _leaveTimer, _passThroughTimer,
            _fullscreenTimer, _zOrderTimer, _readyClockTimer }) timer.Stop();
    }

    internal IslandSettings CurrentSettings => _settings;
    internal GitHubUpdateService UpdateService => _updateService;
    internal event EventHandler? PositionChanged;
    internal event EventHandler? ProviderAvailabilityChanged;
    private double CollapsedHeight => _settings.IslandHeight;
    internal void OpenHomeFromExternalRequest() => OpenHome();
    internal void OpenRenderingOptionsFromExternalRequest()
    {
        OpenSettingsInterface(revealField: "UseSoftwareRendering");
    }
    internal void RefreshFromExternalRequest() => _ = ResetAndRefreshStatusAsync();
    internal void NotifyStatusChangedFromExternalRequest()
    {
        if (!ViewCreated && !_servicesStarted) return; // First service poll is still pending.
        if (_refreshing) _refreshAfterCurrent = true;
        else _ = RefreshStatusAsync();
    }
    internal void WakeFromTray()
    {
        if (IsRenderHost && !ExternalPresentationActive)
        {
            if (_renderer is { Stopping: false }) _renderer.Send(new("wake"));
            else _rendererWake = true;
            return;
        }
        if (ExternalPresentationActive || !ViewCreated) return;
        _lastStateChangeAt = DateTimeOffset.Now;
        _inactivityHidden = false;
        _trayWakeActive = true;
        _manualCollapseUntilPointerExit = false;
        _leaveTimer.Stop();
        _trayWakeIgnoreDeactivateUntil = DateTimeOffset.Now.AddMilliseconds(450);
        RestoreReverseHoverIsland();
        ShowIslandForFocusMode(animate: true);
        ExpandIsland(true);
        Activate();
    }

    private void MainWindow_Deactivated(object? sender, EventArgs e)
    {
        if (!_trayWakeActive || DateTimeOffset.Now < _trayWakeIgnoreDeactivateUntil) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (!_trayWakeActive || DateTimeOffset.Now < _trayWakeIgnoreDeactivateUntil || Island.ContextMenu?.IsOpen == true) return;
            _trayWakeActive = false;
            CollapseIsland(true);
        }, DispatcherPriority.Input);
    }

    internal void StartYoyoCheckinFromSettings()
    {
        _checkinCancellation?.Cancel();
        _checkinCancellation?.Dispose();
        _checkinCancellation = null;
        _yoyoCheckinSchedule = new();
        TryStartYoyoCheckin();
    }

    private void ConfigureIslandMenu()
    {
        _islandMenu = new ContextMenu();
        _islandMenu.Style = (Style)FindResource("IslandContextMenuStyle");
        _islandMenu.Opened += (_, _) => RebuildIslandMenu();
        _islandMenu.Closed += (_, _) =>
        {
            if (!_trayWakeActive && !Island.IsMouseOver && _expanded) _leaveTimer.Start();
        };
        Island.ContextMenu = _islandMenu; // Items are rebuilt on Opened from the current providers.
    }

    private void RebuildIslandMenu()
    {
        _islandMenu.Items.Clear();
        _islandMenu.Items.Add(CreateIslandMenuItem("打开主页", "MenuHomeIcon", (_, _) => OpenHome()));
        _islandMenu.Items.Add(CreateIslandSeparator());
        foreach (var provider in GetProviderMenuEntries())
        {
            var dot = new System.Windows.Shapes.Ellipse { Width = 9, Height = 9, Fill = Brush(provider.Color), VerticalAlignment = VerticalAlignment.Center };
            var item = CreateIslandMenuItem($"打开 {provider.Label}", null, (_, _) => OpenProviderFromMenu(provider.Key), dot);
            item.InputGestureText = provider.CanLaunch ? "↗" : "未找到";
            item.IsEnabled = provider.CanLaunch;
            _islandMenu.Items.Add(item);
        }
        _islandMenu.Items.Add(CreateIslandSeparator());
        _islandMenu.Items.Add(CreateIslandMenuItem("重置并重新检测", "MenuRefreshIcon", (_, _) => RequestReset()));
        _islandMenu.Items.Add(CreateIslandMenuItem("复制最近结果", "MenuCopyIcon", (_, _) => CopyLatestResult()));
        var wide = CreateIslandSeparator();
        wide.Margin = new Thickness(0, 9, 0, 5);
        _islandMenu.Items.Add(wide);
        var exit = CreateIslandMenuItem("退出", "MenuExitIcon", (_, _) => ExitIsland());
        exit.Tag = "danger";
        _islandMenu.Items.Add(exit);
    }

    private MenuItem CreateIslandMenuItem(string header, string? geometryResource, RoutedEventHandler click, UIElement? icon = null)
    {
        var item = new MenuItem { Header = header, Style = (Style)FindResource("IslandMenuItemStyle") };
        if (icon is not null) item.Icon = icon;
        else if (geometryResource is not null)
            item.Icon = new System.Windows.Shapes.Path
            {
                Data = (Geometry)FindResource(geometryResource), Stroke = _secondaryTextBrush, StrokeThickness = 1.8,
                Stretch = Stretch.Uniform, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            };
        item.Click += click;
        return item;
    }

    private Separator CreateIslandSeparator()
        => new() { Style = (Style)FindResource("IslandMenuSeparatorStyle"), Background = Brush(IsLightTheme ? "#16182033" : "#16FFFFFF") };

    private void CopyLatestResult()
    {
        var text = ActiveNoticeText;
        if (string.IsNullOrWhiteSpace(text)) return;
        try { System.Windows.Clipboard.SetText(text); } catch { }
    }


    private async Task ResetAndRefreshStatusAsync()
    {
        if (_lifetimeCancellation.IsCancellationRequested) return;
        if (!IsRenderHost) EnsureIslandView();
        if (_refreshing)
        {
            _fullResetAfterCurrent = true;
            return;
        }

        _refreshTimer.Stop();
        _statusService.ResetCache();
        _codexStatusService.ResetCache();
        _workBuddyStatusService.ResetCache();
        _deepSeekStatusService.ResetCache();
        _seenCompletionEvents.Clear();
        _pendingCompletions.Clear();
        _workBuddyCreditsService.ResetCache();
        _completionBaselineReady = false;
        _workBuddyConfirmationId = null;
        _activeCompletionNotice = _activeConfirmationNotice = _activeSystemNotice = null;
        ClearProviderHighlight();
        _latestCombinedResult = "正在重新抓取三个应用的状态…";
        _stateFingerprint = null;
        _balanceSummaryKey = null;
        _anyBusy = false;
        _lastStateChangeAt = DateTimeOffset.Now;
        _inactivityHidden = false;
        _trayWakeActive = true;
        CancelNotificationHold();
        DiscardSystemToasts();
        UpdateRecentNotice();
        if (IsRenderHost)
        {
            _latestRenderState = null;
            _renderer?.Send(new("reset"));
            await RefreshStatusAsync();
            if (!_lifetimeCancellation.IsCancellationRequested) _refreshTimer.Start();
            return;
        }
        HeadlineText.Text = "正在重新检测";
        HeadlineText.Foreground = BusyBrush;
        SetPlainSummary("旧状态已清除 · 正在重新抓取");
        RecentResultText.Text = _latestCombinedResult;
        StateText.Text = CodexStateText.Text = WorkBuddyStateText.Text = "重新检测";
        StateText.Foreground = CodexStateText.Foreground = WorkBuddyStateText.Foreground = OfflineBrush;
        PointsText.Inlines.Clear();
        PointsText.Inlines.Add(new Run("· ") { Foreground = Brush("#182033") });
        PointsText.Inlines.Add(new Run("积分 --") { Foreground = AccentBrush });
        YoyoMiniDot.Fill = CodexMiniDot.Fill = WorkBuddyMiniDot.Fill = OfflineBrush;
        StateDot.Fill = CodexDot.Fill = WorkBuddyDot.Fill = OfflineBrush;
        RestoreReverseHoverIsland();
        ShowIslandForFocusMode(animate: true);
        ExpandIsland(true);

        if (_renderOutput != null) return;
        await RefreshStatusAsync();
        if (!_lifetimeCancellation.IsCancellationRequested) _refreshTimer.Start();
    }

    internal void SetQuotaScrollSpeed(double speed, bool persist = true)
    {
        if (_lifetimeCancellation.IsCancellationRequested) return;
        speed = Math.Clamp(speed, 8, 80);
        if (_settings.QuotaScrollSpeed == speed) return;
        _settings.QuotaScrollSpeed = speed;
        if (IsRenderHost) SendRenderSettings();
        else ScheduleSummaryMarquee();
        if (persist) PersistSettingsAsync();
    }

    internal void ApplySettings(IslandSettings settings, bool persist = true, bool refreshStatus = false, bool preserveMarquee = false)
    {
        settings.NormalizeInteraction();
        settings.CornerRadius = Math.Clamp(settings.CornerRadius, 0, 24);
        settings.Opacity = Math.Clamp(settings.Opacity, 0.55, 1);
        settings.IslandWidth = Math.Clamp(settings.IslandWidth, 190, 400);
        settings.ExpandedIslandWidth = Math.Clamp(settings.ExpandedIslandWidth ?? Math.Min(settings.IslandWidth + 100, 500),
            settings.IslandWidth, Math.Min(settings.IslandWidth + 100, 500));
        settings.IslandHeight = Math.Clamp(settings.IslandHeight, 32, 72);
        settings.HoverDelayMs = IslandSettings.NormalizeHoverDelay(settings.HoverDelayMs);
        settings.QuotaScrollSpeed = Math.Clamp(settings.QuotaScrollSpeed, 8, 80);
        settings.CompletionDisplaySeconds = Math.Clamp(settings.CompletionDisplaySeconds, 3, 30);
        settings.SystemNotificationDisplaySeconds = double.IsFinite(settings.SystemNotificationDisplaySeconds) ? Math.Clamp(settings.SystemNotificationDisplaySeconds, 3, 60) : 10;
        settings.CodexResetReminderMinutes = Math.Clamp(settings.CodexResetReminderMinutes, 1, 120);
        settings.MaxResponseLines = Math.Clamp(settings.MaxResponseLines, 1, 6);
        settings.TextSize = Math.Clamp(settings.TextSize, IslandSettings.MinimumTextSize, 16);
        settings.UnchangedAutoHideMinutes = Math.Clamp(settings.UnchangedAutoHideMinutes, 1, 60);
        settings.ThemeMode = settings.ThemeMode is "light" or "dark" ? settings.ThemeMode : "system";
        settings.DisplayMode = settings.DisplayMode == "activeOnly" ? "activeOnly" : "always";
        settings.ProviderOrder = NormalizeProviderOrder(settings.ProviderOrder);
        settings.PositionPreset = NormalizePositionPreset(settings.PositionPreset);
        _settings = settings;
        var officeVisibility = (settings.ShowDoubao, settings.ShowQwen);
        if (_officeVisibility != officeVisibility)
        {
            _officeVisibility = officeVisibility;
            if (_servicesStarted && ExternalPresentationActive) NotifyStatusChangedFromExternalRequest();
        }
        UpdatePluginSettings();
        if (_appliedUnchangedAutoHide != settings.EnableUnchangedAutoHide
            || Math.Abs(_appliedUnchangedAutoHideMinutes - settings.UnchangedAutoHideMinutes) > .01)
        {
            var wasHiddenByInactivity = _inactivityHidden;
            _appliedUnchangedAutoHide = settings.EnableUnchangedAutoHide;
            _appliedUnchangedAutoHideMinutes = settings.UnchangedAutoHideMinutes;
            _lastStateChangeAt = DateTimeOffset.Now;
            _inactivityHidden = false;
            if (wasHiddenByInactivity && IsLoaded) ShowIslandForFocusMode(animate: true);
        }
        if (!ViewCreated)
        {
            SendRenderSettings();
            ApplyBackgroundSettings(settings, persist, refreshStatus);
            return;
        }
        if (!settings.EnableReverseHover || ExternalPresentationActive) RestoreReverseHoverIsland();
        else if (!_expanded && !_islandAnimationInProgress && !_notificationHoldActive)
        {
            if (IsLoaded && Island.IsMouseOver) Dispatcher.BeginInvoke(HideIslandForReverseHover, DispatcherPriority.Input);
        }
        Island.CornerRadius = new CornerRadius(settings.CornerRadius);
        var selectionRadius = new CornerRadius(settings.CornerRadius);
        YoyoRowButton.Tag = selectionRadius;
        CodexRowButton.Tag = selectionRadius;
        WorkBuddyRowButton.Tag = selectionRadius;
        if (!_reverseHoverHidden)
        {
            Island.BeginAnimation(OpacityProperty, null);
            Island.Opacity = settings.Opacity;
        }
        if (!_expanded)
        {
            Island.BeginAnimation(WidthProperty, null);
            Island.BeginAnimation(HeightProperty, null);
            Island.Width = settings.IslandWidth;
            Island.Height = CollapsedHeight;
        }
        Topmost = settings.Topmost;
        ApplyProviderVisibility();
        ApplyProviderOrder();
        ApplyExpandedContentOrder();
        _enterTimer.Interval = TimeSpan.FromMilliseconds(settings.HoverDelayMs);
        if (!_notificationHoldActive) _completionTimer.Interval = TimeSpan.FromSeconds(_activeWindowsToast is not null ? settings.SystemNotificationDisplaySeconds : settings.CompletionDisplaySeconds);
        ApplyTypography();
        SetLaunchControls(settings.EnableAppLaunch);
        if (!settings.EnableHoverExpansion && !settings.EnableReverseHover && _expanded) CollapseIsland(true);
        ApplyTheme();
        if (_activeWindowsToast is not null) { FillSystemToastBatch(); UpdateRecentNotice(); SetSystemToastHeader(); }
        IslandShadowLayer.SetEnabled(settings.ShowShadow, IsLoaded);
        ApplyBackgroundSettings(settings, persist, refreshStatus);
        if (IsLoaded && _positionInitialized)
        {
            if (!_expanded)
            {
                ClampCollapsedPosition();
                UpdateCollapsedAnchorFromCurrentGeometry();
                OrientCollapsedIsland();
                SavePosition();
            }
            UpdateFullscreenOverride();
            UpdateDisplayMode();
            EnsureTaskbarZOrder();
        }
        if (!preserveMarquee || _summaryMarqueeKey?.Speed != settings.QuotaScrollSpeed) ScheduleSummaryMarquee();
    }

    private void ApplyBackgroundSettings(IslandSettings settings, bool persist, bool refreshStatus)
    {
        if (_renderOutput != null)
        {
            if (!settings.EnableSystemNotifications)
            {
                _pendingSystemToasts.Clear();
                if (_activeWindowsToast != null) EndCompletionNotice();
            }
            if (settings.EnableFullscreenActiveOnly && !_renderOffscreen) _fullscreenTimer.Start();
            else { _fullscreenTimer.Stop(); _fullscreenOverrideActive = false; }
            return;
        }
        ((App)Application.Current).SetTrayIconVisible(settings.ShowTrayIcon);
        if (!App.IsPreviewMode) StartupRegistration.SetEnabled(settings.StartWithWindows);
        if (ViewCreated && settings.EnableFullscreenActiveOnly && !ExternalPresentationActive) _fullscreenTimer.Start();
        else
        {
            _fullscreenTimer.Stop();
            _fullscreenOverrideActive = false;
        }
        if (persist) PersistSettingsAsync();
        if (refreshStatus && (IsLoaded || _deferredWindow)) _ = RefreshStatusAsync();
        if ((IsLoaded || _servicesStarted) && _systemNotificationEnabled != settings.EnableSystemNotifications) _ = ConfigureSystemNotificationsAsync();
    }

    internal void ApplyPresetSettings(IslandSettings settings)
    {
        var requestedX = settings.X;
        var requestedY = settings.Y;
        var requestedPreset = NormalizePositionPreset(settings.PositionPreset);
        ApplySettings(settings, persist: true, refreshStatus: true);
        if (_renderOutput == null) StartYoyoCheckinFromSettings();
        if (IsRenderHost) { SendRenderSettings(preset: true); return; }
        if (!IsLoaded || !_positionInitialized) return;

        if (settings.PrimaryDisplayPosition is not null)
        {
            RestorePreferredDisplay(true);
            return;
        }

        if (requestedPreset != "custom")
        {
            MoveToPositionPreset(requestedPreset);
            return;
        }
        if (requestedX is not double x || requestedY is not double y) return;
        if (_expanded || _islandAnimationInProgress) CompleteCollapseImmediately();
        Left = x - (Width - DefaultHostWidth) / 2;
        Top = y;
        _settings.PositionPreset = "custom";
        ClampCollapsedPosition();
        UpdateCollapsedAnchorFromCurrentGeometry();
        OrientCollapsedIsland();
        SavePosition();
        PositionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ApplyTypography()
    {
        var textSize = _settings.TextSize;
        var showTwoRows = (textSize + 2) * 1.3 + textSize * 1.3 <= CollapsedHeight - 4;
        HeadlineText.FontSize = showTwoRows ? textSize + 2 : textSize + 1;
        SummaryText.FontSize = SummaryTextClone.FontSize = showTwoRows ? textSize : textSize + 1;
        YoyoLabel.FontSize = CodexLabel.FontSize = WorkBuddyLabel.FontSize = DeepSeekLabel.FontSize = DoubaoLabel.FontSize = QwenLabel.FontSize = textSize + 1;
        StateText.FontSize = PointsText.FontSize = CodexStateText.FontSize = WorkBuddyStateText.FontSize = DeepSeekStateText.FontSize = DoubaoStateText.FontSize = QwenStateText.FontSize = textSize;
        RecentResultText.FontSize = textSize;

        var lineHeight = Math.Ceiling(textSize * 1.45);
        var rowHeight = Math.Max(24, Math.Ceiling(textSize * 1.7));
        RecentResultText.LineHeight = lineHeight;
        RecentResultText.MaxHeight = lineHeight * _settings.MaxResponseLines;
        ApplyExpandedContentOrder(rowHeight);
        HeaderRow.Height = new GridLength(Math.Max(30, CollapsedHeight - 2));

        HeadlineText.Visibility = Visibility.Visible;
        HeadlineText.VerticalAlignment = VerticalAlignment.Center;
        SummaryViewport.VerticalAlignment = VerticalAlignment.Center;
        System.Windows.Controls.Grid.SetRow(HeadlineText, 0);
        System.Windows.Controls.Grid.SetColumn(HeadlineText, 0);
        System.Windows.Controls.Grid.SetColumnSpan(HeadlineText, showTwoRows ? 2 : 1);
        System.Windows.Controls.Grid.SetRow(SummaryViewport, showTwoRows ? 1 : 0);
        System.Windows.Controls.Grid.SetRow(DismissOfflineButton, showTwoRows ? 1 : 0);
        System.Windows.Controls.Grid.SetColumn(SummaryViewport, showTwoRows ? 0 : 1);
        System.Windows.Controls.Grid.SetColumnSpan(SummaryViewport, showTwoRows ? 2 : 1);
        SummaryViewport.Margin = showTwoRows ? new Thickness(0) : new Thickness(10, 0, 0, 0);
        SummaryViewport.Height = Math.Ceiling(SummaryText.FontSize * 1.45);

        if (_expanded)
        {
            Island.BeginAnimation(HeightProperty, null);
            Island.Height = GetExpandedHeight();
        }
    }

    private double GetExpandedHeight()
    {
        var rowHeight = Math.Max(24, Math.Ceiling(_settings.TextSize * 1.7));
        var lineHeight = Math.Ceiling(_settings.TextSize * 1.45);
        return Math.Min(Height - IslandMargin * 2, 42 + CollapsedHeight + rowHeight * VisibleProviderOrder().Length + lineHeight * NoticeLineCount);
    }

    private static string NormalizeProviderOrder(string? value)
        => ProviderCatalog.NormalizeOrder(value);

    private static string NormalizePositionPreset(string? value)
        => value is "topLeft" or "topCenter" or "topRight" or "bottomLeft" or "bottomCenter" or "bottomRight"
            ? value
            : "custom";

    private string[] ProviderOrder()
    {
        var supported = ProviderCatalog.ParseOrder(_settings.ProviderOrder).Where(ProviderCatalog.IsKnown).ToList();
        supported.AddRange(ProviderCatalog.KnownKeys.Where(key => !supported.Contains(key, StringComparer.OrdinalIgnoreCase)));
        return supported.ToArray();
    }

    private string[] VisibleProviderOrder() => ProviderOrder().Where(IsProviderVisible).ToArray();

    private bool IsProviderInstalled(string provider) => provider switch
    {
        "yoyo" => _yoyoInstalled,
        "codex" => _codexInstalled,
        "workbuddy" => _workBuddyInstalled,
        "deepseek" => _deepSeekInstalled,
        "doubao" => _doubaoInstalled,
        "qwen" => _qwenInstalled,
        _ => false
    };

    private bool IsProviderVisible(string provider) => !_suppressedProviders.Contains(provider) && IsProviderInstalled(provider) && provider switch
    {
        "yoyo" => _settings.ShowYoyo,
        "codex" => _settings.ShowCodex,
        "workbuddy" => _settings.ShowWorkBuddy,
        "deepseek" => _settings.ShowDeepSeek,
        "doubao" => _settings.ShowDoubao,
        "qwen" => _settings.ShowQwen,
        _ => false
    };

    private static string ProviderLabel(string provider) => ProviderCatalog.DisplayName(provider);

    private void ApplyProviderOrder()
    {
        if (string.Equals(_appliedProviderOrder, _settings.ProviderOrder, StringComparison.Ordinal))
        {
            ApplyExpandedContentOrder();
            return;
        }
        var indicators = new Dictionary<string, UIElement>
        {
            ["yoyo"] = YoyoIndicatorButton,
            ["codex"] = CodexIndicatorButton,
            ["workbuddy"] = WorkBuddyIndicatorButton,
            ["deepseek"] = DeepSeekIndicatorButton,
            ["doubao"] = DoubaoIndicatorButton,
            ["qwen"] = QwenIndicatorButton
        };
        foreach (var indicator in indicators.Values) IndicatorPanel.Children.Remove(indicator);
        foreach (var provider in ProviderOrder())
            if (indicators.TryGetValue(provider, out var indicator)) IndicatorPanel.Children.Add(indicator);

        _appliedProviderOrder = _settings.ProviderOrder;
        ApplyExpandedContentOrder();
        _balanceSummaryKey = null;
    }

    private void ApplyProviderVisibility()
    {
        if (!ViewCreated) return;
        YoyoIndicatorButton.Visibility = IsProviderVisible("yoyo") ? Visibility.Visible : Visibility.Collapsed;
        CodexIndicatorButton.Visibility = IsProviderVisible("codex") ? Visibility.Visible : Visibility.Collapsed;
        WorkBuddyIndicatorButton.Visibility = IsProviderVisible("workbuddy") ? Visibility.Visible : Visibility.Collapsed;
        YoyoRowButton.Visibility = IsProviderVisible("yoyo") ? Visibility.Visible : Visibility.Collapsed;
        CodexRowButton.Visibility = IsProviderVisible("codex") ? Visibility.Visible : Visibility.Collapsed;
        WorkBuddyRowButton.Visibility = IsProviderVisible("workbuddy") ? Visibility.Visible : Visibility.Collapsed;
        PointsText.Visibility = IsProviderVisible("yoyo") && _settings.ShowYoyoCredits ? Visibility.Visible : Visibility.Collapsed;
        DeepSeekIndicatorButton.Visibility = IsProviderVisible("deepseek") ? Visibility.Visible : Visibility.Collapsed;
        DoubaoIndicatorButton.Visibility = IsProviderVisible("doubao") ? Visibility.Visible : Visibility.Collapsed;
        QwenIndicatorButton.Visibility = IsProviderVisible("qwen") ? Visibility.Visible : Visibility.Collapsed;
        DeepSeekRowButton.Visibility = IsProviderVisible("deepseek") ? Visibility.Visible : Visibility.Collapsed;
        DoubaoRowButton.Visibility = IsProviderVisible("doubao") ? Visibility.Visible : Visibility.Collapsed;
        QwenRowButton.Visibility = IsProviderVisible("qwen") ? Visibility.Visible : Visibility.Collapsed;
        ApplyExpandedContentOrder();
        _balanceSummaryKey = null;
    }

    private void ApplyExpandedContentOrder(double? statusRowHeight = null)
    {
        var rowHeight = statusRowHeight ?? Math.Max(24, Math.Ceiling(_settings.TextSize * 1.7));
        var replyFirst = _expandUp && _settings.PutReplyFirstWhenExpandedUp;
        ExpandedRow0.Height = new GridLength(0);
        ExpandedRow1.Height = new GridLength(0);
        ExpandedRow2.Height = new GridLength(0);
        ExpandedRow3.Height = new GridLength(0);
        ExpandedRow6.Height = ExpandedRow5.Height = ExpandedRow4.Height = new GridLength(0);

        var rows = new Dictionary<string, UIElement[]>
        {
            ["yoyo"] = [StateDot, YoyoLabel, StateText, PointsText, YoyoRowButton],
            ["codex"] = [CodexDot, CodexLabel, CodexStateText, CodexRowButton],
            ["workbuddy"] = [WorkBuddyDot, WorkBuddyLabel, WorkBuddyStateText, WorkBuddyRowButton],
            ["deepseek"] = [DeepSeekDot, DeepSeekLabel, DeepSeekStateText, DeepSeekRowButton],
            ["doubao"] = [DoubaoDot, DoubaoLabel, DoubaoStateText, DoubaoRowButton],
            ["qwen"] = [QwenDot, QwenLabel, QwenStateText, QwenRowButton]
        };
        var order = VisibleProviderOrder();
        // A zero-height row does not hide its children. Hide the complete provider
        // before compacting rows, so an old slot cannot overlap a remaining row.
        foreach (var (provider, elements) in rows)
            foreach (var element in elements)
                element.Visibility = IsProviderVisible(provider) && (element != PointsText || _settings.ShowYoyoCredits)
                    ? Visibility.Visible : Visibility.Collapsed;
        var replyRow = replyFirst ? 0 : order.Length;
        var definitions = new[] { ExpandedRow0, ExpandedRow1, ExpandedRow2, ExpandedRow3, ExpandedRow4, ExpandedRow5, ExpandedRow6 };
        definitions[replyRow].Height = new GridLength(1, GridUnitType.Star);
        for (var index = 0; index < order.Length; index++)
        {
            var targetRow = replyFirst ? index + 1 : index;
            definitions[targetRow].Height = new GridLength(rowHeight);
            if (rows.TryGetValue(order[index], out var elements))
                foreach (var element in elements) System.Windows.Controls.Grid.SetRow(element, targetRow);
        }
        System.Windows.Controls.Grid.SetRow(RecentBorder, replyRow);
        RecentBorder.Margin = replyFirst ? new Thickness(0, 0, 0, 6) : new Thickness(0, 6, 0, 0);
        ApplyCollapseHandlePosition();
    }

    private void ApplyCollapseHandlePosition()
    {
        System.Windows.Controls.Grid.SetRow(CollapseHandleButton, _expandUp ? 0 : 1);
        CollapseHandleButton.VerticalAlignment = _expandUp ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        CollapseHandleButton.VerticalContentAlignment = _expandUp ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        CollapseHandleButton.Margin = _expandUp ? new Thickness(0, -8, 0, 0) : new Thickness(0, 0, 0, -8);
    }

    internal void ResetPosition()
        => MoveToPositionPreset("topCenter");

    internal void MoveToPositionPreset(string preset)
    {
        if (_displayPlacementsInitialized)
        {
            var displays = ConnectedDisplays;
            if (displays.Count > 0) MoveToDisplayPreset(preset, DisplayPlacement.Resolve(displays, _settings.PreferredDisplayId));
            return;
        }
        preset = NormalizePositionPreset(preset);
        if (preset == "custom") return;
        if (_expanded || _islandAnimationInProgress) CompleteCollapseImmediately();
        Island.UpdateLayout();
        var bounds = GetIslandScreenPixelBounds();
        var monitor = NativeWindow.GetMonitorBounds(new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2));
        const double edgePadding = 8;
        var targetLeft = preset switch
        {
            "topLeft" or "bottomLeft" => monitor.Left + edgePadding,
            "topRight" or "bottomRight" => monitor.Right - bounds.Width - edgePadding,
            _ => monitor.Left + (monitor.Width - bounds.Width) / 2
        };
        var targetTop = preset.StartsWith("bottom", StringComparison.Ordinal)
            ? monitor.Bottom - bounds.Height - edgePadding
            : monitor.Top + edgePadding;
        var correction = DevicePixelsToDips(new Vector(targetLeft - bounds.Left, targetTop - bounds.Top));
        Left += correction.X;
        Top += correction.Y;
        _settings.PositionPreset = preset;
        UpdateCollapsedAnchorFromCurrentGeometry();
        OrientCollapsedIsland();
        ClampCollapsedPosition();
        UpdateCollapsedAnchorFromCurrentGeometry();
        SavePosition();
        PositionChanged?.Invoke(this, EventArgs.Empty);
    }

    internal void NudgePosition(double horizontal, double vertical)
    {
        if (_expanded || _islandAnimationInProgress) CompleteCollapseImmediately();
        Left += horizontal;
        Top += vertical;
        _settings.PositionPreset = "custom";
        ClampCollapsedPosition();
        UpdateCollapsedAnchorFromCurrentGeometry();
        OrientCollapsedIsland();
        SavePosition();
        PositionChanged?.Invoke(this, EventArgs.Empty);
    }

    private IntPtr WindowProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != 0x0084) return IntPtr.Zero;
        if (ExternalPresentationActive) { handled = true; return new IntPtr(-1); }
        if (_focusModeHidden || _reverseHoverHidden || Island.Visibility != Visibility.Visible)
        {
            handled = true;
            return new IntPtr(-1);
        }
        var packed = lParam.ToInt64();
        var point = PointFromScreen(new Point((short)(packed & 0xFFFF), (short)((packed >> 16) & 0xFFFF)));
        var bounds = Island.TransformToAncestor(this).TransformBounds(new Rect(0, 0, Island.ActualWidth, Island.ActualHeight));
        if (bounds.Contains(point)) return IntPtr.Zero;
        handled = true;
        return new IntPtr(-1);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        var savedX = _settings.X;
        var savedY = _settings.Y;
        ApplySettings(_settings, false);
        if (savedX is double x && savedY is double y)
        {
            Left = x;
            Top = y;
            await Dispatcher.InvokeAsync(() => { if (!_lifetimeCancellation.IsCancellationRequested) ClampCollapsedPosition(); }, DispatcherPriority.Loaded);
        }
        else if (!_renderOffscreen) ResetPosition();
        if (_lifetimeCancellation.IsCancellationRequested) return;
        _collapsedAnchorTop = Top;
        OrientCollapsedIsland();
        _positionInitialized = true;
        InitializeDisplayPlacements();
        if (_renderOutput != null)
        {
            if (!_renderOffscreen)
            {
                UpdateFullscreenOverride();
                _zOrderTimer.Start();
            }
            _renderLoaded.TrySetResult();
            return;
        }
        if (_plugins == null) await InitializePluginsAsync();
        if (_lifetimeCancellation.IsCancellationRequested) return;
        StartOrdinaryServices();
    }

    internal void StartOrdinaryServices()
    {
        if (_servicesStarted)
        {
            if (!ExternalPresentationActive) ResumeOrdinaryPresentation();
            return;
        }
        StartServices();
        if (!ExternalPresentationActive) _zOrderTimer.Start();
        if (_settings.EnableFullscreenActiveOnly && !ExternalPresentationActive) _fullscreenTimer.Start();
    }

    private void SavePosition()
    {
        if (!IsLoaded) return;
        _settings.X = _expanded
            ? _collapsedLeftBeforeExpansion
            : Left + (Width - DefaultHostWidth) / 2;
        _settings.Y = _expandUp ? _collapsedAnchorTop : Top;
        if (_displayPlacementsInitialized) CaptureDisplayPosition();
        PersistSettingsAsync();
    }

    private void PersistSettingsAsync()
    {
        if (_renderOutput != null)
        {
            if (_positionInitialized)
                _renderOutput.Send(new RenderReply("position", new(_settings.X, _settings.Y, _settings.PositionPreset,
                    _settings.PreferredDisplayId, _settings.PrimaryDisplayPosition, _settings.SecondaryDisplayPositions)));
            return;
        }
        if (_renderOffscreen) return;
        _hasAsyncSettingsSave = true;
        _ = AppSettings.SaveAsync(_settings);
    }

    private async Task RefreshStatusAsync()
    {
        if (_lifetimeCancellation.IsCancellationRequested) return;
        if (_renderOutput != null) { _renderOutput.Send(new RenderReply("refresh")); return; }
        TryStartYoyoCheckin();
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            CaptureExecutablePaths();
            var readQwen = _settings.ShowQwen;
            var (presence, qwen) = await Task.Run(() =>
            {
                var captured = ApplicationLocator.CaptureProviderPresence();
                return (captured, readQwen ? _officeReader.ReadQwen(captured) :
                    new OfficeAssistantStatus(captured.QwenProcesses > 0, captured.QwenProcesses, captured.QwenForeground));
            });
            _doubao = new(presence.DoubaoProcesses > 0, presence.DoubaoProcesses, presence.DoubaoForeground);
            _qwen = qwen;
            if (_lifetimeCancellation.IsCancellationRequested) return;
            var workBuddyTask = MeasureAsync(_workBuddyStatusService.ReadAsync(presence.WorkBuddy));
            var workBuddyCreditsTask = MeasureAsync(Task.Run(() => _workBuddyCreditsService.ReadAsync(_settings.ShowWorkBuddyCredits)));
            var codexTask = MeasureAsync(_codexStatusService.ReadAsync(_settings.EnableCodexActivityDetection, _settings.ShowCodexLimits, presence.Codex));
            var yoyoTask = MeasureAsync(_statusService.ReadAsync(presence.Yoyo));
            var deepSeekTask = Task.Run(() => _deepSeekStatusService.ReadAsync(_settings.DeepSeekExecutablePath, presence.DeepSeek));

            // Codex activity is intentionally applied first. Slow YOYO bridge or quota reads must not
            // delay the visible busy state or active-only island wake-up.
            var codexResult = await codexTask;
            var codex = codexResult.Value;
            if (!ExternalPresentationActive && !_lifetimeCancellation.IsCancellationRequested)
            {
                if (ViewCreated) ApplyCodexVisualState(codex, provisional: true);
                else if (codex.IsBusy) _renderer?.Send(new("codex", Codex: codex with { Completions = null }));
            }

            var statusResult = await yoyoTask;
            var workBuddyResult = await workBuddyTask;
            var workBuddyCreditsResult = await workBuddyCreditsTask;
            var status = statusResult.Value;
            var workBuddy = workBuddyResult.Value;
            var workBuddyCredits = workBuddyCreditsResult.Value;
            _deepSeekStatus = await deepSeekTask;
            if (_lifetimeCancellation.IsCancellationRequested) return;
            _menuBusy = (codex.IsBusy, workBuddy.IsBusy, status.IsBusy);
            _providerRunning["doubao"] = _doubao.running;
            _providerRunning["qwen"] = _qwen.running;
            UpdateSuppressedProviders(status.IsYoyoRunning, codex.IsRunning, workBuddy.IsRunning, _deepSeekStatus.IsRunning);
            if (ViewCreated && !ExternalPresentationActive) ApplyOrdinaryRows(status, codex, workBuddy, workBuddyCredits);
            if (IsRenderHost)
            {
                // Retain only the last visible state, never the providers' event histories.
                _latestRenderState = new(status with { Completions = null }, codex with { Completions = null },
                    workBuddy with { Completions = null }, workBuddyCredits, _deepSeekStatus with { Completions = _deepSeekStatus.Completions?.OrderByDescending(c => c.CompletedAt).Take(1).ToArray() }, _doubao, _qwen);
                _renderer?.Send(new("state", State: _latestRenderState));
            }
            _codexDecisionStatus = codex;
            _plugins?.Question(IsProviderVisible("codex") && _settings.EnableCodexConfirmationNotifications && codex.RequiresConfirmation ? codex.ConfirmationId : null, codex.ConfirmationPrompt);
            if (ExternalPresentationActive)
            {
                // Prompts are delivered through the plugin. Do not arm a hidden
                // notification timer or consume the ordinary island's decision ID.
                _pendingCompletions.Clear();
                _activeCompletionNotice = _activeSystemNotice = _activeConfirmationNotice = null;
                _codexDecisionNoticeId = _deepSeekConfirmationId = _workBuddyConfirmationId = null;
            }
            else if (ViewCreated) UpdateConfirmationNotice(workBuddy);
            var completion = DetectCompletion(status, codex, workBuddy);
            if (completion is null && _activeConfirmationNotice is null && _activeWindowsToast is null &&
                !((ExternalPresentationActive || IsRenderHost) && (HasCodexDecision || workBuddy.RequiresConfirmation || _deepSeekStatus.RequiresConfirmation)))
                await UpdateCodexResetReminder(codex);
            if (_lifetimeCancellation.IsCancellationRequested) return;
            UpdateRecentNotice();
            UpdateBusyState(status, codex, workBuddy);
            if (ViewCreated) UpdateInactivityState(status, codex, workBuddy, workBuddyCredits);
            _refreshTimer.Interval = TimeSpan.FromSeconds(_anyBusy ? 2 : 5);
            if (ViewCreated && !ExternalPresentationActive) UpdateHeadline(status, codex, workBuddy, workBuddyCredits);
            WriteStatusSnapshot(status, codex, workBuddy, workBuddyCredits,
                new RefreshTimings(statusResult.ElapsedMilliseconds, codexResult.ElapsedMilliseconds,
                    workBuddyResult.ElapsedMilliseconds, workBuddyCreditsResult.ElapsedMilliseconds));
            if (_activeConfirmationNotice is null && completion is not null && _settings.EnableCompletionNotifications) ShowCompletionNotice(completion);
            else UpdateDisplayMode();
            TryShowNextSystemToast();
        }
        catch (Exception error)
        {
            if (_lifetimeCancellation.IsCancellationRequested) return;
            if (!ViewCreated) { _renderer?.Send(new("error", Text: error.GetType().Name)); return; }
            HeadlineText.Text = "状态刷新失败";
            HeadlineText.Foreground = ErrorBrush;
            SetPlainSummary(error.GetType().Name);
        }
        finally
        {
            _refreshing = false;
            if (_lifetimeCancellation.IsCancellationRequested) _fullResetAfterCurrent = _refreshAfterCurrent = false;
            else if (_fullResetAfterCurrent)
            {
                _fullResetAfterCurrent = false;
                _refreshAfterCurrent = false;
                _ = ResetAndRefreshStatusAsync();
            }
            else if (_refreshAfterCurrent)
            {
                _refreshAfterCurrent = false;
                _ = RefreshStatusAsync();
            }
        }
    }

    private void ApplyOrdinaryRows(YoyoStatus status, CodexStatus codex, WorkBuddyStatus workBuddy, WorkBuddyCredits workBuddyCredits)
    {
        ApplyDeepSeekState();
        ApplyOfficeState(_doubao, DoubaoMiniDot, DoubaoDot, DoubaoStateText);
        ApplyOfficeState(_qwen, QwenMiniDot, QwenDot, QwenStateText);
        WorkBuddyMiniDot.Fill = !workBuddy.IsRunning ? OfflineBrush : !workBuddy.DataAvailable ? ErrorBrush : workBuddy.IsBusy ? BusyBrush : OnlineBrush;
        YoyoMiniDot.Fill = !status.IsYoyoRunning ? OfflineBrush : !status.TaskStatusAvailable ? ErrorBrush : status.IsBusy ? BusyBrush : status.LastTaskFailed ? ErrorBrush : OnlineBrush;
        StateDot.Fill = YoyoMiniDot.Fill;
        WorkBuddyDot.Fill = WorkBuddyMiniDot.Fill;
        SetStatusInlines(PointsText, ("· ", _secondaryTextBrush),
            (status.RemainingPoints is double remaining ? $"{remaining:0.##} 积分" : "积分 --", AccentBrush));
        StateText.Text = !status.IsYoyoRunning ? "未运行" : !status.TaskStatusAvailable ? "接口不可用" : status.IsBusy ? "忙碌中" : status.LastTaskFailed ? "最近任务失败" : "空闲";
        StateText.Foreground = YoyoMiniDot.Fill;
        ApplyCodexVisualState(codex, provisional: false);
        SetWorkBuddyStateText(workBuddy, workBuddyCredits);
        _latestCombinedResult = SelectLatestResponse(status, codex, workBuddy);
    }

    private void UpdateBusyState(YoyoStatus status, CodexStatus codex, WorkBuddyStatus workBuddy)
    {
        _anyBusy = (IsProviderVisible("yoyo") && status.IsBusy)
            || (IsProviderVisible("codex") && codex.IsBusy)
            || (IsProviderVisible("workbuddy") && workBuddy.IsBusy)
            || (IsProviderVisible("deepseek") && _deepSeekStatus.IsBusy) || (IsProviderVisible("qwen") && _qwen.busy);
    }

    private void CodexLimitsUpdated(object? sender, EventArgs e)
        => Dispatcher.BeginInvoke(() =>
        {
            if (_refreshing) _refreshAfterCurrent = true;
            else _ = RefreshStatusAsync();
        });

    private void ApplyCodexVisualState(CodexStatus codex, bool provisional)
    {
        CodexMiniDot.Fill = !codex.IsRunning ? OfflineBrush : codex.IsBusy || codex.RequiresConfirmation ? BusyBrush : OnlineBrush;
        CodexDot.Fill = CodexMiniDot.Fill;
        SetCodexStateText(codex);
        if (!provisional || !codex.IsBusy || !IsProviderVisible("codex")) return;

        _anyBusy = true;
        _refreshTimer.Interval = TimeSpan.FromSeconds(2);
        var now = DateTimeOffset.UtcNow;
        _headlineBusySeenAt["codex"] = now;
        if (_headlineBusySeenAt.Any(pair => pair.Key != "codex" && IsProviderVisible(pair.Key) && now - pair.Value <= TimeSpan.FromSeconds(4)))
        {
            if (UsesActiveOnlyDisplay && !_notificationHoldActive) ShowIslandForFocusMode();
            return;
        }
        HeadlineText.Text = "Codex 执行中";
        HeadlineText.Foreground = BusyBrush;
        SetPlainSummary(CodexSummary(codex));
        if (UsesActiveOnlyDisplay && !_notificationHoldActive) ShowIslandForFocusMode();
    }

    private (bool Codex, bool WorkBuddy, bool Yoyo) _menuBusy;
    internal IReadOnlyList<ProviderMenuEntry> GetProviderMenuEntries()
    {
        var entries = new List<ProviderMenuEntry>();
        foreach (var key in ProviderOrder().Where(key => IsProviderInstalled(key) && !_suppressedProviders.Contains(key)))
        {
            // The tray uses the last poll even if no island controls exist yet.
            if (!ViewCreated || ExternalPresentationActive || key is "doubao" or "qwen")
            {
                var running = _providerRunning.GetValueOrDefault(key);
                var busy = key switch
                {
                    "codex" => _menuBusy.Codex, "workbuddy" => _menuBusy.WorkBuddy,
                    "yoyo" => _menuBusy.Yoyo, "deepseek" => _deepSeekStatus.IsBusy, "qwen" => _qwen.busy, "doubao" => _doubao.busy, _ => false
                };
                var dot = !running ? OfflineBrush : busy ? BusyBrush : OnlineBrush;
                entries.Add(new(key, ProviderLabel(key), !running ? "未运行" : busy ? "忙碌中" : "空闲",
                    BrushColor(dot), _settings.EnableAppLaunch));
                continue;
            }
            var (state, color, available) = key switch
            {
                "yoyo" => (StateText.Text, BrushColor(YoyoMiniDot.Fill), CanLaunchYoyo()),
                "codex" => (InlineText(CodexStateText), BrushColor(CodexMiniDot.Fill), CanLaunchCodex()),
                "workbuddy" => (InlineText(WorkBuddyStateText), BrushColor(WorkBuddyMiniDot.Fill), CanLaunchWorkBuddy()),
                "deepseek" => (DeepSeekStateText.Text, BrushColor(DeepSeekMiniDot.Fill), ApplicationLocator.FindDeepSeekExecutable(_settings.DeepSeekExecutablePath) is not null),
                _ => ("未知来源", "#727C90", false)
            };
            entries.Add(new ProviderMenuEntry(key, ProviderLabel(key), state, color, _settings.EnableAppLaunch && available));
        }
        return entries;
    }

    private static string InlineText(TextBlock target)
        => string.Concat(target.Inlines.OfType<Run>().Select(run => run.Text));

    private static string BrushColor(System.Windows.Media.Brush? brush)
        => brush is SolidColorBrush solid ? solid.Color.ToString() : "#727C90";

    private bool CanLaunchYoyo()
        => ApplicationLocator.IsProcessRunning("HnMagicClawUI") || ApplicationLocator.FindYoyoExecutable(_settings.YoyoExecutablePath) is not null;

    private bool CanLaunchCodex()
        => ApplicationLocator.IsProcessRunning("ChatGPT") || ApplicationLocator.FindCodexDesktopExecutable(_settings.CodexExecutablePath, IsCodexProcess) is not null;

    private bool CanLaunchWorkBuddy()
        => ApplicationLocator.IsProcessRunning("WorkBuddy") || ApplicationLocator.FindWorkBuddyExecutable(_settings.WorkBuddyExecutablePath) is not null;

    private static async Task<TimedResult<T>> MeasureAsync<T>(Task<T> task)
    {
        var watch = Stopwatch.StartNew();
        var value = await task;
        watch.Stop();
        return new TimedResult<T>(value, watch.ElapsedMilliseconds);
    }

    private void UpdateHeadline(YoyoStatus yoyo, CodexStatus codex, WorkBuddyStatus workBuddy, WorkBuddyCredits workBuddyCredits)
    {
        if (_activeWindowsToast is not null && _activeConfirmationNotice is null) { _readyClockTimer.Stop(); SetSystemToastHeader(); return; }
        _readyClockTimer.Stop();
        var points = yoyo.RemainingPoints is double value ? $"{value:0.##} 积分" : "积分 --";
        var busyByProvider = new Dictionary<string, bool> { ["yoyo"] = yoyo.IsBusy, ["codex"] = codex.IsBusy, ["workbuddy"] = workBuddy.IsBusy, ["deepseek"] = _deepSeekStatus.IsBusy, ["doubao"] = _doubao.busy, ["qwen"] = _qwen.busy };
        var runningByProvider = new Dictionary<string, bool> { ["yoyo"] = yoyo.IsYoyoRunning, ["codex"] = codex.IsRunning, ["workbuddy"] = workBuddy.IsRunning, ["deepseek"] = _deepSeekStatus.IsRunning, ["doubao"] = _doubao.running, ["qwen"] = _qwen.running };
        var now = DateTimeOffset.UtcNow;
        foreach (var pair in busyByProvider.Where(pair => pair.Value)) _headlineBusySeenAt[pair.Key] = now;
        var busyProviders = VisibleProviderOrder().Where(provider =>
                (busyByProvider.TryGetValue(provider, out var busy) && busy)
                || (runningByProvider.TryGetValue(provider, out var running) && running
                    && _headlineBusySeenAt.TryGetValue(provider, out var seenAt) && now - seenAt <= TimeSpan.FromSeconds(4)))
            .ToList();
        var missing = VisibleProviderOrder().FirstOrDefault(provider => !runningByProvider[provider]);
        var showDismiss = missing is not null && busyProviders.Count == 0 && !workBuddy.RequiresConfirmation && !_deepSeekStatus.RequiresConfirmation;
        SetOfflineDismissTarget(showDismiss ? missing : null);
        if (VisibleProviderOrder().Length == 0) { HeadlineText.Text = "未检测到助手"; HeadlineText.Foreground = OfflineBrush; SetPlainSummary("请在设置中指定安装位置"); }
        else if (codex.RequiresConfirmation && IsProviderVisible("codex")) { HeadlineText.Text = "Codex 待回答"; HeadlineText.Foreground = BusyBrush; SetPlainSummary("请打开 Codex 回答问题", BusyBrush); }
        else if (IsProviderVisible("workbuddy") && workBuddy.RequiresConfirmation) { HeadlineText.Text = "WorkBuddy 待确认"; HeadlineText.Foreground = BusyBrush; SetPlainSummary(workBuddy.Summary, BusyBrush); }
        else if (IsProviderVisible("deepseek") && _deepSeekStatus.RequiresConfirmation) { HeadlineText.Text = "DeepSeek 待确认"; HeadlineText.Foreground = BusyBrush; SetPlainSummary("请打开 Harness 完成决策", BusyBrush); }
        else if (busyProviders.Count == 1 && busyProviders[0] is "qwen" or "doubao") { HeadlineText.Text = ProviderLabel(busyProviders[0]) + " 执行中"; HeadlineText.Foreground = BusyBrush; SetPlainSummary("正在处理任务"); }
        else if (busyProviders.Count == 1 && busyProviders[0] == "deepseek") { HeadlineText.Text = "DeepSeek 执行中"; HeadlineText.Foreground = BusyBrush; SetPlainSummary("正在处理任务"); }
        else if (busyProviders.Count > 1) { HeadlineText.Text = $"{busyProviders.Count} 个助手执行中"; HeadlineText.Foreground = BusyBrush; SetPlainSummary(string.Join("  |  ", busyProviders.Select(provider => BusyMetric(provider, yoyo, codex, workBuddyCredits))), scrollOverflow: true); }
        else if (busyProviders.Count == 1 && busyProviders[0] == "yoyo") { HeadlineText.Text = "YOYO 执行中"; HeadlineText.Foreground = BusyBrush; SetPlainSummary(AppendMetric(yoyo.RecentResult, _settings.ShowYoyoCredits ? points : null)); }
        else if (busyProviders.Count == 1 && busyProviders[0] == "codex") { HeadlineText.Text = "Codex 执行中"; HeadlineText.Foreground = BusyBrush; SetPlainSummary(CodexSummary(codex)); }
        else if (busyProviders.Count == 1 && busyProviders[0] == "workbuddy") { HeadlineText.Text = "WorkBuddy 执行中"; HeadlineText.Foreground = BusyBrush; SetPlainSummary(AppendMetric(workBuddy.Summary, WorkBuddyMetric(workBuddyCredits))); }
        else if (missing is not null) { HeadlineText.Text = $"{ProviderLabel(missing)} 未运行"; HeadlineText.Foreground = OfflineBrush; SetPlainSummary(VisibleProviderOrder().Any(provider => runningByProvider[provider]) ? "其他助手已就绪" : "未检测到运行实例"); }
        else if (IsProviderVisible("deepseek") && (!_deepSeekStatus.Available || _deepSeekStatus.State is "error" or "unknown")) { HeadlineText.Text = "DeepSeek 状态需检查"; HeadlineText.Foreground = ErrorBrush; SetPlainSummary(DeepSeekStateText.Text); }
        else if (IsProviderVisible("yoyo") && !yoyo.TaskStatusAvailable) { HeadlineText.Text = "YOYO 状态不可用"; HeadlineText.Foreground = ErrorBrush; SetPlainSummary(points, AccentBrush); }
        else if (IsProviderVisible("yoyo") && yoyo.LastTaskFailed) { HeadlineText.Text = "1 项需要处理"; HeadlineText.Foreground = ErrorBrush; SetPlainSummary(yoyo.RecentResult); }
        else
        {
            if (_settings.ShowClockWhenReady && !ExternalPresentationActive)
            {
                UpdateReadyClockText();
                _readyClockTimer.Start();
            }
            else HeadlineText.Text = "全部就绪";
            HeadlineText.Foreground = OnlineBrush;
            SetBalanceSummary(yoyo, codex, workBuddyCredits);
        }
    }

    private void UpdateReadyClockText()
    {
        if (!_settings.ShowClockWhenReady)
        {
            _readyClockTimer.Stop();
            return;
        }
        HeadlineText.Text = DateTime.Now.ToString("HH:mm:ss");
    }

    private string BusyMetric(string provider, YoyoStatus yoyo, CodexStatus codex, WorkBuddyCredits workBuddyCredits)
    {
        var metric = provider switch
        {
            "yoyo" when _settings.ShowYoyoCredits => yoyo.RemainingPoints is double points ? $"{points:0.##} 积分" : "积分 --",
            "codex" => CodexQuotaMetric(codex),
            "workbuddy" => WorkBuddyMetric(workBuddyCredits),
            _ => null
        };
        return AppendMetric(ProviderLabel(provider), metric);
    }

    private string? CodexQuotaMetric(CodexStatus status)
    {
        if (!_settings.ShowCodexLimits) return null;
        if (!status.LimitsAvailable) return status.LimitsLoading ? "限额读取中" : "限额不可用";
        var values = new List<string>();
        if (status.FiveHourRemainingPercent is int fiveHour) values.Add($"5小时 {fiveHour}%");
        if (status.WeeklyRemainingPercent is int weekly) values.Add($"本周 {weekly}%");
        return values.Count > 0 ? string.Join(" · ", values) : "限额不可用";
    }

    private string? WorkBuddyMetric(WorkBuddyCredits credits)
        => !_settings.ShowWorkBuddyCredits ? null
            : credits.Available && credits.Remaining is double remaining ? $"{remaining:0.##} 积分" : _workBuddyCreditsService.UnavailableText;

    private static string AppendMetric(string? description, string? metric)
    {
        var text = string.IsNullOrWhiteSpace(description) ? "执行中" : description.Trim();
        return string.IsNullOrWhiteSpace(metric) ? text : $"{text} · {metric}";
    }

    private void SetBalanceSummary(YoyoStatus yoyo, CodexStatus codex, WorkBuddyCredits workBuddy)
    {
        var values = new Dictionary<string, string>();
        if (IsProviderVisible("yoyo") && _settings.ShowYoyoCredits)
            values["yoyo"] = yoyo.RemainingPoints is double yoyoPoints ? $"{yoyoPoints:0.##} 积分" : "--";
        if (IsProviderVisible("codex") && _settings.ShowCodexLimits)
            values["codex"] = codex.FiveHourRemainingPercent is int fiveHour ? $"5小时 {fiveHour}%" : codex.WeeklyRemainingPercent is int weekly ? $"本周 {weekly}%" : "--";
        if (IsProviderVisible("workbuddy") && _settings.ShowWorkBuddyCredits)
            values["workbuddy"] = workBuddy.Available && workBuddy.Remaining is double credits ? $"{credits:0.##} 积分" : "--";
        var key = $"{_settings.ProviderOrder}|{_settings.ShowYoyoCredits}|{_settings.ShowCodexLimits}|{_settings.ShowWorkBuddyCredits}|{string.Join('|', ProviderOrder().Where(values.ContainsKey).Select(provider => values[provider]))}";
        if (_isBalanceSummary && string.Equals(_balanceSummaryKey, key, StringComparison.Ordinal)) return;
        _plainSummaryText = null;
        _plainSummaryBrush = null;
        _plainSummaryScroll = false;

        _isBalanceSummary = values.Count > 0;
        _balanceSummaryKey = key;
        PopulateBalanceSummary(SummaryText, values);
        PopulateBalanceSummary(SummaryTextClone, values);
        SummaryViewport.Visibility = values.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (values.Count > 0) ScheduleSummaryMarquee();
        else StopSummaryMarquee();
    }

    private void PopulateBalanceSummary(TextBlock target, IReadOnlyDictionary<string, string> values)
    {
        target.Inlines.Clear();
        var first = true;
        foreach (var provider in ProviderOrder())
        {
            if (!values.TryGetValue(provider, out var value)) continue;
            if (!first) target.Inlines.Add(new Run("  |  ") { Foreground = _secondaryTextBrush });
            AddSummaryPart(target, ProviderLabel(provider) + " ", value);
            first = false;
        }
    }

    private void AddSummaryPart(TextBlock target, string label, string value)
    {
        target.Inlines.Add(new Run(label) { Foreground = _secondaryTextBrush });
        target.Inlines.Add(new Run(value) { Foreground = AccentBrush, FontWeight = FontWeights.SemiBold });
    }

    private void SetPlainSummary(string value, Brush? foreground = null, bool scrollOverflow = false)
    {
        if (!_isBalanceSummary && _plainSummaryText == value && ReferenceEquals(_plainSummaryBrush, foreground) && _plainSummaryScroll == scrollOverflow) return;
        _plainSummaryText = value;
        _plainSummaryBrush = foreground;
        _plainSummaryScroll = scrollOverflow;
        _isBalanceSummary = false;
        _balanceSummaryKey = null;
        StopSummaryMarquee();
        SummaryText.Inlines.Clear();
        SummaryTextClone.Inlines.Clear();
        SummaryTextClone.Visibility = Visibility.Collapsed;
        SummaryViewport.Visibility = string.IsNullOrWhiteSpace(value) ? Visibility.Collapsed : Visibility.Visible;
        var run = new Run(value);
        if (foreground is not null) run.Foreground = foreground;
        SummaryText.Inlines.Add(run);
        if (scrollOverflow)
        {
            var clone = new Run(value);
            if (foreground is not null) clone.Foreground = foreground;
            SummaryTextClone.Inlines.Add(clone);
            ScheduleSummaryMarquee();
        }
    }

    private string SelectLatestResponse(YoyoStatus yoyo, CodexStatus codex, WorkBuddyStatus workBuddy)
    {
        var candidates = new List<CompletionNotice>();
        if (IsProviderVisible("yoyo") && yoyo.RecentUpdatedAt is DateTimeOffset yoyoAt && !string.IsNullOrWhiteSpace(yoyo.RecentResult) && yoyo.TaskStatusAvailable)
            candidates.Add(new("YOYO Claw", yoyo.RecentResult, yoyoAt));
        if (IsProviderVisible("codex") && codex.RecentResponseAt is DateTimeOffset codexAt && !string.IsNullOrWhiteSpace(codex.RecentResponse))
            candidates.Add(new("Codex", codex.RecentResponse!, codexAt));
        if (IsProviderVisible("workbuddy") && workBuddy.RecentResponseAt is DateTimeOffset workBuddyAt && !string.IsNullOrWhiteSpace(workBuddy.RecentResponse))
            candidates.Add(new("WorkBuddy", workBuddy.RecentResponse!, workBuddyAt));
        if (IsProviderVisible("deepseek") && _deepSeekStatus.Available)
            candidates.AddRange((_deepSeekStatus.Completions ?? []).Select(item => new CompletionNotice("DeepSeek Harness",item.Response,item.CompletedAt)));
        var latest = candidates.OrderByDescending(item => item.CompletedAt).FirstOrDefault();
        return latest is null ? "尚未检测到任务结果" : $"{latest.Provider} · {latest.Response}";
    }

    private CompletionNotice? DetectCompletion(YoyoStatus yoyo, CodexStatus codex, WorkBuddyStatus workBuddy)
    {
        var events = new List<(string Key, string Provider, TaskCompletionEvent Event)>();
        void Add(string key, bool running, IEnumerable<TaskCompletionEvent> records)
        {
            if (IsProviderVisible(key) && running) events.AddRange(records.Select(record => (key, ProviderLabel(key), record)));
        }
        Add("yoyo", yoyo.IsYoyoRunning && yoyo.TaskStatusAvailable, yoyo.Completions ?? []);
        Add("codex", codex.IsRunning, codex.Completions ?? (codex.RecentResponseId is not null && codex.RecentResponseAt is DateTimeOffset codexAt && codex.RecentResponse is not null ? [new(codex.RecentResponseId,codex.RecentResponse,codexAt)] : []));
        Add("workbuddy", workBuddy.IsRunning, workBuddy.Completions ?? (workBuddy.RecentResponseId is not null && workBuddy.RecentResponseAt is DateTimeOffset buddyAt && workBuddy.RecentResponse is not null ? [new(workBuddy.RecentResponseId,workBuddy.RecentResponse,buddyAt)] : []));
        if (_deepSeekStatus.Available) Add("deepseek", _deepSeekStatus.IsRunning, _deepSeekStatus.Completions ?? []);
        foreach (var item in events.OrderBy(item => item.Event.CompletedAt))
        {
            var id = item.Key + "|" + item.Event.Id;
            if (!_seenCompletionEvents.Add(id)) continue;
            if (_completionBaselineReady && _settings.EnableCompletionNotifications && item.Event.CompletedAt >= _monitorStartedAt
                && item.Event.CompletedAt >= DateTimeOffset.UtcNow.AddMinutes(-30) && item.Event.CompletedAt <= DateTimeOffset.UtcNow.AddMinutes(2))
            {
                if (_pendingCompletions.Count >= 64) _pendingCompletions.Dequeue();
                if (ExternalPresentationActive) _plugins?.Notice(new(item.Provider,"任务已完成",item.Event.Response,id));
                else _pendingCompletions.Enqueue(new(item.Provider, item.Event.Response, item.Event.CompletedAt));
            }
        }
        _completionBaselineReady = true;
        if (_seenCompletionEvents.Count > 2048) { _seenCompletionEvents.Clear(); foreach (var item in events) _seenCompletionEvents.Add(item.Key + "|" + item.Event.Id); }
        if (!_settings.EnableCompletionNotifications) _pendingCompletions.Clear();
        if (_activeCompletionNotice is not null || _activeConfirmationNotice is not null || _activeWindowsToast is not null || _pendingCompletions.Count == 0) return null;
        return _pendingCompletions.Dequeue();
    }

    private void ShowCompletionNotice(CompletionNotice notice)
    {
        if (ExternalPresentationActive) return;
        if (IsRenderHost) { _renderer?.Send(new("completion", Text: notice.Response, Provider: notice.Provider)); return; }
        _activeCompletionNotice = $"{notice.Provider} 完成了任务 · {notice.Response}";
        _activeSystemNotice = null;
        HighlightProvider(notice.Provider);
        UpdateRecentNotice();
        BeginNotificationHold();
        RestoreReverseHoverIsland();
        ShowIslandForFocusMode(animate: _inactivityHidden);
        ExpandIsland(true);
    }

    private string ActiveNoticeText => _activeConfirmationNotice ?? (_activeWindowsToast is null ? null : _activeWindowsToast.Text + (_notificationLaunchFeedback is null ? "" : "\n" + _notificationLaunchFeedback)) ?? _activeCompletionNotice ?? _activeSystemNotice ?? _latestCombinedResult;

    private async Task UpdateCodexResetReminder(CodexStatus codex)
    {
        var tracker = await _codexResetReminders.Value;
        if (!IsProviderVisible("codex") || !_settings.EnableCodexResetReminder || _activeCompletionNotice is not null || _activeSystemNotice is not null
            || _activeConfirmationNotice is not null || _activeWindowsToast is not null || _lifetimeCancellation.IsCancellationRequested) return;
        var now = DateTimeOffset.Now;
        var window = TimeSpan.FromMinutes(_settings.CodexResetReminderMinutes);
        if (tracker.Take(codex, now, window) is not { } candidate) return;
        var minutes = Math.Max(1, (int)Math.Ceiling((candidate.At - now).TotalMinutes));
        var remaining = candidate.Remaining is int percent ? $" · 当前剩余 {percent}%" : "";
        ShowSystemNotice("Codex", $"Codex {candidate.Kind}将在 {minutes} 分钟后重置{remaining}");
        await Task.Run(() => tracker.Save(CodexResetReminderTracker.StatePath));
    }

    private void TryStartYoyoCheckin()
    {
        if (!_settings.EnableYoyoAutoCheckin || (!IsLoaded && !_deferredWindow) || _lifetimeCancellation.IsCancellationRequested) return;
        var schedule = _yoyoCheckinSchedule;
        if (!schedule.TryStart(DateTimeOffset.Now)) return;
        _checkinCancellation?.Dispose();
        _checkinCancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCancellation.Token);
        _ = RunYoyoCheckinAsync(schedule, _checkinCancellation.Token);
    }

    private async Task RunYoyoCheckinAsync(YoyoCheckinSchedule schedule, CancellationToken cancellationToken)
    {
        var executable = _settings.YoyoExecutablePath;
        var launch = _settings.LaunchYoyoForAutoCheckin;
        YoyoCheckinResult result;
        try
        {
            result = await Task.Run(async () =>
            {
                YoyoCheckinService.RecordExecution(schedule.Attempts, "started");
                try
                {
                    var value = await _yoyoCheckinService.RunAfterNetworkAsync(executable, launch, cancellationToken);
                    YoyoCheckinService.RecordExecution(schedule.Attempts,
                        cancellationToken.IsCancellationRequested ? "cancelled" : value.Success ? "success" : "failed");
                    return value;
                }
                catch (OperationCanceledException)
                {
                    YoyoCheckinService.RecordExecution(schedule.Attempts, "cancelled");
                    throw;
                }
                catch (Exception error)
                {
                    YoyoCheckinService.RecordExecution(schedule.Attempts, "exception:" + error.GetType().Name);
                    return new YoyoCheckinResult(true, false, "YOYO Claw 自动签到异常 · " + error.GetType().Name);
                }
            });
        }
        catch (OperationCanceledException) { return; }
        if (cancellationToken.IsCancellationRequested || _lifetimeCancellation.IsCancellationRequested
            || !ReferenceEquals(schedule, _yoyoCheckinSchedule)) return;
        schedule.Complete(DateTimeOffset.Now, result.Success);
        if (!result.ShouldNotify || !_settings.EnableYoyoAutoCheckin || (!IsLoaded && !_deferredWindow)) return;
        ShowSystemNotice("YOYO Claw", result.Message);
        if (result.Success) _ = RefreshStatusAsync();
    }

    private void ShowSystemNotice(string provider, string message)
    {
        if (ExternalPresentationActive) { _plugins?.Notice(new(provider,"",message,Guid.NewGuid().ToString())); return; }
        if (IsRenderHost) { _renderer?.Send(new("system", Text: message, Provider: provider)); return; }
        _activeSystemNotice = message;
        HighlightProvider(provider);
        UpdateRecentNotice();
        BeginNotificationHold();
        RestoreReverseHoverIsland();
        ShowIslandForFocusMode(animate: _inactivityHidden);
        ExpandIsland(true);
    }

    private void HighlightProvider(string provider)
    {
        _highlightedProvider = provider;
        YoyoRowButton.IsChecked = string.Equals(provider, "YOYO Claw", StringComparison.OrdinalIgnoreCase);
        CodexRowButton.IsChecked = string.Equals(provider, "Codex", StringComparison.OrdinalIgnoreCase);
        WorkBuddyRowButton.IsChecked = string.Equals(provider, "WorkBuddy", StringComparison.OrdinalIgnoreCase);
        DeepSeekRowButton.IsChecked = string.Equals(provider, "DeepSeek Harness", StringComparison.OrdinalIgnoreCase);
    }

    private void ClearProviderHighlight()
    {
        _highlightedProvider = null;
        if (!ViewCreated) return;
        YoyoRowButton.IsChecked = CodexRowButton.IsChecked = WorkBuddyRowButton.IsChecked = DeepSeekRowButton.IsChecked = false;
    }

    private void UpdateConfirmationNotice(WorkBuddyStatus workBuddy)
    {
        if (!HasCodexDecision) _codexDecisionNoticeId = null;
        if (HasCodexDecision) { ShowCodexDecision(); return; }
        if (!_deepSeekStatus.RequiresConfirmation) _deepSeekConfirmationId = null;
        if (IsProviderVisible("deepseek") && _deepSeekStatus.RequiresConfirmation && _settings.EnableConfirmationNotifications
            && !(IsProviderVisible("workbuddy") && workBuddy.RequiresConfirmation)) { ShowDeepSeekDecision(); return; }
        if (!IsProviderVisible("workbuddy") || !workBuddy.RequiresConfirmation || !_settings.EnableConfirmationNotifications)
        {
            var wasActive = _activeConfirmationNotice is not null;
            _activeConfirmationNotice = null;
            _workBuddyConfirmationId = null;
            if (wasActive)
            {
                CancelNotificationHold();
                ClearProviderHighlight();
                if (!Island.IsMouseOver) CollapseIsland(true);
            }
            return;
        }

        _activeConfirmationNotice = $"WorkBuddy 需要你的确认 · {workBuddy.ConfirmationPrompt ?? "请打开 WorkBuddy 查看并选择"}";
        PauseSystemToastForDecision();
        if (workBuddy.ConfirmationId == _workBuddyConfirmationId) return;
        _workBuddyConfirmationId = workBuddy.ConfirmationId;
        _activeCompletionNotice = null;
        _activeSystemNotice = null;
        HighlightProvider("WorkBuddy");
        UpdateRecentNotice();
        BeginNotificationHold();
        RestoreReverseHoverIsland();
        ShowIslandForFocusMode(animate: _inactivityHidden);
        ExpandIsland(true);
    }

    private void BeginNotificationHold()
    {
        BeginNotificationCountdown(TimeSpan.FromSeconds(_settings.CompletionDisplaySeconds));
    }

    private void EndCompletionNotice()
    {
        var hadSystemToast = _activeWindowsToast is not null;
        ClearSystemToastBatch();
        CancelNotificationHold();
        _activeCompletionNotice = null;
        _activeSystemNotice = null;
        if (_activeConfirmationNotice is null) ClearProviderHighlight();
        UpdateRecentNotice();
        if (_activeConfirmationNotice is null && _settings.EnableCompletionNotifications && _pendingCompletions.Count > 0) { ShowCompletionNotice(_pendingCompletions.Dequeue()); return; }
        if (TryShowNextSystemToast()) return;
        if (hadSystemToast) _ = RefreshStatusAsync();
        if (_inactivityHidden || (UsesActiveOnlyDisplay && !_anyBusy))
        {
            CollapseIsland(true);
            HideIslandForFocusMode(animate: _inactivityHidden);
        }
        else if (!Island.IsMouseOver) CollapseIsland();
    }

    private void CollapseHandle_Click(object sender, RoutedEventArgs e)
    {
        if (_suppressCollapseHandleClick)
        {
            _suppressCollapseHandleClick = false;
            e.Handled = true;
            return;
        }
        _manualCollapseUntilPointerExit = true;
        _trayWakeActive = false;
        CancelNotificationHold();
        _activeCompletionNotice = null;
        _activeSystemNotice = null;
        var hadSystemToast = _activeWindowsToast is not null;
        DiscardSystemToasts();
        if (hadSystemToast) _ = RefreshStatusAsync();
        ClearProviderHighlight();
        UpdateRecentNotice();
        CollapseIsland(true);
        e.Handled = true;
    }

    private void UpdateDisplayMode()
    {
        if (ExternalPresentationActive || !ViewCreated) return;
        if (_activeWindowsToast is not null) { ShowIslandForFocusMode(); return; }
        if (_trayWakeActive)
        {
            ShowIslandForFocusMode(animate: _inactivityHidden);
            return;
        }
        if (_activeCompletionNotice is not null || _activeConfirmationNotice is not null || _activeSystemNotice is not null)
        {
            ShowIslandForFocusMode(animate: _inactivityHidden);
            return;
        }
        if (VisibleProviderOrder().Length == 0)
        {
            HideIslandForFocusMode(animate: true);
            return;
        }
        if (_inactivityHidden)
        {
            HideIslandForFocusMode(animate: true);
            return;
        }
        if (!UsesActiveOnlyDisplay)
        {
            ShowIslandForFocusMode();
            return;
        }
        if (_anyBusy)
        {
            ShowIslandForFocusMode();
        }
        else HideIslandForFocusMode();
    }

    private void UpdateInactivityState(YoyoStatus yoyo, CodexStatus codex, WorkBuddyStatus workBuddy, WorkBuddyCredits credits)
    {
        if (!_settings.EnableUnchangedAutoHide) { _inactivityHidden = false; return; }
        var fingerprint = string.Join('|',
            yoyo.IsYoyoRunning, yoyo.TaskStatusAvailable, yoyo.IsBusy, yoyo.LastTaskFailed, yoyo.RemainingPoints, yoyo.RecentResult,
            codex.IsRunning, codex.IsBusy, codex.FiveHourRemainingPercent, codex.WeeklyRemainingPercent, codex.RecentResponse,
            workBuddy.IsRunning, workBuddy.DataAvailable, workBuddy.IsBusy, workBuddy.RequiresConfirmation, workBuddy.Summary,
            workBuddy.RecentResponse, credits.Available, credits.Remaining, _deepSeekStatus.State, _deepSeekStatus.ConfirmationId);
        var now = DateTimeOffset.Now;
        if (!string.Equals(_stateFingerprint, fingerprint, StringComparison.Ordinal))
        {
            _stateFingerprint = fingerprint;
            _lastStateChangeAt = now;
            var wasHidden = _inactivityHidden;
            _inactivityHidden = false;
            if (wasHidden)
            {
                ShowIslandForFocusMode(animate: true);
                if (_expanded) CollapseIsland(true);
            }
            return;
        }

        if (now - _lastStateChangeAt >= TimeSpan.FromMinutes(_settings.UnchangedAutoHideMinutes))
            _inactivityHidden = true;
    }

    private bool UsesActiveOnlyDisplay => _settings.DisplayMode == "activeOnly" || _fullscreenOverrideActive;

    private void UpdateFullscreenOverride()
    {
        if (ExternalPresentationActive) return;
        var active = _settings.EnableFullscreenActiveOnly
            && IsLoaded
            && NativeWindow.IsForegroundWindowFullscreen(new WindowInteropHelper(this).Handle);
        if (active == _fullscreenOverrideActive) return;
        _fullscreenOverrideActive = active;
        UpdateDisplayMode();
    }

    private void EnsureTaskbarZOrder()
    {
        if (ExternalPresentationActive || _renderOffscreen) return;
        if (!IsLoaded) return;
        var visible = Island.Visibility == Visibility.Visible && !_focusModeHidden && !_reverseHoverHidden;
        var overlapsTaskbar = visible && NativeWindow.IntersectsTaskbar(GetIslandScreenPixelBounds());
        var desiredInterval = TimeSpan.FromMilliseconds(overlapsTaskbar ? 120 : 750);
        if (_zOrderTimer.Interval != desiredInterval) _zOrderTimer.Interval = desiredInterval;
        var handle = new WindowInteropHelper(this).Handle;
        if (overlapsTaskbar)
        {
            NativeWindow.SetTopmostWithoutActivation(handle, true);
            _taskbarTopmostOverride = !_settings.Topmost;
        }
        else if (_taskbarTopmostOverride)
        {
            NativeWindow.SetTopmostWithoutActivation(handle, false);
            _taskbarTopmostOverride = false;
        }
    }

    // Fade the composed island and shadow as one layer. Animating the border
    // itself invalidates the shadow's bound properties on every frame.
    private void FadePresentation(double from, bool show, int generation)
    {
        var surface = (UIElement)Content;
        var fade = new DoubleAnimation(from, show ? 1 : 0, TimeSpan.FromMilliseconds(120))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        fade.Completed += (_, _) =>
        {
            if (generation != _focusAnimationVersion) return;
            if (!show && _focusModeHidden)
            {
                Island.Visibility = Visibility.Hidden;
                ParkHostedWindow();
            }
            surface.BeginAnimation(OpacityProperty, null);
        };
        surface.BeginAnimation(OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
    }

    private void HideIslandForFocusMode(bool animate = false)
    {
        if (_focusModeHidden) return;
        if (_expanded) CollapseIsland(true);
        _enterTimer.Stop();
        _leaveTimer.Stop();
        StopSummaryMarquee();
        _reverseFadeVersion++;
        var animationVersion = ++_focusAnimationVersion;
        _focusModeHidden = true;
        if (!animate) ((UIElement)Content).BeginAnimation(OpacityProperty, null);
        Island.BeginAnimation(OpacityProperty, null);
        Island.Opacity = _settings.Opacity;
        IslandVisibilityScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        IslandVisibilityScale.ScaleX = 1;
        if (!animate)
        {
            Island.Visibility = Visibility.Hidden;
            return;
        }

        if (ExternalPresentationActive)
        {
            FadePresentation(((UIElement)Content).Opacity, false, animationVersion);
            return;
        }
        ((UIElement)Content).BeginAnimation(OpacityProperty, null);
        var squeeze = new DoubleAnimation(1, .02, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
        };
        squeeze.Completed += (_, _) =>
        {
            if (animationVersion != _focusAnimationVersion || !_focusModeHidden) return;
            Island.Visibility = Visibility.Hidden;
            Island.BeginAnimation(OpacityProperty, null);
            Island.Opacity = _settings.Opacity;
            IslandVisibilityScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            IslandVisibilityScale.ScaleX = 1;
        };
        Island.BeginAnimation(OpacityProperty, new DoubleAnimation(_settings.Opacity, 0, TimeSpan.FromMilliseconds(170))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        }, HandoffBehavior.SnapshotAndReplace);
        IslandVisibilityScale.BeginAnimation(ScaleTransform.ScaleXProperty, squeeze, HandoffBehavior.SnapshotAndReplace);
    }

    private void ShowIslandForFocusMode(bool animate = false)
    {
        if (ExternalPresentationActive) return;
        if (!_focusModeHidden) return;
        _focusModeHidden = false;
        var surface = (UIElement)Content;
        var from = Island.Visibility == Visibility.Visible ? surface.Opacity : 0;
        surface.BeginAnimation(OpacityProperty, null);
        var animationVersion = ++_focusAnimationVersion;
        if (!_reverseHoverHidden)
        {
            Island.Visibility = Visibility.Visible;
            Island.BeginAnimation(OpacityProperty, null);
            IslandVisibilityScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            if (_animateHandback)
            {
                IslandVisibilityScale.ScaleX = 1;
                Island.Opacity = _settings.Opacity;
                FadePresentation(from, true, animationVersion);
            }
            else if (animate)
            {
                Island.Opacity = 0;
                IslandVisibilityScale.ScaleX = .02;
                var reveal = new DoubleAnimation(.02, 1, TimeSpan.FromMilliseconds(240))
                {
                    EasingFunction = new BackEase { Amplitude = .18, EasingMode = EasingMode.EaseOut }
                };
                reveal.Completed += (_, _) =>
                {
                    if (animationVersion != _focusAnimationVersion || _focusModeHidden) return;
                    IslandVisibilityScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    IslandVisibilityScale.ScaleX = 1;
                };
                IslandVisibilityScale.BeginAnimation(ScaleTransform.ScaleXProperty, reveal, HandoffBehavior.SnapshotAndReplace);
                Island.BeginAnimation(OpacityProperty, new DoubleAnimation(0, _settings.Opacity, TimeSpan.FromMilliseconds(180))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                }, HandoffBehavior.SnapshotAndReplace);
            }
            else
            {
                Island.Opacity = _settings.Opacity;
                IslandVisibilityScale.ScaleX = 1;
            }
            ScheduleSummaryMarquee();
            EnsureTaskbarZOrder();
        }
    }

    private bool _reverseAltBypass;
    private bool CanPointerExpand(bool altHeld) => _settings.EnableHoverExpansion && (!_settings.EnableReverseHover || altHeld);
    private bool CanReverseHoverHide => _settings.EnableReverseHover && !_focusModeHidden && !_notificationHoldActive
        && !_expanded && !_islandAnimationInProgress && !_manualCollapseUntilPointerExit && !_dragging && !_holdArmed;

    private void HideIslandForReverseHover() => ApplyReverseHoverEntry(NativeWindow.IsAltPressed());

    private void ApplyReverseHoverEntry(bool altHeld)
    {
        // Reverse hover belongs to the settled, collapsed island only. In
        // particular, MouseUp runs before the collapse button's Click handler;
        // it must not start hiding an expanded notice after its hold expires.
        if (!CanReverseHoverHide || _reverseHoverHidden) return;
        if (altHeld)
        {
            _reverseHoverBoundsPixels = GetIslandScreenPixelBounds();
            _reverseHoverBoundsPixels.Inflate(6, 6);
            _reverseAltBypass = true;
            _passThroughTimer.Start();
            if (CanPointerExpand(altHeld)) _enterTimer.Start();
            return;
        }
        _reverseAltBypass = false;
        _enterTimer.Stop();
        _leaveTimer.Stop();
        StopSummaryMarquee();
        _reverseHoverBoundsPixels = GetIslandScreenPixelBounds();
        _reverseHoverBoundsPixels.Inflate(6, 6);
        _reverseHoverHidden = true;
        _passThroughTimer.Start();
        var fadeVersion = ++_reverseFadeVersion;
        var fade = new DoubleAnimation(Island.Opacity, 0, TimeSpan.FromMilliseconds(150))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        fade.Completed += (_, _) =>
        {
            if (fadeVersion != _reverseFadeVersion || !_reverseHoverHidden) return;
            Island.Visibility = Visibility.Hidden;
            Island.BeginAnimation(OpacityProperty, null);
            Island.Opacity = _settings.Opacity;
        };
        Island.BeginAnimation(OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
    }

    private void CheckReverseHoverExit()
        => UpdateReverseHoverPassThrough(NativeWindow.IsAltPressed(), NativeWindow.GetCursorPosition());

    private void UpdateReverseHoverPassThrough(bool altHeld, Point cursor)
    {
        if (!CanReverseHoverHide)
        {
            RestoreReverseHoverIsland();
            return;
        }
        if (double.IsNaN(cursor.X)) return;
        if (!_reverseHoverBoundsPixels.Contains(cursor))
        {
            RestoreReverseHoverIsland();
            return;
        }
        if (_reverseHoverHidden && altHeld)
        {
            RestoreReverseHoverIsland();
            _reverseAltBypass = true;
            _passThroughTimer.Start();
            if (CanPointerExpand(altHeld)) _enterTimer.Start();
            return;
        }
        if (_reverseAltBypass)
        {
            if (altHeld) return;
            _reverseAltBypass = false;
            _enterTimer.Stop();
            ApplyReverseHoverEntry(false);
        }
        if (!_reverseHoverHidden && !_reverseAltBypass) _passThroughTimer.Stop();
    }

    private void RestoreReverseHoverIsland()
    {
        _passThroughTimer.Stop();
        _reverseAltBypass = false;
        if (!_reverseHoverHidden) return;
        _reverseHoverHidden = false;
        var fadeVersion = ++_reverseFadeVersion;
        if (!_focusModeHidden)
        {
            Island.Visibility = Visibility.Visible;
            Island.BeginAnimation(OpacityProperty, null);
            Island.Opacity = 0;
            var fade = new DoubleAnimation(0, _settings.Opacity, TimeSpan.FromMilliseconds(150))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            fade.Completed += (_, _) =>
            {
                if (fadeVersion != _reverseFadeVersion || _reverseHoverHidden) return;
                Island.BeginAnimation(OpacityProperty, null);
                Island.Opacity = _settings.Opacity;
            };
            Island.BeginAnimation(OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
            ScheduleSummaryMarquee();
            EnsureTaskbarZOrder();
        }
    }

    private void Island_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || DismissOfflineButton.IsMouseOver || NotificationBatchPanel.IsMouseOver) return;
        _suppressCollapseHandleClick = false;
        _collapseHandlePressed = _expanded && CollapseHandleButton.IsMouseOver;
        _enterTimer.Stop(); _leaveTimer.Stop();
        _dragging = false; _holdArmed = false;
        _holdTimer.Start();
    }

    private void ArmDrag()
    {
        _holdTimer.Stop();
        if (Mouse.LeftButton != MouseButtonState.Pressed || !Island.IsMouseOver) return;
        if (_collapseHandlePressed) _suppressCollapseHandleClick = true;
        _holdArmed = true;
        if (_expanded || _expandUp) CollapseIslandImmediatelyForDrag();
        _dragging = true;
        _dragMoved = false;
        _dragStartCursorPixels = NativeWindow.GetCursorPosition();
        _dragStartWindowLeft = Left;
        _dragStartWindowTop = Top;
        Island.Cursor = Cursors.SizeAll; Island.Opacity = Math.Max(.55, _settings.Opacity - .15);
        Island.CaptureMouse();
    }

    private void Island_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging || Mouse.LeftButton != MouseButtonState.Pressed) return;
        var cursor = NativeWindow.GetCursorPosition();
        var deltaPixels = new Vector(cursor.X - _dragStartCursorPixels.X, cursor.Y - _dragStartCursorPixels.Y);
        if (!_dragMoved && Math.Abs(deltaPixels.X) < 1 && Math.Abs(deltaPixels.Y) < 1) return;
        _dragMoved = true;
        var delta = DevicePixelsToDips(deltaPixels);
        Left = _dragStartWindowLeft + delta.X;
        Top = _dragStartWindowTop + delta.Y;
        e.Handled = true;
    }

    private void Island_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var click = !_dragging && !_holdArmed && !_collapseHandlePressed;
        FinishPointerGesture();
        TryExpandReverseAltClick(click, Island.IsMouseOver, NativeWindow.IsAltPressed());
    }

    private void TryExpandReverseAltClick(bool click, bool mouseOver, bool altHeld)
    {
        if (click && mouseOver && !_expanded && _settings.EnableReverseHover && altHeld && CanPointerExpand(altHeld))
        {
            _manualCollapseUntilPointerExit = false; // Explicit click overrides only the hover re-open guard.
            ExpandIsland(true);
        }
    }
    private void Island_LostMouseCapture(object sender, MouseEventArgs e) => FinishPointerGesture();
    private void FinishPointerGesture()
    {
        if (_finishingGesture) return;
        _finishingGesture = true;
        _holdTimer.Stop(); _holdArmed = false; Island.Cursor = Cursors.Arrow; Island.Opacity = _settings.Opacity;
        _collapseHandlePressed = false;
        if (Island.IsMouseCaptured) Island.ReleaseMouseCapture();
        if (_dragging)
        {
            ClampCollapsedPosition();
            if (_dragMoved)
            {
                _settings.PositionPreset = "custom";
                SnapToHorizontalCenter();
            }
            UpdateCollapsedAnchorFromCurrentGeometry();
            OrientCollapsedIsland();
            if (_dragMoved)
            {
                var display = DisplayAtIsland(ConnectedDisplays);
                _settings.PreferredDisplayId = display.IsPrimary ? DisplayPlacement.PrimaryId : display.Id;
                SavePosition();
                PositionChanged?.Invoke(this, EventArgs.Empty);
            }
            EnsureTaskbarZOrder();
        }
        _dragging = false;
        _dragMoved = false;
        _finishingGesture = false;
        if (Island.IsMouseOver)
        {
            if (_settings.EnableReverseHover) HideIslandForReverseHover();
            else _enterTimer.Start();
        }
    }

    private void Island_MouseEnter(object sender, MouseEventArgs e)
    {
        _notificationPointerInside = true;
        PauseNotificationHoldForReading();
        _leaveTimer.Stop();
        if (_manualCollapseUntilPointerExit) return;
        if (_settings.EnableReverseHover && !_notificationHoldActive)
        {
            HideIslandForReverseHover();
            return;
        }
        if (CanPointerExpand(NativeWindow.IsAltPressed()) && !_dragging && !_holdArmed && !_expanded && !_islandAnimationInProgress) _enterTimer.Start();
    }

    private void Island_MouseLeave(object sender, MouseEventArgs e)
    {
        _notificationPointerInside = false;
        ResumeNotificationHoldAfterReading();
        if (_reverseAltBypass && !_reverseHoverHidden) { _reverseAltBypass = false; _passThroughTimer.Stop(); }
        if (_trayWakeActive)
        {
            _enterTimer.Stop();
            return;
        }
        _manualCollapseUntilPointerExit = false;
        _enterTimer.Stop();
        if (!_dragging && !_holdArmed && _expanded && !_islandAnimationInProgress && Island.ContextMenu?.IsOpen != true) _leaveTimer.Start();
    }

    private void TryCollapseAfterPointerExit()
    {
        _leaveTimer.Stop();
        if (_trayWakeActive || !_expanded || _dragging || _holdArmed || _islandAnimationInProgress || Island.ContextMenu?.IsOpen == true) return;
        var bounds = GetIslandScreenPixelBounds();
        bounds.Inflate(8, 8);
        if (bounds.Contains(NativeWindow.GetCursorPosition()))
        {
            _leaveTimer.Start();
            return;
        }
        CollapseIsland();
    }

    private void CollapseIslandImmediatelyForDrag()
    {
        if (!_expanded && !_expandUp) return;
        _islandAnimationVersion++;
        _islandAnimationInProgress = false;

        // Restore the collapsed island to its saved screen anchor before DragMove starts.
        // Mapping the expanded handle's pointer position into the much shorter collapsed
        // island makes an upward-expanded island jump from the taskbar to the pointer.
        var collapsedLeft = Math.Abs(Width - DefaultHostWidth) > .1 || _horizontalExpansionCompensated
            ? _collapsedLeftBeforeExpansion
            : Left;
        var collapsedTop = _expandUp ? _collapsedAnchorTop : Top;

        BeginAnimation(LeftProperty, null);
        _horizontalExpansionCompensated = false;
        Island.BeginAnimation(WidthProperty, null);
        Island.BeginAnimation(HeightProperty, null);
        ExpandedPanel.BeginAnimation(OpacityProperty, null);
        ExpandedPanel.Opacity = 0;
        ExpandedPanel.Visibility = Visibility.Collapsed;
        CollapseHandleButton.Visibility = Visibility.Collapsed;
        Island.Width = _settings.IslandWidth;
        Island.Height = CollapsedHeight;
        Width = DefaultHostWidth;
        Island.VerticalAlignment = VerticalAlignment.Top;
        Island.Margin = new Thickness(0, IslandMargin, 0, 0);
        _expanded = false;
        ResumeNotificationHoldAfterReading();
        _expandUp = false;
        ApplyExpandedContentOrder();

        Left = collapsedLeft;
        Top = collapsedTop;
        _collapsedAnchorTop = Top;
        ScheduleSummaryMarquee();
    }

    private void ExpandIsland(bool force = false)
    {
        if (ExternalPresentationActive) return;
        if ((!force && !CanPointerExpand(NativeWindow.IsAltPressed())) || _expanded || _dragging || _holdArmed) return;
        if (_islandAnimationInProgress)
        {
            if (!force) return;
            CompleteCollapseImmediately();
        }
        RestoreReverseHoverIsland();
        StopSummaryMarquee();
        SummaryTextClone.Visibility = Visibility.Collapsed;
        if (!_expandUp) _collapsedAnchorTop = Top;
        OrientCollapsedIsland();
        // Store the canonical collapsed host position even when a previous normal
        // collapse intentionally kept the wider transparent host alive.
        _collapsedLeftBeforeExpansion = Left + (Width - DefaultHostWidth) / 2;
        _horizontalExpansionCompensated = false;
        _expanded = true;
        PauseNotificationHoldForReading();
        _islandAnimationInProgress = true;
        var animationVersion = ++_islandAnimationVersion;
        ExpandedPanel.Visibility = Visibility.Visible;
        CollapseHandleButton.Visibility = Visibility.Visible;
        StartExpandAnimations(animationVersion);
    }

    private void StartExpandAnimations(int animationVersion)
    {
        var targetWidth = ExpandedIslandWidth;
        ExpandHostForIsland(targetWidth);
        var constrainToScreen = !_settings.AllowExpandedBeyondScreen;
        IEasingFunction easing = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(260);
        if (constrainToScreen)
        {
            var targetLeft = GetConstrainedExpansionLeft(targetWidth);
            if (Math.Abs(targetLeft - Left) > .1)
            {
                _horizontalExpansionCompensated = true;
                BeginAnimation(LeftProperty, new DoubleAnimation(Left, targetLeft, duration) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } }, HandoffBehavior.SnapshotAndReplace);
            }
        }
        Island.BeginAnimation(WidthProperty, new DoubleAnimation(Island.ActualWidth, targetWidth, duration) { EasingFunction = _horizontalExpansionCompensated ? new CubicEase { EasingMode = EasingMode.EaseOut } : easing });
        var height = new DoubleAnimation(Island.ActualHeight, GetExpandedHeight(), duration) { EasingFunction = easing };
        height.Completed += (_, _) =>
        {
            if (animationVersion != _islandAnimationVersion || !_expanded) return;
            _islandAnimationInProgress = false;
            if (!IsCursorNearIsland()) _leaveTimer.Start();
        };
        Island.BeginAnimation(HeightProperty, height);
        ExpandedPanel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)) { BeginTime = TimeSpan.FromMilliseconds(70) });
    }

    private double ExpandedIslandWidth => Math.Clamp(_settings.ExpandedIslandWidth ?? Math.Min(_settings.IslandWidth + 100, 500),
        _settings.IslandWidth, Math.Min(_settings.IslandWidth + 100, 500));

    private void ExpandHostForIsland(double islandWidth)
    {
        var targetHostWidth = Math.Max(DefaultHostWidth, islandWidth + ShadowHorizontalMargin * 2);
        if (Math.Abs(Width - targetHostWidth) <= .1) return;

        // WPF clips transparent content and effects at the host window boundary.
        // Grow the invisible host around the same visible island center.
        var widthDelta = targetHostWidth - Width;
        Width = targetHostWidth;
        Left -= widthDelta / 2;
        UpdateLayout();
    }

    private double CollapsedLeftForCurrentHost()
        => _collapsedLeftBeforeExpansion - (Width - DefaultHostWidth) / 2;

    private double GetConstrainedExpansionLeft(double targetWidth)
    {
        if (_renderOffscreen) return Left;
        var bounds = GetIslandScreenPixelBounds();
        var monitor = NativeWindow.GetMonitorBounds(new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2));
        var expansionPixels = Math.Abs(DipsToDevicePixels(new Vector(Math.Max(0, targetWidth - Island.ActualWidth), 0)).X);
        var projectedLeft = bounds.Left - expansionPixels / 2;
        var projectedRight = bounds.Right + expansionPixels / 2;
        const double edgePadding = 2;
        var correctionPixels = projectedLeft < monitor.Left + edgePadding
            ? monitor.Left + edgePadding - projectedLeft
            : projectedRight > monitor.Right - edgePadding
                ? monitor.Right - edgePadding - projectedRight
                : 0;
        return Left + DevicePixelsToDips(new Vector(correctionPixels, 0)).X;
    }

    private void CompleteCollapseImmediately()
    {
        _islandAnimationVersion++;
        var hostExpanded = Math.Abs(Width - DefaultHostWidth) > .1;
        BeginAnimation(LeftProperty, null);
        if (_horizontalExpansionCompensated || hostExpanded) Left = _collapsedLeftBeforeExpansion;
        _horizontalExpansionCompensated = false;
        Island.BeginAnimation(WidthProperty, null);
        Island.BeginAnimation(HeightProperty, null);
        ExpandedPanel.BeginAnimation(OpacityProperty, null);
        Island.Width = _settings.IslandWidth;
        Island.Height = CollapsedHeight;
        Width = DefaultHostWidth;
        ExpandedPanel.Opacity = 0;
        ExpandedPanel.Visibility = Visibility.Collapsed;
        CollapseHandleButton.Visibility = Visibility.Collapsed;
        Island.VerticalAlignment = _expandUp ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        Island.Margin = _expandUp ? new Thickness(0, 0, 0, IslandMargin) : new Thickness(0, IslandMargin, 0, 0);
        _expanded = false;
        ResumeNotificationHoldAfterReading();
        _islandAnimationInProgress = false;
    }

    private void CollapseIsland(bool force = false)
    {
        if (!_expanded || (!force && (_dragging || _holdArmed || _notificationHoldActive))) return;
        _enterTimer.Stop();
        _leaveTimer.Stop();
        _expanded = false;
        ResumeNotificationHoldAfterReading();
        _islandAnimationInProgress = true;
        CollapseHandleButton.Visibility = Visibility.Collapsed;
        var animationVersion = ++_islandAnimationVersion;
        ExpandedPanel.BeginAnimation(OpacityProperty, new DoubleAnimation(ExpandedPanel.Opacity, 0, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
        });
        IEasingFunction easing = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var duration = TimeSpan.FromMilliseconds(260);
        var collapsedLeft = CollapsedLeftForCurrentHost();
        if (Math.Abs(Left - collapsedLeft) > .1)
            BeginAnimation(LeftProperty, new DoubleAnimation(Left, collapsedLeft, duration) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } }, HandoffBehavior.SnapshotAndReplace);
        var width = new DoubleAnimation(Island.ActualWidth, _settings.IslandWidth, duration) { EasingFunction = _horizontalExpansionCompensated ? new CubicEase { EasingMode = EasingMode.EaseInOut } : easing };
        var height = new DoubleAnimation(Island.ActualHeight, CollapsedHeight, duration) { EasingFunction = easing };
        height.Completed += (_, _) =>
        {
            if (animationVersion != _islandAnimationVersion || _expanded) return;
            Island.BeginAnimation(WidthProperty, null);
            Island.Width = _settings.IslandWidth;
            Island.BeginAnimation(HeightProperty, null);
            Island.Height = CollapsedHeight;
            BeginAnimation(LeftProperty, null);
            // Keep the transparent host width stable after a normal animated
            // collapse. Resizing the HWND and changing Left in the same closing
            // frame can be presented by DWM as a brief whole-island jump.
            _horizontalExpansionCompensated = false;
            ExpandedPanel.Visibility = Visibility.Collapsed;
            _islandAnimationInProgress = false;
            if (ExternalPresentationActive) return;
            ScheduleSummaryMarquee();
            if ((_inactivityHidden || (UsesActiveOnlyDisplay && !_anyBusy)) && _activeCompletionNotice is null && _activeConfirmationNotice is null && _activeSystemNotice is null) HideIslandForFocusMode();
            else if (!_manualCollapseUntilPointerExit && IsCursorNearIsland() && CanPointerExpand(NativeWindow.IsAltPressed())) _enterTimer.Start();
        };
        Island.BeginAnimation(WidthProperty, width);
        Island.BeginAnimation(HeightProperty, height);
    }

    private bool IsCursorNearIsland()
    {
        var bounds = GetIslandScreenPixelBounds();
        bounds.Inflate(8, 8);
        return bounds.Contains(NativeWindow.GetCursorPosition());
    }

    private Rect GetIslandWindowBounds()
    {
        if (Island.ActualWidth <= 0 || Island.ActualHeight <= 0)
            return new Rect((Width - _settings.IslandWidth) / 2, IslandMargin, _settings.IslandWidth, CollapsedHeight);
        return Island.TransformToAncestor(this).TransformBounds(new Rect(0, 0, Island.ActualWidth, Island.ActualHeight));
    }

    private Rect GetIslandScreenPixelBounds()
    {
        var topLeft = Island.PointToScreen(new Point(0, 0));
        var bottomRight = Island.PointToScreen(new Point(Island.ActualWidth, Island.ActualHeight));
        return new Rect(topLeft, bottomRight);
    }

    private Vector DevicePixelsToDips(Vector pixels)
    {
        var source = PresentationSource.FromVisual(this);
        return source?.CompositionTarget is null ? pixels : source.CompositionTarget.TransformFromDevice.Transform(pixels);
    }

    private Vector DipsToDevicePixels(Vector dips)
    {
        var source = PresentationSource.FromVisual(this);
        return source?.CompositionTarget is null ? dips : source.CompositionTarget.TransformToDevice.Transform(dips);
    }

    private double UpwardHostOffset => Height - (IslandMargin * 2 + CollapsedHeight);

    private void UpdateCollapsedAnchorFromCurrentGeometry()
        => _collapsedAnchorTop = _expandUp ? Top + UpwardHostOffset : Top;

    private void OrientCollapsedIsland()
    {
        if (_expanded || _islandAnimationInProgress) return;
        var expandUp = ShouldExpandUp();
        if (expandUp == _expandUp) return;

        Opacity = 0;
        if (expandUp)
        {
            _collapsedAnchorTop = Top;
            Island.VerticalAlignment = VerticalAlignment.Bottom;
            Island.Margin = new Thickness(0, 0, 0, IslandMargin);
            Top = _collapsedAnchorTop - UpwardHostOffset;
        }
        else
        {
            Top = _collapsedAnchorTop;
            Island.VerticalAlignment = VerticalAlignment.Top;
            Island.Margin = new Thickness(0, IslandMargin, 0, 0);
        }
        _expandUp = expandUp;
        ApplyExpandedContentOrder();
        Island.UpdateLayout();
        if (_renderOutput == null || _renderLoaded.Task.IsCompleted)
            Dispatcher.BeginInvoke(() => Opacity = 1, DispatcherPriority.Render);
    }

    private void ClampCollapsedPosition()
    {
        if (_renderOffscreen) return;
        var bounds = GetIslandScreenPixelBounds();
        var monitorBounds = NativeWindow.GetMonitorBounds(new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2));
        var correctionX = bounds.Left < monitorBounds.Left ? monitorBounds.Left - bounds.Left : bounds.Right > monitorBounds.Right ? monitorBounds.Right - bounds.Right : 0;
        var correctionY = bounds.Top < monitorBounds.Top ? monitorBounds.Top - bounds.Top : bounds.Bottom > monitorBounds.Bottom ? monitorBounds.Bottom - bounds.Bottom : 0;
        var correction = DevicePixelsToDips(new Vector(correctionX, correctionY));
        Left += correction.X;
        Top += correction.Y;
    }

    private void SnapToHorizontalCenter()
    {
        var bounds = GetIslandScreenPixelBounds();
        var workArea = NativeWindow.GetMonitorWorkArea(new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2));
        var islandCenter = bounds.Left + bounds.Width / 2;
        var screenCenter = workArea.Left + workArea.Width / 2;
        var threshold = Math.Abs(DipsToDevicePixels(new Vector(36, 0)).X);
        if (Math.Abs(islandCenter - screenCenter) <= threshold)
            Left += DevicePixelsToDips(new Vector(screenCenter - islandCenter, 0)).X;
    }

    private bool ShouldExpandUp()
    {
        var bounds = GetIslandScreenPixelBounds();
        var workArea = NativeWindow.GetMonitorWorkArea(new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2));
        var availableBelow = workArea.Bottom - bounds.Bottom;
        var required = Math.Abs(DipsToDevicePixels(new Vector(0, GetExpandedHeight() - CollapsedHeight + 12)).Y);
        return availableBelow < required;
    }

    private static bool ActivateProcess(string name, Func<Process, bool>? predicate = null)
    {
        var processes = Process.GetProcessesByName(name);
        try
        {
            var process = processes.FirstOrDefault(p => p.MainWindowHandle != IntPtr.Zero && (predicate?.Invoke(p) ?? true));
            if (process is null) return false;
            NativeWindow.RestoreAndActivate(process.MainWindowHandle); return true;
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    private static bool IsCodexProcess(Process process)
    {
        try { return process.MainModule?.FileName?.Contains("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase) == true; }
        catch { return process.MainWindowTitle.Contains("ChatGPT", StringComparison.OrdinalIgnoreCase); }
    }

    private bool OpenYoyo()
    {
        if (ActivateProcess("HnMagicClawUI")) return true;
        var executable = ApplicationLocator.FindYoyoExecutable(_settings.YoyoExecutablePath);
        if (executable is null) return false;
        try { return Process.Start(new ProcessStartInfo(executable) { UseShellExecute = true }) is not null; }
        catch { return false; }
    }

    private bool OpenCodex()
    {
        if (ActivateProcess("ChatGPT", IsCodexProcess)) return true;
        var executable = ApplicationLocator.FindCodexDesktopExecutable(_settings.CodexExecutablePath, IsCodexProcess);
        if (executable is not null)
        {
            try { return Process.Start(new ProcessStartInfo(executable) { UseShellExecute = true }) is not null; }
            catch { }
        }
        try { return Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\OpenAI.Codex_2p2nqsd0c76g0!App") { UseShellExecute = true }) is not null; }
        catch { return false; }
    }

    private void OpenDoubao_Click(object sender, RoutedEventArgs e) { OpenProviderFromMenu("doubao"); e.Handled = true; }
    private void OpenQwen_Click(object sender, RoutedEventArgs e) { OpenProviderFromMenu("qwen"); e.Handled = true; }

    private bool OpenOffice(string process, string? path)
    {
        if (ActivateProcess(process)) return true;
        if (path == null || !string.Equals(System.IO.Path.GetFileName(path), process + ".exe", StringComparison.OrdinalIgnoreCase)) return false;
        try { return Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }) != null; }
        catch { return false; }
    }

    private static void ApplyOfficeState(OfficeAssistantStatus status, System.Windows.Shapes.Ellipse mini,
        System.Windows.Shapes.Ellipse dot, TextBlock text)
    {
        mini.Fill = dot.Fill = text.Foreground = !status.running ? OfflineBrush : status.busy ? BusyBrush : OnlineBrush;
        text.Text = !status.running ? "未运行" : status.busy ? "生成中" : status.foreground ? "前台" : "在线";
    }

    private bool OpenWorkBuddy()
    {
        if (ActivateProcess("WorkBuddy-app") || ActivateProcess("WorkBuddy")) return true;
        var executable = ApplicationLocator.FindWorkBuddyExecutable(_settings.WorkBuddyExecutablePath);
        if (executable is null) return false;
        try { return Process.Start(new ProcessStartInfo(executable) { UseShellExecute = true }) is not null; }
        catch { return false; }
    }

    private void CaptureExecutablePaths()
    {
        var now = DateTimeOffset.UtcNow;
        if (now - _lastPathCapture < TimeSpan.FromSeconds(15)) return;
        _lastPathCapture = now;
        RefreshProviderInstallations();
    }

    internal IReadOnlyList<ProviderInstallationState> GetProviderInstallations()
        => ProviderOrder().Select(key => new ProviderInstallationState(key, ProviderLabel(key), IsProviderInstalled(key), key switch
        {
            "yoyo" => _settings.YoyoExecutablePath,
            "codex" => _settings.CodexExecutablePath,
            "workbuddy" => _settings.WorkBuddyExecutablePath,
            "deepseek" => _settings.DeepSeekExecutablePath,
            "doubao" => _settings.DoubaoExecutablePath,
            "qwen" => _settings.QwenExecutablePath,
            _ => null
        })).ToArray();

    internal bool SetProviderExecutablePath(string provider, string path)
    {
        if (!ApplicationLocator.IsExpectedProviderExecutable(provider, path)) return false;
        var fullPath = Path.GetFullPath(path);
        switch (provider)
        {
            case "yoyo": _settings.YoyoExecutablePath = fullPath; break;
            case "codex": _settings.CodexExecutablePath = fullPath; break;
            case "workbuddy": _settings.WorkBuddyExecutablePath = fullPath; break;
            case "deepseek": _settings.DeepSeekExecutablePath = fullPath; break;
            case "doubao": _settings.DoubaoExecutablePath = fullPath; break;
            case "qwen": _settings.QwenExecutablePath = fullPath; break;
            default: return false;
        }
        PersistSettingsAsync();
        RefreshProviderInstallations(forceNotification: true);
        _ = RefreshStatusAsync();
        return true;
    }

    internal void RescanProviderInstallations()
    {
        _lastPathCapture = DateTimeOffset.MinValue;
        RefreshProviderInstallations(forceNotification: true);
        _ = RefreshStatusAsync();
    }

    private bool _providerDiscoveryRunning, _providerDiscoveryAgain;
    private DateTimeOffset _lastFullProviderDiscovery = DateTimeOffset.MinValue;
    private void RefreshProviderInstallations(bool forceNotification = false) => _ = RefreshProviderInstallationsAsync(forceNotification);
    private async Task RefreshProviderInstallationsAsync(bool forceNotification)
    {
        if (_providerDiscoveryRunning) { _providerDiscoveryAgain |= forceNotification; return; }
        _providerDiscoveryRunning = true;
        try
        {
            do
            {
                forceNotification |= _providerDiscoveryAgain;
                _providerDiscoveryAgain = false;
                var fullScan = forceNotification || DateTimeOffset.UtcNow - _lastFullProviderDiscovery >= TimeSpan.FromMinutes(1);
                if (fullScan) _lastFullProviderDiscovery = DateTimeOffset.UtcNow;
                var known = (_yoyoInstalled, _codexInstalled, _workBuddyInstalled, _deepSeekInstalled);
                var paths = (_settings.YoyoExecutablePath, _settings.CodexExecutablePath, _settings.WorkBuddyExecutablePath, _settings.DeepSeekExecutablePath, _settings.DoubaoExecutablePath, _settings.QwenExecutablePath);
                var found = await Task.Run(() =>
                {
                    if (!fullScan)
                    {
                        // Between full discoveries only validate remembered files.
                        // Removed applications disappear without rescanning registry trees.
                        var cachedYoyo = known._yoyoInstalled && ApplicationLocator.IsExpectedProviderExecutable("yoyo", paths.YoyoExecutablePath) ? paths.YoyoExecutablePath : null;
                        var cachedCodex = known._codexInstalled && ApplicationLocator.IsExpectedProviderExecutable("codex", paths.CodexExecutablePath) ? paths.CodexExecutablePath : null;
                        var cachedWorkBuddy = known._workBuddyInstalled && ApplicationLocator.IsExpectedProviderExecutable("workbuddy", paths.WorkBuddyExecutablePath) ? paths.WorkBuddyExecutablePath : null;
                        var cachedDeepSeek = known._deepSeekInstalled && ApplicationLocator.IsExpectedProviderExecutable("deepseek", paths.DeepSeekExecutablePath) ? paths.DeepSeekExecutablePath : null;
                        var db = ApplicationLocator.IsExpectedProviderExecutable("doubao", paths.DoubaoExecutablePath) ? paths.DoubaoExecutablePath : null;
                        var qw = ApplicationLocator.IsExpectedProviderExecutable("qwen", paths.QwenExecutablePath) ? paths.QwenExecutablePath : null;
                        return (Doubao:db, Qwen:qw, Yoyo:cachedYoyo, Codex:cachedCodex, WorkBuddy:cachedWorkBuddy, DeepSeek:cachedDeepSeek,
                            CodexInstalled:cachedCodex != null || (known._codexInstalled && paths.CodexExecutablePath == null));
                    }
                    var yoyoPath = ApplicationLocator.FindYoyoExecutable(paths.YoyoExecutablePath);
                    var codexPath = ApplicationLocator.FindCodexDesktopExecutable(paths.CodexExecutablePath, IsCodexProcess);
                    var workBuddyPath = ApplicationLocator.FindWorkBuddyExecutable(paths.WorkBuddyExecutablePath);
                    var deepSeekPath = ApplicationLocator.FindDeepSeekExecutable(paths.DeepSeekExecutablePath);
                    return (Doubao:ApplicationLocator.FindDoubaoExecutable(paths.DoubaoExecutablePath), Qwen:ApplicationLocator.FindQwenExecutable(paths.QwenExecutablePath), Yoyo:yoyoPath, Codex:codexPath, WorkBuddy:workBuddyPath, DeepSeek:deepSeekPath,
                        CodexInstalled:codexPath != null || ApplicationLocator.IsCodexDesktopInstalled(paths.CodexExecutablePath, IsCodexProcess));
                });
                if (_lifetimeCancellation.IsCancellationRequested) return;
                if (paths != (_settings.YoyoExecutablePath, _settings.CodexExecutablePath, _settings.WorkBuddyExecutablePath, _settings.DeepSeekExecutablePath, _settings.DoubaoExecutablePath, _settings.QwenExecutablePath)) { _providerDiscoveryAgain = true; continue; }
                var yoyo = found.Yoyo; var codex = found.Codex; var workBuddy = found.WorkBuddy; var deepSeek = found.DeepSeek; var doubao = found.Doubao; var qwen = found.Qwen;
                var changed = false;
                if (yoyo is not null && !string.Equals(_settings.YoyoExecutablePath, yoyo, StringComparison.OrdinalIgnoreCase)) { _settings.YoyoExecutablePath = yoyo; changed = true; }
                if (codex is not null && !string.Equals(_settings.CodexExecutablePath, codex, StringComparison.OrdinalIgnoreCase)) { _settings.CodexExecutablePath = codex; changed = true; }
                if (workBuddy is not null && !string.Equals(_settings.WorkBuddyExecutablePath, workBuddy, StringComparison.OrdinalIgnoreCase)) { _settings.WorkBuddyExecutablePath = workBuddy; changed = true; }
                if (deepSeek is not null && !string.Equals(_settings.DeepSeekExecutablePath, deepSeek, StringComparison.OrdinalIgnoreCase)) { _settings.DeepSeekExecutablePath = deepSeek; changed = true; }
                if (doubao is not null && !string.Equals(_settings.DoubaoExecutablePath, doubao, StringComparison.OrdinalIgnoreCase)) { _settings.DoubaoExecutablePath = doubao; changed = true; }
                if (qwen is not null && !string.Equals(_settings.QwenExecutablePath, qwen, StringComparison.OrdinalIgnoreCase)) { _settings.QwenExecutablePath = qwen; changed = true; }
                var deepSeekInstalled = deepSeek is not null;
                var yoyoInstalled = yoyo is not null;
                var codexInstalled = found.CodexInstalled;
                var workBuddyInstalled = workBuddy is not null;
                var availabilityChanged = yoyoInstalled != _yoyoInstalled || codexInstalled != _codexInstalled || workBuddyInstalled != _workBuddyInstalled || deepSeekInstalled != _deepSeekInstalled
                    || _doubaoInstalled != (doubao != null) || _qwenInstalled != (qwen != null);
                _doubaoInstalled = doubao != null;
                _qwenInstalled = qwen != null;
                _yoyoInstalled = yoyoInstalled;
                _codexInstalled = codexInstalled;
                _workBuddyInstalled = workBuddyInstalled;
                _deepSeekInstalled = deepSeekInstalled;
                if (changed) PersistSettingsAsync();
                if (availabilityChanged || changed) SendRenderSettings();
                if (availabilityChanged)
                {
                    ApplyProviderVisibility();
                    if (_expanded) Island.BeginAnimation(System.Windows.Controls.Border.HeightProperty, new DoubleAnimation(GetExpandedHeight(),TimeSpan.FromMilliseconds(220)));
                }
                if (availabilityChanged || forceNotification) ProviderAvailabilityChanged?.Invoke(this, EventArgs.Empty);
            } while (_providerDiscoveryAgain && !_lifetimeCancellation.IsCancellationRequested);
        }
        catch (Exception error) { System.Diagnostics.Trace.WriteLine("Provider discovery: " + error.GetBaseException().Message); }
        finally { _providerDiscoveryRunning = false; }
    }

    private string CodexSummary(CodexStatus status)
    {
        if (!status.IsRunning) return "未运行";
        var state = _settings.EnableCodexActivityDetection ? (status.RequiresConfirmation ? "待回答" : status.IsBusy ? "执行中" : "空闲") : "已打开";
        if (!_settings.ShowCodexLimits) return state;
        if (!status.LimitsAvailable) return $"{state} · {(status.LimitsLoading ? "限额读取中" : "限额不可用")}";
        var pieces = new List<string> { state };
        if (status.FiveHourRemainingPercent is int fiveHour) pieces.Add($"5小时 {fiveHour}%");
        if (status.WeeklyRemainingPercent is int weekly) pieces.Add($"本周 {weekly}%");
        return string.Join(" · ", pieces);
    }

    private void SetCodexStateText(CodexStatus status)
    {
        var state = !status.IsRunning ? "未运行" : !_settings.EnableCodexActivityDetection ? "已打开" : status.RequiresConfirmation ? "待回答" : status.IsBusy ? "执行中" : "空闲";
        var stateBrush = !status.IsRunning ? OfflineBrush : status.IsBusy || status.RequiresConfirmation ? BusyBrush : OnlineBrush;
        if (!_settings.ShowCodexLimits) { SetStatusInlines(CodexStateText, (state, stateBrush)); return; }
        if (!status.LimitsAvailable)
        {
            SetStatusInlines(CodexStateText, (state, stateBrush), (" · ", _secondaryTextBrush),
                (status.LimitsLoading ? "限额读取中" : "限额不可用", status.LimitsLoading ? _secondaryTextBrush : ErrorBrush));
            return;
        }
        var quota = new List<string>();
        if (status.FiveHourRemainingPercent is int fiveHour) quota.Add($"5小时 {fiveHour}%");
        if (status.WeeklyRemainingPercent is int weekly) quota.Add($"本周 {weekly}%");
        SetStatusInlines(CodexStateText, (state, stateBrush), (" · ", _secondaryTextBrush),
            (quota.Count > 0 ? string.Join(" · ", quota) : "限额不可用", quota.Count > 0 ? AccentBrush : ErrorBrush));
    }

    private void SetWorkBuddyStateText(WorkBuddyStatus status, WorkBuddyCredits credits)
    {
        var state = !status.IsRunning ? "未运行" : !status.DataAvailable ? "状态不可用" : status.RequiresConfirmation ? "待确认" : status.IsBusy ? "执行中" : "空闲";
        var stateBrush = !status.IsRunning ? OfflineBrush : !status.DataAvailable ? ErrorBrush : status.IsBusy ? BusyBrush : OnlineBrush;
        if (!_settings.ShowWorkBuddyCredits) { SetStatusInlines(WorkBuddyStateText, (state, stateBrush)); return; }
        SetStatusInlines(WorkBuddyStateText, (state, stateBrush), (" · ", _secondaryTextBrush),
            (WorkBuddyMetric(credits) ?? "", credits.Available ? AccentBrush : ErrorBrush));
    }

    private static void SetStatusInlines(TextBlock target, params (string Text, Brush Brush)[] parts)
    {
        // Keep the same Run objects while only values/colors change. Replacing all
        // inlines on every poll invalidates text layout even when status is identical.
        if (target.Inlines.Count != parts.Length || target.Inlines.Any(inline => inline is not Run))
        {
            target.Inlines.Clear();
            foreach (var part in parts) target.Inlines.Add(new Run(part.Text) { Foreground = part.Brush });
            return;
        }
        var current = target.Inlines.FirstInline;
        foreach (var part in parts)
        {
            var run = (Run)current!;
            if (run.Text != part.Text) run.Text = part.Text;
            if (!ReferenceEquals(run.Foreground, part.Brush)) run.Foreground = part.Brush;
            current = run.NextInline;
        }
    }

    private void ScheduleSummaryMarquee()
    {
        if (ExternalPresentationActive) { StopSummaryMarquee(); return; }
        if (_summaryMarqueeUpdatePending || _lifetimeCancellation.IsCancellationRequested) return;
        _summaryMarqueeUpdatePending = true;
        Dispatcher.BeginInvoke(() => { _summaryMarqueeUpdatePending = false; if (!_lifetimeCancellation.IsCancellationRequested) UpdateSummaryMarquee(); }, DispatcherPriority.Loaded);
    }

    private void UpdateSummaryMarquee()
    {
        if (ExternalPresentationActive) { StopSummaryMarquee(); return; }
        if ((!_isBalanceSummary && !_plainSummaryScroll) || _expanded || _focusModeHidden || _reverseHoverHidden || SummaryViewport.ActualWidth <= 0)
        { StopSummaryMarquee(); return; }
        SummaryText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var textWidth = SummaryText.DesiredSize.Width;
        var key = (InlineText(SummaryText), textWidth, SummaryViewport.ActualWidth, _settings.QuotaScrollSpeed);
        if (textWidth > SummaryViewport.ActualWidth && _summaryMarqueeKey is { } previous
            && previous.Text == key.Item1 && previous.Width == textWidth && _summaryMarqueeClock?.Controller is not null
            && SummaryPrimaryTranslate.HasAnimatedProperties)
        {
            if (previous.Speed != _settings.QuotaScrollSpeed)
                _summaryMarqueeClock.Controller.SpeedRatio = _settings.QuotaScrollSpeed / _summaryMarqueeBaseSpeed;
            _summaryMarqueeKey = key; return;
        }
        StopSummaryMarquee();
        if (textWidth <= SummaryViewport.ActualWidth)
        {
            SummaryTextClone.Visibility = Visibility.Collapsed;
            return;
        }
        var gap = SummaryText.FontSize * 5;
        _summaryMarqueeKey = key;
        SummaryTextClone.Visibility = Visibility.Visible;
        var cycleWidth = textWidth + gap;
        Canvas.SetLeft(SummaryText, 0);
        Canvas.SetLeft(SummaryTextClone, cycleWidth);
        // One shared animation clock keeps both copies in phase without a UI
        // timer or managed callback on every frame. WPF schedules rendering.
        var animation = new DoubleAnimation(0, -cycleWidth, TimeSpan.FromSeconds(cycleWidth / _settings.QuotaScrollSpeed))
            { RepeatBehavior = RepeatBehavior.Forever };
        var clock = animation.CreateClock();
        _summaryMarqueeClock = clock;
        _summaryMarqueeBaseSpeed = _settings.QuotaScrollSpeed;
        SummaryPrimaryTranslate.ApplyAnimationClock(TranslateTransform.XProperty, clock);
        SummaryCloneTranslate.ApplyAnimationClock(TranslateTransform.XProperty, clock);
    }

    private void StopSummaryMarquee()
    {
        if (!ViewCreated) return;
        _summaryMarqueeKey = null;
        _summaryMarqueeClock = null;
        SummaryPrimaryTranslate.BeginAnimation(TranslateTransform.XProperty, null);
        SummaryCloneTranslate.BeginAnimation(TranslateTransform.XProperty, null);
        Canvas.SetLeft(SummaryText, 0);
        Canvas.SetLeft(SummaryTextClone, 0);
        SummaryPrimaryTranslate.X = 0;
        SummaryCloneTranslate.X = 0;
        SummaryTextClone.Visibility = Visibility.Collapsed;
    }

    private void SetLaunchControls(bool enabled)
    {
        var cursor = enabled ? Cursors.Hand : Cursors.Arrow;
        YoyoIndicatorButton.Cursor = cursor;
        CodexIndicatorButton.Cursor = cursor;
        WorkBuddyIndicatorButton.Cursor = cursor;
        YoyoRowButton.Cursor = cursor;
        CodexRowButton.Cursor = cursor;
        WorkBuddyRowButton.Cursor = cursor;
        DeepSeekIndicatorButton.Cursor = DoubaoIndicatorButton.Cursor = QwenIndicatorButton.Cursor = cursor;
        DeepSeekRowButton.Cursor = cursor;
        DoubaoRowButton.Cursor = cursor;
        QwenRowButton.Cursor = cursor;
    }

    private void SystemThemeChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (_settings.ThemeMode == "system") Dispatcher.BeginInvoke(() => { ApplyTheme(); _nativeSettings?.Refresh(); });
    }

    private void ApplyTheme()
    {
        if (!ViewCreated) return;
        var light = IsLightTheme;
        if (_appliedLightTheme == light) return;
        _appliedLightTheme = light;
        var primary = Brush(light ? "#182033" : "#F2F5FF");
        var secondary = Brush(light ? "#5E687A" : "#9AA5BC");
        _secondaryTextBrush = secondary;
        Island.Background = Brush(light ? "#F4FFFFFF" : "#EB0E121C");
        Island.BorderBrush = Brush(light ? "#24182033" : "#1AFFFFFF");
        SummaryText.Foreground = secondary;
        SummaryTextClone.Foreground = secondary;
        if (_isBalanceSummary)
        {
            foreach (var textBlock in new[] { SummaryText, SummaryTextClone })
            foreach (var run in textBlock.Inlines.OfType<Run>().Where(run => !ReferenceEquals(run.Foreground, AccentBrush))) run.Foreground = secondary;
        }
        YoyoLabel.Foreground = primary;
        CodexLabel.Foreground = primary;
        WorkBuddyLabel.Foreground = primary;
        DeepSeekLabel.Foreground = primary;
        DoubaoLabel.Foreground = primary;
        QwenLabel.Foreground = primary;
        RecentResultText.Foreground = Brush(light ? "#59657A" : "#B9C2D4");
        RecentBorder.Background = Brush(light ? "#CCEAF0F7" : "#B8182033");
        _islandMenu.Background = Brush(light ? "#F7FFFFFF" : "#F00E131D");
        _islandMenu.BorderBrush = Brush(light ? "#24182033" : "#1FFFFFFF");
        _islandMenu.Foreground = primary;
        Resources["IslandMenuHoverBrush"] = Brush(light ? "#10182033" : "#16FFFFFF");
        if (_islandMenu.IsOpen) RebuildIslandMenu();
    }

    private bool IsLightTheme => _settings.ThemeMode == "light" || (_settings.ThemeMode == "system" && SystemUsesLightTheme());

    private static bool SystemUsesLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return Convert.ToInt32(key?.GetValue("AppsUseLightTheme", 1)) != 0;
        }
        catch { return true; }
    }

    private void WriteStatusSnapshot(YoyoStatus yoyo, CodexStatus codex, WorkBuddyStatus workBuddy, WorkBuddyCredits credits, RefreshTimings timings)
    {
        try
        {
            // Capture values on the UI thread; serialization and disk work belong to the worker.
            _ = _statusSnapshots.Submit(new
            {
                updatedAt = DateTimeOffset.Now,
                doubao = _settings.ShowDoubao ? _doubao : null, qwen = _settings.ShowQwen ? _qwen : null,
                deepSeek = new { _deepSeekStatus.IsRunning, _deepSeekStatus.Available, _deepSeekStatus.State, _deepSeekStatus.Error },
                yoyo = new { running = yoyo.IsYoyoRunning, available = yoyo.TaskStatusAvailable, busy = yoyo.IsBusy, points = yoyo.RemainingPoints, totalPoints = yoyo.TotalPoints, result = yoyo.RecentResult, recentResponseAt = yoyo.RecentUpdatedAt, readMilliseconds = timings.YoyoReadMilliseconds },
                codex = new
                {
                    running = codex.IsRunning,
                    busy = codex.IsBusy,
                    fiveHourRemainingPercent = codex.FiveHourRemainingPercent,
                    weeklyRemainingPercent = codex.WeeklyRemainingPercent,
                    fiveHourResetsAt = codex.FiveHourResetsAt,
                    weeklyResetsAt = codex.WeeklyResetsAt,
                    limitsLoading = codex.LimitsLoading,
                    limitsError = codex.LimitsError,
                    recentResponseAt = codex.RecentResponseAt,
                    readMilliseconds = timings.CodexReadMilliseconds,
                    activityReadMilliseconds = codex.ActivityReadMilliseconds,
                    limitsReadMilliseconds = codex.LimitsReadMilliseconds,
                    sessionsScanned = codex.SessionsScanned,
                    activeSessions = codex.ActiveSessions,
                    latestLifecycleAt = codex.LatestLifecycleAt,
                    hasStaleStarted = codex.HasStaleStarted
                },
                workBuddy = new { running = workBuddy.IsRunning, available = workBuddy.DataAvailable, busy = workBuddy.IsBusy, requiresConfirmation = workBuddy.RequiresConfirmation, confirmationId = workBuddy.ConfirmationId, summary = workBuddy.Summary, credits = credits.Remaining, totalCredits = credits.Total, recentResponseAt = workBuddy.RecentResponseAt, readMilliseconds = timings.WorkBuddyReadMilliseconds, creditsReadMilliseconds = timings.WorkBuddyCreditsReadMilliseconds }
            });
        }
        catch { }
    }

    private void OpenHome()
        => OpenSettingsInterface();

    private static SolidColorBrush Brush(string color) => (SolidColorBrush)new BrushConverter().ConvertFromString(color)!;
    private sealed record CompletionNotice(string Provider, string Response, DateTimeOffset CompletedAt);
    private readonly record struct TimedResult<T>(T Value, long ElapsedMilliseconds);
    private readonly record struct RefreshTimings(long YoyoReadMilliseconds, long CodexReadMilliseconds, long WorkBuddyReadMilliseconds, long WorkBuddyCreditsReadMilliseconds);
    private void OpenHome_Click(object sender, RoutedEventArgs e) => OpenHome();
    private void OpenYoyo_Click(object sender, RoutedEventArgs e) => OpenProviderAndAcknowledge("YOYO Claw", OpenYoyo, e);
    private void OpenCodex_Click(object sender, RoutedEventArgs e) => OpenProviderAndAcknowledge("Codex", OpenCodex, e);
    private void OpenWorkBuddy_Click(object sender, RoutedEventArgs e) => OpenProviderAndAcknowledge("WorkBuddy", OpenWorkBuddy, e);

    private void OpenProviderAndAcknowledge(string provider, Func<bool> openProvider, RoutedEventArgs e)
    {
        OpenProviderAndAcknowledge(provider, openProvider);
        e.Handled = true;
    }

    internal void OpenProviderFromMenu(string key)
    {
        switch (key.ToLowerInvariant())
        {
            case "yoyo": OpenProviderAndAcknowledge("YOYO Claw", OpenYoyo); break;
            case "codex": OpenProviderAndAcknowledge("Codex", OpenCodex); break;
            case "workbuddy": OpenProviderAndAcknowledge("WorkBuddy", OpenWorkBuddy); break;
            case "doubao": OpenProviderAndAcknowledge("豆包工作", () => OpenOffice("DoubaoWork", _settings.DoubaoExecutablePath)); break;
            case "qwen": OpenProviderAndAcknowledge("千问办公", () => OpenOffice("QwenWorkCN", _settings.QwenExecutablePath)); break;
            case "deepseek": OpenProviderAndAcknowledge("DeepSeek Harness", OpenDeepSeek); break;
        }
    }

    private void OpenProviderAndAcknowledge(string provider, Func<bool> openProvider)
    {
        var opened = _settings.EnableAppLaunch && !_dragging && openProvider();
        // Hosted notifications belong to the presenter. A cold owner has no rows to collapse.
        if (!ViewCreated) { ClearProviderHighlight(); return; }
        if (opened
            && string.Equals(provider, _highlightedProvider, StringComparison.OrdinalIgnoreCase)
            && (_activeCompletionNotice is not null || _activeSystemNotice is not null))
        {
            _manualCollapseUntilPointerExit = true;
            CancelNotificationHold();
            _activeCompletionNotice = null;
            _activeSystemNotice = null;
            ClearProviderHighlight();
            UpdateRecentNotice();
            CollapseIsland(true);
            UpdateDisplayMode();
        }
        else if (_activeCompletionNotice is null && _activeConfirmationNotice is null && _activeSystemNotice is null)
            ClearProviderHighlight();
    }
    private void Refresh_Click(object sender, RoutedEventArgs e) => RequestReset();
    private void RequestReset()
    {
        if (_renderOutput != null) _renderOutput.Send(new RenderReply("reset"));
        else RefreshFromExternalRequest();
    }
    private void Exit_Click(object sender, RoutedEventArgs e) => ExitIsland();
}

internal sealed record ProviderMenuEntry(string Key, string Label, string State, string Color, bool CanLaunch);
