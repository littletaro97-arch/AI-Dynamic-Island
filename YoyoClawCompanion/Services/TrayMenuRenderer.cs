using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace YoyoClawCompanion.Services;

internal sealed class RoundedTrayMenu : ContextMenuStrip
{
    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            foreach (ToolStripItem item in Items) item.Image?.Dispose();
            if (Font != System.Drawing.SystemFonts.MenuFont && Font != System.Windows.Forms.Control.DefaultFont) Font?.Dispose();
        }
        base.Dispose(disposing);
    }

    internal void MeasureRows()
    {
        var scale = DeviceDpi / 96f;
        int Dp(int dip) => (int)Math.Ceiling(dip * scale);
        int Measure(string? text) => string.IsNullOrEmpty(text) ? 0 :
            TextRenderer.MeasureText(text, Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
        var rows = Items.OfType<ToolStripMenuItem>().ToArray();
        if (rows.Length == 0) return;
        SuspendLayout();
        try
        {
            Padding = new Padding(Dp(6));
            ImageScalingSize = new Size(Dp(16), Dp(16));
            // WinForms may derive its popup width independently of the item width.
            int width = rows.Max(row => Measure(row.Text) + Measure(row.ShortcutKeyDisplayString)) + Dp(72);
            MinimumSize = new Size(width + Padding.Horizontal, 0);
            int height = Math.Max(Font.Height + Dp(10), Dp(32));
            foreach (var row in rows)
            {
                row.AutoSize = false;
                row.Padding = new Padding(Dp(6), 0, Dp(6), 0);
                row.Margin = new Padding(0, Dp(1), 0, Dp(1));
                row.Size = new Size(width, height);
            }
        }
        finally { ResumeLayout(true); }
        UpdateCorners();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        MeasureRows();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        UpdateCorners();
    }

    private void UpdateCorners()
    {
        if (Width < 2 || Height < 2) return;
        using var outline = TrayMenuRenderer.Rounded(ClientRectangle, Math.Max(1, DeviceDpi * 13 / 96));
        Region = new Region(outline);
    }
}

internal sealed class TrayMenuRenderer(bool light) : ToolStripProfessionalRenderer(new TrayColorTable(light))
{
    private readonly Color _text = light ? Color.FromArgb(27, 27, 27) : Color.FromArgb(237, 237, 237);
    private readonly Color _secondary = light ? Color.FromArgb(110, 110, 110) : Color.FromArgb(154, 154, 154);
    private readonly Color _hover = light ? Color.FromArgb(27, 16, 167, 114) : Color.FromArgb(23, 255, 255, 255);
    private readonly Color _dangerHover = light ? Color.FromArgb(28, 242, 104, 111) : Color.FromArgb(36, 242, 104, 111);
    private readonly Color _border = light ? Color.FromArgb(223, 223, 223) : Color.FromArgb(61, 61, 61);
    private readonly Color _separator = light ? Color.FromArgb(228, 228, 228) : Color.FromArgb(69, 69, 69);
    private readonly Color _background = light ? Color.FromArgb(249, 250, 252) : Color.FromArgb(43, 43, 43);
    private readonly Color _error = light ? Color.FromArgb(208, 64, 74) : Color.FromArgb(242, 104, 111);

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using var brush = new SolidBrush(_background);
        e.Graphics.FillRectangle(brush, e.AffectedBounds);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled) return;
        var bounds = new Rectangle(2, 0, e.Item.Width - 4, e.Item.Height);
        using var path = Rounded(bounds, 8 * (e.ToolStrip?.DeviceDpi ?? 96) / 96);
        using var brush = new SolidBrush(string.Equals(e.Item.Tag?.ToString(), "danger", StringComparison.Ordinal)
            ? _dangerHover : _hover);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.FillPath(brush, path);
    }

    protected override void OnRenderItemImage(ToolStripItemImageRenderEventArgs e)
    {
        if (e.Image == null) return;
        var side = (e.ToolStrip?.DeviceDpi ?? 96) * 16 / 96;
        e.Graphics.DrawImage(e.Image, new Rectangle(side * 3 / 4, (e.Item.Height - side) / 2, side, side));
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        if (e.Item is not ToolStripMenuItem item) return;
        var hint = !string.IsNullOrEmpty(item.ShortcutKeyDisplayString) && e.Text == item.ShortcutKeyDisplayString;
        int Dp(int dip) => dip * (e.ToolStrip?.DeviceDpi ?? 96) / 96;
        var bounds = new Rectangle(Dp(38), 0, item.Width - Dp(52), item.Height);
        var flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter |
            (hint ? TextFormatFlags.Right : TextFormatFlags.Left);
        var color = !item.Enabled ? (hint ? _error : _secondary)
            : item.Tag as string == "danger" ? _error : hint ? _secondary : _text;
        TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, bounds, color, flags);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        using var pen = new Pen(_separator);
        var y = e.Item.Height / 2;
        e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        using var pen = new Pen(_border);
        using var path = Rounded(new Rectangle(0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1), 13 * e.ToolStrip.DeviceDpi / 96);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.DrawPath(pen, path);
    }

    internal static GraphicsPath Rounded(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        var d = Math.Max(1, Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height)));
        path.AddArc(bounds.Left, bounds.Top, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Top, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

internal sealed class TrayColorTable(bool light) : ProfessionalColorTable
{
    private readonly Color _background = light ? Color.FromArgb(249, 250, 252) : Color.FromArgb(43, 43, 43);
    public override Color ToolStripDropDownBackground => _background;
    public override Color ImageMarginGradientBegin => _background;
    public override Color ImageMarginGradientMiddle => _background;
    public override Color ImageMarginGradientEnd => _background;
    public override Color MenuBorder => light ? Color.FromArgb(223, 223, 223) : Color.FromArgb(61, 61, 61);
    public override Color MenuItemBorder => Color.Transparent;
    public override Color MenuItemSelected => Color.Transparent;
    public override Color SeparatorDark => light ? Color.FromArgb(228, 228, 228) : Color.FromArgb(69, 69, 69);
    public override Color SeparatorLight => SeparatorDark;
}

internal static class TrayMenuGraphics
{
    public static Bitmap Dot(Color color)
    {
        var bitmap = Canvas();
        using var graphics = Graphics.FromImage(bitmap);
        graphics.ScaleTransform(2, 2);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var halo = new SolidBrush(Color.FromArgb(40, color));
        using var fill = new SolidBrush(color);
        graphics.FillEllipse(halo, 2, 2, 12, 12);
        graphics.FillEllipse(fill, 5, 5, 6, 6);
        return bitmap;
    }

    public static Bitmap LineIcon(string kind, Color color)
    {
        var bitmap = Canvas();
        using var graphics = Graphics.FromImage(bitmap);
        graphics.ScaleTransform(2, 2);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(color, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        switch (kind)
        {
            case "home":
                graphics.DrawLines(pen, [new PointF(2, 8), new PointF(8, 3), new PointF(14, 8)]);
                graphics.DrawLines(pen, [new PointF(4, 7), new PointF(4, 14), new PointF(12, 14), new PointF(12, 7)]);
                break;
            case "classic":
                graphics.DrawRectangle(pen, 2, 3, 12, 10); graphics.DrawLine(pen, 6, 3, 6, 13); break;
            case "native":
                foreach (var x in new[]{2,9}) foreach (var y in new[]{2,9}) graphics.DrawRectangle(pen, x, y, 5, 5);
                break;
            case "show": graphics.DrawEllipse(pen, 2, 4, 12, 8); graphics.DrawEllipse(pen, 6, 6, 4, 4); break;
            case "refresh": graphics.DrawArc(pen, 2, 2, 12, 12, 35, 285); graphics.DrawLines(pen, [new PointF(12, 2), new PointF(14, 5), new PointF(10, 5)]); break;
            case "exit": graphics.DrawLine(pen, 8, 1, 8, 8); graphics.DrawArc(pen, 2, 3, 12, 12, -45, 270); break;
        }
        return bitmap;
    }

    private static Bitmap Canvas() => new(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
}
