using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace YoyoClawCompanion.Services;

internal static class ApplicationLocator
{
    internal readonly record struct ProviderPresence(bool Codex, bool WorkBuddy, bool Yoyo, bool DeepSeek,
        int DoubaoProcesses = 0, int QwenProcesses = 0, bool DoubaoForeground = false, bool QwenForeground = false);

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);

    internal static bool IsWorkBuddyImage(ReadOnlySpan<char> name) =>
        name.Equals("WorkBuddy.exe", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("WorkBuddy-app.exe", StringComparison.OrdinalIgnoreCase);

    internal static ProviderPresence CaptureProviderPresence()
    {
        int doubao = 0, qwen = 0;
        bool doubaoActive = false, qwenActive = false;
        GetWindowThreadProcessId(GetForegroundWindow(), out var foreground);
        var codex = false; var workBuddy = false; var yoyo = false; var deepSeek = false;
        // Toolhelp supplies names/IDs without allocating a managed Process plus
        // thread/module metadata for every unrelated process on the computer.
        using var snapshot = CreateToolhelp32Snapshot(2, 0); // TH32CS_SNAPPROCESS
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        if (snapshot.IsInvalid || !Process32First(snapshot, ref entry))
        {
            var candidates = Process.GetProcessesByName("ChatGPT");
            try { codex = candidates.Any(IsCodexDesktopProcess); }
            finally { foreach (var process in candidates) process.Dispose(); }
            return new(codex, IsProcessRunning("WorkBuddy") || IsProcessRunning("WorkBuddy-app"), IsProcessRunning("HnMagicClawUI"), IsProcessRunning("DeepSeek Harness"));
        }
        do
        {
            ReadOnlySpan<char> raw = entry.Executable;
            int end = raw.IndexOf('\0');
            var name = end < 0 ? raw : raw[..end];
            if (IsWorkBuddyImage(name)) workBuddy = true;
            else if (name.Equals("DoubaoWork.exe", StringComparison.OrdinalIgnoreCase)) { doubao++; doubaoActive |= entry.ProcessId == foreground; }
            else if (name.Equals("QwenWorkCN.exe", StringComparison.OrdinalIgnoreCase)) { qwen++; qwenActive |= entry.ProcessId == foreground; }
            else if (name.Equals("HnMagicClawUI.exe", StringComparison.OrdinalIgnoreCase)) yoyo = true;
            else if (name.Equals("DeepSeek Harness.exe", StringComparison.OrdinalIgnoreCase)) deepSeek = true;
            else if (name.Equals("ChatGPT.exe", StringComparison.OrdinalIgnoreCase) && !codex)
            {
                codex = IsDesktopImage(entry.ProcessId);
            }
        }
        while (Process32Next(snapshot, ref entry));
        return new(codex, workBuddy, yoyo, deepSeek, doubao, qwen, doubaoActive, qwenActive);
    }

    // Avoid enumerating all modules in the Electron process on each poll.
    private static bool IsDesktopImage(uint id)
    {
        using var handle = OpenProcess(0x1000, false, id);
        if (handle.IsInvalid) return false;
        var path = System.Buffers.ArrayPool<char>.Shared.Rent(1024);
        try
        {
            int count = path.Length;
            return QueryFullProcessImageNameW(handle, 0, path, ref count) &&
                new ReadOnlySpan<char>(path, 0, count).Contains("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase);
        }
        finally { System.Buffers.ArrayPool<char>.Shared.Return(path); }
    }
    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint id);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle handle, uint flags, [Out] char[] path, ref int length);

    private static bool IsCodexDesktopProcess(Process process)
    {
        try { return process.MainModule?.FileName?.Contains("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase) == true; }
        catch { try { return process.MainWindowTitle.Contains("ChatGPT", StringComparison.OrdinalIgnoreCase); } catch { return false; } }
    }

    [System.Runtime.CompilerServices.InlineArray(260)]
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessNameBuffer { private char first; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, ProcessId;
        public UIntPtr DefaultHeap;
        public uint ModuleId, Threads, ParentId;
        public int BasePriority;
        public uint Flags;
        public ProcessNameBuffer Executable;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint processId);
    [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32First(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32Next(SafeFileHandle snapshot, ref ProcessEntry entry);

    public static bool IsProcessRunning(string processName)
    {
        var processes = Process.GetProcessesByName(processName);
        try { return processes.Length > 0; }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    public static string? FindRunningExecutable(string processName, Func<Process, bool>? predicate = null)
    {
        var processes = Process.GetProcessesByName(processName);
        try
        {
            foreach (var process in processes)
            {
                try
                {
                    if (predicate?.Invoke(process) == false) continue;
                    var path = process.MainModule?.FileName;
                    if (IsExecutable(path)) return Path.GetFullPath(path!);
                }
                catch { }
            }
        }
        finally { foreach (var process in processes) process.Dispose(); }
        return null;
    }

    public static string? FindYoyoExecutable(string? rememberedPath)
    {
        var running = FindRunningExecutable("HnMagicClawUI");
        if (running is not null) return running;
        if (IsExpectedExecutable(rememberedPath, "HnMagicClawUI.exe")) return Path.GetFullPath(rememberedPath!);
        var registered = FindAppPath("HnMagicClawUI.exe") ?? FindUninstallExecutable("HnMagicClawUI.exe", "MagicClaw", "YOYO");
        if (registered is not null) return registered;

        foreach (var root in CandidateDirectories("HONOR", "MagicClaw"))
        {
            var resolved = ResolveYoyoCurrent(root);
            if (resolved is not null) return resolved;
        }
        return null;
    }

    public static string? FindWorkBuddyExecutable(string? rememberedPath)
    {
        var running = FindRunningExecutable("WorkBuddy");
        if (running == null && FindRunningExecutable("WorkBuddy-app") is { } app)
        {
            // Prefer the stable launcher over a version-specific Electron path.
            var version = Directory.GetParent(app);
            if (version?.Parent?.Name.Equals("versions", StringComparison.OrdinalIgnoreCase) == true &&
                version.Parent.Parent is { } home && File.Exists(Path.Combine(home.FullName, "WorkBuddy.exe")))
                return Path.Combine(home.FullName, "WorkBuddy.exe");
            running = app;
        }
        if (running is not null) return running;
        if (IsExpectedExecutable(rememberedPath, "WorkBuddy.exe")) return Path.GetFullPath(rememberedPath!);
        var registered = FindAppPath("WorkBuddy.exe") ?? FindUninstallExecutable("WorkBuddy.exe", "WorkBuddy");
        if (registered is not null) return registered;

        foreach (var root in CandidateDirectories("WorkBuddy"))
        {
            var candidate = Path.Combine(root, "WorkBuddy.exe");
            if (File.Exists(candidate)) return Path.GetFullPath(candidate);
        }
        return null;
    }

    public static string? FindCodexDesktopExecutable(string? rememberedPath, Func<Process, bool> predicate)
    {
        var running = FindRunningExecutable("ChatGPT", predicate);
        if (running is not null) return running;
        if (IsExpectedExecutable(rememberedPath, "ChatGPT.exe")) return Path.GetFullPath(rememberedPath!);
        return FindAppPath("ChatGPT.exe");
    }

    public static bool IsCodexDesktopInstalled(string? rememberedPath, Func<Process, bool> predicate)
        => FindCodexDesktopExecutable(rememberedPath, predicate) is not null || HasPackagedApp("OpenAI.Codex_");

    public static bool IsExpectedProviderExecutable(string provider, string? path)
        => provider.ToLowerInvariant() switch
        {
            "yoyo" => IsExpectedExecutable(path, "HnMagicClawUI.exe"),
            "codex" => IsExpectedExecutable(path, "ChatGPT.exe"),
            "workbuddy" => IsExpectedExecutable(path, "WorkBuddy.exe") || IsExpectedExecutable(path, "WorkBuddy-app.exe"),
            "doubao" => IsExpectedExecutable(path, "DoubaoWork.exe"),
            "qwen" => IsExpectedExecutable(path, "QwenWorkCN.exe"),
            "deepseek" => IsExpectedExecutable(path, "DeepSeek Harness.exe"),
            _ => false
        };

    public static string? FindDoubaoExecutable(string? rememberedPath)
        => FindOfficeExecutable(rememberedPath, "DoubaoWork.exe", "豆包工作");

    public static string? FindQwenExecutable(string? rememberedPath)
        => FindOfficeExecutable(rememberedPath, "QwenWorkCN.exe", "千问办公");

    private static string? FindOfficeExecutable(string? remembered, string file, string product)
        => IsExpectedExecutable(remembered, file) ? Path.GetFullPath(remembered!)
            : FindRunningExecutable(Path.GetFileNameWithoutExtension(file)) ?? FindAppPath(file)
                ?? FindUninstallExecutable(file, product);

    public static string? FindDeepSeekExecutable(string? rememberedPath)
        => FindRunningExecutable("DeepSeek Harness")
            ?? (IsExpectedExecutable(rememberedPath, "DeepSeek Harness.exe") ? Path.GetFullPath(rememberedPath!) : null)
            ?? FindAppPath("DeepSeek Harness.exe")
            ?? FindUninstallExecutable("DeepSeek Harness.exe", "DeepSeek Harness");

    public static string? FindCodexCliExecutable()
    {
        var running = FindRunningExecutable("codex");
        if (running is not null) return running;
        var pathExecutable = FindOnPath("codex.exe");
        if (pathExecutable is not null) return pathExecutable;

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (var candidate in new[]
        {
            Path.Combine(local, "Microsoft", "WindowsApps", "codex.exe"),
            Path.Combine(local, "OpenAI", "Codex", "bin", "codex.exe")
        }) if (File.Exists(candidate)) return Path.GetFullPath(candidate);

        try
        {
            var root = Path.Combine(local, "OpenAI", "Codex", "bin");
            return Directory.Exists(root)
                ? new DirectoryInfo(root).EnumerateFiles("codex.exe", SearchOption.AllDirectories).OrderByDescending(file => file.LastWriteTimeUtc).FirstOrDefault()?.FullName
                : null;
        }
        catch { return null; }
    }

    private static string? ResolveYoyoCurrent(string root)
    {
        try
        {
            var currentFile = Path.Combine(root, "current.json");
            if (File.Exists(currentFile))
            {
                using var document = JsonDocument.Parse(File.ReadAllText(currentFile));
                if (document.RootElement.TryGetProperty("path", out var value))
                {
                    var configured = value.GetString();
                    if (!string.IsNullOrWhiteSpace(configured))
                    {
                        var resolved = Path.IsPathFullyQualified(configured) ? Path.GetFullPath(configured) : Path.GetFullPath(Path.Combine(root, configured));
                        if (IsExpectedExecutable(resolved, "HnMagicClawUI.exe")) return resolved;
                    }
                }
            }
            var launcher = Path.Combine(root, "HnMagicClawUI.exe");
            return File.Exists(launcher) ? Path.GetFullPath(launcher) : null;
        }
        catch { return null; }
    }

    private static IEnumerable<string> CandidateDirectories(params string[] segments)
    {
        var bases = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        };
        foreach (var basePath in bases.Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            yield return Path.Combine(new[] { basePath }.Concat(segments).ToArray());
            if (segments.Length == 1) yield return Path.Combine(basePath, "Programs", segments[0]);
        }
    }

    private static string? FindOnPath(string fileName)
    {
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(directory.Trim().Trim('"'), fileName);
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
            catch { }
        }
        return null;
    }

    private static string? FindAppPath(string fileName)
    {
        const string prefix = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\";
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var key = baseKey.OpenSubKey(prefix + fileName);
                var path = CleanRegistryPath(key?.GetValue(null)?.ToString());
                if (IsExecutable(path)) return Path.GetFullPath(path!);
            }
            catch { }
        }
        return null;
    }

    private static string? FindUninstallExecutable(string fileName, params string[] productNames)
    {
        const string uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var root = baseKey.OpenSubKey(uninstall);
                if (root is null) continue;
                foreach (var name in root.GetSubKeyNames())
                {
                    using var item = root.OpenSubKey(name);
                    var displayName = item?.GetValue("DisplayName")?.ToString() ?? "";
                    if (!productNames.Any(product => displayName.Contains(product, StringComparison.OrdinalIgnoreCase))) continue;
                    var icon = CleanRegistryPath(item?.GetValue("DisplayIcon")?.ToString());
                    if (IsExpectedExecutable(icon, fileName)) return Path.GetFullPath(icon!);
                    // These two installers only register a .ico next to the app or its version folders.
                    if (fileName is "DoubaoWork.exe" or "QwenWorkCN.exe" && Path.GetDirectoryName(icon) is string folder &&
                        Path.IsPathFullyQualified(folder) && Directory.Exists(folder))
                    {
                        var direct = Path.Combine(folder, fileName);
                        if (File.Exists(direct)) return direct;
                        if (fileName == "QwenWorkCN.exe")
                        {
                            var app = Directory.EnumerateDirectories(folder)
                                .Where(d => Version.TryParse(Path.GetFileName(d).Split('-')[0], out _))
                                .OrderByDescending(d => Version.Parse(Path.GetFileName(d).Split('-')[0]))
                                .ThenByDescending(d => d, StringComparer.OrdinalIgnoreCase)
                                .Select(d => Path.Combine(d, fileName)).FirstOrDefault(File.Exists);
                            if (app != null) return app;
                        }
                    }
                    var location = item?.GetValue("InstallLocation")?.ToString();
                    if (!string.IsNullOrWhiteSpace(location))
                    {
                        var candidate = Path.Combine(location, fileName);
                        if (File.Exists(candidate)) return Path.GetFullPath(candidate);
                    }
                }
            }
            catch { }
        }
        return null;
    }

    private static bool HasPackagedApp(string packagePrefix)
    {
        const string packages = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(packages);
            return root?.GetSubKeyNames().Any(name => name.StartsWith(packagePrefix, StringComparison.OrdinalIgnoreCase)) == true;
        }
        catch { return false; }
    }

    private static string? CleanRegistryPath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var path = value.Trim().Trim('"');
        var comma = path.LastIndexOf(',');
        if (comma > 2 && int.TryParse(path[(comma + 1)..], out _)) path = path[..comma].Trim().Trim('"');
        return Environment.ExpandEnvironmentVariables(path);
    }

    private static bool IsExecutable(string? path) => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) && File.Exists(path);
    private static bool IsExpectedExecutable(string? path, string fileName) => IsExecutable(path) && string.Equals(Path.GetFileName(path), fileName, StringComparison.OrdinalIgnoreCase);
}
