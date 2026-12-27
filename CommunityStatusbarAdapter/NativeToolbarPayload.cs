using Magic.ToolbarExtension;
using MagicStatusbarAdapter;

namespace CommunityStatusbarAdapter;

internal static class NativeToolbarPayload
{
    private static string Plain(string value, int maximum) => new(value.Take(maximum).Select(c => char.IsControl(c) ? ' ' : c).ToArray());
    internal static ToolbarContent Build(StatusModel model, int blink, Func<Notice, string> bind)
    {
        var segments = model.Current.Items.Select(item => {
            string id = item.Name switch { "Codex" => "codex", "WorkBuddy" => "workbuddy", "YOYO" => "yoyo", "DeepSeek Harness" => "deepseek", "豆包工作" => "doubao", "千问办公" => "qwen", _ => "settings" };
            string semantic = item.Status switch { "busy" => "busy", "idle" or "online" => "positive", "attention" => "attention", _ => "inactive" };
            var label = Plain(ProviderLabels.Short(item.Name), 128);
            var value = Plain(item.ShortValue, 254);
            // The v1 host trims each run independently. Keep uniform text in one layout.
            var numeric = value.Any(char.IsAsciiDigit);
            return new ToolbarSegment(id, numeric
                ? [new(label + " "), new(value + " ", true)]
                : [new((label + " " + value).TrimEnd() + "\u2002")], new(semantic), id, "menu");
        }).ToArray();
        if (segments.Length == 0) segments = [new("status", [new("正在读取状态")], ClickAction: "settings", ContextAction: "menu")];
        ToolbarOverlay? overlay = null;
        if (model.CurrentNotice is { } notice)
        {
            var suffix = bind(notice);
            overlay = new(Plain(notice.Source, 128), Plain(notice.Text, 2048), Math.Clamp(notice.Count, 1, 10000), notice.State == "attention", "notice-" + suffix,
                notice.AppId == null ? null : new("mute-" + suffix, "不再通知"));
        }
        // MaxWidth is a ceiling. The host still owns the actual allocation.
        return new(segments, overlay, Gap: 3.2, MaxWidth: 840, BlinkPeriodMs: blink);
    }
}
