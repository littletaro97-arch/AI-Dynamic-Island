using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using Island.PluginContracts;
using YoyoClawCompanion.Plugins;
class Program {
    static int checks;
    static void Check(bool value,string name){if(!value)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
    static async Task Until(Func<bool> predicate,int timeout=8000){var until=Environment.TickCount64+timeout;while(!predicate()){if(Environment.TickCount64>=until)throw new TimeoutException("Fixture state did not settle");await Task.Delay(50);}}
    [STAThread] static void Main(string[] args){
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Dispatcher.BeginInvoke(async()=>{try{await Run(args);app.Shutdown();}catch(Exception error){Console.Error.WriteLine(error);app.Shutdown(1);}});Environment.ExitCode=app.Run();
    }
    static async Task Run(string[] args){
        var root=Path.Combine(Path.GetTempPath(),"IslandPluginRuntimeChecks-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        var dll=File.ReadAllBytes(args[1]);var manifest=new PluginManifest{Id="fixture-plugin",Name="Fixture",WakeWindowTitle="FakeToolbar",Version="0.1.0",EntryAssembly="PluginFixture.dll",EntryType="PluginFixture.Fixture",Settings=[new("failureMode","Failure mode","number",0,0,3)]};manifest.Files["PluginFixture.dll"]=Convert.ToHexString(SHA256.HashData(dll));
        var archive=Path.Combine(root,"fixture.zip");using(var zip=ZipFile.Open(archive,ZipArchiveMode.Create)){using(var writer=new StreamWriter(zip.CreateEntry("plugin.json").Open()))writer.Write(JsonSerializer.Serialize(manifest));using(var stream=zip.CreateEntry("PluginFixture.dll").Open())stream.Write(dll);}
        var cleanupMarker=Path.Combine(root,"cleanup.txt");var questionMarker=Path.Combine(root,"question.txt");
        var manager=new PluginManager(Application.Current.Dispatcher,Path.Combine(root,"store"),args[0],"0.9.1",()=>JsonSerializer.Serialize(new{cleanupMarker,questionMarker}),(_,_)=>Task.CompletedTask);
        try{
            await manager.InitializeAsync();Check(manager.Entries.Count==0&&!manager.PresentationActive,"uninstalled plugins create no worker or presentation");

            manager.Lifecycle = (stage,_) => { if(stage=="worker-start") manager.Configure(); };
            foreach (var package in args.Skip(2)){
                if(manager.WindowPresent("Magictopbar"))throw new InvalidOperationException("Official toolbar in use");
                await manager.InstallAsync(package);
                var official=manager.Entries.Single();
                Check(official.WakeTitle=="Magictopbar","effective wake hint "+official.Installed.Manifest.Version);
                await Until(()=>official.Session?.Ready==true&&official.TargetInstalled.HasValue);
                Check(!official.ConfigurationPending && !official.Failed, "configuration deferred through worker startup");
                using var idle=Process.GetProcessById(official.Session!.ProcessId!.Value);
                await Task.Delay(1000);idle.Refresh();
                Console.WriteLine($"OFFICIAL private={idle.PrivateMemorySize64/1048576d:F2} workingSet={idle.WorkingSet64/1048576d:F2}");
                await Until(()=>idle.HasExited&&official.Session==null);
                Check(official.Installed.Preference.Enabled && !official.Failed && official.TargetInstalled.HasValue,"real official worker exits idle with target availability retained");
                await manager.UninstallAsync(official);
            }
            bool visible=false;manager.WindowPresent=title=>visible&&title=="FakeToolbar";
            manager.Question("before-entry","waiting");
            await manager.InstallAsync(archive);var entry=manager.Entries.Single();await Until(()=>manager.PresentationActive&&entry.Session?.Ready==true);
            Check(entry.Session?.ProcessId>0&&manager.Constraints==PresentationConstraints.Position,"worker handshake acquires generic presentation lease");
            await Until(()=>File.Exists(questionMarker));Check(File.ReadAllText(questionMarker)=="before-entry","current question is replayed when a new presenter acquires its lease");
            var process=Process.GetProcessById(entry.Session!.ProcessId!.Value);process.Refresh();Console.WriteLine($"FIXTURE privateMiB={process.PrivateMemorySize64/1048576d:F2} workingSetMiB={process.WorkingSet64/1048576d:F2}");
            for(int i=0;i<4;i++)await manager.CheckWindowsAsync();
            Check(entry.Session?.ProcessId==process.Id,"active presenter never retired");
            await manager.ValueAsync(entry,"failureMode",JsonSerializer.SerializeToElement(3));
            await Until(()=>entry.Status=="fixture-sleep");
            await Until(()=>entry.Session==null&&process.HasExited);
            Check(entry.Installed.Preference.Enabled,"idle worker exits without disabling plugin");
            await manager.ValueAsync(entry,"failureMode",JsonSerializer.SerializeToElement(0));
            visible=true;await manager.CheckWindowsAsync();
            await Until(()=>manager.PresentationActive&&entry.Session?.Ready==true);
            Check(entry.Session!.ProcessId!=process.Id,"toolbar returns with fresh worker and preferences");
            var broken=Path.Combine(root,"broken.zip");manifest.Version="0.2.0";manifest.EntryType="PluginFixture.Broken";
            using(var zip=ZipFile.Open(broken,ZipArchiveMode.Create)){using(var writer=new StreamWriter(zip.CreateEntry("plugin.json").Open()))writer.Write(JsonSerializer.Serialize(manifest));using(var stream=zip.CreateEntry("PluginFixture.dll").Open())stream.Write(dll);}
            await manager.InstallAsync(broken);await Until(()=>entry.Installed.Manifest.Version=="0.1.0"&&manager.PresentationActive&&entry.Session?.Ready==true);
            Check(true,"failed upgraded plugin rolls back to prior working version");
            Check(entry.RecoveryNotice?.Contains("0.2.0") == true && entry.RecoveryNotice.Contains("0.1.0"),"rollback notice survives the recovered worker's ready and status messages");
            var recovery=File.ReadAllText(Path.Combine(root,"plugin-recovery.log"));
            Check(recovery.Contains("fixture-plugin")&&recovery.Contains("0.2.0")&&recovery.Contains("fixture startup failure"),"original plugin fault and source version are recorded before rollback");
            await manager.EnableAsync(entry,false);Check(!manager.PresentationActive&&entry.Session==null,"disable releases lease and worker");
            await manager.EnableAsync(entry,true);await Until(()=>manager.PresentationActive&&entry.Session?.Ready==true);Check(true,"reenable creates fresh isolated worker");
            await manager.ValueAsync(entry,"failureMode",JsonSerializer.SerializeToElement(1));await Until(()=>entry.Failed&&!manager.PresentationActive);
            Check(entry.Session==null,"worker exit restores ordinary presentation");
            entry.Installed.Preference.Values["failureMode"]=JsonSerializer.SerializeToElement(0);await manager.EnableAsync(entry,true);await Until(()=>manager.PresentationActive&&entry.Session?.Ready==true);
            await manager.ValueAsync(entry,"failureMode",JsonSerializer.SerializeToElement(2));await Until(()=>entry.Failed&&!manager.PresentationActive,15000);
            Check(entry.Session==null,"unresponsive worker is stopped by heartbeat deadline");
            await manager.UninstallAsync(entry);Check(manager.Entries.Count==0&&!manager.PresentationActive,"uninstall removes all plugin state and presentation");
            await manager.InstallAsync(archive);entry=manager.Entries.Single();await Until(()=>manager.PresentationActive&&entry.Session?.Ready==true);
            var finalWorker=Process.GetProcessById(entry.Session!.ProcessId!.Value);File.Delete(cleanupMarker);manager.Close();
            await Until(()=>File.Exists(cleanupMarker));Check(File.ReadAllText(cleanupMarker)=="stopped","host close allows plugin StopAsync to clean external resources");
            await Until(()=>finalWorker.HasExited);Check(true,"graceful host close leaves no worker behind");
            Console.WriteLine($"{checks} isolated worker lifecycle checks passed; fixture never creates a window or hooks.");
        }finally{manager.Close();await Task.Delay(150);Directory.Delete(root,true);}
    }
}
