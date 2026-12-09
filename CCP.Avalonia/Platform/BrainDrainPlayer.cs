using System;
using System.ComponentModel;
using System.Threading;
using Avalonia.Threading;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Platform;

// Audio only. Desktop capture, melt and Studio controls remain a separate port.
// WPF Services/LockCard/BrainDrainService.cs:138-146,280-306,417-432.
internal sealed class BrainDrainPlayer
{
    internal static BrainDrainPlayer? Instance;
    internal event EventHandler? Triggered;
    private readonly Func<string, Action, LibVlcAudio.IPreparedVoice?> _prepare;
    private readonly TimeProvider _time;
    private readonly Func<double> _roll;
    private readonly Action<Action> _dispatch;
    private readonly object _gate = new();
    private ITimer? _timer;
    private MindWipePlayer.IVoice? _voice;
    private bool _busy, _running;
    // WPF BrainDrainService.Intensity: a session ramp drives the running player, never the saved preference.
    // Null = follow BrainDrainIntensity live (the Studio slider, presets).
    private double? _rampIntensity;
    private long _generation, _runGeneration;
    private AppSettings? _settings;
    private SettingsService? _service;
    internal BrainDrainPlayer(Func<string, Action, LibVlcAudio.IPreparedVoice?> prepare,
        TimeProvider? time = null, Func<double>? roll = null, Action<Action>? dispatch = null)
    { _prepare = prepare; _time = time ?? TimeProvider.System; _roll = roll ?? Random.Shared.NextDouble;
      _dispatch = dispatch ?? (action => Dispatcher.UIThread.Post(action)); }
    internal bool IsRunning { get { lock (_gate) return _running; } }
    internal double? RampIntensity { get { lock (_gate) return _rampIntensity; } }
    internal void SetIntensity(double intensity) { lock (_gate) if (_running) _rampIntensity = Math.Clamp(intensity, 0, 100); }
    internal void Start()
    {
        lock (_gate)
        {
            if (_running || !CoreSettings.Current.BrainDrainEnabled) return;
            _running = true;
            _rampIntensity = null;
            _settings = CoreSettings.Current;
            _settings.PropertyChanged += Changed;
            _service = CoreSettings.Service;
            if (_service != null) _service.CurrentReplaced += Replaced;
            var interval = BrainDrainAudioPolicy.Interval(_settings.BrainDrainHighRefresh);
            _timer = _time.CreateTimer(_ => Tick(interval), null, interval, interval);
        }
        App.DiscordRpc?.SetBrainDrainActivity();
    }
    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppSettings.MasterVolume) or nameof(AppSettings.BrainDrainVolume))
            lock (_gate) if (_voice != null) _voice.Volume = Gain();
    }
    // A cloud restore/reset swaps the settings object: follow it so live gain changes still land.
    private void Replaced()
    {
        lock (_gate)
        {
            if (!_running) return;
            if (_settings != null) _settings.PropertyChanged -= Changed;
            _settings = CoreSettings.Current; _settings.PropertyChanged += Changed;
            if (_voice != null) _voice.Volume = Gain();
        }
    }
    private static double Gain() => BrainDrainAudioPolicy.Volume(CoreSettings.Current.MasterVolume, CoreSettings.Current.BrainDrainVolume);
    internal void Tick(TimeSpan interval)
    {
        long generation, runGeneration;
        lock (_gate)
        {
            if (!_running || _busy || _roll() >= BrainDrainAudioPolicy.Probability(_rampIntensity ?? CoreSettings.Current.BrainDrainIntensity, interval)) return;
            _busy = true; generation = ++_generation; runGeneration = _runGeneration;
        }
        LibVlcAudio.IPreparedVoice? voice = null;
        try
        {
            var clips = BrainDrainAudioPolicy.Discover(BrainDrainAudioPolicy.AudioFolder, BrainDrainAudioPolicy.LegacyFolder);
            var path = clips.Length == 0 ? null : clips[Random.Shared.Next(clips.Length)];
            if (path != null)
            {
                lock (_gate)
                {
                    if (!_running || generation != _generation) return;
                    // WPF BrainDrainService.cs:309-313: the trigger counts even if audio fails.
                    App.NoteFeatureUsed(ConditioningControlPanel.Services.Companion.Brain.MemorySignalWriter.FeatureBrainDrain);
                }
                // WPF schedules decoder work and immediately notifies (BrainDrainService.cs:309-313).
                // Deliver on the UI thread so the bark mouth does not queue past Stop.
                _dispatch(() =>
                {
                    lock (_gate)
                        if (_running && runGeneration == _runGeneration)
                            try { Triggered?.Invoke(this, EventArgs.Empty); } catch { }
                });
                // WPF PlayAudio returns early on a suppressed endpoint; the trigger still fires.
                if (!CoreAudio.IsOutputSuppressed) voice = _prepare(path, () =>
                {
                    lock (_gate) if (generation == _generation) { _voice = null; _busy = false; ++_generation; }
                });
            }
            bool started = false;
            lock (_gate)
            {
                // WPF BrainDrainService.cs:377-388: decoder creation may outlive panic. Check
                // and start under the same gate as Stop, so a stopped generation stays silent.
                if (_running && generation == _generation && voice != null)
                {
                    voice.Volume = Gain();
                    if (voice.Play() && _running && generation == _generation)
                    { _voice = voice; voice = null; started = true; }
                }
                if (generation == _generation) _busy = _voice != null;
            }
            // WPF BrainDrainService.cs:405-411: only a clip that actually started enters Media Log.
            if (started) App.MediaHistory?.RecordAudio(path);
            // WPF BrainDrainService.cs:408 EngineOffAudioLog.Note("braindrain"): the bug report's recent sounds.
            if (started) ConditioningControlPanel.Services.Audio.RecentSounds.Shared.Note("braindrain", path,
                CoreEngine.IsRunning || ConditioningControlPanel.CoreSession.IsSessionRunning, false, DateTime.Now);
        }
        catch { lock (_gate) if (generation == _generation) _busy = false; }
        finally { voice?.Dispose(); }
    }
    internal void Stop()
    {
        MindWipePlayer.IVoice? voice; bool wasRunning;
        lock (_gate)
        {
            wasRunning = _running;
            _running = _busy = false; ++_generation; ++_runGeneration;
            _timer?.Dispose(); _timer = null;
            if (_settings != null) _settings.PropertyChanged -= Changed;
            if (_service != null) _service.CurrentReplaced -= Replaced;
            _settings = null; _service = null; voice = _voice; _voice = null;
        }
        voice?.Dispose();
        if (wasRunning) App.DiscordRpc?.SetIdleActivity();   // WPF LockCard/BrainDrainService.cs:270, as MindWipePlayer.cs:105
    }
}
