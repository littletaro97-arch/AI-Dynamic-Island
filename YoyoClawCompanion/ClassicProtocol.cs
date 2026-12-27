using System.Text.Json;
using Island.PluginContracts;
using YoyoClawCompanion.Plugins;
using YoyoClawCompanion.Services;

namespace YoyoClawCompanion;

// Only the controller owns services, plugin instances and settings.json. No public
// listener or file polling. Both ends run the same build over inherited streams.
internal sealed record ClassicPlugin(PluginManifest Manifest, PluginPreference Preference,
    string Status, string? Recovery, bool? Target, byte[]? Icon);
internal sealed record ClassicDisplay(DisplayInfo Display, DisplayPosition Position);
internal sealed record ClassicUpdate(string Kind, IslandSettings? Settings = null,
    ClassicDisplay[]? Displays = null, ProviderInstallationState[]? Providers = null,
    ClassicPlugin[]? Plugins = null, bool Active = false, string? Presenter = null,
    PresentationConstraints Constraints = default, UpdateSnapshot? Update = null,
    string? Status = null, NotificationTitleRule[]? Filters = null, bool Software = false,
    bool Preview = false, string? TestDirectory = null, string? Reveal = null,
    RenderPlacement? Placement = null,
    int Sequence = 0, bool Success = true, string? Error = null);
internal sealed record ClassicCommand(string Kind, string? Id = null, string? Text = null,
    bool Flag = false, double X = 0, double Y = 0, int Sequence = 0,
    Dictionary<string, JsonElement>? Changes = null, IslandSettings? Preset = null,
    NotificationTitleRule? Rule = null, string[]? Order = null, JsonElement? Value = null,
    PluginCatalogEntry? Catalog = null, string? Version = null, bool Preserve = false);

internal sealed class ClassicEvents : IDisposable
{
    private readonly MainWindow host;
    private readonly Action<string> notify;
    internal ClassicEvents(MainWindow host, Action<string> notify)
    {
        this.host = host;
        this.notify = notify;
        host.PositionChanged += Position;
        host.DisplaysChanged += Displays;
        host.ProviderAvailabilityChanged += Providers;
        host.NotificationFiltersChanged += Filters;
        host.SystemNotifications.StatusChanged += Status;
        host.UpdateService.Changed += Update;
        host.PluginsChanged += Plugins;
        host.PluginPresentationChanged += Presentation;
    }
    private void Position(object? s, EventArgs e) => notify("position");
    private void Displays(object? s, EventArgs e) => notify("displays");
    private void Providers(object? s, EventArgs e) => notify("providers");
    private void Filters(object? s, EventArgs e) => notify("filters");
    private void Status(object? s, EventArgs e) => notify("status");
    private void Update(object? s, EventArgs e) => notify("update");
    private void Plugins(object? s, EventArgs e) => notify("plugins");
    private void Presentation(object? s, EventArgs e) => notify("presentation");
    public void Dispose()
    {
        host.PositionChanged -= Position;
        host.DisplaysChanged -= Displays;
        host.ProviderAvailabilityChanged -= Providers;
        host.NotificationFiltersChanged -= Filters;
        host.SystemNotifications.StatusChanged -= Status;
        host.UpdateService.Changed -= Update;
        host.PluginsChanged -= Plugins;
        host.PluginPresentationChanged -= Presentation;
    }
}

public partial class MainWindow
{
    internal ClassicUpdate ClassicState(string kind, string? reveal = null)
    {
        bool start = kind == "start";
        bool presentation = start || kind == "presentation";
        // Never include the plugin binaries, runtime or WPF objects in the snapshot.
        return new(kind, start ? _settings : null,
            start || kind is "position" or "displays" ? ConnectedDisplays.Select(d => new ClassicDisplay(d, PositionForDisplay(d))).ToArray() : null,
            start || kind == "providers" ? GetProviderInstallations().ToArray() : null,
            start || kind == "plugins" ? Plugins?.Entries.Select(e => new ClassicPlugin(e.Installed.Manifest,
                e.Installed.Preference, e.Status, e.RecoveryNotice, e.TargetInstalled, e.NativeIconPng)).ToArray() : null,
            presentation && ExternalPresentationActive, presentation ? Plugins?.PresenterName : null,
            presentation ? Plugins?.Constraints ?? PresentationConstraints.None : default,
            start || kind == "update" ? UpdateService.Snapshot : null,
            start || kind == "status" ? SystemNotifications.Status : null,
            kind == "filters" ? _settings.IgnoredNotificationTitles ?? [] : null,
            App.UsesSoftwareRendering, App.IsPreviewMode, start ? AppSettings.TestDirectoryOverride : null, reveal,
            kind is "position" or "displays" ? new RenderPlacement(_settings.X, _settings.Y, _settings.PositionPreset,
                _settings.PreferredDisplayId, _settings.PrimaryDisplayPosition, _settings.SecondaryDisplayPositions) : null);
    }

    internal async Task<bool> ExecuteClassicAsync(ClassicCommand c)
    {
        PluginManager Manager() => Plugins ?? throw new InvalidOperationException("插件管理尚未就绪");
        PluginRuntimeEntry Entry() => Manager().Entries.FirstOrDefault(e => e.Installed.Manifest.Id == c.Id
            && e.Installed.Manifest.Version == c.Version) ?? throw new InvalidOperationException("插件已变更，请重新操作");
        switch (c.Kind)
        {
            case "apply":
                var notifications = _settings.EnableSystemNotifications;
                foreach (var (key, value) in c.Changes!)
                {
                    if (key == nameof(IslandSettings.ProviderOrder)) _settings.ProviderOrder = value.GetString()!;
                    else if (NativeSettingsBinding.EditableFields.TryGetValue(key, out var field))
                        field.SetValue(_settings, value.Deserialize(field.PropertyType));
                }
                if (notifications != _settings.EnableSystemNotifications)
                    _ = ConfigureSystemNotificationsAsync(_settings.EnableSystemNotifications);
                ApplySettings(_settings, refreshStatus: c.Flag, preserveMarquee: c.Preserve);
                break;
            case "preset":
                var applied = SettingsPresetStore.Apply(new() { Settings = c.Preset! }, _settings);
                // A preset captured in the editor can predate options added by the host.
                if (_settings.AdditionalOptions is { } options)
                    foreach (var (name, value) in options) (applied.AdditionalOptions ??= new()).TryAdd(name, value);
                ApplyPresetSettings(applied);
                break;
            case "speed": SetQuotaScrollSpeed(c.X); break;
            case "navigation": _settings.SettingsNavigationCollapsed = c.Flag; PersistSettingsAsync(); break;
            case "cards": (_settings.SettingCardOrders ??= new())[c.Id!] = c.Order!; PersistSettingsAsync(); break;
            case "interface": SetSettingsInterfacePreference(c.Text!); break;
            case "checkin": StartYoyoCheckinFromSettings(); break;
            case "rescan": RescanProviderInstallations(); break;
            case "path": return SetProviderExecutablePath(c.Id!, c.Text!);
            case "permission": await ConfigureSystemNotificationsAsync(c.Flag); break;
            case "restore": await RestoreNotificationTitleAsync(c.Rule!); break;
            case "display" or "move" or "nudge":
                if (ConnectedDisplays.FirstOrDefault(d => d.Id == c.Id) is not { } display) return false;
                if (c.Kind == "display") GoToDisplay(display);
                else if (c.Kind == "move") MoveToDisplayPreset(c.Text!, display);
                else NudgeDisplayPosition(display, c.X, c.Y);
                break;
            case "check": await UpdateService.CheckAsync(); break;
            case "download": await UpdateService.DownloadAndInstallAsync(); break;
            case "restart": return await ((App)System.Windows.Application.Current).RestartForRenderingAsync(_settings);
            case "install": await Manager().InstallAsync(c.Text!); break;
            case "catalog":
                // The controller owns the download and its temporary file, even if
                // the window closes before the transfer finishes.
                var item = c.Catalog!;
                var path = await new PluginCatalog(App.IsPreviewMode).DownloadAsync(item);
                try { await Manager().InstallAsync(path, item.Sha256, item.Id, item.Version); }
                finally { System.IO.File.Delete(path); }
                break;
            case "enable": await Manager().EnableAsync(Entry(), c.Flag); break;
            case "uninstall": await Manager().UninstallAsync(Entry()); break;
            case "value": await Manager().ValueAsync(Entry(), c.Text!, c.Value!.Value); break;
            default: throw new InvalidOperationException("未知设置操作");
        }
        return true;
    }
}
