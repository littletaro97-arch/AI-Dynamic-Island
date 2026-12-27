using System.Diagnostics;
using System.Windows.Threading;
using Island.NativeSettings;
using YoyoClawCompanion.Services;

namespace YoyoClawCompanion;

public partial class MainWindow
{
    private NativeSettingsSession? _nativeSettings;
    internal void OpenSettingsInterface(string? mode = null, string? revealField = null)
    {
        if (_renderOutput != null) { _renderOutput.Send(new RenderReply("settings")); return; }
        mode ??= _settings.SettingsInterfaceMode;
        if (mode == "native")
        {
            if (Classic != null) { Classic.Close(openNative:true, revealField); return; }
            _nativeSettings ??= new(this);
            _nativeSettings.Open(revealField); return;
        }
        OpenClassicSettings(revealField);
    }
    internal void SetSettingsInterfacePreference(string mode)
    {
        _settings.SettingsInterfaceMode = mode == "native" ? "native" : "classic";
        PersistSettingsAsync();
    }
    private sealed partial class NativeSettingsSession : IDisposable
    {
        private readonly MainWindow island;
        private readonly NativeSettingsPresenter presenter;
        private readonly DispatcherTimer valueDelay = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
        private readonly Dictionary<string, object?> pendingValues = [];
        private readonly List<long> pendingValueSequences = [];
        private readonly SortedSet<long> pendingSequences = [];
        private long receivedSequence;
        private bool disposed;
        private string notice = "";
        internal NativeSettingsSession(MainWindow island)
        {
            this.island = island;
            presenter = new(command => island.Dispatcher.BeginInvoke(() => Receive(command)));
            presenter.Failed += error => island.Dispatcher.BeginInvoke(() =>
            {
                Trace.WriteLine("Native settings failed: " + error);
                if (!disposed && !island.classicFailed) island.OpenSettingsInterface("classic");
            });
            presenter.Closed += () => island.Dispatcher.BeginInvoke(() => { FlushValues(); });
            valueDelay.Tick += (_, _) => FlushValues();
            island.PositionChanged += Changed; island.DisplaysChanged += Changed; island.ProviderAvailabilityChanged += Changed;
            island.PluginsChanged += Changed; island.PluginPresentationChanged += Changed;
            island.UpdateService.Changed += Changed; island.NotificationFiltersChanged += Changed;
            island.SystemNotifications.StatusChanged += Changed;
            island.Closed += (_, _) => Dispose();
        }
        internal void Open(string? revealField)
        {
            presenter.Open(Snapshot(), revealField);
            if (!presetsLoaded) _ = LoadPresetsAsync();
        }
        internal void Close() { FlushValues(); presenter.Close(); }
        private void Changed(object? sender, EventArgs args) => island.Dispatcher.BeginInvoke(Refresh);
        internal void Refresh() { if (!disposed && presenter.IsOpen) presenter.Update(Snapshot()); }
        private void Receive(NativeSettingsCommand command)
        {
            if (disposed) return;
            receivedSequence = Math.Max(receivedSequence, command.Sequence); pendingSequences.Add(command.Sequence);
            if (command.Kind == "set" && !command.Key.StartsWith("plugin.") && !command.Key.StartsWith("PresetName"))
            {
                pendingValues[command.Key] = command.Value; pendingValueSequences.Add(command.Sequence);
                if (!valueDelay.IsEnabled) valueDelay.Start(); return;
            }
            FlushValues(); _ = ExecuteAndAcknowledge(command);
        }
        private void Acknowledge(IEnumerable<long> sequences)
        { foreach (var sequence in sequences) pendingSequences.Remove(sequence); Refresh(); }
        private void FlushValues()
        {
            valueDelay.Stop(); if (pendingValues.Count == 0) return;
            var changes = pendingValues.ToArray(); pendingValues.Clear();
            var sequences = pendingValueSequences.ToArray(); pendingValueSequences.Clear();
            try
            {
                var current = island._settings;
                var edited = current.CopyForSettingsEdit();
                foreach (var (key, value) in changes)
                    if (!NativeSettingsBinding.Apply(edited, key, value)) throw new InvalidOperationException("未知设置项：" + key);
                if (changes.All(change => NativeSettingsBinding.UiOnly(change.Key)))
                { island._settings = edited; island.PersistSettingsAsync(); notice = "设置已保存，下次打开设置时生效。"; }
                else
                {
                    if (current.EnableSystemNotifications != edited.EnableSystemNotifications)
                        _ = island.ConfigureSystemNotificationsAsync(requestAccess: edited.EnableSystemNotifications);
                    island.ApplySettings(edited, refreshStatus: changes.Any(change => NativeSettingsBinding.RefreshesStatus(change.Key)), preserveMarquee: true);
                    if (changes.Any(change => change.Key is "YoyoCheckin" or "YoyoLaunch")) island.StartYoyoCheckinFromSettings();
                    notice = "设置已保存";
                }
            }
            catch (Exception error) { notice = "未能应用设置：" + error.Message; }
            finally { Acknowledge(sequences); }
        }
        private async Task ExecuteAndAcknowledge(NativeSettingsCommand command)
        {
            try { await Execute(command); }
            catch (Exception error) { notice = "操作未完成：" + error.Message; }
            finally { Acknowledge([command.Sequence]); }
        }
        public void Dispose()
        {
            if (disposed) return;
            FlushValues(); disposed = true; valueDelay.Stop(); presenter.Dispose();
            island.PositionChanged -= Changed; island.DisplaysChanged -= Changed; island.ProviderAvailabilityChanged -= Changed;
            island.PluginsChanged -= Changed; island.PluginPresentationChanged -= Changed;
            island.UpdateService.Changed -= Changed; island.NotificationFiltersChanged -= Changed; island.SystemNotifications.StatusChanged -= Changed;
        }
    }
}
