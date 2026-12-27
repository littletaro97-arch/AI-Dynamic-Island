using System.Text.Json;
using MagicStatusbarAdapter;

namespace CommunityStatusbarAdapter;

internal static class ToolbarPayload
{
    internal static object Node(string type, object props) => new Dictionary<string, object> { ["@component"] = type, ["props"] = props };
    private static object Group(object[] content, object? style = null) => Node("Group", new { content, style = style ?? new { } });
    private static string Open(string path) => "open(" + JsonSerializer.Serialize(path) + ");";
    internal static object Build(StatusModel model, Func<string, string> shortcut, int blink, bool enabled, long heartbeatSecond = 0)
    {
        if (!enabled) return "";
        object Live(object node) => Group([node], new { minWidth = 0, maxWidth = "100%", overflow = "hidden", animation = "adi-community-live-" + ("abcd"[(int)(heartbeatSecond % 4)]) + " 6s steps(1,end) forwards" });
        var menu = Open(shortcut("menu"));
        object Button(object content, string action, object? style = null) => Node("Button", new { content, onClick = Open(shortcut(action)), onContextMenu = menu, style = style ?? new { } });
        var normal = new Dictionary<string, object> { ["display"] = "flex", ["alignItems"] = "center", ["gap"] = "6.4px", ["minWidth"] = 0, ["overflow"] = "hidden", ["whiteSpace"] = "nowrap", ["color"] = "inherit", ["font"] = "inherit" };
        var items = new List<object>();
        foreach (var provider in model.Current.Items)
        {
            if (items.Count > 0) items.Add(Group(["|"], new { opacity = 0.35, flexShrink = 0 }));
            var key = provider.Name switch { "Codex" => "codex", "WorkBuddy" => "workbuddy", "YOYO" => "yoyo", "DeepSeek Harness" => "deepseek", _ => "settings" };
            var dot = provider.Status switch { "busy" => "#f5c650", "idle" => "#70d7bd", "attention" => "#f5c650", _ => "#8d95a0" };
            items.Add(Button(Group([ProviderLabels.Short(provider.Name) + " ", Group([provider.ShortValue], new { fontWeight = 700 }), Group([], new { width = "6px", height = "6px", borderRadius = "50%", backgroundColor = dot, flexShrink = 0, marginLeft = "4.8px" })], normal), key, new { color = "inherit", font = "inherit", minWidth = 0, overflow = "hidden" }));
        }
        var quotaStyle = new Dictionary<string, object>(normal) {
            ["visibility"] = model.CurrentNotice == null ? "visible" : "hidden",
            ["animation"] = model.CurrentNotice == null ? "adi-community-content-in 160ms ease-out" : "none"
        };
        var quota = Group(items.ToArray(), quotaStyle);
        if (model.CurrentNotice is { } notice)
        {
            var flashing = notice.State == "attention";
            var style = new Dictionary<string, object>(normal) { ["maxWidth"] = "100%", ["minWidth"] = 0, ["animation"] = flashing ? $"adi-community-attention {blink}ms ease-in-out infinite" : "none" };
            var source = notice.Source + (notice.Count > 1 ? " (+" + (notice.Count - 1) + ")" : "");
            var children = new List<object> {
                Button(Group([Group([source], new { flexShrink = 0, fontWeight = 600 }), Group([" · " + notice.Text], new { minWidth = 0, overflow = "hidden", textOverflow = "ellipsis", whiteSpace = "nowrap" })], style), "notice", new { minWidth = 0, maxWidth = "100%", width = 0, flex = "1 1 auto", display = "flex", justifyContent = "center", overflow = "hidden", color = "inherit", font = "inherit" })
            };
            if (notice.AppId != null) children.Add(Button("⊘", "mute", new { flexShrink = 0, marginLeft = "6.4px", color = "inherit", font = "inherit" }));
            var overlay = new Dictionary<string, object>(normal) {
                ["position"] = "absolute", ["inset"] = 0, ["justifyContent"] = "center",
                ["animation"] = "adi-community-content-in 160ms ease-out"
            };
            return Live(Group([quota, Group(children.ToArray(), overlay)], new { position = "relative", minWidth = 0, maxWidth = "100%", overflow = "hidden" }));
        }
        return Live(quota);
    }
}
