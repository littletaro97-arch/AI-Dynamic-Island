using System.Runtime.InteropServices;

namespace Island.NativeSettings;

internal static partial class Native
{
    internal delegate nint SubclassProcedure(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data);
    [StructLayout(LayoutKind.Sequential)] internal struct PaintInfo { internal nint Dc; internal int Erase; internal Rect Paint; internal int Restore, Update; internal long Reserved1, Reserved2, Reserved3, Reserved4; }
    [StructLayout(LayoutKind.Sequential)] internal struct BitmapInfo { internal uint Size; internal int Width, Height; internal ushort Planes, BitCount; internal uint Compression, ImageSize; internal int XPels, YPels; internal uint Used, Important; internal uint Color; }
    [StructLayout(LayoutKind.Sequential)] internal struct DrawItem { internal uint Type, ControlId, ItemId, Action, State; internal nint Window, Dc; internal Rect Bounds; internal nuint Data; }
    [StructLayout(LayoutKind.Sequential)] internal struct MeasureItem { internal uint Type, ControlId, ItemId, Width, Height; internal nuint Data; }
    [StructLayout(LayoutKind.Sequential)] internal struct MouseTracking { internal uint Size, Flags; internal nint Window; internal uint HoverTime; }
    [StructLayout(LayoutKind.Sequential)] internal struct ComboInfo { internal uint Size; internal Rect Item, Button; internal uint ButtonState; internal nint Combo, Edit, List; }
    [DllImport("user32.dll")] internal static extern nint BeginPaint(nint window, out PaintInfo info);
    [DllImport("user32.dll")] internal static extern bool EndPaint(nint window, ref PaintInfo info);
    [DllImport("user32.dll")] internal static extern bool InvalidateRect(nint window, nint rect, bool erase);
    [DllImport("user32.dll")] internal static extern bool EnableWindow(nint window, bool enabled);
    [DllImport("user32.dll")] internal static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")] internal static extern nint GetFocus();
    [DllImport("user32.dll")] internal static extern nint SetFocus(nint window);
    [DllImport("user32.dll")] internal static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] internal static extern bool ScreenToClient(nint window, ref Point point);
    [DllImport("user32.dll")] internal static extern bool TrackMouseEvent(ref MouseTracking tracking);
    [DllImport("user32.dll")] internal static extern bool GetComboBoxInfo(nint window, ref ComboInfo info);
    [DllImport("user32.dll")] internal static extern int SetWindowRgn(nint window, nint region, bool redraw);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int DrawTextW(nint dc, string text, int count, ref Rect rect, uint flags);
    [DllImport("comctl32.dll")] internal static extern bool SetWindowSubclass(nint window, SubclassProcedure procedure, nuint id, nuint data);
    [DllImport("comctl32.dll")] internal static extern bool RemoveWindowSubclass(nint window, SubclassProcedure procedure, nuint id);
    [DllImport("comctl32.dll")] internal static extern nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);
    [DllImport("gdi32.dll")] internal static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] internal static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] internal static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] internal static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] internal static extern bool BitBlt(nint target, int x, int y, int width, int height, nint source, int sx, int sy, uint operation);
    [DllImport("gdi32.dll")] internal static extern nint CreateRoundRectRgn(int x, int y, int right, int bottom, int width, int height);
    [DllImport("gdi32.dll")] internal static extern nint CreateSolidBrush(uint color);
    [DllImport("gdi32.dll")] internal static extern uint SetBkColor(nint dc, uint color);
    [DllImport("gdi32.dll")] internal static extern int SaveDC(nint dc);
    [DllImport("gdi32.dll")] internal static extern bool RestoreDC(nint dc, int state);
    [DllImport("gdi32.dll")] internal static extern int IntersectClipRect(nint dc, int left, int top, int right, int bottom);
}

internal sealed class PixelSurface : IDisposable
{
    internal nint Dc { get; private set; }
    internal nint Bitmap { get; private set; }
    internal int Width { get; private set; }
    internal int Height { get; private set; }
    internal long Bytes => (long)Width * Height * 4;
    private nint previous;
    internal void Ensure(int width, int height)
    {
        width = Math.Max(1, width); height = Math.Max(1, height);
        if (Width == width && Height == height) return;
        Dispose();
        Dc = Native.CreateCompatibleDC(0);
        var info = new Native.BitmapInfo { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 };
        Bitmap = Native.CreateDIBSection(Dc, ref info, 0, out _, 0, 0);
        if (Dc == 0 || Bitmap == 0) { Dispose(); throw new InvalidOperationException("Unable to allocate native viewport buffer"); }
        previous = Native.SelectObject(Dc, Bitmap); Width = width; Height = height;
    }
    internal void CopyTo(nint dc) => Native.BitBlt(dc, 0, 0, Width, Height, Dc, 0, 0, 0xCC0020);
    internal void SavePng(string path)
    {
        Gdi.Check(Gdi.GdipCreateBitmapFromHBITMAP(Bitmap, 0, out var image));
        try { var encoder = new Guid("557cf406-1a04-11d3-9a73-0000f81ef32e"); Gdi.Check(Gdi.GdipSaveImageToFile(image, Path.GetFullPath(path), ref encoder, 0)); }
        finally { Gdi.GdipDisposeImage(image); }
    }
    public void Dispose()
    {
        if (Dc != 0 && previous != 0) Native.SelectObject(Dc, previous);
        if (Bitmap != 0) Native.DeleteObject(Bitmap);
        if (Dc != 0) Native.DeleteDC(Dc);
        Dc = Bitmap = previous = 0; Width = Height = 0;
    }
}

internal sealed class DrawingResources : IDisposable
{
    private readonly nuint token;
    private readonly Dictionary<(int Size, bool Bold, bool Cjk), nint> fonts = [];
    private readonly Dictionary<uint, nint> brushes = [];
    internal uint Dpi { get; private set; }
    internal NativeAppIcons? Icons { get; set; }
    internal DrawingResources(uint dpi)
    {
        Dpi = dpi; var input = new Gdi.Startup { Version = 1 }; Gdi.Check(Gdi.GdiplusStartup(out token, ref input, 0));
    }
    internal nint Font(double size, bool bold, bool cjk = false)
    {
        var pixels = ViewLayout.Scale(size, Dpi); var key = (pixels, bold, cjk);
        if (!fonts.TryGetValue(key, out var font))
        {
            font = Native.CreateFontW(-pixels, 0, 0, 0, bold ? 600 : 400, 0, 0, 0, 1, 0, 0, 5, 0, cjk ? "Microsoft YaHei UI" : "Segoe UI");
            if (font == 0) throw new InvalidOperationException("Unable to allocate native font");
            fonts.Add(key, font);
        }
        return font;
    }
    internal void SetDpi(uint dpi) { if (dpi == Dpi) return; ClearFonts(); Dpi = dpi; }
    private void ClearFonts() { foreach (var font in fonts.Values) Native.DeleteObject(font); fonts.Clear(); }
    internal nint Brush(uint color) { if (!brushes.TryGetValue(color, out var brush)) brushes[color] = brush = Native.CreateSolidBrush(color); return brush; }
    public void Dispose() { ClearFonts(); foreach (var brush in brushes.Values) Native.DeleteObject(brush); brushes.Clear(); Gdi.GdiplusShutdown(token); }
}

internal sealed class Canvas : IDisposable
{
    private readonly nint dc, graphics;
    private readonly DrawingResources resources;
    private readonly double scale, ox, oy;
    internal Canvas(nint dc, DrawingResources resources, double ox = 0, double oy = 0)
    {
        this.dc = dc; this.resources = resources; scale = resources.Dpi / 96d; this.ox = ox; this.oy = oy;
        Gdi.Check(Gdi.GdipCreateFromHDC(dc, out graphics)); Gdi.GdipSetSmoothingMode(graphics, 4); Gdi.GdipSetPixelOffsetMode(graphics, 4);
    }
    internal void Fill(Box box, uint color) => Round(box, 0, color);
    internal void Round(Box box, double radius, uint fill, uint stroke = 0, double thickness = 1)
    {
        if (box.W <= 0 || box.H <= 0) return;
        var x = (float)((box.X + ox) * scale); var y = (float)((box.Y + oy) * scale);
        var w = (float)(box.W * scale); var h = (float)(box.H * scale); var r = (float)(Math.Min(radius, Math.Min(box.W, box.H) / 2) * scale);
        Gdi.GdipCreatePath(0, out var path);
        if (r > 0)
        {
            Gdi.GdipAddPathArc(path, x, y, r * 2, r * 2, 180, 90); Gdi.GdipAddPathArc(path, x + w - r * 2, y, r * 2, r * 2, 270, 90);
            Gdi.GdipAddPathArc(path, x + w - r * 2, y + h - r * 2, r * 2, r * 2, 0, 90); Gdi.GdipAddPathArc(path, x, y + h - r * 2, r * 2, r * 2, 90, 90);
        }
        else Gdi.GdipAddPathRectangle(path, x, y, w, h);
        Gdi.GdipClosePathFigure(path);
        try
        {
            if (fill != 0) { Gdi.GdipCreateSolidFill(fill, out var brush); try { Gdi.GdipFillPath(graphics, brush, path); } finally { Gdi.GdipDeleteBrush(brush); } }
            if (stroke != 0) { Gdi.GdipCreatePen1(stroke, (float)(thickness * scale), 2, out var pen); try { Gdi.GdipDrawPath(graphics, pen, path); } finally { Gdi.GdipDeletePen(pen); } }
        }
        finally { Gdi.GdipDeletePath(path); }
    }
    internal void Dot(Box box, uint color) => Round(box, Math.Min(box.W, box.H) / 2, color);
    internal void Line(double x1, double y1, double x2, double y2, uint color, double width = 1.6, bool roundCaps = false)
    {
        Gdi.GdipCreatePen1(color, (float)(width * scale), 2, out var pen);
        try
        {
            if (roundCaps) { Gdi.GdipSetPenStartCap(pen, 2); Gdi.GdipSetPenEndCap(pen, 2); }
            Gdi.GdipDrawLine(graphics, pen, (float)((x1 + ox) * scale), (float)((y1 + oy) * scale), (float)((x2 + ox) * scale), (float)((y2 + oy) * scale));
        }
        finally { Gdi.GdipDeletePen(pen); }
    }
    internal void Text(string text, Box box, double size, uint color, bool bold = false, string align = "", bool wrap = false)
    {
        if (string.IsNullOrEmpty(text) || box.H <= 0 || box.W <= 0) return;
        Gdi.GdipFlush(graphics, 1);
        var old = Native.SelectObject(dc, resources.Font(size, bold, text.Any(character => character > 0x2FFF)));
        Native.SetBkMode(dc, 1); Native.SetTextColor(dc, ((color >> 16) & 255) | (color & 0xFF00) | ((color & 255) << 16));
        var rect = new Native.Rect { Left = (int)Math.Round((box.X + ox) * scale), Top = (int)Math.Round((box.Y + oy) * scale), Right = (int)Math.Round((box.Right + ox) * scale), Bottom = (int)Math.Round((box.Bottom + oy) * scale) };
        var flags = 0x800u | (align.Contains("right") ? 2u : align.Contains("center") ? 1u : 0u) | (wrap ? 0x10u : 0x24u | 0x8000u);
        Native.DrawTextW(dc, text, text.Length, ref rect, flags); Native.SelectObject(dc, old);
    }
    internal void Icon(string name, Box b, uint color)
    {
        if (BaselineIcons.Parsed.TryGetValue(name, out var geometry)) { Vector(name, geometry, b, color); return; }
        var x = b.X; var y = b.Y; var w = b.W;
        void L(double ax, double ay, double bx, double by) => Line(x + ax * w, y + ay * w, x + bx * w, y + by * w, color, 1.8);
        switch (name)
        {
            case "grid": for (var i = 0; i < 4; i++) Round(new(x + i % 2 * w * .55, y + i / 2 * w * .55, w * .38, w * .38), 2, color); break;
            case "screen": Round(new(x, y + w * .1, w, w * .65), 3, 0, color, 1.8); L(.3,.95,.7,.95); L(.5,.75,.5,.95); break;
            case "clock": Round(b, w / 2, 0, color, 1.8); L(.5,.2,.5,.5); L(.5,.5,.75,.63); break;
            case "eye": Round(new(x, y + w * .22, w, w * .56), w * .27, 0, color, 1.8); Dot(new(x + w * .38,y + w * .38,w * .24,w * .24),color); break;
            case "bell": Round(new(x + w * .2, y + w * .08, w * .6, w * .65), 5, 0, color, 1.8); L(.1,.77,.9,.77); Dot(new(x + w * .42,y + w * .88,w * .16,w * .1),color); break;
            case "position": L(.5,0,.5,1); L(0,.5,1,.5); L(0,.5,.2,.3); L(0,.5,.2,.7); L(1,.5,.8,.3); L(1,.5,.8,.7); L(.5,0,.3,.2); L(.5,0,.7,.2); L(.5,1,.3,.8); L(.5,1,.7,.8); break;
            case "appearance": L(0,.25,1,.25); L(0,.75,1,.75); Dot(new(x + w * .2,y + w * .1,w * .3,w * .3),color); Dot(new(x + w * .6,y + w * .6,w * .3,w * .3),color); break;
            case "terminal": L(.1,.2,.4,.5); L(.4,.5,.1,.8); L(.5,.8,.95,.8); break;
            case "launch": Round(new(x,y + w * .2,w * .8,w * .8),2,0,color,1.7); L(.4,.6,1,0); L(.6,0,1,0); L(1,0,1,.4); break;
            case "power": Round(new(x + w * .1,y + w * .15,w * .8,w * .8),w / 2,0,color,1.8); L(.5,0,.5,.5); break;
            case "spark": L(.5,0,.65,.35); L(.65,.35,1,.5); L(1,.5,.65,.65); L(.65,.65,.5,1); L(.5,1,.35,.65); L(.35,.65,0,.5); L(0,.5,.35,.35); L(.35,.35,.5,0); break;
            case "pin": L(.2,.2,.8,.2); L(.3,.2,.3,.5); L(.7,.2,.7,.5); L(.3,.5,.1,.65); L(.1,.65,.9,.65); L(.9,.65,.7,.5); L(.5,.65,.5,1); break;
            case "work": Text("W", b with { H = w + 3 }, w * .78, color, true, "center"); break;
            case "yoyo": Text("Y", b with { H = w + 3 }, w * .78, color, true, "center"); break;
            default: Round(b, w / 2, 0, color, 1.5); L(.2,.5,.43,.73); L(.43,.73,.8,.3); break;
        }
    }
    internal bool AppIcon(string key, Box box)
    {
        var icon = resources.Icons?.Handle(key) ?? 0;
        if (icon == 0) return false;
        Gdi.GdipFlush(graphics, 1);
        return Native.DrawIconEx(dc, (int)Math.Round((box.X + ox) * scale), (int)Math.Round((box.Y + oy) * scale), icon,
            (int)Math.Round(box.W * scale), (int)Math.Round(box.H * scale), 0, 0, 3);
    }
    private void Vector(string name, BaselineIcons.Segment[] geometry, Box b, uint color)
    {
        Gdi.GdipCreatePath(0, out var path); var x = 0d; var y = 0d;
        float X(double v) => (float)((b.X + ox + v / 24 * b.W) * scale);
        float Y(double v) => (float)((b.Y + oy + v / 24 * b.H) * scale);
        try
        {
            foreach (var part in geometry)
            {
                var p = part.Points;
                if (part.Command == 'M') { Gdi.GdipStartPathFigure(path); x = p[0]; y = p[1]; }
                else if (part.Command == 'L') { Gdi.GdipAddPathLine(path, X(x), Y(y), X(p[0]), Y(p[1])); x = p[0]; y = p[1]; }
                else if (part.Command == 'C') { Gdi.GdipAddPathBezier(path, X(x), Y(y), X(p[0]), Y(p[1]), X(p[2]), Y(p[3]), X(p[4]), Y(p[5])); x = p[4]; y = p[5]; }
                else if (part.Command == 'Z') Gdi.GdipClosePathFigure(path);
            }
            if (name is "grid" or "github" or "behavior" or "pin")
            { Gdi.GdipCreateSolidFill(color, out var brush); try { Gdi.GdipFillPath(graphics, brush, path); } finally { Gdi.GdipDeleteBrush(brush); } }
            else
            { Gdi.GdipCreatePen1(color, (float)(1.8 * scale), 2, out var pen); try { Gdi.GdipDrawPath(graphics, pen, path); } finally { Gdi.GdipDeletePen(pen); } }
        }
        finally { Gdi.GdipDeletePath(path); }
    }
    internal IDisposable Clip(Box box)
    {
        Gdi.GdipFlush(graphics, 1); var dcState = Native.SaveDC(dc); Gdi.GdipSaveGraphics(graphics, out var graphicsState);
        var x = (float)((box.X + ox) * scale); var y = (float)((box.Y + oy) * scale);
        Gdi.GdipSetClipRect(graphics, x, y, (float)(box.W * scale), (float)(box.H * scale), 1);
        Native.IntersectClipRect(dc, (int)Math.Floor(x), (int)Math.Floor(y), (int)Math.Ceiling(x + box.W * scale), (int)Math.Ceiling(y + box.H * scale));
        return new ClipState(dc, graphics, dcState, graphicsState);
    }
    private sealed class ClipState(nint dc, nint graphics, int dcState, uint graphicsState) : IDisposable
    { public void Dispose() { Gdi.GdipFlush(graphics, 1); Gdi.GdipRestoreGraphics(graphics, graphicsState); Native.RestoreDC(dc, dcState); } }
    public void Dispose() { Gdi.GdipFlush(graphics, 1); Gdi.GdipDeleteGraphics(graphics); }
}

internal static class Gdi
{
    [StructLayout(LayoutKind.Sequential)] internal struct Startup { internal uint Version; internal nint Callback; internal int SuppressThread, SuppressCodecs; }
    internal static void Check(int code) { if (code != 0) throw new InvalidOperationException("GDI+ status " + code); }
    [DllImport("gdiplus.dll")] internal static extern int GdiplusStartup(out nuint token, ref Startup input, nint output);
    [DllImport("gdiplus.dll")] internal static extern void GdiplusShutdown(nuint token);
    [DllImport("gdiplus.dll")] internal static extern int GdipCreateFromHDC(nint dc, out nint graphics);
    [DllImport("gdiplus.dll")] internal static extern int GdipDeleteGraphics(nint graphics);
    [DllImport("gdiplus.dll")] internal static extern int GdipSetSmoothingMode(nint graphics, int mode);
    [DllImport("gdiplus.dll")] internal static extern int GdipSetPixelOffsetMode(nint graphics, int mode);
    [DllImport("gdiplus.dll")] internal static extern int GdipFlush(nint graphics, int intention);
    [DllImport("gdiplus.dll")] internal static extern int GdipCreateSolidFill(uint color, out nint brush);
    [DllImport("gdiplus.dll")] internal static extern int GdipDeleteBrush(nint brush);
    [DllImport("gdiplus.dll")] internal static extern int GdipCreatePath(int mode, out nint path);
    [DllImport("gdiplus.dll")] internal static extern int GdipAddPathArc(nint path, float x, float y, float width, float height, float start, float sweep);
    [DllImport("gdiplus.dll")] internal static extern int GdipAddPathRectangle(nint path, float x, float y, float width, float height);
    [DllImport("gdiplus.dll")] internal static extern int GdipStartPathFigure(nint path);
    [DllImport("gdiplus.dll")] internal static extern int GdipAddPathLine(nint path, float x1, float y1, float x2, float y2);
    [DllImport("gdiplus.dll")] internal static extern int GdipAddPathBezier(nint path, float x1, float y1, float x2, float y2, float x3, float y3, float x4, float y4);
    [DllImport("gdiplus.dll")] internal static extern int GdipClosePathFigure(nint path);
    [DllImport("gdiplus.dll")] internal static extern int GdipDeletePath(nint path);
    [DllImport("gdiplus.dll")] internal static extern int GdipFillPath(nint graphics, nint brush, nint path);
    [DllImport("gdiplus.dll")] internal static extern int GdipDrawPath(nint graphics, nint pen, nint path);
    [DllImport("gdiplus.dll")] internal static extern int GdipCreatePen1(uint color, float width, int unit, out nint pen);
    [DllImport("gdiplus.dll")] internal static extern int GdipDeletePen(nint pen);
    [DllImport("gdiplus.dll")] internal static extern int GdipSetPenStartCap(nint pen, int cap);
    [DllImport("gdiplus.dll")] internal static extern int GdipSetPenEndCap(nint pen, int cap);
    [DllImport("gdiplus.dll")] internal static extern int GdipDrawLine(nint graphics, nint pen, float x1, float y1, float x2, float y2);
    [DllImport("gdiplus.dll")] internal static extern int GdipCreateBitmapFromHBITMAP(nint bitmap, nint palette, out nint image);
    [DllImport("gdiplus.dll", CharSet = CharSet.Unicode)] internal static extern int GdipSaveImageToFile(nint image, string path, ref Guid encoder, nint parameters);
    [DllImport("gdiplus.dll")] internal static extern int GdipDisposeImage(nint image);
    [DllImport("gdiplus.dll")] internal static extern int GdipCreateBitmapFromStream(nint stream, out nint image);
    [DllImport("gdiplus.dll")] internal static extern int GdipCreateHICONFromBitmap(nint image, out nint icon);
    [DllImport("gdiplus.dll")] internal static extern int GdipSaveGraphics(nint graphics, out uint state);
    [DllImport("gdiplus.dll")] internal static extern int GdipRestoreGraphics(nint graphics, uint state);
    [DllImport("gdiplus.dll")] internal static extern int GdipSetClipRect(nint graphics, float x, float y, float width, float height, int mode);
}
