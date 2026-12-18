using System;
using System.ComponentModel;
using System.Threading;
using Avalonia.Threading;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

// Audio only. Desktop capture, melt and Studio controls remain a separate port.
// WPF Services/LockCard/BrainDrainService.cs:138-146,280-306,417-432.
internal sealed class BrainDrainPlayer : ConditioningControlPanel.Services.Audio.IVideoQuietTarget
{
    internal static BrainDrainPlayer? Instance;
    internal event EventHandler? Triggered;
    private readonly Func<string, Action, LibVlcAudio.IPreparedVoice?> _prepare;
    private readonly TimeProvider _time;
    private readonly Func<double> _roll;
    private readonly Action<Action> _dispatch;
    private readonly object _gate = new();
    private ITimer? _timer;
    // Preview bug 5: the voice reports its end through libvlc's EndReached or EncounteredError only, and a clip
    // that never reported either held _busy, which silenced Brain Drain for the rest of the launch. The one-shot
    // player's rule (LibVlcAudio.PlayOneShot): released if it never starts within the floor, or once it runs
    // 5 s past its length (an unknown length gets the ceiling, never a cut). A clip that ends normally is untouched.
    // The clips here are whole tracks, so a known length past the ceiling is kept: capped at 20 minutes, as the
    // one-shot player caps its own, a longer track was cut there.
    internal static readonly TimeSpan SafetyFloor = TimeSpan.FromSeconds(10), SafetyCeiling = TimeSpan.FromMinutes(20);
    private ITimer? _safety;
    private MindWipePlayer.IVoice? _voice;
    private bool _busy, _running;
    // WPF BrainDrainService.Intensity: a session ramp drives the running player, never the saved preference.
    // Null = follow BrainDrainIntensity live (the Studio slider, presets).
    private double? _rampIntensity;
    private long _generation, _runGeneration;
    // ccp-bugs #1863: what this run did, for the log. The wait between clips is random, so a silent stretch reads the
    // same as a broken player unless the log says how often it checked and when a clip started.
    private int _checks, _started;
    private long _startedAt;
    private AppSettings? _settings;
    private SettingsService? _service;
    // WPF main #6819 (VideoAudioQuiet): a mandatory video holds brain drain. Pause = no new clip starts and the clip
    // that plays goes silent (this head's voice has no pause, so its remainder is not resumed); Lower = 20 percent.
    private bool _heldForVideo;
    private double _videoGain = 1;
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
            _checks = _started = 0; _startedAt = _time.GetTimestamp();
            _settings = CoreSettings.Current;
            _settings.PropertyChanged += Changed;
            _service = CoreSettings.Service;
            if (_service != null) _service.CurrentReplaced += Replaced;
            var interval = BrainDrainAudioPolicy.Interval(_settings.BrainDrainHighRefresh);
            _timer = _time.CreateTimer(_ => Tick(interval), null, interval, interval);
        }
        LogClipPool();
        App.DiscordRpc?.SetBrainDrainActivity();
    }
    // WPF BrainDrainService.cs:193-199,243: a tester log says how many clips the audio half can draw
    // from and at what rate. Counts only: no path reaches the log.
    private static void LogClipPool()
    {
        try
        {
            var primary = BrainDrainAudioPolicy.Enumerate(BrainDrainAudioPolicy.AudioFolder).Length;
            var all = BrainDrainAudioPolicy.Discover(BrainDrainAudioPolicy.AudioFolder, BrainDrainAudioPolicy.LegacyFolder).Length;
            Log.Information("BrainDrain audio started at intensity {Intensity}%, {Count} clips ({Legacy} from the legacy install folder)",
                CoreSettings.Current.BrainDrainIntensity, all, all - primary);
            if (all == 0)
                Log.Information("BrainDrain: no .mp3/.wav/.ogg files in the assets braindrain folder or the legacy install folder - the audio stays idle");
        }
        catch (Exception ex) { Log.Debug(ex, "BrainDrain: clip count failed"); }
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
    // Callers hold _gate (or read the gain for a voice they are about to start under it).
    private double Gain() => BrainDrainAudioPolicy.Volume(CoreSettings.Current.MasterVolume, CoreSettings.Current.BrainDrainVolume) * _videoGain;
    /// <summary>A mandatory video starts (WPF main #6819): hold new clips and silence the one playing, or play at 20 percent.</summary>
    public void QuietForVideo(ConditioningControlPanel.Services.Audio.VideoQuietMode mode)
    {
        if (mode == ConditioningControlPanel.Services.Audio.VideoQuietMode.None) return;
        lock (_gate)
        {
            _heldForVideo = mode == ConditioningControlPanel.Services.Audio.VideoQuietMode.Pause;
            _videoGain = ConditioningControlPanel.Services.Audio.VideoAudioQuiet.GainFor(mode);
            if (_voice != null) _voice.Volume = Gain();
        }
    }
    /// <summary>The video ended, was skipped or closed: back to the level it had, and new clips may start again. A clip
    /// stopped meanwhile (panic, engine stop) stays stopped: Stop drops the voice.</summary>
    public void RestoreAfterVideo(bool resume)
    {
        lock (_gate)
        {
            _heldForVideo = false;
            _videoGain = 1;
            if (_voice != null) _voice.Volume = Gain();
        }
    }
    internal void Tick(TimeSpan interval)
    {
        long generation, runGeneration;
        lock (_gate)
        {
            if (_running) _checks++;
            if (!_running || _busy || _heldForVideo || _roll() >= BrainDrainAudioPolicy.Probability(_rampIntensity ?? CoreSettings.Current.BrainDrainIntensity, interval)) return;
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
                if (CoreAudio.IsOutputSuppressed) Log.Information("BrainDrain: audio output suppressed, clip skipped");
                else
                {
                    voice = _prepare(path, () =>
                    {
                        lock (_gate) if (generation == _generation) { _voice = null; _busy = false; ++_generation; DisarmSafety(); }
                    });
                    // WPF BrainDrainService.cs:368: a clip the player cannot open is named in the log.
                    if (voice == null) Log.Warning("BrainDrain: could not open clip {File}", System.IO.Path.GetFileName(path));
                }
            }
            bool started = false;
            lock (_gate)
            {
                // WPF BrainDrainService.cs:377-388: decoder creation may outlive panic. Check
                // and start under the same gate as Stop, so a stopped generation stays silent.
                if (_running && generation == _generation && voice != null && !_heldForVideo)
                {
                    voice.Volume = Gain();
                    voice.Started = length => RearmSafety(generation, length);
                    if (!voice.Play()) Log.Warning("BrainDrain: clip {File} did not start", System.IO.Path.GetFileName(path));
                    else if (_running && generation == _generation)
                    { _voice = voice; voice = null; started = true; _started++; ArmSafety(generation, System.IO.Path.GetFileName(path)); }
                }
                if (generation == _generation) _busy = _voice != null;
            }
            if (started) Log.Information("BrainDrain: clip started at intensity {Intensity:F0}%", RampIntensity ?? CoreSettings.Current.BrainDrainIntensity);
            // WPF BrainDrainService.cs:405-411: only a clip that actually started enters Media Log.
            if (started) App.MediaHistory?.RecordAudio(path);
            // WPF BrainDrainService.cs:408 EngineOffAudioLog.Note("braindrain"): the bug report's recent sounds.
            if (started) ConditioningControlPanel.Services.Audio.RecentSounds.Shared.Note("braindrain", path,
                CoreEngine.IsRunning || ConditioningControlPanel.CoreSession.IsSessionRunning, false, DateTime.Now);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "BrainDrain: failed to play a clip");   // WPF BrainDrainService.cs:317
            lock (_gate) if (generation == _generation) _busy = false;
        }
        finally { voice?.Dispose(); }
    }
    // Callers hold _gate.
    private void ArmSafety(long generation, string file)
    {
        DisarmSafety();
        _safety = _time.CreateTimer(_ => ReleaseStuckClip(generation, file), null, SafetyFloor, Timeout.InfiniteTimeSpan);
    }
    private void DisarmSafety() { _safety?.Dispose(); _safety = null; }
    private void RearmSafety(long generation, long lengthMs)
    {
        lock (_gate)
        {
            if (generation != _generation || _voice == null || _safety == null) return;
            var due = lengthMs > 0
                ? TimeSpan.FromMilliseconds(Math.Clamp(lengthMs + 5_000, SafetyFloor.TotalMilliseconds, TimeSpan.FromDays(1).TotalMilliseconds))
                : SafetyCeiling;
            _safety.Change(due, Timeout.InfiniteTimeSpan);
        }
    }
    private void ReleaseStuckClip(long generation, string file)
    {
        MindWipePlayer.IVoice? stuck;
        lock (_gate)
        {
            if (generation != _generation || _voice == null) return;
            stuck = _voice; _voice = null; _busy = false; ++_generation; DisarmSafety();
        }
        Log.Warning("BrainDrain: clip {File} never reported its end; released so the next clip can play", file);
        stuck.Dispose();
    }
    internal void Stop()
    {
        MindWipePlayer.IVoice? voice; bool wasRunning; int checks, started; TimeSpan ran;
        lock (_gate)
        {
            wasRunning = _running;
            checks = _checks; started = _started; ran = _time.GetElapsedTime(_startedAt);
            _running = _busy = false; ++_generation; ++_runGeneration;
            _timer?.Dispose(); _timer = null;
            DisarmSafety();
            if (_settings != null) _settings.PropertyChanged -= Changed;
            if (_service != null) _service.CurrentReplaced -= Replaced;
            _settings = null; _service = null; voice = _voice; _voice = null;
        }
        voice?.Dispose();
        if (wasRunning) Log.Information("BrainDrain audio stopped after {Minutes:F1} min: {Checks} checks, {Started} clips started", ran.TotalMinutes, checks, started);
        if (wasRunning) App.DiscordRpc?.SetIdleActivity();   // WPF LockCard/BrainDrainService.cs:270, as MindWipePlayer.cs:105
    }
}
