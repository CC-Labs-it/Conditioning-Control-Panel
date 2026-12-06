using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Safety;
using ConditioningControlPanel.Services.Season;
using LibVLCSharp.Shared;
using NAudio.Wave;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

internal sealed class WinterSounds : IDisposable
{
    internal interface IOutput : IDisposable { void Play(); bool Failed { get; } }

    private const int QuietCloseSeconds = 3;
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(1);
    private readonly object _gate = new();
    private readonly WinterSoundsMixer _mix = new();
    private readonly Dictionary<string, WinterClip?> _clips = new();
    private readonly Func<WinterSoundsMixer, IOutput> _prepare;
    private readonly Func<string, WinterClip?> _load;
    private readonly TimeProvider _clock;
    private readonly ITimer _timer;
    private IOutput? _output;
    private bool _disposed, _opening;
    private int _generation, _baubleStep;
    private DateTimeOffset? _lastBauble, _quietSince;
    private DateTimeOffset _retryAfter = DateTimeOffset.MinValue;
    internal WinterSounds(Func<WinterSoundsMixer, IOutput>? prepare = null, Func<string, WinterClip?>? load = null,
        TimeProvider? clock = null)
    {
        _prepare = prepare ?? (mix => new VlcOutput(mix));
        _load = load ?? LoadClip;
        _clock = clock ?? TimeProvider.System;
        _timer = _clock.CreateTimer(_ => Refresh(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        SeasonCues.SnowKnocked += SnowKnocked;
        SeasonCues.BaublePopped += BaublePopped;
        SeasonCues.GiftOpened += GiftOpened;
        WinterSeason.Changed += Refresh;
        WinterSeason.Panic += Stop;
        WinterAudio.MutedChanged += MutedChanged;
    }
    // WPF WinterSounds.cs:130-138 leaves snow knocks silent, including clicks.
    private static void SnowKnocked(double amount, double x) { }
    private void BaublePopped(double x)
    {
        lock (_gate)
        {
            var settings = CoreSettings.Current;
            if (_disposed || settings.BubbleClassicPop || !Audible) return;
            var now = _clock.GetUtcNow();
            var gap = _lastBauble is { } last ? (now - last).TotalMilliseconds : double.PositiveInfinity;
            if (gap < 60) return;
            _baubleStep = gap <= 450 ? Math.Min(3, _baubleStep + 1) : Random.Shared.Next(1, 3);
            _lastBauble = now;
            var gain = Math.Pow(Master * Math.Clamp(settings.BubblesVolume / 100.0, 0, 1), 1.5);
            Cue($"bauble_pop_{_baubleStep}.wav", (float)gain, Math.Clamp(2 * x - 1, -1, 1) * 0.3, group: 1, cap: 3);
        }
    }
    private static float Master => Math.Clamp(CoreSettings.Current.MasterVolume / 100f, 0, 1);
    private static bool Audible => WinterSeason.IsOn && !WinterAudio.Muted && Master > 0 && !CoreAudio.IsOutputSuppressed;
    // WPF WinterSounds.cs:262 (MotionFx.ShowRunning): a cue still plays during a show, the device is not held.
    private static bool ShowRunning => CoreSession.IsEngineRunning || CoreSession.IsSessionRunning;
    private static float GentleGain => GentleVisuals.On ? (float)Math.Pow(10, -4 / 20.0) : 1;
    private static float Gain(double peakDb) => Master * (float)Math.Pow(10, (peakDb + 1) / 20);
    private void GiftOpened() { lock (_gate) Cue("gift_open.wav", Gain(-22), 0, group: 2, cap: 2); }
    private void MutedChanged()
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (WinterAudio.Muted) ReleaseOutput();
            else Cue("tink.wav", Gain(-32), 0, group: 2, cap: 2);
        }
    }
    private void Cue(string file, float gain, double pan, int group, int cap)
    {
        if (_disposed || !Audible || gain <= 0) return;
        if (!_clips.TryGetValue(file, out var clip))
        {
            // WPF WinterSounds.Load caches a failed load as null, so a bad file is decoded and logged once.
            try { clip = _load(file); }
            catch (Exception ex) { Log.Debug(ex, "[Winter] {File} not loaded", file); }
            _clips[file] = clip;
        }
        if (clip == null) return;
        _mix.MasterTarget = GentleGain;
        _mix.Play(clip, gain, pan, group: group, groupCap: cap);
        _quietSince = null;
        if (_output != null || _opening || _clock.GetUtcNow() < _retryAfter) return;
        _opening = true;
        _timer.Change(Tick, Tick);
        int generation = _generation;
        ThreadPool.QueueUserWorkItem(_ => Open(generation));
    }
    private void Open(int generation)
    {
        IOutput? candidate = null;
        try
        {
            lock (_gate) if (generation != _generation) return;
            candidate = _prepare(_mix);
            lock (_gate)
            {
                // Panic, mute and exit invalidate preparation before it can start playback.
                if (generation != _generation) return;
                if (!Audible) { ReleaseOutput(); return; }
            }
            // libvlc Play outside _gate: a slow start must not block a cue, mute or panic on the UI thread.
            candidate.Play();
            lock (_gate)
            {
                if (generation != _generation) return;
                _output = candidate;
                _opening = false;
                candidate = null;
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "[Winter] sound output not opened");
            // WPF WinterSounds.cs:308: a failed open waits 30 s before the next try.
            lock (_gate) if (generation == _generation) { ReleaseOutput(); _retryAfter = _clock.GetUtcNow().AddSeconds(30); }
        }
        finally { DisposeOutput(candidate); }
    }

    internal void Refresh()
    {
        lock (_gate)
        {
            if (_disposed || (_output == null && !_opening)) return;
            if (!Audible || _output?.Failed == true || (_output != null && ShowRunning)) { ReleaseOutput(); return; }
            _mix.MasterTarget = GentleGain;
            if (_opening || _mix.IsSounding) return;
            var now = _clock.GetUtcNow();
            _quietSince ??= now;
            if (now - _quietSince.Value >= TimeSpan.FromSeconds(QuietCloseSeconds)) ReleaseOutput();
        }
    }
    private void Stop() { lock (_gate) if (!_disposed) ReleaseOutput(); }
    /// <summary>The 'winter' panic surface: the season panic clears the snow layers and every live player
    /// stops through its <see cref="WinterSeason.Panic"/> subscription.</summary>
    internal static void StopAllForPanic() => WinterSeason.RaisePanic();
    // WPF WaveOutTeardown.Release: silence now, stop and free the device off this thread and outside _gate.
    private void ReleaseOutput()
    {
        if (DetachOutput() is { } output) ThreadPool.QueueUserWorkItem(_ => DisposeOutput(output));
    }
    private IOutput? DetachOutput()
    {
        _generation++;
        _mix.Silence();
        _opening = false;
        _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        var output = _output;
        _output = null;
        return output;
    }
    private static void DisposeOutput(IOutput? output)
    {
        try { output?.Dispose(); }
        catch (Exception ex) { Log.Debug(ex, "[Winter] sound output close failed"); }
    }

    // Exit: synchronous, so the player is gone before libvlc shuts down. ArmExitBackstop covers a hang.
    public void Dispose()
    {
        IOutput? output;
        lock (_gate)
        {
            if (_disposed) return;
            output = DetachOutput();
            _disposed = true;
            _timer.Dispose();
            SeasonCues.SnowKnocked -= SnowKnocked;
            SeasonCues.BaublePopped -= BaublePopped;
            SeasonCues.GiftOpened -= GiftOpened;
            WinterSeason.Changed -= Refresh;
            WinterSeason.Panic -= Stop;
            WinterAudio.MutedChanged -= MutedChanged;
        }
        DisposeOutput(output);
    }

    internal static WinterClip? LoadClip(string file)
    {
        var path = CoreModArt.AudioOverridePath("winter/" + file)
            ?? ContentLocator.Resolve(Path.Combine("Resources", "sounds", "winter", file));
        if (!File.Exists(path)) return null;
        // CoreModArt.ModAudioFile falls back to the mod's .mp3; WPF AudioFileReader decodes both.
        if (!path!.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)) return LoadWav(path);
        using var mp3 = new NLayer.MpegFile(path);
        int channels = mp3.Channels, rate = mp3.SampleRate, cap = 10 * rate * channels;
        var all = new List<float>();
        var buffer = new float[rate * channels];
        int n;
        while ((n = mp3.ReadSamples(buffer, 0, buffer.Length)) > 0)
        {
            all.AddRange(buffer.AsSpan(0, n));
            if (all.Count > cap) return null;
        }
        return all.Count == 0 ? null : WinterClip.FromInterleaved(all.ToArray(), channels, rate);
    }
    private static WinterClip? LoadWav(string path)
    {
        using var wav = new WaveFileReader(path);
        var format = wav.WaveFormat;
        var frames = wav.Length / format.BlockAlign;
        if (frames <= 0 || frames > 10L * format.SampleRate) return null;
        var samples = new float[checked((int)frames * format.Channels)];
        int read = wav.ToSampleProvider().Read(samples, 0, samples.Length);
        return read == 0 ? null : WinterClip.FromInterleaved(samples[..read], format.Channels, format.SampleRate);
    }

    // Same sequential float PCM input as QuizDroneInput. Only LibVLC opens an output device.
    private sealed class VlcOutput : MediaInput, IOutput
    {
        private readonly WinterSoundsMixer _mix;
        private readonly Media _media;
        private readonly MediaPlayer _player;
        private float[] _samples = [];
        internal VlcOutput(WinterSoundsMixer mix)
        {
            _mix = mix;
            _media = new Media(LibVlcAudio.AcquireShared(), this, ":no-video", ":demux=rawaud",
                ":rawaud-fourcc=f32l", $":rawaud-samplerate={WinterSoundsMixer.Rate}", ":rawaud-channels=2");
            try { _player = new MediaPlayer(_media); }
            catch { _media.Dispose(); base.Dispose(true); throw; }
            LibVlcAudio.PreparePreferredDevice(_player);
            // Set from libvlc's events, so Refresh never queries the native player under _gate.
            _player.EncounteredError += (_, _) => _failed = true;
            _player.EndReached += (_, _) => _failed = true;
        }
        private volatile bool _failed;
        public bool Failed => _failed;
        public void Play() { if (!_player.Play()) throw new InvalidOperationException("Winter playback refused"); }
        public override bool Open(out ulong size) { size = ulong.MaxValue; return true; }
        public override bool Seek(ulong offset) => false;
        public override void Close() { }
        public override int Read(IntPtr buffer, uint length)
        {
            int count = (int)(length / sizeof(float)) & ~1;
            if (_samples.Length < count) _samples = new float[count];
            _mix.Read(_samples, 0, count);
            Marshal.Copy(_samples, 0, buffer, count);
            return count * sizeof(float);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { _player.Stop(); }
                finally { _player.Dispose(); _media.Dispose(); }
            }
            base.Dispose(disposing);
        }
    }
}
