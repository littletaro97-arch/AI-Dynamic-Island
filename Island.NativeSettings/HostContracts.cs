namespace Island.NativeSettings;

// Plain snapshots and commands keep the Win32 UI independent of WPF, collectors,
// persistence, plugin workers and network services. The application owns effects.
public sealed record NativePluginSetting(string Key, string Title, string Kind, object Value,
    double Minimum = 0, double Maximum = 100, double Step = 1, string Unit = "");
public sealed record NativePluginCard(string Id, string Name, string Description, string Version, string Status,
    bool Installed, bool Enabled, bool ParametersVisible, bool CanInstall, string InstallText,
    IReadOnlyList<NativePluginSetting> Settings, string Icon = "grid", byte[]? IconPng = null);
public sealed record NativePresetCard(int Slot, string Name, string Summary, bool Saved);
public sealed record NativeProvider(string Key, string Name, bool Installed, string? ExecutablePath);
public sealed record NativeNotificationFilter(string Id, string Source, string Title);
public sealed record NativeSettingsSnapshot
{
    public long AppliedSequence { get; init; }
    public string Version { get; init; } = "";
    public IReadOnlyDictionary<string, object> Values { get; init; } = new Dictionary<string, object>();
    public IReadOnlyList<string> DisabledFields { get; init; } = [];
    public IReadOnlyList<NativeProvider> Providers { get; init; } = [];
    public IReadOnlyList<string> ProviderOrder { get; init; } = [];
    public IReadOnlyList<NativePluginCard> Plugins { get; init; } = [];
    public IReadOnlyList<NativePresetCard> Presets { get; init; } = [];
    public bool PresetsReady { get; init; } = true;
    public IReadOnlyList<NativeNotificationFilter> NotificationFilters { get; init; } = [];
    public string DisplayLabel { get; init; } = "主屏幕";
    public string DisplayOrientation { get; init; } = "横屏";
    public double DisplayAspectRatio { get; init; } = 16d / 9;
    public bool CanSwitchDisplay { get; init; }
    public string SwitchDisplayText { get; init; } = "前往副屏";
    public bool PositionEnabled { get; init; } = true;
    public bool NavigationCollapsed { get; init; }
    public string PresentationHint { get; init; } = "";
    public string NotificationStatus { get; init; } = "";
    public string RenderingStatus { get; init; } = "";
    public bool RenderingRestartRequired { get; init; }
    public string UpdateStatus { get; init; } = "";
    public bool CanInstallUpdate { get; init; }
    public bool UpdateBusy { get; init; }
    public bool PluginBusy { get; init; }
    public string Notice { get; init; } = "";
    public bool IsDarkTheme { get; init; }
}
public sealed record NativeSettingsCommand(long Sequence, string Kind, string Key = "", object? Value = null);
