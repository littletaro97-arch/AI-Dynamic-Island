using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Island.PluginContracts;
using YoyoClawCompanion.Controls;
using YoyoClawCompanion.Plugins;
using YoyoClawCompanion.Services;
using Color = System.Windows.Media.Color;
namespace YoyoClawCompanion;
public partial class SettingsWindow
{
    private sealed record PluginCardRow(PluginSettingsCard Card, string Schema);
    private readonly Dictionary<string, PluginCardRow> _pluginCards = new();
    private readonly Dictionary<(PluginRuntimeEntry Entry, string Key), JsonElement> _pendingPluginValues = new();
    private readonly DispatcherTimer _pluginValueDelay = new() { Interval = TimeSpan.FromMilliseconds(160) };
    private readonly DispatcherTimer _pluginFeedbackDelay = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly PluginCatalog _pluginCatalog = new(App.IsPreviewMode);
    private PluginCatalogEntry[] _availablePlugins = PluginCatalog.Bundled();
    private bool _pluginBuilding, _pluginBusy, _pluginCatalogRequested, _pluginExpansionInitialized;
    private string? _expandedPluginId;
    private int _pluginExpansionRevision, _pluginFeedbackRevision;
    private ImageSource? _pluginFallbackIcon;
    internal Task FinalPluginValues { get; private set; } = Task.CompletedTask;
    private void InitializePluginSettings()
    {
        _island.PluginsChanged += Plugins_Changed; _island.PluginPresentationChanged += PluginPresentation_Changed;
        _pluginValueDelay.Tick += async (_, _) => { _pluginValueDelay.Stop(); await FlushPluginValues(); };
        _pluginFeedbackDelay.Tick += (_, _) => HidePluginFeedback();
        IsVisibleChanged += (_, _) => { if (!IsVisible) HidePluginFeedback(false); };
        Closed += (_, _) =>
        {
            _island.PluginsChanged -= Plugins_Changed; _island.PluginPresentationChanged -= PluginPresentation_Changed;
            _pluginValueDelay.Stop(); _pluginFeedbackDelay.Stop(); FinalPluginValues = FlushPluginValues();
        };
        RefreshPluginRows(); UpdatePluginControls(false);
    }
    private PluginRuntimeEntry? FindPluginEntry(string id) => _island.Plugins?.Entries.FirstOrDefault(e => e.Installed.Manifest.Id == id);
    private void Plugins_Changed(object? sender, EventArgs e) { if (!_closed) RefreshPluginRows(); }
    private void PluginPresentation_Changed(object? sender, EventArgs e) { if (_closed) return; UpdateDependencyStates(); UpdatePluginControls(true); }
    private async Task FlushPluginValues()
    {
        var values = _pendingPluginValues.ToArray(); _pendingPluginValues.Clear();
        // Dispatch the entire batch before yielding. The host serializes writes.
        // A close during the first acknowledgement must not lose the next edit.
        if (values.Length == 0 || _island.Plugins is not { } plugins) return;
        try { await Task.WhenAll(values.Select(pair => plugins.ValueAsync(pair.Key.Entry, pair.Key.Key, pair.Value))); }
        catch (Exception error) { ShowPluginFeedback(error.GetBaseException().Message, true); }
    }
    private async Task PluginOperation(Func<Task> action, string? success = null)
    {
        if (_pluginBusy) return;
        _pluginBusy = true; PluginInstallFileButton.IsEnabled = PluginRefreshCatalogButton.IsEnabled = false;
        PluginRefreshCatalogButton.Content = "正在处理…"; RefreshPluginRows();
        try { await FlushPluginValues(); await action(); if (success != null) ShowPluginFeedback(success); }
        catch (Exception error) { ShowPluginFeedback("操作失败：" + error.GetBaseException().Message, true); System.Diagnostics.Trace.WriteLine("Plugin operation: " + error); }
        finally
        {
            _pluginBusy = false;
            if (!_closed) { PluginInstallFileButton.IsEnabled = PluginRefreshCatalogButton.IsEnabled = true; PluginRefreshCatalogButton.Content = "刷新列表"; RefreshPluginRows(); }
        }
    }
    private void ShowPluginFeedback(string message, bool error = false)
    {
        if (_closed || !IsVisible) return;
        ++_pluginFeedbackRevision; _pluginFeedbackDelay.Stop();
        PluginFeedbackText.Text = message;
        PluginFeedbackText.Foreground = error ? new SolidColorBrush(Color.FromRgb(229,83,75)) : Foreground;
        var from = PluginFeedbackNotice.Visibility == Visibility.Visible ? PluginFeedbackNotice.Opacity : 0;
        PluginFeedbackNotice.Visibility = Visibility.Visible;
        PluginFeedbackNotice.BeginAnimation(OpacityProperty, new DoubleAnimation(from,1,TimeSpan.FromMilliseconds(160)));
        _pluginFeedbackDelay.Interval = TimeSpan.FromSeconds(error ? 8 : 4); _pluginFeedbackDelay.Start();
    }
    private void HidePluginFeedback(bool animate = true)
    {
        _pluginFeedbackDelay.Stop(); var revision = ++_pluginFeedbackRevision;
        if (!animate || !IsVisible) { PluginFeedbackNotice.BeginAnimation(OpacityProperty,null); PluginFeedbackNotice.Opacity = 0; PluginFeedbackNotice.Visibility = Visibility.Collapsed; return; }
        var fade = new DoubleAnimation(PluginFeedbackNotice.Opacity,0,TimeSpan.FromMilliseconds(160));
        fade.Completed += (_, _) => { if (revision == _pluginFeedbackRevision) PluginFeedbackNotice.Visibility = Visibility.Collapsed; };
        PluginFeedbackNotice.BeginAnimation(OpacityProperty,fade);
    }
    private async void PluginInstallFile_Click(object sender, RoutedEventArgs e)
    {
        if (_island.Plugins == null) { ShowPluginFeedback("插件管理正在初始化，请稍后。", true); return; }
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "安装插件", Filter = "插件包 (*.zip)|*.zip", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        await PluginOperation(() => _island.Plugins.InstallAsync(dialog.FileName), "插件已安装，可在卡片中调整参数。");
    }
    private async void PluginCatalog_Click(object sender, RoutedEventArgs e) => await RefreshPluginCatalog();
    private void EnsurePluginCatalog()
    {
        if (_pluginCatalogRequested || _pluginBusy) return;
        _pluginCatalogRequested = true; _ = RefreshPluginCatalog();
    }
    private Task RefreshPluginCatalog() => PluginOperation(async () =>
    {
        var available = await _pluginCatalog.ReadAsync(); if (_closed) return;
        _availablePlugins = available; RefreshPluginRows();
    });
    private async Task InstallListedPlugin(string id)
    {
        if (_island.Plugins == null) throw new InvalidOperationException("插件管理正在初始化，请稍后。");
        var revision = _pluginExpansionRevision;
        var item = _availablePlugins.First(p => p.Id == id);
        await _island.Plugins.InstallAsync(item);
        if (revision == _pluginExpansionRevision) SetExpandedPlugin(id, true);
    }
    private void SetExpandedPlugin(string? id, bool animate)
    {
        ++_pluginExpansionRevision; _pluginExpansionInitialized = true; _expandedPluginId = id;
        foreach (var pair in _pluginCards) pair.Value.Card.SetExpanded(pair.Key == id && FindPluginEntry(pair.Key) != null, animate);
    }
    private void RefreshPluginRows()
    {
        var entries = _island.Plugins?.Entries ?? Array.Empty<PluginRuntimeEntry>();
        var ids = entries.Select(e=>e.Installed.Manifest.Id).Concat(_availablePlugins.Select(p=>p.Id)).Distinct(StringComparer.Ordinal).ToArray();
        if (!_pluginExpansionInitialized && entries.Count > 0)
        {
            _pluginExpansionInitialized = true;
            _expandedPluginId = (entries.FirstOrDefault(e=>e.Installed.Preference.Enabled) ?? entries[0]).Installed.Manifest.Id;
        }
        if (_expandedPluginId != null && FindPluginEntry(_expandedPluginId) == null) _expandedPluginId = null;
        foreach (var id in _pluginCards.Keys.Except(ids).ToArray()) { PluginListPanel.Children.Remove(_pluginCards[id].Card); _pluginCards.Remove(id); }
        if (ids.Length > 0 && PluginListPanel.Children.Count == 1 && PluginListPanel.Children[0] is TextBlock) PluginListPanel.Children.Clear();
        _pluginBuilding = true;
        try
        {
            for (var index=0; index<ids.Length; index++)
            {
                var id = ids[index]; var entry = FindPluginEntry(id); var available = _availablePlugins.FirstOrDefault(p=>p.Id==id);
                var schema = entry == null ? "catalog" : entry.Installed.Manifest.Version;
                if (!_pluginCards.TryGetValue(id,out var row) || row.Schema != schema)
                {
                    if (row != null) PluginListPanel.Children.Remove(row.Card);
                    var card = CreatePluginCard(id,entry?.Installed.Manifest.Settings ?? []);
                    row = new(card,schema); _pluginCards[id] = row;
                }
                var currentIndex = PluginListPanel.Children.IndexOf(row.Card);
                if (currentIndex != index) { if (currentIndex >= 0) PluginListPanel.Children.RemoveAt(currentIndex); PluginListPanel.Children.Insert(index,row.Card); }
                var installed = entry != null;
                var newer = installed && available != null && Version.Parse(available.Version.Split('-')[0]) > Version.Parse(entry!.Installed.Manifest.Version.Split('-')[0]);
                var pending = available == null || available.DownloadUrl.Length == 0;
                var incompatible = available != null && Version.Parse(available.MinimumHostVersion) > Version.Parse(GitHubUpdateService.CurrentVersion);
                var installText = pending ? "尚未发布" : incompatible ? "需要 " + available!.MinimumHostVersion : newer ? "更新至 v" + available!.Version : "安装";
                var icon = entry?.Icon ?? (_pluginFallbackIcon ??= ProviderIconService.FromFilledGeometry((Geometry)FindResource("IconComponents")));
                row.Card.UpdateHeader(entry?.Installed.Manifest.Name ?? available!.Name, entry?.Installed.Manifest.Version ?? available!.Version,
                    entry?.Installed.Manifest.Description ?? available!.Description, icon, entry?.Icon != null, installed, _pluginBusy,
                    entry?.Installed.Preference.Enabled == true, installText, !pending && !incompatible && _island.Plugins != null, newer);
                if (entry != null)
                {
                    var parametersVisible = !entry.Installed.Manifest.RequiresTargetApplication || entry.TargetInstalled == true;
                    var pendingKeys = _pendingPluginValues.Keys.Where(k=>k.Entry==entry).Select(k=>k.Key).ToHashSet();
                    row.Card.UpdateStatus(entry.RecoveryNotice==null?entry.Status:entry.Status+" · "+entry.RecoveryNotice, parametersVisible, entry.Installed.Preference.Enabled, _pluginBusy, entry.Installed.Manifest.Settings, entry.Installed.Preference.Values, pendingKeys);
                }
                row.Card.SetExpanded(installed && id == _expandedPluginId, false);
            }
            if (ids.Length == 0 && PluginListPanel.Children.Count == 0) PluginListPanel.Children.Add(new TextBlock { Text = "暂无可用插件，可从文件安装本地插件包。", Margin = new Thickness(0,12,0,14) });
            PluginListNote.Text = $"共 {ids.Length} 个插件 · 从文件安装可添加本地插件";
        }
        finally { _pluginBuilding = false; }
    }
    private PluginSettingsCard CreatePluginCard(string id, PluginSettingDefinition[] definitions)
    {
        var card = new PluginSettingsCard(id,definitions);
        card.ExpansionRequested += () => SetExpandedPlugin(_expandedPluginId == id ? null : id,true);
        card.EnableRequested += async enabled =>
        {
            var entry = FindPluginEntry(id); if (_pluginBuilding || entry == null || _island.Plugins == null) return;
            var revision = _pluginExpansionRevision;
            await PluginOperation(()=>_island.Plugins.EnableAsync(entry,enabled));
            if (revision == _pluginExpansionRevision) SetExpandedPlugin(enabled ? id : _expandedPluginId == id ? null : _expandedPluginId,true);
        };
        card.ValueRequested += (key,value) =>
        {
            var entry = FindPluginEntry(id); if (_pluginBuilding || entry == null) return;
            _pendingPluginValues[(entry,key)] = value; _pluginValueDelay.Stop(); _pluginValueDelay.Start();
        };
        card.InstallRequested += async () => await PluginOperation(()=>InstallListedPlugin(id),"插件已安装，原有参数已保留。");
        card.RemoveRequested += async () =>
        {
            var entry = FindPluginEntry(id); if (entry != null && _island.Plugins != null) await PluginOperation(()=>_island.Plugins.UninstallAsync(entry),"插件已卸载。");
        };
        return card;
    }
    private void UpdatePluginControls(bool animate)
    {
        var constraints = _island.Plugins?.Constraints ?? PresentationConstraints.None; var active = _island.ExternalPresentationActive;
        bool Restricted(PresentationConstraints flag) => (constraints & flag) != 0;
        var position = Restricted(PresentationConstraints.Position);
        PositionPreviewViewbox.BeginAnimation(OpacityProperty, null); var from = PositionPreviewViewbox.Opacity; PositionPreviewViewbox.Opacity = position ? .45 : 1;
        if (animate) PositionPreviewViewbox.BeginAnimation(OpacityProperty, new DoubleAnimation(from, PositionPreviewViewbox.Opacity, TimeSpan.FromMilliseconds(160)));
        if (position) PositionModeText.Text = "位置由呈现插件管理"; else UpdatePositionControls(PreviewDisplay is { } display ? _island.PositionForDisplay(display).Preset : _island.CurrentSettings.PositionPreset);
        PluginPresentationHint.Text = "当前由 " + _island.Plugins?.PresenterName + " 呈现；标灰项目暂不可调整，普通模式配置已保留。"; PluginPresentationHint.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (animate && active) PluginPresentationHint.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        var groups = new (PresentationConstraints Flag, FrameworkElement[] Elements)[]{
            (PresentationConstraints.Position,[PositionCard]),
            (PresentationConstraints.Appearance,[CornerSlider,OpacitySlider,WidthSlider,ExpandedWidthSlider,HeightSlider,ShadowCheck,TopmostCheck]),
            (PresentationConstraints.Typography,[TextSizeSlider]),(PresentationConstraints.Clock,[ReadyClockCheck]),(PresentationConstraints.Scrolling,[QuotaScrollSpeedSlider]),
            (PresentationConstraints.Expansion,[HoverExpansionCheck,HoverDelayPanel,ReverseHoverCheck,ReplyFirstWhenExpandedUpCheck,AllowExpandedBeyondScreenCheck,MaxResponseLinesCombo]),
            (PresentationConstraints.NotificationTiming,[CompletionDisplayPanel,SystemNotificationDisplaySlider]),(PresentationConstraints.FullscreenPolicy,[FullscreenActiveOnlyCheck])
        };
        foreach (var group in groups) foreach (var element in group.Elements) { element.IsEnabled = !Restricted(group.Flag); if (element.IsEnabled && ReferenceEquals(element, HoverDelayPanel)) element.IsEnabled = HoverExpansionCheck.IsChecked == true; if (element.IsEnabled && ReferenceEquals(element, CompletionDisplayPanel)) element.IsEnabled = CompletionNotificationsCheck.IsChecked == true || ConfirmationNotificationsCheck.IsChecked == true; element.ToolTip = Restricted(group.Flag) ? "当前呈现插件不支持此项；普通配置已保留" : null; }
    }
}
