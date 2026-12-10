using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Safety;
using ConditioningControlPanel.Services.Season;
using NAudio.Wave;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// The winter sounds on this head, WPF <c>Services/Season/WinterSounds.cs</c> (7.4.5). Only the player's hand makes a
/// sound: a Baubles bubble popped, the day's present opened, and one quiet tink when the mute is switched off; snow
/// knocks stay silent.
///
/// <para>THE STUTTER (WPF 71ca8e97bb, owner 2026-12-02, speaker recording of a gift claim): WPF's own small output
/// device replayed its buffer ring and was heard as t-t-t-t, so every cue there now plays through the app's one-shot
/// player with a sample gain, giving up pan and pitch. This head does the same through <see cref="CoreAudio.PlayStoppable"/>
/// (LibVLC's one-shot path, the one the pops use): no device of its own is opened, held or closed here any more.</para>
/// </summary>
internal sealed class WinterSounds : IDisposable
{
    private const string Tag = "winter";
    private const double GentleDb = -4.0;
    private readonly object _gate = new();
    private readonly Dictionary<string, WinterClip?> _clips = new();
    private readonly Func<string, WinterClip?> _load;
    private readonly Func<string, string?> _resolve;
    private readonly TimeProvider _clock;
    private readonly List<Shot> _live = new();
    private bool _disposed;
    private int _baubleStep;
    private DateTimeOffset? _lastBauble;
    // WPF _panicUntil (WinterSounds.cs:68, :373): a panic holds the shots stopped for a minute; every Refresh inside
    // it stops them again, and any winter cue or a mute flip ends the hold.
    private DateTimeOffset _panicUntil = DateTimeOffset.MinValue;
    internal static readonly TimeSpan PanicHold = TimeSpan.FromMinutes(1);
    /// <summary>True while a panic hold runs (tests; WPF keeps the same state in <c>_panicUntil</c>).</summary>
    internal bool PanicHeld { get { lock (_gate) return _clock.GetUtcNow() < _panicUntil; } }

    private sealed class Shot { public Action Stop = static () => { }; public volatile bool Done; }

    private static int _liveCount;

    /// <summary>WPF <c>WinterSounds.PlaysBaublePops</c> (true once Start ran, so from app start): the winter sounds own
    /// the Baubles pop, so the bubble pop plays none of its own for that skin (BubbleService.cs:2278). Here: a
    /// WinterSounds is live (App start-up makes one).</summary>
    internal static bool PlaysBaublePops => Volatile.Read(ref _liveCount) > 0;

    internal WinterSounds(Func<string, WinterClip?>? load = null, TimeProvider? clock = null, Func<string, string?>? resolve = null)
    {
        _load = load ?? LoadClip;
        _resolve = resolve ?? ResolvePath;
        _clock = clock ?? TimeProvider.System;
        Interlocked.Increment(ref _liveCount);
        SeasonCues.SnowKnocked += SnowKnocked;
        SeasonCues.BaublePopped += BaublePopped;
        SeasonCues.GiftOpened += GiftOpened;
        WinterSeason.Changed += Refresh;
        WinterSeason.Panic += Stop;
        WinterAudio.MutedChanged += MutedChanged;
    }

    // WPF WinterSounds.cs:135-160 leaves snow knocks silent, including clicks.
    private static void SnowKnocked(double amount, double x) { }
    // WPF OnBaublePopped (:162-172). Nothing raises the cue on WPF 7.4.5 (BubbleLayer.Skins.Baubles.cs:130
    // SkinPainter.BaublePopped has no caller) nor on this head, and the bubble pop skips Baubles while this class is
    // live (PlaysBaublePops), so a Baubles pop is silent on both heads; the listener stays as WPF keeps it.
    private void BaublePopped(double x)
    {
        lock (_gate)
        {
            var settings = CoreSettings.Current;
            if (_disposed || settings.BubbleClassicPop) return;
            var now = _clock.GetUtcNow();
            var gap = _lastBauble is { } last ? (now - last).TotalMilliseconds : double.PositiveInfinity;
            if (gap < 60) return;
            _baubleStep = gap <= 450 ? Math.Min(3, _baubleStep + 1) : Random.Shared.Next(1, 3);
            _lastBauble = now;
            // WPF BaubleLevel: (master x bubbles)^1.5, the level a plain bubble pop plays at; the master is in it.
            var gain = Math.Pow(Master * Math.Clamp(settings.BubblesVolume / 100.0, 0, 1), 1.5);
            Cue($"bauble_pop_{_baubleStep}.wav", (float)gain);
        }
    }
    private static float Master => Math.Clamp(CoreSettings.Current.MasterVolume / 100f, 0, 1);
    private static bool Audible => WinterSeason.IsOn && !WinterAudio.Muted && Master > 0 && !CoreAudio.IsOutputSuppressed;
    private static float GentleGain => GentleVisuals.On ? (float)Math.Pow(10, GentleDb / 20) : 1;
    // WPF WinterSounds.Gain(peakDb) = 10^((peak - FilePeakDb) / 20), then times the master (Cue, masterInGain false).
    private static float Gain(double peakDb) => Master * (float)Math.Pow(10, (peakDb + 1) / 20);
    private void GiftOpened() { lock (_gate) Cue("gift_open.wav", Gain(-22)); }
    private void MutedChanged()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _panicUntil = DateTimeOffset.MinValue;   // WPF OnMutedChanged: the player touched the sound switch, a panic hold ends
            RefreshLocked();
            if (!WinterAudio.Muted) Cue("tink.wav", Gain(-32));
        }
    }

    /// <summary>WPF WinterSounds.Cue + PlayShot (:195-232): the clip is decoded once (a failed load is cached as null
    /// and logged once), then the file plays through the app's one-shot player with a sample gain.</summary>
    private void Cue(string file, float gain)
    {
        if (_disposed) return;
        _panicUntil = DateTimeOffset.MinValue;   // WPF Cue: any winter interaction ends a panic hold
        RefreshLocked();
        if (!Audible || gain <= 0) return;
        if (!_clips.TryGetValue(file, out var clip))
        {
            try { clip = _load(file); }
            catch (Exception ex) { Log.Debug(ex, "[Winter] {File} not loaded", file); }
            _clips[file] = clip;
        }
        if (clip == null) return;
        var path = _resolve(file);
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
        var shot = new Shot();
        shot.Stop = CoreAudio.PlayStoppable(path, Math.Clamp(gain * GentleGain, 0f, 1f), Tag, null, () => shot.Done = true);
        _live.RemoveAll(s => s.Done);
        if (!shot.Done) _live.Add(shot);
    }

    /// <summary>WPF Reevaluate (:240-262): a closed gate (season off, mute, master 0, endpoint down) or a panic hold
    /// still running stops whatever rings.</summary>
    internal void Refresh()
    {
        lock (_gate) if (!_disposed) RefreshLocked();
    }
    private void RefreshLocked()
    {
        if (!Audible || _clock.GetUtcNow() < _panicUntil) StopShots();
    }
    /// <summary>WPF Panic (:366-377): silent now, and held so for a minute or until the player touches a winter thing.</summary>
    private void Stop()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _panicUntil = _clock.GetUtcNow() + PanicHold;
            StopShots();
        }
    }
    /// <summary>The 'winter' panic surface: the season panic clears the snow layers and every live cue
    /// stops through its <see cref="WinterSeason.Panic"/> subscription.</summary>
    internal static void StopAllForPanic() => WinterSeason.RaisePanic();
    // WPF StopShots. The one-shot stop is queued off the caller's thread (LibVlcAudio.PlayOneShot), so a hung
    // libvlc Stop never holds the UI thread or _gate.
    private void StopShots()
    {
        var live = _live.ToArray();
        _live.Clear();
        foreach (var s in live)
            try { s.Stop(); } catch (Exception ex) { Log.Debug(ex, "[Winter] sound stop failed"); }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            StopShots();
            _disposed = true;
            Interlocked.Decrement(ref _liveCount);
            SeasonCues.SnowKnocked -= SnowKnocked;
            SeasonCues.BaublePopped -= BaublePopped;
            SeasonCues.GiftOpened -= GiftOpened;
            WinterSeason.Changed -= Refresh;
            WinterSeason.Panic -= Stop;
            WinterAudio.MutedChanged -= MutedChanged;
        }
    }

    // WPF ModResourceResolver.ResolveAudioPath("winter/" + file): a mod's own file first, then the shipped one.
    internal static string? ResolvePath(string file) =>
        CoreModArt.AudioOverridePath("winter/" + file)
            ?? ContentLocator.Resolve(Path.Combine("Resources", "sounds", "winter", file));

    internal static WinterClip? LoadClip(string file)
    {
        var path = ResolvePath(file);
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
}
