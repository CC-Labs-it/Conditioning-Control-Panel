using System;
using System.Collections.Generic;
using System.Threading;
using Serilog;

namespace ConditioningControlPanel.Services
{
    /// <summary>
    /// Keeps fullscreen interactions (videos, bubble counts, lock cards, pop quizzes, web videos) from
    /// overlapping: one holds the slot, later ones wait in FIFO order and start the moment it completes
    /// (WPF Services/UI/InteractionQueueService.cs:12-300), with stuck-claim auto-recovery (:284-500).
    /// </summary>
    public sealed class InteractionQueueCoordinator
    {
        public enum InteractionType { Video, BubbleCount, LockCard, PopQuiz, WebVideo }

        private readonly Queue<(InteractionType Type, Action Trigger)> _queue = new();
        private readonly object _lock = new();
        private readonly Action<Action> _schedule;
        // Bumped on every claim and on ForceReset, so a dequeued trigger scheduled before a panic can tell it is stale.
        private long _claimId;
        private readonly TimeProvider _time;
        private ITimer? _stuckTimer;
        private DateTimeOffset _startedAt;

        private static readonly TimeSpan DefaultStuckTimeout = TimeSpan.FromMinutes(5);
        // WPF :38-47: user-paced cards renew while on screen up to 30 min; a UI that will not close is held at most 60 min.
        private static readonly TimeSpan UserPacedRenew = TimeSpan.FromMinutes(5);
        private const double UserPacedMaxMinutes = 30;
        private const double HeldSlotAbandonMinutes = 60;

        /// <param name="schedule">How a dequeued trigger or a stuck tick runs; defaults to a post to the head's UI thread
        /// that never runs inline (<see cref="PostNeverInline"/>).</param>
        public InteractionQueueCoordinator(Action<Action>? schedule = null, TimeProvider? time = null)
        {
            _schedule = schedule ?? PostNeverInline;
            _time = time ?? TimeProvider.System;
        }

        /// <summary>WPF InteractionQueueService.cs:212-236 BeginInvoke: CoreDispatch.Post runs in place on the UI thread
        /// (and with no head), so a Complete from a close handler would start the next fullscreen item inside Close().
        /// Hop off the caller first; the head's post then queues it on the UI thread.</summary>
        private static void PostNeverInline(Action action) => System.Threading.Tasks.Task.Run(() => CoreDispatch.Post(action));

        /// <summary>Head hook: tears down a stuck interaction's UI (WPF :457-474). Expected to call CompleteIfCurrent itself.</summary>
        public Action<InteractionType>? ForceCleanup { get; set; }

        /// <summary>Head hook: whether the type's fullscreen UI is still on screen (WPF :376-391, lock card and pop quiz only).</summary>
        public Func<InteractionType, bool>? UiStillOnScreen { get; set; }

        public InteractionType? CurrentInteraction { get; private set; }
        public bool IsBusy => CurrentInteraction.HasValue;
        public bool CanStart => !IsBusy;
        public int QueuedCount { get { lock (_lock) return _queue.Count; } }

        /// <summary>Starts now and returns true when idle; otherwise queues (one pending per type) or discards.</summary>
        public bool TryStart(InteractionType type, Action triggerAction, bool queue = true)
        {
            lock (_lock)
            {
                if (!IsBusy)
                {
                    CurrentInteraction = type;
                    _claimId++;
                    _startedAt = _time.GetUtcNow();
                    ArmStuckLocked(DefaultStuckTimeout);
                    Log.Information("InteractionQueue: Starting {Type}", type);
                    triggerAction();
                    return true;
                }
                if (!queue)
                {
                    Log.Debug("InteractionQueue: Discarded {Type} (busy with {Current})", type, CurrentInteraction);
                    return false;
                }
                foreach (var item in _queue)
                    if (item.Type == type) return false;   // WPF :108-121: one pending item per type
                _queue.Enqueue((type, triggerAction));
                Log.Information("InteractionQueue: Queued {Type} (queue size: {Count})", type, _queue.Count);
                return false;
            }
        }

        /// <summary>Releases the slot (even on a type mismatch, to unstick it) and starts the next queued item.</summary>
        public void Complete(InteractionType type) => Release(type, onlyIfCurrent: false);

        /// <summary>Releases only when <paramref name="type"/> holds the slot; safe from teardown paths.</summary>
        public bool CompleteIfCurrent(InteractionType type) => Release(type, onlyIfCurrent: true);

        private bool Release(InteractionType type, bool onlyIfCurrent, long? expectedClaim = null)
        {
            Action? run;
            lock (_lock)
            {
                if (expectedClaim.HasValue && _claimId != expectedClaim.Value) return false;
                if (CurrentInteraction != type && (onlyIfCurrent || !CurrentInteraction.HasValue)) return false;
                Log.Information("InteractionQueue: Completed {Type}", type);
                CurrentInteraction = null;
                DisposeStuckLocked();
                if (_queue.Count == 0) return true;
                var next = _queue.Dequeue();
                CurrentInteraction = next.Type;
                var claim = ++_claimId;
                _startedAt = _time.GetUtcNow();
                ArmStuckLocked(DefaultStuckTimeout);
                run = () =>
                {
                    lock (_lock) if (_claimId != claim) return;   // panic reset since dequeue: stricter than WPF
                    next.Trigger();
                };
            }
            // Never inline under the lock: Complete is called from window close handlers (WPF :212-220).
            try { _schedule(run); }
            catch (Exception ex) { Log.Debug("InteractionQueue: trigger dispatch failed: {Error}", ex.Message); }
            return true;
        }

        /// <summary>Panic: clears the slot and the queue, disarms the stuck timer and retires any trigger already dispatched.</summary>
        public void ForceReset()
        {
            lock (_lock)
            {
                CurrentInteraction = null;
                _queue.Clear();
                _claimId++;
                DisposeStuckLocked();   // stricter than WPF :246-257, which leaves the timer to find an empty slot
            }
        }

        /// <summary>Restarts the stuck timer for a known duration plus 30 s, at least 5 min (WPF :284-302).
        /// Pass <paramref name="onlyIf"/> so a report for one interaction never stretches another's window.</summary>
        public void ExtendTimeout(double durationSeconds, InteractionType? onlyIf = null)
        {
            if (!double.IsFinite(durationSeconds)) return;
            lock (_lock)
            {
                if (!CurrentInteraction.HasValue || (onlyIf.HasValue && CurrentInteraction != onlyIf)) return;
                var minutes = Math.Clamp((durationSeconds + 30) / 60.0, DefaultStuckTimeout.TotalMinutes, 40000);   // ITimer caps near 49 days
                ArmStuckLocked(TimeSpan.FromMinutes(minutes));
                Log.Debug("InteractionQueue: Extended stuck timeout to {Duration:F1} min for {Type}", minutes, CurrentInteraction);
            }
        }

        private void ArmStuckLocked(TimeSpan timeout)
        {
            DisposeStuckLocked();
            ITimer? created = null;
            created = _time.CreateTimer(_ =>
            {
                var mine = created;
                try { _schedule(() => OnStuckTick(mine)); }
                catch (Exception ex) { Log.Debug("InteractionQueue: stuck tick dispatch failed: {Error}", ex.Message); }
            }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _stuckTimer = created;
            created.Change(timeout, Timeout.InfiniteTimeSpan);
        }

        private void DisposeStuckLocked()
        {
            var t = _stuckTimer;
            _stuckTimer = null;
            t?.Dispose();
        }

        private bool UiOnScreen(InteractionType type)
        {
            if (type is not (InteractionType.LockCard or InteractionType.PopQuiz)) return false;
            try { return UiStillOnScreen?.Invoke(type) ?? false; }
            catch { return false; }
        }

        private void RenewIfClaim(InteractionType type, long claim, TimeSpan timeout)
        {
            lock (_lock)
                if (CurrentInteraction == type && _claimId == claim) ArmStuckLocked(timeout);
        }

        /// <summary>WPF :404-499: renew a user-paced card still on screen, otherwise tear down outside the lock and
        /// release only this exact claim, holding it while its UI refuses to close.</summary>
        private void OnStuckTick(ITimer? mine)
        {
            InteractionType type;
            long claim;
            double activeMinutes;
            lock (_lock)
            {
                if (mine is null || !ReferenceEquals(mine, _stuckTimer) || !CurrentInteraction.HasValue) return;   // stale timer
                DisposeStuckLocked();
                type = CurrentInteraction.Value;
                claim = _claimId;
                activeMinutes = (_time.GetUtcNow() - _startedAt).TotalMinutes;
            }

            if ((type is InteractionType.LockCard or InteractionType.PopQuiz) && activeMinutes < UserPacedMaxMinutes && UiOnScreen(type))
            {
                RenewIfClaim(type, claim, UserPacedRenew);
                return;
            }

            Log.Warning("InteractionQueue: Stuck {Type} after {Duration:F1} min, auto-recovering", type, activeMinutes);
            try { ForceCleanup?.Invoke(type); }
            catch (Exception ex) { Log.Debug("InteractionQueue: Failed to force-cleanup stuck {Type}: {Error}", type, ex.Message); }
            finally
            {
                if (UiOnScreen(type) && activeMinutes < HeldSlotAbandonMinutes)
                {
                    Log.Warning("InteractionQueue: {Type} UI still on screen after force-cleanup, holding the slot", type);
                    RenewIfClaim(type, claim, DefaultStuckTimeout);
                }
                else Release(type, onlyIfCurrent: true, expectedClaim: claim);
            }
        }

        /// <summary>Drops queued items without touching the current one.</summary>
        public void ClearQueue()
        {
            lock (_lock) _queue.Clear();
        }
    }
}
