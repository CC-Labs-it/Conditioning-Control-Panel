using System;
using System.Collections.Generic;
using System.Threading;
using Serilog;

namespace ConditioningControlPanel.Services
{
    /// <summary>
    /// The ONE shared interaction queue of the Avalonia head (WPF Services/UI/InteractionQueueService.cs): a lock card,
    /// a pop quiz, a mandatory video, a web video and a Bubble Count game never share the screen. One holds it, later
    /// ones wait first in, first out with at most one pending item per type (WPF :105-119), and the next starts as soon
    /// as the holder ends (WPF :199-211), never inline inside the call that ended it (WPF :215-221).
    ///
    /// <para>What holds the screen is read from the head (<see cref="Holds"/>: the card, quiz, clip, game or web video
    /// really being up) instead of a claim each feature must remember to hand back. WPF's slot is that claim, and the
    /// 5-minute stuck detector (WPF :404-499) exists mostly to free claims nobody released; here a claim cannot outlive
    /// its window, so that backstop reduces to the one rule a player sees: a lock card or pop quiz still on screen after
    /// 30 minutes is force-closed (WPF :38-47, :427-438), held at most 60 minutes if it will not close (:482-491).
    /// Videos and games keep their own guards (overrun, fallback length, bubble-count stuck timer).</para>
    /// </summary>
    public sealed class InteractionQueueCoordinator
    {
        public enum InteractionType { Video, BubbleCount, LockCard, PopQuiz, WebVideo }

        /// <summary>The head's queue (App seeds <see cref="Holds"/>, <see cref="ResetHook"/> and the cleanup hooks).</summary>
        public static InteractionQueueCoordinator Shared { get; } = new();

        /// <summary>How often a waiting item re-reads the screen when nobody reported an end (an end path that does
        /// not call <see cref="Complete"/> still frees the queue within this).</summary>
        public static readonly TimeSpan Poll = TimeSpan.FromSeconds(1);

        // Order in which CurrentInteraction names the holder when two surfaces are up at once (a mercy card over a game).
        private static readonly InteractionType[] Order =
            { InteractionType.LockCard, InteractionType.PopQuiz, InteractionType.Video, InteractionType.BubbleCount, InteractionType.WebVideo };

        private static readonly TimeSpan DefaultStuckTimeout = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan UserPacedRenew = TimeSpan.FromMinutes(5);
        private const double UserPacedMaxMinutes = 30;
        private const double HeldSlotAbandonMinutes = 60;

        private readonly Queue<(InteractionType Type, Action Trigger)> _queue = new();
        private readonly object _lock = new();
        private Action<Action> _schedule;
        private readonly TimeProvider _time;
        private ITimer? _poll, _stuck;
        private InteractionType _stuckType;
        private DateTimeOffset _stuckSince;
        // Bumped by ForceReset: a dequeued trigger or a poll scheduled before a panic is stale.
        private long _generation;
        private int _replaying;

        /// <param name="schedule">How a pump or a stuck tick runs; defaults to a post to the head's UI thread that never
        /// runs inline (<see cref="PostNeverInline"/>).</param>
        public InteractionQueueCoordinator(Action<Action>? schedule = null, TimeProvider? time = null)
        {
            _schedule = schedule ?? PostNeverInline;
            _time = time ?? TimeProvider.System;
        }

        /// <summary>WPF :215-241 BeginInvoke: CoreDispatch.Post runs in place on the UI thread (and with no head), so a
        /// Complete from a close handler would start the next fullscreen item inside Close(). Hop off the caller first.</summary>
        private static void PostNeverInline(Action action) => System.Threading.Tasks.Task.Run(() => CoreDispatch.Post(action));

        /// <summary>Head: how a pump, a poll or a watch tick reaches the UI thread. Must never run inline.</summary>
        public Action<Action> Scheduler { get => _schedule; set => _schedule = value ?? PostNeverInline; }

        /// <summary>Head: whether this type's surface is up right now (the slot).</summary>
        public Func<InteractionType, bool>? Holds { get; set; }

        /// <summary>Head: what <see cref="ForceReset"/> frees beside the queue. WPF ForceReset nulls the slot, and the
        /// only slot this head records rather than reads is the web-video claim.</summary>
        public Action? ResetHook { get; set; }

        /// <summary>Head: tears down a lock card or pop quiz that outstayed 30 minutes (WPF :465-470).</summary>
        public Action<InteractionType>? ForceCleanup { get; set; }

        /// <summary>WPF CurrentInteraction: the surface holding the screen, else null.</summary>
        public InteractionType? CurrentInteraction
        {
            get
            {
                foreach (var type in Order) if (IsUp(type)) return type;
                return null;
            }
        }

        /// <summary>A trigger this queue admitted is running: its own re-check must not queue it again (WPF's dequeued
        /// trigger finds <c>CurrentInteraction == itself</c> and proceeds).</summary>
        public bool IsReplaying => Volatile.Read(ref _replaying) > 0;

        /// <summary>True inside <see cref="RunUnqueued{T}"/>: a forced start (Test Video after its reset prompt) that
        /// WPF runs on an emptied slot, so surfaces that read the slot ignore what the reset deliberately kept.</summary>
        public bool ForcedRun { get; private set; }

        /// <summary>WPF IsBusy: something holds the screen or waits for it. Never true for an admitted trigger.</summary>
        public bool IsBusy => !IsReplaying && (QueuedCount > 0 || CurrentInteraction.HasValue);

        public bool CanStart => !IsBusy;

        public int QueuedCount { get { lock (_lock) return _queue.Count; } }

        /// <summary>The oldest waiting type, else null.</summary>
        public InteractionType? FirstQueued { get { lock (_lock) return _queue.Count == 0 ? null : _queue.Peek().Type; } }

        public bool IsQueued(InteractionType type)
        {
            lock (_lock) foreach (var item in _queue) if (item.Type == type) return true;
            return false;
        }

        /// <summary>WPF TryStart: runs <paramref name="trigger"/> now and returns true when nothing holds or waits;
        /// otherwise queues it (one pending per type, a later duplicate is dropped) or, with <paramref name="queue"/>
        /// false, discards it. False means it did not start now.</summary>
        public bool TryStart(InteractionType type, Action trigger, bool queue = true)
        {
            if (!Defer(type, trigger, queue)) { Admit(type, trigger); return true; }
            return false;
        }

        /// <summary>The head-side form of <see cref="TryStart"/>: false when the caller may start now (it then runs
        /// itself), true when the request was queued or, with <paramref name="queue"/> false, discarded.</summary>
        public bool Defer(InteractionType type, Action trigger, bool queue = true)
        {
            if (IsReplaying) return false;
            var holder = CurrentInteraction;
            lock (_lock)
            {
                if (holder == null && _queue.Count == 0) return false;
                if (!queue)
                {
                    Log.Debug("InteractionQueue: Discarded {Type} (busy with {Current})", type, (object?)holder ?? "queue");
                    return true;
                }
                foreach (var item in _queue)
                {
                    if (item.Type != type) continue;
                    Log.Information("InteractionQueue: {Type} already has a pending item queued - suppressing duplicate", type);
                    return true;
                }
                _queue.Enqueue((type, trigger));
                Log.Information("InteractionQueue: Queued {Type} behind {Current} (queue size: {Count})", type, (object?)holder ?? "queue", _queue.Count);
                ArmPollLocked();
            }
            return true;
        }

        /// <summary>Runs <paramref name="run"/> as an admitted trigger (no re-queue), the way WPF's dequeued trigger runs.</summary>
        public T RunAdmitted<T>(Func<T> run)
        {
            Interlocked.Increment(ref _replaying);
            try { return run(); }
            finally { Interlocked.Decrement(ref _replaying); }
        }

        // The first scan kept the slot. A request that arrived later must not jump the line.
        // If another surface actually took over, recheck the regular admission rules.
        internal bool ResumeAdmitted(Func<bool> resume)
            => CurrentInteraction.HasValue ? resume() : RunAdmitted(resume);

        /// <summary>A start the user forced through the reset prompt: admitted, and <see cref="ForcedRun"/> while it runs.</summary>
        public T RunUnqueued<T>(Func<T> run)
        {
            var was = ForcedRun;
            ForcedRun = true;
            try { return RunAdmitted(run); }
            finally { ForcedRun = was; }
        }

        /// <summary>WPF Complete: <paramref name="type"/> left the screen, so the next waiting item starts on the next
        /// dispatcher turn. Never inline (WPF :215-221). Ends the lock-card / quiz watch it held.</summary>
        public void Complete(InteractionType type)
        {
            lock (_lock)
            {
                if (_stuck != null && _stuckType == type) DisposeStuckLocked();
                if (_queue.Count == 0) return;
            }
            Schedule(Pump);
        }

        /// <summary>Starts the oldest waiting item when nothing holds the screen. Called by the poll and by
        /// <see cref="Complete"/>'s post; tests and the head may call it directly.</summary>
        public void Pump()
        {
            long generation;
            lock (_lock)
            {
                if (_queue.Count == 0) { DisposePollLocked(); return; }
                generation = _generation;
            }
            if (CurrentInteraction.HasValue) { lock (_lock) ArmPollLocked(); return; }
            (InteractionType Type, Action Trigger) next;
            lock (_lock)
            {
                if (generation != _generation || _queue.Count == 0) return;   // panic since this pump was scheduled
                next = _queue.Dequeue();
                if (_queue.Count == 0) DisposePollLocked();
                Log.Information("InteractionQueue: Starting queued {Type} (remaining: {Count})", next.Type, _queue.Count);
            }
            Admit(next.Type, next.Trigger);
        }

        /// <summary>WPF ForceReset (panic, every engine stop, remote stop, recalibration, Test Video's reset): the queue
        /// empties, a trigger already dequeued is retired, the watch stops, and <see cref="ResetHook"/> frees the web claim.</summary>
        public void ForceReset() => ForceReset(keepWatch: false);

        /// <summary>A Test Video reset can leave a strict card or a Lockdown interaction up.
        /// Keep that holder's existing timer and original start, without granting more time.</summary>
        public void ForceReset(bool keepWatch)
        {
            int dropped;
            lock (_lock)
            {
                dropped = _queue.Count;
                _queue.Clear();
                _generation++;
                DisposePollLocked();
                if (!keepWatch) DisposeStuckLocked();
            }
            try { ResetHook?.Invoke(); }
            catch (Exception ex) { Log.Debug("InteractionQueue: reset hook failed: {Error}", ex.Message); }
            Log.Information("InteractionQueue: Force reset ({Count} queued dropped)", dropped);
        }

        /// <summary>WPF ClearQueue: drops every waiting item, the holder stays.</summary>
        public void ClearQueue()
        {
            lock (_lock) { _queue.Clear(); DisposePollLocked(); }
        }

        /// <summary>Drops the waiting item of one type (a pop quiz whose feature stopped).</summary>
        public void Remove(InteractionType type)
        {
            lock (_lock)
            {
                if (_queue.Count == 0) return;
                var keep = _queue.ToArray();
                _queue.Clear();
                foreach (var item in keep) if (item.Type != type) _queue.Enqueue(item);
                if (_queue.Count == 0) DisposePollLocked();
            }
        }

        /// <summary>WPF's claim of a user-paced interaction (TryStart on show): arms the 30-minute watch for a lock card
        /// or pop quiz (WPF :38-47). Other types keep their own guards; for them this is a no-op.</summary>
        public void Began(InteractionType type)
        {
            if (type is not (InteractionType.LockCard or InteractionType.PopQuiz)) return;
            lock (_lock)
            {
                _stuckType = type;
                _stuckSince = _time.GetUtcNow();
                ArmStuckLocked(DefaultStuckTimeout);
            }
        }

        private void Admit(InteractionType type, Action trigger)
        {
            Log.Information("InteractionQueue: Starting {Type}", type);
            Interlocked.Increment(ref _replaying);
            try { trigger(); }
            catch (Exception ex) { Log.Error(ex, "InteractionQueue: {Type} trigger failed", type); }
            finally { Interlocked.Decrement(ref _replaying); }
        }

        private bool IsUp(InteractionType type)
        {
            try { return Holds?.Invoke(type) == true; }
            catch { return false; }
        }

        private void Schedule(Action action)
        {
            try { _schedule(action); }
            catch (Exception ex) { Log.Debug("InteractionQueue: dispatch failed: {Error}", ex.Message); }
        }

        private void ArmPollLocked()
        {
            if (_poll != null) return;
            ITimer? created = null;
            created = _time.CreateTimer(_ =>
            {
                var mine = created;
                Schedule(() =>
                {
                    lock (_lock) { if (!ReferenceEquals(mine, _poll)) return; DisposePollLocked(); }
                    Pump();
                });
            }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _poll = created;
            created.Change(Poll, Timeout.InfiniteTimeSpan);
        }

        private void DisposePollLocked() { var t = _poll; _poll = null; t?.Dispose(); }

        private void ArmStuckLocked(TimeSpan timeout)
        {
            DisposeStuckLocked();
            ITimer? created = null;
            created = _time.CreateTimer(_ => { var mine = created; Schedule(() => OnStuckTick(mine)); },
                null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _stuck = created;
            created.Change(timeout, Timeout.InfiniteTimeSpan);
        }

        private void DisposeStuckLocked() { var t = _stuck; _stuck = null; t?.Dispose(); }

        /// <summary>WPF :404-499 for the user-paced types: renew while on screen up to 30 minutes, then force-close, and
        /// keep watching (at most 60 minutes) a surface that refuses to close.</summary>
        private void OnStuckTick(ITimer? mine)
        {
            InteractionType type;
            double minutes;
            lock (_lock)
            {
                if (mine is null || !ReferenceEquals(mine, _stuck)) return;   // stale: completed, reset or re-armed
                type = _stuckType;
                minutes = (_time.GetUtcNow() - _stuckSince).TotalMinutes;
            }
            if (!IsUp(type)) { lock (_lock) if (ReferenceEquals(mine, _stuck)) DisposeStuckLocked(); return; }
            if (minutes < UserPacedMaxMinutes)
            {
                lock (_lock) if (ReferenceEquals(mine, _stuck)) ArmStuckLocked(UserPacedRenew);
                return;
            }
            Log.Warning("InteractionQueue: {Type} still on screen after {Minutes:F1} min, force-closing it", type, minutes);
            try { ForceCleanup?.Invoke(type); }
            catch (Exception ex) { Log.Debug("InteractionQueue: Failed to force-cleanup {Type}: {Error}", type, ex.Message); }
            var stillUp = IsUp(type);   // read outside the lock: the head's probe may hop to the UI thread
            lock (_lock)
            {
                if (!ReferenceEquals(mine, _stuck)) return;   // the cleanup completed it or a panic reset the queue
                if (stillUp && minutes < HeldSlotAbandonMinutes) { ArmStuckLocked(DefaultStuckTimeout); return; }
                DisposeStuckLocked();
            }
            Schedule(Pump);
        }
    }
}
