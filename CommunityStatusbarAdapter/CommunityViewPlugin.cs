using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using Island.PluginContracts;
using MagicStatusbarAdapter;

namespace CommunityStatusbarAdapter;

public sealed partial class CommunityViewPlugin : IIslandPlugin
{
    private readonly StatusModel model = new();
    private readonly DispatcherTimer pulse = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ai-dynamic-island", "plugin-runtime", "community-view");
    private IPluginContext? context;
    private Dispatcher dispatcher = null!;
    private SeelenHost? host;
    private LoopbackBridge? bridge;
    private PluginActionRelay? actions;
    private Dictionary<string, string> shortcuts = new();
    private readonly Dictionary<string, Notice> noticeActions = new();
    private readonly Queue<string> noticeOrder = new();
    private readonly Dictionary<string, string> noticeKeys = new();
    private string? snapshot, status;
    private bool checking, stopped, registered, presenting, installed, acquiring, rendering;
    private readonly CancellationTokenSource lifetime = new();
    private Task? checkTask;
    private DateTimeOffset nextInstallCheck, retryAt, lastRead;
    private int blink = 700;
    // All native bars must receive a clock-based lease phase. A global request
    // counter aliases to a fixed parity for each bar when two monitors poll.
    private TimeProvider clock = TimeProvider.System;
    private byte[] lastPayload = "{\"content\":\"\"}"u8.ToArray();
    private const PresentationConstraints Constraints = PresentationConstraints.Position | PresentationConstraints.Appearance | PresentationConstraints.Typography | PresentationConstraints.Scrolling | PresentationConstraints.Expansion | PresentationConstraints.Clock | PresentationConstraints.NotificationTiming | PresentationConstraints.FullscreenPolicy;
    private void Attach(IPluginContext context)
    {
        this.context = context;
        dispatcher = Dispatcher.CurrentDispatcher;
        reportStage = typeof(IPluginContext).GetMethod("ReportPresentationStage")?.CreateDelegate<Action<string>>(context);
    }
    public void Start(IPluginContext context)
    {
        Attach(context);
        model.SetVisible(false, DateTimeOffset.Now);
        pulse.Tick += (_, _) => Check(); pulse.Start(); Check();
        _ = SendIconAsync();
    }

    private async Task SendIconAsync()
    {
        try
        {
            var bytes = await Task.Run(MagicIconService.CommunityIcon);
            if (!stopped && bytes != null) context?.SetIcon(bytes);
        }
        catch (Exception error) { System.Diagnostics.Trace.WriteLine(error.GetType().Name); }
    }
    private void Check() { if (!checking && !stopped) checkTask = CheckAsync(); }
    public void Configure(PluginConfiguration configuration)
    {
        if (configuration.Values.TryGetValue("notificationSeconds", out var seconds) && seconds.TryGetDouble(out var number) && double.IsFinite(number)) model.RoundSeconds = Math.Clamp(number, 3, 30);
        if (configuration.Values.TryGetValue("blinkPeriodMs", out var period) && period.TryGetInt32(out var value)) blink = Math.Clamp(value, 350, 1400);
        PublishNative();
    }
    public void Update(string snapshotJson)
    {
        snapshot = snapshotJson;
        var now = DateTimeOffset.Now;
        if (nativeProvider != null) ApplyNativeSnapshot(now);
        else model.Apply(StatusModel.Parse(snapshotJson, now), now);
        PublishNative();
    }
    public void Notify(PluginNotice notice) { model.NewSystemNotice(notice.Source, DateTimeOffset.Now, notice.Title, notice.Body, notice.Id, notice.AppId); PublishNative(); }
    public void Question(QuestionRequest question) { model.SetCodexQuestion(question.Id, question.Text, DateTimeOffset.Now); PublishNative(); }
    private void Status(string value) { if (status == value) return; status = value; context?.SetStatus(value); }
    private async Task CheckAsync()
    {
        if (stopped || checking || context == null) return; checking = true;
        try
        {
            var now = DateTimeOffset.Now;
            var native = await Task.Run(NativeCommunityEnvironment.FindRunning); if (stopped) return;
            // Return the lease first. Even a slow deployment service cannot hold
            // the ordinary renderer hostage once the native host has exited.
            if (native == null && nativeProvider != null) await StopNativeAsync();
            if (stopped) return;
            var found = native == null ? await Task.Run(SeelenEnvironment.FindRunning) : null;
            if (stopped) return;
            bool running = native != null || found != null;
            if (now >= nextInstallCheck || (running && !installed))
            {
                installed = running || await Task.Run(() => NativeCommunityEnvironment.Installed() || SeelenEnvironment.Installed());
                if (stopped) return;
                nextInstallCheck = now.AddSeconds(30);
                context.SetTargetAvailability(installed);
            }
            if (native != null) { if (host != null) await StopSession(); await CheckNativeAsync(native); return; }
            if (host != null && (found?.Pid != host.Pid || found?.Started != host.Started)) await StopSession();
            if (found == null) { Status(installed ? "普通模式 · 等待进入社区版 / Seelen" : "未安装社区版 / Seelen"); return; }
            if (host == null)
            {
                if (now < retryAt) return;
                host = found;
                actions = new(action => dispatcher.InvokeAsync(() => Act(action)).Task.Unwrap());
                shortcuts = await CreateShortcutsAsync(actions);
                lifetime.Token.ThrowIfCancellationRequested();
                // Remove only our legacy hidden controller during migration. The new
                // native module never needs a configuration-writing WebView.
                var legacy = Path.Combine(root, "controller.json");
                if (await Task.Run(() => File.Exists(legacy)))
                    await SeelenEnvironment.Resource(found, "unload", "widget", legacy, lifetime.Token);
                bridge = new(path => dispatcher.InvokeAsync(() => Route(path)).Task.Unwrap());
                await Task.Run(() => ResourceWriter.WriteAsync(root, bridge.Endpoint, bridge.Token));
                if (!await SeelenEnvironment.Resource(found, "load", "theme", Path.Combine(root, "style.json"), lifetime.Token)) throw new IOException("Seelen 拒绝加载局部样式");
                // Theme activation rebuilds native toolbar settings asynchronously.
                // Allow that startup transition to finish before enabling our item.
                await Task.Delay(TimeSpan.FromSeconds(4), lifetime.Token);
                if (!await SeelenEnvironment.Resource(found, "load", "plugin", Path.Combine(root, "toolbar.json"), lifetime.Token)) throw new IOException("Seelen 拒绝加载顶栏模块");
                // The native resource-list and enable events can race on first
                // discovery. One bounded replay after settling enables the now
                // known module; never repeat this in steady state or on uncheck.
                await Task.Delay(1250, lifetime.Token);
                if (lastRead < now && !await SeelenEnvironment.Resource(found, "load", "plugin", Path.Combine(root, "toolbar.json"), lifetime.Token))
                    throw new IOException("Seelen 拒绝启用顶栏模块");
                registered = true;
                Status("模块已注册 · 顶栏右键 → 模块 → AI Dynamic Island");
            }
            else SuspendIfStalled(now);
        }
        catch (Exception error) { await StopSession(); retryAt = DateTimeOffset.Now.AddSeconds(30); Status("适配暂不可用 · " + error.GetBaseException().Message); }
        finally { checking = false; }
    }
    // Unchecking a native module stops its own remoteData resolver. Release our
    // lease, but keep the registration; never silently re-add the user's item.
    private void SuspendIfStalled(DateTimeOffset now)
    {
        if (!presenting || now - lastRead <= TimeSpan.FromSeconds(3)) return;
        presenting = false; context?.ReleasePresentation(); model.SetVisible(false, now);
        Status("模块未读取状态 · 可在顶栏右键「模块」中勾选 AI Dynamic Island");
    }
    private async Task<byte[]?> Route(string path)
    {
        if (stopped || path != "/state") return null;
        lastRead = DateTimeOffset.Now;
        if (rendering) return lastPayload;
        rendering = true;
        try { return lastPayload = await RenderState(); }
        finally { rendering = false; }
    }
    private async Task<byte[]> RenderState()
    {
        if (registered && !presenting && !acquiring && context != null)
        {
            acquiring = true;
            try { presenting = await context.AcquirePresentationAsync(Constraints); }
            finally { acquiring = false; }
            if (stopped || !registered) { if (presenting) context.ReleasePresentation(); presenting = false; }
            if (presenting) { model.SetVisible(true, DateTimeOffset.Now); Status("社区版原生模块 · AI Dynamic Island"); }
            else Status("等待其它呈现插件退出");
        }
        model.Expire(DateTimeOffset.Now);
        // Re-evaluate source timestamps even when the host stops publishing.
        if (snapshot != null) model.Apply(StatusModel.Parse(snapshot, DateTimeOffset.Now), DateTimeOffset.Now);
        // Bind displayed buttons to their exact message rather than whichever
        // notification happens to be current when the shell helper starts.
        var captured = model.CurrentNotice;
        Dictionary<string, string>? bound = null;
        if (presenting && captured != null)
        {
            var key = captured.Key + "\n" + captured.MessageId + "\n" + captured.AppId;
            if (!noticeKeys.TryGetValue(key, out var suffix))
            {
                suffix = Guid.NewGuid().ToString("N"); noticeKeys[key] = suffix;
                var open = "notice-" + suffix; var mute = "mute-" + suffix;
                var sessionActions = actions!;
                var created = await CreateShortcutsAsync(sessionActions, [open, mute]);
                if (stopped || actions != sessionActions || !presenting) return JsonSerializer.SerializeToUtf8Bytes(new { content = "" });
                foreach (var pair in created) shortcuts[pair.Key] = pair.Value;
                noticeActions[suffix] = captured; noticeOrder.Enqueue(key);
                while (noticeOrder.Count > 24)
                {
                    var expired = noticeOrder.Dequeue(); if (!noticeKeys.Remove(expired, out var old)) continue;
                    noticeActions.Remove(old);
                    foreach (var prefix in new[] { "notice-", "mute-" }) if (shortcuts.Remove(prefix + old, out var path)) _ = Task.Run(() => { try { File.Delete(path); } catch { } });
                }
            }
            bound = new() { ["notice"] = shortcuts["notice-" + suffix], ["mute"] = shortcuts["mute-" + suffix] };
        }
        // A message that changed during async shortcut creation gets fresh content
        // on the next native poll; never attach an old action to a new message.
        if (captured != model.CurrentNotice) return JsonSerializer.SerializeToUtf8Bytes(new { content = "" });
        return JsonSerializer.SerializeToUtf8Bytes(new { content = ToolbarPayload.Build(model, key => bound != null && bound.TryGetValue(key, out var path) ? path : shortcuts[key], blink, presenting, clock.GetTimestamp() / clock.TimestampFrequency), pending = model.PendingCount });
    }
    private async Task Act(string action)
    {
        if (!presenting || stopped || context == null) return;
        Notice? bound = null;
        if (action.StartsWith("notice-", StringComparison.Ordinal) || action.StartsWith("mute-", StringComparison.Ordinal))
        {
            var separator = action.IndexOf('-');
            if (!noticeActions.TryGetValue(action[(separator + 1)..], out bound)) return;
            action = action[..separator];
        }
        switch (action)
        {
            case "codex": context.OpenProvider("Codex"); break;
            case "workbuddy": context.OpenProvider("WorkBuddy"); break;
            case "yoyo": context.OpenProvider("YOYO"); break;
            case "doubao": context.OpenProvider("豆包工作"); break;
            case "qwen": context.OpenProvider("千问办公"); break;
            case "deepseek": context.OpenProvider("DeepSeek Harness"); break;
            case "settings": context.OpenSettings(); break;
            case "menu": var point = System.Windows.Forms.Cursor.Position; context.OpenContextMenu("", point.X, point.Y); break;
            case "notice":
                var notice = bound ?? model.CurrentNotice; if (notice == null) break;
                if (notice.AppId == null) { context.OpenProvider(notice.Source); break; }
                model.BeginOpen(notice.Key, DateTimeOffset.Now);
                try { var feedback = await context.OpenNotificationAsync(notice.AppId); if (feedback != null) model.Feedback(notice.Key, notice.MessageId, feedback); }
                finally { model.EndOpen(DateTimeOffset.Now); }
                break;
            case "mute":
                var current = bound ?? model.CurrentNotice; if (current?.AppId == null) break;
                try { await context.IgnoreNotificationAsync(current.AppId, current.Title ?? "", current.OriginalSource ?? current.Source); model.RemoveIgnored(current.AppId, current.Title ?? "", DateTimeOffset.Now); }
                catch (Exception error) { model.Feedback(current.Key, current.MessageId, error.GetBaseException().Message); }
                break;
        }
    }
    private async Task StopSession()
    {
        await StopNativeAsync(); var previous = host; host = null; registered = false; lastPayload = "{\"content\":\"\"}"u8.ToArray();
        if (presenting) { presenting = false; context?.ReleasePresentation(); }
        model.SetVisible(false, DateTimeOffset.Now);
        // Native module lifecycle only: no custom window, forced placement or
        // configuration writer. Seelen removes stale entries on resource unload.
        if (previous != null)
        {
            using var timeout = new CancellationTokenSource(1200);
            try { await Task.WhenAll(new[] { ("plugin", "toolbar.json"), ("theme", "style.json") }.Select(async item => { try { await SeelenEnvironment.Resource(previous, "unload", item.Item1, Path.Combine(root, item.Item2), timeout.Token); } catch { } })); } catch { }
        }
        if (bridge != null) { var old = bridge; bridge = null; await old.DisposeAsync(); }
        if (actions != null) { var old = actions; actions = null; await old.DisposeAsync(); }
        shortcuts.Clear(); noticeKeys.Clear(); noticeOrder.Clear(); noticeActions.Clear();
    }
    private Task<Dictionary<string, string>> CreateShortcutsAsync(PluginActionRelay relay, IEnumerable<string>? requested = null)
    {
        var result = new TaskCompletionSource<Dictionary<string, string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => { try { result.SetResult(ActionShortcuts.Create(Path.Combine(root, "actions"), relay, requested)); } catch (Exception error) { result.SetException(error); } });
        thread.SetApartmentState(ApartmentState.STA); thread.IsBackground = true; thread.Start(); return result.Task;
    }
    public async Task StopAsync() { stopped = true; pulse.Stop(); lifetime.Cancel(); if (checkTask != null) await checkTask; await StopSession(); lifetime.Dispose(); }
}
