namespace Island.NativeSettings;

internal sealed partial class SettingsWindow
{
    private const uint HostStateMessage = 0x8025;
    private readonly object hostGate = new();
    private NativeSettingsSnapshot? pendingHost;
    private string? pendingReveal;
    private bool pendingActivate;
    private long sentSequence;
    internal Func<string, string, object?, long>? HostRequest;
    internal void PostHostState(NativeSettingsSnapshot snapshot, string? reveal = null, bool activate = false)
    {
        lock (hostGate)
        {
            if (disposed) return;
            pendingHost = snapshot; pendingReveal ??= reveal; pendingActivate |= activate;
            Native.PostMessageW(root, HostStateMessage, 0, 0);
        }
    }
    private void ReceiveHostState()
    {
        NativeSettingsSnapshot? snapshot; string? reveal; bool activate;
        lock (hostGate)
        { snapshot = pendingHost; pendingHost = null; reveal = pendingReveal; pendingReveal = null; activate = pendingActivate; pendingActivate = false; }
        if (snapshot is null) return;
        values.LoadHost(snapshot, snapshot.AppliedSequence < sentSequence);
        if (hostIconsEnabled && IconSourcesChanged(snapshot)) BeginIconLoad();
        if (snapshot.AppliedSequence >= sentSequence) presentation.LoadProviderOrder(snapshot.ProviderOrder);
        presentation.Notice = snapshot.Notice.Length == 0 ? null : snapshot.Notice;
        Reflow();
        foreach (var item in scene.Controls)
            if (slots.TryGetValue(item.Id, out var slot) && item.Kind is VisualKind.Toggle or VisualKind.BareToggle or VisualKind.Slider or VisualKind.Choice or VisualKind.Edit)
                ApplyValue(slot);
        ApplyTitleTheme();
        if (reveal is not null) RevealField(reveal);
        if (activate) { Native.ShowWindow(root, 9); Native.SetForegroundWindow(root); }
        Invalidate();
    }
    private void RequestHost(string kind, string key = "", object? value = null)
    { if (values.Host is not null && HostRequest is not null) sentSequence = HostRequest(kind, key, value); }
    private bool IconSourcesChanged(NativeSettingsSnapshot snapshot) =>
        iconProviderPaths != string.Join('|', snapshot.Providers.Select(p => p.ExecutablePath)) ||
        snapshot.Plugins.Count != pluginIconSources.Count || snapshot.Plugins.Any(p => !pluginIconSources.TryGetValue(p.Id, out var bytes) || !ReferenceEquals(bytes, p.IconPng));
    private void RememberIconSources(NativeSettingsSnapshot snapshot)
    {
        iconProviderPaths = string.Join('|', snapshot.Providers.Select(p => p.ExecutablePath));
        pluginIconSources = snapshot.Plugins.ToDictionary(p => p.Id, p => p.IconPng);
    }
    private bool HostAction(string id)
    {
        if (values.Host is null || id == "nav.collapse" || id.StartsWith("plugin.expand.") || id.StartsWith("plugin.chevron.")) return false;
        if (id == "notification.filters") { presentation.Expand("panel.filters", !presentation.IsOpen("panel.filters"), Now, MotionEnabled); Reflow(true); return true; }
        if (id.StartsWith("provider.") && !id.StartsWith("provider.path.")) return true;
        if (id.StartsWith("up.") || id.StartsWith("down."))
        {
            presentation.MoveProvider(id[(id.IndexOf('.') + 1)..], id.StartsWith("up.") ? -1 : 1);
            RequestHost("order", value: presentation.ProviderOrder.ToArray()); Reflow(true); return true;
        }
        RequestHost("action", id); return true;
    }
}
