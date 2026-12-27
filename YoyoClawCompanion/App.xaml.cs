using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using YoyoClawCompanion.Services;
using Application = System.Windows.Application;

namespace YoyoClawCompanion;

public partial class App : Application
{
    private const string MutexName = @"Local\YoyoClawCompanion.SingleInstance";
    private const string ShowSettingsEventName = @"Local\YoyoClawCompanion.ShowSettings";
    internal const string ProviderStatusChangedEventName = @"Local\YoyoClawCompanion.ProviderStatusChanged";
    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showSettingsEvent;
    private RegisteredWaitHandle? _showSettingsRegistration;
    private EventWaitHandle? _providerStatusChangedEvent;
    private RegisteredWaitHandle? _providerStatusChangedRegistration;
    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private System.Drawing.Icon? _trayDrawingIcon;
    private static readonly object CrashLogLock = new();
    internal static bool IsPreviewMode { get; private set; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        RegisterGlobalExceptionLogging();
        if (e.Args.Length == 2 && e.Args[0] == "--classic-settings" && int.TryParse(e.Args[1],out var controller))
        {
            await RunClassicAsync(controller);
            return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--island-renderer" && int.TryParse(e.Args[1], out var owner))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            await YoyoClawCompanion.MainWindow.RunRendererAsync(this, owner);
            return;
        }
        if (e.Args.Length > 0 && e.Args[0] == "--plugin-action")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            if (e.Args.Length == 4) _ = ForwardPluginAction(e.Args[1], e.Args[2], e.Args[3]); else Shutdown(1); return;
        }
        if(e.Args.Length==4&&e.Args[0]=="--plugin-worker"&&int.TryParse(e.Args[3],out var parentPid)){
            ShutdownMode=ShutdownMode.OnExplicitShutdown;
            _ = new Plugins.PluginWorker(Dispatcher,e.Args[1],e.Args[2],parentPid).RunAsync();return;
        }
        IsPreviewMode = e.Args.Contains("--preview", StringComparer.OrdinalIgnoreCase);
        if (ApplicationRestart.ReadParent(e.Args) is { } parent)
        {
            try { await ApplicationRestart.WaitForParentAsync(parent, TimeSpan.FromSeconds(20)); }
            catch (TimeoutException)
            {
                System.Windows.MessageBox.Show("旧程序仍在退出中，请稍后重新打开灵动岛。", "未能重启");
                Shutdown(1); return;
            }
        }
        if (GitHubUpdateService.TryApplyUpdate(e.Args))
        {
            Shutdown();
            return;
        }
        _singleInstanceMutex = new Mutex(true, MutexName, out var createdNew);
        if (!createdNew)
        {
            var providerChanged = e.Args.Any(arg => string.Equals(arg, "--provider-status-changed", StringComparison.OrdinalIgnoreCase));
            try { EventWaitHandle.OpenExisting(providerChanged ? ProviderStatusChangedEventName : ShowSettingsEventName).Set(); } catch { }
            Shutdown();
            return;
        }
        _showSettingsEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSettingsEventName);
        _showSettingsRegistration = ThreadPool.RegisterWaitForSingleObject(_showSettingsEvent, (_, _) =>
            Dispatcher.BeginInvoke(() => { if (MainWindow is YoyoClawCompanion.MainWindow main) main.OpenHomeFromExternalRequest(); else _openSettingsWhenReady = true; }), null, Timeout.Infinite, false);
        _providerStatusChangedEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ProviderStatusChangedEventName);
        _providerStatusChangedRegistration = ThreadPool.RegisterWaitForSingleObject(_providerStatusChangedEvent, (_, _) =>
            Dispatcher.BeginInvoke(() => { if (MainWindow is YoyoClawCompanion.MainWindow main) main.NotifyStatusChangedFromExternalRequest(); else _refreshWhenReady = true; }), null, Timeout.Infinite, false);
        var settings = await Task.Run(() => { CleanupStaleSnapshots(); return AppSettings.Load(); });
        // Configure the process before creating any application window/render target.
        RenderOptions.ProcessRenderMode = settings.UseSoftwareRendering ? RenderMode.SoftwareOnly : RenderMode.Default;
        var beforeCreation = Windows.Count;
        base.OnStartup(e);
        var island = new YoyoClawCompanion.MainWindow(settings, deferView: true);
        MainWindow = island;
        await island.StartPresentationAsync();
        RecordRenderingStartup(settings.UseSoftwareRendering, beforeCreation, island.StartupRoute, island.ViewCreated, island.Plugins?.PresenterId);
        if (Dispatcher.HasShutdownStarted) return;
        if (e.Args.Contains(ApplicationRestart.RenderingSettingsArgument))
            _ = Dispatcher.BeginInvoke(() => (MainWindow as YoyoClawCompanion.MainWindow)?.OpenRenderingOptionsFromExternalRequest());
        else if (IsPreviewMode || _openSettingsWhenReady)
            _ = Dispatcher.BeginInvoke(() => (MainWindow as YoyoClawCompanion.MainWindow)?.OpenHomeFromExternalRequest());
        if (_refreshWhenReady) (MainWindow as YoyoClawCompanion.MainWindow)?.NotifyStatusChangedFromExternalRequest();
    }

    private async Task ForwardPluginAction(string pipe, string token, string action)
    {
        var success = await Island.PluginContracts.PluginActionRelay.SendAsync(pipe, token, action);
        Shutdown(success ? 0 : 1);
    }

    private void RegisterGlobalExceptionLogging()
    {
        DispatcherUnhandledException += (_, args) => WriteCrashLog("DispatcherUnhandledException", args.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            WriteCrashLog("AppDomain.UnhandledException", args.ExceptionObject as Exception ?? new Exception(args.ExceptionObject?.ToString()));
        TaskScheduler.UnobservedTaskException += (_, args) => WriteCrashLog("TaskScheduler.UnobservedTaskException", args.Exception);
    }

    internal static void WriteCrashLog(string source, Exception exception)
    {
        try
        {
            var directory = AppSettings.TestDirectoryOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YoyoClawCompanion");
            Directory.CreateDirectory(directory);
            var role = Environment.GetCommandLineArgs().ElementAtOrDefault(1) switch
            {
                "--classic-settings" => "classic", "--island-renderer" => "island", "--plugin-worker" => "plugin", _ => "host"
            };
            var entry = $"{DateTimeOffset.Now:O} [{source}] pid={Environment.ProcessId} role={role} version={typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion}{Environment.NewLine}{exception}{Environment.NewLine}{new string('-', 80)}{Environment.NewLine}";
            lock (CrashLogLock)
                File.AppendAllText(Path.Combine(directory, "crash.log"), entry);
        }
        catch
        {
            // Crash logging must never replace the original exception.
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _singleInstanceMutex?.ReleaseMutex(); } catch { }
        _showSettingsRegistration?.Unregister(null);
        _showSettingsEvent?.Dispose();
        _providerStatusChangedRegistration?.Unregister(null);
        _providerStatusChangedEvent?.Dispose();
        DisposeTrayIcon();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }

    internal void SetTrayIconVisible(bool visible)
    {
        if (!visible)
        {
            DisposeTrayIcon();
            return;
        }
        if (_trayIcon is not null) return;

        _trayDrawingIcon = LoadTrayIcon();
        var menu = new RoundedTrayMenu
        {
            ShowImageMargin = true,
            ShowCheckMargin = false,
            Padding = new System.Windows.Forms.Padding(5),
            DropShadowEnabled = false,
            GripStyle = System.Windows.Forms.ToolStripGripStyle.Hidden,
            RenderMode = System.Windows.Forms.ToolStripRenderMode.Professional,
            Font = new System.Drawing.Font("Microsoft YaHei UI", 9.5F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point)
        };
        menu.Opening += (_, _) => RebuildTrayMenu(menu);
        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Icon = _trayDrawingIcon,
            Text = "AI Dynamic Island",
            ContextMenuStrip = menu,
            Visible = true
        };
        _trayIcon.MouseClick += (_, args) =>
        {
            if (args.Button == System.Windows.Forms.MouseButtons.Left)
                Dispatcher.BeginInvoke(WakeIslandFromTray);
        };
        _trayIcon.DoubleClick += (_, _) => Dispatcher.BeginInvoke(OpenHome);
    }

    private void OpenHome() => (MainWindow as YoyoClawCompanion.MainWindow)?.OpenHomeFromExternalRequest();
    private void WakeIslandFromTray() => (MainWindow as YoyoClawCompanion.MainWindow)?.WakeFromTray();
    private void RefreshStatus() => (MainWindow as YoyoClawCompanion.MainWindow)?.RefreshFromExternalRequest();

    private void RebuildTrayMenu(System.Windows.Forms.ContextMenuStrip menu)
    {
        for (var index = menu.Items.Count - 1; index >= 0; index--)
        {
            var item = menu.Items[index];
            menu.Items.RemoveAt(index);
            item.Image?.Dispose();
            item.Dispose();
        }
        var light = (MainWindow as YoyoClawCompanion.MainWindow)?.CurrentSettings.ThemeMode switch
        {
            "light" => true, "dark" => false, _ => SystemUsesLightTheme()
        };
        var secondary = light ? System.Drawing.Color.FromArgb(110, 110, 110) : System.Drawing.Color.FromArgb(154, 154, 154);
        menu.Renderer = new TrayMenuRenderer(light);
        menu.BackColor = light ? System.Drawing.Color.FromArgb(250, 250, 250) : System.Drawing.Color.FromArgb(43, 43, 43);
        menu.ForeColor = light ? System.Drawing.Color.FromArgb(27, 27, 27) : System.Drawing.Color.FromArgb(237, 237, 237);

        menu.Items.Add(CreateTrayItem("打开主页", TrayMenuGraphics.LineIcon("home", secondary), (_, _) => Dispatcher.BeginInvoke(OpenHome)));
        menu.Items.Add(CreateTrayItem("打开经典设置", TrayMenuGraphics.LineIcon("classic", secondary), (_, _) => Dispatcher.BeginInvoke(() => (MainWindow as YoyoClawCompanion.MainWindow)?.OpenSettingsInterface("classic"))));
        menu.Items.Add(CreateTrayItem("打开 Windows 原生设置", TrayMenuGraphics.LineIcon("native", secondary), (_, _) => Dispatcher.BeginInvoke(() => (MainWindow as YoyoClawCompanion.MainWindow)?.OpenSettingsInterface("native"))));
        var show = CreateTrayItem("显示灵动岛", TrayMenuGraphics.LineIcon("show", secondary), (_, _) => Dispatcher.BeginInvoke(WakeIslandFromTray));
        show.ShortcutKeyDisplayString = "单击托盘";
        menu.Items.Add(show);
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());

        if (MainWindow is YoyoClawCompanion.MainWindow island)
        {
            foreach (var provider in island.GetProviderMenuEntries())
            {
                var item = CreateTrayItem($"打开 {provider.Label}", TrayMenuGraphics.Dot(ParseColor(provider.Color)),
                    (_, _) => Dispatcher.BeginInvoke(() => island.OpenProviderFromMenu(provider.Key)));
                item.Enabled = provider.CanLaunch;
                item.ShortcutKeyDisplayString = provider.CanLaunch ? "↗" : "未找到";
                menu.Items.Add(item);
            }
        }

        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add(CreateTrayItem("重置并重新检测", TrayMenuGraphics.LineIcon("refresh", secondary), (_, _) => Dispatcher.BeginInvoke(RefreshStatus)));
        var exitSeparator = new System.Windows.Forms.ToolStripSeparator { Margin = new System.Windows.Forms.Padding(0, 7, 0, 3) };
        menu.Items.Add(exitSeparator);
        var exit = CreateTrayItem("退出", TrayMenuGraphics.LineIcon("exit", secondary), (_, _) => Dispatcher.BeginInvoke(() => Shutdown()));
        exit.Tag = "danger";
        menu.Items.Add(exit);
        ((RoundedTrayMenu)menu).MeasureRows();
    }

    internal static System.Windows.Forms.ToolStripMenuItem CreateTrayItem(string text, System.Drawing.Image image, EventHandler click)
    {
        var item = new System.Windows.Forms.ToolStripMenuItem(text, image)
        {
            AutoSize = true,
            ImageScaling = System.Windows.Forms.ToolStripItemImageScaling.SizeToFit,
            Margin = new System.Windows.Forms.Padding(0, 2, 0, 2),
            Padding = new System.Windows.Forms.Padding(9, 0, 9, 0)
        };
        item.Click += click;
        return item;
    }

    internal static System.Drawing.Color ParseColor(string value)
    {
        try
        {
            var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(value)!;
            return System.Drawing.Color.FromArgb(color.A, color.R, color.G, color.B);
        }
        catch { return System.Drawing.Color.FromArgb(114, 124, 144); }
    }

    private static bool SystemUsesLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return Convert.ToInt32(key?.GetValue("AppsUseLightTheme", 1)) != 0;
        }
        catch { return true; }
    }

    private static System.Drawing.Icon LoadTrayIcon()
    {
        using var stream = GetResourceStream(new Uri("pack://application:,,,/YoyoClawCompanion;component/Assets/App.ico")).Stream;
        using var icon = new System.Drawing.Icon(stream, 64, 64);
        return (System.Drawing.Icon)icon.Clone();
    }

    internal static ImageSource CreateWindowIcon()
    {
        using var icon = LoadTrayIcon();
        var source = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(64, 64));
        source.Freeze();
        return source;
    }

    private void DisposeTrayIcon()
    {
        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.ContextMenuStrip?.Dispose();
            _trayIcon.Dispose();
            _trayIcon = null;
        }
        _trayDrawingIcon?.Dispose();
        _trayDrawingIcon = null;
    }

    private static void CleanupStaleSnapshots()
    {
        try
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YoyoClawCompanion");
            if (!Directory.Exists(directory)) return;
            foreach (var pattern in new[] { "status-*.json", "magicore-status-*.json", "rendering-*.json" })
            {
                foreach (var file in Directory.EnumerateFiles(directory, pattern))
                {
                    try { File.Delete(file); } catch { }
                }
            }
        }
        catch { }
    }

}
