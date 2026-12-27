using System.IO;
using System.Runtime.InteropServices;
using System.Text;
namespace MagicStatusbarAdapter;
internal static class MagicEnvironment
{
    private static nint cachedBar;
    private delegate bool EnumCallback(nint handle, nint state);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumCallback callback, nint state);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint handle);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint handle, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint handle, StringBuilder text, int length);
    internal static bool Installed => File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "HONOR", "MagicAnimation", "MagicTaskbarApp", "magictaskbar-ui.exe"));
    private static bool Primary(nint handle) { var info = new Native.MonitorInfo { Size = Marshal.SizeOf<Native.MonitorInfo>() }; return Native.GetMonitorInfo(Native.MonitorFromWindow(handle, 2), ref info) && (info.Flags & 1) != 0; }
    internal static nint FindBar()
    {
        if (cachedBar != 0 && IsWindow(cachedBar) && Primary(cachedBar)) return cachedBar;
        nint found = 0; var bestTop = double.PositiveInfinity;
        EnumWindows((handle, _) =>
        {
            GetWindowThreadProcessId(handle, out var pid); if (pid == (uint)Environment.ProcessId) return true;
            if (!Native.GetWindowRect(handle, out var bounds) || bounds.Width <= 600 || bounds.Height > 160) return true;
            var title = new StringBuilder(64); GetWindowText(handle, title, title.Capacity);
            if (title.ToString() == "Magictopbar")
            {
                if (Primary(handle)) { found = handle; return false; }
                var top = Math.Abs((double)bounds.Top); if (top < bestTop) { bestTop = top; found = handle; }
            }
            return true;
        }, 0); return cachedBar = found;
    }
}
