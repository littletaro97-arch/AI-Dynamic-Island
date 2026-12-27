using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Windows.Threading;
using Island.PluginContracts;
namespace YoyoClawCompanion.Plugins;

internal sealed class PluginSession : IAsyncDisposable {
    private readonly Dispatcher dispatcher;
    private readonly InstalledPlugin installed;
    private readonly Func<PluginSession,PluginPacket,Task> receive;
    private readonly Action<PluginSession,string> fault;
    private readonly CancellationTokenSource lifetime=new();
    private PluginPipe? pipe;
    private Process? process;
    private NamedPipeServerStream? server;
    private Task? reader,watchdog;
    private long lastPong;
    private volatile bool stopping,faulted;
    private int dispatchCount;
    internal bool Ready {get;private set;}
    internal int? ProcessId=>process?.Id;
    internal InstalledPlugin Installed=>installed;
    internal PluginSession(Dispatcher dispatcher,InstalledPlugin installed,Func<PluginSession,PluginPacket,Task> receive,Action<PluginSession,string> fault){this.dispatcher=dispatcher;this.installed=installed;this.receive=receive;this.fault=fault;}
    internal async Task StartAsync(PluginConfiguration configuration,string executable){
        await Task.Run(()=>PluginStore.VerifyFiles(installed.Directory,installed.Manifest));
        var name="AI.DynamicIsland.Plugin."+Environment.ProcessId+"."+Guid.NewGuid().ToString("N");
        server=new(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        var start=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,WorkingDirectory=AppContext.BaseDirectory};
        foreach(var argument in new[]{"--plugin-worker",installed.Directory,name,Environment.ProcessId.ToString()})start.ArgumentList.Add(argument);
        process=new(){StartInfo=start,EnableRaisingEvents=true};process.Exited+=(_,_)=>Fail("插件工作进程已退出。");
        if(!process.Start())throw new InvalidOperationException("无法启动插件工作进程。");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);timeout.CancelAfter(TimeSpan.FromSeconds(8));
        await server.WaitForConnectionAsync(timeout.Token);pipe=new(server);lastPong=Environment.TickCount64;
        if(!Send(PluginPacket.Create("initialize",configuration)))throw new IOException("无法初始化插件连接。");
        reader=ReadLoop();watchdog=Watchdog();
    }
    internal bool Send(PluginPacket packet){if(stopping)return false;var accepted=pipe?.Send(packet)==true;if(!accepted)Fail("插件消息队列已满或连接中断。");return accepted;}
    internal bool Reply(string? id,bool success,string? text=null)=>Send(PluginPacket.Create("reply",new RpcReply(success,text),id));
    private async Task ReadLoop(){
        try{while(!lifetime.IsCancellationRequested){var packet=await pipe!.ReadAsync(lifetime.Token);lastPong=Environment.TickCount64;if(packet.Type=="ready")Ready=true;
            if(packet.Type=="pong")continue;
            if(Interlocked.Increment(ref dispatchCount)>64){Fail("插件消息过多，已暂停工作进程。");return;}
            _ = dispatcher.BeginInvoke(async()=>{try{if(!stopping)await receive(this,packet);}finally{Interlocked.Decrement(ref dispatchCount);}});}}
        catch(Exception error){if(!stopping)Fail("插件连接已中断 · "+error.GetBaseException().Message);}
    }
    private async Task Watchdog(){
        var deadline=new PluginHeartbeatDeadline(Environment.TickCount64);
        try{while(!lifetime.IsCancellationRequested){await Task.Delay(2000,lifetime.Token);if(deadline.Expired(Environment.TickCount64,Volatile.Read(ref lastPong))){Fail("插件未响应，已恢复普通灵动岛。");return;}Send(new("ping"));}}
        catch(OperationCanceledException){}
    }
    private void Fail(string message){if(stopping||faulted)return;faulted=true;dispatcher.BeginInvoke(()=>{if(!stopping)fault(this,message);});}
    public async ValueTask DisposeAsync(){
        if(stopping)return;stopping=true;Ready=false;
        pipe?.Send(new("shutdown"));
        if(process!=null)try{using var timeout=new CancellationTokenSource(2000);await process.WaitForExitAsync(timeout.Token);}catch{try{if(!process.HasExited)process.Kill(entireProcessTree:true);await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2));}catch{}}
        lifetime.Cancel();if(pipe!=null)await pipe.DisposeAsync();else server?.Dispose();process?.Dispose();
        // Do not await reader from its own dispatched callback; disposal has already stopped the pipe.
    }
    internal void RequestStop() { stopping=true;Ready=false;pipe?.Send(new("shutdown"));lifetime.Cancel(); }
    internal void Terminate(){stopping=true;lifetime.Cancel();try{if(process is {HasExited:false})process.Kill(entireProcessTree:true);}catch{}server?.Dispose();}
}
