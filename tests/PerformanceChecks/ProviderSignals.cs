using System.Diagnostics;
using System.IO;
using System.Text.Json;
using YoyoClawCompanion.Services;

partial class Program
{
    // Opt-in read-only local polling. Never print payloads or trigger network quota refresh.
    static void PairedPoll()
    {
        using var proc = Process.GetCurrentProcess();
        var fast = new PaginatedCodexObserver(ProductPaths.CodexHome);
        var full = new PaginatedCodexObserver(ProductPaths.CodexHome);
        var timer = Stopwatch.StartNew();
        int differences = 0;
        for (int i=0; i<61; i++)
        {
            int delay = (int)(2000*i-timer.ElapsedMilliseconds);
            if (delay>0) Thread.Sleep(delay);
            Set(full,"window",null);
            (CodexSignal result, double cpu, double ms) Read(PaginatedCodexObserver reader)
            {
                var before=proc.TotalProcessorTime;
                var watch=Stopwatch.StartNew();
                var signal=reader.Read();
                if (!reader.Status.StartsWith("分页数据库只读")) throw new IOException("local observer unavailable");
                return (signal,(proc.TotalProcessorTime-before).TotalMilliseconds,watch.Elapsed.TotalMilliseconds);
            }
            var first = Read(i%2==0 ? full : fast);
            var second = Read(i%2==0 ? fast : full);
            var (a,b) = i%2==0 ? (first,second) : (second,first);
            bool same = a.result.Pending==b.result.Pending && a.result.Completions.SequenceEqual(b.result.Completions)
                && full.ActiveTurns==fast.ActiveTurns && full.QuestionCount==fast.QuestionCount;
            if (!same) differences++;
            Console.WriteLine(FormattableString.Invariant($"{i},{a.cpu:F3},{b.cpu:F3},{a.ms:F3},{b.ms:F3},{fast.UsedWindow},{same}"));
        }
        Console.WriteLine($"differences={differences}");
    }

    static void PollCost()
    {
        using var process = Process.GetCurrentProcess();
        using var codex = new CodexStatusService();
        using var wb = new WorkBuddyStatusService();
        using var deep = new DeepSeekStatusService();
        var office = new OfficeAssistantReader();
        var quota = new YoyoQuotaService();
        var presence = ApplicationLocator.CaptureProviderPresence();
        Console.WriteLine($"running codex={presence.Codex} wb={presence.WorkBuddy} yoyo={presence.Yoyo} deep={presence.DeepSeek} doubao={presence.DoubaoProcesses} qwen={presence.QwenProcesses}");
        void Measure(string name, Action poll)
        {
            poll();
            const int count = 16;
            var before = GC.GetTotalAllocatedBytes(true);
            var watch = Stopwatch.StartNew();
            var start = process.TotalProcessorTime;
            for (int i = 0; i < count; i++) poll();
            var cpu = process.TotalProcessorTime - start;
            Console.WriteLine($"{name} calls={count} CPUms={cpu.TotalMilliseconds:F2} elapsedMs={watch.Elapsed.TotalMilliseconds:F2} bytes={(GC.GetTotalAllocatedBytes(true)-before)/count}");
        }
        Measure("shared-including-Doubao", () => presence = ApplicationLocator.CaptureProviderPresence());
        Measure("Qwen", () => office.ReadQwen(presence));
        Measure("YOYO-local-quota", () => quota.Read());
        Measure("DSH", () => deep.ReadAsync(null,presence.DeepSeek).GetAwaiter().GetResult());
        Measure("WorkBuddy-status", () => wb.ReadAsync(presence.WorkBuddy).GetAwaiter().GetResult());
        Measure("Codex-status", () => codex.ReadAsync(true,false,presence.Codex).GetAwaiter().GetResult());
    }

    static void WorkBuddyLoad()
    {
        if (Environment.GetEnvironmentVariable("WORKBUDDY_CONFIG_DIR") is not { } path ||
            !File.Exists(Path.Combine(path,"projects","fixture-0.jsonl"))) throw new InvalidOperationException("Synthetic fixture required");
        using var service = new WorkBuddyStatusService();
        using var proc = Process.GetCurrentProcess();
        var baseline = GC.GetTotalAllocatedBytes(true);
        var watch = Stopwatch.StartNew();
        var data = service.ReadAsync(true).GetAwaiter().GetResult();
        watch.Stop();
        proc.Refresh();
        Console.WriteLine($"WB available={data.DataAvailable} pending={data.RequiresConfirmation} alloc={GC.GetTotalAllocatedBytes(true)-baseline} private={proc.PrivateMemorySize64} ws={proc.WorkingSet64} ms={watch.ElapsedMilliseconds}");
    }
    static void ProviderSignals(bool live)
    {
        Assert(ApplicationLocator.IsWorkBuddyImage("WorkBuddy-app.exe"), "current WorkBuddy process");
        Assert(ApplicationLocator.IsWorkBuddyImage("workbuddy.EXE"), "legacy launcher");
        Assert(!ApplicationLocator.IsWorkBuddyImage("WorkBuddy-Shift.exe"), "exclude unrelated WorkBuddy helpers");
        var capture = ApplicationLocator.CaptureProviderPresence();
        if (live)
        {
            Console.WriteLine($"Codex={capture.Codex} WB={capture.WorkBuddy} DSH={capture.DeepSeek} Doubao={capture.DoubaoProcesses} Qwen={capture.QwenProcesses}");
            var qwen = new OfficeAssistantReader().ReadQwen(capture);
            Console.WriteLine(JsonSerializer.Serialize(qwen));
            Console.WriteLine($"Launcher={Path.GetFileName(ApplicationLocator.FindWorkBuddyExecutable(null))}");
            using var codex = new CodexStatusService();
            var recent = Call(codex, "RecentLimits");
            Console.WriteLine($"Local Codex limits={recent}");
            return;
        }
        var root = Path.Combine(Path.GetTempPath(), "island-signals-" + Guid.NewGuid().ToString("N"));
        var logs = Directory.CreateDirectory(Path.Combine(root,"sessions")).FullName;
        var prior = Environment.GetEnvironmentVariable("CODEX_HOME");
        try
        {
            Environment.SetEnvironmentVariable("CODEX_HOME",root);
            var now = DateTimeOffset.UtcNow;
            string Sample(string id, int age, int reset) => JsonSerializer.Serialize(new {
                timestamp = now.AddSeconds(-age), type = "event_msg", payload = new {
                    type = "token_count", rate_limits = new { limit_id = id, primary = new {
                        window_minutes = 10080, used_percent = 40, resets_at = now.AddSeconds(reset).ToUnixTimeSeconds() } } } });
            var log = Path.Combine(logs,"rollout-test.jsonl");
            File.WriteAllLines(log, [Sample("other",0,300), Sample("codex",600,300), Sample("codex",0,-1)]);
            using var service = new CodexStatusService();
            Assert(Call(service,"RecentLimits") == null,"reject expired, stale and unrelated quotas");
            File.AppendAllText(log, Sample("codex",0,300)+Environment.NewLine);
            var result = Call(service,"RecentLimits");
            Assert(result?.GetType().GetProperty("Weekly")?.GetValue(result) is 60, "latest weekly quota from local event");
            Assert(result?.GetType().GetProperty("FiveHour")?.GetValue(result) == null,"no invented hourly quota");
        }
        finally
        {
            Environment.SetEnvironmentVariable("CODEX_HOME",prior);
            Directory.Delete(root,true);
        }
    }
}
