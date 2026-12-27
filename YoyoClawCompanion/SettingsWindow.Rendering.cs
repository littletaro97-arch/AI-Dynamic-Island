using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using YoyoClawCompanion.Services;

namespace YoyoClawCompanion;

public partial class SettingsWindow
{
    private int _renderingFeedbackVersion;
    private bool _restartingForRendering;

    internal void OpenRenderingOptions()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_closed) return;
            SettingsScroll.UpdateLayout();
            ScrollToSection(RenderingOptionsGroup);
        }, DispatcherPriority.Loaded);
    }

    private void SoftwareRendering_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || _closed || _restartingForRendering) return;
        var settings = _island.CurrentSettings;
        settings.UseSoftwareRendering = SoftwareRenderingCheck.IsChecked == true;
        _island.ApplySettings(settings, preserveMarquee: true);
        RenderingFeedbackText.Text = "";
        UpdateRenderingState(animate: true);
    }

    private void UpdateRenderingState(bool animate)
    {
        var pending = (SoftwareRenderingCheck.IsChecked == true) != App.UsesSoftwareRendering;
        RenderingCurrentModeText.Text = App.UsesSoftwareRendering ? "当前：软件渲染" : "当前：系统默认（优先硬件加速）";
        SoftwareRenderingCheck.IsEnabled = !_restartingForRendering;
        RenderingRestartButton.IsEnabled = pending && !_restartingForRendering;
        var version = ++_renderingFeedbackVersion;
        var from = RenderingRestartButton.Opacity;
        RenderingRestartButton.BeginAnimation(OpacityProperty, null);
        if (!animate)
        {
            RenderingRestartButton.Opacity = pending ? 1 : 0;
            RenderingRestartButton.Visibility = pending ? Visibility.Visible : Visibility.Hidden;
            return;
        }
        RenderingRestartButton.Visibility = Visibility.Visible;
        var fade = new DoubleAnimation(from, pending ? 1 : 0, TimeSpan.FromMilliseconds(160));
        fade.Completed += (_, _) =>
        {
            if (version != _renderingFeedbackVersion) return;
            RenderingRestartButton.BeginAnimation(OpacityProperty, null);
            RenderingRestartButton.Opacity = pending ? 1 : 0;
            if (!pending) RenderingRestartButton.Visibility = Visibility.Hidden;
        };
        RenderingRestartButton.BeginAnimation(OpacityProperty, fade);
    }

    private async void RenderingRestart_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _restartingForRendering || (SoftwareRenderingCheck.IsChecked == true) == App.UsesSoftwareRendering) return;
        _restartingForRendering = true;
        RenderingRestartButton.Content = "正在重启…";
        UpdateRenderingState(animate: false);
        var restarted = await _island.RestartAsync();
        if (restarted || _closed) return;
        _restartingForRendering = false;
        RenderingRestartButton.Content = "重启并应用";
        RenderingFeedbackText.Text = "未能重启。请确认设置能够保存，再重新打开灵动岛。";
        RenderingFeedbackText.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        UpdateRenderingState(animate: false);
    }
}
