using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using CommunityStatusbarAdapter;
using Magic.ToolbarExtension;
using MagicStatusbarAdapter;

internal static class HostSdkAlignmentChecks
{
    internal static async Task Run(Action<bool, string> check)
    {
        check(!ToolbarProtocol.ValidId("valid\n") && !ToolbarProtocol.ValidId("valid\r\n"), "shared SDK rejects terminal newlines in identifiers");
        check(ToolbarProtocol.ValidId(new string('a', 96)) && !ToolbarProtocol.ValidId(new string('a', 97)), "identifier size limit agrees with the host SDK");
        using var current = Process.GetCurrentProcess();
        var expected = new NativeCommunityHost(current.Id, current.StartTime.ToFileTimeUtc(), "fixture");
        check(NativeCommunityEnvironment.IsHost(current.Id, expected), "provider approves the exact live PID and creation time in this Windows session");
        check(!NativeCommunityEnvironment.PeerMatches(expected, current.Id, expected.Started, current.SessionId, current.SessionId + 1), "modelled different Windows session is refused by provider policy");
        check(!NativeCommunityEnvironment.PeerMatches(expected, current.Id, expected.Started + 1, current.SessionId, current.SessionId), "reused PID with a different creation time is refused");
        foreach (string name in new[] { "build-monitor", "meeting" })
        {
            var text = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "HostSdkFixture", name + ".snapshot.json"));
            var snapshot = JsonSerializer.Deserialize<ToolbarSnapshot>(text, ToolbarProtocol.Json)!;
            ToolbarProtocol.Validate(snapshot.Content);
            check(snapshot.Revision > 0 && ToolbarProtocol.Actions(snapshot.Content).Count > 0, "pinned host SDK " + name + " example accepts the same public contract");
        }

        // Exercise the plugin's real native presentation callbacks with an
        // isolated current-user pipe. FixtureContext never touches a window.
        var plugin = new CommunityViewPlugin(); var context = new FixtureContext();
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        void Set(string field, object? value) => typeof(CommunityViewPlugin).GetField(field, flags)!.SetValue(plugin, value);
        bool Presenting() => (bool)typeof(CommunityViewPlugin).GetField("presenting", flags)!.GetValue(plugin)!;
        Set("context", context); Set("nativeGeneration", 1);
        var model = (StatusModel)typeof(CommunityViewPlugin).GetField("model", flags)!.GetValue(plugin)!;
        var now = DateTimeOffset.Now;
        model.Apply(new([new("Codex", "5小时 31%", "31%", "busy", null)], null), now);
        var change = typeof(CommunityViewPlugin).GetMethod("NativeStateAsync", flags)!;
        var root = Path.Combine(Path.GetTempPath(), "IslandNativeSdkChecks-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using var provider = new ToolbarProviderServer(root, "fixture.native-plugin", "Native plugin fixture", "1.0.0",
                state => (Task<bool>)change.Invoke(plugin, [1, state])!, _ => Task.CompletedTask, pid => pid == Environment.ProcessId);
            Set("nativeProvider", provider);
            provider.Publish(NativeToolbarPayload.Build(model, 700, _ => "fixture"));
            await using (var host = await ToolbarHostClient.ConnectAsync(provider.ManifestPath))
            {
                await Until(() => host.Latest != null);
                check(context.Acquires == 0 && !Presenting(), "actual plugin does not acquire presentation on handshake or first snapshot");
                check(await host.SetStateAsync(true, true) && Presenting() && context.Acquires == 1, "actual plugin acquires only after native host mounted state");
                check(await host.SetStateAsync(true, false) && Presenting() && context.Releases == 0, "actual plugin retains presentation while the native bar is smart-hidden");
                check(await host.SetStateAsync(false, false) && !Presenting() && context.Releases == 1, "actual plugin releases on last native surface unmount");
                check(await host.SetStateAsync(true, true) && Presenting() && context.Acquires == 2, "actual plugin reacquires after a later native remount");
            }
            await Until(() => context.Releases == 2);
            check(!Presenting(), "actual plugin returns presentation after native connection EOF");
            Set("nativeProvider", null);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
    private static async Task Until(Func<bool> predicate)
    {
        var watch = Stopwatch.StartNew(); while (!predicate()) { if (watch.Elapsed > TimeSpan.FromSeconds(4)) throw new TimeoutException("Native SDK fixture did not settle."); await Task.Delay(20); }
    }
}
