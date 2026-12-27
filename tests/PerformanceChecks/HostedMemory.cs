using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using YoyoClawCompanion;
using YoyoClawCompanion.Services;

partial class Program
{
    // Simulates a deferred owner without opening any visible window or connecting to a plugin.
    static void HostedMemory(string[] args)
    {
        if (args.Contains("--software")) RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        var app = new DiagnosticApp { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        typeof(App).GetMethod("InitializeComponent", Flags)?.Invoke(app, null);
        var main = new MainWindow(new IslandSettings { ShowTrayIcon = false, EnableSystemNotifications = false,
            AutoCheckForUpdates = false, EnableYoyoAutoCheckin = false }, deferView: true);
        Set(main, "_refreshing", true);
        Set(main, "_codexInstalled", true);
        var owner = new WindowInteropHelper(main);
        if (args.Contains("--activation-test"))
        {
            try
            {
                int calls=0;
                main.CurrentSettings.EnableAppLaunch=true;
                foreach (var success in new[]{true,false})
                    typeof(MainWindow).GetMethod("OpenProviderAndAcknowledge",Flags,[typeof(string),typeof(Func<bool>)])!
                        .Invoke(main,["Codex",(Func<bool>)(() => { calls++; return success; })]);
                Assert(calls==2 && !main.ViewCreated && owner.Handle==IntPtr.Zero,"activation and failure preserve cold owner");
            }
            catch (System.Reflection.TargetInvocationException ex)
            {
                Console.Error.WriteLine(ex.GetBaseException());
                Environment.ExitCode = 1;
            }
            finally { main.Close(); app.Shutdown(); }
            return;
        }
        using var proc = Process.GetCurrentProcess();
        void Sample(string stage)
        {
            Pump(1200);
            proc.Refresh();
            Console.WriteLine(FormattableString.Invariant($"{RenderOptions.ProcessRenderMode} {stage} private={proc.PrivateMemorySize64/1048576d:F2} ws={proc.WorkingSet64/1048576d:F2} managed={GC.GetTotalMemory(false)/1048576d:F2} view={main.ViewCreated} hwnd={owner.Handle != IntPtr.Zero}"));
        }
        Sample("deferred");
        for (int i=0; i<12; i++)
        {
            using var menu = (RoundedTrayMenu)Call(main, "BuildPluginMenu", "Codex")!;
            menu.PerformLayout();
            if (menu.Handle == IntPtr.Zero || menu.Visible) throw new InvalidOperationException("Expected hidden popup handle");
        }
        Sample("menu12");
        Assert(!main.ViewCreated && owner.Handle == IntPtr.Zero, "hosted menu keeps owner deferred");
        Call(main, "EnsureIslandView", "probe");
        Sample("xaml");
        owner.EnsureHandle();
        Sample("owner");
        main.Close();
        Sample("closed");
    }
}
