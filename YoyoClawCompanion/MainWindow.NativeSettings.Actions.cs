using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using Island.NativeSettings;
using YoyoClawCompanion.Services;

namespace YoyoClawCompanion;

public partial class MainWindow
{
    private sealed partial class NativeSettingsSession
    {
        private async Task Execute(NativeSettingsCommand command)
        {
            if (command.Kind == "navigation") { island._settings.SettingsNavigationCollapsed = command.Value is true; island.PersistSettingsAsync(); return; }
            if (command.Kind == "order" && command.Value is string[] order)
            { island._settings.ProviderOrder = string.Join(',', order.Select(ProviderKey).Where(k => k.Length > 0)); island.ApplySettings(island._settings, preserveMarquee: true); return; }
            if (command.Kind == "set")
            {
                if (command.Key.StartsWith("PresetName"))
                {
                    var slot = command.Key == "PresetName" ? 1 : int.Parse(command.Key[10..]);
                    await presetOperations.WaitAsync();
                    try { await Task.Run(() => SettingsPresetStore.Rename(slot, command.Value?.ToString())); presets = await Task.Run(SettingsPresetStore.Load); }
                    finally { presetOperations.Release(); } return;
                }
                if (command.Key.StartsWith("plugin."))
                {
                    var manager = island.Plugins ?? throw new InvalidOperationException("插件管理正在初始化。");
                    await PluginOperation(async () =>
                    {
                        if (command.Key.StartsWith("plugin.enabled."))
                        {
                            var entry = manager.Entries.First(e => e.Installed.Manifest.Id == command.Key[15..]);
                            await manager.EnableAsync(entry, command.Value is true);
                        }
                        else
                        {
                            var entry = manager.Entries.First(e => command.Key.StartsWith("plugin.value." + e.Installed.Manifest.Id + ".", StringComparison.Ordinal));
                            var setting = command.Key[(14 + entry.Installed.Manifest.Id.Length)..];
                            await manager.ValueAsync(entry, setting, JsonSerializer.SerializeToElement(command.Value));
                        }
                    }); return;
                }
                throw new InvalidOperationException("未知设置项。");
            }
            var id = command.Key;
            if (id == "classic.more") { island.OpenSettingsInterface("classic"); return; }
            if (id == "window.activate" || id == "providers.rescan") { island.RescanProviderInstallations(); return; }
            if (id == "display")
            {
                var displays = island.ConnectedDisplays; if (displays.Count < 2) return;
                var index = displays.ToList().FindIndex(d => d.Id == CurrentDisplay?.Id);
                island.GoToDisplay(displays[(index + 1) % displays.Count]); return;
            }
            if (id.StartsWith("position.") || id.StartsWith("nudge."))
            {
                var display = CurrentDisplay; if (display is null || !Snapshot().PositionEnabled) return;
                if (id.StartsWith("position.")) island.MoveToDisplayPreset(NativeSettingsBinding.PositionIds[int.Parse(id[9..])], display);
                else if (id == "nudge.center") island.MoveToDisplayPreset(island.PositionForDisplay(display).Preset == "custom" ? "topCenter" : island.PositionForDisplay(display).Preset, display);
                else island.NudgeDisplayPosition(display, id == "nudge.left" ? -4 : id == "nudge.right" ? 4 : 0, id == "nudge.up" ? -4 : id == "nudge.down" ? 4 : 0);
                return;
            }
            if (id == "notification.banner") { Process.Start(new ProcessStartInfo("ms-settings:notifications") { UseShellExecute = true }); return; }
            if (id == "notification.access") { await island.ConfigureSystemNotificationsAsync(requestAccess: true); return; }
            if (id.StartsWith("notification.restore."))
            {
                var rule = island._settings.IgnoredNotificationTitles.FirstOrDefault(r => FilterId(r) == id[21..]);
                if (rule is not null) await island.RestoreNotificationTitleAsync(rule); return;
            }
            if (id.StartsWith("preset.save.") || id.StartsWith("preset.load."))
            {
                var slot = int.Parse(id[(id.LastIndexOf('.') + 1)..]) + 1;
                await presetOperations.WaitAsync();
                try
                {
                    if (id.StartsWith("preset.save."))
                    { var snapshot = SettingsPresetStore.CaptureForSave(island._settings); await Task.Run(() => SettingsPresetStore.Save(slot, snapshot)); notice = "方案已保存"; }
                    else
                    {
                        var preset = presets.FirstOrDefault(p => p.Slot == slot); if (preset is null) return;
                        island.ApplyPresetSettings(SettingsPresetStore.Apply(preset, island._settings)); notice = "方案已应用";
                    }
                    presets = await Task.Run(SettingsPresetStore.Load); presetsLoaded = true;
                }
                finally { presetOperations.Release(); } return;
            }
            if (id == "renderer") { if (System.Windows.Application.Current is App app) await app.RestartForRenderingAsync(island._settings); return; }
            if (id == "update.check") { await island.UpdateService.CheckAsync(); return; }
            if (id == "update.install") { await island.UpdateService.DownloadAndInstallAsync(); return; }
            const string projectUrl = "https://github.com/littletaro97-arch/AI-Dynamic-Island";
            if (id == "project.open") { Process.Start(new ProcessStartInfo(projectUrl) { UseShellExecute = true }); return; }
            if (id == "project.copy") { System.Windows.Clipboard.SetText(projectUrl); notice = "项目地址已复制"; return; }
            if (id.StartsWith("provider.path."))
            {
                using var dialog = new System.Windows.Forms.OpenFileDialog { Filter = "应用程序 (*.exe)|*.exe", CheckFileExists = true };
                if (dialog.ShowDialog(new NativeDialogOwner(presenter.WindowHandle)) == System.Windows.Forms.DialogResult.OK && !island.SetProviderExecutablePath(id[14..], dialog.FileName)) notice = "所选程序与应用不匹配。";
                return;
            }
            if (id == "plugins.refresh") { await PluginOperation(async () => availablePlugins = await catalog.ReadAsync()); return; }
            if (id == "plugins.file")
            {
                using var dialog = new System.Windows.Forms.OpenFileDialog { Title = "安装插件", Filter = "插件包 (*.zip)|*.zip", CheckFileExists = true };
                if (dialog.ShowDialog(new NativeDialogOwner(presenter.WindowHandle)) == System.Windows.Forms.DialogResult.OK) await PluginOperation(() => island.Plugins!.InstallAsync(dialog.FileName)); return;
            }
            if (id.StartsWith("plugin.install."))
            {
                await PluginOperation(async () =>
                {
                    var item = availablePlugins.First(p => p.Id == id[15..]); var path = await catalog.DownloadAsync(item);
                    try { await island.Plugins!.InstallAsync(path, item.Sha256, item.Id, item.Version); }
                    finally { File.Delete(path); }
                }); return;
            }
            if (id.StartsWith("plugin.remove."))
            {
                await PluginOperation(() => island.Plugins!.UninstallAsync(island.Plugins.Entries.First(p => p.Installed.Manifest.Id == id[14..]))); return;
            }
            throw new InvalidOperationException("未识别的设置操作：" + id);
        }
        private async Task PluginOperation(Func<Task> action)
        {
            if (pluginBusy) throw new InvalidOperationException("插件操作进行中，请稍后。");
            if (island.Plugins is null) throw new InvalidOperationException("插件管理正在初始化。");
            pluginBusy = true; Refresh();
            try { await action(); notice = "插件操作已完成"; }
            finally { pluginBusy = false; Refresh(); }
        }
        private sealed class NativeDialogOwner(nint handle) : System.Windows.Forms.IWin32Window { public IntPtr Handle => handle; }
    }
}
