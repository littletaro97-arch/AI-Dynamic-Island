using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Management.Deployment;

namespace CommunityStatusbarAdapter;

internal sealed record SeelenHost(int Pid, long Started, string Cli, string Version);
internal static class SeelenEnvironment
{
    private static SeelenHost? cached;
    internal static SeelenHost? FindRunning()
    {
        foreach (var process in Process.GetProcessesByName("seelen-ui"))
        using (process)
        {
            try
            {
                var started = process.StartTime.ToFileTimeUtc();
                if (cached?.Pid == process.Id && cached.Started == started) return cached;
                var handle = OpenProcess(0x1000, false, process.Id); if (handle == 0) continue;
                string path;
                try { var text = new StringBuilder(32768); var size = text.Capacity; if (!QueryFullProcessImageName(handle, 0, text, ref size)) continue; path = text.ToString(); }
                finally { CloseHandle(handle); }
                var cli = ResolveCli(path, RegisteredInstallRoots, File.Exists); if (cli == null) continue;
                return cached = new(process.Id, started, cli, FileVersionInfo.GetVersionInfo(path).ProductVersion ?? "");
            }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or IOException) { }
        }
        return null;
    }
    // A portable/community host can live separately from the registered CLI.
    // Resolve standard package metadata, never a community project's version paths.
    internal static string? ResolveCli(string hostExecutable, Func<IEnumerable<string>> registeredRoots, Func<string, bool> exists)
    {
        var sibling = Path.Combine(Path.GetDirectoryName(hostExecutable)!, "slu.exe");
        if (exists(sibling)) return sibling;
        foreach (var root in registeredRoots())
        {
            var candidate = Path.Combine(root, "slu.exe");
            if (exists(candidate)) return candidate;
        }
        return null;
    }
    private static IEnumerable<string> RegisteredInstallRoots()
    {
        try { return new PackageManager().FindPackagesForUser("")
            .Where(p => p.Id.Name.Equals("Seelen.SeelenUI", StringComparison.OrdinalIgnoreCase))
            .Select(p => p.InstalledLocation.Path).ToArray(); }
        catch { return []; }
    }
    internal static bool Installed()
    {
        try { return new PackageManager().FindPackagesForUser("").Any(p => p.Id.Name.Equals("Seelen.SeelenUI", StringComparison.OrdinalIgnoreCase)); }
        catch { return false; }
    }
    internal static async Task<bool> Resource(SeelenHost host, string operation, string kind, string path, CancellationToken token = default)
    {
        var info = new ProcessStartInfo(host.Cli) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "resource", operation, kind, path }) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new IOException("Seelen CLI did not start");
        try { await process.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(5), token); return process.ExitCode == 0; }
        catch { try { process.Kill(); } catch { } throw; }
    }
    [DllImport("kernel32.dll")] private static extern nint OpenProcess(uint access, bool inherit, int id);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool QueryFullProcessImageName(nint process, int flags, StringBuilder text, ref int length);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
}
