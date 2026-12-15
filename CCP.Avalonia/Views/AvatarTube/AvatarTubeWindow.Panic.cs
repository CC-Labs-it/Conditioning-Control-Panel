// PORTED from ConditioningControlPanel/AvatarTube/AvatarTubeWindow.Speech.cs:1837-1868 (PanicSilence),
// called from the panic registry ('tube-speech', WPF MainWindow.xaml.cs:1980-1981).

using System;

namespace ConditioningControlPanel.Avalonia.Views.AvatarTube
{
    public partial class AvatarTubeWindow
    {
        /// <summary>Stops the clip PlaySpeechAudio last started (WPF StopSpokenAudio's handle). Never null.</summary>
        private Action _stopSpoken = static () => { };

        /// <summary>Bumped synchronously on PanicSilence and OnClosed so queued off-thread speech
        /// posted to the UI dispatcher before panic or close is dropped at delivery.</summary>
        private int _speechStopGeneration;
        /// <summary>Stops the playing note clip. WPF plays it with PlayOneShot outside the spoken handle, so only panic and close cut it.</summary>
        private Action _stopNoteClip = static () => { };

        // Bumped synchronously on PanicSilence, OnClosed and new note clips so stop wins over a queued start.
        private int _noteClipGeneration;

        /// <summary>WPF Speech.cs:2023-2036 PauseSpokenAudio / ResumeSpokenAudio (DtRH world freeze): holds the line in place.</summary>
        internal void SetSpokenPaused(bool paused) => RunOnAvatar(() =>
        {
            try { Platform.LibVlcAudio.SetPaused(_stopSpoken, paused); } catch { }
        });

        /// <summary>WPF AvatarTube/AvatarTubeWindow.Speech.cs:1911 StopVoiceLineAudio: mute cuts the clip without hiding the text bubble.</summary>
        internal void StopVoiceLineAudio() => RunOnAvatar(() =>
        {
            try { _stopSpoken(); } catch { }
            _stopSpoken = static () => { };
        });

        /// <summary>
        /// WPF PanicSilence: cut the spoken line, drop the thinking/listening animations, the
        /// auto-hide and the bubble in one pass. Nothing is drained afterwards, so nothing speaks
        /// after a panic. Idempotent and safe when idle; every step runs even if one throws.
        /// </summary>
        public void PanicSilence()
        {
            CancelVideoReaction();
            System.Threading.Interlocked.Increment(ref _levelReactionVersion);
            System.Threading.Interlocked.Increment(ref _speechStopGeneration);
            System.Threading.Interlocked.Increment(ref _gameReactionGeneration);
            System.Threading.Interlocked.Increment(ref _noteClipGeneration);
            RunOnAvatar(() =>
            {
                _videoAnnouncementShowing = false;
                _gameReactionShowing = false;
                LockReactionGeneration++;
                try { StopAvatarGlow(); } catch { }
                try { StopClickBounce(); } catch { }
                // WPF Speech.cs:1881 leaves look-picker fades running; only settle pending roster paint.
                try { if (_rosterAvatarSwitchPending) CancelAvatarSwitch(finishRoster: true); } catch { }
                try { _stopSpoken(); } catch { }
                _stopSpoken = static () => { };
                try { PanicStopEmoteLine(); } catch { }   // the line's talk clips stop with its voice
                try { CancelTurn(); } catch { }   // a turn ends at once, nothing that waited for it plays
                try { PanicStopPoke(); } catch { }   // a poke clip and its laughs stop at once
                try { CutTube3dShot(); } catch { }   // a detach / attach one-shot ends on its still
                try { EndSmokeNow(); } catch { }   // the dressing smoke goes at once, she is fully back
                try { _stopNoteClip(); } catch { }
                _stopNoteClip = static () => { };
                // WPF KillAllAudio -> Subliminal.Stop (App.xaml.cs:1293): a trigger whisper plays while the
                // subliminal scheduler, and so the engine stop, is idle, so it is cut here too.
                try { Views.Overlays.SubliminalWhisperShow.StopAll(); } catch { }
                try { StopThinkingAnimation(); } catch { }
                try { _speechTimer?.Stop(); _companionGreetingDebounce?.Stop(); } catch { }
                try { ClearSpeechQueue(); } catch { }   // WPF Speech.cs:1850-1851: nothing queued speaks after
                try { CloseRandomBubbles(); _greetingTimer?.Stop(); } catch { }   // No bubble or pending greeting outlives a panic.
                try { _listeningDotsTimer?.Stop(); _listeningDotsTimer = null; } catch { }
                _isWaitingForAi = false;
                _isGiggling = false;
                _isShowingAiBubble = false;
                _isListeningBubble = false;
                _isPlayingUninterruptibleClip = false;
                try { _speechBubble.IsVisible = false; } catch { }   // WPF CollapseSpeechBubble (Speech.cs:2962)
                _lastSpeechEndTime = SpeechNow;
                _isMouseOverSpeechBubble = false;
            });
        }
    }
}
