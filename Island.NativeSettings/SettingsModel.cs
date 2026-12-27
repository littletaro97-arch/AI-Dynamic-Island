using System.Text.Json;

namespace Island.NativeSettings;

internal enum FieldKind { Toggle, Slider, Choice, Text, Info, Action }
internal sealed record Field(string Key, string Label, FieldKind Kind, object Initial, int Min = 0, int Max = 100, string Unit = "", string[]? Choices = null, double Step = 1, double Offset = 0);
internal sealed record SettingsPage(string Name, string Description, Field[] Fields);

internal static class Catalog
{
    private static Field Check(string key, string label, bool value = true) => new(key, label, FieldKind.Toggle, value);
    private static Field Slider(string key, string label, int value, int min, int max, string unit = "") => new(key, label, FieldKind.Slider, value, min, max, unit);
    private static Field Choice(string key, string label, string value, params string[] choices) => new(key, label, FieldKind.Choice, value, Choices: choices);
    internal static readonly SettingsPage[] Pages =
    [
        new("位置", "系统下拉框与复选框；位置调整仅保存在原型内存中。",
        [Choice("PositionPreset", "位置", "顶部", "左上", "顶部", "右上", "左下", "底部", "右下", "自定义"),
         Choice("Display", "显示器", "主屏幕", "主屏幕", "副屏幕（示例）"),
         Check("PutReplyFirstWhenExpandedUp", "向上展开时回复置顶", false), Check("AllowExpandedBeyondScreen", "允许展开越过屏幕边界", false)]),
        new("外观", "使用系统标准控件；文字、滑块和焦点均由 Windows 绘制。",
        [Choice("ThemeMode", "颜色模式", "系统", "系统", "浅色", "深色"),
         Slider("CornerRadius", "圆角", 24, 0, 24, " px"), Slider("Opacity", "不透明度", 92, 55, 100, "%"),
         Slider("IslandWidth", "折叠宽度", 224, 190, 400, " px"), Slider("ExpandedIslandWidth", "展开宽度", 324, 190, 500, " px"),
         Slider("IslandHeight", "高度", 48, 32, 72, " px"), new("TextSize", "文本大小", FieldKind.Slider, 0, 0, 400, " px", Step: .01, Offset: 12),
         Check("ShowShadow", "阴影"), Check("Topmost", "始终置顶"), Check("ReadyClock", "全部就绪时显示时间"),
         Check("UseSoftwareRendering", "软件渲染（降低内存）", false), Choice("SettingsInterface", "设置界面", "经典界面", "经典界面", "Windows 原生界面")]),
        new("组件", "本页使用示例组件，开关不会启动、关闭或修改实际应用。",
        [Check("ShowCodex", "Codex 状态点"), Check("ShowWorkBuddy", "WorkBuddy 状态点"), Check("ShowYoyo", "YOYO 状态点"),
         Check("ShowDeepSeek", "DeepSeek Harness 状态点"), Check("ShowDoubao", "豆包工作 状态点"), Check("ShowQwen", "千问办公 状态点"), Check("ShowTrayIcon", "系统托盘图标"), Check("StartWithWindows", "开机自动启动", false)]),
        new("行为", "滚动和页面过渡可中途转向；静止、隐藏和最小化后停止动画定时器。",
        [Choice("DisplayMode", "显示模式", "始终显示", "始终显示", "仅任务活动时显示"),
         Check("CodexActivity", "Codex 活动检测"), Check("CodexLimits", "Codex 限额"), Check("YoyoCredits", "YOYO 积分"),
         Check("WorkBuddyCredits", "WorkBuddy 积分"), Check("AppLaunch", "点击打开应用"),
         Check("EnableReverseHover", "反向选择", false), Check("EnableHoverExpansion", "悬停展开"),
         Slider("HoverDelayMs", "悬停延时", 80, 20, 130, " ms"), Slider("QuotaScrollSpeed", "滚动速度", 30, 8, 80, " px/s")]),
        new("提醒", "通知状态仅用于界面验证，不订阅系统通知，也不发送真实通知。",
        [Check("EnableCompletionNotifications", "任务完成提醒"), Check("EnableSystemNotifications", "同步系统通知", false),
         Check("EnableCodexConfirmationNotifications", "Codex 待回答"), Check("EnableConfirmationNotifications", "WorkBuddy 待确认"),
         Check("ResetReminder", "Codex 额度重置提醒"), Check("YoyoCheckin", "YOYO 开机联网签到"),
         Check("YoyoLaunch", "签到时自动启动 YOYO", false), Check("FullscreenActive", "全屏时活动显示"),
         Check("UnchangedAutoHide", "状态未变化时隐藏", false),
         Slider("CompletionDisplaySeconds", "完成提醒时长", 10, 3, 30, " 秒"),
         Slider("SystemNotificationDisplaySeconds", "系统通知显示时长", 10, 3, 60, " 秒"),
         Slider("ResetReminderMinutes", "额度重置前提醒", 5, 1, 120, " 分钟"),
         Slider("UnchangedMinutes", "未变化隐藏", 5, 1, 60, " 分钟"),
         Choice("MaxResponseLines", "回复行数", "3 行", "1 行", "2 行", "3 行", "4 行", "5 行", "6 行")]),
        new("方案", "原型里的名称和操作只用于试用系统输入框与按钮。",
        [new("PresetName", "方案 1", FieldKind.Text, "方案 1"), new("PresetName2", "方案 2", FieldKind.Text, "方案 2"),
         new("PresetName3", "方案 3", FieldKind.Text, "方案 3")]),
        new("更新", "基线版本固定；本实验没有接入下载或更新链路。",
        [new("Baseline", "回滚基线", FieldKind.Info, "0.9.1-preview.5 · 689dba0"),
         Check("AutoCheckForUpdates", "启动时自动检查"),
         new("DemoUpdate", "更新状态", FieldKind.Action, "演示检查")]),
        new("插件", "示例插件状态仅存于此原型；不会更改主程序的插件注册表。",
        [Check("DemoPluginOne", "Magic 视界适配", false), Check("DemoPluginTwo", "Magic 视界社区版适配"),
         Slider("MagicDuration", "通知显示时长", 8, 3, 30, " 秒"), Slider("MagicBlink", "提醒闪烁周期", 700, 300, 1500, " 毫秒"),
         Slider("CommunityDuration", "通知显示时长", 8, 3, 30, " 秒"), Slider("CommunityBlink", "提醒闪烁周期", 700, 300, 1500, " 毫秒"),
         Choice("CommunityPosition", "模块位置", "居中", "左侧", "居中", "右侧")])
    ];
    internal static readonly Dictionary<string, Field> Fields = Pages.SelectMany(page => page.Fields).ToDictionary(field => field.Key);
}

internal sealed partial class SessionValues
{
    private Dictionary<string, object> values = Catalog.Pages.SelectMany(page => page.Fields).ToDictionary(field => field.Key, field => field.Initial);
    private readonly Dictionary<int, Dictionary<string, object>> presets = [];
    internal object this[Field field] => values[field.Key];
    internal object this[string key] => values[key];
    internal bool Enabled(string key) => values.TryGetValue(key, out var value) && value is true;
    internal void Set(string key, object value) => Set(Field(key), value);
    internal void Set(Field field, object value)
    {
        values[field.Key] = field.Kind switch
        {
            FieldKind.Toggle => Convert.ToBoolean(value),
            FieldKind.Slider => Math.Clamp(Convert.ToInt32(value), field.Min, field.Max),
            FieldKind.Choice when field.Choices?.Contains(value.ToString()) == true => value.ToString()!,
            FieldKind.Text => value.ToString() is { } text ? text[..Math.Min(text.Length, 80)] : "",
            _ => values[field.Key]
        };
    }
    internal void SavePreset(int slot = 0) => presets[slot] = new(values);
    internal bool HasPreset(int slot) => Host is null ? presets.ContainsKey(slot) : Host.Presets.Any(p => p.Slot == slot + 1 && p.Saved);
    internal bool LoadPreset(int slot = 0) { if (!presets.TryGetValue(slot, out var preset)) return false; values = new(preset); return true; }
    internal void Reset() => values = Catalog.Pages.SelectMany(page => page.Fields).ToDictionary(field => field.Key, field => field.Initial);
    internal void ReadSnapshot(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object) return;
        foreach (var field in Catalog.Pages.SelectMany(page => page.Fields))
        {
            if (!document.RootElement.TryGetProperty(field.Key, out var value)) continue;
            if (field.Kind == FieldKind.Toggle && value.ValueKind is JsonValueKind.True or JsonValueKind.False) Set(field, value.GetBoolean());
            else if (field.Kind == FieldKind.Slider && value.TryGetDoubleSafe(out var number))
                Set(field, (int)Math.Clamp(Math.Round(field.Key == "Opacity" ? number * 100 : (number - field.Offset) / field.Step), field.Min, field.Max));
        }
    }
}

internal static class JsonValueExtensions
{
    internal static bool TryGetDoubleSafe(this JsonElement value, out double number)
    { number = 0; return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out number) && double.IsFinite(number); }
}

// No WPF clock, drawing surface or OS access: the state can be tested deterministically.
internal sealed class Motion
{
    private double from, start, duration;
    private bool easeOut;
    internal double Current { get; private set; }
    internal double Target { get; private set; }
    internal bool Active { get; private set; }
    internal void Reset(double value) { Current = Target = from = value; Active = false; }
    internal void Retarget(double target, double now, double milliseconds, bool easeOut = false)
    {
        Advance(now); from = Current; Target = target; start = now; duration = milliseconds;
        this.easeOut = easeOut;
        Active = milliseconds > 0 && Math.Abs(from - target) > .01;
        if (!Active) Current = target;
    }
    internal void Advance(double now)
    {
        if (!Active) return;
        var t = Math.Clamp((now - start) / duration, 0, 1);
        var eased = easeOut ? 1 - Math.Pow(1 - t, 3) : t < .5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
        Current = from + (Target - from) * eased;
        if (t >= 1) { Current = Target; Active = false; }
    }
}

internal readonly record struct ViewLayout(int SidebarWidth, int ViewX, int ViewY, int ViewWidth, int ViewHeight)
{
    internal static ViewLayout Compute(int width, int height) => new(170, 190, 94, Math.Max(280, width - 212), Math.Max(120, height - 142));
    internal static int Scale(double dips, uint dpi) => (int)Math.Round(dips * dpi / 96);
    internal static int ContentHeight(SettingsPage page) => 18 + page.Fields.Sum(field => field.Kind == FieldKind.Toggle ? 48 : 74);
    internal static double ClampScroll(double value, int content, int viewport) => Math.Clamp(value, 0, Math.Max(0, content - viewport));
}
