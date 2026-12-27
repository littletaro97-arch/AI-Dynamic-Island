namespace Island.NativeSettings;

internal sealed partial class SettingsWindow
{
    private readonly PixelSurface brandPixels = new();
    private Palette? brandPalette;
    private uint brandDpi;
    internal int BrandBuilds { get; private set; }
    private void PaintRootClient(nint dc, Palette palette)
    {
        // The 96-DIP brand strip is copied as a complete image, never erased and
        // rebuilt directly on screen between its background, mark and lettering.
        if (brandPixels.Width != Scale(RenderSidebar) || brandPixels.Height != Scale(96) || brandDpi != dpi || brandPalette != palette)
        {
            brandPixels.Ensure(Scale(RenderSidebar), Scale(96));
            using (var canvas = new Canvas(brandPixels.Dc, drawing!)) SkinRenderer.Sidebar(canvas, RenderSidebar, 96, palette);
            brandDpi = dpi; brandPalette = palette; BrandBuilds++;
        }
        using (var canvas = new Canvas(dc, drawing!))
        {
            canvas.Fill(new(RenderSidebar, 0, width - RenderSidebar, height), palette.Background);
            canvas.Fill(new(0, 96, RenderSidebar, height - 96), palette.Sidebar);
            DrawFooter(canvas, palette);
        }
        brandPixels.CopyTo(dc);
    }
}
