namespace Island.NativeSettings;

// Navigation has a finite eased transition. Wheel/precision-pad input instead adds
// distances to one target and follows it continuously; every packet must not restart
// the navigation easing curve. The OS already supplies precision-pad inertia.
internal sealed class ScrollMotion
{
    private readonly Motion navigation = new();
    private bool wheel;
    private double current, target, previous;
    private int direction;
    private const double ResponseMilliseconds = 38;
    internal double Current => wheel ? current : navigation.Current;
    internal double Target => wheel ? target : navigation.Target;
    internal bool Active => wheel ? current != target : navigation.Active;
    internal void Reset(double value)
    { wheel = false; direction = 0; navigation.Reset(value); }
    internal void Retarget(double value, double now, double milliseconds)
    {
        Advance(now); var visible = Current; Reset(visible); navigation.Retarget(value, now, milliseconds);
    }
    internal static double WheelDistance(short delta, uint lines, double viewportHeight) =>
        -delta / 120d * (lines == uint.MaxValue ? viewportHeight : lines * 30d);
    internal void AddWheel(short delta, uint lines, double viewportHeight, double maximum, double now, bool animate)
    {
        var distance = WheelDistance(delta, lines, viewportHeight);
        if (distance == 0) return;
        Advance(now);
        var nextDirection = Math.Sign(distance);
        if (!wheel || nextDirection != direction)
        {
            // A new gesture interrupts navigation; reversing drops the old pending
            // distance so the page responds to the new direction on the next frame.
            current = Current; target = current; wheel = true;
        }
        direction = nextDirection; previous = now;
        target = Math.Clamp(target + distance, 0, Math.Max(0, maximum));
        if (!animate) current = target;
    }
    internal void Advance(double now)
    {
        if (!wheel) { navigation.Advance(now); return; }
        var elapsed = Math.Max(0, now - previous); previous = now;
        current = target + (current - target) * Math.Exp(-elapsed / ResponseMilliseconds);
        if (Math.Abs(target - current) < .025) current = target;
    }
}
