using System.IO;
using System.Drawing;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace MagicStatusbarAdapter;
internal static class MagicIconService
{
    private static ImageSource? cached;

    internal static byte[]? CommunityIcon()
    {
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var paths = new List<string> { Path.Combine(programs, "HONOR", "MagicAnimation", "MagicVisuals.exe") };
        foreach (var process in System.Diagnostics.Process.GetProcessesByName("MagicCommunity"))
        {
            using (process)
            {
                try
                {
                    if (Path.GetDirectoryName(process.MainModule?.FileName) is string folder)
                    {
                        paths.Add(Path.Combine(folder, "MagicNativeEntry.exe"));
                        paths.Add(Path.Combine(folder, "MagicCommunity.exe"));
                    }
                }
                catch (Exception) { /* Host may be exiting. */ }
            }
        }
        paths.Add(Path.Combine(programs, "MagicCommunityDesktop", "MagicNativeEntry.exe"));
        foreach (var file in paths.Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists))
        {
            try
            {
                using var icon = Icon.ExtractAssociatedIcon(file);
                if (icon == null) continue;
                using var bitmap = icon.ToBitmap();
                using var stream = new MemoryStream();
                bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                if (stream.Length <= 65536) return stream.ToArray();
            }
            catch (Exception) { /* Try the next installed executable. */ }
        }
        return null;
    }
    internal static ImageSource? Load(){
        if(cached!=null)return cached;
        var path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"HONOR","MagicAnimation","MagicVisuals.exe");
        if(!File.Exists(path))return null;
        try{using var icon=Icon.ExtractAssociatedIcon(path);if(icon==null)return null;var image=Imaging.CreateBitmapSourceFromHIcon(icon.Handle,Int32Rect.Empty,BitmapSizeOptions.FromWidthAndHeight(64,64));image.Freeze();return cached=image;}catch{return null;}
    }
}
