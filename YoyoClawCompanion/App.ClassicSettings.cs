using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using YoyoClawCompanion.Services;

namespace YoyoClawCompanion;

public partial class App
{
    static App()
    {
        // Select WPF's WM_POINTER stack before the first HWND on this STA.
        // Do not disable pen/touch or change the island's input implementation.
        if (Environment.GetCommandLineArgs() is [_, "--classic-settings", _])
            AppContext.SetSwitch("Switch.System.Windows.Input.Stylus.EnablePointerSupport", true);
    }

    internal async Task RunClassicAsync(int parentId, Action<SettingsWindow>? exercise = null)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            using var parent = Process.GetProcessById(parentId);
            if (parentId == Environment.ProcessId || !Console.IsInputRedirected || !Console.IsOutputRedirected)
                throw new InvalidDataException();
            parent.EnableRaisingEvents = true;
            parent.Exited += (_, _) => Environment.Exit(0);
            if (parent.HasExited) { Shutdown(); return; }
            using var input = new StreamReader(Console.OpenStandardInput(), RenderLink.Utf8);
            var output = new RenderLink(new StreamWriter(Console.OpenStandardOutput(), RenderLink.Utf8) { AutoFlush = true });
            var writer = Task.Run(output.WriteAsync);
            var line = await input.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8));
            if (JsonSerializer.Deserialize<ClassicUpdate>(line ?? "") is not { Kind: "start", Settings: not null } init)
                throw new InvalidDataException();
            RenderOptions.ProcessRenderMode = init.Software ? RenderMode.SoftwareOnly : RenderMode.Default;
            IsPreviewMode = init.Preview;
            AppSettings.TestDirectoryOverride = init.TestDirectory;
            using var model = new ClassicSettingsModel(init, output);
            var window = new SettingsWindow(model);
            MainWindow = window;
            bool offscreen = init.TestDirectory != null;
            if (offscreen) window.PrepareOffscreen();
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.Closed += (_, _) =>
            {
                model.Flush();
                output.Send(new ClassicCommand("closing"));
                closed.TrySetResult();
            };
            void Receive(ClassicUpdate message)
            {
                switch (message.Kind)
                {
                    case "activate":
                        if (closed.Task.IsCompleted) return;
                        window.RestoreSettings(message.Reveal, offscreen);
                        output.Send(new ClassicCommand("activated", Sequence: message.Sequence));
                        break;
                    case "close":
                        if (!closed.Task.IsCompleted) window.Close();
                        break;
                    default: model.Receive(message); break;
                }
            }
            var reader = Task.Run(() => RenderLink.ReadAsync<ClassicUpdate>(input, Dispatcher, Receive));
            window.RestoreSettings(init.Reveal, offscreen);
            output.Send(new ClassicCommand("ready"));
            if (offscreen) exercise?.Invoke(window);
            await Task.WhenAny(reader, closed.Task, writer);
            if (reader.IsCompleted) await reader;
            if (!closed.Task.IsCompleted) window.Close();
            await window.FinalPluginValues.WaitAsync(TimeSpan.FromSeconds(4));
            output.Send(new ClassicCommand("closed"));
            output.Complete();
            await writer.WaitAsync(TimeSpan.FromSeconds(2));
            Shutdown();
        }
        catch (Exception error)
        {
            WriteCrashLog("ClassicWindow", error);
            Shutdown(1);
        }
    }
}

public partial class SettingsWindow
{
    internal void PrepareOffscreen()
    {
        _pluginCatalogRequested = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowActivated = ShowInTaskbar = Topmost = false;
        Left = -24000;
        Top = -18000;
    }
    internal void RestoreSettings(string? reveal = null, bool offscreen = false)
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (!IsVisible) Show();
        if (!offscreen) Activate();
        if (reveal == "UseSoftwareRendering") OpenRenderingOptions();
    }
}
