using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Binding = System.Windows.Data.Binding;

namespace YoyoClawCompanion.Controls;

// Cache a shadow of the island's outline independently from its moving text.
// The hole removes the source shape itself, preserving the island's translucency.
public sealed class CachedIslandShadow : Grid
{
    private readonly Border _source = new() { IsHitTestVisible = false };
    private Border? _target;
    private Window? _ownerWindow;
    private Effect? _effect;
    private (Rect Host, Rect Island, double RadiusX, double RadiusY)? _clipKey;
    private bool _initialized, _enabled, _fadingOut;
    private int _animationVersion;

    public CachedIslandShadow()
    {
        IsHitTestVisible = false;
        Children.Add(_source);
        Loaded += (_, _) =>
        {
            _ownerWindow = Window.GetWindow(this);
            if (_ownerWindow is not null) _ownerWindow.StateChanged += OwnerStateChanged;
            UpdateResources();
        };
        Unloaded += (_, _) =>
        {
            if (_ownerWindow is not null) _ownerWindow.StateChanged -= OwnerStateChanged;
            _ownerWindow = null;
            SettleHidden();
        };
        IsVisibleChanged += (_, _) => { if (!IsVisible) SettleHidden(); else { UpdateResources(); UpdateClip(this, EventArgs.Empty); } };
        SizeChanged += (_, _) => UpdateClip(this, EventArgs.Empty);
    }

    internal void Attach(Border target, Effect effect)
    {
        _target = target;
        _effect = effect;
        foreach (var (destination, path) in new[]
        {
            (WidthProperty, "ActualWidth"), (HeightProperty, "ActualHeight"),
            (MarginProperty, "Margin"), (HorizontalAlignmentProperty, "HorizontalAlignment"),
            (VerticalAlignmentProperty, "VerticalAlignment"), (OpacityProperty, "Opacity"),
            (RenderTransformProperty, "RenderTransform"), (RenderTransformOriginProperty, "RenderTransformOrigin"),
            (Border.CornerRadiusProperty, "CornerRadius"), (Border.BackgroundProperty, "Background"),
            (Border.BorderBrushProperty, "BorderBrush"), (Border.BorderThicknessProperty, "BorderThickness")
        }) _source.SetBinding(destination, new Binding(path) { Source = target });
        SetBinding(VisibilityProperty, new Binding("Visibility") { Source = target });
    }

    internal void SetEnabled(bool enabled, bool animate)
    {
        if (_initialized && _enabled == enabled) return;
        _enabled = enabled;
        var version = ++_animationVersion;
        var targetOpacity = enabled ? 1d : 0d;
        _fadingOut = !enabled && animate && _initialized && IsVisible;
        UpdateResources();
        if (!animate || !_initialized || !IsVisible)
        {
            BeginAnimation(OpacityProperty, null);
            Opacity = targetOpacity;
            _fadingOut = false;
            UpdateResources();
        }
        else
        {
            var animation = new DoubleAnimation(Opacity, targetOpacity, TimeSpan.FromMilliseconds(200))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } };
            animation.Completed += (_, _) =>
            {
                if (version != _animationVersion) return;
                BeginAnimation(OpacityProperty, null);
                Opacity = targetOpacity;
                _fadingOut = false;
                UpdateResources();
            };
            BeginAnimation(OpacityProperty, animation, HandoffBehavior.SnapshotAndReplace);
        }
        _initialized = true;
    }

    private void SettleHidden()
    {
        ++_animationVersion;
        _fadingOut = false;
        BeginAnimation(OpacityProperty, null);
        Opacity = _enabled ? 1 : 0;
        UpdateResources();
    }

    private void OwnerStateChanged(object? sender, EventArgs e)
    {
        if (_ownerWindow?.WindowState == WindowState.Minimized) SettleHidden();
        else UpdateResources();
    }

    private void UpdateResources()
    {
        if (IsLoaded && IsVisible && _ownerWindow?.WindowState != WindowState.Minimized && (_enabled || _fadingOut))
        {
            if (CacheMode == null && _target != null) _target.LayoutUpdated += UpdateClip;
            CacheMode ??= new BitmapCache();
            _source.Effect = _effect;
            UpdateClip(this, EventArgs.Empty);
        }
        else
        {
            if (CacheMode != null && _target != null) _target.LayoutUpdated -= UpdateClip;
            CacheMode = null;
            _source.Effect = null;
            Clip = null;
            _clipKey = null;
        }
    }

    private void UpdateClip(object? sender, EventArgs e)
    {
        if (CacheMode is null || _target is null || ActualWidth <= 0 || ActualHeight <= 0 || _target.ActualWidth <= 0 || _target.ActualHeight <= 0) return;
        try
        {
            var bounds = _target.TransformToVisual(this).TransformBounds(new Rect(_target.RenderSize));
            var radiusX = _target.CornerRadius.TopLeft * bounds.Width / _target.ActualWidth;
            var radiusY = _target.CornerRadius.TopLeft * bounds.Height / _target.ActualHeight;
            var key = (new Rect(RenderSize), bounds, radiusX, radiusY);
            if (_clipKey == key) return; // Moving text leaves this cached outline untouched.
            _clipKey = key;
            var clip = new CombinedGeometry(GeometryCombineMode.Exclude,
                new RectangleGeometry(key.Item1), new RectangleGeometry(bounds, radiusX, radiusY));
            clip.Freeze();
            Clip = clip;
        }
        catch (InvalidOperationException) { } // Disconnected during window teardown.
    }
}
