using System.IO;
using System.Text.Json;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Island.PluginContracts;
namespace MagicStatusbarAdapter;

public sealed class MagicViewPlugin : IIslandPlugin
{
    private IPluginContext? context;
    private Action<bool>? reportAvailability;
    private readonly DispatcherTimer pulse = new() { Interval = TimeSpan.FromMilliseconds(750) };
    private MagicAdapter? adapter;
    private nint activeBar;
    private AdapterOptions options = new();
    private string? status, lastSnapshot;
    private QuestionRequest? lastQuestion;
    private bool checking, stopped;
    private bool? targetInstalled;
    public void Start(IPluginContext context)
    {
        // Availability reporting is optional for earlier preview hosts using API v1.
        // Bind once, so the native adapter also remains usable with their older contract.
        var report = context.GetType().GetMethod("SetTargetAvailability", new[] { typeof(bool) });
        reportAvailability = report?.CreateDelegate<Action<bool>>(context);
        this.context = context; pulse.Tick += async (_, _) => await CheckAsync(); pulse.Start();
        _ = LoadIconAsync(); _ = CheckAsync();
    }
    private async Task LoadIconAsync()
    {
        var icon = await Task.Run(MagicIconService.Load); if (stopped || icon is not BitmapSource image) return;
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image)); using var stream = new MemoryStream(); encoder.Save(stream); context?.SetIcon(stream.ToArray());
    }
    public void Configure(PluginConfiguration configuration)
    {
        options = JsonSerializer.Deserialize<AdapterOptions>(configuration.HostSettings, PluginApi.Json) ?? new();
        var initial = new Dictionary<string, JsonElement>();
        if (configuration.Values.TryGetValue("notificationSeconds", out var seconds) && seconds.TryGetDouble(out var number) && double.IsFinite(number)) options.MagicNotificationSeconds = Math.Clamp(number, 3, 30);
        else initial["notificationSeconds"] = JsonSerializer.SerializeToElement(Math.Clamp(options.MagicNotificationSeconds, 3, 30));
        if (configuration.Values.TryGetValue("blinkPeriodMs", out var blink) && blink.TryGetInt32(out var interval)) options.MagicBlinkPeriodMs = Math.Clamp(interval, 350, 1400);
        else initial["blinkPeriodMs"] = JsonSerializer.SerializeToElement(Math.Clamp(options.MagicBlinkPeriodMs, 350, 1400));
        if (initial.Count > 0) context?.InitializeSettings(initial);
        adapter?.Configure(JsonSerializer.Serialize(options));
    }
    private void Status(string value) { if (status == value) return; status = value; context?.SetStatus(value); }
    private async Task CheckAsync()
    {
        if (stopped || checking || context == null) return; checking = true;
        try
        {
            var environment = await Task.Run(() => (bar: MagicEnvironment.FindBar(), installed: MagicEnvironment.Installed)); if (stopped) return;
            var available = environment.installed || environment.bar != 0;
            if (targetInstalled != available) { targetInstalled = available; reportAvailability?.Invoke(available); }
            if (adapter != null && environment.bar != activeBar) await StopPresentation();
            if (environment.bar == 0) { Status(environment.installed ? "普通模式 · 等待进入 Magic 视界" : "未安装 Magic 视界"); return; }
            if (adapter != null) return;
            var constraints = PresentationConstraints.Position | PresentationConstraints.Appearance | PresentationConstraints.Typography | PresentationConstraints.Scrolling | PresentationConstraints.Expansion | PresentationConstraints.Clock | PresentationConstraints.NotificationTiming | PresentationConstraints.FullscreenPolicy;
            if (!await context.AcquirePresentationAsync(constraints)) { Status("等待其它呈现插件退出"); return; }
            if (stopped) { context.ReleasePresentation(); return; }
            adapter = new(context.OpenProvider, context.OpenSettings, context.Disable, context.OpenNotificationAsync, environment.bar.ToInt64(), context.OpenContextMenu, context.IgnoreNotificationAsync);
            activeBar = environment.bar; adapter.Configure(JsonSerializer.Serialize(options)); if (lastSnapshot != null) adapter.Update(lastSnapshot); if (lastQuestion != null) adapter.Question(lastQuestion.Id, lastQuestion.Text); Status("Magic 模式");
        }
        catch (Exception error) { await StopPresentation(); Status("适配不可用 · " + error.GetBaseException().Message); }
        finally { checking = false; }
    }
    private async Task StopPresentation() { var previous = adapter; adapter = null; activeBar = 0; context?.ReleasePresentation(); if (previous != null) { previous.Stop(); await Task.Delay(180); } }
    public void Update(string snapshotJson) { lastSnapshot = snapshotJson; adapter?.Update(snapshotJson); }
    public void Notify(PluginNotice notice) { if (notice.AppId != null) adapter?.NotifySystem(notice.Source, notice.Title, notice.Body, notice.Id, notice.AppId); else adapter?.Notify(notice.Source, notice.Title, notice.Body, notice.Id); }
    public void Question(QuestionRequest question) { lastQuestion = question; adapter?.Question(question.Id, question.Text); }
    public async Task StopAsync() { stopped = true; pulse.Stop(); await StopPresentation(); }
}
