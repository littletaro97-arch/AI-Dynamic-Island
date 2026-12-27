using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using YoyoClawCompanion.Controls;
using YoyoClawCompanion.Services;
namespace YoyoClawCompanion;
public partial class SettingsWindow
{
    private readonly Dictionary<FrameworkElement, (bool Visible, int Revision)> _providerVisibility = new();
    private readonly Dictionary<string, ImageSource> _providerIcons = new();
    private int _providerIconVersion, _providerVisibilityVersion;
    private void UpdateProviderSettingVisibility(IReadOnlyDictionary<string, ProviderInstallationState> installations)
    {
        bool Installed(string key) => installations.TryGetValue(key, out var entry) && entry.IsInstalled;
        void Group(string key, params FrameworkElement[] controls)
        { foreach (var control in controls) SetProviderSettingVisible(FindAncestor<ExpandableSettingCard>(control) ?? control, Installed(key)); }
        Group("yoyo", YoyoCheck, YoyoCreditsCheck, YoyoAutoCheckinCheck, YoyoLaunchForCheckinCheck);
        Group("codex", CodexCheck, CodexActivityCheck, CodexLimitsCheck, CodexResetReminderCheck, CodexConfirmationNotificationsCheck);
        Group("workbuddy", WorkBuddyCheck, WorkBuddyCreditsCheck);
        Group("deepseek", DeepSeekCheck);
        Group("doubao", DoubaoCheck);
        Group("qwen", QwenCheck);
        SetProviderSettingVisible(ConfirmationNotificationsCheck, Installed("workbuddy") || Installed("deepseek"));
        foreach (var (key, status) in new[] { ("yoyo",YoyoInstallStatus), ("codex",CodexInstallStatus), ("workbuddy",WorkBuddyInstallStatus), ("deepseek",DeepSeekInstallStatus), ("doubao",DoubaoInstallStatus), ("qwen",QwenInstallStatus) })
            if (status.Parent is FrameworkElement row) SetProviderSettingVisible(row, Installed(key));
    }
    private void SetProviderSettingVisible(FrameworkElement element, bool visible)
    {
        if (_providerVisibility.TryGetValue(element, out var previous) && previous.Visible == visible) return;
        var revision = ++_providerVisibilityVersion;
        _providerVisibility[element] = (visible, revision);
        if (!visible && element is ExpandableSettingCard card) card.SetExpanded(false);
        if (!IsLoaded || !IsVisible)
        {
            element.BeginAnimation(OpacityProperty, null); element.Opacity = visible ? (element.IsEnabled ? 1 : .42) : 0;
            element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed; element.IsHitTestVisible = visible; return;
        }
        var from = element.Visibility == Visibility.Visible ? element.Opacity : 0;
        element.Visibility = Visibility.Visible; element.IsHitTestVisible = visible;
        var fade = new DoubleAnimation(from, visible ? (element.IsEnabled ? 1 : .42) : 0, TimeSpan.FromMilliseconds(160));
        fade.Completed += (_, _) =>
        {
            if (_closed || !_providerVisibility.TryGetValue(element, out var latest) || latest.Revision != revision) return;
            element.BeginAnimation(OpacityProperty, null); element.Opacity = visible ? (element.IsEnabled ? 1 : .42) : 0;
            element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed; element.IsHitTestVisible = visible;
        };
        element.BeginAnimation(OpacityProperty, fade);
    }
    private async Task RefreshProviderIconsAsync()
    {
        var version = ++_providerIconVersion;
        var installed = _island.GetProviderInstallations().Where(p => p.IsInstalled).Select(p => p.Key).ToArray();
        var current = _island.CurrentSettings;
        var snapshot = new IslandSettings { YoyoExecutablePath = current.YoyoExecutablePath, CodexExecutablePath = current.CodexExecutablePath, WorkBuddyExecutablePath = current.WorkBuddyExecutablePath, DeepSeekExecutablePath = current.DeepSeekExecutablePath, DoubaoExecutablePath = current.DoubaoExecutablePath, QwenExecutablePath = current.QwenExecutablePath };
        var icons = await Task.Run(() => installed.ToDictionary(key => key, key => ProviderIconService.Load(key, snapshot)));
        if (_closed || version != _providerIconVersion) return;
        _providerIcons.Clear();
        foreach (var pair in icons) if (pair.Value != null) _providerIcons[pair.Key] = pair.Value;
        foreach (var (key, controls) in new[] {
            ("yoyo",new[]{YoyoCheck,YoyoCreditsCheck,YoyoAutoCheckinCheck,YoyoLaunchForCheckinCheck}),
            ("codex",new[]{CodexCheck,CodexActivityCheck,CodexLimitsCheck,CodexResetReminderCheck,CodexConfirmationNotificationsCheck}),
            ("workbuddy",new[]{WorkBuddyCheck,WorkBuddyCreditsCheck,ConfirmationNotificationsCheck}),("deepseek",new[]{DeepSeekCheck}), ("doubao",new[]{DoubaoCheck}), ("qwen",new[]{QwenCheck}) })
            foreach (var control in controls) control.Tag = ProviderIcon(key);
        LoadProviderOrder(current.ProviderOrder);
    }
}
