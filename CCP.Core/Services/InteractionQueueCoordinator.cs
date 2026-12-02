using System;
using System.Collections.Generic;
using Serilog;

namespace ConditioningControlPanel.Services
{
    /// <summary>
    /// Keeps fullscreen interactions (videos, bubble counts, lock cards, pop quizzes, web videos) from
    /// overlapping: one holds the slot, later ones wait in FIFO order and start the moment it completes
    /// (WPF Services/UI/InteractionQueueService.cs:12-300). Stuck detection is not part of this type yet.
    /// </summary>
    public sealed class InteractionQueueCoordinator
    {
        public enum InteractionType { Video, BubbleCount, LockCard, PopQuiz, WebVideo }

        private readonly Queue<(InteractionType Type, Action Trigger)> _queue = new();
        private readonly object _lock = new();
        private readonly Action<Action> _schedule;
        // Bumped on every claim and on ForceReset, so a dequeued trigger scheduled before a panic can tell it is stale.
        private long _claimId;
        private long? _recoveringClaim;

        /// <param name="schedule">How a dequeued trigger runs; defaults to a post to the head's UI thread.</param>
        public InteractionQueueCoordinator(Action<Action>? schedule = null) => _schedule = schedule ?? CoreDispatch.Post;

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
                if (_recoveringClaim == _claimId) return false;
                if (CurrentInteraction != type && (onlyIfCurrent || !CurrentInteraction.HasValue)) return false;
                Log.Information("InteractionQueue: Completed {Type}", type);
                CurrentInteraction = null;
                if (_queue.Count == 0) return true;
                var next = _queue.Dequeue();
                CurrentInteraction = next.Type;
                var claim = ++_claimId;
                run = () =>
                {
                    lock (_lock) if (_claimId != claim) return;   // panic reset since dequeue: stricter than WPF
                    next.Trigger();
                };
            }
            // Never inline under the lock: Complete is called from window close handlers (WPF :206-213).
            try { _schedule(run); }
            catch (Exception ex) { Log.Debug("InteractionQueue: trigger dispatch failed: {Error}", ex.Message); }
            return true;
        }

        /// <summary>Panic: clears the slot and the queue, and retires any trigger already dispatched.</summary>
        public void ForceReset()
        {
            lock (_lock)
            {
                CurrentInteraction = null;
                _recoveringClaim = null;
                _queue.Clear();
                _claimId++;
            }
        }

        /// <summary>Runs a stuck claim's cleanup before releasing it. A visible UI retains its slot.</summary>
        public void RecoverStuck(Action<InteractionType> cleanup, Func<InteractionType, bool> uiStillVisible)
        {
            InteractionType type;
            long claim;
            lock (_lock)
            {
                if (!CurrentInteraction.HasValue || _recoveringClaim.HasValue) return;
                type = CurrentInteraction.Value;
                claim = _claimId;
                _recoveringClaim = claim;
            }
            var visible = true;
            try { cleanup(type); }
            catch (Exception ex) { Log.Debug("InteractionQueue: cleanup failed: {Error}", ex.Message); }
            finally
            {
                try { visible = uiStillVisible(type); }
                catch (Exception ex) { Log.Debug("InteractionQueue: visibility probe failed: {Error}", ex.Message); }
                lock (_lock)
                {
                    if (_recoveringClaim == claim) _recoveringClaim = null;
                }
                if (!visible) Release(type, onlyIfCurrent: true, expectedClaim: claim);
            }
        }

        /// <summary>Drops queued items without touching the current one.</summary>
        public void ClearQueue()
        {
            lock (_lock) _queue.Clear();
        }
    }
}
