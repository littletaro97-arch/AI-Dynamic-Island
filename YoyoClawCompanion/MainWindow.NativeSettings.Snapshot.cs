using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Island.NativeSettings;
using Island.PluginContracts;
using YoyoClawCompanion.Plugins;
using YoyoClawCompanion.Services;

namespace YoyoClawCompanion;

public partial class MainWindow
{
    private sealed partial class NativeSettingsSession
    {
        private IReadOnlyList<SettingsPresetSlot> presets = [];
        private bool presetsLoaded, pluginBusy;
        private readonly PluginCatalog catalog = new(App.IsPreviewMode);
        private PluginCatalogEntry[] availablePlugins = PluginCatalog.Bundled();
        private readonly SemaphoreSlim presetOperations = new(1, 1);
        private static string ProviderName(string key) => key switch { "codex" => "Codex", "workbuddy" => "WorkBuddy", "yoyo" => "YOYO", "deepseek" => "DeepSeek", "doubao" => "豆包工作", "qwen" => "千问办公", _ => key };
        private static string ProviderKey(string name) => name switch { "Codex" => "codex", "WorkBuddy" => "workbuddy", "YOYO" => "yoyo", "DeepSeek" => "deepseek", "豆包工作" => "doubao", "千问办公" => "qwen", _ => "" };
        private DisplayInfo? CurrentDisplay => island.ConnectedDisplays.Count == 0 ? null : DisplayPlacement.Resolve(island.ConnectedDisplays, island._settings.PreferredDisplayId);
        private static string FilterId(NotificationTitleRule rule) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rule.AppUserModelId + "\n" + rule.Source + "\n" + rule.Title)));
        private NativeSettingsSnapshot Snapshot()
        {
            var settings = island._settings; var display = CurrentDisplay;
            var values = NativeSettingsBinding.Read(settings);
            values["PositionPreset"] = NativeSettingsBinding.PositionName(display is null ? settings.PositionPreset : island.PositionForDisplay(display).Preset);
            var providers = island.GetProviderInstallations().Select(p => new NativeProvider(p.Key, ProviderName(p.Key), p.IsInstalled, p.ExecutablePath)).ToArray();
            var entries = island.Plugins?.Entries ?? [];
            var plugins = entries.Select(entry => entry.Installed.Manifest.Id).Concat(availablePlugins.Select(p => p.Id)).Distinct().Select(id =>
            {
                var entry = entries.FirstOrDefault(e => e.Installed.Manifest.Id == id);
                var available = availablePlugins.FirstOrDefault(p => p.Id == id);
                var installed = entry?.Installed;
                var compatible = available is not null && Version.Parse(available.MinimumHostVersion) <= Version.Parse(GitHubUpdateService.CurrentVersion);
                var newer = installed is not null && available is not null && Version.Parse(available.Version.Split('-')[0]) > Version.Parse(installed.Manifest.Version.Split('-')[0]);
                var definitions = installed?.Manifest.Settings.Select(def => new NativePluginSetting(def.Key, def.Title, def.Kind,
                    installed.Preference.Values.TryGetValue(def.Key, out var value) ? def.Kind == "boolean" ? value.ValueKind == System.Text.Json.JsonValueKind.True : value.GetDouble() : def.Kind == "boolean" ? def.Default != 0 : def.Default,
                    def.Minimum, def.Maximum, def.Step, def.Unit ?? "")).ToArray() ?? [];
                return new NativePluginCard(id, installed?.Manifest.Name ?? available!.Name, installed?.Manifest.Description ?? available!.Description,
                    installed?.Manifest.Version ?? available!.Version, entry is null ? "尚未安装" : entry.Status + (entry.RecoveryNotice is null ? "" : " · " + entry.RecoveryNotice),
                    installed is not null, installed?.Preference.Enabled == true,
                    installed is not null && (!installed.Manifest.RequiresTargetApplication || entry!.TargetInstalled == true),
                    compatible && available!.DownloadUrl.Length > 0 && island.Plugins is not null,
                    available?.DownloadUrl.Length is not > 0 ? "尚未发布" : !compatible ? "需要更新主程序" : newer ? "更新" : "安装", definitions, IconPng: entry?.NativeIconPng);
            }).ToArray();
            var disabled = new HashSet<string>(StringComparer.Ordinal);
            var constraints = island.Plugins?.Constraints ?? PresentationConstraints.None;
            void Restrict(PresentationConstraints flag, params string[] keys) { if ((constraints & flag) != 0) foreach (var key in keys) disabled.Add(key); }
            Restrict(PresentationConstraints.Appearance, "CornerRadius", "Opacity", "IslandWidth", "ExpandedIslandWidth", "IslandHeight", "ShowShadow", "Topmost");
            Restrict(PresentationConstraints.Position, "PutReplyFirstWhenExpandedUp", "AllowExpandedBeyondScreen");
            Restrict(PresentationConstraints.Typography, "TextSize"); Restrict(PresentationConstraints.Clock, "ReadyClock");
            Restrict(PresentationConstraints.Scrolling, "QuotaScrollSpeed");
            Restrict(PresentationConstraints.Expansion, "EnableHoverExpansion", "HoverDelayMs", "EnableReverseHover", "PutReplyFirstWhenExpandedUp", "AllowExpandedBeyondScreen", "MaxResponseLines");
            Restrict(PresentationConstraints.NotificationTiming, "CompletionDisplaySeconds", "SystemNotificationDisplaySeconds");
            Restrict(PresentationConstraints.FullscreenPolicy, "FullscreenActive");
            return new()
            {
                AppliedSequence = pendingSequences.Count == 0 ? receivedSequence : pendingSequences.Min - 1,
                Version = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? GitHubUpdateService.CurrentVersion,
                Values = values, DisabledFields = disabled.ToArray(), Providers = providers,
                ProviderOrder = providers.Where(p => p.Installed).Select(p => ProviderName(p.Key)).ToArray(), Plugins = plugins,
                PresetsReady = presetsLoaded, Presets = Enumerable.Range(1, 3).Select(slot =>
                {
                    var preset = presets.FirstOrDefault(p => p.Slot == slot);
                    return new NativePresetCard(slot, preset is null ? "方案 " + slot : SettingsPresetStore.DisplayName(preset),
                        !presetsLoaded ? "正在读取…" : preset is null ? "尚未保存" : "保存于 " + preset.SavedAt.LocalDateTime.ToString("MM-dd HH:mm"), preset is not null);
                }).ToArray(),
                NotificationFilters = (settings.IgnoredNotificationTitles ?? []).Select(r => new NativeNotificationFilter(FilterId(r), r.Source, r.Title)).ToArray(),
                DisplayLabel = display is null ? "主屏幕" : display.IsPrimary ? "主屏幕" : "副屏幕",
                DisplayOrientation = display?.IsPortrait == true ? "竖屏" : "横屏", DisplayAspectRatio = display is null ? 16d / 9 : display.Bounds.Width / display.Bounds.Height,
                CanSwitchDisplay = island.ConnectedDisplays.Count > 1, SwitchDisplayText = display?.IsPrimary != false ? "前往副屏" : "返回主屏",
                PositionEnabled = (constraints & PresentationConstraints.Position) == 0, NavigationCollapsed = settings.SettingsNavigationCollapsed,
                PresentationHint = island.ExternalPresentationActive ? "当前由 " + island.Plugins?.PresenterName + " 呈现；标灰项目暂不可调整，普通模式配置已保留。" : "",
                NotificationStatus = island.SystemNotifications.Status,
                RenderingStatus = App.UsesSoftwareRendering ? "当前：软件渲染" : "当前：系统默认（优先硬件加速）",
                RenderingRestartRequired = settings.UseSoftwareRendering != App.UsesSoftwareRendering,
                UpdateStatus = island.UpdateService.Snapshot.Status, CanInstallUpdate = island.UpdateService.Snapshot.UpdateAvailable,
                UpdateBusy = island.UpdateService.Snapshot.IsBusy, PluginBusy = pluginBusy, Notice = notice, IsDarkTheme = !island.IsLightTheme
            };
        }
        private async Task LoadPresetsAsync()
        {
            await presetOperations.WaitAsync();
            try { presets = await Task.Run(SettingsPresetStore.Load); presetsLoaded = true; }
            catch (Exception error) { notice = "读取方案失败：" + error.Message; }
            finally { presetOperations.Release(); Refresh(); }
        }
    }
}
