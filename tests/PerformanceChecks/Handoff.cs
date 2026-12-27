using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using Island.PluginContracts;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using YoyoClawCompanion;
using YoyoClawCompanion.Plugins;
using YoyoClawCompanion.Services;

partial class Program
{
    // No production plugin, live status I/O, tray, input or settings writes. Exercise the actual
    // presentation callback on an offscreen window (software by default).
    static void Handoff(string output, string[] args)
    {
        var retention = Path.GetFileName(output).StartsWith("warm-retention", StringComparison.Ordinal);
        if (!retention || !args.Contains("--default-renderer"))
            RenderOptions.ProcessRenderMode=System.Windows.Interop.RenderMode.SoftwareOnly;
        var app=new DiagnosticApp {ShutdownMode=ShutdownMode.OnExplicitShutdown};
        typeof(App).GetMethod("InitializeComponent",Flags)?.Invoke(app,null);
        var settings=new IslandSettings {ShowTrayIcon=false,Topmost=false,EnableSystemNotifications=false,
            EnableFullscreenActiveOnly=false,EnableUnchangedAutoHide=false,EnableReverseHover=false,
            AutoCheckForUpdates=false,EnableYoyoAutoCheckin=false,ShowShadow=true,ShowCodex=true,IslandWidth=400};
        var cold=Path.GetFileName(output).StartsWith("cold");
        var lazy=args.Length==4 || !Path.GetFileName(output).StartsWith("warm");
        var main=new MainWindow(settings,lazy){ShowActivated=false,ShowInTaskbar=false,Topmost=false,IsHitTestVisible=false};
        main.Loaded-=(RoutedEventHandler)Delegate.CreateDelegate(typeof(RoutedEventHandler),main,typeof(MainWindow).GetMethod("OnLoaded",Flags|BindingFlags.DeclaredOnly)!);
        Set(main,"_refreshing",true);
        Set(main,"_codexInstalled",true);
        var manager=new PluginManager(main.Dispatcher,Path.GetTempPath(),"unused","0.9.2",()=>"{}",(_,_)=>Task.CompletedTask);
        var session=new PluginSession(main.Dispatcher,new(new(){Id="magic-community"},"",new()),(_,_)=>Task.CompletedTask,(_,_)=>{});
        Set(main,"_plugins",manager);
        void Present(bool active){
            Set(manager,"presenter",active?session:null);
            main.OnPresentationChanged(manager,EventArgs.Empty);
        }
        var samples=new List<object>();
        using var proc=Process.GetCurrentProcess();
        void Sample(string stage){
            proc.Refresh();
            samples.Add(new{stage,priv=proc.PrivateMemorySize64/1048576d,ws=proc.WorkingSet64/1048576d,
                cpu=proc.TotalProcessorTime.TotalMilliseconds,bytes=GC.GetTotalAllocatedBytes(),handles=proc.HandleCount,
                height=main.ActualHeight,dpi=VisualTreeHelper.GetDpi(main).PixelsPerInchX});
        }
        try{
            if(!lazy) main.ApplySettings(settings,false);
            else main.Loaded+=(_,_)=>main.ApplySettings(settings,false);
            main.Left=SystemParameters.VirtualScreenLeft-4000; main.Top=SystemParameters.VirtualScreenTop-3000;
            void Complete(Task task){
                var wait=Stopwatch.StartNew();
                while(!task.IsCompleted && wait.ElapsedMilliseconds<5000)Pump(20);
                Assert(task.IsCompleted,"startup settles within deadline");
                task.GetAwaiter().GetResult();
            }
            if(Path.GetFileName(output).StartsWith("probe-installed")){
                var directory=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"YoyoClawCompanion","plugins");
                // Read only the startup hint. Never start installed workers or modify user preferences.
                Complete(main.StartPresentationAsync(directory,()=>{Present(true);return Task.CompletedTask;}));
                Assert(main.StartupRoute=="direct"&&!main.ViewCreated,"installed startup hint matches a running process (simulated lease)");
                return;
            }
            if(args.Length==4){
                var split=Path.GetFileName(output).StartsWith("split-worker");
                if(split) main.EnableRenderer(args[2],offscreen:true);
                var dir=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!,Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                var archive=Path.Combine(dir,"test.zip");
                using var lifetime = new CancellationTokenSource();
                Set(main,"_presentationLog",new PresentationLog(lifetime.Token,dir));
                var dll=File.ReadAllBytes(args[3]);
                var manifest=new PluginManifest{Id="fixture-plugin",Name="Test",Version="0.1.0",EntryAssembly="PluginFixture.dll",
                    StartupProcess=proc.ProcessName,EntryType="PluginFixture.Fixture",Settings=[new("failureMode","Test","number",0,0,3)]};
                manifest.Files["PluginFixture.dll"]=Convert.ToHexString(SHA256.HashData(dll));
                using(var zip=ZipFile.Open(archive,ZipArchiveMode.Create)){
                    using(var w=zip.CreateEntry("plugin.json").Open())JsonSerializer.Serialize(w,manifest);
                    using(var w=zip.CreateEntry("PluginFixture.dll").Open())w.Write(dll);
                }
                var storePath=Path.Combine(dir,"store");
                Complete(new PluginStore(storePath).InstallAsync(archive,"0.9.2"));
                var timer=Stopwatch.StartNew();
                bool slowMount = Path.GetFileName(output).StartsWith("split-worker-delay", StringComparison.Ordinal);
                manager=new PluginManager(main.Dispatcher,storePath,args[2],"0.9.2",
                    () => slowMount ? "{\"slowMount\":true}" : "{}",(_,_)=>Task.CompletedTask);
                Set(main,"_plugins",manager);
                manager.PresentationChanged+=main.OnPresentationChanged;
                manager.Lifecycle=(stage,id)=>Call(main,"TracePresentation",stage,id);
                main.Loaded+=(_,_)=>main.StartOrdinaryServices();
                Complete(main.Dispatcher.InvokeAsync(()=>main.StartPresentationAsync(storePath,manager.InitializeAsync)).Task.Unwrap());
                Console.WriteLine($"registry-to-lease-ms={timer.ElapsedMilliseconds}");
                Assert(manager.PresentationActive&&!main.IsLoaded,"real test worker starts without ordinary rendering");
                ((DispatcherTimer)typeof(MainWindow).GetField("_refreshTimer",Flags)!.GetValue(main)!).Stop();
                var entry=manager.Entries.Single();
                Assert(!main.ViewCreated && main.StartupRoute=="direct","direct worker creates no controls");
                foreach(var failure in new[]{3,1}){
                    var pid=entry.Session!.ProcessId!.Value;
                    Complete(main.Dispatcher.InvokeAsync(()=>manager.ValueAsync(entry,"failureMode",JsonSerializer.SerializeToElement(failure))).Task.Unwrap());
                    for(int n=0;n<100&&manager.PresentationActive;n++)Pump(40);
                    Pump(450);
                    if(split)
                    {
                        for(int i=0;i<160 && main.Renderer is not {Ready:true};i++) Pump(40);
                        Assert(!manager.PresentationActive && !main.ViewCreated && main.Renderer is {Ready:true},
                            $"worker {pid} release mode {failure} starts isolated renderer");
                        Pump(320);
                        var current=main.Renderer!;
                        current.Send(new("probe"));
                        for(int i=0;i<60 && current.LastProbe==null;i++) Pump(30);
                        Assert(current.LastProbe is "11000000110","real release restores visible shadowed window "+current.LastProbe);
                        if(failure==3)
                        {
                            Complete(main.Dispatcher.InvokeAsync(()=>manager.EnableAsync(entry,false)).Task.Unwrap());
                            Complete(main.Dispatcher.InvokeAsync(()=>manager.ValueAsync(entry,"failureMode",JsonSerializer.SerializeToElement(0))).Task.Unwrap());
                            Complete(main.Dispatcher.InvokeAsync(()=>manager.EnableAsync(entry,true)).Task.Unwrap());
                            for(int i=0;i<160 && (!manager.PresentationActive || main.Renderer!=null);i++) Pump(40);
                            Assert(manager.PresentationActive && main.Renderer==null && current.Id==null,"real reacquire releases process");
                        }
                        continue;
                    }
                    var surface=(Border)main.FindName("Island");
                    Assert(!manager.PresentationActive && main.ViewCreated && surface != null,"worker released to a materialized view");
                    Assert(!manager.PresentationActive&&surface!.IsVisible&&surface.Opacity>.4&&main.ActualHeight==390&&
                        main.Left+main.Width<SystemParameters.VirtualScreenLeft,$"real worker {pid} release mode {failure} restores window");
                    if(failure==3){
                        Complete(main.Dispatcher.InvokeAsync(()=>manager.EnableAsync(entry,false)).Task.Unwrap());
                        Complete(main.Dispatcher.InvokeAsync(()=>manager.ValueAsync(entry,"failureMode",JsonSerializer.SerializeToElement(0))).Task.Unwrap());
                        Complete(main.Dispatcher.InvokeAsync(()=>manager.EnableAsync(entry,true)).Task.Unwrap());
                        for(int n=0;n<100&&!manager.PresentationActive;n++)Pump(40);
                        Pump(350);
                        Assert(manager.PresentationActive&&!surface!.IsVisible,"fresh worker reacquires after release");
                    }
                }
                Pump(150);
                var events=File.ReadAllText(Path.Combine(dir,"presentation.jsonl"));
                Assert(new[]{"worker-start","acquired","released",split ? "renderer-released":"parked"}.All(events.Contains)
                    && !events.Contains("snapshot"),"bounded lifecycle metadata emitted for real worker");
                if (slowMount)
                    Assert(new[]{"surface-published","surface-connected","mount-grace","surface-mounted"}.All(events.Contains)
                        && events.IndexOf("renderer-start",StringComparison.Ordinal) > events.IndexOf("released",StringComparison.Ordinal),
                        "real delayed worker acquired before any renderer started");
                lifetime.Cancel();
                return;
            }

            if(Path.GetFileName(output).StartsWith("revoke")){
                Complete(main.StartWithPresenterAsync(()=>{Present(true);Present(false);return Task.CompletedTask;}));
                Pump(400);
                Assert(main.IsVisible && !manager.PresentationActive,"startup rechecks lease after immediate revoke");
                return;
            }
            var fallback=Path.GetFileName(output).StartsWith("timeout") || Path.GetFileName(output).StartsWith("failed");
            if(fallback){
                var stalled=Path.GetFileName(output).StartsWith("timeout");
                var startup=main.StartWithPresenterAsync(()=>stalled ? Task.Delay(2200) : throw new IOException("fixture"));
                Complete(startup);Pump(300);
                Assert(main.ViewCreated && main.StartupRoute=="fallback" && main.IsLoaded && main.IsVisible,"unavailable presenter falls back to ordinary island");
            }
            if(cold){
                main.Loaded+=(_,_)=>main.StartOrdinaryServices();
                var startup=main.StartWithPresenterAsync(()=>{Present(true);return Task.CompletedTask;});
                Complete(startup);Pump(400);
                Assert(!main.IsLoaded && new System.Windows.Interop.WindowInteropHelper(main).Handle==0,"cold lease skips ordinary HWND");
                Assert(TimerOn("_refreshTimer"),"hosted data timer runs");
                ((DispatcherTimer)typeof(MainWindow).GetField("_refreshTimer",Flags)!.GetValue(main)!).Stop();
            }else if(!fallback){main.Show();Pump(750);}
            if(cold) Assert(!main.ViewCreated && main.StartupRoute=="direct","no XAML before handback");
            else {
                Assert(((Border)main.FindName("Island")).IsVisible && ((FrameworkElement)main.FindName("IslandShadowLayer")).CacheMode!=null
                    && main.Left+main.Width<SystemParameters.VirtualScreenLeft,"visible renderer initialized outside desktop");
                if(Path.GetFileName(output).StartsWith("warm-rows")){
                    var panel=(Panel)main.FindName("NotificationBatchPanel");
                    panel.Children.Add(new Button());
                    Present(true);Pump(450);
                    Assert(!main.IsVisible && panel.Children.Count==0,"release hidden notice controls");
                    Present(false);Pump(450);
                    var ownerTest=new Window{Owner=main,ShowActivated=false,ShowInTaskbar=false,Left=main.Left,Top=main.Top,Width=100,Height=80};
                    ownerTest.Show();Pump(120);Present(true);Pump(400);
                    Assert(ownerTest.IsVisible && !((Border)main.FindName("Island")).IsVisible,"settings remain visible during takeover");
                    ownerTest.Close();Present(false);Pump(400);
                }
            }
            if (retention) Pump(2000);
            Sample("ordinary");
            if(!cold) Present(true);
            Pump(500);Sample("hosted");
            Assert(!TimerOn("_zOrderTimer") && (cold ? !main.ViewCreated : !main.IsVisible &&
                ((FrameworkElement)main.FindName("IslandShadowLayer")).CacheMode==null),"leased state stops shadow and z order");
            if (retention)
            {
                Pump(4500); Sample("hosted5s");
                Pump(25000); Sample("hosted30s");
                Assert(!main.IsVisible && manager.PresentationActive, "ordinary window stays parked during retention sample");
            }
            for(int i=0;i<600;i++){Call(main,"UpdateRecentNotice");Call(main,"UpdateDisplayMode");}
            Pump(400); Sample("updates");
            if(cold){
                if(Path.GetFileName(output).StartsWith("cold-menu")){
                    for(int i=0;i<12;i++){
                        using var popup=(RoundedTrayMenu)Call(main,"BuildPluginMenu","Codex")!;
                        popup.PerformLayout();
                        Assert(popup.Items.Count>=4 && popup.Width>0 && popup.Height>0 && !main.ViewCreated &&
                            new System.Windows.Interop.WindowInteropHelper(main).Handle==0,"hosted menu ready without owner");
                    }
                }
                if(Path.GetFileName(output).StartsWith("cold-exit"))return;
                if(Path.GetFileName(output).StartsWith("cold-tray")){
                    Call(main,"UpdateSuppressedProviders",false,true,false,false);
                    Set(main,"_menuBusy",(true,false,false));
                    Assert(main.GetProviderMenuEntries().Any(e=>e.Key=="codex" && e.Color.EndsWith("F2C94C")) &&
                        !main.ViewCreated && !main.IsVisible,"tray reads busy status without creating island");
                }
                if(Path.GetFileName(output).StartsWith("cold-owner")) Call(main,"EnsureIslandView","probe");
                else { Present(false);Pump(400);Assert(main.IsVisible && main.ViewCreated,"first handback builds window"); }
            }
            var island=(Border)main.FindName("Island");
            var shadow=(FrameworkElement)main.FindName("IslandShadowLayer");
            var x=main.Left;var y=main.Top;var height=main.Height;
            bool TimerOn(string name)=>((DispatcherTimer)typeof(MainWindow).GetField(name,Flags)!.GetValue(main)!).IsEnabled;
            if(Path.GetFileName(output).StartsWith("cold-owner")){
                var handle=new System.Windows.Interop.WindowInteropHelper(main).EnsureHandle();
                Assert(handle!=0&&!main.IsVisible,"settings owner handle does not show ordinary island");
                var child=new Window{Owner=main,ShowActivated=false,ShowInTaskbar=false,Left=x,Top=y,Width=100,Height=80};
                child.Show();Pump(80);child.Close();
                Assert(!main.IsVisible&&manager.PresentationActive,"closing owned window preserves lease");
            }
            var soak = Path.GetFileName(output).StartsWith("warm-retention-soak", StringComparison.Ordinal);
            for(int i=0;i<(soak ? 120 : 4);i++){
                if(i!=0 || manager.PresentationActive){Present(false);Pump(400);}
                Assert(island.IsVisible && shadow.CacheMode!=null && TimerOn("_zOrderTimer") && Math.Abs(main.ActualHeight-height)<.1 &&
                    Math.Abs(main.Left-x)<.1 && Math.Abs(main.Top-y)<.1 && island.Opacity>.4,"return restores anchor, opacity, surface, timer and shadow");
                Present(true);Pump(380);
                Assert(!main.IsVisible && shadow.CacheMode==null,"parked after fade");
                if (soak)
                {
                    using var popup=(RoundedTrayMenu)Call(main,"BuildPluginMenu","Codex")!;
                    Assert(popup.Handle!=IntPtr.Zero && !popup.Visible,"hidden menu handle during soak");
                    if (i%10==9) Sample($"cycle-{i+1}");
                }
            }
            Sample("cycles");
            Present(false);Pump(35);Present(true);Pump(50);Present(false);Pump(450);
            Assert(island.IsVisible && ((UIElement)main.Content).Opacity>.99 && island.Opacity>.4 && main.ActualHeight==height,"rapid reversal ignores stale hide");
            settings.DisplayMode="activeOnly";Present(true);Pump(360);Present(false);Pump(350);
            Assert(!island.IsVisible,"idle stays hidden under active-only policy");
            Set(main,"_anyBusy",true);Call(main,"UpdateDisplayMode");Pump(350);
            Assert(island.IsVisible && shadow.CacheMode!=null && main.ActualHeight==height,"active-only busy restores island");
            Sample("returned");
            Assert((bool)typeof(MainWindow).GetField("_refreshAfterCurrent",Flags)!.GetValue(main)!,"release during polling queues a fresh render");
            settings.DisplayMode="always";
            Set(main,"_reverseHoverHidden",true);island.Visibility=Visibility.Hidden;
            Present(true);Pump(330);Present(false);Pump(300);
            Assert(island.IsVisible && island.Opacity>.4,"reverse-hover state cannot strand ordinary island");
            Present(true);Pump(350);settings.ShowShadow=false;
            ((YoyoClawCompanion.Controls.CachedIslandShadow)shadow).SetEnabled(false,false);
            Present(false);Pump(400);
            Assert(shadow.CacheMode==null&&island.IsVisible,"handback respects disabled shadow");
            File.WriteAllText(output,JsonSerializer.Serialize(samples));
        }finally{Set(manager,"presenter",null);main.Close();app.Shutdown();}
    }
}
