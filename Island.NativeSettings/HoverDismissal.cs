namespace Island.NativeSettings;

// Event coordinates and time are supplied by the window; no hooks, UI I/O or
// cursor movement is needed to test crossing the header/detail seam or re-entry.
internal sealed class HoverDismissal
{
    private string? owner;
    private double? outsideSince;
    internal void Reset() { owner = null; outsideSince = null; }
    internal bool ShouldClose(string key, bool inside, bool captured, double now)
    {
        if (key != owner) { owner = key; outsideSince = null; }
        if (inside || captured) { outsideSince = null; return false; }
        outsideSince ??= now;
        return now - outsideSince >= 120;
    }
}
