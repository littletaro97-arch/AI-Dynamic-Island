using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
namespace YoyoClawCompanion;
public partial class SettingsWindow
{
    // Advance offsets only while scrolling. This is independent of per-window
    // WPF animation clocks, including windows moved onto a virtual display.
    private readonly DispatcherTimer _scrollMotionTimer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    private long _scrollMotionStart, _scrollLastTick;
    private double _scrollMotionFrom, _scrollMotionTo, _scrollMotionMilliseconds, _scrollLargestGap;
    private int _scrollMotionTicks;
    private IEasingFunction? _scrollMotionEasing;
    private string _scrollInputKind = "navigation";
    private static readonly object ScrollTraceGate = new();
    private void InitializeScrollMotion()
    {
        _scrollMotionTimer.Tick += (_, _) => AdvanceSettingsScroll();
        DpiChanged += (_, _) => ReleaseScrollCardCaches();
    }
    private void StopSettingsScrollMotion()
    {
        _scrollMotionTimer.Stop(); _wheelScrollTarget = null;
    }
    private void AdvanceSettingsScroll()
    {
        if (_closed || WindowState == WindowState.Minimized) { StopSettingsScrollMotion(); return; }
        var now = Stopwatch.GetTimestamp();
        var milliseconds = Stopwatch.GetElapsedTime(_scrollMotionStart, now).TotalMilliseconds;
        _scrollLargestGap = Math.Max(_scrollLargestGap, Stopwatch.GetElapsedTime(_scrollLastTick, now).TotalMilliseconds);
        _scrollLastTick = now; _scrollMotionTicks++;
        var t = Math.Clamp(milliseconds / _scrollMotionMilliseconds, 0, 1);
        var value = _scrollMotionFrom + (_scrollMotionTo - _scrollMotionFrom) * (_scrollMotionEasing?.Ease(t) ?? t);
        SettingsScroll.ScrollToVerticalOffset(Math.Clamp(value, 0, SettingsScroll.ScrollableHeight));
        if (t < 1) return;
        StopSettingsScrollMotion();
        if (!App.IsPreviewMode || !IsVisible) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        var record = $"{DateTimeOffset.Now:O} input={_scrollInputKind} dpi={dpi.DpiScaleX:0.##},{dpi.DpiScaleY:0.##} requestedMs={_scrollMotionMilliseconds:0} elapsedMs={milliseconds:0} ticks={_scrollMotionTicks} maxGapMs={_scrollLargestGap:0.##} from={_scrollMotionFrom:0.##} to={_scrollMotionTo:0.##}";
        _ = Task.Run(() =>
        {
            try
            {
                lock (ScrollTraceGate)
                {
                    var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YoyoClawCompanion");
                    Directory.CreateDirectory(directory); var file = Path.Combine(directory, "settings-scroll.log");
                    if (File.Exists(file) && new FileInfo(file).Length > 262144) File.Delete(file);
                    File.AppendAllText(file, record + Environment.NewLine);
                }
            }
            catch { }
        });
    }
}
