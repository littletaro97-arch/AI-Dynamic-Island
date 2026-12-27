using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Island.NativeSettings;

internal sealed partial class SettingsWindow
{
    private static readonly Native.SubclassProcedure PopupProcedure = PopupDispatch;
    private const uint PopupCleanupMessage = 0x8023;
    private const uint PopupFadeMessage = 0x8024;
    internal int PopupPaints { get; private set; }
    internal int PopupIntermediateFrames { get; private set; }
    internal int LayeredPopupCount => slots.Values.Count(slot => slot.PopupLayered);
    internal void ShowChoicePopup(string key, bool open)
    {
        if (!slots.TryGetValue(key, out var slot) || slot.Item.Kind != VisualKind.Choice) throw new InvalidOperationException("Choice must first be revealed in this prototype.");
        Native.Send(slot.Handle, 0x14F, open ? 1 : 0, 0);
    }
    internal byte PopupAlpha(string key) => slots.TryGetValue(key, out var slot) && slot.PopupLayered &&
        Native.GetLayeredWindowAttributes(slot.PopupList, out _, out var alpha, out _) ? alpha : (byte)255;
    private void PrepareComboPopup(Slot slot)
    {
        var info = new Native.ComboInfo { Size = (uint)Marshal.SizeOf<Native.ComboInfo>() };
        if (!Native.GetComboBoxInfo(slot.Handle, ref info) || info.List == 0) return;
        if (slot.PopupList != info.List)
        {
            slot.PopupList = info.List;
            if (!Native.SetWindowSubclass(info.List, PopupProcedure, 2, (nuint)slot.Handle)) throw new Win32Exception();
        }
        slot.PopupRegionWidth = 0;
        // Native ComboBox can spend time in its own show/layout path. Start our
        // clock from a queued message after that path, rather than expiring the
        // entire fade before the first visible presentation.
        slot.ChoiceMotion.Advance(Now); slot.ChoiceMotion.Reset(slot.ChoiceMotion.Current);
        slot.PopupOpening = MotionEnabled;
        if (!MotionEnabled) slot.ChoiceMotion.Reset(1);
        if (MotionEnabled && !slot.PopupLayered)
        {
            slot.PopupExtendedStyle = Native.GetWindowLongPtr(info.List, -20);
            Native.SetWindowLongPtr(info.List, -20, slot.PopupExtendedStyle | Native.Layered);
            slot.PopupLayered = true;
        }
        ApplyPopupAlpha(slot); RoundCombo(slot); UpdateTimer();
        if (slot.PopupOpening) Native.PostMessageW(root, PopupFadeMessage, (nuint)slot.Handle, 0);
        Native.InvalidateRect(slot.Handle, 0, false);
    }
    private void BeginPopupFade(Slot slot)
    {
        if (!slot.PopupOpening) return;
        slot.PopupOpening = false; slot.ChoiceMotion.Retarget(1, Now, 180, true); UpdateTimer();
    }
    private void CloseComboPopup(Slot slot)
    {
        slot.PopupOpening = false;
        slot.ChoiceMotion.Retarget(0, Now, MotionEnabled ? 160 : 0, true);
        if (!Native.IsWindowVisible(slot.PopupList)) ReleasePopupLayer(slot);
        else Native.PostMessageW(root, PopupCleanupMessage, (nuint)slot.Handle, 0);
        UpdateTimer(); Native.InvalidateRect(slot.Handle, 0, false);
    }
    private static void ReleasePopupLayer(Slot slot)
    {
        if (!slot.PopupLayered) return;
        Native.SetLayeredWindowAttributes(slot.PopupList, 0, 255, 2);
        Native.SetWindowLongPtr(slot.PopupList, -20, slot.PopupExtendedStyle);
        slot.PopupLayered = false;
    }
    private void ApplyPopupAlpha(Slot slot)
    {
        if (!slot.PopupLayered) return;
        var alpha = (byte)Math.Clamp(Math.Round(slot.ChoiceMotion.Current * 255), 0, 255);
        if (!Native.SetLayeredWindowAttributes(slot.PopupList, 0, alpha, 2)) throw new Win32Exception();
        if (alpha is > 0 and < 255 && Native.IsWindowVisible(slot.PopupList)) PopupIntermediateFrames++;
    }
    private double? VisualTransition(Visual item) =>
        item.Kind == VisualKind.Choice && slots.TryGetValue(item.Id, out var slot) ? slot.ChoiceMotion.Current :
        switchMotions.TryGetValue(item.Key, out var motion) ? motion.Current : null;

    private void PaintPopupFrame(nint list, nint suppliedDc = 0)
    {
        if (drawing is null || suspended || list == 0) return;
        var dc = suppliedDc != 0 ? suppliedDc : Native.GetWindowDC(list);
        if (dc == 0) return;
        try
        {
            Native.GetWindowRect(list, out var outer); Native.GetClientRect(list, out var client);
            var origin = new Native.Point(); Native.ClientToScreen(list, ref origin);
            var scale = 96d / dpi; var w = outer.Width * scale; var h = outer.Height * scale;
            var left = (origin.X - outer.Left) * scale; var top = (origin.Y - outer.Top) * scale;
            var right = w - left - client.Width * scale; var bottom = h - top - client.Height * scale;
            using var canvas = new Canvas(dc, drawing); var p = Palette.For(values);
            // Replace the system's square/blue nonclient edge. Keep the genuine
            // native list and owner-drawn rows for keyboard, selection and capture.
            canvas.Fill(new(0, 0, w, top), p.Card); canvas.Fill(new(0, h - bottom, w, bottom), p.Card);
            canvas.Fill(new(0, top, left, h - top - bottom), p.Card); canvas.Fill(new(w - right, top, right, h - top - bottom), p.Card);
            SkinRenderer.DropdownOutline(canvas, new(0, 0, w, h), values); PopupPaints++;
        }
        finally { if (suppliedDc == 0) Native.ReleaseDC(list, dc); }
    }
    private nint HandlePopup(Slot slot, nint window, uint message, nuint wParam, nint lParam)
    {
        if (message == 0x85) { PaintPopupFrame(window); return 0; } // WM_NCPAINT
        var result = Native.DefSubclassProc(window, message, wParam, lParam);
        if (message is Native.Paint or 0x86) PaintPopupFrame(window);
        else if (message == 0x317 && wParam != 0) PaintPopupFrame(window, (nint)wParam); // WM_PRINT includes NC
        else if (message == 0x47)
        {
            RoundCombo(slot);
            if (slot.PopupOpening && Native.IsWindowVisible(window)) Native.PostMessageW(root, PopupFadeMessage, (nuint)slot.Handle, 0);
        }
        else if (message == Native.ShowWindowMessage && wParam == 0)
            Native.PostMessageW(root, PopupCleanupMessage, (nuint)slot.Handle, 0);
        else if (message == 0x82)
        {
            Native.RemoveWindowSubclass(window, PopupProcedure, 2);
            slot.PopupList = 0; slot.PopupLayered = false;
        }
        return result;
    }
    private static nint PopupDispatch(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        try
        {
            return current is { } owner && owner.byHandle.TryGetValue((nint)data, out var slot)
                ? owner.HandlePopup(slot, window, message, wParam, lParam) : Native.DefSubclassProc(window, message, wParam, lParam);
        }
        catch (Exception exception) { if (current is not null) current.FatalError = exception.ToString(); Native.PostQuitMessage(2); return 0; }
    }
}
