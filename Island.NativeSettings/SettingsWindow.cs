using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Island.NativeSettings;

internal sealed partial class SettingsWindow : IDisposable
{
    private const string RootClass = "ADI.NativeSettings.Skinned", ViewClass = "ADI.NativeSettings.Viewport", FrameClass = "ADI.NativeSettings.LayoutFrame";
    [ThreadStatic] private static SettingsWindow? current;
    private static readonly Native.WindowProcedure Procedure = Dispatch;
    private static readonly Native.SubclassProcedure SkinProcedure = Subclass;
    private readonly SessionValues values;
    private readonly PresentationState presentation = new();
    private readonly nint instance = Native.GetModuleHandleW(null);
    private readonly Dictionary<string, Slot> slots = [];
    private readonly Dictionary<nint, Slot> byHandle = [];
    private readonly Dictionary<string, Motion> switchMotions = [];
    private readonly ScrollMotion scroll = new();
    private readonly Motion sidebar = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly PixelSurface viewportPixels = new(), controlPixels = new();
    private DrawingResources? drawing;
    private readonly object iconGate = new();
    private NativeAppIcons? icons, pendingIcons;
    private bool iconsClosed;
    private readonly bool hostIconsEnabled;
    private long iconLoadRevision;
    private Dictionary<string, byte[]?> pluginIconSources = [];
    private string iconProviderPaths = "";
    private const uint IconsReady = 0x8021;
    internal NativeAppIcons.IconResult[] IconResults => icons?.Results.ToArray() ?? [];
    private Scene scene = null!;
    private Scene? backdropScene;
    private double backdropScroll;
    private bool presenting;
    private int comboDrawCalls, comboMeasureCalls;
    internal int WheelPackets { get; private set; }
    internal int PresentationRequests { get; private set; }
    internal int NavigationFramePaints { get; private set; }
    private const uint RoundComboMessage = 0x8022;
    private double RenderScroll => Math.Round(scroll.Current * dpi / 96d) * 96d / dpi;
    private double RenderSidebar => Math.Round(sidebar.Current * dpi / 96d) * 96d / dpi;
    private nint root, viewport;
    private uint dpi;
    private double width, height, viewWidth, viewHeight;
    private bool frameTimer, suspended, disposed, suppressChanges, constructing = true;
    private double previousFrame;
    private int selected;
    private string? hover, dragProvider;
    private Native.Point dragStart;
    private bool dragging;
    internal string? FatalError { get; private set; }
    internal bool Closing { get; private set; }
    internal List<double> TimerIntervals { get; } = [];
    internal bool MotionEnabled { get; }
    internal int NativeControlCount => slots.Count;
    internal bool AnimationTimerActive => frameTimer;
    internal uint Dpi => dpi;
    internal nint Handle => root;
    internal int SelectedPage => selected;
    internal double ScrollPosition => scroll.Current;
    internal double MaximumScroll => Math.Max(0, scene.Height - viewHeight);
    internal long BufferBytes => viewportPixels.Bytes + controlPixels.Bytes + navigationPixels.Bytes + brandPixels.Bytes;
    internal event Action<double>? Tick;

    internal SettingsWindow(SessionValues values, bool noActivate = false, bool loadIcons = true)
    {
        this.values = values; current = this;
        hostIconsEnabled = loadIcons;
        MotionEnabled = !Native.SystemAnimationPreference(0x1042, 0, out var animation, 0) || animation != 0;
        ReadWheelPreference();
        var controls = new Native.Controls { Size = (uint)Marshal.SizeOf<Native.Controls>(), Classes = 0x40FF };
        if (!Native.InitCommonControlsEx(ref controls)) throw new Win32Exception();
        foreach (var name in new[] { RootClass, ViewClass, FrameClass })
        {
            var wc = new Native.WindowClass { Size = (uint)Marshal.SizeOf<Native.WindowClass>(), Procedure = Marshal.GetFunctionPointerForDelegate(Procedure),
                Instance = instance, Name = name, Cursor = Native.LoadCursorW(0, 32512), Icon = Native.LoadIconW(0, 32512) };
            if (Native.RegisterClassExW(ref wc) == 0) throw new Win32Exception();
        }
        dpi = Native.GetDpiForSystem(); sidebar.Reset(values.Host?.NavigationCollapsed == true ? 82 : 200);
        if (values.Host is { } host) presentation.LoadProviderOrder(host.ProviderOrder);
        Native.SystemParametersInfoW(0x30, 0, out var work, 0);
        var rw = Math.Min(Scale(920), work.Width - Scale(32)); var rh = Math.Min(Scale(720), work.Height - Scale(32));
        root = Native.CreateWindowExW(Native.Composited | (noActivate ? 0x08000000 : 0), RootClass, values.Host is null ? "AI Dynamic Island · 原生设置实验 0.2.4" : "AI Dynamic Island · 设置", Native.OverlappedWindow | Native.ClipChildren,
            work.Left + Math.Max(0, (work.Width - rw) / 2), work.Top + Math.Max(0, (work.Height - rh) / 2), rw, rh, 0, 0, instance, 0);
        if (root == 0) throw new Win32Exception();
        dpi = Native.GetDpiForWindow(root); drawing = new DrawingResources(dpi);
        viewport = Native.CreateWindowExW(0x10000, ViewClass, "设置内容", Native.Child | Native.Visible | Native.ClipChildren | Native.ClipSiblings,
            0, 0, 1, 1, root, 200, instance, 0);
        if (viewport == 0) throw new Win32Exception();
        navigationFrame = Native.CreateWindowExW(Native.Transparent, FrameClass, "目录过渡画面", Native.Child | Native.ClipSiblings,
            0, 0, 1, 1, root, 201, instance, 0);
        if (navigationFrame == 0) throw new Win32Exception();
        var corner = 2; Native.DwmSetWindowAttribute(root, 33, ref corner, sizeof(int));
        constructing = false; Resize();
        if (loadIcons) BeginIconLoad();
    }
    private void BeginIconLoad()
    {
        var revision = Interlocked.Increment(ref iconLoadRevision);
        var plugins = values.Host?.Plugins.ToArray();
        if (values.Host is { } host) RememberIconSources(host);
        _ = Task.Run(() =>
        {
            NativeAppIcons? loaded = null;
            try
            {
                loaded = NativeAppIcons.Load(plugins);
                lock (iconGate)
                {
                    if (iconsClosed || revision != iconLoadRevision) return;
                    pendingIcons?.Dispose(); pendingIcons = loaded; loaded = null;
                    if (!Native.PostMessageW(root, IconsReady, 0, 0)) { pendingIcons.Dispose(); pendingIcons = null; }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
            finally { loaded?.Dispose(); }
        });
    }
    private void ApplyIcons()
    {
        lock (iconGate)
        {
            if (iconsClosed || pendingIcons is null) return;
            var old = icons; icons = pendingIcons; pendingIcons = null; drawing!.Icons = icons;
            backdropScene = null;
            var appIcon = icons.Handle("app");
            if (appIcon != 0) { Native.Send(root, 0x80, 0, appIcon); Native.Send(root, 0x80, 1, appIcon); }
            old?.Dispose();
        }
        Invalidate();
    }
    internal void Show(bool activate = true) { Native.ShowWindow(root, activate ? 1 : 4); Native.UpdateWindow(root); }
    internal void Hide() => Native.ShowWindow(root, 0);
    internal void Close() { if (root != 0) Native.DestroyWindow(root); }
    internal void StartBenchmarkClock(uint milliseconds = 100) => Native.SetTimer(root, 2, milliseconds, 0);
    internal void StopBenchmarkClock() => Native.KillTimer(root, 2);
    internal void RevealField(string key)
    {
        var item = scene.Controls.FirstOrDefault(item => item.Key == key);
        if (item is not null) ScrollTo(Math.Max(0, item.Bounds.Y - 180), Native.IsWindowVisible(root));
    }
    internal int MessageLoop()
    {
        int code;
        while ((code = Native.GetMessageW(out var message, 0, 0, 0)) > 0)
        {
            if (message.Id == 0x100 && message.WParam == 0x1B &&
                !slots.Values.Any(slot => slot.Item.Kind == VisualKind.Choice && Native.Send(slot.Handle, 0x157, 0, 0) != 0) && CloseDetails()) continue;
            if (!Native.IsDialogMessageW(root, ref message)) { Native.TranslateMessage(ref message); Native.DispatchMessageW(ref message); }
        }
        return code < 0 ? 1 : FatalError is null ? 0 : 2;
    }
    private bool CloseDetails()
    {
        var open = presentation.Progress.Keys.Where(presentation.IsOpen).ToArray();
        foreach (var key in open) presentation.Expand(key, false, Now, MotionEnabled);
        if (open.Length == 0) return false;
        Reflow(true); return true;
    }
    private double Now => clock.Elapsed.TotalMilliseconds;
    internal void SelectPage(int index, bool animate = true)
    {
        if (index < 0 || index >= Catalog.Pages.Length) return;
        selected = index; ScrollTo(index == 0 ? 0 : Math.Max(0, scene.Anchors[index] - 24), animate);
    }
    internal void ScrollTo(double value, bool animate = true)
    {
        scroll.Retarget(Math.Clamp(value, 0, MaximumScroll), Now, animate && MotionEnabled ? 230 : 0);
        if (!scroll.Active) selected = scene.SectionAt(scroll.Current);
        SyncControls(); Invalidate(true); UpdateTimer();
    }
    private uint wheelLines;
    private void ReadWheelPreference() => wheelLines = Native.GetWheelScrollLines(0x68, 0, out var lines, 0) ? lines : 3;
    internal void ScrollWheel(short delta)
    {
        WheelPackets++;
        var before = scroll.Current;
        scroll.AddWheel(delta, wheelLines, viewHeight, MaximumScroll, Now, MotionEnabled);
        // High-resolution input can arrive much faster than painting. Accumulate
        // it here; only the frame clock moves HWNDs and redraws during motion.
        if (!scroll.Active && scroll.Current != before)
        { selected = scene.SectionAt(scroll.Current); SyncControls(); Invalidate(true); }
        UpdateTimer();
    }
    internal void SetDetail(string key, bool expanded, bool animate = true)
    {
        if (!key.StartsWith("plugin.") && !SceneBuilder.CanExpand(key, values)) return;
        presentation.Expand(key, expanded, Now, animate && MotionEnabled); Reflow(true);
    }
    internal void ToggleNavigation(bool animate = true)
    { sidebar.Retarget(sidebar.Target > 110 ? 82 : 200, Now, animate && MotionEnabled ? 280 : 0); RequestHost("navigation", value: sidebar.Target < 110); Resize(); UpdateTimer(); }
    private void Resize()
    {
        if (constructing || viewport == 0) return;
        Native.GetClientRect(root, out var client); width = client.Width * 96d / dpi; height = client.Height * 96d / dpi;
        viewWidth = Math.Max(460, width - RenderSidebar); viewHeight = Math.Max(200, height - 28);
        Reflow();
    }
    private void Reflow(bool contentOnly = false)
    {
        scene = SceneBuilder.Build(viewWidth, viewHeight, values, presentation);
        if (scroll.Target > MaximumScroll) scroll.Retarget(MaximumScroll, Now, 0);
        SyncControls(); Invalidate(contentOnly); UpdateTimer();
    }
    private void SyncControls()
    {
        if (constructing || scene is null) return;
        layoutDepth++;
        try { SyncControlPositions(); }
        finally { layoutDepth--; }
    }
    private void SyncControlPositions()
    {
        var visible = new Box(0, RenderScroll - 120, viewWidth, viewHeight + 240); var desired = new HashSet<string>();
        var positions = new List<Native.Position>();
        // The viewport now joins its siblings in one root batch instead of moving
        // ahead of the navigation controls. Descendant batches remain NOREDRAW.
        var bounds = new Box(RenderSidebar, 0, viewWidth, viewHeight);
        if (viewportBounds != bounds)
        {
            positions.Add(new(viewport, root, Scale(bounds.X), 0, Scale(bounds.W), Scale(bounds.H), Native.NoZOrder));
            viewportBounds = bounds;
        }
        foreach (var original in SkinRenderer.Navigation(RenderSidebar))
        {
            var item = original.Id == "nav.collapse" ? original with { Bounds = original.Bounds with { Y = height - 62 } } : original;
            Sync(item, root, item.Bounds, positions); desired.Add(item.Id);
        }
        foreach (var item in scene.Controls)
        {
            if (!item.Bounds.Intersects(visible)) continue;
            Sync(item, viewport, item.Bounds.Move(0, -RenderScroll), positions); desired.Add(item.Id);
        }
        foreach (var slot in slots.Values)
            if (!desired.Contains(slot.Item.Id) && slot.Visible)
            { positions.Add(new(slot.Handle, slot.Parent, 0, 0, 0, 0, 1 | 2 | Native.NoZOrder | Native.HidePosition)); slot.Visible = false; }
        PositionNavigationFrame(positions);
        Native.ApplyPositions(positions);
    }
    private void Sync(Visual item, nint parent, Box box, List<Native.Position> positions)
    {
        if (slots.TryGetValue(item.Id, out var previous) && previous.Item.Kind != item.Kind)
        { Native.DestroyWindow(previous.Handle); byHandle.Remove(previous.Handle); slots.Remove(item.Id); }
        if (!slots.TryGetValue(item.Id, out var slot))
        {
            var className = item.Kind switch { VisualKind.Slider => "msctls_trackbar32", VisualKind.Choice => "COMBOBOX", VisualKind.Edit => "EDIT", _ => "BUTTON" };
            var style = item.Kind switch { VisualKind.Toggle or VisualKind.BareToggle => 3,
                VisualKind.Nav => 9 | (item.Key == "0" ? 0x20000 : 0), VisualKind.Slider => 0x50,
                VisualKind.Choice => 3 | 0x10 | 0x200 | Native.VScroll, VisualKind.Edit => 0x80, _ => 0 };
            var caption = item.Kind == VisualKind.Slider ? values.Field(item.Key).Label : item.Text;
            var handle = Native.CreateWindowExW(0, className, caption, Native.Child | Native.TabStop | Native.ClipSiblings | style,
                0, 0, 1, 1, parent, 1000 + slots.Count, instance, 0);
            if (handle == 0) throw new Win32Exception();
            slot = new Slot(item, handle, parent); slots.Add(item.Id, slot); byHandle.Add(handle, slot);
            Native.Send(handle, 0x30, drawing!.Font(13, false, true), 0);
            if (item.Kind == VisualKind.Slider)
            {
                var field = values.Field(item.Key); Native.Send(handle, 0x407, 0, field.Min); Native.Send(handle, 0x408, 0, field.Max);
                Native.Send(handle, 0x41B, Scale(24), 0);
            }
            if (item.Kind == VisualKind.Choice)
            {
                foreach (var choice in values.Field(item.Key).Choices!) Native.SendText(handle, 0x143, 0, choice);
                Native.Send(handle, 0x153, -1, Scale(30)); Native.Send(handle, 0x153, 0, Scale(32));
            }
            if (item.Kind == VisualKind.Edit) Native.Send(handle, 0xC5, 80, 0);
            if (!Native.SetWindowSubclass(handle, SkinProcedure, 1, 0)) throw new Win32Exception();
            ApplyValue(slot);
        }
        var oldLayer = slot.Item.Layer; slot.Item = item;
        if (item.Kind == VisualKind.Slider)
        {
            var field = values.Field(item.Key);
            if (slot.SliderMinimum != field.Min || slot.SliderMaximum != field.Max)
            { Native.Send(slot.Handle, 0x407, 0, field.Min); Native.Send(slot.Handle, 0x408, 0, field.Max); slot.SliderMinimum = field.Min; slot.SliderMaximum = field.Max; }
        }
        if (slot.Placed != box || !slot.Visible || oldLayer != item.Layer)
        {
            positions.Add(new(slot.Handle, parent, Scale(box.X), Scale(box.Y), Scale(box.W), Scale(item.Kind == VisualKind.Choice ? 220 : box.H),
                (!slot.Visible ? Native.ShowPosition : 0) | (item.Layer > 0 ? 0 : Native.NoZOrder)));
            slot.Placed = box;
        }
        slot.Visible = true;
        if (slot.Enabled != item.Enabled) { Native.EnableWindow(slot.Handle, item.Enabled); slot.Enabled = item.Enabled; }
        if (item.Kind == VisualKind.Nav)
        {
            var check = int.Parse(item.Key) == selected ? 1 : 0;
            if (slot.NavCheck != check) { Native.Send(slot.Handle, 0xF1, check, 0); slot.NavCheck = check; }
        }
    }
    private void ApplyValue(Slot slot)
    {
        suppressChanges = true;
        try
        {
            var item = slot.Item;
            if (item.Kind is VisualKind.Toggle or VisualKind.BareToggle)
            { var check = values.Enabled(item.Key) ? 1 : 0; if (Native.Send(slot.Handle, 0xF0, 0, 0) != check) Native.Send(slot.Handle, 0xF1, check, 0); }
            else if (item.Kind == VisualKind.Slider)
            { var position = Convert.ToInt32(values[item.Key]); if (Native.Send(slot.Handle, 0x400, 0, 0) != position) Native.Send(slot.Handle, 0x405, 1, position); }
            else if (item.Kind == VisualKind.Choice)
            { var index = Array.IndexOf(values.Field(item.Key).Choices!, values[item.Key].ToString()); if (Native.Send(slot.Handle, 0x147, 0, 0) != index) Native.Send(slot.Handle, 0x14E, index, 0); }
            else if (item.Kind == VisualKind.Edit)
            { var text = new StringBuilder(81); Native.GetWindowTextW(slot.Handle, text, 81); if (text.ToString() != values[item.Key].ToString()) Native.SetWindowTextW(slot.Handle, values[item.Key].ToString()!); }
        }
        finally { suppressChanges = false; }
    }
    private void Changed(Slot slot)
    {
        if (suppressChanges) return; var item = slot.Item;
        if (item.Kind is VisualKind.Toggle or VisualKind.BareToggle)
        {
            if (!switchMotions.TryGetValue(item.Key, out var motion)) { switchMotions[item.Key] = motion = new(); motion.Reset(values.Enabled(item.Key) ? 1 : 0); }
            values.Set(item.Key, Native.Send(slot.Handle, 0xF0, 0, 0) == 1); motion.Retarget(values.Enabled(item.Key) ? 1 : 0, Now, MotionEnabled ? 160 : 0);
            if (scene.Details.ContainsKey(item.Key)) presentation.Expand(item.Key, values.Enabled(item.Key) || item.Key is "EnableReverseHover" or "FullscreenActive", Now, MotionEnabled);
        }
        else if (item.Kind == VisualKind.Slider) values.Set(item.Key, (int)Native.Send(slot.Handle, 0x400, 0, 0));
        else if (item.Kind == VisualKind.Choice)
        {
            var index = (int)Native.Send(slot.Handle, 0x147, 0, 0); var choices = values.Field(item.Key).Choices!;
            if (index >= 0 && index < choices.Length) values.Set(item.Key, choices[index]);
            if (item.Key == "ThemeMode") ApplyTitleTheme();
        }
        else if (item.Kind == VisualKind.Edit) { var text = new StringBuilder(81); Native.GetWindowTextW(slot.Handle, text, 81); values.Set(item.Key, text.ToString()); }
        else if (item.Kind == VisualKind.Nav) { SelectPage(int.Parse(item.Key)); return; }
        else if (item.Kind is VisualKind.Button or VisualKind.Provider) { Action(item.Id); return; }
        if (values.Host is not null && item.Key == "IslandWidth") values.Set("ExpandedIslandWidth", values["ExpandedIslandWidth"]);
        RequestHost("set", item.Key, values.HostValue(item.Key));
        Reflow(item.Key != "ThemeMode");
    }
    private void Action(string id)
    {
        if (HostAction(id)) return;
        if (id == "nav.collapse") { ToggleNavigation(); return; }
        if (id.StartsWith("expand.")) { var key = id[7..]; SetDetail(key, !presentation.IsOpen(key)); return; }
        if (id.StartsWith("plugin.expand.") || id.StartsWith("plugin.chevron.")) { var key = "plugin." + id.Split('.')[2]; SetDetail(key, !presentation.IsOpen(key)); return; }
        if (id.StartsWith("position.")) values.Set("PositionPreset", new[] { "左上", "顶部", "右上", "左下", "底部", "右下" }[int.Parse(id[9..])]);
        else if (id == "display") values.Set("Display", values["Display"].Equals("主屏幕") ? "副屏幕（示例）" : "主屏幕");
        else if (id.StartsWith("up.") || id.StartsWith("down.")) presentation.MoveProvider(id[(id.IndexOf('.') + 1)..], id.StartsWith("up.") ? -1 : 1);
        else if (id.StartsWith("preset.save.")) { values.SavePreset(int.Parse(id[12..])); presentation.Notice = "已保存到本次实验的方案。"; }
        else if (id.StartsWith("preset.load."))
        {
            values.LoadPreset(int.Parse(id[12..])); foreach (var slot in slots.Values) ApplyValue(slot); switchMotions.Clear(); presentation.Notice = "已应用实验方案；实际配置未改变。";
        }
        else if (id.StartsWith("nudge.")) presentation.Notice = "已模拟微调 4 px；灵动岛实际位置保持原状。";
        else if (id.StartsWith("notification.")) presentation.Notice = id == "notification.filters" ? "本实验没有已屏蔽来源；未连接实际通知。" : "这是界面实验，未打开或修改系统通知设置。";
        else if (id.StartsWith("plugin.")) presentation.Notice = "这是插件界面演示，实际插件保持原状。";
        else if (id.StartsWith("update.")) presentation.Notice = "界面实验未连接更新服务；回滚基线为 preview.5。";
        else if (id.StartsWith("project.")) presentation.Notice = "本实验未打开浏览器或修改剪贴板。";
        Reflow();
    }
    private void ApplyTitleTheme() { var dark = Palette.For(values) == Palette.Dark ? 1 : 0; Native.DwmSetWindowAttribute(root, 20, ref dark, sizeof(int)); }
    private void Invalidate(bool contentOnly = false)
    {
        if (constructing || disposed || presenting) return;
        PresentationRequests++;
        presenting = true;
        try
        {
            // Move all children first, then let the composited subtree present together.
            Native.RedrawWindow(contentOnly && !navigationFrameVisible ? viewport : root, 0, 0,
                1 | 0x20 | 0x80 | (!suspended && Native.IsWindowVisible(root) ? 0x100u : 0));
        }
        finally { presenting = false; }
    }
    private int Scale(double value) => ViewLayout.Scale(value, dpi);
    private void UpdateTimer()
    {
        UpdateHoverWatch();
        var wanted = !suspended && (scroll.Active || sidebar.Active || presentation.Active || switchMotions.Values.Any(m => m.Active) || slots.Values.Any(s => s.ChoiceMotion.Active));
        if (wanted == frameTimer) return; frameTimer = wanted; previousFrame = Now;
        if (wanted) Native.SetTimer(root, 1, 16, 0); else Native.KillTimer(root, 1);
    }
    private void Settle()
    {
        Native.KillTimer(root, 3); hoverWatch = false; hoverDismissal.Reset(); hover = null;
        if (presentation.HoverDetail is { } detail) presentation.Expand(detail, false, Now, false);
        scroll.Reset(scroll.Target); sidebar.Reset(sidebar.Target); presentation.Settle(); foreach (var motion in switchMotions.Values) motion.Reset(motion.Target);
        ReleaseNavigationFrame();
        foreach (var slot in slots.Values)
        {
            if (slot.PopupList != 0 && Native.IsWindowVisible(slot.PopupList)) Native.Send(slot.Handle, 0x14F, 0, 0);
            slot.PopupOpening = false; slot.ChoiceMotion.Reset(0); ReleasePopupLayer(slot);
        }
        UpdateTimer(); viewportPixels.Dispose(); controlPixels.Dispose(); brandPixels.Dispose(); backdropScene = null; brandPalette = null;
    }
    private void Paint(nint window)
    {
        var dc = Native.BeginPaint(window, out var info);
        try
        {
            if (drawing is null || constructing || suspended || layoutDepth > 0) return; var p = Palette.For(values);
            if (window == navigationFrame) { NavigationFramePaints++; PaintNavigationFrame(dc); return; }
            if (navigationFrameVisible) return;
            if (window == root)
            {
                PaintRootClient(dc, p);
            }
            else
            {
                EnsureBackdrop();
                viewportPixels.CopyTo(dc);
            }
        }
        finally { Native.EndPaint(window, ref info); }
    }
    private void PaintControl(Slot slot)
    {
        var dc = Native.BeginPaint(slot.Handle, out var info);
        try { if (layoutDepth == 0 && !navigationFrameVisible) PaintControlToDc(slot, dc); }
        finally { Native.EndPaint(slot.Handle, ref info); }
    }
    private void EnsureBackdrop()
    {
        Native.GetClientRect(viewport, out var rect);
        if (ReferenceEquals(backdropScene, scene) && backdropScroll == RenderScroll && viewportPixels.Width == rect.Width && viewportPixels.Height == rect.Height) return;
        viewportPixels.Ensure(rect.Width, rect.Height);
        using (var c = new Canvas(viewportPixels.Dc, drawing!, 0, -RenderScroll)) SkinRenderer.Scene(c, scene, viewWidth, viewHeight, RenderScroll, values, presentation, false);
        backdropScene = scene; backdropScroll = RenderScroll;
    }
    private void PaintControlToDc(Slot slot, nint dc)
    {
        if (drawing is null || suspended) return; Native.GetClientRect(slot.Handle, out var rect);
        controlPixels.Ensure(Math.Max(controlPixels.Width, rect.Width), Math.Max(controlPixels.Height, rect.Height)); var item = slot.Item;
        using (var c = new Canvas(controlPixels.Dc, drawing, -item.Bounds.X, -item.Bounds.Y))
            c.Fill(new(item.Bounds.X, item.Bounds.Y, rect.Width * 96d / dpi, rect.Height * 96d / dpi), slot.Parent == root ? Palette.For(values).Sidebar : Palette.For(values).Background);
        if (slot.Parent == viewport)
        {
            EnsureBackdrop();
            var sx = Scale(slot.Placed.X); var sy = Scale(slot.Placed.Y);
            var dx = Math.Max(0, -sx); var dy = Math.Max(0, -sy); sx = Math.Max(0, sx); sy = Math.Max(0, sy);
            var w = Math.Min(rect.Width - dx, viewportPixels.Width - sx); var h = Math.Min(rect.Height - dy, viewportPixels.Height - sy);
            if (w > 0 && h > 0) Native.BitBlt(controlPixels.Dc, dx, dy, w, h, viewportPixels.Dc, sx, sy, 0xCC0020);
        }
        using (var c = new Canvas(controlPixels.Dc, drawing, -item.Bounds.X, -item.Bounds.Y))
        {
            var actualItem = item with { Bounds = item.Bounds with { W = rect.Width * 96d / dpi, H = rect.Height * 96d / dpi } };
            SkinRenderer.Item(c, actualItem, values, presentation, hover == item.Id, Native.GetFocus() == slot.Handle,
                VisualTransition(item), selected);
        }
        Native.BitBlt(dc, 0, 0, rect.Width, rect.Height, controlPixels.Dc, 0, 0, 0xCC0020);
    }
    private void Hover(Slot? slot)
    {
        var id = slot?.Item.Id;
        if (hover != id) { if (hover is not null && slots.TryGetValue(hover, out var old)) Native.InvalidateRect(old.Handle, 0, false); hover = id; if (slot is not null) Native.InvalidateRect(slot.Handle, 0, false); InvalidateNavigationFrame(); }
        if (slot?.Item.Kind == VisualKind.Toggle && scene.Details.ContainsKey(slot.Item.Key) && SceneBuilder.CanExpand(slot.Item.Key, values))
        { if (!presentation.IsOpen(slot.Item.Key)) { presentation.Expand(slot.Item.Key, true, Now, MotionEnabled, true); Reflow(true); } }
        UpdateHoverWatch();
    }
    private nint HandleMessage(nint window, uint message, nuint wParam, nint lParam)
    {
        if (message == Native.Paint) { Paint(window); return 0; }
        if (message == 0x14) return 1;
        if (constructing) return Native.DefWindowProcW(window, message, wParam, lParam);
        if (window == root && message is Native.Close or Native.Destroy) Closing = true;
        if (window == navigationFrame)
        {
            if (message == 0x84) return -1; // HTTRANSPARENT: native input stays with the controls beneath.
            if (message == 0x21) return 3;  // MA_NOACTIVATE: the presentation surface never owns focus.
            if (message == Native.PrintClient) { PaintNavigationFrame((nint)wParam); return 0; }
            return Native.DefWindowProcW(window, message, wParam, lParam);
        }
        if (message == IconsReady && window == root) { ApplyIcons(); return 0; }
        if (message == HostStateMessage && window == root) { ReceiveHostState(); return 0; }
        if (message == PopupCleanupMessage && byHandle.TryGetValue((nint)wParam, out var closedPopup))
        { if (closedPopup.PopupList != 0 && !Native.IsWindowVisible(closedPopup.PopupList)) ReleasePopupLayer(closedPopup); return 0; }
        if (message == PopupFadeMessage && byHandle.TryGetValue((nint)wParam, out var openingPopup))
        { if (openingPopup.PopupList != 0 && Native.IsWindowVisible(openingPopup.PopupList)) BeginPopupFade(openingPopup); return 0; }
        if (message == RoundComboMessage && byHandle.TryGetValue((nint)wParam, out var roundSlot)) { RoundCombo(roundSlot); return 0; }
        if (message == Native.Command && byHandle.TryGetValue(lParam, out var slot))
        {
            var code = (int)((wParam >> 16) & 0xFFFF); var kind = slot.Item.Kind;
            if ((kind is VisualKind.Toggle or VisualKind.BareToggle or VisualKind.Button or VisualKind.Nav or VisualKind.Provider && code == 0) || (kind == VisualKind.Choice && code == 1) || (kind == VisualKind.Edit && code == 0x300)) Changed(slot);
            else if (kind == VisualKind.Choice && code == 7) { PrepareComboPopup(slot); Native.PostMessageW(root, RoundComboMessage, (nuint)slot.Handle, 0); }
            else if (kind == VisualKind.Choice && code == 8) CloseComboPopup(slot);
            return 0;
        }
        if (message == Native.HScroll && byHandle.TryGetValue(lParam, out slot)) { Changed(slot); return 0; }
        if (message == Native.CtlColorStatic || message == 0x133)
        {
            var p = Palette.For(values); uint Rgb(uint color) => (color >> 16 & 255) | (color & 0xFF00) | ((color & 255) << 16);
            Native.SetBkMode((nint)wParam, 2); Native.SetTextColor((nint)wParam, Rgb(p.Text)); Native.SetBkColor((nint)wParam, Rgb(p.Input));
            return drawing!.Brush(Rgb(p.Input));
        }
        if (message == Native.DrawItemMessage) { DrawComboItem(lParam); return 1; }
        if (message == Native.MeasureItemMessage) { comboMeasureCalls++; var measure = Marshal.PtrToStructure<Native.MeasureItem>(lParam); measure.Height = (uint)Scale(32); Marshal.StructureToPtr(measure, lParam, false); return 1; }
        if (message == Native.MouseWheel) { ScrollWheel((short)((wParam >> 16) & 0xFFFF)); return 0; }
        if (message == 0x200) { Hover(null); return 0; }
        if (window != root) return Native.DefWindowProcW(window, message, wParam, lParam);
        switch (message)
        {
            case 0x1A: ReadWheelPreference(); return 0; // WM_SETTINGCHANGE; read only, never changes Windows settings.
            case Native.Size: suspended = wParam == 1; if (suspended) Settle(); else Resize(); UpdateTimer(); return 0;
            case Native.ShowWindowMessage: suspended = wParam == 0; if (suspended) Settle(); else Resize(); UpdateTimer(); break;
            case Native.DpiChanged:
                dpi = (uint)(wParam & 0xFFFF); drawing!.SetDpi(dpi);
                viewportBounds = default;
                foreach (var child in slots.Values)
                {
                    Native.Send(child.Handle, 0x30, drawing.Font(13, false, true), 0);
                    if (child.Item.Kind == VisualKind.Choice) { Native.Send(child.Handle, 0x153, -1, Scale(30)); Native.Send(child.Handle, 0x153, 0, Scale(32)); }
                    child.Placed = default;
                }
                var suggested = Marshal.PtrToStructure<Native.Rect>(lParam);
                Native.SetWindowPos(root, 0, suggested.Left, suggested.Top, suggested.Width, suggested.Height, Native.NoZOrder | Native.NoActivate); Resize(); return 0;
            case Native.GetMinMaxInfo:
                var limits = Marshal.PtrToStructure<Native.MinMaxInfo>(lParam); limits.MinTrack.X = Scale(780); limits.MinTrack.Y = Scale(620); Marshal.StructureToPtr(limits, lParam, false); return 0;
            case Native.Timer:
                if (wParam == 1)
                {
                    var now = Now; if (TimerIntervals.Count < 20000) TimerIntervals.Add(now - previousFrame); previousFrame = now;
                    var oldWidth = sidebar.Current; var sidebarWasActive = sidebar.Active;
                    var oldScroll = RenderScroll; var oldSelected = selected; var wasExpanding = presentation.Active;
                    var switching = switchMotions.Values.Any(m => m.Active);
                    var choiceAnimations = slots.Values.Where(s => s.ChoiceMotion.Active).ToArray();
                    scroll.Advance(now); sidebar.Advance(now); presentation.Advance(now); foreach (var m in switchMotions.Values) m.Advance(now);
                    foreach (var choice in choiceAnimations) { choice.ChoiceMotion.Advance(now); ApplyPopupAlpha(choice); }
                    if (!scroll.Active) selected = scene.SectionAt(scroll.Current);
                    if (sidebarWasActive || Math.Abs(oldWidth - sidebar.Current) > .001) Resize();
                    else if (wasExpanding || presentation.Active) Reflow(true);
                    else if (oldScroll != RenderScroll || oldSelected != selected || switching) { SyncControls(); Invalidate(true); }
                    else foreach (var choice in choiceAnimations)
                        Native.RedrawWindow(choice.Handle, 0, 0, 1 | 0x20 | (Native.IsWindowVisible(root) ? 0x100u : 0));
                    UpdateTimer();
                }
                else if (wParam == 2) Tick?.Invoke(Now);
                else if (wParam == 3) CheckHoverDismissal();
                return 0;
            case Native.Destroy: Native.PostQuitMessage(0); return 0;
        }
        return Native.DefWindowProcW(window, message, wParam, lParam);
    }
    private void RoundCombo(Slot slot)
    {
        var info = new Native.ComboInfo { Size = (uint)Marshal.SizeOf<Native.ComboInfo>() };
        if (!Native.GetComboBoxInfo(slot.Handle, ref info) || info.List == 0) return;
        Native.GetWindowRect(info.List, out var rect); var diameter = Scale(UiMetrics.CornerRadius * 2);
        if (slot.PopupRegionWidth == rect.Width && slot.PopupRegionHeight == rect.Height && slot.PopupRegionDpi == dpi) return;
        slot.PopupRegionWidth = rect.Width; slot.PopupRegionHeight = rect.Height; slot.PopupRegionDpi = dpi;
        var region = Native.CreateRoundRectRgn(0, 0, rect.Width + 1, rect.Height + 1, diameter, diameter);
        if (region != 0 && Native.SetWindowRgn(info.List, region, true) == 0) Native.DeleteObject(region);
    }
    private void DrawComboItem(nint pointer)
    {
        var info = Marshal.PtrToStructure<Native.DrawItem>(pointer);
        if (info.Type != 3 || info.Dc == 0) return;
        if (info.ItemId == uint.MaxValue || !byHandle.TryGetValue(info.Window, out var slot) || slot.Item.Kind != VisualKind.Choice) return;
        var choices = Catalog.Fields[slot.Item.Key].Choices!; if (info.ItemId >= choices.Length) return;
        comboDrawCalls++;
        var p = Palette.For(values);
        var b = new Box(info.Bounds.Left * 96d / dpi, info.Bounds.Top * 96d / dpi, info.Bounds.Width * 96d / dpi, info.Bounds.Height * 96d / dpi);
        using (var c = new Canvas(info.Dc, drawing!))
        {
            c.Fill(b, p.Card); if ((info.State & 1) != 0) c.Round(new(b.X + 3, b.Y + 2, b.W - 6, b.H - 4), UiMetrics.CornerRadius, p.Mint);
            c.Text(choices[info.ItemId], new(b.X + 12, b.Y, b.W - 24, b.H), 12, p.Text);
        }
        if (slot.PopupList != 0 && Native.IsWindowVisible(slot.PopupList)) PaintPopupFrame(slot.PopupList);
    }
    private nint HandleControl(nint handle, uint message, nuint wParam, nint lParam)
    {
        if (!byHandle.TryGetValue(handle, out var slot)) return Native.DefSubclassProc(handle, message, wParam, lParam);
        var item = slot.Item;
        if (message == Native.MouseWheel && (item.Kind != VisualKind.Choice || Native.Send(handle, 0x157, 0, 0) == 0))
        { ScrollWheel((short)((wParam >> 16) & 0xFFFF)); return 0; }
        if (message == Native.Paint && item.Kind != VisualKind.Edit) { PaintControl(slot); return 0; }
        if (message == Native.PrintClient && item.Kind != VisualKind.Edit) { PaintControlToDc(slot, (nint)wParam); return 0; }
        if (message == 0x14 && item.Kind != VisualKind.Edit) return 1;
        if (message == 0x200)
        {
            var tracking = new Native.MouseTracking { Size = (uint)Marshal.SizeOf<Native.MouseTracking>(), Flags = 2, Window = handle };
            Native.TrackMouseEvent(ref tracking); Hover(slot);
            if (dragProvider is not null && (wParam & 1) != 0)
            {
                Native.GetCursorPos(out var point); if (Math.Abs(point.Y - dragStart.Y) > Scale(6)) dragging = true;
                if (dragging)
                {
                    Native.ScreenToClient(viewport, ref point);
                    var target = scene.Items.FirstOrDefault(v => v.Kind == VisualKind.Provider && v.Bounds.Contains(point.X * 96d / dpi, point.Y * 96d / dpi + scroll.Current));
                    if (target is not null) { var delta = Array.IndexOf(presentation.ProviderOrder, target.Key) - Array.IndexOf(presentation.ProviderOrder, dragProvider); presentation.MoveProvider(dragProvider, delta); RequestHost("order", value: presentation.ProviderOrder.ToArray()); Reflow(true); }
                }
            }
        }
        if (message == 0x2A3) { if (hover == item.Id) hover = null; UpdateHoverWatch(); Native.InvalidateRect(handle, 0, false); InvalidateNavigationFrame(); }
        if (message == 0x201 && item.Kind == VisualKind.Provider) { dragProvider = item.Key; dragging = false; Native.GetCursorPos(out dragStart); }
        if (message == 0x202) { dragProvider = null; dragging = false; }
        if (message == 0x100 && wParam == 0x73 && scene.Details.ContainsKey(item.Key)) { SetDetail(item.Key, !presentation.IsOpen(item.Key)); return 0; }
        if (message is 0x7 or 0x8) { Native.InvalidateRect(handle, 0, false); InvalidateNavigationFrame(); }
        if (message == 0x82) Native.RemoveWindowSubclass(handle, SkinProcedure, 1);
        return Native.DefSubclassProc(handle, message, wParam, lParam);
    }
    private static nint Dispatch(nint window, uint message, nuint wParam, nint lParam)
    {
        try { return current?.HandleMessage(window, message, wParam, lParam) ?? Native.DefWindowProcW(window, message, wParam, lParam); }
        catch (Exception exception) { if (current is not null) current.FatalError = exception.ToString(); Native.PostQuitMessage(2); return 0; }
    }
    private static nint Subclass(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        try { return current?.HandleControl(window, message, wParam, lParam) ?? Native.DefSubclassProc(window, message, wParam, lParam); }
        catch (Exception exception) { if (current is not null) current.FatalError = exception.ToString(); Native.PostQuitMessage(2); return 0; }
    }
    public void Dispose()
    {
        lock (hostGate) { if (disposed) return; disposed = true; pendingHost = null; }
        lock (iconGate) { iconsClosed = true; pendingIcons?.Dispose(); pendingIcons = null; }
        if (root != 0) { Native.KillTimer(root, 1); Native.KillTimer(root, 2); Native.KillTimer(root, 3); Native.DestroyWindow(root); root = 0; }
        icons?.Dispose(); icons = null;
        slots.Clear(); byHandle.Clear(); viewportPixels.Dispose(); controlPixels.Dispose(); navigationPixels.Dispose(); brandPixels.Dispose(); drawing?.Dispose();
        foreach (var name in new[] { FrameClass, ViewClass, RootClass }) Native.UnregisterClassW(name, instance);
        current = null;
    }
    private sealed class Slot(Visual item, nint handle, nint parent)
    {
        internal Visual Item = item; internal readonly nint Handle = handle, Parent = parent; internal Box Placed; internal bool Visible, Enabled = true; internal int NavCheck = -1;
        internal readonly Motion ChoiceMotion = new();
        internal nint PopupList, PopupExtendedStyle; internal bool PopupLayered, PopupOpening;
        internal int PopupRegionWidth, PopupRegionHeight; internal uint PopupRegionDpi;
        internal int SliderMinimum = int.MinValue, SliderMaximum = int.MinValue;
    }
}
