using System.Net.Http;
using System.Reflection;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using CommunityStatusbarAdapter;
using Island.PluginContracts;
using MagicStatusbarAdapter;

internal static class Program
{
    private static int checks;
    static void Check(bool condition, string name) { if (!condition) throw new Exception(name); checks++; Console.WriteLine("PASS " + name); }
    static string Render(StatusModel model, bool enabled = true) => JsonSerializer.Serialize(ToolbarPayload.Build(model, key => "C:\\actions\\" + key + ".lnk", 700, enabled));
    [STAThread] static void Main(string[] args) {
        if (args is ["--sessions", var count, ..]) { SessionBench.Run(int.Parse(count), args.Contains("--settle")); return; }
        Run(args).GetAwaiter().GetResult();
    }
    private static async Task Run(string[] args)
    {
        var now = DateTimeOffset.Now;
        var signals = JsonSerializer.Serialize(new {
            updatedAt = now, codex = new { running = true, weeklyRemainingPercent = 60 },
            workBuddy = new { running = true, credits = 12.2 }, deepSeek = new { IsRunning = true, Available = true, State = "idle" },
            doubao = new { running = true, foreground = true }, qwen = new { running = true, busy = true }
        });
        var sample = new StatusModel();
        sample.Apply(StatusModel.Parse(signals,now,includeOffice:true),now);
        var items = NativeToolbarPayload.Build(sample,700,_=>"").Segments;
        Check(items.Length == 5 && items[0].Runs[1].Text.Trim()=="周60%", "weekly-only limit carries period");
        Check(items[2].Runs.Single().Text.Trim() == "DSH 空闲" && !items[2].Runs.Single().Bold, "DSH has CJK rounding allowance");
        Check(items[3].ClickAction=="doubao" && items[3].Runs.Single().Text.Trim()=="豆包 前台", "Doubao window state");
        Check(items[4].ClickAction=="qwen" && items[4].Runs.Single().Text.Trim()=="千问 生成中", "Qwen stream state");
        Check(items[1].Runs[1].Bold, "numeric weights retained");
        sample.Apply(new([new("千问办公","在线","在线","online",null)],null),now);
        Check(NativeToolbarPayload.Build(sample,700,_=>"").Segments.Single().Runs.Single().Text.Trim()=="千问 在线","single untrimmed Qwen run");
        Check(StatusModel.Parse(signals,now).Items.Count==3, "legacy consumers do not receive unsupported actions");
        Check(StatusModel.Parse(signals,now.AddMinutes(1),true).Items.All(i=>i.ShortValue=="—"), "stale office signals suppressed");
        var hours = JsonSerializer.Serialize(new {updatedAt=now,codex=new {running=true,fiveHourRemainingPercent=0,weeklyRemainingPercent=98},workBuddy=new{running=true,busy=true}});
        var ordinary = StatusModel.Parse(hours,now,true);
        Check(ordinary.Items[0].ShortValue=="0%", "zero hourly limit wins over weekly fallback");
        Check(ordinary.Items[1].ShortValue=="执行中", "WorkBuddy status remains readable when credit is absent");
        var model = new StatusModel();
        model.Apply(new([new("Codex", "5小时 31%", "31%", "busy", null), new("WorkBuddy", "301.27", "301.27", "idle", null)], null), now);
        var json = Render(model);
        Check(json.Contains("WB") && json.Contains("31%") && json.Contains("301.27"), "native payload preserves quota and compact provider names");
        Check(json.Contains("fontWeight\":700") && json.Contains("#f5c650"), "digits use bold and busy dots use active color");
        Check(json.Contains("@component") && json.Contains("onContextMenu") && !json.Contains("innerHTML"), "native evaluated Button/Group components carry plain data");
        Check(Render(model, false) == "\"\"", "no presentation content before lease");
        model.NewSystemNotice("微信", now, "测试标题", "long \" <script> alert(1) </script>", "n1", "app1");
        var first = model.CurrentNotice!;
        for (var i = 2; i < 32; i++) model.NewSystemNotice("微信", now.AddMilliseconds(i), "测试标题", "body" + i, "n" + i, "app1");
        Check(model.PendingCount == 0 && model.CurrentNotice?.Count == 31 && model.CurrentNotice?.Expires == first.Expires, "shared queue groups same source without extending its round");
        json = Render(model);
        Check(json.Contains("textOverflow\":\"ellipsis") && json.Contains("flexShrink\":0"), "notification source stays fixed while long body truncates");
        Check(json.Contains("mute.lnk") && json.Contains("notice.lnk"), "notice opening and far-right mute remain native actions");
        model.SetCodexQuestion("q1", "等待用户回答", now);
        Check(model.CurrentNotice?.State == "attention" && Render(model).Contains("adi-community-attention 700ms"), "attention preempts queue with CSS opacity flashing");
        Check(!Render(model).Contains("color\":\"#ffffff"), "native text color is inherited instead of hard-coded white");
        model.SetCodexQuestion(null, null, now.AddSeconds(2));
        Check(model.CurrentNotice?.Source == "微信", "answering restores the suspended notification round");

        var seen = new List<string>();
        await using (var relay = new PluginActionRelay(action => { lock (seen) seen.Add(action); return Task.CompletedTask; }))
        {
            Check(await PluginActionRelay.SendAsync(relay.PipeName, relay.Token, "codex"), "current-user authenticated pipe forwards a valid action");
            Check(!await PluginActionRelay.SendAsync(relay.PipeName, new string('0', 64), "codex"), "wrong session token cannot invoke an action");
            Check(!await PluginActionRelay.SendAsync("arbitrary-pipe", relay.Token, "codex"), "unrelated pipe names rejected before connection");
            Check(!await PluginActionRelay.SendAsync(relay.PipeName, relay.Token, "cmd /c calc"), "shell text cannot pass the action validator");
            Check(await PluginActionRelay.SendAsync(relay.PipeName, relay.Token, "notice-" + new string('a', 32)), "message-bound action identifiers supported");
            Check(seen.Count == 2, "rejected actions have no side effects");
            if (args.Length > 0 && !args[0].StartsWith("--", StringComparison.Ordinal))
            {
                var info = new ProcessStartInfo(args[0]) { UseShellExecute = false, CreateNoWindow = true };
                foreach (var value in new[] { "--plugin-action", relay.PipeName, relay.Token, "settings" }) info.ArgumentList.Add(value);
                using var helper = Process.Start(info)!; await helper.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                Check(helper.ExitCode == 0 && seen.Last() == "settings", "real host CLI relays action without entering ordinary single-instance startup");
            }
        }
        var requests = 0;
        await using (var server = new LoopbackBridge(path => { Interlocked.Increment(ref requests); return Task.FromResult<byte[]?>(path == "/state" ? "{\"content\":\"ok\"}"u8.ToArray() : null); }))
        using (var client = new HttpClient { Timeout = TimeSpan.FromSeconds(4) })
        {
            Check((await client.GetAsync(server.Endpoint + "/state")).StatusCode == HttpStatusCode.Unauthorized, "loopback state requires per-session bearer token");
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", server.Token);
            Check((await client.GetAsync(server.Endpoint + "/state")).IsSuccessStatusCode, "authenticated state fetch succeeds");
            client.DefaultRequestHeaders.Add("Origin", "https://attacker.example");
            Check((await client.GetAsync(server.Endpoint + "/state")).StatusCode == HttpStatusCode.Forbidden, "unrelated web origins cannot read status");
            client.DefaultRequestHeaders.Remove("Origin"); client.DefaultRequestHeaders.Add("Origin", "http://tauri.localhost");
            using var response = await client.GetAsync(server.Endpoint + "/state");
            Check(response.Content.Headers.ContentType?.MediaType == "text/plain", "native remote data remains scalar before sandbox parsing");
            Check((await response.Content.ReadAsStringAsync()).Contains("content"), "plain-text transport retains the JSON payload");
            Check(response.Headers.GetValues("Access-Control-Allow-Origin").Single() == "http://tauri.localhost", "CORS is limited to native Tauri origins");
            Check((await client.PostAsync(server.Endpoint + "/state", new StringContent("{}"))).StatusCode == HttpStatusCode.MethodNotAllowed, "HTTP endpoint cannot execute application actions");
            Check((await client.GetAsync(server.Endpoint + "/unknown")).StatusCode == HttpStatusCode.NotFound, "unknown endpoints rejected");
            Check(requests == 3, "auth and method failures never reach the presentation route");
            var root = Path.Combine(Path.GetTempPath(), "CommunityResourceChecks-" + Guid.NewGuid().ToString("N"));
            try
            {
                await ResourceWriter.WriteAsync(root, server.Endpoint, server.Token);
                using var plugin = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(root, "toolbar.json")));
                var data = plugin.RootElement.GetProperty("plugin");
                Check(plugin.RootElement.GetProperty("target").GetString() == "@seelen/fancy-toolbar", "resource targets the standard Seelen toolbar API");
                Check(data.GetProperty("remoteData").GetProperty("island").GetProperty("updateIntervalSeconds").GetInt32() == 1, "native remote data polling uses supported integer interval");
                Check(data.GetProperty("template").GetString()!.Contains("JSON.parse(island"), "template parses scalar transport into unproxied native components");
                Check(!data.GetProperty("template").GetString()!.Contains(server.Token), "template has no credential string interpolation");
                using var theme = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(root, "style.json")));
                Check(!theme.RootElement.TryGetProperty("sharedStyles", out _) && theme.RootElement.GetProperty("styles").EnumerateObject().Count() == 1, "style resource does not replace global theme or shared styles");
                Check(Directory.GetFiles(root).Length == 2 && !File.Exists(Path.Combine(root, "controller.json")), "only native module and scoped style resources; no hidden widget");
                Check(plugin.RootElement.GetProperty("metadata").GetProperty("displayName").GetString() == "AI Dynamic Island", "native module menu has a stable display name");
                var css = theme.RootElement.GetProperty("styles").GetProperty("@seelen/fancy-toolbar").GetString()!;
                Check(css.Contains("adi-community-live-a") && css.Contains("adi-community-live-b") && css.Contains("visibility: hidden"), "cached content expires if native fetches cease");
            }
            finally { Directory.Delete(root, true); }
        }
        var packagesRead = 0;
        IEnumerable<string> Packages() { packagesRead++; return [@"C:\missing", @"C:\registered"]; }
        var sibling = SeelenEnvironment.ResolveCli(@"D:\portable\seelen-ui.exe", Packages, p => p == @"D:\portable\slu.exe");
        Check(sibling == @"D:\portable\slu.exe" && packagesRead == 0, "portable sibling CLI wins without package enumeration");
        var separate = SeelenEnvironment.ResolveCli(@"D:\native-host\seelen-ui.exe", Packages, p => p == @"C:\registered\slu.exe");
        Check(separate == @"C:\registered\slu.exe" && packagesRead == 1, "separated native host uses a registered standard CLI and skips missing files");
        Check(SeelenEnvironment.ResolveCli(@"D:\native-host\seelen-ui.exe", Packages, _ => false) == null, "missing CLI yields unavailable rather than an invented path");
        var liveA = JsonSerializer.Serialize(ToolbarPayload.Build(model, k => k, 700, true, 0));
        var liveB = JsonSerializer.Serialize(ToolbarPayload.Build(model, k => k, 700, true, 1));
        Check(liveA.Contains("adi-community-live-a 6s") && liveB.Contains("adi-community-live-b 6s"), "shared monotonic seconds select the content lease phase");

        // Offline lifecycle fixture. Never probe a real native endpoint as proof
        // that a native toolbar has mounted the module.
        var fixture = new CommunityViewPlugin(); var context = new FixtureContext();
        void Set(string field, object value) => typeof(CommunityViewPlugin).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(fixture, value);
        object? Get(string field) => typeof(CommunityViewPlugin).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(fixture);
        Set("context", context); Set("registered", true); Set("presenting", true); Set("lastRead", now.AddSeconds(-10));
        Set("shortcuts", new Dictionary<string, string> { ["menu"] = "fixture-menu.lnk", ["settings"] = "fixture-settings.lnk", ["codex"] = "fixture-codex.lnk", ["workbuddy"] = "fixture-wb.lnk", ["yoyo"] = "fixture-yoyo.lnk", ["deepseek"] = "fixture-dsh.lnk" });
        var suspend = typeof(CommunityViewPlugin).GetMethod("SuspendIfStalled", BindingFlags.Instance | BindingFlags.NonPublic)!;
        suspend.Invoke(fixture, [now]); suspend.Invoke(fixture, [now.AddSeconds(2)]);
        Check(context.Releases == 1 && (bool)Get("registered")! && !(bool)Get("presenting")!, "native uncheck releases once and retains registration without re-adding the item");
        var route = typeof(CommunityViewPlugin).GetMethod("Route", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Check(await (Task<byte[]?>)route.Invoke(fixture, ["/ready"])! == null && context.Acquires == 0, "legacy ready requests cannot claim native presentation");
        var responseBytes = await (Task<byte[]?>)route.Invoke(fixture, ["/state"])!;
        Check(responseBytes != null && context.Acquires == 1 && (bool)Get("presenting")!, "a remounted native module can reacquire presentation on its next fetch");
        var clock = new FixtureClock(); Set("clock", clock);
        string Animation(byte[] bytes)
        {
            using var doc = JsonDocument.Parse(bytes);
            return doc.RootElement.GetProperty("content").GetProperty("props").GetProperty("style").GetProperty("animation").GetString()!;
        }
        var leaseFrames = new Dictionary<int, List<string[]>>();
        foreach (var monitors in new[] { 1, 2, 3, 4 })
        {
            var last = new string[monitors]; var renewed = true;
            leaseFrames[monitors] = new();
            for (var second = 0; second < 24; second++)
            {
                clock.Seconds = second; var frame = new string[monitors];
                for (var monitor = 0; monitor < monitors; monitor++)
                {
                    var payload = await (Task<byte[]?>)route.Invoke(fixture, ["/state"])!;
                    var phase = Animation(payload!);
                    if (second > 0 && phase == last[monitor]) renewed = false;
                    last[monitor] = phase; frame[monitor] = phase;
                }
                leaseFrames[monitors].Add(frame);
            }
            Check(renewed, $"{monitors} native bars renew independently over 24 seconds without request parity aliasing");
        }
        clock.Seconds = 0;
        var initial = Animation((await (Task<byte[]?>)route.Invoke(fixture, ["/state"])!)!);
        clock.Seconds = 2;
        var delayed = Animation((await (Task<byte[]?>)route.Invoke(fixture, ["/state"])!)!);
        Check(initial != delayed, "two-second native polling still changes the lease phase");
        var fixtureArg = Array.IndexOf(args, "--lease-fixture");
        if (fixtureArg >= 0)
        {
            var destination = args[fixtureArg + 1];
            var slow = new List<string>();
            for (var second = 0; second <= 24; second += 2)
            {
                clock.Seconds = second;
                slow.Add(Animation((await (Task<byte[]?>)route.Invoke(fixture, ["/state"])!)!));
            }
            var layout = new StatusModel();
            layout.Apply(new([new("Codex", "5小时 31%", "31%", "busy", null), new("WorkBuddy", "301.27", "301.27", "idle", null), new("YOYO", "414.54", "414.54", "idle", null)], null), now);
            var normalSlot = ToolbarPayload.Build(layout, k => k + ".lnk", 700, true);
            layout.SetCodexQuestion("layout-q", "待回答", now);
            var attentionSlot = ToolbarPayload.Build(layout, k => k + ".lnk", 700, true);
            layout.SetCodexQuestion(null, null, now);
            layout.NewSystemNotice("微信", now, "标题", new string('长', 200), "layout-n", "app");
            var noticeSlot = ToolbarPayload.Build(layout, k => k + ".lnk", 700, true);
            await File.WriteAllTextAsync(destination, JsonSerializer.Serialize(new { css = ResourceWriter.Embedded("toolbar.css"), frames = leaseFrames[2], slowFrames = slow, normalSlot, attentionSlot, noticeSlot }));
        }
        await fixture.StopAsync();
        Check(context.Releases == 2 && !(bool)Get("registered")!, "stop releases presentation and clears registration");
        await ToolbarExtensionChecks.Run(Check);
        await HostSdkAlignmentChecks.Run(Check);
        if (args.Contains("--discover"))
        {
            var host = SeelenEnvironment.FindRunning();
            var nativeHost = NativeCommunityEnvironment.FindRunning();
            Check(host != null || nativeHost != null, "live read-only discovery resolves a supported legacy or native host");
            if (host != null) Console.WriteLine($"Resolved Seelen PID={host.Pid}; version={host.Version}");
            if (nativeHost != null) Console.WriteLine($"Resolved native Community PID={nativeHost.Pid}; version={nativeHost.Version}; discovery is read-only; live mounting was not requested");
        }
        Console.WriteLine($"{checks} community plugin checks passed; no Seelen CLI, desktop widget or app launch action executed.");
    }
}

internal class FixtureContext : IPluginContext
{
    public int Acquires, Releases;
    public readonly List<string> Stages = new();
    public void ReportPresentationStage(string stage) => Stages.Add(stage);
    public PluginConfiguration Configuration => new("{}", new());
    public virtual Task<bool> AcquirePresentationAsync(PresentationConstraints constraints) { Acquires++; return Task.FromResult(true); }
    public void ReleasePresentation() => Releases++;
    public void SetStatus(string status) { }
    public void InitializeSettings(Dictionary<string, JsonElement> values) { }
    public void SetIcon(byte[] png) { }
    public void OpenProvider(string name) { }
    public void OpenSettings() { }
    public void OpenContextMenu(string selected, int x, int y) { }
    public Task<string?> OpenNotificationAsync(string appId) => Task.FromResult<string?>(null);
    public Task IgnoreNotificationAsync(string appId, string title, string source) => Task.CompletedTask;
    public void Disable() { }
}

internal sealed class FixtureClock : TimeProvider
{
    internal long Seconds;
    public override long TimestampFrequency => 1000;
    public override long GetTimestamp() => Seconds * 1000;
}
