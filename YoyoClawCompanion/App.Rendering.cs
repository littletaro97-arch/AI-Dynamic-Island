using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Interop;
using YoyoClawCompanion.Services;

namespace YoyoClawCompanion;

public partial class App
{
    private bool _openSettingsWhenReady, _refreshWhenReady, _restartInProgress;
    internal static bool UsesSoftwareRendering => RenderOptions.ProcessRenderMode == RenderMode.SoftwareOnly;

    private void RecordRenderingStartup(bool requestedSoftware, int windowsBeforeCreation, string startupRoute, bool viewCreated, string? startupPresenter)
    {
        var snapshot = new { pid = Environment.ProcessId, at = DateTimeOffset.UtcNow,
            requestedSoftware, configuredMode = RenderOptions.ProcessRenderMode.ToString(),
            windowsBeforeCreation, startupRoute, viewCreated, startupPresenter,
            version = typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion };
        _ = Task.Run(() =>
        {
            try
            {
                var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YoyoClawCompanion");
                Directory.CreateDirectory(directory);
                File.WriteAllText(Path.Combine(directory, $"rendering-{snapshot.pid}.json"), JsonSerializer.Serialize(snapshot));
            }
            catch { } // Diagnostics must not prevent normal startup.
        });
    }

    internal async Task<bool> RestartForRenderingAsync(IslandSettings settings)
    {
        if (_restartInProgress) return false;
        _restartInProgress = true;
        try
        {
            await AppSettings.SaveAsync(settings);
            // SaveAsync preserves normal non-fatal settings failures; do not quit
            // for a rendering restart unless the requested preference reached disk.
            if (await Task.Run(() => AppSettings.Load().UseSoftwareRendering) != settings.UseSoftwareRendering)
                return false;
            using var current = Process.GetCurrentProcess();
            var executable = Environment.ProcessPath ?? throw new IOException("Missing application executable");
            var start = ApplicationRestart.CreateStartInfo(executable,
                Path.Combine(AppContext.BaseDirectory, "YoyoClawCompanion.dll"), current.Id,
                current.StartTime.ToUniversalTime().Ticks, IsPreviewMode);
            using var child = Process.Start(start);
            if (child is null) return false;
            Shutdown();
            return true;
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return false; }
        finally { _restartInProgress = false; }
    }
}
