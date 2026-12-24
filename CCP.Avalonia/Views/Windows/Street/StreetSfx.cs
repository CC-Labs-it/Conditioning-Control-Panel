using System;
using System.Collections.Generic;
using System.IO;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows.Street;

/// <summary>
/// The tutorials' sounds. Every one is a cue CCP already ships. The notes are the launcher's wooden scale, so each
/// finished sign adds the next note of the same tune. They follow the launcher sound switch and the master volume.
/// </summary>
internal static class StreetSfx
{
    // The app plays ten one-shots at most; the street leaves room for the others.
    private const int MaxVoices = 6;
    private static readonly List<Action> Live = new();
    private static int _pop, _round;
    private static long _quietUntil;

    /// <summary>Which cue asked to play last (tests).</summary>
    internal static event Action<string>? Asked;

    internal static void Click() => Play("chaos/ui_click.mp3", .2);
    internal static void Cards(double level = .14) => Play("chaos/cards_in.mp3", level);
    internal static void Charge(int step) => Play($"faucet_charge_{Math.Clamp(step, 1, 6)}.wav", .27);
    internal static void Star() => Play("faucet_tick.wav", .2);
    internal static void Finish(bool first) => Play("chaos/reveal_chime.mp3", first ? .15 : .07);
    internal static void Gate() => Play("chaos/pb_fanfare.mp3", .22);
    internal static void Dress() => Play("chaos/ui_equip.mp3", .27);
    internal static void Street() => Play("lvup.mp3", .27);
    internal static void Last() => Play("chaos/streak_milestone.mp3", .18);
    internal static void Pop() => Play($"bubbles/{new[] { "Pop", "Pop2", "Pop3" }[_pop++ % 3]}.mp3", .4);

    /// <summary>The note a sign sings: the same phrase in every chapter, one step higher each time.</summary>
    internal static int Rung(int slot) => 5 + slot % 6 + slot / 6;

    internal static void Note(int rung, double level = .3, double delayMs = 0)
    {
        var file = $"launcher/wood_{Math.Clamp(rung, 0, 17):00}.wav";
        if (delayMs <= 0) { Play(file, level); return; }
        int round = _round;
        DispatcherTimer.RunOnce(() => { if (round == _round) Play(file, level); }, TimeSpan.FromMilliseconds(delayMs));
    }

    /// <summary>Panic: the map goes away, and a scene that still plays on the panel does so without a sound.</summary>
    internal static void Panic()
    {
        _quietUntil = Environment.TickCount64 + 3000;
        StopAll();
        StreetMap.CloseForPanic();
    }

    /// <summary>Panic, and closing the window: nothing keeps ringing, and no note that was still to come.</summary>
    internal static void StopAll()
    {
        _round++;
        Action[] live;
        lock (Live) { live = Live.ToArray(); Live.Clear(); }
        foreach (var stop in live)
        {
            try { stop(); } catch (Exception ex) { Log.Debug(ex, "Tutorial sound did not stop"); }
        }
    }

    private static void Play(string file, double level)
    {
        if (Environment.TickCount64 < _quietUntil) return;
        Asked?.Invoke(file);
        try
        {
            var s = CoreSettings.Current;
            if (!s.LauncherSoundEnabled || s.MasterVolume <= 0 || CoreAudio.IsOutputSuppressed) return;
            lock (Live) if (Live.Count >= MaxVoices) return;
            var path = SoundPath.Resolve(file);
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            Action? stop = null;
            bool finished = false;
            stop = CoreAudio.PlayStoppable(path, (float)Math.Clamp(s.MasterVolume / 100d * level, 0, 1), "tutorial",
                onFinished: () => { lock (Live) { finished = true; if (stop != null) Live.Remove(stop); } });
            lock (Live) if (!finished) Live.Add(stop);
        }
        catch (Exception ex) { Log.Debug(ex, "Tutorial sound {File} failed", file); }
    }
}
