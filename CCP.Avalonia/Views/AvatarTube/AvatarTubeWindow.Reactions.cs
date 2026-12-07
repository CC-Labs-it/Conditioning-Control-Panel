using System;
using System.Threading.Tasks;
using System.IO;
using System.Threading;
using Avalonia.Threading;
using ConditioningControlPanel.Services.Video;
using ConditioningControlPanel.Services.Safety;
using System.Linq;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Services.Companion;
using ConditioningControlPanel;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Awareness;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.AvatarTube
{
    /// <summary>
    /// Port of WPF <c>AvatarTubeWindow.Reactions.cs</c> OnActivityChanged / OnStillOnActivity and the
    /// subscription in <c>AvatarTubeWindow.xaml.cs:317-322</c> / <c>Windowing.cs:1569</c>.
    ///
    /// <para><b>What leaves the machine.</b> WPF tries <c>App.Ai.GetAwarenessReactionAsync</c> /
    /// <c>GetStillOnReactionAsync</c> first when <c>AiChatEnabled</c> and the AI is available, and
    /// falls back to the preset line. That legacy call carries the app name and page title, which the
    /// consent only admits to with Awareness v2 off (<c>awareness_consent_leaves_body_legacy</c>);
    /// with v2 on WPF's arbiter speaks instead and titles stay local. This head has no v2 observer,
    /// so with v2 on it says the preset and nothing leaves (<see cref="MaySendToAi"/>,
    /// docs/avalonia-decisions.html). The deny list and incognito drop run in the poll, before any
    /// event. An AI line is <see cref="GigglePriority"/>, a preset queues through <see cref="Giggle"/>
    /// (WPF Reactions.cs:145-153, 261-264).</para>
    /// </summary>
    public partial class AvatarTubeWindow
    {
        private MandatoryVideoScheduler? _completionReactionVideo;
        private int _videoReactionGeneration;

        private void AttachVideoReaction()
        {
            DetachVideoReaction();
            _completionReactionVideo = CoreEngine.Video;
            if (_completionReactionVideo != null) { _completionReactionVideo.VideoFinished += OnVideoFinished; _completionReactionVideo.VideoCancelled += CancelVideoReaction; }
        }

        private void DetachVideoReaction()
        {
            CancelVideoReaction();
            if (_completionReactionVideo != null) { _completionReactionVideo.VideoFinished -= OnVideoFinished; _completionReactionVideo.VideoCancelled -= CancelVideoReaction; }
            _completionReactionVideo = null;
        }

        private void CancelVideoReaction() => Interlocked.Increment(ref _videoReactionGeneration);

        // WPF AvatarTubeWindow.Reactions.cs:362-382 and VideoService.cs:724-725.
        private void OnVideoFinished(string path)
        {
            var title = Path.GetFileNameWithoutExtension(path);
            var generation = Volatile.Read(ref _videoReactionGeneration);
            Dispatcher.UIThread.Post(async () => await ReactToVideoAsync(title, generation));
        }

        internal async Task ReactToVideoAsync(string? title, int generation)
        {
            if (generation != Volatile.Read(ref _videoReactionGeneration) || PanicAftermath.TriggersSilenced()
                || string.IsNullOrEmpty(title) || !CoreSettings.Current.AiChatEnabled || App.Ai?.IsAvailable != true) return;
            try
            {
                var reaction = await App.Ai.GetVideoDoneReaction(title);
                if (generation == Volatile.Read(ref _videoReactionGeneration) && !PanicAftermath.TriggersSilenced()
                    && !string.IsNullOrWhiteSpace(reaction)) GigglePriority(reaction);
            }
            catch (Exception ex) { Log.Warning(ex, "Failed to get AI video-done reaction"); }

        }

        // WPF Reactions.cs:397-417. A generation invalidates late replies on panic and close.
        internal int LockReactionGeneration;
        internal Func<string, int, int, Task<string?>>? LockReactionRequest;
        internal Action<string>? LockReactionSpeech;

        internal async Task<bool> PlayLockCardAiReactionAsync(string phrase, int mistakes, int repeats, int generation)
        {
            if (!CoreSettings.Current.AiChatEnabled || (LockReactionRequest == null && App.Ai?.IsAvailable != true)) return false;
            try
            {
                var line = await (LockReactionRequest != null ? LockReactionRequest(phrase, mistakes, repeats)
                    : App.Ai!.GetLockScreenReaction(phrase, mistakes, repeats));
                if (generation != LockReactionGeneration || _avatarSetsClosed || string.IsNullOrWhiteSpace(line)) return false;
                if (LockReactionSpeech is { } sink) sink(line);
                else GigglePriority(line);
                return true;
            }
            catch (Exception ex) { Log.Warning(ex, "Failed to get AI lock-screen reaction"); return false; }
        }

        private const double StartupCooldownSeconds = 3.0;   // WPF Speech.cs:68
        internal DateTime _startupTime = DateTime.Now;   // settable by tests
        private bool _activityAiInFlight, _stillOnAiInFlight;   // WPF: don't stack requests

        /// <summary>The only door to the AI for an observed window: legacy pipeline (v2 off, so the
        /// consent said titles are sent), awareness on and consented, chat on, AI available.</summary>
        internal static bool MaySendToAi()
        {
            var s = CoreSettings.Current;
            return !s.UseAwarenessV2 && s.AwarenessModeEnabled && s.AwarenessConsentGiven
                && s.AiChatEnabled && App.Ai?.IsAvailable == true;
        }

        private void AttachAwareness()
        {
            // OnOpened runs on every Hide/Show, OnClosed once: a second += outlived the window.
            DetachAwareness();
            FlashOverlay.Clicked += OnFlashClicked;
            FlashOverlay.AboutToDisplay += OnFlashAboutToDisplay;
            App.WindowAwareness.ActivityChanged += OnActivityChanged;
            App.WindowAwareness.StillOnActivity += OnStillOnActivity;
            App.WindowAwareness.Start();
        }

        private void DetachAwareness()
        {
            FlashOverlay.Clicked -= OnFlashClicked;
            FlashOverlay.AboutToDisplay -= OnFlashAboutToDisplay;
            App.WindowAwareness.ActivityChanged -= OnActivityChanged;
            App.WindowAwareness.StillOnActivity -= OnStillOnActivity;
        }

        // WPF Reactions.cs:422-435: count even when audio is enabled.
        internal int _flashCounter;
        private void OnFlashAboutToDisplay()
        {
            _flashCounter++;
            if (ConditioningControlPanel.Services.Safety.PanicAftermath.TriggersSilenced()
                || CoreSettings.Current.FlashAudioEnabled || _flashCounter % 4 != 1) return;
            var phrases = CompanionPhraseEditorDialog.LoadPhrases()
                .Where(p => p.Category == "FlashPre" && p.IsEnabled).ToArray();
            if (phrases.Length == 0) return;
            var phrase = phrases[_random.Next(phrases.Length)];
            Giggle(phrase.Text, phraseAudioPath: phrase.AudioFilePath ?? CompanionEventAudio.Resolve(phrase.Text));
        }

        // WPF AvatarTubeWindow.Reactions.cs:515-523: one in three clicks.
        private void OnFlashClicked() => ReactToFlashClick(_random.Next(3));

        internal void ReactToFlashClick(int roll)
        {
            if (ConditioningControlPanel.Services.Safety.PanicAftermath.TriggersSilenced() || roll != 0) return;
            GiggleFromCategory("FlashClicked");
        }

        // WPF AvatarTubeWindow.Speech.cs:2346-2371.
        private void GiggleFromCategory(string category)
        {
            var phrases = CompanionPhraseEditorDialog.LoadPhrases()
                .Where(p => p.Category == category && p.IsEnabled).ToArray();
            if (phrases.Length == 0) return;
            var phrase = phrases[_random.Next(phrases.Length)];
            Giggle(phrase.Text, phraseAudioPath: phrase.AudioFilePath ?? CompanionEventAudio.Resolve(phrase.Text));
        }

        /// <summary>WPF gates shared by both handlers: startup cooldown, bubble up, category.</summary>
        private bool MayReact(ActivityCategory category) =>
            (DateTime.Now - _startupTime).TotalSeconds >= StartupCooldownSeconds
            && !_speechBubble.IsVisible
            && App.WindowAwareness.IsCategoryEnabled(category);

        internal async void OnActivityChanged(object? sender, ActivityChangedEventArgs e) => await ReactToActivityAsync(e);

        internal async Task ReactToActivityAsync(ActivityChangedEventArgs e)
        {
            try
            {
                if (!MayReact(e.Category) || !App.WindowAwareness.CanReact() || _activityAiInFlight) return;

                string displayName = string.IsNullOrEmpty(e.ServiceName) ? e.DetectedName : e.ServiceName;
                string? reaction = null;
                if (MaySendToAi())
                {
                    _activityAiInFlight = true;
                    try
                    {
                        reaction = await App.Ai!.GetAwarenessReactionAsync(displayName, e.Category.ToString(),
                            e.ServiceName, e.PageTitle ?? "", App.WindowAwareness.CurrentActivityDuration);
                    }
                    catch (Exception ex) { Log.Warning(ex, "Failed to get AI awareness reaction"); }
                    finally { _activityAiInFlight = false; }
                }
                // Whitespace counts as "didn't work" (WPF): the preset, and the cooldown still burns.
                bool isAi = !string.IsNullOrWhiteSpace(reaction);
                if (!isAi)
                    reaction = AwarenessReactionPhrases.ForCategory(e.Category, displayName, _random, c => AwarenessReactionPhrases.Enabled(c));
                if (string.IsNullOrWhiteSpace(reaction)) return;

                App.WindowAwareness.MarkReaction();
                if (isAi) { PlayDoubleBounce(); GigglePriority(reaction, unprompted: true); }
                else Giggle(reaction, unprompted: true);
                Log.Debug("Awareness reaction fired ({Category}, app {AppChars} chars, line {Chars} chars)",
                    e.Category, displayName.Length, reaction.Length);
            }
            catch (Exception ex) { Log.Warning(ex, "OnActivityChanged handler failed"); }
        }

        internal async void OnStillOnActivity(object? sender, ActivityChangedEventArgs e) => await ReactStillOnAsync(e);

        internal async Task ReactStillOnAsync(ActivityChangedEventArgs e)
        {
            try
            {
                if (!MayReact(e.Category) || !App.WindowAwareness.CanStillOnReact() || _stillOnAiInFlight) return;

                var duration = App.WindowAwareness.CurrentActivityDuration;
                // 50/50 chance to use just service name vs page title
                bool useServiceNameOnly = _random.Next(2) == 0;
                string displayName = useServiceNameOnly || string.IsNullOrEmpty(e.PageTitle) ? e.ServiceName : e.PageTitle;

                string? reaction = null;
                if (MaySendToAi())
                {
                    _stillOnAiInFlight = true;
                    try { reaction = await App.Ai!.GetStillOnReactionAsync(displayName, e.Category.ToString(), duration); }
                    catch (Exception ex) { Log.Warning(ex, "Failed to get AI still-on reaction"); }
                    finally { _stillOnAiInFlight = false; }
                }
                bool isAi = !string.IsNullOrWhiteSpace(reaction);
                if (!isAi)
                {
                    var minutes = (int)duration.TotalMinutes;
                    var timeText = minutes < 1 ? "a bit" : $"{minutes} min";
                    reaction = $"Still on {displayName}? {timeText} already~ Do your nails instead!";
                }

                App.WindowAwareness.MarkStillOnReaction();
                if (isAi) GigglePriority(reaction!, unprompted: true);
                else Giggle(reaction!, unprompted: true);
            }
            catch (Exception ex) { Log.Warning(ex, "OnStillOnActivity handler failed"); }
        }

        private static int _awarenessSpeechStopGeneration;

        /// <summary>Invalidates queued awareness v2 speech posted to the UI dispatcher when the
        /// observer stops, panics, or tears down on exit.</summary>
        internal static void InvalidateQueuedAwarenessSpeech() =>
            System.Threading.Interlocked.Increment(ref _awarenessSpeechStopGeneration);

        /// <summary>WPF Reactions.cs:287 SpeakAwarenessLine: Awareness v2's delivery, called by the arbiter through
        /// <c>AvatarAwarenessSpeaker</c> after every gate said yes, so it holds none. Rare and up double bounce.</summary>
        public void SpeakAwarenessLine(string text, bool doubleBounce)
        {
            if (_avatarSetsClosed || App.AwarenessObserverHost is { IsRunning: false } || string.IsNullOrWhiteSpace(text)) return;
            var stopGen = System.Threading.Volatile.Read(ref _speechStopGeneration);
            var awarenessGen = System.Threading.Volatile.Read(ref _awarenessSpeechStopGeneration);
            RunOnAvatar(() =>
            {
                if (_avatarSetsClosed
                    || App.AwarenessObserverHost is { IsRunning: false }
                    || stopGen != System.Threading.Volatile.Read(ref _speechStopGeneration)
                    || awarenessGen != System.Threading.Volatile.Read(ref _awarenessSpeechStopGeneration))
                    return;
                try
                {
                    if (doubleBounce) PlayDoubleBounce();
                    GigglePriority(text, aiGenerated: true, unprompted: true);
                    Log.Debug("Awareness v2 line delivered (rare={Rare}, {Chars} chars)", doubleBounce, text.Length);
                }
                catch (Exception ex) { Log.Warning(ex, "SpeakAwarenessLine failed"); }
            });
        }
    }
}
