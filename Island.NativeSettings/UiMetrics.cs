namespace Island.NativeSettings;

internal static class UiMetrics
{
    // Settings surfaces use one radius in logical pixels at every display scale.
    // Circles, switch/slider tracks, and the configurable island preview retain
    // their intrinsic geometry. A short badge is clamped to half its height.
    internal const double CornerRadius = 12;
}
