using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using MagicStatusbarAdapter;

class Program
{
    static bool detailed;
    static (string Label,string Value,string Short) ReadStatus(DateTime now) =>
        ("时钟",now.ToString(detailed?"HH:mm:ss":"HH:mm"),now.ToString("HH:mm"));

    [STAThread] static int Main(string[] args)
    {
        if (args is ["--check"]) {
            var lib=NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory,"MagicBarLayout.dll"));
            foreach(var name in new[]{"StartLayoutWatch","ReadCachedLayout","StopLayoutWatch","RefreshLayout","SetWatchActive","ReadBarLayout"})
                NativeLibrary.GetExport(lib,name);
            NativeLibrary.Free(lib);
            var now=new DateTime(2026,1,1,13,17,22);
            var first=ReadStatus(now); detailed=true;
            if(first.Value!=ReadStatus(now).Short || first.Value==ReadStatus(now).Value)return 1;
            Console.WriteLine("Layout exports and status formats OK");return 0;
        }
        if(args is not ["--show"]){Console.WriteLine("Choose --check or --show");return 2;}
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        using var clock=new Timer{Interval=1000};
        MagicAdapter? view=null;
        long bar=0;
        string last="";
        async void Quit(){
            clock.Stop();view?.Stop();await Task.Delay(200);Application.ExitThread();
        }
        clock.Tick+=(_,_)=>{
            var next=MagicAdapter.FindToolbar();
            if(next!=bar){
                view?.Stop(); view=null; bar=next; last="";return;
            }
            if(bar==0)return;
            view??=new MagicAdapter(_=>detailed=!detailed,()=>{},Quit,
                _=>Task.FromResult<string?>("无通知来源"),bar,(_,_,_)=>Quit(),(_,_,_)=>Task.CompletedTask);
            var s=ReadStatus(DateTime.Now);
            if(last!=s.Value){view.UpdateStatus(s.Label,s.Value,s.Short);last=s.Value;}
        };
        clock.Start();Application.Run();return 0;
    }
}
