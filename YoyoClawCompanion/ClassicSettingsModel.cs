using System.IO;
using System.Text.Json;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Island.PluginContracts;
using YoyoClawCompanion.Plugins;
using YoyoClawCompanion.Services;

namespace YoyoClawCompanion;

// The editor keeps an optimistic copy. Device, placement and notification
// events must never replace a slider value that the user is currently editing.
internal sealed class ClassicSettingsModel : IDisposable
{
    private readonly MainWindow? local;
    private readonly ClassicEvents? events;
    private readonly RenderLink? link;
    private readonly Dictionary<int, TaskCompletionSource<bool>> pending = [];
    private int sequence;
    private ClassicDisplay[] displays = [];
    private ProviderInstallationState[] providers = [];
    private PluginRuntimeEntry[]? plugins;
    private IslandSettings settings = null!, sent = null!;
    private readonly DispatcherTimer preview = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
    private bool refresh, preserve = true;
    private double? speed;

    internal ClassicSettingsModel(MainWindow host)
    {
        local = host;
        events = new(host, kind => Raise(kind));
    }

    internal ClassicSettingsModel(ClassicUpdate initial, RenderLink link)
    {
        this.link = link;
        settings = initial.Settings!;
        sent = settings.CopyForSettingsEdit();
        Receive(initial);
        preview.Tick += (_, _) => Flush();
    }

    internal bool IsLocal => local != null;
    internal IslandSettings CurrentSettings => local?.CurrentSettings ?? settings;
    internal IReadOnlyList<DisplayInfo> ConnectedDisplays => local?.ConnectedDisplays ?? displays.Select(d => d.Display).ToArray();
    internal DisplayPosition PositionForDisplay(DisplayInfo d) => local?.PositionForDisplay(d)
        ?? displays.FirstOrDefault(row => row.Display.Id == d.Id)?.Position ?? new();
    internal IReadOnlyList<ProviderInstallationState> GetProviderInstallations() => local?.GetProviderInstallations() ?? providers;
    internal ClassicSettingsModel? Plugins => local?.Plugins != null || plugins != null ? this : null;
    internal IReadOnlyList<PluginRuntimeEntry> Entries => local?.Plugins?.Entries ?? plugins ?? [];
    private bool active;
    private string? presenter;
    private PresentationConstraints constraints;
    private UpdateSnapshot update = null!;
    private string status = "";
    internal bool ExternalPresentationActive => local?.ExternalPresentationActive ?? active;
    internal string? PresenterName => local?.Plugins?.PresenterName ?? presenter;
    internal PresentationConstraints Constraints => local?.Plugins?.Constraints ?? constraints;
    internal UpdateSnapshot Update => local?.UpdateService.Snapshot ?? update;
    internal string NotificationStatus => local?.SystemNotifications.Status ?? status;
    internal event EventHandler? PositionChanged, DisplaysChanged, ProviderAvailabilityChanged,
        NotificationFiltersChanged, PluginsChanged, PluginPresentationChanged, UpdateChanged, NotificationStatusChanged;

    private void Raise(string kind)
    {
        var handler = kind switch
        {
            "position" => PositionChanged,
            "displays" => DisplaysChanged,
            "providers" => ProviderAvailabilityChanged,
            "filters" => NotificationFiltersChanged,
            "status" => NotificationStatusChanged,
            "update" => UpdateChanged,
            "plugins" => PluginsChanged,
            "presentation" => PluginPresentationChanged,
            _ => null
        };
        handler?.Invoke(this, EventArgs.Empty);
    }

    internal void Receive(ClassicUpdate state)
    {
        if (state.Kind == "result")
        {
            if (pending.Remove(state.Sequence, out var reply))
            {
                if (state.Error != null) reply.TrySetException(new InvalidOperationException(state.Error));
                else reply.TrySetResult(state.Success);
            }
            return;
        }
        if (state.Displays != null) displays = state.Displays;
        if (state.Placement is { } placement)
        {
            settings.X = placement.X;
            settings.Y = placement.Y;
            settings.PositionPreset = placement.Preset;
            settings.PreferredDisplayId = placement.Preferred;
            settings.PrimaryDisplayPosition = placement.Primary;
            settings.SecondaryDisplayPositions = placement.Secondary;
        }
        if (state.Providers != null)
        {
            providers = state.Providers;
            foreach (var p in providers)
                switch (p.Key)
                {
                    case "yoyo": settings.YoyoExecutablePath = p.ExecutablePath; break;
                    case "codex": settings.CodexExecutablePath = p.ExecutablePath; break;
                    case "workbuddy": settings.WorkBuddyExecutablePath = p.ExecutablePath; break;
                    case "deepseek": settings.DeepSeekExecutablePath = p.ExecutablePath; break;
                    case "doubao": settings.DoubaoExecutablePath = p.ExecutablePath; break;
                    case "qwen": settings.QwenExecutablePath = p.ExecutablePath; break;
                }
        }
        if (state.Filters != null) settings.IgnoredNotificationTitles = state.Filters;
        if (state.Update != null) update = state.Update;
        if (state.Status != null) status = state.Status;
        if (state.Kind is "start" or "presentation")
            (active, presenter, constraints) = (state.Active, state.Presenter, state.Constraints);
        if (state.Plugins != null) plugins = state.Plugins.Select(ToEntry).ToArray();
        Raise(state.Kind);
    }

    private PluginRuntimeEntry ToEntry(ClassicPlugin data)
    {
        // Preserve identity for pending slider edits and avoid re-decoding unchanged icons.
        var installed = new InstalledPlugin(data.Manifest, "", data.Preference);
        var entry = plugins?.FirstOrDefault(e => e.Installed.Manifest.Id == data.Manifest.Id &&
            e.Installed.Manifest.Version == data.Manifest.Version) ?? new PluginRuntimeEntry(installed);
        entry.Installed = installed;
        entry.Status = data.Status;
        entry.TargetInstalled = data.Target;
        entry.RecoveryNotice = data.Recovery;
        if (data.Icon == null) { entry.Icon = null; entry.NativeIconPng = null; }
        else if (!data.Icon.AsSpan().SequenceEqual(entry.NativeIconPng))
        {
            using var stream = new MemoryStream(data.Icon);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.DecodePixelWidth = 64;
            image.EndInit();
            image.Freeze();
            entry.Icon = image;
            entry.NativeIconPng = data.Icon;
        }
        return entry;
    }

    internal void ApplySettings(IslandSettings current, bool refreshStatus = false, bool preserveMarquee = false)
    {
        if (local != null) { local.ApplySettings(current, refreshStatus: refreshStatus, preserveMarquee: preserveMarquee); return; }
        refresh |= refreshStatus;
        preserve &= preserveMarquee;
        if (!preview.IsEnabled) preview.Start();
    }

    internal void Flush()
    {
        if (!preview.IsEnabled) return;
        preview.Stop();
        if (speed is double s)
        {
            Send(new("speed", X: s));
            sent.QuotaScrollSpeed = s;
            speed = null;
        }
        Dictionary<string, JsonElement> changes = [];
        foreach (var (key, field) in NativeSettingsBinding.EditableFields)
        {
            var value = field.GetValue(settings);
            if (!Equals(value, field.GetValue(sent))) changes[key] = JsonSerializer.SerializeToElement(value);
        }
        if (settings.ProviderOrder != sent.ProviderOrder)
            changes[nameof(IslandSettings.ProviderOrder)] = JsonSerializer.SerializeToElement(settings.ProviderOrder);
        if (changes.Count != 0) Send(new("apply", Changes: changes, Flag: refresh, Preserve: preserve));
        sent = settings.CopyForSettingsEdit();
        refresh = false;
        preserve = true;
    }

    private void Send(ClassicCommand command)
    {
        if (local != null) _ = local.ExecuteClassicAsync(command);
        else if (!link!.Send(command)) throw new IOException("设置连接已断开");
    }

    private void Post(ClassicCommand c) { Flush(); Send(c); }
    private Task<bool> Request(ClassicCommand c)
    {
        Flush();
        if (local != null) return local.ExecuteClassicAsync(c);
        var reply = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[++sequence] = reply;
        Send(c with { Sequence = sequence });
        return reply.Task;
    }

    internal void ApplyPresetSettings(IslandSettings value)
    {
        Flush();
        if (local != null) { local.ApplyPresetSettings(value); return; }
        settings = value;
        sent = value.CopyForSettingsEdit();
        Send(new("preset", Preset: value.CopyForSettingsEdit()));
    }
    internal void SetQuotaScrollSpeed(double value)
    {
        if (local != null) { local.SetQuotaScrollSpeed(value); return; }
        settings.QuotaScrollSpeed = value;
        speed = value;
        if (!preview.IsEnabled) preview.Start();
    }
    internal void SetSettingsInterfacePreference(string mode)
    {
        Post(new("interface", Text: mode));
        if (local == null) sent.SettingsInterfaceMode = settings.SettingsInterfaceMode = mode;
    }
    internal void SaveNavigation() => Post(new("navigation", Flag: CurrentSettings.SettingsNavigationCollapsed));
    internal void SaveOrder(string panel) => Post(new("cards", panel, Order: CurrentSettings.SettingCardOrders[panel]));
    internal void GoToDisplay(DisplayInfo d) => Post(new("display", d.Id));
    internal void MoveToDisplayPreset(string preset, DisplayInfo d) => Post(new("move", d.Id, preset));
    internal void NudgeDisplayPosition(DisplayInfo d, double x, double y) => Post(new("nudge", d.Id, X: x, Y: y));
    internal void StartYoyoCheckinFromSettings() => Post(new("checkin"));
    internal void RescanProviderInstallations() => Post(new("rescan"));
    internal Task<bool> SetProviderExecutablePathAsync(string key, string path) => Request(new("path", key, path));
    internal Task RestoreNotificationTitleAsync(NotificationTitleRule rule) => Request(new("restore", Rule: rule));
    internal Task ConfigureSystemNotificationsAsync(bool requestAccess) => Request(new("permission", Flag: requestAccess));
    internal Task CheckAsync() => Request(new("check"));
    internal Task DownloadAndInstallAsync() => Request(new("download"));
    internal Task<bool> RestartAsync() => Request(new("restart"));
    internal Task InstallAsync(string path) => Request(new("install", Text: path));
    internal Task InstallAsync(PluginCatalogEntry item) => Request(new("catalog", Catalog: item));
    internal Task EnableAsync(PluginRuntimeEntry entry, bool enabled)
        => Request(new("enable", entry.Installed.Manifest.Id, Flag: enabled, Version: entry.Installed.Manifest.Version));
    internal Task UninstallAsync(PluginRuntimeEntry entry)
        => Request(new("uninstall", entry.Installed.Manifest.Id, Version: entry.Installed.Manifest.Version));
    internal Task ValueAsync(PluginRuntimeEntry entry, string key, JsonElement value)
        => Request(new("value", entry.Installed.Manifest.Id, key, Value: value, Version: entry.Installed.Manifest.Version));
    public void Dispose()
    {
        events?.Dispose();
        preview.Stop();
        foreach (var reply in pending.Values) reply.TrySetResult(false);
        pending.Clear();
    }
}
