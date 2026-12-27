namespace Island.NativeSettings;

internal static class SkinRenderer
{
    private static readonly string[] NavIcons = ["position", "appearance", "grid", "behavior", "bell", "check", "github", "grid"];
    private static readonly uint[] NavColors = [0xFF657087, 0xFF8FA0FF, 0xFF3ED598, 0xFFD9A900, 0xFFF2686F, 0xFF3ED598, 0xFF182033, 0xFF8FA0FF];
    internal static Box NavigationIconBox(Box bounds)
    {
        var expanded = Math.Clamp((bounds.W - 46) / 118, 0, 1);
        return new(bounds.X + 8 + expanded * 2, bounds.Y + 6, 30, 30);
    }
    internal static IEnumerable<Visual> Navigation(double width)
    {
        for (var i = 0; i < Catalog.Pages.Length; i++)
            yield return new("nav." + i, VisualKind.Nav, new(18, 100 + i * 48, width - 36, 42), Catalog.Pages[i].Name, i.ToString(), NavIcons[i]);
        yield return new("nav.collapse", VisualKind.Button, new(22, 0, 40, 40), "收起或展开目录", Style: "arrow.navigation",
            Rotation: -90 + Math.Clamp((width - 82) / 118, 0, 1) * 180);
    }
    internal static void Sidebar(Canvas c, double width, double height, Palette p)
    {
        c.Fill(new(0, 0, width, height), p.Sidebar);
        c.Round(new(22, 26, 42, 42), UiMetrics.CornerRadius, 0xFF182033);
        c.Dot(new(31, 44, 7, 7), p.Accent); c.Dot(new(40, 44, 7, 7), 0xFF8FA0FF); c.Dot(new(49, 44, 7, 7), 0xFFF2C94C);
        var fade = Math.Clamp((width - 82) / 118, 0, 1);
        c.Text("AI Dynamic", new(74, 26, width - 80, 24), 15, Mix(p.Sidebar, p.Text, fade), true);
        c.Text("Island", new(74, 50, width - 80, 22), 13, Mix(p.Sidebar, p.Secondary, fade));
    }
    internal static void Scene(Canvas c, Scene scene, double width, double height, double scroll, SessionValues values, PresentationState state, bool includeControls)
    {
        var p = Palette.For(values); c.Fill(new(0, scroll, width, height), p.Background);
        var visible = new Box(0, scroll, width, height);
        foreach (var item in scene.Items)
            if (!item.Covered && item.Bounds.Intersects(visible) && (includeControls || !item.IsControl))
            { using var clip = item.Clip is { } bounds ? c.Clip(bounds) : null; Item(c, item, values, state); }
    }
    internal static void Item(Canvas c, Visual item, SessionValues values, PresentationState state, bool hover = false, bool focus = false, double? transition = null, int selected = -1)
    {
        var p = Palette.For(values); var b = item.Bounds; var muted = !item.Enabled;
        var text = muted ? Mix(p.Text, p.Card, .58) : p.Text;
        switch (item.Kind)
        {
            case VisualKind.Card:
                c.Round(b, UiMetrics.CornerRadius,
                    item.Style == "mint" ? p.Mint : item.Style == "input" ? p.Input : p.Card,
                    item.Style == "mint" ? p.MintBorder : item.Style is "input" or "plugin" ? p.Border : 0); break;
            case VisualKind.Text:
                if (item.Style == "badge") c.Round(b, UiMetrics.CornerRadius, p.Input);
                c.Text(item.Text, b, item.Size, item.Style.StartsWith("secondary") || item.Style == "badge" ? p.Secondary : p.Text,
                    item.Bold, item.Style, item.Style.Contains("wrap")); break;
            case VisualKind.Line:
                if (item.Style == "track") c.Round(b, 4, p.Track); else c.Fill(b, p.Border); break;
            case VisualKind.Preview:
                c.Round(b, UiMetrics.CornerRadius, p.Preview);
                var iw = Math.Min(b.W - 28, Convert.ToDouble(values["IslandWidth"]) + 56); var ih = Math.Min(64, Convert.ToDouble(values["IslandHeight"]) + 4);
                var island = new Box(b.X + (b.W - iw) / 2, b.Y + (b.H - ih) / 2, iw, ih);
                c.Round(island.Move(0, 2), Convert.ToDouble(values["CornerRadius"]), Mix(p.Preview, p.Text, .07));
                c.Round(island, Convert.ToDouble(values["CornerRadius"]), p.Card, p.Border);
                c.Text("全部就绪", new(island.X + 16, island.Y, 72, island.H), 12, p.Accent, true);
                c.Round(new(island.X + 98, island.Y + island.H / 2 - 2, Math.Max(15, iw - 174), 4), 2, 0xAA8FA0FF);
                for (var i = 0; i < 3; i++) c.Dot(new(island.Right - 53 + i * 15, island.Y + island.H / 2 - 3.5, 7, 7), p.Accent);
                break;
            case VisualKind.Monitor:
                c.Round(b, UiMetrics.CornerRadius, p.Preview, p.Border, 1.8);
                c.Round(new(b.X + 16, b.Bottom - 28, b.W - 32, 16), 8, p.Track);
                c.Round(new(b.X + b.W / 2 - 108, b.Y + b.H / 2 - 36, 216, 76), UiMetrics.CornerRadius, p.Input, p.Border); break;
            case VisualKind.Toggle:
            case VisualKind.BareToggle:
                var on = values.Enabled(item.Key); var t = transition ?? (on ? 1d : 0d);
                if (item.Kind == VisualKind.Toggle)
                {
                    c.Round(new(b.X + 1, b.Y + 1, b.W - 2, b.H - 2), UiMetrics.CornerRadius, Mix(p.Card, 0xFF3ED598, .032 + t * .038), Mix(p.Card, 0xFF3ED598, .19 + t * .19), 1.5);
                    c.Round(new(b.X + 11, b.Y + 12, 38, 38), UiMetrics.CornerRadius, Mix(0xFF8B96A8, 0xFF43A878, t));
                    if (NativeAppIcons.ProviderFor(item.Key) is not { } provider || !c.AppIcon(provider, new(b.X + 18, b.Y + 19, 24, 24)))
                        c.Icon(item.Icon, new(b.X + 21, b.Y + 22, 18, 18), 0xFFFFFFFF);
                    c.Text(item.Text, new(b.X + 59, b.Y, b.W - 122, b.H), 13.5, text, true);
                }
                var track = item.Kind == VisualKind.BareToggle ? new Box(b.X, b.Y + (b.H - 26) / 2, 48, 26) : new Box(b.Right - 56, b.Y + (b.H - 24) / 2, 44, 24);
                c.Round(track, 15, Mix(0xFFAAB2C0, 0xFF43A878, t));
                var d = track.H - 6;
                c.Dot(new(track.X + 3 + (track.W - d - 6) * t, track.Y + 3, d, d), 0xFFFFFFFF); break;
            case VisualKind.Slider:
                var field = values.Field(item.Key); var fraction = (Convert.ToDouble(values[item.Key]) - field.Min) / Math.Max(1, field.Max - field.Min);
                var channel = new Box(b.X + 12, b.Y + b.H / 2 - 8, b.W - 24, 16);
                c.Round(channel, 8, p.Track); c.Round(channel with { W = channel.W * fraction }, 8, muted ? p.MintBorder : p.Accent);
                var cx = channel.X + channel.W * fraction;
                c.Dot(new(cx - 13, b.Y + b.H / 2 - 11, 26, 26), Mix(p.Border, p.Text, .10));
                c.Dot(new(cx - 12, b.Y + b.H / 2 - 12, 24, 24), 0xFFFFFFFF); break;
            case VisualKind.Choice:
                c.Round(new(b.X + .5, b.Y + .5, b.W - 1, b.H - 1), UiMetrics.CornerRadius, hover ? p.Mint : p.Input, focus ? p.Accent : p.Border);
                c.Text(values[item.Key].ToString()!, new(b.X + 12, b.Y, b.W - 42, b.H), 12, text);
                Chevron(c, new(b.Right - 28, b.Y + b.H / 2 - 5, 14, 10), (transition ?? 0) * 180, p == Palette.Light ? 0xFF8B9099 : p.Secondary); break;
            case VisualKind.Edit:
                c.Round(b, UiMetrics.CornerRadius, p.Input, focus ? p.Accent : 0);
                c.Text(values[item.Key].ToString()!, new(b.X + 4, b.Y, b.W - 8, b.H), 13, text, true); break;
            case VisualKind.Nav:
                var index = int.Parse(item.Key); var active = selected == index;
                c.Round(b, UiMetrics.CornerRadius, active ? p.Mint : hover ? Mix(p.Sidebar, p.Card, .5) : p.Sidebar, active ? p.MintBorder : 0, 1.2);
                var iconBox = NavigationIconBox(b);
                c.Round(iconBox, UiMetrics.CornerRadius, index == 6 ? 0xFF182033 : Mix(p.Sidebar, NavColors[index], .12)); c.Icon(item.Icon, new(iconBox.X + 7, iconBox.Y + 7, 16, 16), index == 6 ? 0xFFFFFFFF : NavColors[index]);
                c.Text(item.Text, new(b.X + 51, b.Y, b.W - 60, b.H), 14, Mix(p.Sidebar, p.Text, Math.Clamp((b.W - 46) / 118, 0, 1)), active); break;
            case VisualKind.Provider:
                c.Round(b, UiMetrics.CornerRadius, p.Input, hover || focus ? p.Accent : p.Border);
                for (var i = 0; i < 6; i++) c.Dot(new(b.X + 10 + i % 2 * 5, b.Y + 15 + i / 2 * 6, 2, 2), p.Secondary);
                c.Round(new(b.X + 30, b.Y + 6, 36, 36), UiMetrics.CornerRadius, 0xFF43A878);
                if (NativeAppIcons.ProviderFor(item.Key) is not { } rowProvider || !c.AppIcon(rowProvider, new(b.X + 35, b.Y + 11, 26, 26)))
                    c.Icon(item.Icon, new(b.X + 39, b.Y + 15, 18, 18), 0xFFFFFFFF);
                c.Text(item.Text, new(b.X + 77, b.Y + 4, b.W - 164, 22), 13, text, true);
                c.Text("第 " + item.Style + " 位", new(b.X + 77, b.Y + 25, b.W - 164, 20), 11, p.Secondary); break;
            case VisualKind.Button:
                Button(c, item, p, text, hover, focus, state); break;
        }
        if (focus && item.Kind is not (VisualKind.Choice or VisualKind.Edit))
            c.Round(new(b.X + 2, b.Y + 2, b.W - 4, b.H - 4), UiMetrics.CornerRadius - 2, 0, p.Accent, 1.5);
    }
    private static void Button(Canvas c, Visual item, Palette p, uint text, bool hover, bool focus, PresentationState state)
    {
        var b = item.Bounds; var style = item.Style;
        if (style == "plugin.header")
        {
            c.Fill(b, p.Card);
            var iconKey = item.Icon.StartsWith("plugin:") ? item.Icon : item.Id == "plugin.expand.official" ? "magic" : item.Icon;
            if (!c.AppIcon(iconKey, new(b.X, b.Y + 4, 44, 44)))
            {
                c.Round(new(b.X, b.Y + 4, 44, 44), UiMetrics.CornerRadius, 0xFF43A878);
                c.Icon(item.Icon, new(b.X + 11, b.Y + 15, 22, 22), 0xFFFFFFFF);
            }
            var nameWidth = Math.Min(Math.Min(230, item.Text.Length * 16), b.W - 142);
            c.Text(item.Text, new(b.X + 68, b.Y, nameWidth, 32), 16, p.Text, true);
            var badge = new Box(b.X + 76 + nameWidth, b.Y + 5, 58, 22); c.Round(badge, UiMetrics.CornerRadius, p.Input);
            c.Text(item.Badge, badge, 11, p.Secondary, align: "center");
            c.Text(item.Detail, new(b.X + 68, b.Y + 38, b.W - 68, 34), 12, p.Secondary, wrap: true); return;
        }
        var selected = style == "position.selected";
        var fill = style.StartsWith("chevron.") ? p.Card : style == "danger" ? Mix(p.Card, 0xFFE5534B, .07) : style == "dot" ? p.Mint : hover || selected ? p.Mint : p.Input;
        var surface = new Box(b.X + 1, b.Y + 1, b.W - 2, b.H - 2);
        c.Round(surface, style == "dot" ? Math.Min(surface.W, surface.H) / 2 : UiMetrics.CornerRadius, fill, style.StartsWith("chevron.") || style == "danger" || style == "dot" ? 0 : selected || focus ? p.Accent : p.Border, selected ? 1.8 : 1);
        if (style.StartsWith("arrow.") || style.StartsWith("chevron."))
        {
            var ib = new Box(b.X + (b.W - 16) / 2, b.Y + (b.H - 12) / 2, 16, 12);
            var color = item.Enabled ? p.Secondary : Mix(p.Secondary, p.Card, .6);
            if (style == "arrow.navigation") Chevron(c, ib, item.Rotation, color);
            else if (item.Id.StartsWith("plugin.chevron.")) Chevron(c, ib, state.ProgressOf("plugin." + item.Id.Split('.')[2]) * 180, color);
            else if (style.EndsWith("up") || style.EndsWith("down")) Chevron(c, ib, style.EndsWith("up") ? 180 : 0, color);
            else Chevron(c, ib, style.EndsWith("left") ? 90 : -90, color);
        }
        else if (style == "dot") c.Dot(new(b.X + b.W / 2 - 4, b.Y + b.H / 2 - 4, 8, 8), p.Accent);
        else if (style.StartsWith("position"))
        {
            c.Dot(new(b.X + 12, b.Y + b.H / 2 - 3.5, 7, 7), selected ? p.Accent : p.Secondary);
            c.Text(item.Text, new(b.X + 25, b.Y, b.W - 34, b.H), 12, text, true, "center");
        }
        else if (style == "link")
        {
            c.Round(new(b.X + 12, b.Y + 12, 36, 36), UiMetrics.CornerRadius, 0xFF43A878); c.Icon(item.Icon, new(b.X + 21, b.Y + 21, 18, 18), 0xFFFFFFFF);
            c.Text(item.Text, new(b.X + 60, b.Y + 6, b.W - 94, 26), 13, text, true);
            c.Text("前往 Windows 通知设置", new(b.X + 60, b.Y + 33, b.W - 94, 20), 11, p.Secondary);
            c.Text("›", new(b.Right - 28, b.Y, 18, b.H), 22, p.Secondary);
        }
        else c.Text(item.Text, b, 12, style == "danger" ? 0xFFE5534B : text, false, "center");
    }
    internal static (double X, double Y)[] ChevronPoints(Box b, double degrees)
    {
        // Baseline WPF path: M2,4 L7,9 L12,4; uniform stretch, round caps.
        var angle = degrees * Math.PI / 180; var cosine = Math.Cos(angle); var sine = Math.Sin(angle);
        return new[] { (-.5, -.25), (0d, .25), (.5, -.25) }.Select(point =>
            (b.X + b.W / 2 + b.W * (point.Item1 * cosine - point.Item2 * sine),
             b.Y + b.H / 2 + b.W * (point.Item1 * sine + point.Item2 * cosine))).ToArray();
    }
    private static void Chevron(Canvas c, Box b, double degrees, uint color)
    {
        var points = ChevronPoints(b, degrees);
        c.Line(points[0].X, points[0].Y, points[1].X, points[1].Y, color, 1.8, true);
        c.Line(points[1].X, points[1].Y, points[2].X, points[2].Y, color, 1.8, true);
    }
    internal static void DropdownOutline(Canvas c, Box bounds, SessionValues values)
    {
        var p = Palette.For(values); const double inset = .6;
        c.Round(new(bounds.X + inset, bounds.Y + inset, bounds.W - inset * 2, bounds.H - inset * 2),
            UiMetrics.CornerRadius - inset, 0, Mix(p.Card, p.Secondary, .48), 1.2);
    }
    internal static uint Mix(uint a, uint b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        uint Part(int shift) => (uint)Math.Round(((a >> shift) & 255) * (1 - t) + ((b >> shift) & 255) * t);
        return (Part(24) << 24) | (Part(16) << 16) | (Part(8) << 8) | Part(0);
    }
}
