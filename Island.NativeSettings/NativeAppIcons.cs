using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using YoyoClawCompanion.Services;

namespace Island.NativeSettings;

// Uses the production path resolver, but no WPF image types or settings writes.
internal sealed class NativeAppIcons : IDisposable
{
    private readonly Dictionary<string, OwnedIcon> icons = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<IconResult> results = [];
    internal IReadOnlyList<IconResult> Results => results;
    internal int Count => icons.Count;
    internal nint Handle(string key) => icons.TryGetValue(key, out var icon) ? icon.DangerousGetHandle() : 0;
    internal static string? ProviderFor(string key) => key switch
    {
        "ShowCodex" or "CodexActivity" or "CodexLimits" or "ResetReminder" or "EnableCodexConfirmationNotifications" or "Codex" => "codex",
        "ShowWorkBuddy" or "WorkBuddyCredits" or "EnableConfirmationNotifications" or "WorkBuddy" => "workbuddy",
        "ShowYoyo" or "YoyoCredits" or "YoyoCheckin" or "YoyoLaunch" or "YOYO" => "yoyo",
        "ShowDoubao" or "豆包工作" => "doubao",
        "ShowQwen" or "千问办公" => "qwen",
        "ShowDeepSeek" or "DeepSeek" => "deepseek",
        _ => null
    };
    internal static Dictionary<string, string> ReadPaths(string json)
    {
        var paths = new Dictionary<string, string>();
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object) return paths;
        foreach (var key in new[] { "CodexExecutablePath", "WorkBuddyExecutablePath", "YoyoExecutablePath", "DeepSeekExecutablePath", "DoubaoExecutablePath", "QwenExecutablePath" })
            if (document.RootElement.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } path &&
                Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\", StringComparison.Ordinal)) paths[key] = path;
        return paths;
    }
    internal static NativeAppIcons Load() => Load(null);
    internal static NativeAppIcons Load(IReadOnlyList<NativePluginCard>? plugins)
    {
        var result = new NativeAppIcons();
        var remembered = new Dictionary<string, string>();
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "YoyoClawCompanion", "settings.json");
            if (File.Exists(path) && new FileInfo(path).Length <= 2 * 1024 * 1024) remembered = ReadPaths(File.ReadAllText(path));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        string? Remember(string key) => remembered.GetValueOrDefault(key);
        result.Resolve("codex", () => ApplicationLocator.FindCodexDesktopExecutable(Remember("CodexExecutablePath"), IsCodexProcess));
        result.Resolve("workbuddy", () => ApplicationLocator.FindWorkBuddyExecutable(Remember("WorkBuddyExecutablePath")));
        result.Resolve("yoyo", () => ApplicationLocator.FindYoyoExecutable(Remember("YoyoExecutablePath")));
        result.Resolve("deepseek", () => ApplicationLocator.FindDeepSeekExecutable(Remember("DeepSeekExecutablePath")));
        result.Resolve("doubao", () => ApplicationLocator.FindDoubaoExecutable(Remember("DoubaoExecutablePath")));
        result.Resolve("qwen", () => ApplicationLocator.FindQwenExecutable(Remember("QwenExecutablePath")));
        if (plugins is null) result.Resolve("magic", () => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "HONOR", "MagicAnimation", "MagicVisuals.exe"));
        result.Resolve("app", () => Environment.ProcessPath);
        if (plugins is not null)
            foreach (var plugin in plugins.Where(p => p.IconPng is not null))
                if (DecodePng(plugin.IconPng!) is { } icon) result.icons["plugin:" + plugin.Id] = icon;
        return result;
    }
    private static OwnedIcon? DecodePng(byte[] bytes)
    {
        if (bytes.Length is < 24 or > 65536 || System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16, 4)) > 256 ||
            System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20, 4)) > 256) return null;
        using var resources = new DrawingResources(96);
        var stream = Native.SHCreateMemStream(bytes, (uint)bytes.Length); if (stream == 0) return null;
        nint image = 0;
        try
        {
            if (Gdi.GdipCreateBitmapFromStream(stream, out image) != 0) return null;
            return Gdi.GdipCreateHICONFromBitmap(image, out var icon) == 0 && icon != 0 ? new OwnedIcon(icon) : null;
        }
        finally { if (image != 0) Gdi.GdipDisposeImage(image); Marshal.Release(stream); }
    }
    private static bool IsCodexProcess(Process process)
    {
        try { return process.MainModule?.FileName?.Contains("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase) == true; }
        catch { try { return process.MainWindowTitle.Contains("ChatGPT", StringComparison.OrdinalIgnoreCase); } catch { return false; } }
    }
    private void Resolve(string key, Func<string?> find)
    {
        string? path = null;
        try
        {
            path = find();
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) { results.Add(new(key, false, "not-found", null)); return; }
            var icon = Extract(path);
            if (icon is null) { results.Add(new(key, false, "extraction-failed", Path.GetFileName(path))); return; }
            icons.Add(key, icon); results.Add(new(key, true, "executable", Path.GetFileName(path)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException)
        { results.Add(new(key, false, error.GetType().Name, path is null ? null : Path.GetFileName(path))); }
    }
    internal static OwnedIcon? Extract(string path)
    {
        var status = Native.SHDefExtractIconW(path, 0, 0, out var icon, out var small, 64 | (32u << 16));
        if (small != 0) Native.DestroyIcon(small);
        if (status != 0 || icon == 0) { if (icon != 0) Native.DestroyIcon(icon); return null; }
        return new OwnedIcon(icon);
    }
    public void Dispose() { foreach (var icon in icons.Values) icon.Dispose(); icons.Clear(); }
    internal sealed record IconResult(string Key, bool Loaded, string Source, string? FileName);
}

internal sealed class OwnedIcon : SafeHandleZeroOrMinusOneIsInvalid
{
    internal OwnedIcon(nint value) : base(true) => SetHandle(value);
    protected override bool ReleaseHandle() => Native.DestroyIcon(handle);
}

internal static partial class Native
{
    [DllImport("shlwapi.dll")] internal static extern nint SHCreateMemStream(byte[] bytes, uint count);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] internal static extern int SHDefExtractIconW(string file, int index, uint flags, out nint large, out nint small, uint size);
    [DllImport("user32.dll")] internal static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll")] internal static extern bool DrawIconEx(nint dc, int x, int y, nint icon, int width, int height, uint step, nint brush, uint flags);
    [DllImport("user32.dll")] internal static extern bool PostMessageW(nint window, uint message, nuint wParam, nint lParam);
}
