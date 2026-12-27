using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using Magic.ToolbarExtension;
using CommunityStatusbarAdapter;
using MagicStatusbarAdapter;

internal static class ToolbarExtensionChecks
{
    internal static async Task Run(Action<bool, string> check)
    {
        bool Rejected(Action action) { try { action(); return false; } catch (InvalidDataException) { return true; } }
        var generic = new ToolbarContent([new("build", [new("Build "), new("27", true)], new("positive"), "open-build", "open-menu")]);
        ToolbarProtocol.Validate(generic);
        check(ToolbarProtocol.Actions(generic).SetEquals(["open-build", "open-menu"]), "generic contract has no assistant or quota-specific fields");
        check(Rejected(() => ToolbarProtocol.Validate(generic with { Gap = double.NaN })), "non-finite layout values rejected");
        check(Rejected(() => ToolbarProtocol.Validate(generic with { Segments = [new("build", [new(new string('x', 257))])] })), "unbounded text rejected before serialization");
        check(Rejected(() => ToolbarProtocol.Validate(generic with { Segments = [new("build", [new("text")], ClickAction: "cmd /c calc")] })), "actions are identifiers rather than commands");
        check(Rejected(() => ToolbarProtocol.Validate(generic with { Segments = [new("build", [new("x")], new("#ffffff"))] })), "indicators use semantic roles rather than arbitrary style code");
        await using (var stream = new MemoryStream())
        {
            var header = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(header, 65537); await stream.WriteAsync(header); stream.Position = 0;
            bool oversized = false; try { await ToolbarProtocol.ReadAsync(stream); } catch (InvalidDataException) { oversized = true; }
            check(oversized, "oversized frame rejected before payload allocation");
        }
        check(NativeCommunityEnvironment.Matches(@"C:\Program Files\WindowsApps\x\MagicCommunity.exe", "MagicCommunity.Native_test", "MagicCommunity"), "signed native package identity recognized without version-directory assumptions");
        check(NativeCommunityEnvironment.Matches(@"D:\portable\MagicCommunity.exe", null, "MagicCommunity", true), "portable native host identified by executable, product and native runtime");
        check(!NativeCommunityEnvironment.Matches(@"D:\legacy\MagicCommunity.exe", null, "MagicCommunity"), "legacy community controller is not misclassified as the independent native host");
        check(!NativeCommunityEnvironment.Matches(@"D:\other.exe", "MagicCommunity.Native_test", "MagicCommunity") && !NativeCommunityEnvironment.Matches(@"D:\MagicCommunity.exe", "OtherPackage", "MagicCommunity"), "unrelated executable or package is not treated as community host");
        check(!NativeCommunityEnvironment.DesktopInstalled(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))),
            "absent native desktop is not kept installed by stale cached identity");
        var model = new StatusModel(); var now = DateTimeOffset.Now;
        model.Apply(new([new("Codex", "5小时 31%", "31%", "busy", null), new("WorkBuddy", "301.27", "301.27", "idle", null)], null), now);
        var quota = NativeToolbarPayload.Build(model, 700, _ => "fixture"); ToolbarProtocol.Validate(quota);
        model.SetCodexQuestion("q", "等待回答", now); var attention = NativeToolbarPayload.Build(model, 700, _ => "fixture"); ToolbarProtocol.Validate(attention);
        check(JsonSerializer.Serialize(quota.Segments) == JsonSerializer.Serialize(attention.Segments) && attention.Overlay?.Attention == true, "native pending prompt retains quota width basis and requests inherited-color blinking");
        model.SetCodexQuestion(null, null, now);
        model.NewSystemNotice("微信", now, "标题", "内容\n第二行 <script>", "notice1", "app1"); var notice = NativeToolbarPayload.Build(model, 700, _ => "fixture"); ToolbarProtocol.Validate(notice);
        check(notice.Overlay?.Text.Contains('\n') == false && notice.Overlay?.Source == "微信" && notice.Overlay.TrailingAction?.Id == "mute-fixture", "single-line overlay preserves source and message-bound trailing action");

        var plugin = new CommunityViewPlugin(); var delayed = new DelayedFixtureContext();
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        typeof(CommunityViewPlugin).GetField("context", flags)!.SetValue(plugin, delayed);
        typeof(CommunityViewPlugin).GetField("nativeGeneration", flags)!.SetValue(plugin, 7);
        var changeState = typeof(CommunityViewPlugin).GetMethod("NativeStateAsync", flags)!;
        var pendingMount = (Task<bool>)changeState.Invoke(plugin, [7, new HostState(true, true)])!;
        await (Task<bool>)changeState.Invoke(plugin, [7, new HostState(false, false)])!;
        delayed.Complete.TrySetResult(true);
        check(!await pendingMount && delayed.Releases == 1 && !(bool)typeof(CommunityViewPlugin).GetField("presenting", flags)!.GetValue(plugin)!, "late acquire completion cannot re-hide the island after native unmount");

        var root = Path.Combine(Path.GetTempPath(), "ToolbarExtensionChecks-" + Guid.NewGuid().ToString("N"));
        bool mounted = false; int actions = 0, snapshots = 0;
        ToolbarProviderServer? provider = null, replacement = null;
        try
        {
            provider = new(root, "test.build-monitor", "Build Monitor", "1.0.0", state => { mounted = state.Mounted; return Task.FromResult(true); }, _ => { Interlocked.Increment(ref actions); return Task.CompletedTask; }, pid => pid == Environment.ProcessId);
            provider.Publish(generic);
            using var manifestDocument = JsonDocument.Parse(await File.ReadAllTextAsync(provider.ManifestPath));
            check(manifestDocument.RootElement.GetProperty("protocol").GetString() == ToolbarProtocol.Name && manifestDocument.RootElement.GetProperty("surface").GetString() == "toolbar", "discovery manifest advertises the generic versioned toolbar protocol");
            check(Rejected(() => ToolbarHostClient.ValidateManifest(provider.Manifest with { PipeName = "arbitrary-pipe" })) && Rejected(() => ToolbarHostClient.ValidateManifest(provider.Manifest with { Protocol = "Magic.ToolbarExtension/2" })), "host rejects arbitrary pipe names and unknown protocol major versions");
            await using (var wrong = new NamedPipeClientStream(".", provider.Manifest.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                await wrong.ConnectAsync(3000);
                await ToolbarProtocol.WriteAsync(wrong, ToolbarProtocol.Message("hello", new HostHello(provider.Manifest.Id, provider.Manifest.SessionId, new string('0', 64)), "bad-hello"));
                bool denied = false; try { using var timeout = new CancellationTokenSource(3000); await ToolbarProtocol.ReadAsync(wrong, timeout.Token); } catch (IOException) { denied = true; }
                check(denied && !mounted && actions == 0, "incorrect session token is denied without presentation or actions");
            }
            await using (var host = await ToolbarHostClient.ConnectAsync(provider.ManifestPath))
            {
                host.SnapshotReceived += _ => Interlocked.Increment(ref snapshots);
                await Until(() => host.Latest != null);
                var initial = host.Latest!;
                check(!mounted, "handshake and snapshot do not hide the normal island");
                check(!await host.InvokeAsync(initial.Revision, "open-build") && actions == 0, "unmounted host cannot invoke offered actions");
                check(await host.SetStateAsync(true, true) && mounted, "explicit native mount acknowledgement obtains presentation");
                check(await host.InvokeAsync(initial.Revision, "open-build") && actions == 1, "mounted host forwards a declared identifier once");
                check(!await host.InvokeAsync(initial.Revision, "unoffered") && actions == 1, "unoffered action has no side effects");
                provider.Publish(generic with { Overlay = new("Background jobs", "2 completed", ClickAction: "open-build") });
                await Until(() => host.Latest!.Revision > initial.Revision);
                check(!await host.InvokeAsync(initial.Revision, "open-build") && actions == 1, "stale snapshot action cannot target a different displayed message");
                long current = host.Latest!.Revision;
                provider.Publish(generic with { Overlay = new("Background jobs", "2 completed", ClickAction: "open-build") });
                await Task.Delay(100);
                check(host.Latest.Revision == current, "unchanged content does not emit a new revision");
                check(!(await host.Request("run-script", new { text = "ignored" })).GetProperty("ok").GetBoolean(), "unknown operation is explicitly rejected");
                check(await host.SetStateAsync(true, false) && mounted, "smart-hidden bar retains its lease without visible notification countdown");
                // Remain idle beyond the server's timeout. Only five-second
                // heartbeats keep the connection, without periodic view pushes.
                int beforeIdle = snapshots; await Task.Delay(TimeSpan.FromSeconds(16));
                check(mounted && snapshots == beforeIdle && await host.SetStateAsync(true, true), "idle heartbeat keeps a live mount without polling or repeated snapshots");
            }
            await Until(() => !mounted);
            check(!mounted, "host disconnect returns presentation to the normal application");
            await using (var resumed = await ToolbarHostClient.ConnectAsync(provider.ManifestPath))
            {
                await Until(() => resumed.Latest != null);
                check(await resumed.SetStateAsync(true, true), "host reconnect receives latest content and can remount");
                check(await resumed.SetStateAsync(false, false) && !mounted, "explicit native uncheck releases presentation");
            }
            await using (var stalled = new NamedPipeClientStream(".", provider.Manifest.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                await stalled.ConnectAsync(3000);
                await ToolbarProtocol.WriteAsync(stalled, ToolbarProtocol.Message("hello", new HostHello(provider.Manifest.Id, provider.Manifest.SessionId, provider.Manifest.Token), "raw-hello"));
                await ToolbarProtocol.ReadAsync(stalled); await ToolbarProtocol.ReadAsync(stalled);
                await ToolbarProtocol.WriteAsync(stalled, ToolbarProtocol.Message("host-state", new HostState(true, true), "mount"));
                await ToolbarProtocol.ReadAsync(stalled);
                check(mounted, "raw fixture acquired a mount before the stall check");
                await Task.Delay(TimeSpan.FromSeconds(16));
                check(!mounted, "missing heartbeat releases a stalled native mount within the timeout");
            }
            await using (var malformed = new NamedPipeClientStream(".", provider.Manifest.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                await malformed.ConnectAsync(3000);
                await ToolbarProtocol.WriteAsync(malformed, ToolbarProtocol.Message("hello", new HostHello(provider.Manifest.Id, provider.Manifest.SessionId, provider.Manifest.Token), "raw-hello"));
                await ToolbarProtocol.ReadAsync(malformed); await ToolbarProtocol.ReadAsync(malformed);
                await ToolbarProtocol.WriteAsync(malformed, ToolbarProtocol.Message("host-state", new HostState(true, true), "mount"));
                await ToolbarProtocol.ReadAsync(malformed);
                var bytes = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(bytes, 65537); await malformed.WriteAsync(bytes); await malformed.FlushAsync();
                await Until(() => !mounted);
                check(!mounted, "malformed frame disconnects only that extension and returns presentation");
            }
            replacement = new(root, "test.build-monitor", "Replacement", "1.0.1", _ => Task.FromResult(true), _ => Task.CompletedTask, pid => pid == Environment.ProcessId);
            string manifestPath = provider.ManifestPath; await provider.DisposeAsync(); provider = null;
            var preserved = JsonSerializer.Deserialize<ExtensionManifest>(await File.ReadAllTextAsync(manifestPath), ToolbarProtocol.Json)!;
            check(preserved.SessionId == replacement.Manifest.SessionId, "old session cleanup cannot delete a replacement manifest");
            await replacement.DisposeAsync(); replacement = null;
            check(!File.Exists(manifestPath), "normal stop removes only the current session's discovery manifest");
        }
        finally
        {
            if (provider != null) await provider.DisposeAsync(); if (replacement != null) await replacement.DisposeAsync();
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
    private static async Task Until(Func<bool> condition)
    {
        var deadline = Stopwatch.StartNew(); while (!condition()) { if (deadline.Elapsed > TimeSpan.FromSeconds(4)) throw new TimeoutException("Fixture state did not settle."); await Task.Delay(20); }
    }
}

internal sealed class DelayedFixtureContext : FixtureContext
{
    internal TaskCompletionSource<bool> Complete = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public override Task<bool> AcquirePresentationAsync(Island.PluginContracts.PresentationConstraints constraints) { Acquires++; return Complete.Task; }
}
