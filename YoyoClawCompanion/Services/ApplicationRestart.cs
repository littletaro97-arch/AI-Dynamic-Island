using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace YoyoClawCompanion.Services;

internal readonly record struct RestartParent(int Id, long StartTimeUtcTicks);

internal static class ApplicationRestart
{
    internal const string RenderingSettingsArgument = "--rendering-settings";
    private const string WaitArgument = "--restart-after";
    internal static ProcessStartInfo CreateStartInfo(string executable, string assembly, int id, long started, bool preview)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(executable)! };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            start.WorkingDirectory = Path.GetDirectoryName(assembly)!;
            start.ArgumentList.Add(assembly);
        }
        start.ArgumentList.Add(WaitArgument);
        start.ArgumentList.Add(id.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add(started.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add(RenderingSettingsArgument);
        if (preview) start.ArgumentList.Add("--preview");
        return start;
    }
    internal static RestartParent? ReadParent(string[] args)
    {
        var index = Array.IndexOf(args, WaitArgument);
        if (index < 0) return null;
        if (index + 2 >= args.Length || !int.TryParse(args[index + 1], out var id) || id <= 0 ||
            !long.TryParse(args[index + 2], out var started) || started <= 0)
            throw new InvalidDataException("Invalid restart parent identity");
        return new(id, started);
    }
    internal static async Task WaitForParentAsync(RestartParent parent, TimeSpan timeout)
    {
        if (parent.Id == Environment.ProcessId) throw new InvalidDataException("Cannot wait for this process to exit");
        Process process;
        try { process = Process.GetProcessById(parent.Id); }
        catch (ArgumentException) { return; }
        using (process)
        {
            try { if (process.StartTime.ToUniversalTime().Ticks != parent.StartTimeUtcTicks) return; }
            catch (InvalidOperationException) { return; }
            using var cancellation = new CancellationTokenSource(timeout);
            try { await process.WaitForExitAsync(cancellation.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw new TimeoutException("Previous instance has not exited"); }
        }
    }
}
