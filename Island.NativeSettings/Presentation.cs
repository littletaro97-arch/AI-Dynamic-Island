namespace Island.NativeSettings;

internal readonly record struct Box(double X, double Y, double W, double H)
{
    internal double Right => X + W;
    internal double Bottom => Y + H;
    internal bool Contains(double x, double y) => x >= X && y >= Y && x < Right && y < Bottom;
    internal bool Intersects(Box other) => X < other.Right && Right > other.X && Y < other.Bottom && Bottom > other.Y;
    internal Box Move(double x, double y) => this with { X = X + x, Y = Y + y };
}

internal enum VisualKind { Card, Text, Line, Preview, Monitor, Toggle, BareToggle, Slider, Choice, Edit, Button, Nav, Provider }
internal sealed record Visual(string Id, VisualKind Kind, Box Bounds, string Text = "", string Key = "", string Icon = "", string Style = "", double Size = 13, bool Bold = false, bool Enabled = true, int Layer = 0, bool Covered = false, bool NativeHost = true, Box? Clip = null, string Detail = "", string Badge = "", double Rotation = 0)
{
    internal bool IsControl => NativeHost && (Kind is VisualKind.Toggle or VisualKind.BareToggle or VisualKind.Slider or VisualKind.Choice or VisualKind.Edit or VisualKind.Button or VisualKind.Nav or VisualKind.Provider);
}

internal sealed class PresentationState
{
    private readonly Dictionary<string, Motion> expansions = [];
    internal string? HoverDetail { get; private set; }
    internal string[] ProviderOrder { get; private set; } = ["Codex", "WorkBuddy", "YOYO", "DeepSeek"];
    internal string? Notice { get; set; }
    internal Dictionary<string, double> Progress => expansions.ToDictionary(pair => pair.Key, pair => pair.Value.Current);
    internal bool Active => expansions.Values.Any(motion => motion.Active);
    internal bool IsOpen(string key) => expansions.TryGetValue(key, out var value) && value.Target > .5;
    internal double ProgressOf(string key) => expansions.TryGetValue(key, out var value) ? value.Current : 0;
    internal void Expand(string key, bool open, double now, bool animate, bool hover = false)
    {
        if (!expansions.TryGetValue(key, out var motion)) expansions[key] = motion = new Motion();
        if (open && key is not ("plugin.official" or "plugin.community"))
            foreach (var pair in expansions.Where(pair => pair.Key != key && !pair.Key.StartsWith("plugin.") && !pair.Key.StartsWith("panel.")))
                pair.Value.Retarget(0, now, animate ? 180 : 0);
        if (motion.Target != (open ? 1 : 0)) motion.Retarget(open ? 1 : 0, now, animate ? 180 : 0);
        // Clicks and keyboard expansion are transient as well. They used to clear
        // the hover owner, leaving an otherwise identical detail pinned open.
        HoverDetail = open && !key.StartsWith("plugin.") && !key.StartsWith("panel.") ? key : HoverDetail == key ? null : HoverDetail;
    }
    internal void Advance(double now) { foreach (var motion in expansions.Values) motion.Advance(now); }
    internal void Settle() { foreach (var motion in expansions.Values) motion.Reset(motion.Target); }
    internal void MoveProvider(string key, int delta)
    {
        var from = Array.IndexOf(ProviderOrder, key); var to = Math.Clamp(from + delta, 0, ProviderOrder.Length - 1);
        if (from < 0 || from == to) return;
        var list = ProviderOrder.ToList(); list.RemoveAt(from); list.Insert(to, key); ProviderOrder = list.ToArray();
    }
    internal void LoadProviderOrder(IEnumerable<string> names) => ProviderOrder = names.Distinct(StringComparer.Ordinal).ToArray();
}

internal sealed record Scene(IReadOnlyList<Visual> Items, double[] Anchors, double Height, IReadOnlyDictionary<string, Box> Details)
{
    internal IEnumerable<Visual> Controls => Items.Where(item => item.IsControl && !item.Covered);
    internal int SectionAt(double y)
    {
        var index = 0;
        for (var i = 1; i < Anchors.Length; i++) if (Anchors[i] <= y + 48) index = i;
        return index;
    }
}

// Pure DIP layout: the native window and the offscreen review images share this exact model.
internal sealed partial class SceneBuilder
{
    private readonly List<Visual> items = [];
    private readonly List<Visual> overlays = [];
    private readonly Dictionary<string, Box> details = [];
    private readonly SessionValues values;
    private readonly PresentationState state;
    private readonly Dictionary<string, double> progress;
    private readonly double width, viewport;
    private readonly double[] anchors = new double[8];
    private double y = 80, x = 30, inner, cw;
    private int unique;
    private SceneBuilder(double width, double viewport, SessionValues values, PresentationState state)
    { this.width = width; this.viewport = viewport; this.values = values; this.state = state; progress = state.Progress; cw = width - 64; inner = cw - 44; }
    internal static Scene Build(double width, double viewport, SessionValues values, PresentationState state)
        => new SceneBuilder(Math.Max(460, width), viewport, values, state).Build();
    private void Add(VisualKind kind, Box bounds, string text = "", string id = "", string key = "", string icon = "", string style = "", double size = 13, bool bold = false, bool enabled = true)
        => items.Add(new(id == "" ? "visual." + unique++ : id, kind, bounds, text, key, icon, style, size, bold, enabled && (key == "" || values.Available(key))));
    private void Text(string text, double tx, double ty, double tw, double height = 24, double size = 13, bool bold = false, string style = "")
        => Add(VisualKind.Text, new(tx, ty, tw, height), text, size: size, bold: bold, style: style);
    private void Action(string id, string text, Box box, string style = "", bool enabled = true, string icon = "")
    {
        if (values.Host?.PositionEnabled == false && (id.StartsWith("position.") || id.StartsWith("nudge.") || id == "display")) enabled = false;
        Add(VisualKind.Button, box, text, id, icon: icon, style: style, enabled: enabled);
        if (id.StartsWith("up.") || id.StartsWith("down.")) items[^1] = items[^1] with { Layer = 2 };
    }
    private int Begin(int section, string title)
    {
        anchors[section] = y; var index = items.Count;
        Add(VisualKind.Card, new(x, y, cw, 1), id: "card." + section);
        Text(title, x + 22, y + 20, inner, 28, 18, true); y += 60;
        return index;
    }
    private void End(int card) { items[card] = items[card] with { Bounds = items[card].Bounds with { H = y - items[card].Bounds.Y + 22 } }; y += 38; }
    private void Hint(string text, double height = 38)
    { Text(text, x + 22, y, inner, height, 12, style: "secondary.wrap"); y += height + 8; }
    private void Slider(string key, double sx, double sy, double sw, string id = "", bool enabled = true)
    {
        var field = values.Field(key); Text(field.Label, sx, sy, sw - 100, 22);
        Text(values.DisplayValue(key) + field.Unit, sx + sw - 120, sy, 120, 22, style: "right");
        Add(VisualKind.Slider, new(sx, sy + 25, sw, 30), id: id == "" ? key : id, key: key, enabled: enabled);
    }
    private void Choice(string key)
    {
        Text(Catalog.Fields[key].Label, x + 22, y, inner - 190, 36);
        Add(VisualKind.Choice, new(x + cw - 192, y, 170, 36), Catalog.Fields[key].Label, key, key); y += 52;
    }
    private static string Icon(string key) => key switch
    {
        "PutReplyFirstWhenExpandedUp" => "position", "AllowExpandedBeyondScreen" => "screen",
        "CodexActivity" or "EnableCodexConfirmationNotifications" or "EnableConfirmationNotifications" => "clock",
        "CodexLimits" => "chart", "YoyoCheckin" => "check", "YoyoLaunch" => "launch",
        var s when s.Contains("Codex") => "terminal", var s when s.Contains("Yoyo") => "yoyo",
        "YOYO" => "yoyo",
        var s when s.Contains("WorkBuddy") => "work", var s when s.Contains("DeepSeek") => "spark",
        var s when s.Contains("Hover") => "eye", var s when s.Contains("Notification") => "bell",
        var s when s.Contains("Clock") || s.Contains("Reminder") || s.Contains("Hide") => "clock",
        "Topmost" => "pin", "ShowShadow" => "spark", "ShowTrayIcon" => "grid",
        "StartWithWindows" => "power", "AppLaunch" => "launch", "UseSoftwareRendering" => "screen", _ => "check"
    };
    private static string? Submenu(string key) => key switch
    {
        "EnableHoverExpansion" => "HoverDelayMs", "EnableCompletionNotifications" => "CompletionDisplaySeconds",
        "EnableSystemNotifications" => "SystemNotificationDisplaySeconds", "ResetReminder" => "ResetReminderMinutes",
        "UnchangedAutoHide" => "UnchangedMinutes", "EnableReverseHover" => "hint.reverse", "FullscreenActive" => "hint.fullscreen", _ => null
    };
    internal static bool CanExpand(string key, SessionValues values) => key is "EnableReverseHover" or "FullscreenActive" || values.Enabled(key);
    private void SwitchGrid(params string[] keys)
    {
        keys = keys.Where(values.Visible).ToArray();
        var cols = inner >= 470 ? 2 : 1; var tileWidth = (inner - (cols - 1) * 10) / cols;
        for (var row = 0; row < keys.Length; row += cols)
        {
            for (var col = 0; col < cols && row + col < keys.Length; col++)
            {
                var key = keys[row + col]; var tx = x + 22 + col * (tileWidth + 10);
                var submenu = Submenu(key); var p = submenu is not null ? progress.GetValueOrDefault(key) : 0;
                var start = items.Count;
                var box = new Box(tx, y, tileWidth, 62 + p * 64);
                if (p > .001) Add(VisualKind.Card, box, id: "expanded." + key, style: values.Enabled(key) ? "mint" : "input");
                Add(VisualKind.Toggle, new(tx, y, tileWidth, 62), Catalog.Fields[key].Label,
                    key, key, Icon(key), submenu is null ? "" : "detail");
                if (submenu is not null)
                {
                    details[key] = box;
                    if (p > .001)
                    {
                        var clip = 64 * p;
                        var detailStart = items.Count;
                        if (submenu.StartsWith("hint."))
                            Text(submenu == "hint.reverse" ? "按住 Alt 暂停隐藏；只调整本窗口内的演示状态。" : "全屏时空闲的岛会隐藏；独占全屏不保证覆盖。", tx + 12, y + 65, tileWidth - 24, Math.Min(60, clip), 12, style: "secondary.wrap");
                        else Slider(submenu, tx + 12, y + 65, tileWidth - 24);
                        for (var i = detailStart; i < items.Count; i++) items[i] = items[i] with { NativeHost = p > .98, Clip = box };
                    }
                }
                if (p > .001)
                {
                    overlays.AddRange(items.Skip(start).Select(item => item with { Layer = 1 }));
                    items.RemoveRange(start, items.Count - start);
                }
            }
            y += 72;
        }
    }
    private Scene Build()
    {
        Text("设置", x, 22, cw, 38, 28, true);
        Position(); Appearance(); Components(); Behavior(); Notifications(); Presets(); Updates(); Plugins();
        var expanded = overlays.Where(item => item.Kind == VisualKind.Card).Select(item => item.Bounds).ToArray();
        var combined = items.Select(item => item.Kind != VisualKind.Card && expanded.Any(bounds => bounds.Intersects(item.Bounds)) ? item with { Covered = true } : item).Concat(overlays).ToArray();
        return new(combined, anchors, Math.Max(y + 20, anchors[7] + viewport), details);
    }
    private void Position()
    {
        var card = Begin(0, "位置");
        Action("display", values.Host?.SwitchDisplayText ?? "前往副屏", new(x + cw - 124, anchors[0] + 17, 102, 34), enabled: values.Host?.CanSwitchDisplay ?? true);
        Hint("主屏、副屏分别记忆位置；副屏断开时回到主屏，重新连接后恢复。", 36);
        var mw = Math.Min(inner, values.Host is { DisplayAspectRatio: < 1 } ? 360 : 560);
        var mh = values.Host is { } host ? Math.Clamp(mw / Math.Max(.3, host.DisplayAspectRatio), 250, 640) : mw * .5625;
        var mx = x + 22 + (inner - mw) / 2;
        Add(VisualKind.Monitor, new(mx, y, mw, mh));
        var positions = new[] { "左上", "顶部", "右上", "左下", "底部", "右下" };
        var bw = Math.Min(104, (mw - 50) / 3);
        for (var i = 0; i < positions.Length; i++)
        {
            var px = mx + 16 + i % 3 * (mw - bw - 32) / 2; var py = y + (i < 3 ? 16 : mh - 66);
            Action("position." + i, positions[i], new(px, py, bw, 36), values["PositionPreset"].Equals(positions[i]) ? "position.selected" : "position");
        }
        Text(values.Host is { } display ? display.DisplayLabel + " · " + display.DisplayOrientation : values["Display"] + " · 横屏", mx + mw / 2 - 95, y + mh / 2 - 26, 190, 26, 13, true, "center");
        Text("标准位置 · " + values["PositionPreset"], mx + mw / 2 - 95, y + mh / 2, 190, 26, 13, true, "center");
        y += mh + 18;
        Text("微调位置", x + 22, y + 24, inner - 160, 24, bold: true);
        Text("每次移动 4 px", x + 22, y + 50, inner - 160, 24, 12, style: "secondary");
        var nx = x + cw - 154;
        Action("nudge.up", "向上微调", new(nx + 44, y, 40, 36), "arrow.up");
        Action("nudge.left", "向左微调", new(nx, y + 40, 40, 36), "arrow.left");
        Action("nudge.center", "恢复标准位置", new(nx + 44, y + 40, 40, 36), "dot");
        Action("nudge.right", "向右微调", new(nx + 88, y + 40, 40, 36), "arrow.right");
        Action("nudge.down", "向下微调", new(nx + 44, y + 80, 40, 36), "arrow.down");
        y += 128; SwitchGrid("PutReplyFirstWhenExpandedUp", "AllowExpandedBeyondScreen"); End(card);
    }
    private void Appearance()
    {
        var card = Begin(1, "外观"); Add(VisualKind.Preview, new(x + 22, y, inner, 94)); y += 112;
        Choice("ThemeMode");
        foreach (var key in new[] { "CornerRadius", "Opacity", "IslandWidth", "ExpandedIslandWidth", "IslandHeight", "TextSize" })
        { Slider(key, x + 22, y, inner); y += 68; }
        SwitchGrid("ShowShadow", "Topmost", "ReadyClock");
        Add(VisualKind.Toggle, new(x + 22, y, inner, 62), Catalog.Fields["UseSoftwareRendering"].Label, "UseSoftwareRendering", "UseSoftwareRendering", "screen"); y += 72;
        Hint(values.Host is null ? "可降低内存占用；设置页滚动可能增加 CPU 开销。重启后生效。" : "仅调整灵动岛的渲染方式，重启后生效；原生设置窗口不受此开关影响。", 40);
        Text(values.Host?.RenderingStatus ?? "当前：独立原生设置实验", x + 22, y, inner - 124, 32, 12, style: "secondary");
        Action("renderer", "重启并应用", new(x + cw - 132, y, 110, 32), enabled: values.Host?.RenderingRestartRequired == true); y += 44;
        if (values.Host is not null)
        { Choice("SettingsInterface"); Hint("下次打开设置时生效；也可从托盘直接打开另一种设置界面。", 36); Action("classic.more", "更多设置（经典界面）", new(x + 22, y, inner, 36)); y += 44; }
        End(card);
    }
    private void Components()
    {
        var card = Begin(2, "组件"); SwitchGrid("ShowYoyo", "ShowCodex", "ShowWorkBuddy", "ShowDeepSeek", "ShowDoubao", "ShowQwen", "ShowTrayIcon", "StartWithWindows");
        if (values.Host is { } host)
        {
            Action("providers.rescan", "重新检测应用", new(x + 22, y, inner, 34)); y += 44;
            foreach (var provider in host.Providers.Where(provider => provider.Installed))
            {
                Text(provider.Name + (provider.Installed ? " · 已安装" : " · 未安装"), x + 22, y, inner - 120, 32, 12);
                Action("provider.path." + provider.Key, "选择程序", new(x + cw - 124, y, 102, 32)); y += 42;
            }
        }
        End(card);
    }
    private void Behavior()
    {
        var card = Begin(3, "行为"); Choice("DisplayMode");
        var orderHeight = values.Host is null ? 310 : 90 + state.ProviderOrder.Length * 55;
        Add(VisualKind.Card, new(x + 22, y, inner, orderHeight), style: "mint");
        Text("程序顺序", x + 36, y + 12, inner - 28, 24, bold: true);
        Text(values.Host is null ? "拖动整行或使用箭头调整；更改只保留在本次实验中。" : "拖动整行或使用箭头调整显示顺序。", x + 36, y + 40, inner - 28, 34, 12, style: "secondary.wrap");
        for (var i = 0; i < state.ProviderOrder.Length; i++)
        {
            var name = state.ProviderOrder[i]; var py = y + 80 + i * 55;
            Add(VisualKind.Provider, new(x + 34, py, inner - 24, 48), name, "provider." + name, name, Icon(name), (i + 1).ToString());
            Action("up." + name, "上移 " + name, new(x + cw - 106, py + 8, 30, 32), "arrow.up", i > 0);
            Action("down." + name, "下移 " + name, new(x + cw - 70, py + 8, 30, 32), "arrow.down", i < 3);
        }
        y += orderHeight + 14; SwitchGrid("CodexActivity", "CodexLimits", "YoyoCredits", "WorkBuddyCredits", "AppLaunch", "EnableReverseHover", "EnableHoverExpansion");
        Slider("QuotaScrollSpeed", x + 22, y + 4, inner); y += 68; End(card);
    }
    private void Notifications()
    {
        var card = Begin(4, "提醒与自动隐藏");
        SwitchGrid("EnableCompletionNotifications", "EnableSystemNotifications", "EnableCodexConfirmationNotifications", "EnableConfirmationNotifications", "ResetReminder", "YoyoCheckin", "YoyoLaunch", "FullscreenActive", "UnchangedAutoHide");
        Action("notification.banner", "关闭系统弹窗", new(x + 22, y, inner, 62), "link", icon: "bell"); y += 74;
        Text(values.Host?.NotificationStatus ?? "未开启 · 原系统通知保留", x + 22, y, inner - 240, 34, 12, style: "secondary");
        Action("notification.filters", $"已屏蔽通知（{values.Host?.NotificationFilters.Count ?? 0}）", new(x + cw - 252, y, 138, 34));
        Action("notification.access", "通知授权", new(x + cw - 106, y, 84, 34)); y += 48;
        if (values.Host is not null) HostNotificationFilters();
        Hint("通知按批依次显示；点击通知旁的“不再通知”可屏蔽该来源的具体标题，主动收起可结束本轮通知。", 48);
        Choice("MaxResponseLines"); End(card);
    }
    private void Presets()
    {
        var card = Begin(5, "方案"); Hint("保存当前配置，之后可一键恢复。应用路径和运行状态不会写入方案。", 34);
        var cols = inner >= 510 ? 3 : 1; var tw = (inner - (cols - 1) * 12) / cols;
        for (var i = 0; i < 3; i++)
        {
            var px = x + 22 + i % cols * (tw + 12); var py = y + i / cols * 154;
            Add(VisualKind.Card, new(px, py, tw, 140), style: "input");
            var key = i == 0 ? "PresetName" : "PresetName" + (i + 1);
            Add(VisualKind.Edit, new(px + 12, py + 12, tw - 24, 28), Catalog.Fields[key].Label, key, key, enabled: values.Host?.PresetsReady != false);
            Text(values.Host?.Presets.FirstOrDefault(p => p.Slot == i + 1)?.Summary ?? (values.HasPreset(i) ? "已保存在本窗口" : "尚未保存"), px + 12, py + 48, tw - 24, 24, 12, style: "secondary");
            var bw = (tw - 30) / 2;
            Action("preset.save." + i, "保存当前", new(px + 12, py + 88, bw, 32), enabled: values.Host?.PresetsReady != false);
            Action("preset.load." + i, "应用", new(px + 18 + bw, py + 88, bw, 32), enabled: values.HasPreset(i));
        }
        y += (cols == 3 ? 1 : 3) * 154; End(card);
    }
    private void Updates()
    {
        var card = Begin(6, "应用更新"); Hint(values.Host is { } host ? "当前版本：" + host.Version : "当前回滚基线：0.9.1-preview.5", 24);
        Add(VisualKind.Toggle, new(x + 22, y, inner / 2, 62), "启动时自动检查", "AutoCheckForUpdates", "AutoCheckForUpdates", "update");
        Action("update.check", "检查更新", new(x + cw - 246, y + 13, 100, 36), enabled: values.Host?.UpdateBusy != true);
        Action("update.install", "下载并安装", new(x + cw - 134, y + 13, 112, 36), enabled: values.Host?.CanInstallUpdate == true); y += 78;
        Hint(values.Host?.UpdateStatus ?? "尚未检查更新", 36);
        Text("GitHub · AI-Dynamic-Island", x + 22, y, inner - 178, 34, 12);
        Action("project.open", "跳转", new(x + cw - 188, y, 72, 34));
        Action("project.copy", "复制地址", new(x + cw - 106, y, 84, 34)); y += 44; End(card);
    }
    private void Plugins()
    {
        if (values.Host is not null) { HostPlugins(); return; }
        anchors[7] = y;
        Text("插件", x, y, cw - 240, 28, 18, true);
        Action("plugin.install", "从文件安装", new(x + cw - 222, y, 116, 36));
        Action("plugin.refresh", "刷新列表", new(x + cw - 96, y, 96, 36)); y += 44;
        Text("按需安装和启用，未安装的插件不影响普通灵动岛。", x, y, cw, 42, 12, style: "secondary.wrap"); y += 52;
        Plugin("official", "Magic 视界适配", "0.1.1", "进入 Magic 视界后使用顶部原生样式状态栏，退出后恢复普通灵动岛。", "DemoPluginOne", "MagicDuration", "MagicBlink");
        Plugin("community", "Magic 视界社区版适配", "0.3.1", "以原生模块接入社区版顶部栏，保留当前选定的模块位置。", "DemoPluginTwo", "CommunityDuration", "CommunityBlink");
        Text("共 2 个插件 · 本页为界面演示，不会安装或卸载实际插件。", x, y + 8, cw, 48, 12, style: "secondary.wrap"); y += 64;
    }
    private void Plugin(string id, string name, string version, string desc, string key, string duration, string blink)
    {
        var top = y; var p = progress.GetValueOrDefault("plugin." + id); var detailHeight = id == "community" ? 292 : 240;
        Add(VisualKind.Card, new(x, top, cw, 112 + detailHeight * p), id: "plugin.card." + id, style: "plugin");
        Action("plugin.expand." + id, name, new(x + 20, top + 20, cw - 132, 72), "plugin.header", icon: id == "official" ? "screen" : "grid");
        items[^1] = items[^1] with { Detail = desc, Badge = "v" + version };
        Add(VisualKind.BareToggle, new(x + cw - 102, top + 32, 48, 30), "启用 " + name, key, key);
        Action("plugin.chevron." + id, "展开或收起 " + name, new(x + cw - 44, top + 28, 28, 38), p > .5 ? "chevron.up" : "chevron.down");
        if (p > .001)
        {
            var detailStart = items.Count;
            y = top + 112; Add(VisualKind.Line, new(x + 20, y, cw - 40, 1)); y += 18;
            Text("当前状态", x + 22, y, 120, 26, 12, style: "secondary");
            Text(values.Enabled(key) ? "普通模式 · 等待进入 Magic 视界" : "已停用", x + 144, y, inner - 122, 26, 12, true, "right"); y += 40;
            Slider(duration, x + 22, y, inner); y += 66; Slider(blink, x + 22, y, inner); y += 66;
            if (id == "community") Choice("CommunityPosition");
            Text("可随时停用或卸载。", x + 22, y, inner - 100, 34, 12, style: "secondary");
            Action("plugin.remove." + id, "卸载", new(x + cw - 90, y, 68, 34), "danger");
            for (var i = detailStart; i < items.Count; i++) items[i] = items[i] with { NativeHost = p > .98, Clip = new(x, top, cw, 112 + detailHeight * p) };
        }
        y = top + 112 + detailHeight * p + 16;
    }
}

internal sealed record Palette(uint Background, uint Sidebar, uint Card, uint Input, uint Border, uint Text, uint Secondary, uint Accent, uint Track, uint Mint, uint MintBorder, uint Preview)
{
    internal static readonly Palette Light = new(0xFFF5F7FB, 0xFFE9EDF4, 0xFFFFFFFF, 0xFFF7F8FA, 0xFFE2E5EA, 0xFF182033, 0xFF657087, 0xFF10A56F, 0xFFE9EBEF, 0xFFF1FBF7, 0xFFB4EAD5, 0xFFEEF1F7);
    internal static readonly Palette Dark = new(0xFF111620, 0xFF171E2A, 0xFF1B2230, 0xFF242C3A, 0xFF3A4557, 0xFFF2F5FF, 0xFF9AA5BC, 0xFF10A56F, 0xFF354052, 0xFF203B35, 0xFF357C65, 0xFF111620);
    internal static Palette For(SessionValues values) => values["ThemeMode"].Equals("深色") || values["ThemeMode"].Equals("系统") && values.Host?.IsDarkTheme == true ? Dark : Light;
}
