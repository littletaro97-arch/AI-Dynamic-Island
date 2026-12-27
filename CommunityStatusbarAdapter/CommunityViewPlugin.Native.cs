using System.IO;
using System.Reflection;
using Magic.ToolbarExtension;
using MagicStatusbarAdapter;

namespace CommunityStatusbarAdapter;

public sealed partial class CommunityViewPlugin
{
    private string? parsedSnapshot;
    private DateTimeOffset recheckSnapshot;
    private void ApplyNativeSnapshot(DateTimeOffset now)
    {
        if (snapshot == null || (ReferenceEquals(parsedSnapshot, snapshot) && now < recheckSnapshot)) return;
        model.Apply(StatusModel.Parse(snapshot, now, includeOffice: true), now);
        parsedSnapshot = snapshot;
        recheckSnapshot = now.AddSeconds(5);
    }

    private readonly string extensionRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MagicCommunity", "Extensions", "v1");
    private NativeCommunityHost? nativeHost;
    private ToolbarProviderServer? nativeProvider;
    private int nativeGeneration;
    private int nativeStateVersion;
    private const string WaitingForNative = "等待社区版连接 · 顶栏右键 → 模块 → AI Dynamic Island · 外部扩展。更换主程序目录后请重新勾选。";

    // Resolve once against the running host contract. Older v1 hosts do not
    // expose progress and must still be able to load this plugin.
    private Action<string>? reportStage;
    private void ReportStage(string stage) => reportStage?.Invoke(stage);

    private async Task CheckNativeAsync(NativeCommunityHost found)
    {
        if (nativeHost?.Pid != found.Pid || nativeHost.Started != found.Started) await StopNativeAsync();
        if (nativeProvider == null)
        {
            nativeHost = found; int generation = ++nativeGeneration;
            string version = Assembly.GetExecutingAssembly().GetName().Version!.ToString(3);
            nativeProvider = await Task.Run(() => new ToolbarProviderServer(extensionRoot, "ai-dynamic-island.status", "AI Dynamic Island", version,
                state => dispatcher.InvokeAsync(() => NativeStateAsync(generation, state)).Task.Unwrap(),
                action => dispatcher.InvokeAsync(async () => { if (generation == nativeGeneration) { await Act(action); PublishNative(); } }).Task.Unwrap(),
                pid => NativeCommunityEnvironment.IsHost(pid, found)));
            nativeProvider.ConnectionChanged += connection => dispatcher.BeginInvoke(() =>
            {
                if (generation != nativeGeneration || stopped) return;
                ReportStage(connection);
                if (!presenting) Status(connection == "connected" ? "原生扩展已连接 · 等待顶部栏准备显示位置" : WaitingForNative);
            });
            if (stopped) { await StopNativeAsync(); return; }
            ReportStage("published");
            Status(WaitingForNative);
        }
        model.Expire(DateTimeOffset.Now);
        ApplyNativeSnapshot(DateTimeOffset.Now);
        PublishNative();
    }
    private async Task<bool> NativeStateAsync(int generation, HostState state)
    {
        if (generation != nativeGeneration || stopped || context == null) return false;
        int version = ++nativeStateVersion;
        if (!state.Mounted)
        {
            if (presenting) { presenting = false; context.ReleasePresentation(); }
            model.SetVisible(false, DateTimeOffset.Now); Status(WaitingForNative); return true;
        }
        if (!presenting)
        {
            ReportStage("mounted");
            bool acquired = await context.AcquirePresentationAsync(Constraints);
            if (generation != nativeGeneration || version != nativeStateVersion || stopped) { if (acquired && !presenting) context.ReleasePresentation(); return false; }
            presenting = acquired;
        }
        model.SetVisible(presenting && state.Visible, DateTimeOffset.Now);
        Status(presenting ? "社区版通用原生顶栏扩展 · 已接管" : "等待其它呈现插件退出");
        PublishNative(); return presenting;
    }
    private string BindNativeNotice(Notice captured)
    {
        string key = captured.Key + "\n" + captured.MessageId + "\n" + captured.AppId;
        if (!noticeKeys.TryGetValue(key, out var suffix))
        {
            suffix = Guid.NewGuid().ToString("N"); noticeKeys[key] = suffix; noticeActions[suffix] = captured; noticeOrder.Enqueue(key);
            while (noticeOrder.Count > 24) { var old = noticeOrder.Dequeue(); if (noticeKeys.Remove(old, out var expired)) noticeActions.Remove(expired); }
        }
        return suffix;
    }
    private Snapshot? lastNativeSnapshot;
    private Notice? lastNativeNotice;
    private int lastNativeBlink;
    private void PublishNative()
    {
        if (nativeProvider == null || stopped) return;
        if (blink == lastNativeBlink && lastNativeNotice == model.CurrentNotice &&
            lastNativeSnapshot != null && lastNativeSnapshot.Items.SequenceEqual(model.Current.Items)) return;
        nativeProvider.Publish(NativeToolbarPayload.Build(model, blink, BindNativeNotice));
        lastNativeSnapshot = model.Current;
        lastNativeNotice = model.CurrentNotice;
        lastNativeBlink = blink;
    }
    private async Task StopNativeAsync()
    {
        lastNativeSnapshot = null; lastNativeNotice = null; parsedSnapshot = null;
        ++nativeGeneration; ++nativeStateVersion; var previous = nativeProvider; nativeProvider = null; nativeHost = null;
        if (previous == null) return;
        if (presenting) { presenting = false; context?.ReleasePresentation(); }
        model.SetVisible(false, DateTimeOffset.Now);
        ReportStage("offline");
        try { await previous.DisposeAsync(); }
        finally { noticeKeys.Clear(); noticeOrder.Clear(); noticeActions.Clear(); }
    }
}
