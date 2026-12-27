using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Island.PluginContracts;
namespace YoyoClawCompanion.Plugins;

internal sealed class PluginRuntimeEntry(InstalledPlugin installed) {
    internal InstalledPlugin Installed {get;set;}=installed;
    internal PluginSession? Session;
    internal string Status="已安装";
    internal ImageSource? Icon;
    internal byte[]? NativeIconPng;
    internal int MissingTicks;
    internal bool ConfigurationPending;
    internal bool MountPending;
    // Only known pre-contract binaries get compatibility hints. Do not mutate the installed manifest.
    private sealed record Hint(string Id,string Version,string AssemblySha256,string Title);
    private static readonly Lazy<Hint[]> Hints = new(() =>
    {
        using var stream = typeof(PluginRuntimeEntry).Assembly.GetManifestResourceStream("Island.LegacyWake.json");
        return stream == null ? [] : JsonSerializer.Deserialize<Hint[]>(stream,PluginApi.Json) ?? [];
    });
    internal string? WakeTitle
    {
        get
        {
            var m = Installed.Manifest;
            if (m.WakeWindowTitle != null) return m.WakeWindowTitle;
            if (!m.Files.TryGetValue(m.EntryAssembly, out var hash)) return null;
            return Hints.Value.FirstOrDefault(h => h.Id == m.Id && h.Version == m.Version &&
                h.AssemblySha256.Equals(hash,StringComparison.OrdinalIgnoreCase))?.Title;
        }
    }
    internal bool Failed;
    internal string? RecoveryNotice;
    internal bool? TargetInstalled;
}
internal sealed class PluginManager {
    private readonly Dispatcher dispatcher;
    private readonly PluginStore store;
    private readonly Func<string> hostSettings;
    private readonly Func<PluginSession,PluginPacket,Task> hostRequest;
    private readonly string executable,hostVersion;
    private readonly SemaphoreSlim operations=new(1,1);
    private readonly string recoveryLog;
    private static readonly SemaphoreSlim recoveryWrites=new(1,1);
    private readonly List<PluginRuntimeEntry> entries=[];
    private volatile PluginSession[] broadcasts=[];
    private PluginSession? presenter;
    private string? lastSnapshot;
    private bool closed;
    private DispatcherTimer? wakeTimer;
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern nint FindWindow(string? className, string title);
    internal Func<string,bool> WindowPresent = title => FindWindow(null,title)!=0;
    private static bool Watch(PluginRuntimeEntry e) => e.Installed.Preference.Enabled && !e.Failed &&
        e.WakeTitle is {Length: >0 and <=128};
    private void UpdateWakeTimer(){
        if(closed || !entries.Any(Watch)){wakeTimer?.Stop();return;}
        wakeTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(1),DispatcherPriority.Background,
            async (_,_)=>await CheckWindowsAsync(),dispatcher);
        if(!wakeTimer.IsEnabled)wakeTimer.Start();
    }
    internal async Task CheckWindowsAsync(){
        if(closed || !operations.Wait(0))return;
        try{
            foreach(var entry in entries.Where(Watch)){
                if(closed)break;
                if(WindowPresent(entry.WakeTitle!)){
                    entry.MissingTicks=0;
                    if(entry.Session==null)await Start(entry);
                }else if(entry.Session is {Ready:true} session && presenter!=session && ++entry.MissingTicks>=3){
                    // Keep availability, icon and configuration from the initial handshake.
                    await Stop(entry);
                    entry.Status="休眠中 · 等待目标窗口";
                    Lifecycle?.Invoke("sleep",entry.Installed.Manifest.Id);
                    Raise();
                }else if(entry.Session==presenter)entry.MissingTicks=0;
            }
        }catch(Exception error){System.Diagnostics.Trace.WriteLine("Plugin wake: "+error.Message);}
        finally{operations.Release();}
    }
    private int retiringSessions;
    internal Action<string,string>? Lifecycle;
    internal event EventHandler? Changed;
    internal event EventHandler? PresentationChanged;
    internal IReadOnlyList<PluginRuntimeEntry> Entries=>entries;
    internal bool PresentationActive=>presenter!=null;
    internal event Action? MountWaitEnded;
    internal bool WaitingForMount => entries.Any(e => e.Session != null && e.MountPending && !e.Failed);
    internal string? PresenterName=>presenter?.Installed.Manifest.Name;
    internal string? PresenterId=>presenter?.Installed.Manifest.Id;
    internal PresentationConstraints Constraints {get;private set;}
    internal PluginManager(Dispatcher dispatcher,string root,string executable,string hostVersion,Func<string> settings,Func<PluginSession,PluginPacket,Task> request){this.dispatcher=dispatcher;store=new(root);recoveryLog=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(root))!,"plugin-recovery.log");this.executable=executable;this.hostVersion=hostVersion;hostSettings=settings;hostRequest=request;}
    internal async Task InitializeAsync()
    {
        await operations.WaitAsync();
        try
        {
            foreach (var installed in await store.ReadAsync()) entries.Add(new(installed));
            // A dormant adapter must not consume the first presentation deadline.
            foreach (var entry in entries.Where(e => e.Installed.Preference.Enabled)
                         .OrderByDescending(e => !string.IsNullOrEmpty(e.Installed.Manifest.StartupProcess)))
                await Start(entry);
            Raise();
        }
        finally { operations.Release(); }
    }
    internal async Task InstallAsync(string zip,string? sha=null,string? expectedId=null,string? expectedVersion=null){await operations.WaitAsync();try{
        var inspected=await store.InstallAsync(zip,hostVersion,sha,expectedId,expectedVersion);var entry=entries.FirstOrDefault(e=>e.Installed.Manifest.Id==inspected.Manifest.Id);
        if(entry!=null){await Stop(entry);entry.Installed=inspected;entry.Failed=false;entry.RecoveryNotice=null;}else entries.Add(entry=new(inspected));
        await Start(entry);Raise();
    }finally{operations.Release();}}
    internal async Task EnableAsync(PluginRuntimeEntry entry,bool enabled){await operations.WaitAsync();try{
        entry.Installed.Preference.Enabled=enabled;entry.Failed=false;await store.UpdateAsync(entry.Installed);
        if(enabled)await Start(entry);else{await Stop(entry);entry.Status="已停用";}Raise();
    }finally{operations.Release();}}
    internal async Task UninstallAsync(PluginRuntimeEntry entry){await operations.WaitAsync();try{await Stop(entry);await store.RemoveAsync(entry.Installed);entries.Remove(entry);Raise();}finally{operations.Release();}}
    internal async Task ValueAsync(PluginRuntimeEntry entry,string key,JsonElement value){await operations.WaitAsync();try{
        var definition=entry.Installed.Manifest.Settings.FirstOrDefault(s=>s.Key==key)??throw new InvalidDataException("未知插件设置。");
        if(definition.Kind=="boolean"){if(value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))throw new InvalidDataException("插件设置类型不正确。");}
        else{var number=value.GetDouble();if(!double.IsFinite(number)||number<definition.Minimum||number>definition.Maximum)throw new InvalidDataException("插件设置超出范围。");}
        entry.Installed.Preference.Values[key]=value.Clone();await store.UpdateAsync(entry.Installed);ConfigureEntry(entry);Raise();
    }finally{operations.Release();}}
    private PluginConfiguration Configuration(PluginRuntimeEntry entry)=>new(hostSettings(),entry.Installed.Preference.Values.ToDictionary(p=>p.Key,p=>p.Value.Clone()));
    private async Task Start(PluginRuntimeEntry entry){
        if(closed||entry.Session!=null)return;
        if(entry.Installed.Manifest.ApiVersion!=PluginApi.Version||Version.Parse(hostVersion.Split('-')[0])<Version.Parse(entry.Installed.Manifest.MinimumHostVersion.Split('-')[0])){entry.Status="插件与当前主程序不兼容";entry.Failed=true;Raise();return;}
        entry.ConfigurationPending=false;entry.MissingTicks=0;entry.TargetInstalled=null;entry.Status="正在启动";Raise();
        var session=new PluginSession(dispatcher,entry.Installed,Receive,Fault);entry.Session=session;
        Lifecycle?.Invoke("worker-start",entry.Installed.Manifest.Id);
        try{await session.StartAsync(Configuration(entry),executable);}catch(Exception error){Fault(session,"插件启动失败 · "+error.GetBaseException().Message);}
    }
    private async Task Stop(PluginRuntimeEntry entry){
        SetMountPending(entry, false);
        var session=entry.Session;entry.Session=null;UpdateBroadcasts();if(session==null)return;
        retiringSessions++;Release(session);try{await session.DisposeAsync();}finally{retiringSessions--;}
    }
    private void UpdateBroadcasts()=>broadcasts=entries.Select(e=>e.Session).Where(s=>s is {Ready:true}).Cast<PluginSession>().ToArray();
    private void Raise(){UpdateWakeTimer();if(!closed)Changed?.Invoke(this,EventArgs.Empty);}
    private void Release(PluginSession session){if(presenter!=session)return;Lifecycle?.Invoke("release",session.Installed.Manifest.Id);presenter=null;Constraints=PresentationConstraints.None;PresentationChanged?.Invoke(this,EventArgs.Empty);}
    private async void Fault(PluginSession session,string message){
        await operations.WaitAsync();try{
            var entry=entries.FirstOrDefault(e=>e.Session==session);if(entry==null||closed)return;
            await RecordRecoveryAsync(entry,session.ProcessId,message);
            entry.Status=message.Length>500?message[..500]:message;entry.Failed=true;await Stop(entry);Raise();
            if(entry.Installed.Preference.PreviousVersion==null||closed)return;
            var failedVersion=entry.Installed.Manifest.Version;
            var previous=await store.RollbackAsync(entry.Installed);if(previous!=null&&!closed){entry.RecoveryNotice=$"已因异常从 {failedVersion} 回退至 {previous.Manifest.Version}（详见插件故障日志）";entry.Installed=previous;entry.Failed=false;await Start(entry);Raise();}
        }catch(Exception error){System.Diagnostics.Trace.WriteLine("Plugin recovery: "+error.GetBaseException().Message);}finally{operations.Release();}
    }
    // Capture the original failure before rollback overwrites the current UI
    // status. Write only on faults, off the dispatcher; never log packet payloads.
    private async Task RecordRecoveryAsync(PluginRuntimeEntry entry,int? processId,string reason){
        var line=JsonSerializer.Serialize(new{At=DateTimeOffset.Now,Plugin=entry.Installed.Manifest.Id,Version=entry.Installed.Manifest.Version,RollbackVersion=entry.Installed.Preference.PreviousVersion,ProcessId=processId,Reason=reason.Length>500?reason[..500]:reason});
        try{await Task.Run(async()=>{await recoveryWrites.WaitAsync();try{
            Directory.CreateDirectory(Path.GetDirectoryName(recoveryLog)!);
            if(File.Exists(recoveryLog)&&new FileInfo(recoveryLog).Length>262144)File.Move(recoveryLog,recoveryLog+".previous",true);
            await File.AppendAllTextAsync(recoveryLog,line+Environment.NewLine);
        }finally{recoveryWrites.Release();}});}catch(Exception error){System.Diagnostics.Trace.WriteLine("Plugin fault logging: "+error.GetBaseException().Message);}
    }
    private void SetMountPending(PluginRuntimeEntry entry, bool pending)
    {
        if (entry.MountPending == pending) return;
        entry.MountPending = pending;
        if (!pending && !WaitingForMount) MountWaitEnded?.Invoke();
    }
    private async Task Receive(PluginSession session,PluginPacket packet){
        var entry=entries.FirstOrDefault(e=>e.Session==session);if(entry==null||closed)return;
        try{switch(packet.Type){
            case "ready":Lifecycle?.Invoke("ready",entry.Installed.Manifest.Id);entry.Status="已启用";if(entry.ConfigurationPending)ConfigureEntry(entry);UpdateBroadcasts();if(lastSnapshot!=null)session.Send(PluginPacket.Create("snapshot",lastSnapshot));Raise();break;
            case "pong":break;
            case "presentation-stage":
                var stage = packet.Read<string>();
                if (stage is not ("published" or "connected" or "mounted" or "disconnected" or "offline")) break;
                SetMountPending(entry, stage is "connected" or "mounted");
                Lifecycle?.Invoke("surface-" + stage,entry.Installed.Manifest.Id);
                break;
            case "target-availability":var targetInstalled=packet.Read<bool>();if(entry.TargetInstalled!=targetInstalled){entry.TargetInstalled=targetInstalled;Raise();}break;
            case "status":var status=packet.Read<PluginRuntimeStatus>().Text;if(status.Length>500)throw new InvalidDataException("插件状态过长。");if(entry.Status!=status){entry.Status=status;Raise();}break;
            case "acquire":
                SetMountPending(entry, false);
                if(retiringSessions>0||(presenter!=null&&presenter!=session)){session.Reply(packet.RequestId,false,"呈现位置由其它插件使用。");break;}
                var requested=packet.Read<PresentationRequest>().Constraints;
                if(((int)requested&~255)!=0){session.Reply(packet.RequestId,false,"不支持的呈现限制。");break;}
                presenter=session;Constraints=requested;PresentationChanged?.Invoke(this,EventArgs.Empty);session.Reply(packet.RequestId,true);if(lastQuestion!=null)session.Send(PluginPacket.Create("question",lastQuestion));Raise();break;
            case "release":SetMountPending(entry, false);Release(session);Raise();break;
            case "icon":
                var bytes=Convert.FromBase64String(packet.Read<IconMessage>().PngBase64);
                if(bytes.Length>65536||bytes.Length<24||!bytes.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}))break;
                var width=System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16,4));var height=System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20,4));if(width>256||height>256)break;
                using(var input=new MemoryStream(bytes)){var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.StreamSource=input;image.DecodePixelWidth=64;image.EndInit();image.Freeze();entry.Icon=image;entry.NativeIconPng=bytes;}Raise();break;
            case "migrate-values":
                foreach(var pair in packet.Read<Dictionary<string,JsonElement>>())if(!entry.Installed.Preference.Values.ContainsKey(pair.Key)&&entry.Installed.Manifest.Settings.Any(s=>s.Key==pair.Key))entry.Installed.Preference.Values[pair.Key]=pair.Value.Clone();
                await store.UpdateAsync(entry.Installed);Raise();break;
            case "disable":await EnableAsync(entry,false);break;
            case "fault":Fault(session,"插件异常 · "+packet.Read<PluginRuntimeStatus>().Text);break;
            default:await hostRequest(session,packet);break;
        }}catch(Exception error){
            var action = packet.Type switch {
                "provider" or "menu" or "settings" or "open-notice" or "mute-notice" or "acquire" or "release" => packet.Type,
                _ => "other"
            };
            Lifecycle?.Invoke("error-" + action, entry.Installed.Manifest.Id);
            if(packet.RequestId!=null)session.Reply(packet.RequestId,false,error.GetBaseException().Message);
            else Fault(session,"插件消息无效 · "+action+" · "+error.GetBaseException().Message);
        }
    }
    internal void BroadcastSnapshot(string json){lastSnapshot=json;var sessions=broadcasts;if(sessions.Length==0)return;var packet=PluginPacket.Create("snapshot",json);foreach(var session in sessions)session.Send(packet);}
    // The first presenter may apply settings while a second worker is still connecting.
    // Sending to a null pipe would be interpreted as a fault and roll back a valid package.
    private void ConfigureEntry(PluginRuntimeEntry entry)
    {
        if (entry.Session is not { } session) return;
        if (!session.Ready) { entry.ConfigurationPending = true; return; }
        entry.ConfigurationPending = false;
        session.Send(PluginPacket.Create("configure",Configuration(entry)));
    }
    internal void Configure(){foreach(var entry in entries)ConfigureEntry(entry);}
    internal bool Notice(PluginNotice notice)=>presenter?.Send(PluginPacket.Create("notice",notice))==true;
    private QuestionRequest? lastQuestion;
    internal void Question(string? id,string? text){lastQuestion=new(id,text);presenter?.Send(PluginPacket.Create("question",lastQuestion));}
    internal void DisablePresenter(){var entry=entries.FirstOrDefault(e=>e.Session==presenter);if(entry!=null)_=EnableAsync(entry,false);}
    internal void Close(){closed=true;wakeTimer?.Stop();presenter=null;Constraints=PresentationConstraints.None;broadcasts=[];foreach(var entry in entries)entry.Session?.RequestStop();}
}
