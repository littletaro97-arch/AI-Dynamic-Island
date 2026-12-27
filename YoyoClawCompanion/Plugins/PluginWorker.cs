using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Island.PluginContracts;
namespace YoyoClawCompanion.Plugins;

internal sealed class PluginWorker : IPluginContext {
    private readonly Dispatcher dispatcher;
    private readonly string directory,pipeName;
    private readonly int parentPid;
    private readonly CancellationTokenSource lifetime=new();
    private readonly ConcurrentDictionary<string,TaskCompletionSource<RpcReply>> pending=new();
    private PluginPipe? pipe;
    private IIslandPlugin? plugin;
    private bool stopping;
    public PluginConfiguration Configuration {get;private set;}=new("{}",new());
    internal PluginWorker(Dispatcher dispatcher,string directory,string pipeName,int parentPid){this.dispatcher=dispatcher;this.directory=directory;this.pipeName=pipeName;this.parentPid=parentPid;}
    internal async Task RunAsync(){
        try{
            using var parent=Process.GetProcessById(parentPid);if(parent.HasExited)return;
            _ = Task.Run(async()=>{try{await parent.WaitForExitAsync(lifetime.Token);lifetime.Cancel();}catch(OperationCanceledException){}catch{}});
            var manifest=JsonSerializer.Deserialize<PluginManifest>(await File.ReadAllTextAsync(Path.Combine(directory,"plugin.json")),PluginApi.Json)??throw new InvalidDataException("Missing plugin manifest");
            if(manifest.ApiVersion!=PluginApi.Version)throw new InvalidDataException("Unsupported plugin API");
            await Task.Run(()=>PluginStore.VerifyFiles(directory,manifest));
            var client=new NamedPipeClientStream(".",pipeName,PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
            await client.ConnectAsync(8000,lifetime.Token);pipe=new(client);
            var first=await pipe.ReadAsync(lifetime.Token);if(first.Type!="initialize")throw new InvalidDataException("Invalid handshake");Configuration=first.Read<PluginConfiguration>();
            await dispatcher.InvokeAsync(()=>{
                var assembly=Assembly.LoadFrom(Path.Combine(directory,manifest.EntryAssembly));
                plugin=Activator.CreateInstance(assembly.GetType(manifest.EntryType,true)!) as IIslandPlugin??throw new InvalidDataException("Plugin entry does not implement API");
                plugin.Start(this);plugin.Configure(Configuration);Send(new("ready"));
            });
            while(!lifetime.IsCancellationRequested){
                var packet=await pipe.ReadAsync(lifetime.Token);
                if(packet.Type=="reply"&&packet.RequestId!=null){if(pending.TryRemove(packet.RequestId,out var wait))wait.TrySetResult(packet.Read<RpcReply>());continue;}
                if(packet.Type=="shutdown")break;
                await dispatcher.InvokeAsync(()=>{
                    if(stopping||plugin==null)return;
                    switch(packet.Type){
                        case "ping":Send(new("pong"));break;
                        case "configure":Configuration=packet.Read<PluginConfiguration>();plugin.Configure(Configuration);break;
                        case "snapshot":plugin.Update(packet.Read<string>());break;
                        case "notice":plugin.Notify(packet.Read<PluginNotice>());break;
                        case "question":plugin.Question(packet.Read<QuestionRequest>());break;
                    }
                });
            }
        }catch(OperationCanceledException) when(lifetime.IsCancellationRequested){}
        catch(Exception error){
            Send(PluginPacket.Create("fault",new PluginRuntimeStatus(error.GetBaseException().Message)));
            if(pipe!=null)await pipe.FinishWritesAsync();
        }
        finally{
            stopping=true;lifetime.Cancel();foreach(var wait in pending.Values)wait.TrySetCanceled();
            if(plugin!=null)try{await (await dispatcher.InvokeAsync(()=>plugin.StopAsync())).WaitAsync(TimeSpan.FromSeconds(2));}catch{}
            if(pipe!=null)await pipe.DisposeAsync();
            await dispatcher.InvokeAsync(()=>System.Windows.Application.Current.Shutdown());
        }
    }
    private void Send(PluginPacket packet){if(pipe?.Send(packet)!=true&&!stopping)lifetime.Cancel();}
    private async Task<RpcReply> Request<T>(string type,T value){
        if(pending.Count>=32)throw new InvalidOperationException("Too many plugin requests");
        var id=Guid.NewGuid().ToString("N");var wait=new TaskCompletionSource<RpcReply>(TaskCreationOptions.RunContinuationsAsynchronously);pending[id]=wait;
        try{Send(PluginPacket.Create(type,value,id));return await wait.Task.WaitAsync(TimeSpan.FromSeconds(15),lifetime.Token);}finally{pending.TryRemove(id,out _);}
    }
    public async Task<bool> AcquirePresentationAsync(PresentationConstraints constraints)=>(await Request("acquire",new PresentationRequest(constraints))).Success;
    public void ReleasePresentation()=>Send(new("release"));
    public void ReportPresentationStage(string stage) => Send(PluginPacket.Create("presentation-stage", stage));
    public void SetStatus(string text)=>Send(PluginPacket.Create("status",new PluginRuntimeStatus(text)));
    public void SetTargetAvailability(bool installed)=>Send(PluginPacket.Create("target-availability",installed));
    public void InitializeSettings(Dictionary<string,JsonElement> values)=>Send(PluginPacket.Create("migrate-values",values));
    public void SetIcon(byte[] png){if(png.Length<=65536)Send(PluginPacket.Create("icon",new IconMessage(Convert.ToBase64String(png))));}
    public void OpenProvider(string name)=>Send(PluginPacket.Create("provider",new ProviderRequest(name)));
    public void OpenSettings()=>Send(new("settings"));
    public void OpenContextMenu(string selected,int x,int y)=>Send(PluginPacket.Create("menu",new MenuRequest(selected,x,y)));
    public async Task<string?> OpenNotificationAsync(string appId){var reply=await Request("open-notice",new NoticeOpenRequest(appId));return reply.Success?null:reply.Text??"无法打开来源应用，请使用原系统通知或手动打开应用。";}
    public async Task IgnoreNotificationAsync(string appId,string title,string source){var reply=await Request("mute-notice",new NoticeMuteRequest(appId,title,source));if(!reply.Success)throw new InvalidOperationException(reply.Text??"未能保存屏蔽设置，请重试。");}
    public void Disable()=>Send(new("disable"));
}
