using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows.Threading;
using CommunityStatusbarAdapter;
using Magic.ToolbarExtension;

// Each run is a fresh STA process. Exercise the real native provider, never the
// user's extension registry, layout, host process, or settings.
internal static class SessionBench
{
    internal static void Run(int rounds, bool settle)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        var task = Exercise(rounds, settle);
        var frame = new DispatcherFrame();
        task.GetAwaiter().OnCompleted(() => frame.Continue = false);
        Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
    }

    private static async Task Exercise(int rounds, bool settle)
    {
        using var self = Process.GetCurrentProcess();
        var folder = Path.Combine(Path.GetTempPath(), "adi-session-" + Guid.NewGuid().ToString("N"));
        var host = new NativeCommunityHost(self.Id, self.StartTime.ToFileTimeUtc(), "test");
        var context = new FixtureContext();
        var plugin = new CommunityViewPlugin();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        void Set(string name, object value) => typeof(CommunityViewPlugin).GetField(name, flags)!.SetValue(plugin, value);
        Task Call(string name, params object[] arguments) =>
            (Task)typeof(CommunityViewPlugin).GetMethod(name, flags)!.Invoke(plugin, arguments)!;
        typeof(CommunityViewPlugin).GetMethod("Attach", flags)!.Invoke(plugin, [context]);
        Set("extensionRoot", folder);
        var watch = Stopwatch.StartNew();
        void Measure(string stage, int round)
        {
            self.Refresh();
            Console.WriteLine(JsonSerializer.Serialize(new {stage, round, ms = watch.ElapsedMilliseconds,
                priv = self.PrivateMemorySize64 / 1048576d, ws = self.WorkingSet64 / 1048576d,
                handles = self.HandleCount, cpu = self.TotalProcessorTime.TotalMilliseconds,
                allocated = GC.GetTotalAllocatedBytes(), managed = GC.GetTotalMemory(false)}));
        }
        try
        {
            for (int i = 0; i <= rounds; ++i)
            {
                context.Stages.Clear();
                await Call("CheckNativeAsync", host);
                plugin.Update(JsonSerializer.Serialize(new {updatedAt = DateTimeOffset.Now,
                    codex = new {running = true, weeklyRemainingPercent = 60},
                    workBuddy = new {running = true, credits = 12.2}}));
                await using (var client = await ToolbarHostClient.ConnectAsync(Path.Combine(folder, "ai-dynamic-island.status", "manifest.json")))
                {
                    var deadline = Environment.TickCount64 + 4000;
                    while (client.Latest?.Content.Segments.Length != 2 && Environment.TickCount64 < deadline) await Task.Delay(10);
                    if (client.Latest?.Content.Segments.Length != 2 || !await client.SetStateAsync(true, true) ||
                        !await client.SetStateAsync(true, false) || context.Acquires != i+1 || context.Releases != i)
                        throw new Exception("Incorrect mounted state or missing content");
                    await Task.Delay(150);
                    if (!context.Stages.SequenceEqual(["published", "connected", "mounted"]))
                        throw new Exception("Missing presentation progress: " + string.Join(",", context.Stages));
                    Measure("mounted", i);
                    if (i % 2 == 0 && !await client.SetStateAsync(false, false)) throw new Exception("Unmount failed");
                }
                if (settle) await Task.Delay(60); // Paired measurements separate normal EOF from the teardown race.
                await Call("StopNativeAsync");
                if (context.Releases != i+1) throw new Exception("Expected one release per generation");
                if (i == rounds) break;
                Measure("before-probe", i);
                bool installed = await Task.Run(() => NativeCommunityEnvironment.Installed() || SeelenEnvironment.Installed());
                Measure(installed ? "installed" : "absent", i);
                await Task.Delay(100);
            }
        }
        finally
        {
            await plugin.StopAsync();
            if (Directory.Exists(folder) && !Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Any())
            {
                var child = Path.Combine(folder, "ai-dynamic-island.status");
                if (Directory.Exists(child)) Directory.Delete(child);
                Directory.Delete(folder);
            }
        }
        Measure("complete", rounds);
        // Diagnostic only, outside measured phases and never in the application.
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        Measure("diagnostic", rounds);
    }
}
