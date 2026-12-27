using System.Windows.Threading;
using YoyoClawCompanion.Services;

namespace YoyoClawCompanion;

public partial class MainWindow
{
    // Only the host owns polling, plugin sessions, startup registration, settings
    // persistence and listening for Windows notifications.
    private string? _rendererExe;
    private IslandRenderer? _renderer;
    private RenderState? _latestRenderState;
    private int _rendererFailures;
    private long _rendererStarted;
    private bool _renderOffscreen, _rendererWake, _rendererReturning;
    private bool IsRenderHost => _rendererExe != null;
    internal IslandRenderer? Renderer => _renderer;

    internal void EnableRenderer(string path, bool offscreen = false)
    {
        _rendererExe = path;
        _renderOffscreen = offscreen;
        Closed += (_, _) => _renderer?.KillOwnWorker();
    }

    private void StartRenderHost()
    {
        _deferredWindow = true;
        ApplySettings(_settings, false);
        StartServices();
        EnsureRenderer();
    }

    private string[] InstalledForRenderer() => ProviderOrder().Where(IsProviderInstalled).ToArray();

    private void EnsureRenderer()
    {
        if (!IsRenderHost || ExternalPresentationActive || _renderer != null ||
            _lifetimeCancellation.IsCancellationRequested || Dispatcher.HasShutdownStarted) return;
        _rendererStarted = Environment.TickCount64;
        _renderer = new(Dispatcher, _rendererExe!, HandleRendererReply, RendererExited);
        TracePresentation("renderer-start");
        _renderer.Start(new("start", _settings, InstalledForRenderer(), _latestRenderState,
            Animate: _rendererReturning, Offscreen: _renderOffscreen));
        _rendererReturning = true;
        FlushRendererToasts();
        if (_rendererWake) _renderer.Send(new("wake"));
        _rendererWake = false;
    }

    private void FlushRendererToasts()
    {
        if (_renderer is not { Stopping: false } renderer || _pendingSystemToasts.Count == 0) return;
        renderer.Send(new("batch", Batch: _pendingSystemToasts.Take(_pendingSystemToasts.Count)));
    }

    private void StopRenderer()
    {
        _rendererWake = false;
        _rendererReturning = true;
        if (_pendingSystemToasts.Count > 0)
        {
            foreach (var t in _pendingSystemToasts.Take(_pendingSystemToasts.Count))
                _plugins?.Notice(new(t.Source, t.Title, t.Body, t.Id, t.AppUserModelId));
        }
        if (_renderer == null) return;
        TracePresentation("renderer-retire");
        _renderer.Stop();
    }

    private async void RendererExited(IslandRenderer instance, bool expected)
    {
        if (_renderer != instance) return;
        _renderer = null;
        if (_lifetimeCancellation.IsCancellationRequested || Dispatcher.HasShutdownStarted) return;
        if (instance.StopTimedOut) TracePresentation("renderer-stop-timeout");
        TracePresentation(expected ? "renderer-released" : "renderer-fault");
        if (ExternalPresentationActive) return;
        if (!expected)
        {
            if (instance.Ready && Environment.TickCount64 - _rendererStarted > 30000) _rendererFailures = 0;
            if (++_rendererFailures > 2)
            {
                // Fail usable if child execution is blocked. Never loop/restart the whole application.
                TracePresentation("renderer-local-fallback");
                _rendererExe = null;
                _deferredWindow = false;
                EnsureIslandView();
                ShowActivated = false;
                Show();
                return;
            }
            await Task.Delay(250 * _rendererFailures);
        }
        EnsureRenderer();
    }

    private void HandleRendererReply(RenderReply reply)
    {
        if (_lifetimeCancellation.IsCancellationRequested || ExternalPresentationActive) return;
        switch (reply.Kind)
        {
            case "ready": TracePresentation("renderer-ready"); break;
            case "settings": OpenHome(); break;
            case "exit": System.Windows.Application.Current.Shutdown(); break;
            case "reset": RefreshFromExternalRequest(); break;
            case "refresh": NotifyStatusChangedFromExternalRequest(); break;
            case "displays": DisplaysChanged?.Invoke(this, EventArgs.Empty); break;
            case "mute" when reply.Rule != null: _ = IgnoreNotificationRuleAsync(reply.Rule); break;
            case "hidden" when reply.Hidden != null:
                _suppressedProviders.Clear();
                _suppressedProviders.UnionWith(reply.Hidden.Where(ProviderCatalog.IsKnown));
                SaveProviderSuppression();
                break;
            case "position" when reply.Placement is { } p:
                _settings.X = p.X; _settings.Y = p.Y;
                _settings.PositionPreset = p.Preset;
                _settings.PreferredDisplayId = p.Preferred;
                _settings.PrimaryDisplayPosition = p.Primary;
                _settings.SecondaryDisplayPositions = p.Secondary;
                PersistSettingsAsync();
                PositionChanged?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    private bool _sendSettingsPending;
    private void SendRenderSettings(bool preset = false)
    {
        if (_renderer is not { Stopping: false } renderer) return;
        if (preset) { renderer.Send(new("preset", _settings, InstalledForRenderer())); return; }
        if (_sendSettingsPending) return;
        _sendSettingsPending = true;
        Dispatcher.BeginInvoke(() =>
        {
            _sendSettingsPending = false;
            if (_renderer == renderer && !renderer.Stopping)
                renderer.Send(new("settings", _settings, InstalledForRenderer()));
        }, DispatcherPriority.Render);
    }

    private void ExitIsland()
    {
        if (_renderOutput != null) _renderOutput.Send(new RenderReply("exit"));
        else System.Windows.Application.Current.Shutdown();
    }
}
