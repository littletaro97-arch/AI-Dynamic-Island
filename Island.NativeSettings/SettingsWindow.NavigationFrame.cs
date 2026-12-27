namespace Island.NativeSettings;

internal sealed partial class SettingsWindow
{
    private nint navigationFrame;
    private bool navigationFrameVisible;
    internal bool LayoutFrameActive => navigationFrameVisible;
    private int layoutDepth;
    private Box viewportBounds;
    private readonly PixelSurface navigationPixels = new();

    private void PositionNavigationFrame(List<Native.Position> positions)
    {
        if (sidebar.Active && !suspended)
        {
            if (!navigationFrameVisible)
            {
                // Use one viewport-sized presentation while the layout changes.
                // Discard the idle painting buffers instead of retaining both sets.
                viewportPixels.Dispose(); controlPixels.Dispose(); backdropScene = null;
            }
            navigationFrameVisible = true;
            // HWND_TOP within the same parent; NOREDRAW until all native positions
            // are committed. Input/accessibility still use those native controls.
            positions.Add(new(navigationFrame, root, 0, 0, Scale(width), Scale(height), Native.ShowPosition));
        }
        else if (navigationFrameVisible)
        {
            navigationFrameVisible = false;
            positions.Add(new(navigationFrame, root, 0, 0, 0, 0, 1 | 2 | Native.NoZOrder | Native.HidePosition));
            navigationPixels.Dispose(); backdropScene = null;
        }
    }
    private void ReleaseNavigationFrame()
    {
        if (navigationFrameVisible)
            Native.SetWindowPos(navigationFrame, 0, 0, 0, 0, 0, 1 | 2 | Native.NoZOrder | Native.NoActivate | Native.NoRedraw | Native.HidePosition);
        navigationFrameVisible = false; navigationPixels.Dispose();
    }
    private void InvalidateNavigationFrame()
    {
        if (navigationFrameVisible) Native.InvalidateRect(navigationFrame, 0, false);
    }
    private void DrawFooter(Canvas canvas, Palette palette) => canvas.Text(
        presentation.Notice ?? (values.Host is { } host ? host.PresentationHint.Length > 0 ? host.PresentationHint : "设置自动保存 · Windows 原生界面" : "独立原生设置实验 · 更改仅在本窗口生效"),
        new(RenderSidebar + 30, height - 28, viewWidth - 60, 26), 11, palette.Secondary);

    // Present the changing sidebar and content from ONE complete DIB. Painting a
    // nested HWND at a time can expose intermediate horizontal layouts even when
    // descendant positions are deferred. This is only used during sidebar motion;
    // it is an input-transparent child, not a screenshot or an extra UI framework.
    private void PaintNavigationFrame(nint dc)
    {
        if (drawing is null || suspended || layoutDepth != 0) return;
        navigationPixels.Ensure(Scale(width), Scale(height));
        var palette = Palette.For(values);
        using (var canvas = new Canvas(navigationPixels.Dc, drawing))
        {
            canvas.Fill(new(0, 0, width, height), palette.Background);
            SkinRenderer.Sidebar(canvas, RenderSidebar, height, palette);
            foreach (var original in SkinRenderer.Navigation(RenderSidebar))
            {
                var item = original.Id == "nav.collapse" ? original with { Bounds = original.Bounds with { Y = height - 62 } } : original;
                DrawFrameItem(canvas, item, root);
            }
            DrawFooter(canvas, palette);
        }
        using (var canvas = new Canvas(navigationPixels.Dc, drawing, RenderSidebar, -RenderScroll))
        using (canvas.Clip(new(0, RenderScroll, viewWidth, viewHeight)))
        {
            canvas.Fill(new(0, RenderScroll, viewWidth, viewHeight), palette.Background);
            var visible = new Box(0, RenderScroll, viewWidth, viewHeight);
            foreach (var item in scene.Items)
            {
                if (item.Covered || !item.Bounds.Intersects(visible)) continue;
                using var clip = item.Clip is { } bounds ? canvas.Clip(bounds) : null;
                DrawFrameItem(canvas, item, viewport);
            }
        }
        navigationPixels.CopyTo(dc);
    }
    private void DrawFrameItem(Canvas canvas, Visual item, nint parent)
    {
        var focus = false;
        if (item.IsControl && slots.TryGetValue(item.Id, out var slot))
        {
            Native.GetClientRect(slot.Handle, out var bounds);
            // Match the native client size and origin, including ComboBox's actual
            // collapsed height, so switching back at the last frame has no jump.
            item = item with { Bounds = new(
                Scale(slot.Placed.X) * 96d / dpi,
                Scale(slot.Placed.Y) * 96d / dpi + (parent == viewport ? RenderScroll : 0),
                bounds.Width * 96d / dpi, bounds.Height * 96d / dpi) };
            focus = Native.GetFocus() == slot.Handle;
        }
        SkinRenderer.Item(canvas, item, values, presentation, hover == item.Id, focus,
            VisualTransition(item), selected);
    }
}
