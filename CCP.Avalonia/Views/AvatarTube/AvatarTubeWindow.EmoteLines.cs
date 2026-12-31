// WPF ConditioningControlPanel/AvatarTube/AvatarTubeWindow.CirceEmotes.cs:626-860 (the spoken-line
// sequence) and AvatarTubeWindow.Avatar.cs:1222-1230 (PlayEmotionForLine). The numbers and choices live
// in Core (EmoteLinePlan); this partial only times them and hands each clip to PlayRainClip.
using System;
using System.Collections.Generic;
using Avalonia.Threading;
using ConditioningControlPanel.Services.Companion;

namespace ConditioningControlPanel.Avalonia.Views.AvatarTube;

public partial class AvatarTubeWindow
{
    private EmoteMap? _emoteMap;
    private bool _talkSeqActive;
    private readonly Queue<EmoteStep> _talkSchedule = new();
    private long _talkSeqStart;
    private IDisposable? _talkTimer, _talkStartTimer;
    private int _emoteLineVersion;
    // WPF _circeNextAudioLeadInMs: 0 for a talking line (voice first), hold + 250 ms for a giggle or a held line.
    private int _emoteAudioLeadInMs;

    /// <summary>Timer seam for the line sequence, like RainHoldScheduler: tests fire steps by hand.</summary>
    internal Func<Action, TimeSpan, IDisposable> EmoteLineScheduler = static (action, delay) => DispatcherTimer.RunOnce(action, delay);
    internal EmoteMap? EmoteMapForTests => _emoteMap;
    internal bool TalkSequenceActive => _talkSeqActive;
    internal bool EmoteLinePending => _talkStartTimer != null;

    /// <summary>WPF EmoteAudioLeadInSeconds (CirceEmotes.cs:547-548): read by ShowSpeech for a non-AI line.</summary>
    internal double EmoteAudioLeadInSeconds(double fallbackSec) => _emoteMap != null && _rainMap != null ? _emoteAudioLeadInMs / 1000.0 : fallbackSec;

    /// <summary>
    /// WPF PlayEmotionForLine (Avatar.cs:1222-1242): an animated emote set takes the line (talk clips,
    /// then a reaction; one clip for a giggle or a held silent line), else the portrait poses.
    /// </summary>
    private void PlayEmotionForLine(string? emotionLineId, string? audioPath, string? text, string? mood, bool silent)
    {
        if (_emoteMap is { } map && _rainMap != null)
        {
            double audioSec = !silent && !string.IsNullOrEmpty(audioPath) ? PortraitAudioDuration(audioPath) : 0;
            int hold = EmoteLinePlan.RemainingHoldMs(map, _rainClip, RainClock() - _rainClipStarted);
            _lineHeldSilent = silent;   // a line held silent (the show is on) brings no clip sound either
            StartEmoteDecision(EmoteLinePlan.PlanLine(map, emotionLineId, audioPath, text, mood, silent, audioSec, _rainClip, hold, _random));
            return;
        }
        PlayPortraitLine(emotionLineId, audioPath, text ?? string.Empty, mood, silent);
    }

    /// <summary>
    /// WPF StartTalkSequence / StartReactionOnly / DeferStart (CirceEmotes.cs:669-783): after the start
    /// delay, play the first clip; a talking line then walks its schedule on the talk timer, the last
    /// step being the reaction, after which the clip's own end returns the tube to idle.
    /// </summary>
    private void StartEmoteDecision(EmoteLineDecision decision)
    {
        StopTalkSequence();
        _emoteAudioLeadInMs = decision.AudioLeadInMs;
        int version = _emoteLineVersion;
        void Begin()
        {
            if (version != _emoteLineVersion) return;
            _talkStartTimer = null;
            if (_rainMap == null || _avatarSetsClosed || !IsVisible) return;
            if (decision.ReactionOnly)
            {
                _talkSeqActive = false;   // plays once, then its completion returns to idle
                _ = PlayRainClip(decision.FirstClip);
                return;
            }
            _talkSeqActive = true;
            _talkSchedule.Clear();
            foreach (var step in decision.Schedule) _talkSchedule.Enqueue(step);
            _talkSeqStart = RainClock();
            _ = PlayRainClip(decision.FirstClip);   // t0: the first talk clip
            ArmTalkTimer(version);
        }
        if (decision.StartDelayMs > 0) _talkStartTimer = EmoteLineScheduler(Begin, TimeSpan.FromMilliseconds(decision.StartDelayMs));
        else Begin();
    }

    // WPF ArmTalkTimer (CirceEmotes.cs:828-837): the next step, measured from the sequence start.
    private void ArmTalkTimer(int version)
    {
        if (_talkSchedule.Count == 0) return;
        long wait = Math.Max(1, _talkSchedule.Peek().AtMs - (RainClock() - _talkSeqStart));
        _talkTimer?.Dispose();
        _talkTimer = EmoteLineScheduler(() => TalkStep(version), TimeSpan.FromMilliseconds(wait));
    }

    // WPF CreateTalkTimer tick (CirceEmotes.cs:808-825).
    private void TalkStep(int version)
    {
        if (version != _emoteLineVersion) return;
        _talkTimer = null;
        if (_rainMap == null || !_talkSeqActive || _talkSchedule.Count == 0) { _talkSeqActive = false; return; }
        var step = _talkSchedule.Dequeue();
        if (step.IsReaction) _talkSeqActive = false;   // the reaction plays once, its end returns to idle
        _ = PlayRainClip(step.Clip);
        if (_talkSeqActive) ArmTalkTimer(version);
    }

    // WPF StopTalkSequence (CirceEmotes.cs:839-846). Bumping the version also drops a deferred start.
    private void StopTalkSequence()
    {
        ++_emoteLineVersion;
        _talkTimer?.Dispose(); _talkTimer = null;
        _talkStartTimer?.Dispose(); _talkStartTimer = null;
        _talkSeqActive = false;
        _talkSchedule.Clear();
    }

    /// <summary>
    /// Panic: the spoken line's clips stop with its voice. WPF PanicSilence (Speech.cs:1907-1934) cuts
    /// only the audio and lets the mouth run out its schedule; this head also drops the schedule and
    /// returns a talking tube to idle at once, so nothing the line planned plays after the panic.
    /// </summary>
    private void PanicStopEmoteLine()
    {
        bool talking = _talkSeqActive || _talkStartTimer != null
            || (_emoteMap != null && _rainClip != null && _emoteMap.TalkPool.Contains(_rainClip));
        StopTalkSequence();
        _emoteAudioLeadInMs = 0;
        if (talking && _rainMap != null && !_avatarSetsClosed && IsVisible) _ = PlayRainClip(PickRainIdle());
    }
}
