using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using YoyoClawCompanion.Controls;

partial class Program
{
    static void ShadowLifecycle()
    {
        var app = new DiagnosticApp { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var target = new Border { Width = 280, Height = 50, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 20, 0, 0), Background = Brushes.White, CornerRadius = new CornerRadius(24) };
        var shadow = new CachedIslandShadow();
        shadow.Attach(target, new DropShadowEffect { BlurRadius = 16, ShadowDepth = 6, Opacity = .38 });
        var root = new Grid(); root.Children.Add(shadow); root.Children.Add(target);
        var source = (Border)shadow.Children[0];
        shadow.SetEnabled(true, false);
        Assert(shadow.CacheMode is null && source.Effect is null, "unloaded shadow allocates no raster cache/effect");
        var window = new Window { Content = root, Width = 456, Height = 390, ShowActivated = false, ShowInTaskbar = false,
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
            Left = 32, Top = 72, IsHitTestVisible = false };
        try
        {
            window.Show(); Pump(200);
            Assert(shadow.CacheMode is BitmapCache && source.Effect is not null && shadow.Clip is not null, "visible enabled shadow creates render resources");
            shadow.SetEnabled(false, true); Pump(70);
            Assert(shadow.CacheMode is BitmapCache && shadow.Opacity is > 0 and < 1, "fade-out retains resources until transition completes");
            shadow.SetEnabled(true, true); Pump(260);
            Assert(shadow.Opacity == 1 && source.Effect is not null, "reversing fade ignores stale completion");
            shadow.SetEnabled(false, true); Pump(260);
            Assert(shadow.CacheMode is null && source.Effect is null && shadow.Clip is null, "disabled shadow releases cache effect and geometry");
            shadow.SetEnabled(true, false); target.Visibility = Visibility.Hidden; Pump(80);
            Assert(shadow.CacheMode is null && source.Effect is null, "plugin-style target hide releases shadow resources");
            target.Visibility = Visibility.Visible; Pump(80);
            Assert(shadow.CacheMode is BitmapCache && source.Effect is not null && shadow.Clip is not null, "visible target restores render resources");
            shadow.SetEnabled(false, true); Pump(50); window.Hide(); Pump(30);
            Assert(shadow.CacheMode is null && source.Effect is null && !shadow.HasAnimatedProperties, "hiding during fade releases resources and animation clock");
            shadow.SetEnabled(true, true); window.Show(); Pump(240);
            Assert(shadow.CacheMode is BitmapCache && shadow.Opacity == 1, "restored window honors latest shadow preference");
            root.Children.Remove(shadow); Pump(60);
            Assert(shadow.CacheMode is null && source.Effect is null, "unloaded shadow releases render resources");
            root.Children.Insert(0, shadow); Pump(80);
            Assert(shadow.CacheMode is BitmapCache && shadow.Clip is not null, "reattached shadow restores drawing and clip");
            window.WindowState = WindowState.Minimized; Pump(100);
            Assert(shadow.CacheMode is null && source.Effect is null, "minimized owner releases shadow render resources");
            window.WindowState = WindowState.Normal; Pump(150);
            Assert(shadow.CacheMode is BitmapCache && shadow.Clip is not null, "restored owner recreates shadow render resources");
        }
        finally { window.Close(); app.Shutdown(); }
    }
}
