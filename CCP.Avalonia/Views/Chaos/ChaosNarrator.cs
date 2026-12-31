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
    private static long _busyUntilTicks, _playGen;
    private static IDisposable? _duckLease;
    private static volatile bool _cardHoldingDuck;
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
            _cardHoldingDuck = false;
            Interlocked.Exchange(ref _busyUntilTicks, 0);
            EndDuckLocked();
        }
        SafeInvoke(stop);
    }

    private static int StartLine(string? audioKey, string? text, bool scheduleEnd, Action<int>? announce)
    {
        string? audioPath = ResolveAudio(audioKey);
        int durMs = EstimateDurationMs(text, audioPath);
        long gen; Action? prevStop;
        lock (_lock)
        {
            gen = ++_playGen; prevStop = _stopAudio; _stopAudio = null;
            _endTimer?.Dispose(); _endTimer = null;
            _cardHoldingDuck = !scheduleEnd;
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
        var stop = CoreAudio.PlayStoppable(path, vol, "chaos-narrator");
        lock (_lock) { if (_playGen == gen) { _stopAudio = stop; return; } }
        SafeInvoke(stop);   // Stop or newer line won while playback was starting.
    }

    /// <summary>WPF ChaosNarrator.cs:149-164: a clip's own length plus 250 ms when one is there, else about 55 ms a
    /// character after 1.2 s; either way 2.4 s to 7 s. It times the announcer text, the bark hold and a card's advance.</summary>
    internal static Func<string, int> ClipLengthMs = Platform.BackRoomVoice.ProbeDurationMs;
    internal static int EstimateDurationMs(string? text, string? audioPath)
    {
        if (audioPath != null && ClipLengthMs(audioPath) is var ms && ms > 0)
            return Math.Clamp(ms + 250, MinDwellMs, MaxDwellMs);
        return Math.Clamp(1200 + (text?.Length ?? 0) * 55, MinDwellMs, MaxDwellMs);
    }

    // WPF ChaosNarrator.cs:125-137: duck once per speaking window; a later duck by someone else owns the restore.
    private static void BeginDuckLocked() { if (_duckLease != null || !CoreSettings.Current.AudioDuckingEnabled) return; _duckLease = CoreAudio.AcquireDuck(DuckStrength, isAlive: () => IsPlaying || _cardHoldingDuck); }
    private static void EndDuckLocked() { var lease = _duckLease; _duckLease = null; lease?.Dispose(); }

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
