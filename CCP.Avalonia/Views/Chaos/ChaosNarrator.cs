// PORTED from ConditioningControlPanel/Services/Chaos/ChaosNarrator.cs:25-194 (origin/main).
using System;
using System.IO;
using System.Threading;
using ConditioningControlPanel.Services.Chaos;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Chaos;

/// <summary>WPF ChaosNarrator: Madam voice playback with audio ducking and bark hold.</summary>
internal static class ChaosNarrator
{
    internal const int DuckStrength = 72, MinDwellMs = 2400, MaxDwellMs = 7000;   // WPF ChaosNarrator.cs:27-29
    internal static TimeProvider Clock { get; set; } = TimeProvider.System;
    private static readonly object _lock = new();
    private static long _busyUntilTicks, _playGen, _duckGen = -1;
    private static ITimer? _endTimer;
    private static Action? _stopAudio;

    /// <summary>WPF ChaosNarrator.cs:37-44: true while the speaking window is active.</summary>
    public static bool IsPlaying
    {
        get { var until = Interlocked.Read(ref _busyUntilTicks); return until > 0 && Clock.GetUtcNow().UtcTicks < until; }
    }

    /// <summary>WPF ChaosNarrator.cs:47-79: speak cue with announcer text, ducking, and auto-unduck.</summary>
    public static void Speak(ChaosNarrativeCue cue, bool interrupt)
    {
        if (cue == null) return;
        try { StartLine(cue.AudioKey, cue.Text, scheduleEnd: true, dur => ChaosAnnouncerOverlay.AnnounceNarrator(cue.Text, (int)cue.Band, interrupt, dur)); }
        catch (Exception ex) { Log.Warning("ChaosNarrator.Speak failed: {E}", ex.Message); }
    }

    /// <summary>WPF ChaosNarrator.cs:88-100: play conversation-card line and hold ducking until EndCard.</summary>
    public static int PlayCardLine(string? audioKey, string text)
    {
        try { return StartLine(audioKey, text, scheduleEnd: false, announce: null); }
        catch (Exception ex) { Log.Warning("ChaosNarrator.PlayCardLine failed: {E}", ex.Message); return MinDwellMs; }
    }

    public static void EndCard() => Reset();
    /// <summary>WPF ChaosNarrator.cs:106-115: cut audio, release duck, and clear speaking hold.</summary>
    public static void Reset()
    {
        Action? stop;
        lock (_lock)
        {
            _playGen++; stop = _stopAudio; _stopAudio = null;
            _endTimer?.Dispose(); _endTimer = null;
            Interlocked.Exchange(ref _busyUntilTicks, 0);
            EndDuckLocked();
        }
        SafeInvoke(stop);
    }

    private static int StartLine(string? audioKey, string? text, bool scheduleEnd, Action<int>? announce)
    {
        string? audioPath = ResolveAudio(audioKey);
        int durMs = Math.Clamp(1200 + (text?.Length ?? 0) * 55, MinDwellMs, MaxDwellMs);
        long gen; Action? prevStop;
        lock (_lock)
        {
            gen = ++_playGen; prevStop = _stopAudio; _stopAudio = null;
            _endTimer?.Dispose(); _endTimer = null;
            Interlocked.Exchange(ref _busyUntilTicks, Clock.GetUtcNow().UtcTicks + TimeSpan.FromMilliseconds(durMs + 200).Ticks);
            BeginDuckLocked();
            if (scheduleEnd) _endTimer = Clock.CreateTimer(_ => OnEnd(gen), null, TimeSpan.FromMilliseconds(durMs + 220), Timeout.InfiniteTimeSpan);
        }
        SafeInvoke(prevStop);
        if (Volatile.Read(ref _playGen) != gen) return durMs;
        announce?.Invoke(durMs);
        if (audioPath != null) PlayClip(audioPath, gen, scheduleEnd);
        return durMs;
    }

    private static void OnEnd(long gen)
    {
        lock (_lock) { if (_playGen != gen) return; _endTimer?.Dispose(); _endTimer = null; if (!IsPlaying) EndDuckLocked(); }
    }

    private static void PlayClip(string path, long gen, bool scheduleEnd)
    {
        float vol = Math.Clamp((CoreSettings.Current?.MasterVolume ?? 100) / 100f, 0f, 1f);
        var stop = CoreAudio.PlayStoppable(path, vol, "chaos-narrator", d => OnClipStarted(gen, d, scheduleEnd));
        lock (_lock) { if (_playGen == gen) { _stopAudio = stop; return; } }
        SafeInvoke(stop);   // Stop or newer line won while playback was starting.
    }

    private static void OnClipStarted(long gen, TimeSpan duration, bool scheduleEnd)
    {
        if (duration <= TimeSpan.Zero) return;
        int durMs = Math.Clamp((int)duration.TotalMilliseconds + 250, MinDwellMs, MaxDwellMs);
        lock (_lock)
        {
            if (_playGen != gen) return;
            Interlocked.Exchange(ref _busyUntilTicks, Clock.GetUtcNow().UtcTicks + TimeSpan.FromMilliseconds(durMs + 200).Ticks);
            if (scheduleEnd) { _endTimer?.Dispose(); _endTimer = Clock.CreateTimer(_ => OnEnd(gen), null, TimeSpan.FromMilliseconds(durMs + 220), Timeout.InfiniteTimeSpan); }
        }
    }

    // WPF ChaosNarrator.cs:125-137: duck once per speaking window; a later duck by someone else owns the restore.
    private static void BeginDuckLocked() { if (_duckGen >= 0) return; CoreAudio.Duck(DuckStrength); _duckGen = CoreAudio.DuckGeneration; }
    private static void EndDuckLocked() { if (_duckGen < 0) return; long gen = _duckGen; _duckGen = -1; CoreAudio.Unduck(gen); }

    /// <summary>WPF ChaosNarrator.cs:167-179: user assets then bundled, narrator/{key}.(mp3|wav).</summary>
    internal static string? ResolveAudio(string? key)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Contains("..") || Path.IsPathRooted(key)) return null;
        foreach (var root in ChaosArt.Roots())
            foreach (var ext in new[] { ".mp3", ".wav" })
                if (Path.Combine(root, "narrator", key + ext) is var p && File.Exists(p)) return p;
        return null;
    }
    private static void SafeInvoke(Action? a) { try { a?.Invoke(); } catch { } }
}
