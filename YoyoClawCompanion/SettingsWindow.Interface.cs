using System.Windows.Controls;

namespace YoyoClawCompanion;

public partial class SettingsWindow
{
    private void SettingsInterface_Changed(object sender, SelectionChangedEventArgs args)
    {
        if (_loading || _closed || SettingsInterfaceCombo.SelectedItem is not ComboBoxItem item) return;
        _island.SetSettingsInterfacePreference(item.Tag?.ToString() ?? "classic");
        SettingsInterfaceHint.Text = "已保存。关闭此窗口后再次打开设置，即可使用所选界面；无需重启灵动岛。";
    }
}
