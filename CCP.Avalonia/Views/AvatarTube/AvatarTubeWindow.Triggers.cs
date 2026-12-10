// PORTED from ConditioningControlPanel/AvatarTube/AvatarTubeWindow.Speech.cs (WPF 7.2): Trigger mode -
// StartTriggerTimer :1630, StopTriggerTimer :1656, RestartTriggerTimer :1666, OnTriggerTick :2086,
// ShowTriggerBubble :2110 and ShowTriggerBubbleImmediate :2147. Lead-in and slow typing follow
// Speech.cs:2173-2247,2938-3042. Stop also cancels the 2 s first tick.

using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Safety;
using Avalonia.Threading;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.AvatarTube
{
    public partial class AvatarTubeWindow
    {
        private bool _triggersAttached;
        private AppSettings? _triggerSettings;
        private SettingsService? _triggerService;

        // Observe settings so Workshop, quick menu and restored profiles use the same running loop.
        private void AttachTriggerSettings()
        {
            _triggersAttached = true;
            _triggerService = CoreSettings.Service;
            if (_triggerService != null) _triggerService.CurrentReplaced += OnTriggerSettingsReplaced;
            OnTriggerSettingsReplaced();
        }

        private void OnTriggerSettingsReplaced() => RunOnAvatar(() =>
        {
            if (!_triggersAttached) return;
            if (_triggerSettings != null) _triggerSettings.PropertyChanged -= OnTriggerSettingChanged;
            _triggerSettings = CoreSettings.Current;
            _triggerSettings.PropertyChanged += OnTriggerSettingChanged;
            RestartTriggerTimer();
        });

        private void OnTriggerSettingChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is null or "" or nameof(AppSettings.TriggerModeEnabled)
                or nameof(AppSettings.TriggerIntervalSeconds)) RestartTriggerTimer();
        }

        private void DetachTriggerSettings()
        {
            _triggersAttached = false;
            if (_triggerService != null) _triggerService.CurrentReplaced -= OnTriggerSettingsReplaced;
            if (_triggerSettings != null) _triggerSettings.PropertyChanged -= OnTriggerSettingChanged;
            _triggerService = null;
            _triggerSettings = null;
            StopTriggerTimer();
        }

        private Action? _stopTriggerLoop;
        private Action _cancelFirstTrigger = static () => { };
        /// <summary>Runs <c>tick</c> every interval until the returned stop; tests swap in a manual one (P08).</summary>
        internal Func<TimeSpan, Action, Action> TriggerLoopScheduler = static (interval, tick) =>
        {
            var t = new DispatcherTimer { Interval = interval };
            t.Tick += (_, _) => tick();
            t.Start();
            return t.Stop;
        };

        internal bool TriggerLoopRunning => _stopTriggerLoop != null;
        private void StartTriggerTimer()
        {
            var s = CoreSettings.Current;
            if (!s.TriggerModeEnabled) { Log.Debug("TriggerMode: Not enabled, skipping timer start"); return; }
            var interval = s.TriggerIntervalSeconds;
            _stopTriggerLoop = TriggerLoopScheduler(TimeSpan.FromSeconds(interval), OnTriggerTick);
            Log.Information("TriggerMode: Started with {Interval}s interval", interval);
            // WPF: the first trigger shows 2 s after start rather than a whole interval later.
            _cancelFirstTrigger = SpeechDelayScheduler(TimeSpan.FromSeconds(2), OnTriggerTick);
        }

        private void StopTriggerTimer()
        {
            _cancelFirstTrigger();
            _cancelFirstTrigger = static () => { };
            _stopTriggerLoop?.Invoke();
            _stopTriggerLoop = null;
        }

        /// <summary>WPF RestartTriggerTimer: call when Trigger mode or its interval changes.</summary>
        public void RestartTriggerTimer() => RunOnAvatar(() =>
        {
            StopTriggerTimer();
            if (_triggersAttached) StartTriggerTimer();
        });

        /// <summary>WPF OnTriggerTick: a random custom trigger, unless a line is up or its gap is running.</summary>
        internal void OnTriggerTick()
        {
            if (!_triggersAttached || !CoreSettings.Current.TriggerModeEnabled || PanicAftermath.TriggersSilenced() || !IsSpeechReady()) return;
            var triggers = CoreSettings.Current.CustomTriggers;
            if (triggers == null || triggers.Count == 0) { Log.Debug("TriggerMode: No triggers configured"); return; }
            ShowTriggerBubble(triggers[_random.Next(triggers.Count)]);
        }

        private void ShowTriggerBubble(string trigger) => RunOnAvatar(() =>
        {
            if (IsMuted) { ShowTriggerBubbleImmediate(trigger); return; }   // haptic only, below
            if (_isGiggling || !IsSpeechReady())
            {
                _speechQueue.Enqueue((trigger, false, SpeechSource.Trigger, null, null));
                if (!_isGiggling) { _isGiggling = true; ProcessNextSpeech(); }
                return;
            }
            ShowTriggerBubbleImmediate(trigger);
        });

        /// <summary>The haptic always fires; word, voice and bubble only when she is shown and unmuted.</summary>
        private void ShowTriggerBubbleImmediate(string trigger)
        {
            if (PanicAftermath.TriggersSilenced()) { _isGiggling = false; ProcessNextSpeech(); return; }
            _ = CoreHaptics.Service?.TriggerSubliminalPatternAsync(trigger);
            if (IsMuted || !IsAvatarVisibleOnScreen || Windows.EmiDesk.EmiDeskService.Instance.AvatarMuted)
            {
                _isGiggling = false;
                NoteSpeechEnded(SpeechSource.Trigger, trigger.Length);
                Log.Information("TriggerMode: Haptic only (avatar not visible)");
                return;
            }
            CancelTriggerAnimation();
            _isGiggling = true;
            var generation = _triggerAnimationGeneration;
            _speechLeadInPending = true;   // WPF _speechLeadInTimer (Speech.cs:2194-2202) holds the stale-latch check off
            var stopLeadIn = SpeechDelayScheduler(TimeSpan.FromSeconds(0.6), () =>
            {
                if (generation != _triggerAnimationGeneration) return;
                _speechLeadInPending = false;
                if (!_triggersAttached) return;
                if (PanicAftermath.TriggersSilenced()) { PanicSilence(); return; }
                SubliminalWhisperShow.PlayTriggerAudio(trigger);
                ShowSpeech(trigger, playSound: false, aiGenerated: false, null, false, preset: true, trigger: true);
                TypeBubble(trigger, () =>
                {
                    if (!_triggersAttached) return false;
                    if (PanicAftermath.TriggersSilenced()) { PanicSilence(); return false; }
                    return true;
                });
            });
            _cancelTriggerAnimation = () => { _speechLeadInPending = false; stopLeadIn(); };
        }

        // WPF Speech.cs:2922-2989: trigger, preset and priority bubbles share typing.
        // Markdown links are stripped for the frames; the final pass
        // renders the full text with clickable links. A newer line bumps the generation.
        private void TypeBubble(string text, Func<bool> alive, bool slow = true)
        {
            var generation = _triggerAnimationGeneration;
            var plain = System.Text.RegularExpressions.Regex.Replace(text,
                @"\[([^\]]+)\]\((https?://[^\)]+)\)", "$1", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            ClearSpeechText();
            if (plain.Length == 0) { RenderTriggerText(text); return; }
            var index = 0;
            var interval = TimeSpan.FromMilliseconds(TypewriterStepMs(plain.Length, slow));
            Action tick = () =>
            {
                if (generation != _triggerAnimationGeneration || !alive()) return;
                index = Math.Min(plain.Length, index + Math.Max(1, plain.Length / 100));
                if (index == plain.Length) { _cancelTriggerAnimation(); RenderTriggerText(text); }
                else _txtSpeech.Text = plain[..index];
            };
            var stop = TriggerLoopScheduler(interval, tick);
            TypewriterFrame = tick;
            TypewriterInterval = interval;
            _cancelTriggerAnimation = () => { stop(); TypewriterFrame = null; TypewriterInterval = null; };
        }

        /// <summary>Headless tests advance the running typing tick by hand; null once typing is done.</summary>
        internal Action? TypewriterFrame { get; private set; }
        internal TimeSpan? TypewriterInterval { get; private set; }

        // WPF Speech.cs:3033 PopulateSpeechBubble: the final pass shares the bubble's link builder
        // (AvatarTubeWindow.SpeechLinks.cs).
        private void RenderTriggerText(string text) => RenderSpeechLinks(_txtSpeech, text);

        /// <summary>Empties the bubble's text: the runs and links of the last line (or the muted indicator's
        /// grey run) are inlines, which a TextBlock draws in place of its Text while there are any.</summary>
        private void ClearSpeechText()
        {
            _txtSpeech.Inlines?.Clear();
            _txtSpeech.Text = "";
        }

        // WPF IsAvatarVisibleOnScreen (Windowing.cs:2210-2233), read by every bubble (Speech.cs:481).
        // The head's parent visibility handler also hides the dock.
        private bool IsAvatarVisibleOnScreen => CoreSettings.Current.AvatarEnabled && IsVisible
            && WindowState != WindowState.Minimized
            && (!_isAttached || _parentWindow is null || _parentWindow is { IsVisible: true, WindowState: not WindowState.Minimized });

        private int _triggerAnimationGeneration;
        private Action _cancelTriggerAnimation = static () => { };
        private void CancelTriggerAnimation()
        {
            _triggerAnimationGeneration++;
            _txtSpeech.Inlines?.Clear();
            _cancelTriggerAnimation();
            _cancelTriggerAnimation = static () => { };
        }

        // WPF Speech.cs:2887-2919: both profiles, batched ticks and reading time after typing.
        private static int TypewriterStepMs(int length, bool slow) => slow
            ? Math.Clamp(7000 / Math.Max(1, length), 24, 75)
            : Math.Clamp(2000 / Math.Max(1, length), 8, 30);
        private static int TypingMs(int length, bool slow) => length <= 0 ? 0 :
            TypewriterStepMs(length, slow) * (int)Math.Ceiling((double)length / Math.Max(1, length / 100));
        internal static int TriggerTypingMs(int length) => TypingMs(length, slow: true);
        private static double PriorityDisplaySeconds(string text) =>
            Math.Max(Math.Clamp(CoreSettings.Current.BubbleDurationSeconds, 1.0, 10.0), Math.Min(30.0, text.Length / 12.0))
            + TypingMs(text.Length, slow: false) / 1000.0;
        internal TimeSpan? SpeechHideDelay => _speechTimer?.Interval;
        internal static double TriggerDisplaySeconds(string trigger) =>
            Math.Clamp(5.0 + trigger.Length * 0.05, 5.0, 14.0) + TriggerTypingMs(trigger.Length) / 1000.0;
        // WPF Speech.cs:565-586: a preset keeps the slider's reading time after its slow typing.
        internal static double PresetDisplaySeconds(string text) =>
            Math.Clamp(CoreSettings.Current.BubbleDurationSeconds, 1.0, 10.0) + TriggerTypingMs(text.Length) / 1000.0;
    }
}
