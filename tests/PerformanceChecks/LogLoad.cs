using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using YoyoClawCompanion.Services;

partial class Program
{
    static void LogLoad(string output)
    {
        var path=output+"."+Guid.NewGuid().ToString("N")+".jsonl";
        string[] markers=["task_started","task_complete","turn_aborted"];
        var line="{\"body\":\""+new string('a',4060)+"\"}";
        using(var writer=new StreamWriter(path,false,new UTF8Encoding(false))){
            for(int i=0;i<1024;i++)writer.WriteLine(line);
            writer.WriteLine("task_started");
        }
        using var proc=Process.GetCurrentProcess();
        var start=proc.TotalProcessorTime;
        var clock=Stopwatch.StartNew();
        var alloc=GC.GetTotalAllocatedBytes(true);
        // Successive polls can run on different pool threads. Keep each worker alive between reads.
        using var barrier=new Barrier(5);
        using var stop=new ManualResetEventSlim();
        var workers=Enumerable.Range(0,4).Select(id=>new Thread(()=>{
            barrier.SignalAndWait();
            for(int i=0;i<24;i++){
                if(i%4==id){
                    foreach(var cap in new[]{1048576,4194304}){
                        if(JsonLineTailReader.Read(path,cap,markers).Single()!="task_started")
                            throw new Exception("Lost lifecycle marker");
                    }
                }
                barrier.SignalAndWait();
            }
            stop.Wait();
        })).ToArray();
        foreach(var t in workers)t.Start();
        for(int i=0;i<=24;i++)barrier.SignalAndWait();
        proc.Refresh();
        var sample=new{priv=proc.PrivateMemorySize64/1048576d,ws=proc.WorkingSet64/1048576d,
            bytes=GC.GetTotalAllocatedBytes(true)-alloc,cpu=(proc.TotalProcessorTime-start).TotalMilliseconds,ms=clock.Elapsed.TotalMilliseconds};
        stop.Set();foreach(var t in workers)t.Join();
        File.WriteAllText(output,JsonSerializer.Serialize(sample));
        try{
            var exact="task_complete"+new string('x',262144-13);
            File.WriteAllText(path,new string('x',262145)+"task_started\n"+exact+"\r\n"+"task_started 中文\nturn_aborted");
            var cursor=new JsonLineCursor();
            Assert(cursor.Read(path,4194304,markers).SequenceEqual(new[]{exact,"task_started 中文","turn_aborted"}),"oversize skipped, max length CRLF, multibyte and unfinished tail preserved");
            File.AppendAllText(path," done\n");
            Assert(cursor.Read(path,4194304,markers).Single()=="turn_aborted done","unfinished record reread on append");
            File.WriteAllText(path,new string('x',1000)+"task_started"+new string('x',500000)+"\ntask_complete\n");
            Assert(JsonLineTailReader.Read(path,500100,markers).Single()=="task_complete","leading partial record skipped");
        }finally{File.Delete(path);}
    }
}
