using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Management.Deployment;

namespace CommunityStatusbarAdapter;

internal sealed record NativeCommunityHost(int Pid, long Started, string Version);
internal static class NativeCommunityEnvironment
{
    private static NativeCommunityHost? cached;
    private static string? lastDesktopDirectory;
    private static bool HasRuntime(string folder) =>
        File.Exists(Path.Combine(folder, "MagicSystemNative.exe")) &&
        File.Exists(Path.Combine(folder, "MagicDesktopComposition.exe"));

    internal static bool DesktopInstalled(string folder)
    {
        var image = Path.Combine(folder, "MagicCommunity.exe");
        if (!File.Exists(image) || !HasRuntime(folder)) return false;
        try { return Matches(image, null, FileVersionInfo.GetVersionInfo(image).ProductName, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { return false; }
    }
    internal static bool Matches(string image, string? family, string? product, bool nativeRuntime = false) => Path.GetFileName(image).Equals("MagicCommunity.exe", StringComparison.OrdinalIgnoreCase) &&
        (family?.StartsWith("MagicCommunity.Native_", StringComparison.Ordinal) == true || (string.IsNullOrEmpty(family) && product == "MagicCommunity" && nativeRuntime));
    internal static NativeCommunityHost? FindRunning()
    {
        // A running broker is stable until exit. Verify creation time to reject PID reuse.
        if (cached is { } known)
        {
            var handle = OpenProcess(0x1000, false, known.Pid);
            if (handle != 0)
            {
                try
                {
                    if (GetProcessTimes(handle, out long created, out _, out _, out _) && created == known.Started &&
                        GetExitCodeProcess(handle, out uint exit) && exit == 259) return known;
                }
                finally { CloseHandle(handle); }
            }
            cached = null;
        }
        var processes = Process.GetProcessesByName("MagicCommunity");
        try
        {
            foreach (var process in processes.OrderBy(Started))
            {
                try
                {
                    long started = process.StartTime.ToFileTimeUtc();
                    if (cached?.Pid == process.Id && cached.Started == started) return cached;
                    var handle = OpenProcess(0x1000, false, process.Id); if (handle == 0) continue;
                    try
                    {
                        var text = new StringBuilder(32768); int size = text.Capacity;
                        if (!QueryFullProcessImageName(handle, 0, text, ref size)) continue;
                        uint length = 0; string? family = null;
                        if (GetPackageFamilyName(handle, ref length, null) == 122 && length is > 0 and < 1024)
                        { var value = new StringBuilder((int)length); if (GetPackageFamilyName(handle, ref length, value) == 0) family = value.ToString(); }
                        var version = FileVersionInfo.GetVersionInfo(text.ToString());
                        string folder = Path.GetDirectoryName(text.ToString())!;
                        if (Matches(text.ToString(), family, version.ProductName, HasRuntime(folder)))
                        {
                            if (string.IsNullOrEmpty(family)) lastDesktopDirectory = folder;
                            return cached = new(process.Id, started, version.ProductVersion ?? "");
                        }
                    }
                    finally { CloseHandle(handle); }
                }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or IOException) { }
            }
            return null;
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }
    // Desktop starts before its same-name shell menu worker.
    private static long Started(Process process)
    {
        try { return process.StartTime.ToFileTimeUtc(); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return long.MaxValue; }
    }
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(nint h, out long created, out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(nint h, out uint exit);
    internal static bool Installed()
    {
        // The independent desktop edition is not an MSIX. Recheck files on exit
        // instead of loading the deployment runtime to enumerate unrelated packages.
        if (lastDesktopDirectory is { } last && DesktopInstalled(last)) return true;
        var standard = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MagicCommunityDesktop");
        return DesktopInstalled(standard) || PackagedInstall();
    }

    // Keep WinRT activation and its metadata off the desktop-only path.
    private static bool PackagedInstall()
    {
        try { return new PackageManager().FindPackagesForUser("").Any(p => p.Id.Name.Equals("MagicCommunity.Native", StringComparison.Ordinal)); }
        catch { return false; }
    }
    internal static bool IsHost(int pid, NativeCommunityHost expected)
    {
        if (pid != expected.Pid) return false;
        try { using var process = Process.GetProcessById(pid); using var self = Process.GetCurrentProcess(); return PeerMatches(expected, pid, process.StartTime.ToFileTimeUtc(), self.SessionId, process.SessionId); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }
    internal static bool PeerMatches(NativeCommunityHost expected, int pid, long created, int currentSession, int peerSession)
        => pid == expected.Pid && created == expected.Started && currentSession == peerSession;
    [DllImport("kernel32.dll")] private static extern nint OpenProcess(uint access, bool inherit, int id);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool QueryFullProcessImageName(nint handle, int flags, StringBuilder text, ref int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetPackageFamilyName(nint handle, ref uint length, StringBuilder? text);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
}
