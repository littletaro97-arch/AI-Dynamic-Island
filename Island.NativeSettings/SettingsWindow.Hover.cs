namespace Island.NativeSettings;

internal sealed partial class SettingsWindow
{
    private bool hoverWatch;
    internal bool HoverWatchActive => hoverWatch;
    private readonly HoverDismissal hoverDismissal = new();
    private void UpdateHoverWatch()
    {
        var wanted = !suspended && presentation.HoverDetail is not null;
        if (wanted == hoverWatch) return;
        hoverWatch = wanted;
        if (wanted) Native.SetTimer(root, 3, 60, 0);
        else { Native.KillTimer(root, 3); hoverDismissal.Reset(); }
    }
    private void CheckHoverDismissal()
    {
        if (presentation.HoverDetail is not { } key) { UpdateHoverWatch(); return; }
        Native.GetCursorPos(out var point); Native.ScreenToClient(viewport, ref point);
        var inside = scene.Details.TryGetValue(key, out var bounds) &&
            new Box(bounds.X - 2, bounds.Y - 2, bounds.W + 4, Math.Max(126, bounds.H) + 4)
                .Contains(point.X * 96d / dpi, point.Y * 96d / dpi + RenderScroll);
        var capture = Native.GetCapture();
        if (!hoverDismissal.ShouldClose(key, inside, capture != 0 && (capture == root || Native.IsChild(root, capture)), Now)) return;
        presentation.Expand(key, false, Now, MotionEnabled); Reflow(true);
    }
}
