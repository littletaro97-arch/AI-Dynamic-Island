using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using YoyoClawCompanion;
using YoyoClawCompanion.Services;

internal static class Program
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
    private static int checks;
    private sealed class TestApp : App
    {
        internal TestApp() => typeof(App).GetProperty("IsPreviewMode", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, true);
        protected override void OnStartup(StartupEventArgs e) { }
    }
    private static void Check(bool value, string name)
    { if (!value) throw new Exception(name); checks++; Console.WriteLine("PASS " + name); }
    private static void Throws<T>(Action action, string name) where T : Exception
    { try { action(); } catch (T) { Check(true, name); return; } throw new Exception(name); }

    [STAThread] private static void Main(string[] args)
    {
        AppSettings.TestDirectoryOverride = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "IslandRenderingConfig-" + Guid.NewGuid().ToString("N"));
        if (args.FirstOrDefault() == "--wait-fixture") { Console.WriteLine("ready"); Console.ReadLine(); return; }
        var settingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "YoyoClawCompanion", "settings.json");
        string? Hash() => File.Exists(settingsPath) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(settingsPath))) : null;
        var before = Hash();
        Check(!new IslandSettings().UseSoftwareRendering, "software rendering is opt-in for new users");
        var legacy = JsonSerializer.Deserialize<IslandSettings>("{\"ShowShadow\":false}")!;
        Check(!legacy.UseSoftwareRendering && !legacy.ShowShadow, "older settings preserve the system renderer");
        var saved = JsonSerializer.Deserialize<IslandSettings>(JsonSerializer.Serialize(new IslandSettings { UseSoftwareRendering = true }))!;
        Check(saved.UseSoftwareRendering, "software rendering preference round-trips");
        var current = new IslandSettings { UseSoftwareRendering = true };
        var preset = new SettingsPresetSlot { Settings = new IslandSettings { UseSoftwareRendering = false } };
        Check(SettingsPresetStore.Apply(preset, current).UseSoftwareRendering, "visual preset cannot disable process rendering preference");
        current.UseSoftwareRendering = false; preset.Settings.UseSoftwareRendering = true;
        Check(!SettingsPresetStore.Apply(preset, current).UseSoftwareRendering, "visual preset cannot enable process rendering preference");
        var snapshot = (IslandSettings)typeof(SettingsPresetStore).GetMethod("Snapshot", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, new object[] { saved })!;
        Check(!snapshot.UseSoftwareRendering && saved.UseSoftwareRendering, "preset snapshot omits rendering preference without mutating current state");

        var start = ApplicationRestart.CreateStartInfo(@"C:\Program Files\Island\YoyoClawCompanion.exe", "unused", 123, 456, true);
        Check(!start.UseShellExecute && start.CreateNoWindow && start.ArgumentList.Contains("--preview"), "restart preserves preview isolation without a shell");
        Check(start.ArgumentList.Last() == "--preview" && start.ArgumentList.Contains(ApplicationRestart.RenderingSettingsArgument), "restart returns to rendering settings");
        Check(ApplicationRestart.ReadParent(start.ArgumentList.ToArray()) == new RestartParent(123, 456), "restart parent identity is losslessly parsed");
        Check(ApplicationRestart.ReadParent([]) is null, "ordinary startup has no restart wait");
        Throws<InvalidDataException>(() => ApplicationRestart.ReadParent(["--restart-after", "-1", "2"]), "invalid parent process is rejected");
        Throws<InvalidDataException>(() => ApplicationRestart.ReadParent(["--restart-after", "1"]), "incomplete restart request is rejected");
        var dotnet = ApplicationRestart.CreateStartInfo(@"C:\Program Files\dotnet\dotnet.exe", @"C:\Island Test\YoyoClawCompanion.dll", 123, 456, false);
        Check(dotnet.ArgumentList[0] == @"C:\Island Test\YoyoClawCompanion.dll" && !dotnet.ArgumentList.Contains("--preview"), "dotnet-hosted restart preserves the assembly argument and normal mode");
        Throws<InvalidDataException>(() => ApplicationRestart.WaitForParentAsync(new(Environment.ProcessId, 1), TimeSpan.FromSeconds(1)).GetAwaiter().GetResult(), "restart cannot wait for itself");
        ApplicationRestart.WaitForParentAsync(new(int.MaxValue, 1), TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        Check(true, "already exited parent does not block startup");
        using (var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, ArgumentList = { "--wait-fixture" } })!)
        {
            try
            {
                child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                var identity = new RestartParent(child.Id, child.StartTime.ToUniversalTime().Ticks);
                ApplicationRestart.WaitForParentAsync(identity with { StartTimeUtcTicks = identity.StartTimeUtcTicks + 1 }, TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
                Check(!child.HasExited, "reused PID identity never waits on or stops an unrelated process");
                Throws<TimeoutException>(() => ApplicationRestart.WaitForParentAsync(identity, TimeSpan.FromMilliseconds(80)).GetAwaiter().GetResult(), "stuck parent wait has a bounded timeout");
                var wait = ApplicationRestart.WaitForParentAsync(identity, TimeSpan.FromSeconds(5));
                Check(!wait.IsCompleted, "replacement waits while the actual parent is alive");
                child.StandardInput.WriteLine("exit"); child.StandardInput.Flush();
                wait.GetAwaiter().GetResult();
                Check(child.HasExited, "replacement continues after parent exit");
            }
            finally { if (!child.HasExited) { child.StandardInput.Close(); child.WaitForExit(5000); } }
        }

        RenderOptions.ProcessRenderMode = RenderMode.Default;
        var app = new TestApp { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var main = new MainWindow(new IslandSettings());
        var window = new SettingsWindow(main);
        try
        {
            typeof(SettingsWindow).GetField("_loading", Flags)!.SetValue(window, true);
            var toggle = (CheckBox)window.FindName("SoftwareRenderingCheck");
            var button = (Button)window.FindName("RenderingRestartButton");
            var label = (TextBlock)window.FindName("RenderingCurrentModeText");
            void Refresh() => typeof(SettingsWindow).GetMethod("UpdateRenderingState", Flags)!.Invoke(window, new object[] { false });
            Check(toggle.IsChecked == false && button.Visibility == Visibility.Hidden, "unchanged renderer needs no restart");
            Check(toggle.Tag is ImageSource && toggle.IsDescendantOf((DependencyObject)window.FindName("AppearanceCard")), "rendering option reuses settings icons and belongs to appearance");
            toggle.IsChecked = true; Refresh();
            Check(button.Visibility == Visibility.Visible && button.IsEnabled, "selecting software offers restart");
            Check(!App.UsesSoftwareRendering && label.Text.Contains("系统默认"), "pending preference never pretends the current process has switched");
            toggle.IsChecked = false; Refresh();
            Check(button.Visibility == Visibility.Hidden, "reverting preference cancels the pending restart");
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly; Refresh();
            Check(App.UsesSoftwareRendering && label.Text.Contains("软件渲染") && button.IsEnabled, "software process accurately offers a return to the default renderer");
            toggle.IsChecked = true; Refresh();
            Check(button.Visibility == Visibility.Hidden && !button.IsEnabled, "matching software preference does not restart unnecessarily");
        }
        finally { window.Close(); main.Close(); app.Shutdown(); }
        Check(Hash() == before, "automated checks never modify user settings");
        Console.WriteLine($"{checks} rendering checks passed; no product process was launched or restarted.");
    }
}
