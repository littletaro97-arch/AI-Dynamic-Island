using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Island.NativeSettings;

internal static partial class Native
{
    internal const uint DrawItemMessage = 0x002B, MeasureItemMessage = 0x002C, PrintClient = 0x0318;
    internal const int Composited = 0x02000000;
    internal const int Transparent = 0x20;
    internal const uint NoRedraw = 0x0008, NoCopyBits = 0x0100, ShowPosition = 0x0040, HidePosition = 0x0080;
    [DllImport("user32.dll", SetLastError = true)] internal static extern nint BeginDeferWindowPos(int count);
    [DllImport("user32.dll", SetLastError = true)] internal static extern nint DeferWindowPos(nint batch, nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool EndDeferWindowPos(nint batch);
    [DllImport("user32.dll")] internal static extern bool RedrawWindow(nint window, nint rect, nint region, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] internal static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll")] internal static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("gdi32.dll")] internal static extern uint GetPixel(nint dc, int x, int y);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")] internal static extern bool GetWheelScrollLines(uint action, uint parameter, out uint lines, uint flags);
    [DllImport("gdi32.dll")] internal static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("user32.dll")] internal static extern int GetWindowRgn(nint window, nint region);
    [DllImport("gdi32.dll")] internal static extern bool PtInRegion(nint region, int x, int y);
    internal readonly record struct Position(nint Handle, nint Parent, int X, int Y, int Width, int Height, uint Flags);
    internal static void ApplyPositions(IReadOnlyList<Position> positions)
    {
        // DeferWindowPos requires all members of one batch to share a parent.
        foreach (var group in positions.GroupBy(position => position.Parent))
        {
            var items = group.ToArray(); var batch = BeginDeferWindowPos(items.Length);
            if (batch == 0) throw new Win32Exception();
            foreach (var item in items)
            {
                batch = DeferWindowPos(batch, item.Handle, 0, item.X, item.Y, item.Width, item.Height,
                    item.Flags | NoActivate | NoRedraw | NoCopyBits);
                if (batch == 0) throw new Win32Exception();
            }
            if (!EndDeferWindowPos(batch)) throw new Win32Exception();
        }
    }
}
