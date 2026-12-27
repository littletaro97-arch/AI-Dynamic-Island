using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Island.NativeSettings;
using YoyoClawCompanion.Services;

internal static class Program
{
    [STAThread] private static int Main()
    {
        var count = 0;
        void Check(bool condition, string name) { if (!condition) throw new InvalidOperationException(name); count++; Console.WriteLine("PASS " + name); }
        var settings = new IslandSettings(); Check(settings.SettingsInterfaceMode == "classic", "upgrading defaults to the classic interface");
        settings.SettingsInterfaceMode = "unknown"; settings.NormalizeInteraction(); Check(settings.SettingsInterfaceMode == "classic", "unknown interface preferences recover to classic");
        settings.SettingsInterfaceMode = "native"; settings.NormalizeInteraction(); Check(settings.SettingsInterfaceMode == "native", "native preference survives normalization");
        var roundtrip = JsonSerializer.Deserialize<IslandSettings>(JsonSerializer.Serialize(settings))!;
        Check(roundtrip.SettingsInterfaceMode == "native", "interface selection persists through the actual settings JSON contract");
        settings.CodexExecutablePath = "C:\\Example\\Codex.exe"; settings.ProviderOrder = "codex,workbuddy,yoyo,deepseek";
        settings.AdditionalOptions = new() { ["future-feature"] = JsonSerializer.SerializeToElement(new { enabled = true }) };
        var edited = settings.CopyForSettingsEdit();
        Check(NativeSettingsBinding.Apply(edited, "Opacity", 78) && edited.Opacity == .78 && settings.Opacity == .92, "native deltas edit a copy and convert percentage opacity correctly");
        Check(edited.CodexExecutablePath == settings.CodexExecutablePath && edited.AdditionalOptions!["future-feature"].GetProperty("enabled").GetBoolean(), "changing a native slider preserves paths and unknown future options");
        Check(!NativeSettingsBinding.Apply(edited, "CodexExecutablePath", "bad") && !NativeSettingsBinding.Apply(edited, "ApiKey", "bad"), "native visual preference whitelist cannot replace executable paths or arbitrary fields");
        foreach (var key in NativeSettingsBinding.Keys)
        {
            var before = NativeSettingsBinding.Read(edited)[key];
            Check(NativeSettingsBinding.Apply(edited, key, before), key + " roundtrips through its real property mapping");
        }
        var applied = SettingsPresetStore.Apply(new() { Slot = 1, Settings = new() { SettingsInterfaceMode = "classic", UseSoftwareRendering = false } },
            new() { SettingsInterfaceMode = "native", UseSoftwareRendering = true });
        Check(applied.SettingsInterfaceMode == "native" && applied.UseSoftwareRendering, "applying presets preserves interface and process rendering preferences");
        var capture = SettingsPresetStore.CaptureForSave(settings);
        Check(capture.CodexExecutablePath is null && capture.SettingsInterfaceMode == "classic", "exported preset snapshots exclude machine paths and interface preference");
        Check(NativeSettingsBinding.PositionIds.SequenceEqual(new[] { "topLeft", "topCenter", "topRight", "bottomLeft", "bottomCenter", "bottomRight" }), "native position actions use the real display-placement identifiers");

        var hostValues = NativeSettingsBinding.Read(settings);
        var snapshot = new NativeSettingsSnapshot
        {
            Version = "0.9.2-preview.1", Values = hostValues, Providers = [new("codex", "Codex", true, null), new("yoyo", "YOYO", false, null)],
            ProviderOrder = ["Codex"], Presets = [new(1, "已保存方案", "保存于今日", true)],
            DisabledFields = ["CornerRadius"], PositionEnabled = false,
            Plugins = [new("generic-toolbar", "通用顶栏", "真实插件元数据", "1.2.3", "普通模式", true, true, true, false, "",
                [new("gain", "增益", "number", 1.5, 1, 3, .25), new("enabled", "附加选项", "boolean", true)])]
        };
        var values = new SessionValues(); values.LoadHost(snapshot); var state = new PresentationState(); state.LoadProviderOrder(snapshot.ProviderOrder);
        state.Expand("plugin.generic-toolbar", true, 0, false);
        var scene = SceneBuilder.Build(800, 692, values, state);
        Check(scene.Controls.All(c => c.Key is not ("ShowYoyo" or "YoyoCredits" or "YoyoCheckin" or "YoyoLaunch")), "uninstalled applications have no native configuration controls");
        Check(scene.Controls.Single(c => c.Key == "CornerRadius").Enabled == false && scene.Controls.Where(c => c.Id.StartsWith("position.")).All(c => !c.Enabled), "presentation constraints disable both sliders and all position buttons");
        Check(scene.Items.Any(i => i.Text == "通用顶栏") && scene.Items.All(i => !i.Text.Contains("音频可视化")), "production plugin page uses host catalog without experiment-only packages");
        Check(Convert.ToDouble(values.HostValue("plugin.value.generic-toolbar.gain")) == 1.5, "fractional plugin settings retain their actual units");
        Check(scene.Controls.Any(c => c.Key == "plugin.value.generic-toolbar.gain") && scene.Controls.Any(c => c.Key == "plugin.value.generic-toolbar.enabled"), "generic plugin schemas render number and boolean controls");
        values.LoadHost(snapshot with { Values = new Dictionary<string, object>(hostValues) { ["TextSize"] = 12.4273 } });
        Check(Math.Abs(Convert.ToDouble(values.HostValue("TextSize")) - 12.4273) < .01, "native text-size controls preserve fractional font sizes");
        values.LoadHost(snapshot);

        using (var window = new SettingsWindow(values, true, false))
        {
            var requests = new List<NativeSettingsCommand>();
            window.HostRequest = (kind, key, value) => { var sequence = requests.Count + 1; requests.Add(new(sequence, kind, key, value)); return sequence; };
            Check(!Native.IsWindowVisible(window.Handle), "real native host integration window remains hidden");
            window.RevealField("ShowShadow"); var shadow = Find(window.Handle, "阴影");
            Native.Send(shadow, 0xF5, 0, 0);
            Check(requests.Last() is { Kind: "set", Key: "ShowShadow", Value: false }, "actual native checkbox sends a typed host delta");
            NativeSettingsBinding.Apply(settings, requests.Last().Key, requests.Last().Value);
            Check(!settings.ShowShadow, "the real application binding applies the native checkbox delta");
            window.RevealField("Opacity"); var slider = Find(window.Handle, "不透明度"); Native.Send(slider, 0x405, 0, 67);
            Native.Send(window.Handle, Native.HScroll, 0, slider);
            Check(requests.Last() is { Key: "Opacity", Value: 67 }, "real native slider emits its current value");
            window.PostHostState(snapshot); Pump();
            Check(Convert.ToInt32(values["Opacity"]) == 67, "stale asynchronous snapshots cannot overwrite pending edits");
            NativeSettingsBinding.Apply(settings, "Opacity", 67);
            window.PostHostState(snapshot with { AppliedSequence = requests.Last().Sequence, Values = NativeSettingsBinding.Read(settings) }); Pump();
            Check(Convert.ToInt32(values["Opacity"]) == 67 && settings.Opacity == .67, "acknowledged state matches native UI and main settings");
            window.RevealField("SettingsInterface"); var combo = Find(window.Handle, values["SettingsInterface"].ToString()!); Native.Send(combo, 0x14E, 0, 0);
            Native.Send(window.Handle, Native.Command, 1 << 16, combo);
            Check(requests.Last() is { Key: "SettingsInterface", Value: "经典界面" }, "native interface selector can recover to classic");
            Check(!Native.IsWindowVisible(window.Handle) && window.FatalError is null, "host message checks caused no visible window or callback failure");
        }
        Exception? threadFailure = null; var closedCount = 0;
        using (var presenter = new NativeSettingsPresenter(_ => { }) { ShowWindows = false, LoadApplicationIcons = false })
        {
            presenter.Failed += error => threadFailure = error; presenter.Closed += () => Interlocked.Increment(ref closedCount);
            presenter.Open(snapshot); presenter.Open(snapshot);
            Check(SpinWait.SpinUntil(() => presenter.NativeHandle != 0 || threadFailure is not null, 5000) && threadFailure is null, "native presenter owns a separate STA message loop");
            Check(!Native.IsWindowVisible(presenter.NativeHandle), "presenter lifecycle checks never activate or display their window");
            presenter.Close();
            Check(SpinWait.SpinUntil(() => !presenter.IsOpen, 5000), "closing native settings ends its message loop and releases the thread");
            Thread.Sleep(40);
            Check(!presenter.IsOpen && closedCount == 1, "duplicate open during startup does not reopen a user-closed window");
            presenter.Open(snapshot); Check(SpinWait.SpinUntil(() => presenter.NativeHandle != 0, 5000), "native settings can reopen without restarting the island");
            presenter.Close(); presenter.Open(snapshot);
            Check(SpinWait.SpinUntil(() => presenter.NativeHandle != 0 && closedCount >= 2, 5000) && threadFailure is null, "open while closing keeps the latest requested window");
            presenter.Close(); Check(SpinWait.SpinUntil(() => !presenter.IsOpen, 5000), "reopened native settings also release their thread");
        }
        Console.WriteLine($"{count} native/main integration checks passed; no main instance, real settings write or desktop input.");
        return 0;
    }
    private static nint Find(nint root, string caption)
    {
        nint result = 0;
        EnumChildWindows(root, (window, _) => { var text = new StringBuilder(256); Native.GetWindowTextW(window, text, text.Capacity); if (text.ToString() == caption) result = window; return true; }, 0);
        return result != 0 ? result : throw new InvalidOperationException("Missing native control: " + caption);
    }
    private static void Pump() { while (PeekMessageW(out var message, 0, 0, 0, 1)) { if (message.Id != 0x12) Native.DispatchMessageW(ref message); } }
    private delegate bool EnumProcedure(nint window, nint data);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint parent, EnumProcedure procedure, nint data);
    [DllImport("user32.dll")] private static extern bool PeekMessageW(out Native.Message message, nint window, uint first, uint last, uint remove);
}
