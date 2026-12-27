using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using YoyoClawCompanion;
using YoyoClawCompanion.Services;

partial class Program
{
    // Opt-in desktop experiment. Never sends input, activates another window,
    // runs product OnStartup/OnLoaded, starts plugins, or saves user settings.
    static void MemoryLifecycle(string output, string[] args)
    {
        var shadow = !args.Contains("--no-shadow");
        var software = args.Contains("--software");
        var adaptive = args.Contains("--adaptive-renderer");
        var mainSoftware = adaptive || args.Contains("--main-software");
        var diagnosticGc = args.Contains("--diagnostic-gc");
        var cycles = Math.Clamp(int.Parse(args.FirstOrDefault(arg => arg.StartsWith("--cycles="))?.Split('=')[1] ?? "10"), 1, 120);
        if (software || adaptive) RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        var userRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "YoyoClawCompanion");
        var paths = new[] { "settings.json", "presets.json" }.Select(name => Path.Combine(userRoot, name)).ToArray();
        string? Digest(string path) => File.Exists(path) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) : null;
        var before = paths.Select(Digest).ToArray();
        var samples = new List<object>();
        using var process = Process.GetCurrentProcess();
        var elapsed = Stopwatch.StartNew();
        void Snapshot(string stage)
        {
            var regions = NativeMemoryProbe.Capture(process);
            process.Refresh(); var gc = GC.GetGCMemoryInfo();
            samples.Add(new { stage, privateMiB = process.PrivateMemorySize64 / 1048576d,
                elapsedSeconds = elapsed.Elapsed.TotalSeconds, cpuSeconds = process.TotalProcessorTime.TotalSeconds,
                workingSetMiB = process.WorkingSet64 / 1048576d, heapMiB = GC.GetTotalMemory(false) / 1048576d,
                gcCommittedMiB = gc.TotalCommittedBytes / 1048576d, allocatedBytes = GC.GetTotalAllocatedBytes(),
                handles = process.HandleCount, gdiObjects = GetGuiResources(process.Handle, 0),
                userObjects = GetGuiResources(process.Handle, 1), regions });
            Console.WriteLine("SAMPLE " + stage);
        }
        Snapshot("runtime");
        var app = new DiagnosticApp { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        typeof(App).GetMethod("InitializeComponent", Flags)?.Invoke(app, null);
        Snapshot("application");
        MainWindow? main = null;
        SettingsWindow? settingsWindow = null;
        try
        {
            main = new MainWindow { ShowActivated = false, ShowInTaskbar = false, Topmost = false, IsHitTestVisible = false };
            main.Loaded -= (RoutedEventHandler)Delegate.CreateDelegate(typeof(RoutedEventHandler), main,
                typeof(MainWindow).GetMethod("OnLoaded", Flags | BindingFlags.DeclaredOnly)!);
            if (mainSoftware) main.SourceInitialized += (_, _) =>
                System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(main).Handle)!.CompositionTarget.RenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            Set(main, "_refreshing", true);
            var settings = new IslandSettings { Topmost = false, ShowTrayIcon = false, StartWithWindows = false,
                AutoCheckForUpdates = false, EnableFullscreenActiveOnly = false, EnableUnchangedAutoHide = false,
                EnableReverseHover = false, EnableHoverExpansion = false, EnableSystemNotifications = false,
                EnableYoyoAutoCheckin = false, ShowShadow = shadow, IslandWidth = 450, TextSize = 11.2 };
            Call(main, "ApplySettings", settings, false, false, false);
            main.Left = 32; main.Top = 72;
            Snapshot("constructed");
            main.Show(); Pump(1600);
            var dpi = VisualTreeHelper.GetDpi(main).PixelsPerInchX;
            var layer = (FrameworkElement)main.FindName("IslandShadowLayer");
            var island = (Border)main.FindName("Island");
            var initialCenter = main.Left + main.Width / 2;
            var visibleCache = layer.CacheMode is not null;
            Snapshot("visible-stable");
            var completedCycles = 0;
            for (var i = 0; i < cycles; i++)
            {
                Call(main, "ExpandIsland", true); Pump(300);
                Call(main, "CollapseIsland", true); Pump(300);
                completedCycles++;
                if (completedCycles == 10 || completedCycles % 20 == 0 || completedCycles == cycles)
                {
                    Snapshot(completedCycles == 10 ? "ten-expand-collapse-cycles" : "expand-collapse-" + completedCycles);
                    if (process.PrivateMemorySize64 > 768L * 1048576) break;
                }
            }
            var centerDrift = Math.Abs(main.Left + main.Width / 2 - initialCenter);
            Assert(centerDrift < .1, "memory experiment preserves collapsed center after ten cycles");
            if (diagnosticGc)
            {
                // Independent diagnostic control only. Never part of product policy.
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
                GC.WaitForPendingFinalizers();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
                Pump(500); Snapshot("after-diagnostic-full-gc");
            }

            if (adaptive) RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.Default;
            settingsWindow = new SettingsWindow(main) { ShowActivated = false, ShowInTaskbar = false,
                Topmost = false, IsHitTestVisible = false };
            Set(settingsWindow, "_loading", true); settingsWindow.Show(); Pump(800);
            Set(settingsWindow, "_loading", true);
            Snapshot("settings-open");
            var scroll = (ScrollViewer)settingsWindow.FindName("SettingsScroll");
            for (var i = 0; i < 20; i++) { scroll.ScrollToVerticalOffset(scroll.ScrollableHeight * i / 19); Pump(70); }
            Pump(350); Snapshot("settings-scrolled-idle");
            settingsWindow.Close(); settingsWindow = null; Pump(900);
            Snapshot("settings-closed");
            if (adaptive)
            {
                RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
                Pump(900); Snapshot("settings-closed-software-process");
            }

            Call(main, "HideIslandForFocusMode", true); Pump(350);
            var hiddenCache = layer.CacheMode is not null;
            Snapshot("island-hidden-plugin-handoff-equivalent");
            Call(main, "ShowIslandForFocusMode", true); Pump(350);
            var restoredCache = layer.CacheMode is not null;
            Assert(island.IsVisible, "island restores after presentation release");
            main.Hide(); Pump(500);
            var windowHiddenCache = layer.CacheMode is not null;
            Snapshot("window-hidden");
            main.Show(); Pump(600);
            Snapshot("window-restored");
            main.Close(); main = null; Pump(700);
            Snapshot("windows-closed");
            Assert(paths.Select(Digest).SequenceEqual(before), "memory experiment preserves user settings and presets");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            File.WriteAllText(output, JsonSerializer.Serialize(new { shadow, software, adaptive, mainSoftware, completedCycles, runtime = Environment.Version.ToString(),
                configuration = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration,
                product = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
                dpi, renderTier = RenderCapability.Tier >> 16, forcedGc = diagnosticGc, globalInput = false,
                pluginsStarted = false, centerDrift, visibleCache, hiddenCache, restoredCache, windowHiddenCache, samples },
                new JsonSerializerOptions { WriteIndented = true }));
        }
        finally { settingsWindow?.Close(); main?.Close(); app.Shutdown(); }
    }
    [DllImport("user32.dll")] private static extern uint GetGuiResources(nint process, uint flags);
}
