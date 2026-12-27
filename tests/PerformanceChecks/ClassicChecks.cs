using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using YoyoClawCompanion;
using YoyoClawCompanion.Services;
using YoyoClawCompanion.Plugins;

partial class Program
{
    static void ClassicWorker(string[] args)
    {
        var app = new DiagnosticApp { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        typeof(App).GetMethod("InitializeComponent", Flags)?.Invoke(app, null);
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        if (args[0] == "--island-renderer")
        {
            app.Dispatcher.BeginInvoke(async () => await MainWindow.RunRendererAsync(app, int.Parse(args[1])));
            app.Run();
            return;
        }
        app.Dispatcher.BeginInvoke(async () => await app.RunClassicAsync(int.Parse(args[1]), async window =>
        {
            var target = int.Parse(Environment.GetEnvironmentVariable("CLASSIC_TEST_WIDTH")!);
            var slider = (Slider)window.FindName("WidthSlider");
            if (target == 0) return;
            if (target == -1)
            {
                await Task.Delay(250);
                for (int i = 0; i <= 120; i++) slider.Value = 190 + i;
                var slot = new Button { Tag = "1" };
                Call(window, "SavePreset_Click", slot, new RoutedEventArgs());
                while (slider.IsEnabled) await Task.Delay(20);
                ((Slider)window.FindName("QuotaScrollSpeedSlider")).Value = 44;
                while (!slider.IsEnabled) await Task.Delay(20);
                Call(window, "ApplyPreset_Click", slot, new RoutedEventArgs());
                Call(window, "NavigationToggle_Click", slot, new RoutedEventArgs());
                ((ComboBox)window.FindName("SettingsInterfaceCombo")).SelectedIndex = 1;
                var model = (ClassicSettingsModel)typeof(SettingsWindow).GetField("_island", Flags)!.GetValue(window)!;
                var entry = model.Entries.Single();
                var values = (Dictionary<(PluginRuntimeEntry, string), JsonElement>)typeof(SettingsWindow)
                    .GetField("_pendingPluginValues", Flags)!.GetValue(window)!;
                values[(entry, "a")] = JsonSerializer.SerializeToElement(9);
                values[(entry, "b")] = JsonSerializer.SerializeToElement(10);
                ((ComboBox)window.FindName("MaxResponseLinesCombo")).SelectedIndex = 5;
                slider.Value = 289;
                window.Close();
                return;
            }
            await Task.Delay(1300);
            slider.Value = target;
            await Task.Delay(300);
            window.Close();
        }));
        app.Run();
    }

    static void ClassicStress(MainWindow main, PluginManager manager, PluginSession session, Action<Func<bool>, string> until)
    {
        var fixture = new PluginRuntimeEntry(new(new()
        {
            Id = "test",
            Name = "Fixture",
            Version = "1.0.0",
            Settings = [new("a", "A", "number", 8, 3, 30), new("b", "B", "number", 8, 3, 30)]
        }, "", new() { Version = "1.0.0" }));
        ((List<PluginRuntimeEntry>)manager.Entries).Add(fixture);
        main.EnableRenderer(Environment.ProcessPath!, offscreen: true);
        Set(manager, "presenter", null);
        Call(main, "EnsureRenderer");
        until(() => main.Renderer?.Ready == true, "ordinary island ready");
        main.OpenSettingsInterface("classic");
        until(() => main.Classic?.Ready == true, "classic ready alongside island");
        int pid = main.Classic!.Id!.Value;
        main.OpenHomeFromExternalRequest();
        main.OpenSettingsInterface("classic");
        until(() => main.CurrentSettings.IslandWidth == 310, "rapid slider edits reached host");
        var renderer = main.Renderer!;
        Pump(80);
        renderer.Send(new("probe-width"));
        until(() => renderer.LastProbe == "310", "actual visible island width updated before settings close");
        Assert(main.Classic?.Id == pid, "repeated activation kept same process");
        main.CurrentSettings.IgnoredNotificationTitles = [new("fixture", "source", "title")];
        main.CurrentSettings.SuppressedOfflineProviders = ["qwen"];
        main.CurrentSettings.AdditionalOptions = new() { ["FutureOption"] = JsonSerializer.SerializeToElement(5) };
        Set(manager, "presenter", session);
        Property(manager, "Constraints", Island.PluginContracts.PresentationConstraints.Appearance);
        main.OnPresentationChanged(manager, EventArgs.Empty);
        until(() => main.Renderer == null && main.CurrentSettings.QuotaScrollSpeed == 44, "takeover and live constraint reached editor");
        Property(manager, "Constraints", Island.PluginContracts.PresentationConstraints.None);
        Set(manager, "presenter", null);
        main.OnPresentationChanged(manager, EventArgs.Empty);
        until(() => main.Renderer?.Ready == true, "ordinary restored while editor remained open");
        until(() => main.Classic == null, "settings flushed and retired");
        Assert(main.CurrentSettings.IslandWidth == 289 && main.CurrentSettings.MaxResponseLines == 6, "last frame applied on immediate close");
        Assert(main.CurrentSettings.SettingsNavigationCollapsed && main.CurrentSettings.SettingsInterfaceMode == "native",
            "navigation state and interface preference saved");
        Assert(main.CurrentSettings.IgnoredNotificationTitles.Length == 1 && main.CurrentSettings.SuppressedOfflineProviders.SequenceEqual(["qwen"])
            && main.CurrentSettings.AdditionalOptions?["FutureOption"].GetInt32() == 5, "host changes survived edits and preset");
        Assert(fixture.Installed.Preference.Values["a"].GetInt32() == 9 && fixture.Installed.Preference.Values["b"].GetInt32() == 10,
            "both pending plugin edits committed");
        Assert(SettingsPresetStore.Load().Any(s => s.Settings.IslandWidth == 310), "preset saved in isolated directory");
        Pump(80);
        var restored = main.Renderer!;
        restored.Send(new("probe-width"));
        until(() => restored.LastProbe == "289", "restored island reflects final edit");
        Set(manager, "presenter", session);
        main.OnPresentationChanged(manager, EventArgs.Empty);
        until(() => main.Renderer == null, "renderer retired");
        Environment.SetEnvironmentVariable("CLASSIC_TEST_WIDTH", "0");
        main.OpenSettingsInterface("classic");
        until(() => main.Classic?.Ready == true, "editor can reopen");
        using var child = Process.GetProcessById(main.Classic!.Id!.Value);
        child.Kill();
        until(() => main.Classic == null && !main.ViewCreated, "unexpected editor exit isolated");
        main.OpenSettingsInterface("classic");
        until(() => main.Classic?.Ready == true, "recovered after worker crash");
        var old = main.Classic;
        main.Classic!.Close();
        main.OpenSettingsInterface("classic");
        until(() => main.Classic != old && main.Classic?.Ready == true, "reopen while closing");
        main.Classic!.Close();
        until(() => main.Classic == null, "all settings sessions ended");
    }

    static void ClassicChecks(string[] args)
    {
        var app = new DiagnosticApp { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        typeof(App).GetMethod("InitializeComponent", Flags)?.Invoke(app, null);
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        var folder = Directory.CreateDirectory(Path.GetFullPath(args[2])).FullName;
        AppSettings.TestDirectoryOverride = folder;
        var main = new MainWindow(new IslandSettings
        {
            ShowTrayIcon = false,
            Topmost = false,
            AutoCheckForUpdates = false,
            EnableSystemNotifications = false
        }, true);
        Set(main, "_refreshing", true);
        var manager = new PluginManager(main.Dispatcher, folder, "unused", "0.9.2", () => "{}", (_, _) => Task.CompletedTask);
        var session = new PluginSession(main.Dispatcher, new(new() { Id = "magic-community" }, "", new()), (_, _) => Task.CompletedTask, (_, _) => { });
        Set(main, "_plugins", manager);
        Set(manager, "presenter", session);
        using var host = Process.GetCurrentProcess();
        var samples = new List<object>();
        var clock = Stopwatch.StartNew();
        double mb = 1048576d;
        void Sample(string stage, int? id = null)
        {
            using var child = id is int pid ? Process.GetProcessById(pid) : null;
            host.Refresh();
            var row = new
            {
                stage,
                ms = clock.ElapsedMilliseconds,
                priv = host.PrivateMemorySize64 / mb,
                ws = host.WorkingSet64 / mb,
                worker = (child?.PrivateMemorySize64 ?? 0) / mb,
                workerWs = (child?.WorkingSet64 ?? 0) / mb,
                cpu = host.TotalProcessorTime.TotalMilliseconds,
                workerCpu = child?.TotalProcessorTime.TotalMilliseconds,
                handles = host.HandleCount,
                pen = (child ?? host).Modules.Cast<ProcessModule>().Any(m => m.ModuleName.Contains("PenIMC", StringComparison.OrdinalIgnoreCase))
            };
            samples.Add(row);
            Console.WriteLine(JsonSerializer.Serialize(row));
        }
        void Until(Func<bool> test, string label)
        {
            long start = clock.ElapsedMilliseconds;
            while (!test() && clock.ElapsedMilliseconds - start < 10000) Pump(10);
            Assert(test(), label);
        }
        if (args[1] == "stress")
        {
            Environment.SetEnvironmentVariable("CLASSIC_TEST_WIDTH", "-1");
            ClassicStress(main, manager, session, Until);
            app.Shutdown();
            return;
        }
        if (args[1] != "legacy") Set(main, "_rendererExe", args.Length > 4 && args[4].Length != 0 ? Path.GetFullPath(args[4]) : Environment.ProcessPath!);
        Pump(1200);
        Sample("before");
        for (int i = 0; i < int.Parse(args[3]); i++)
        {
            var start = clock.ElapsedMilliseconds;
            if (args[1] == "legacy")
            {
                var window = new SettingsWindow(main)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                    Topmost = false,
                    Left = -24000,
                    Top = -18000
                };
                Set(window, "_pluginCatalogRequested", true);
                window.Show();
                Pump(1300);
                Sample("open");
                ((Slider)window.FindName("WidthSlider")).Value = 250 + i;
                Pump(300);
                Assert(main.CurrentSettings.IslandWidth == 250 + i, "preview");
                window.Close();
            }
            else
            {
                Environment.SetEnvironmentVariable("CLASSIC_TEST_WIDTH", (250 + i).ToString());
                main.OpenSettingsInterface("classic");
                Until(() => main.Classic?.Ready == true, "ready");
                int pid = main.Classic!.Id!.Value;
                using var child = Process.GetProcessById(pid);
                _ = child.SafeHandle;
                Console.WriteLine("open-ms=" + (clock.ElapsedMilliseconds - start));
                Pump(1200);
                Sample("open", pid);
                if (args[1] == "packaged") main.Classic.Close();
                else Until(() => main.CurrentSettings.IslandWidth == 250 + i && !child.HasExited, "live preview");
                Until(() => main.Classic == null && child.HasExited, "process released");
                Assert(child.ExitCode == 0, "clean exit");
                if (args[1] == "remote") Until(() => AppSettings.Load().IslandWidth == 250 + i, "saved to isolated settings");
                Console.WriteLine("settings-cpu-ms=" + child.TotalProcessorTime.TotalMilliseconds);
            }
            Pump(1100);
            Sample("closed");
            Assert(!main.ViewCreated && new WindowInteropHelper(main).Handle == IntPtr.Zero, "main stays headless");
        }
        Pump(5000);
        Sample("idle");
        File.WriteAllText(Path.Combine(folder, "results.json"), JsonSerializer.Serialize(samples));
        app.Shutdown();
    }
}
