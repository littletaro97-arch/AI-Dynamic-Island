using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using YoyoClawCompanion;
using YoyoClawCompanion.Services;

partial class Program
{
    // Disposable renderer feasibility probe only. No plugin registration or product startup.
    private sealed record Frame(int Sequence, int Width, bool Shadow);
    static void Isolation(int rounds)
    {
        var app = new DiagnosticApp { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        typeof(App).GetMethod("InitializeComponent",Flags)?.Invoke(app,null);
        var core = new MainWindow(new IslandSettings {ShowTrayIcon=false, EnableSystemNotifications=false},true);
        using var host = Process.GetCurrentProcess();
        for (int i=0; i<Math.Clamp(rounds,1,100); i++)
        {
            string kind = i%3==2 ? "settings" : "island";
            var start = new ProcessStartInfo(Environment.ProcessPath!) {
                RedirectStandardInput=true, RedirectStandardOutput=true,
                CreateNoWindow=true, UseShellExecute=false };
            if (Path.GetFileNameWithoutExtension(start.FileName)=="dotnet")
                start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
            start.ArgumentList.Add("--surface");
            start.ArgumentList.Add(kind);
            var timer = Stopwatch.StartNew();
            using var child = Process.Start(start)!;
            try
            {
                var frame = new Frame(i,360+8*(i%5),i%2==0);
                child.StandardInput.WriteLine(JsonSerializer.Serialize(frame));
                string Read() => child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult()
                    ?? throw new IOException("renderer exited before acknowledgement");
                if (Read()!="ready:"+i) throw new IOException("wrong frame");
                var ready = timer.ElapsedMilliseconds;
                if (Read()!="settled") throw new IOException("missing render");
                child.Refresh();
                var priv = child.PrivateMemorySize64/1048576d;
                var ws = child.WorkingSet64/1048576d;
                timer.Restart();
                child.StandardInput.WriteLine("takeover");
                if (!child.WaitForExit(8000) || child.ExitCode!=0) throw new IOException("renderer failed to retire");
                host.Refresh();
                if(core.ViewCreated) throw new Exception("core created controls");
                Console.WriteLine(FormattableString.Invariant($"{kind} seq={i} readyMs={ready} child={priv:F2} ws={ws:F2} exitMs={timer.ElapsedMilliseconds} core={host.PrivateMemorySize64/1048576d:F2}"));
            }
            finally { if (!child.HasExited) child.Kill(); }
        }
        app.Shutdown();
    }

    static void Surface(string kind)
    {
        var frame = JsonSerializer.Deserialize<Frame>(Console.ReadLine()!)!;
        var app = new DiagnosticApp { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        typeof(App).GetMethod("InitializeComponent",Flags)?.Invoke(app,null);
        var settings = new IslandSettings { Topmost=false, ShowTrayIcon=false, StartWithWindows=false,
            AutoCheckForUpdates=false, EnableFullscreenActiveOnly=false, EnableUnchangedAutoHide=false,
            EnableReverseHover=false, EnableHoverExpansion=false, EnableSystemNotifications=false,
            EnableYoyoAutoCheckin=false, ShowShadow=frame.Shadow, IslandWidth=frame.Width };
        var main = new MainWindow(settings);
        main.Loaded -= (RoutedEventHandler)Delegate.CreateDelegate(typeof(RoutedEventHandler),main,
            typeof(MainWindow).GetMethod("OnLoaded",Flags|BindingFlags.DeclaredOnly)!);
        Set(main,"_refreshing",true);
        main.ApplySettings(settings,false);
        Window surface = main;
        if (kind=="settings")
        {
            surface = new SettingsWindow(main);
            Set(surface,"_loading",true);
        }
        surface.ShowActivated=false;
        surface.ShowInTaskbar=false;
        surface.Topmost=false;
        surface.IsHitTestVisible=false;
        surface.WindowStartupLocation=WindowStartupLocation.Manual;
        surface.Left=SystemParameters.VirtualScreenLeft-5000;
        surface.Top=SystemParameters.VirtualScreenTop-4000;
        surface.Show();
        Pump(80);
        if(!surface.IsLoaded || surface.Left+surface.ActualWidth>=SystemParameters.VirtualScreenLeft ||
            main.CurrentSettings.IslandWidth!=frame.Width || main.CurrentSettings.ShowShadow!=frame.Shadow)
            throw new InvalidOperationException("unexpected offscreen state");
        Console.WriteLine("ready:"+frame.Sequence);
        Pump(1800);
        Console.WriteLine("settled");
        var command=Task.Run(Console.ReadLine);
        var deadline=Stopwatch.StartNew();
        while(!command.IsCompleted && deadline.ElapsedMilliseconds<8000) Pump(20);
        surface.Close();
        if(surface!=main) main.Close();
        app.Shutdown();
    }
}
