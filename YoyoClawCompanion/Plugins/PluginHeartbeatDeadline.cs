namespace YoyoClawCompanion.Plugins;

// TickCount64 includes suspension time. If the watchdog itself was not
// scheduled, it must permit a fresh ping/pong before blaming the worker.
// This uses the existing watchdog tick; no power event or additional timer.
internal sealed class PluginHeartbeatDeadline(long started)
{
    private long lastCheck = started;
    private long? resumedAt;
    internal bool Expired(long now, long lastResponse)
    {
        if (now - lastCheck > 5000) resumedAt = now;
        lastCheck = now;
        return now - System.Math.Max(lastResponse, resumedAt ?? lastResponse) > 10000;
    }
}
