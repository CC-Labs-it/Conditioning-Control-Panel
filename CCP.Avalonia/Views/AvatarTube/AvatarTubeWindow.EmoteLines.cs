using System;
using System.IO;
using Avalonia.Platform;
using Avalonia.Threading;
using ConditioningControlPanel.Services.Companion;
using ConditioningControlPanel.Services.Companion.Rain;
using Newtonsoft.Json.Linq;

namespace ConditioningControlPanel.Avalonia.Views.AvatarTube;

/// <summary>
/// Talking and emotion clips on the V2 set (WPF AvatarTubeWindow.CirceEmotes.cs CircePlayEmote,
/// CirceSilentEmote, StartTalkSequence, StartReactionOnly). Core <see cref="EmoteMap"/> makes every
/// choice: talk clips sized to the line, the reaction from the line id or mood, an expressive clip for
/// a giggle or a held silent line. This partial only runs the plan's timers on the two cross-fading
/// layers <see cref="PlayRainClip"/> already drives. While a line talks, a finished clip waits for the
/// next step instead of rotating to idle; the reaction plays once and its end hands back to the idle
/// rotation. V1 never reaches here (<see cref="_emoteLinesOn"/>), so a closed gate changes nothing.
/// </summary>
public partial class AvatarTubeWindow
{
    private EmoteMap? _emotes;
    private bool _emoteLinesOn, _emoteTalking;
    private int _emoteLineVersion;
    private IDisposable? _emoteLineTimer;

    /// <summary>Timer seam, like <see cref="RainHoldScheduler"/>: tests step a line without sleeping.</summary>
    internal Func<Action, TimeSpan, IDisposable> EmoteLineScheduler = static (action, delay) => DispatcherTimer.RunOnce(action, delay);
    internal EmoteMap? Emotes => _emotes;
    internal bool EmoteTalking => _emoteTalking;
    internal EmoteLinePlan? LastEmotePlan { get; private set; }

    private EmoteMap LoadEmoteMap(JObject map)
    {
        JObject? timing = null;
        try { using var stream = OpenRainFile("clip_timing.json"); using var reader = new StreamReader(stream); timing = JObject.Parse(reader.ReadToEnd()); }
        catch (Exception ex) { Serilog.Log.Debug("Avatar tube: no clip timing for this set ({Error})", ex.Message); }
        return EmoteMap.Parse(map, timing, RainClipExists);
    }

    // WPF CirceClipExists: a clip counts only when the folder (or the baked pack) ships it.
    private bool RainClipExists(string clip)
    {
        if (_rainFolder == null || !RainPackReader.IsValidClip(clip)) return false;
        if (_rainPack != null) return _rainPack.Clips.ContainsKey(clip);
        if (Path.IsPathRooted(_rainFolder))
            return File.Exists(Path.Combine(_rainFolder, clip + ".webp")) || File.Exists(Path.Combine(_rainFolder, clip + ".gif"));
        return AssetLoader.Exists(new Uri($"avares://CCP.Avalonia/Resources/{_rainFolder}/{clip}.webp"))
            || AssetLoader.Exists(new Uri($"avares://CCP.Avalonia/Resources/{_rainFolder}/{clip}.gif"));
    }

    /// <summary>WPF PlayEmotionForLine in emote mode: one spoken (or held silent) line on the V2 set.</summary>
    internal void PlayEmoteLine(string? lineId, string? audioPath, string? text, string? mood, bool heldIdle)
    {
        if (!_emoteLinesOn || _emotes == null || _rainMap == null || _avatarSetsClosed || !IsVisible) return;
        double seconds = heldIdle || audioPath == null ? 0 : PortraitAudioDuration(audioPath);
        int hold = _rainClip == null ? 0 : (int)Math.Clamp(_emotes.MinClipMs - (RainClock() - _rainClipStarted), 0, _emotes.MinClipMs);
        StartEmoteLine(_emotes.PlanSpokenLine(lineId, mood, text, audioPath != null, seconds, heldIdle, _rainClip, hold, _random));
    }

    private void StartEmoteLine(EmoteLinePlan plan)
    {
        StopEmoteLine();
        // A click's held swap would land mid-line: the line owns the layers now.
        ++_rainHoldVersion; _rainHold?.Dispose(); _rainHold = null; _rainPending = null;
        LastEmotePlan = plan;
        int version = _emoteLineVersion;
        long started = 0;
        void Step(int i)
        {
            _emoteLineTimer = null;
            if (version != _emoteLineVersion || _rainMap == null || _avatarSetsClosed || !IsVisible) return;
            var step = plan.Steps[i];
            if (step.IsReaction) _emoteTalking = false;
            _ = PlayRainClip(step.Clip);
            if (i + 1 < plan.Steps.Count)
                _emoteLineTimer = EmoteLineScheduler(() => Step(i + 1),
                    TimeSpan.FromMilliseconds(Math.Max(1, plan.Steps[i + 1].AtMs - (RainClock() - started))));
        }
        void Begin()
        {
            _emoteLineTimer = null;
            if (version != _emoteLineVersion) return;
            started = RainClock();
            _emoteTalking = plan.Talks;
            Step(0);
        }
        if (plan.StartDelayMs > 0) _emoteLineTimer = EmoteLineScheduler(Begin, TimeSpan.FromMilliseconds(plan.StartDelayMs));
        else Begin();
    }

    /// <summary>WPF StopTalkSequence: drop the line's pending steps; the clip on screen finishes and idle resumes.</summary>
    private void StopEmoteLine()
    {
        ++_emoteLineVersion;
        _emoteLineTimer?.Dispose(); _emoteLineTimer = null;
        _emoteTalking = false;
    }
}
