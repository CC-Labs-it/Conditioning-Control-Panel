using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Serilog;

namespace ConditioningControlPanel.Services
{
    /// <summary>What the bubble-count game needs from a head. Called on the head's UI thread.</summary>
    public interface IBubbleCountHost
    {
        /// <summary>Open the game (clip, count bubbles, then the answer window) and call
        /// <paramref name="onComplete"/> once with the answer's outcome (WPF BubbleCountWindow.ShowOnAllMonitors).</summary>
        void Show(string path, int difficulty, bool strict, Action<bool> onComplete);
        // WPF BubbleCountWindow.xaml.cs:308-319: a poisoned native start is a skip, not a loss.
        void Show(string path, int difficulty, bool strict, Action<bool> onComplete, Action onSkipped) =>
            Show(path, difficulty, strict, onComplete);
        /// <summary>Report duration corrections for this game only.</summary>
        void Show(string path, int difficulty, bool strict, Action<bool> onComplete, Action onSkipped, Action<double> onDuration) =>
            Show(path, difficulty, strict, onComplete, onSkipped);
        /// <summary>An unavailable retry clip ends a strict round instead of creating another loss.</summary>
        void Show(string path, int difficulty, bool strict, Action<bool> onComplete, Action onSkipped, Action<double> onDuration, bool retry) =>
            Show(path, difficulty, strict, onComplete, onSkipped, onDuration);
        /// <summary>Full-screen retry/mercy message for <paramref name="ms"/>, then <paramref name="then"/>
        /// (WPF ShowFullscreenMessage).</summary>
        void ShowMessage(string text, int ms, Action then);
        /// <summary>Close game, answer and message windows without completing (WPF ForceCloseAll x2).</summary>
        void CloseAll();
        /// <summary>Length of the clip the last game played (WPF BubbleCountWindow.LastVideoDurationSeconds).</summary>
        double LastVideoDurationSeconds { get; }
        /// <summary>Remote Control v2 preview: the count being asked for (WPF BubbleCountResultWindow.LastCorrectAnswer).</summary>
        int? LastCorrectAnswer => null;
        /// <summary>Remote Control v2 preview: the last answer typed (WPF BubbleCountResultWindow.LastAnswer).</summary>
        int? LastAnswer => null;
        /// <summary>Another fullscreen interaction (mandatory video, lock card, pop quiz) is on screen:
        /// the game waits for it (WPF InteractionQueue.CanStart / TryStart(queue: true)).</summary>
        bool OtherInteractionActive => false;
        /// <summary>Queue behind the head's fullscreen interactions when supported.</summary>
        bool DeferTrigger(Action trigger) => false;
        /// <summary>The game can play at all (Avalonia: the shared LibVLC loaded). False skips it,
        /// as WPF skips before counting it started (BubbleCountService.cs:373).</summary>
        bool CanPlay => true;
        bool CanPlayPath(string path) => CanPlay;
        /// <summary>WPF For You guard: only the visible, non-ghosted feed owns the screen.</summary>
        bool FeedOwnsTheScreen => false;
        /// <summary>WPF #1418: take/release the mandatory video's bouncing-text hold.</summary>
        void SetEffectsHold(bool hold) { }
        /// <summary>WPF #1449: explain the empty local/pack video library in a warning toast.</summary>
        void ShowNoVideos() { }
        /// <summary>The round left the screen (WPF Complete(BubbleCount) on every end path): the next waiting interaction may start.</summary>
        void InteractionEnded() { }
    }

    /// <summary>
    /// The portable half of WPF <c>BubbleCountService</c> (ConditioningControlPanel/Services/BubbleCountService.cs):
    /// the schedule (ScheduleNextGame :91), the trigger (TriggerGame :266), completion XP with its 3-minute
    /// cooldown and duration scaling (OnGameComplete :450, ScaleXpByDuration :442), strict retry with
    /// mercy after 3 (:476-512, RetryGame :524) and ForceCleanup (:831). WPF delegates its rules here.
    /// The Bambi Freeze lead-in (:353) goes through <see cref="CoreSubliminal.TriggerBambiFreeze"/>.
    /// A game due while another fullscreen interaction is up waits and replays once it ends
    /// (WPF TriggerGame :321 queueing on InteractionQueue), re-checked every <see cref="QueuePoll"/>.
    /// Pack clips come through <see cref="PackVideos"/>; an on-screen feed defers one game for at most 90 s.
    /// </summary>
    public sealed class BubbleCountScheduler : IDisposable
    {
        public enum Difficulty { Easy, Medium, Hard }

        public static readonly TimeSpan XpCooldown = TimeSpan.FromMinutes(3);
        public const double FullXpVideoDurationSeconds = 60.0;
        /// <summary>WPF's Task.Delay(800) that lets the Bambi Freeze land before the game.</summary>
        public static readonly TimeSpan LeadIn = TimeSpan.FromMilliseconds(800);
        /// <summary>How often a queued game re-checks that the other interaction has ended.</summary>
        public static readonly TimeSpan QueuePoll = TimeSpan.FromSeconds(1);

        private readonly IBubbleCountHost _host;
        private readonly TimeProvider _time;
        private readonly Func<IReadOnlyList<string>> _library;
        private readonly VideoLibraryBuffer? _local;
        internal VideoLibraryBuffer? LibraryBuffer => _local;

        private void WarmLibrary() => _local?.Warm(() =>
        {
            var clips = _library();
            return new VideoLibraryBuffer.Snapshot(clips.Count, clips);
        });
        private readonly Random _random = new();
        private Queue<string> _queue = new();
        private ITimer? _scheduler, _leadIn, _queued, _feedDefer, _stuck;
        private readonly HashSet<ITimer> _feedPolls = new();
        private DateTimeOffset? _feedDeadline;
        private bool _toldNoVideos, _heldFlashes;
        private DateTimeOffset _lastXp = DateTimeOffset.MinValue;
        private int _retryCount, _generation;
        internal int ReactionGeneration => System.Threading.Volatile.Read(ref _generation);

        public BubbleCountScheduler(IBubbleCountHost host, TimeProvider? time = null, Func<IReadOnlyList<string>>? library = null)
        {
            _host = host;
            _time = time ?? TimeProvider.System;
            _library = library ?? LocalLibrary;
            // A supplied library is already an in-memory list. The default scans disk.
            if (library == null) _local = new VideoLibraryBuffer();
        }

        /// <summary>WPF BubbleCountService.RefillVideoLists (BubbleCountService.cs:877): the count game deals only these six
        /// kinds from the local library, a narrower set than the mandatory video's.</summary>
        public static readonly string[] VideoExtensions = { ".mp4", ".webm", ".avi", ".mkv", ".mov", ".wmv" };

        /// <summary>The local clips a game may deal: the mandatory video's library (disabled files and folders left out)
        /// narrowed to <see cref="VideoExtensions"/>.</summary>
        public static IReadOnlyList<string> LocalLibrary() => MandatoryVideoScheduler.LocalLibrary()
            .Where(p => VideoExtensions.Contains(Path.GetExtension(p).ToLowerInvariant())).ToList();

        // WPF BubbleCountService.cs:64-65: only terminal game outcomes are announced.
        public event Action? GameCompleted, GameFailed, ForceCleaned;

        public bool IsRunning { get; private set; }
        /// <summary>A game (lead-in, clip, answer or retry message) is in progress.</summary>
        private bool _busy;
        public bool IsBusy { get => _busy || _local?.HasPending == true; private set => _busy = value; }
        /// <summary>A game is waiting for another fullscreen interaction to end.</summary>
        public bool IsQueued => _queued != null;
        /// <summary>The effects choice is latched for the whole round, including retry/mercy cards.</summary>
        public bool HoldsEffects { get; private set; }

        /// <summary>WPF BubbleCountNoVideos.MessageKey (#1449): installed but inactive packs get useful advice.</summary>
        public static string NoVideosMessageKey(int installedPacks, int activePacks) =>
            installedPacks > 0 && activePacks == 0 ? "bubblecount_no_videos_packs_off" : "bubblecount_no_videos";

        /// <summary>WPF ScheduleNextGame: 3600/perHour (clamped 1-10) jittered +/-20%, never under 60 s.</summary>
        public static double NextIntervalSeconds(int perHour, double roll)
        {
            var b = 3600.0 / Math.Clamp(perHour, 1, 10);
            return Math.Max(60, b + (roll * b * 0.4 - b * 0.2));
        }

        /// <summary>WPF ScaleXpByDuration: full XP from 60 s, proportional below, floor 10% and 1.</summary>
        public static int ScaleXpByDuration(int baseXp, double durationSeconds)
        {
            if (durationSeconds >= FullXpVideoDurationSeconds) return baseXp;
            var scale = Math.Max(0.1, durationSeconds / FullXpVideoDurationSeconds);
            return Math.Max(1, (int)(baseXp * scale));
        }

        /// <summary>WPF BubbleCountWindow.CalculateTargetBubbles: 3/5/8 per 30 s, +/-20%, at least 3.</summary>
        public static int TargetBubbles(Difficulty difficulty, double durationSeconds, double roll)
        {
            double rate = difficulty switch { Difficulty.Easy => 3, Difficulty.Hard => 8, _ => 5 };
            var scaled = rate / 30.0 * durationSeconds;
            var variance = scaled * 0.2;
            return Math.Max(3, (int)Math.Round(scaled + (roll * variance * 2 - variance)));
        }

        public void Start()
        {
            if (IsRunning) return;
            if (!CoreSettings.Current.BubbleCountEnabled) { Log.Information("BubbleCountService: Disabled in settings"); return; }
            IsRunning = true;
            WarmLibrary();
            ScheduleNext();
            Log.Information("BubbleCountService started - {PerHour}/hour", CoreSettings.Current.BubbleCountFrequency);
        }

        /// <summary>WPF Stop: the schedule only. A game already on screen plays out, as in WPF; the
        /// engine stop (and so panic) follows with <see cref="ForceCleanup"/>.</summary>
        public void Stop()
        {
            IsRunning = false;
            _local?.CancelPending();
            Dispose(ref _scheduler);
            // WPF Stop releases the latch without cancelling already scheduled polls.
            _feedDefer = null;
            _feedDeadline = null;
            // A game already on screen plays out. Its completion/force-close retries after release.
            if (!IsBusy) PackVideos?.CleanupTemps();
        }

        public void Dispose()
        {
            Stop();
            ForceCleanup();
        }

        /// <summary>WPF RefreshSchedule: a live schedule picks up a new frequency.</summary>
        public void RefreshSchedule() { if (IsRunning) ScheduleNext(); }

        /// <summary>WPF ForceCleanup / ResetBusyState: close everything, no completion, no XP.</summary>
        public void ForceCleanup()
        {
            _local?.CancelPending();
            try { ForceCleaned?.Invoke(); }
            catch (Exception ex) { Log.Warning(ex, "BubbleCountService: cleanup notification failed"); }
            Dispose(ref _leadIn);
            Dispose(ref _queued);   // WPF panic: InteractionQueue.ForceReset drops the queued game
            foreach (var poll in _feedPolls) poll.Dispose();
            _feedPolls.Clear();
            _feedDefer = null;
            _feedDeadline = null;
            var wasBusy = IsBusy;
            _retryCount = 0;
            // Drop the busy state before closing: a close callback must not start a strict retry.
            // Defer temp cleanup until the host has released its players, even on Unix.
            Idle(resumeFlashes: false, cleanupTemps: false);
            try { _host.CloseAll(); } catch (Exception ex) { Log.Warning(ex, "BubbleCountService: close failed"); }
            PackVideos?.CleanupTemps();
            if (wasBusy) Log.Information("BubbleCountService: ForceCleanup called");
        }

        private void ScheduleNext()
        {
            var s = CoreSettings.Current;
            if (!IsRunning || !s.BubbleCountEnabled) return;
            var secs = NextIntervalSeconds(s.BubbleCountFrequency, _random.NextDouble());
            Dispose(ref _scheduler);
            _scheduler = After(TimeSpan.FromSeconds(secs), mine =>
            {
                if (!ReferenceEquals(mine, _scheduler)) return;
                Dispose(ref _scheduler);
                if (IsRunning && !IsBusy) Trigger();
                ScheduleNext();
            });
            Log.Debug("Next bubble count game in {Interval:F1} seconds", secs);
        }

        /// <summary>WPF TriggerGame. <paramref name="forceTest"/> is the card's Test button: it runs
        /// with the engine stopped and the feature off.</summary>
        public void Trigger(bool forceTest = false)
        {
            if (IsBusy || (!forceTest && !IsRunning)) return;
            if (!forceTest && !CoreSettings.Current.BubbleCountEnabled)
            {
                Log.Information("BubbleCountService: game dropped - bubble count is disabled in settings");
                return;
            }
            if (_host.FeedOwnsTheScreen)
            {
                DeferPastFeed(forceTest);
                return;
            }
            if (_host.DeferTrigger(() => Trigger(forceTest))) return;
            if (_host.OtherInteractionActive)
            {
                if (_queued != null) return;   // already waiting
                Log.Information("BubbleCountService: game queued behind another interaction");
                QueueBehind(forceTest);
                return;
            }
            // Only the admitted request may hold the screen during its first library scan.
            if (_queue.Count == 0 && _local != null)
            {
                WarmLibrary();
                var generation = _generation;
                if (_local.WaitIfCold(() =>
                {
                    if (_generation != generation) return;
                    InteractionQueueCoordinator.Shared.ResumeAdmitted(() => { Trigger(forceTest); return true; });
                })) return;
            }
            IsBusy = true;
            ArmStuck(TimeSpan.FromMinutes(5));
            HoldsEffects = CoreSettings.Current.BubbleCountPauseEffects;
            if (HoldsEffects)
            {
                _heldFlashes = CoreFlash.IsRunning;
                CoreFlash.Stop();
                SetEffectsHold(true);
            }
            _retryCount = 0;
            CoreBubbles.Pause();   // WPF App.Bubbles.PauseAndClear: nothing else to count
            CoreSubliminal.TriggerBambiFreeze();   // WPF :353, before the 800 ms lead-in
            Dispose(ref _leadIn);
            _leadIn = After(LeadIn, mine =>
            {
                if (!ReferenceEquals(mine, _leadIn) || !IsBusy) return;
                Dispose(ref _leadIn);
                if (!Play(CoreSettings.Current.BubbleCountStrictLock))
                {
                    Log.Warning("BubbleCountService: No videos found");
                    Idle();
                    // WPF #1449: Test Now always tells; scheduled games tell once per launch.
                    if (forceTest || !_toldNoVideos)
                    {
                        _toldNoVideos = true;
                        try { _host.ShowNoVideos(); }
                        catch (Exception ex) { Log.Debug(ex, "BubbleCountService: no-videos notice failed"); }
                    }
                }
            });
        }

        private void DeferPastFeed(bool forceTest)
        {
            if (_feedDefer != null) return; // one replay per current latch
            _feedDeadline ??= _time.GetUtcNow() + TimeSpan.FromSeconds(90);
            if (_time.GetUtcNow() >= _feedDeadline) { _feedDeadline = null; return; }
            _feedDefer = PollFeed(forceTest, _feedDeadline.Value);
        }

        private ITimer PollFeed(bool forceTest, DateTimeOffset deadline)
        {
            var timer = After(TimeSpan.FromMilliseconds(500), mine =>
            {
                if (mine == null || !_feedPolls.Remove(mine)) return;
                var ownsLatch = ReferenceEquals(mine, _feedDefer);
                mine.Dispose();
                if (_host.FeedOwnsTheScreen)
                {
                    if (_time.GetUtcNow() < deadline)
                    {
                        var next = PollFeed(forceTest, deadline);
                        if (ownsLatch) _feedDefer = next;
                    }
                    else if (ownsLatch) { _feedDefer = null; _feedDeadline = null; }
                    return;
                }
                if (ownsLatch) _feedDefer = null;
                Trigger(forceTest); // rechecks running/enabled; forceTest stays exempt, as WPF
                if (ownsLatch && _feedDefer == null) _feedDeadline = null;
            });
            _feedPolls.Add(timer);
            return timer;
        }

        private void QueueBehind(bool forceTest) => _queued = After(QueuePoll, mine =>
        {
            if (!ReferenceEquals(mine, _queued)) return;
            Dispose(ref _queued);
            if (_host.OtherInteractionActive) QueueBehind(forceTest);
            else Trigger(forceTest);
        });

        private bool Play(bool strict, bool retry = false)
        {
            var generation = _generation;
            try
            {
                var path = PickNext();
                if (!IsBusy || generation != _generation) return true;
                if (path == null) return false;
                var canPlay = _host.CanPlayPath(path);
                if (!IsBusy || generation != _generation) return true;
                if (!canPlay)
                {
                    Log.Warning("BubbleCountService: skipping game - video playback is not available");
                    OnSkipped(retry);
                    return true;
                }
                CoreProgression.TrackBubbleCountGameStarted();
                if (!IsBusy || generation != _generation) return true;
                generation = ++_generation;
                var current = generation;
                _host.Show(path, CoreSettings.Current.BubbleCountDifficulty, strict,
                    success => { if (current == _generation) OnComplete(success); },
                    () => { if (current == _generation) OnSkipped(retry); },
                    duration => { if (IsBusy && current == _generation) ExtendStuck(duration); }, retry);
                if (IsBusy && current == _generation)
                    ExtendStuck(_host.LastVideoDurationSeconds);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to start bubble count game");
                if (generation == _generation) OnSkipped(retry);
            }
            return true;
        }

        /// <summary>What a key does to a round, on the clip and on the answer card. During Lockdown Escape no longer ends
        /// a round that is not strict (owner, 2026-12-28). A panic key that Lockdown left on still works, Escape included.</summary>
        public static VideoKeyAction RoundKey(bool strict, string key, bool alt, bool panicEnabled, string? panicKey, bool panicListenerLive, bool lockdownActive)
        {
            if (lockdownActive && !strict && key == "Escape")
                return panicEnabled && key == panicKey ? VideoKeyAction.ForceStop : VideoKeyAction.Swallow;
            return MandatoryVideoScheduler.KeyAction(strict, key, alt, panicEnabled, panicKey, panicListenerLive, lockdownActive);
        }

        // WPF BubbleCountService.cs:644-703: an initial skip is silent; a failed retry ends the round.
        private void OnSkipped(bool retry)
        {
            if (!IsBusy) return;
            _retryCount = 0;
            Idle();
            if (retry) GameFailed?.Invoke();
        }

        /// <summary>WPF OnGameComplete.</summary>
        internal void OnComplete(bool success)
        {
            if (!IsBusy) return;   // panic got there first
            Remote.RemoteScreenFeed.CountEnded(success, _host.LastCorrectAnswer, _host.LastAnswer);   // WPF GameCompleted/GameFailed -> the remote preview
            var generation = ++_generation; // retire the clip callback before showing a message
            if (success)
            {
                _retryCount = 0;
                Idle();
                var now = _time.GetUtcNow();
                if (now - _lastXp >= XpCooldown)
                {
                    var xp = ScaleXpByDuration(100, _host.LastVideoDurationSeconds);
                    CoreProgression.AddXP(xp, "BubbleCount");
                    _lastXp = now;
                    Log.Information("Bubble count game completed! +{Xp} XP", xp);
                }
                CoreProgression.TrackBubbleCountCompleted();
                GameCompleted?.Invoke();
                return;
            }
            var s = CoreSettings.Current;
            if (!s.BubbleCountStrictLock)
            {
                _retryCount = 0;
                Idle();
                GameFailed?.Invoke();
                Log.Information("Bubble count game failed");
                return;
            }
            _retryCount++;
            if (_retryCount >= s.MercyAfterFails && s.MercySystemEnabled)   // #1145: 2..10, default 3
            {
                Log.Information("Bubble count mercy after {Retries} retries", _retryCount);
                _host.ShowMessage(CoreMods.AttentionCheckMercyMessage ?? "BAMBI GETS MERCY", 2500, () => { if (generation != _generation || !IsBusy) return; _retryCount = 0; Idle(); GameFailed?.Invoke(); });
                return;
            }
            Log.Information("Bubble count retry {Count} (mercy at {Mercy})", _retryCount, s.MercyAfterFails);
            _host.ShowMessage(CoreMods.BubbleCountRetryMessage ?? "WRONG!\nWATCH AGAIN", 2000, () =>
            {
                if (!IsBusy || generation != _generation) return;   // panic or replacement during the message
                ArmStuck(TimeSpan.FromMinutes(5));
                if (!Play(true, retry: true) && IsBusy && generation == _generation) { Log.Warning("BubbleCountService: No videos for retry, granting mercy"); _retryCount = 0; Idle(); GameFailed?.Invoke(); }
            });
        }

        private void ExtendStuck(double duration)
        {
            if (!double.IsFinite(duration) || duration < 0) return;
            ArmStuck(TimeSpan.FromSeconds(Math.Max(300, Math.Min(duration + 150, 4294967))));
        }

        private void ArmStuck(TimeSpan timeout)
        {
            Dispose(ref _stuck);
            _stuck = After(timeout, mine =>
            {
                if (!ReferenceEquals(mine, _stuck) || !IsBusy) return;
                ForceCleanup();
            });
        }

        private void SetEffectsHold(bool hold)
        {
            try { _host.SetEffectsHold(hold); }
            catch (Exception ex) { Log.Warning(ex, "BubbleCountService: effects hold failed"); }
        }

        private void Idle(bool resumeFlashes = true, bool cleanupTemps = true)
        {
            Dispose(ref _stuck);
            _generation++; // invalidate callbacks from a closed round
            IsBusy = false;
            if (HoldsEffects)
            {
                HoldsEffects = false;
                SetEffectsHold(false);
                if (_heldFlashes && resumeFlashes && CoreEngine.IsRunning && CoreSettings.Current.FlashEnabled)
                    CoreFlash.Start();
                _heldFlashes = false;
            }
            CoreBubbles.Resume();
            if (cleanupTemps && !IsRunning) PackVideos?.CleanupTemps();
            try { _host.InteractionEnded(); }
            catch (Exception ex) { Log.Debug(ex, "BubbleCountService: interaction end notice failed"); }
        }

        /// <summary>WPF BubbleCountService.RefreshVideosPath (BubbleCountService.cs:986): drop both
        /// local and pack dealt pools and sweep decrypted temps so the next game re-reads disk.</summary>
        public void RefreshVideosPath()
        {
            _queue = new Queue<string>();
            _local?.Clear();
            if (IsRunning) WarmLibrary();
            PackVideos?.ResetShuffle();
            PackVideos?.CleanupTemps();
        }

        /// <summary>WPF BubbleCountService.ReloadAssets (BubbleCountService.cs:1000): drop the dealt
        /// queues and sweep temps so the next game re-reads the enabled library (#130).</summary>
        public void ReloadAssets() => RefreshVideosPath();

        internal string? PickNext()
        {
            if (_queue.Count == 0)
            {
                var ready = _local == null ? _library() : _local.Take()?.Clips ?? Array.Empty<string>();
                _queue = new Queue<string>(ready.OrderBy(_ => _random.Next()));
            }
            if (_queue.Count <= 3) WarmLibrary();
            // WPF GetNextVideo (BubbleCountService.cs:684-720): pack clips join, weighted by count; a
            // failed decrypt falls through to a local clip.
            if (PackVideos?.TryDraw(_queue.Count, remaining: true) is { } pack) return pack;
            return _queue.Count > 0 ? _queue.Dequeue() : null;
        }

        /// <summary>The content-pack clips mixed in (WPF _packVideos); null = local only.</summary>
        public PackMediaPool? PackVideos { get; set; }

        private ITimer After(TimeSpan due, Action<ITimer?> tick)
        {
            ITimer? created = null;
            created = _time.CreateTimer(_ => { var mine = created; CoreDispatch.Post(() => tick(mine)); },
                null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            created.Change(due, Timeout.InfiniteTimeSpan);
            return created;
        }

        private static void Dispose(ref ITimer? timer)
        {
            var t = timer;
            timer = null;
            t?.Dispose();
        }
    }
}
