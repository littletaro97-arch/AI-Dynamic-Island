using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Island.PluginContracts;
using YoyoClawCompanion;
using YoyoClawCompanion.Plugins;
using YoyoClawCompanion.Services;

partial class Program
{
    // Same ordinary dimensions, shadow, polling isolation and timing as --handoff.
    // The renderer is the actual product executable with a private anonymous pipe.
    static void RendererChecks(string[] args)
    {
        var mode = args[1];
        var output = Path.GetFullPath(args[2]);
        var exe = args.Length > 3 ? Path.GetFullPath(args[3]) : Path.Combine(AppContext.BaseDirectory, "YoyoClawCompanion.exe");
        var app = new DiagnosticApp { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        typeof(App).GetMethod("InitializeComponent", Flags)?.Invoke(app, null);
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        AppSettings.TestDirectoryOverride = Path.GetDirectoryName(output);
        var settings = new IslandSettings { ShowTrayIcon=false, Topmost=false, EnableSystemNotifications=false,
            EnableFullscreenActiveOnly=false, EnableUnchangedAutoHide=false, EnableReverseHover=false,
            AutoCheckForUpdates=false, EnableYoyoAutoCheckin=false, ShowShadow=true, ShowCodex=true, IslandWidth=400,
            UseSoftwareRendering = mode == "software" };
        if (settings.UseSoftwareRendering) RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        var main = new MainWindow(settings, true);
        Set(main,"_refreshing",true);
        Set(main,"_codexInstalled",true);
        main.EnableRenderer(exe, offscreen:true);
        var manager = new PluginManager(main.Dispatcher,Path.GetTempPath(),"unused","0.9.2",()=>"{}",(_,_)=>Task.CompletedTask);
        var session = new PluginSession(main.Dispatcher,new(new(){Id="magic-community"},"",new()),(_,_)=>Task.CompletedTask,(_,_)=>{});
        Set(main,"_plugins",manager);
        var samples = new List<object>();
        using var host=Process.GetCurrentProcess();
        void Sample(string stage)
        {
            using var renderer = main.Renderer?.Id is int id ? Process.GetProcessById(id) : null;
            host.Refresh();
            var row = new {stage,priv=host.PrivateMemorySize64/1048576d,ws=host.WorkingSet64/1048576d,
                rendererPriv=(renderer?.PrivateMemorySize64??0)/1048576d,rendererWs=(renderer?.WorkingSet64??0)/1048576d,
                cpu=host.TotalProcessorTime.TotalMilliseconds,handles=host.HandleCount,dpi=VisualTreeHelper.GetDpi(main).PixelsPerInchX};
            samples.Add(row);
            Console.WriteLine(JsonSerializer.Serialize(row));
        }
        void Present(bool value)
        {
            Set(manager,"presenter",value ? session : null);
            main.OnPresentationChanged(manager,EventArgs.Empty);
        }
        void Until(Func<bool> ok, string label, int ms=6500)
        {
            var clock=Stopwatch.StartNew();
            while(!ok() && clock.ElapsedMilliseconds < ms) Pump(20);
            Assert(ok(),label);
        }
        void Ready()
        {
            Until(()=>main.Renderer is {Ready:true,Stopping:false},"ordinary renderer ready");
            Console.WriteLine("ready-ms="+main.Renderer!.StartupMs);
            Assert(!main.ViewCreated && new WindowInteropHelper(main).Handle==IntPtr.Zero,"host has no WPF surface");
        }
        string Probe()
        {
            var worker=main.Renderer!;
            worker.Send(new("probe"));
            Until(()=>worker.LastProbe!=null,"ordinary renderer answered probe");
            return worker.LastProbe!;
        }
        void Take()
        {
            var watch = Stopwatch.StartNew();
            var instance=main.Renderer!;
            using var child=Process.GetProcessById(instance.Id!.Value);
            Present(true);
            Until(()=>child.HasExited && main.Renderer==null,"renderer exited and handle released");
            Console.WriteLine("release-ms="+watch.ElapsedMilliseconds);
            Assert(!instance.StopTimedOut,"orderly exit without watchdog");
            Assert(manager.PresentationActive && !main.ViewCreated,"host remains headless");
        }
        try
        {
            if (mode is "slow-mount" or "no-consent" or "stalled-mount" or "lost-mount")
            {
                var entry = new PluginRuntimeEntry(session.Installed) {Session = session};
                ((List<PluginRuntimeEntry>)manager.Entries).Add(entry);
                void Stage(string stage) => ((Task)Call(manager, "Receive", session,
                    PluginPacket.Create("presentation-stage",stage))!).GetAwaiter().GetResult();
                var watch = Stopwatch.StartNew();
                var startup = main.StartWithPresenterAsync(async () =>
                {
                    Stage("published");
                    if (mode == "no-consent") return;
                    await Task.Delay(250);
                    Stage("connected");
                    await Task.Delay(1950);
                    if (mode == "lost-mount") Stage("disconnected");
                    if (mode == "slow-mount") { Stage("mounted"); Present(true); }
                });
                Until(() => startup.IsCompleted, "bounded mount wait");
                startup.GetAwaiter().GetResult();
                Console.WriteLine($"startup-route={main.StartupRoute} decision-ms={watch.ElapsedMilliseconds}");
                if (mode == "slow-mount")
                {
                    if (args.Contains("--expect-legacy-fallback"))
                    {
                        Assert(main.StartupRoute == "fallback" && main.Renderer != null, "legacy launched ordinary renderer");
                        Until(() => manager.PresentationActive && main.Renderer == null, "legacy released after delayed mount");
                    }
                    else Assert(main.StartupRoute == "direct" && main.Renderer == null && !main.ViewCreated,
                        "authenticated delayed mount skips renderer");
                    Present(false);
                }
                else
                {
                    Assert(main.StartupRoute == "fallback" && watch.ElapsedMilliseconds <
                        (mode == "no-consent" ? 2150 : mode == "lost-mount" ? 3100 : 4600),
                        "no indefinite suppression of ordinary island");
                }
                Ready();
                Pump(350);
                Assert(Probe().StartsWith("11"), "ordinary surface and shadow restored");
                Take();
                return;
            }
            if(mode=="direct" || mode=="timeout")
            {
                var task=main.StartWithPresenterAsync(()=>{ if(mode=="direct")Present(true); return Task.CompletedTask; });
                Until(()=>task.IsCompleted,"startup completed");
                task.GetAwaiter().GetResult();
                if(mode=="direct")
                {
                    Assert(main.StartupRoute=="direct" && !main.ViewCreated && main.Renderer==null,"direct never launched renderer");
                    Sample("direct");
                    Present(false);
                }
                else Assert(main.StartupRoute=="fallback","timeout starts isolated ordinary");
            }
            else Call(main,"StartRenderHost");
            Ready();
            Pump(750);
            Assert(settings.PrimaryDisplayPosition!=null,"initial placement reached controller");
            var retention=mode is "warm" or "software";
            if(retention) Pump(2000);
            Sample("ordinary");
            if(mode=="position")
            {
                var screen = main.ConnectedDisplays.Single();
                main.MoveToDisplayPreset("topRight", screen);
                Until(()=>settings.PositionPreset=="topRight","preset returned from renderer");
                Pump(250);
                main.NudgeDisplayPosition(screen, -4, 4);
                Until(()=>settings.PositionPreset=="custom","custom placement round-tripped");
                Pump(300);
            }
            var savedX=settings.PrimaryDisplayPosition!.OffsetX;
            var savedY=settings.PrimaryDisplayPosition.OffsetY;
            var start=Stopwatch.StartNew();
            Take();
            void At(int ms,string stage) { Pump(Math.Max(1,ms-(int)start.ElapsedMilliseconds)); Sample(stage); }
            At(500,"hosted");
            if(retention) { At(5000,"hosted5s"); At(30000,"hosted30s"); }
            var frame=new RenderState(new(false,false,false,null,null,"",false,null),
                new(true,true,true,false,null,72,63,null,null,"result",null,null,0,null,0,1,null,false),
                new(false,false,false,""),new(false,null,null),new(false,false,"idle"),new(false,0,false),new(false,0,false));
            Set(main,"_latestRenderState",frame);
            int cycles=mode=="soak" ? (args.Length > 4 ? int.Parse(args[4]) : 20) : 2;
            for(int i=1;i<=cycles;i++)
            {
                Present(false); Ready(); Pump(300);
                Assert(Math.Abs((settings.PrimaryDisplayPosition!.OffsetX??-1)-(savedX??-1))<=1 &&
                    Math.Abs((settings.PrimaryDisplayPosition.OffsetY??-1)-(savedY??-1))<=1,"recreated anchor within one pixel");
                var flags=Probe();
                Assert(flags=="11100000110","ordinary visible, opaque, shadowed, busy, offscreen, no polling: "+flags);
                if(i==1)
                {
                    var worker=main.Renderer!;
                    worker.Send(new("settings",settings.CopyForSettingsEdit(),["codex"]));
                    worker.Send(new("state",State:frame with {Codex=frame.Codex with { RequiresConfirmation=true,
                        ConfirmationId="test", ConfirmationPrompt="question" }}));
                    Pump(450);
                    Assert(Probe()[3]=='1',"confirmation restored");
                    worker.Send(new("state",State:frame));
                    Pump(400);
                    Assert(Probe()[3]=='0',"confirmation dismissed");
                    worker.Send(new("completion",Provider:"Codex",Text:"ok"));
                    Pump(450);
                    Assert(Probe()[5]=='1',"completion shown");
                }
                if(i==2)
                {
                    var config=settings.CopyForSettingsEdit();
                    config.EnableSystemNotifications=true;
                    main.Renderer!.Send(new("settings",config,["codex"]));
                    main.Renderer.Send(new("batch",Batch:[new("1","App","test","body",DateTimeOffset.Now)]));
                    Pump(480);
                    Assert(Probe()[4]=='1',"toast batch shown in ordinary renderer");
                }
                Take();
                if(i%5==0) Sample("cycle-"+i);
            }
            Present(false);Pump(25);Present(true);Pump(20);Present(false);
            Ready();
            Assert(main.Renderer is {Stopping:false},"rapid reversal kept newest lease");
            var original=main.Renderer!;
            original.KillOwnWorker();
            Until(()=>main.Renderer!=original && main.Renderer is { Ready:true },"crashed renderer replaced");
            Take();
            Sample("final");
            if(mode=="soak")
            {
                // Diagnostic only, after the last timed sample: distinguish retained roots
                // from pending finalization. No collection or trimming in production.
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); Pump(300);
                Sample("diagnostic-after-gc");
            }
            File.WriteAllText(output,JsonSerializer.Serialize(samples));
        }
        finally
        {
            Set(manager,"presenter",null);
            main.Renderer?.KillOwnWorker();
            main.Close();
            app.Shutdown();
        }
    }
}