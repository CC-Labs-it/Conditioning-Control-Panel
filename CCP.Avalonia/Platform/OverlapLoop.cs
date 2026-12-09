using System;
using System.Collections.Generic;
using System.Threading;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform
{
    /// <summary>One copy of a looping clip: a LibVLC player of its own, so its level is its own gain,
    /// never the process-wide LibVLC volume.</summary>
    internal interface ILoopCopy : IDisposable
    {
        double Volume { set; }
        /// <summary>Raised once with the clip length in ms (0 when unknown) when the copy starts playing.</summary>
        Action<long>? Started { set; }
        bool Failed { get; }
        bool Play();
        void SetPaused(bool paused);
    }

    /// <summary>
    /// WPF MindWipeService.cs:54-66, 284-345 (the loop's two-player crossfade): copies of one clip, each started
    /// <see cref="OverlapMs"/> before the previous one ends, both at the loop's gain through the overlap, the outgoing
    /// copy retiring at its own end. LibVLC's own <c>:input-repeat</c> reopened the input and left a measured 64 ms
    /// of silence at every restart. Ends (onEnded) when a copy fails and nothing else is playing.
    /// </summary>
    internal sealed class OverlapLoop : LibVlcAudio.IPausableVoice, MindWipePlayer.ILoopVoice
    {
        /// <summary>WPF CROSSFADE_OVERLAP_SECONDS = 0.12.</summary>
        internal const int OverlapMs = 120;
        private readonly Func<Action, ILoopCopy> _newCopy;
        private readonly Action _onEnded;
        private readonly TimeProvider _time;
        private readonly object _gate = new();
        private readonly List<ILoopCopy> _live = new();
        private ITimer? _next;
        private long _scheduledAt, _remainingMs;
        private int _timerGeneration;
        private bool _done, _paused, _restartPending;
        private double _vol;

        /// <param name="newCopy">Builds one copy; the action is its end (EndReached, an error, or its disposal).</param>
        internal OverlapLoop(Func<Action, ILoopCopy> newCopy, Action onEnded, TimeProvider? time = null)
        {
            _newCopy = newCopy;
            _onEnded = onEnded;
            _time = time ?? TimeProvider.System;
        }

        internal int LiveCopies { get { lock (_gate) return _live.Count; } }

        public double Volume { set { lock (_gate) { _vol = value; foreach (var v in _live) v.Volume = value; } } }

        private Action? _boundary;
        /// <summary>Raised as each next copy starts (WPF CrossfadeTimer_Tick, where Clean Slate is checked).</summary>
        public Action? Boundary { set { lock (_gate) _boundary = value; } }
        private void FireBoundary() { Action? b; lock (_gate) b = _boundary; Fire(b); }

        public bool Start()
        {
            lock (_gate)
            {
                if (_done) return false;
                if (_paused) { _restartPending = true; return true; }
                _restartPending = false;
                ILoopCopy v = null!;
                // The shared engine can be mid-rebuild or fail it; the next copy's start retries.
                try { v = _newCopy(() => Retire(v)); }
                catch (Exception ex) { Log.Debug(ex, "[Audio] loop copy"); return false; }
                v.Volume = _vol;
                v.Started = Schedule;
                _live.Add(v);
                LibVlcAudio.BeforeLoopPlay?.Invoke();
                return v.Play();
            }
        }

        private void Schedule(long lengthMs)
        {
            if (lengthMs <= 0) return;
            lock (_gate)
            {
                if (_done) return;
                CancelTimer();
                // WPF :328-332: never sooner than 100 ms.
                _remainingMs = Math.Max(100, lengthMs - OverlapMs);
                if (!_paused) ArmTimer();
            }
        }

        // _gate protects the timer generation: an already queued callback cannot start a
        // second copy after pause, resume or disposal.
        private void CancelTimer()
        {
            _timerGeneration++;
            _next?.Dispose();
            _next = null;
        }

        private void ArmTimer()
        {
            var generation = ++_timerGeneration;
            _scheduledAt = _time.GetTimestamp();
            _next = _time.CreateTimer(_ =>
            {
                lock (_gate)
                {
                    if (_done || _paused || generation != _timerGeneration) return;
                    _next?.Dispose();
                    _next = null;
                    _remainingMs = 0;
                }
                FireBoundary();
                Start();
            }, null, TimeSpan.FromMilliseconds(_remainingMs), Timeout.InfiniteTimeSpan);
        }

        public void SetPaused(bool paused)
        {
            ILoopCopy[] live;
            bool restart;
            lock (_gate)
            {
                if (_done || _paused == paused) return;
                _paused = paused;
                if (paused && _next != null)
                {
                    _remainingMs = Math.Max(1, _remainingMs - (long)_time.GetElapsedTime(_scheduledAt).TotalMilliseconds);
                    CancelTimer();
                }
                restart = !paused && _restartPending;
                if (!paused && !restart && _remainingMs > 0) ArmTimer();
                if (restart) { CancelTimer(); _remainingMs = 0; _restartPending = false; }
                live = _live.ToArray();
            }
            foreach (var v in live) v.SetPaused(paused);
            if (restart && !Start()) { lock (_gate) _done = true; Fire(_onEnded); }
        }

        private void Retire(ILoopCopy v)
        {
            bool restart = false, dead = false;
            lock (_gate)
            {
                _live.Remove(v);
                if (_done || _live.Count > 0) return;
                if (v.Failed) dead = _done = true;
                else if (_paused) _restartPending = true;
                else { CancelTimer(); _remainingMs = 0; restart = true; }
            }
            if (dead) { Fire(_onEnded); return; }
            if (restart) FireBoundary();
            if (restart && !Start()) { lock (_gate) _done = true; Fire(_onEnded); }
        }

        public void Dispose()
        {
            ILoopCopy[] live;
            lock (_gate) { _done = true; CancelTimer(); live = _live.ToArray(); _live.Clear(); }
            foreach (var v in live) v.Dispose();
            Fire(_onEnded);
        }

        private static void Fire(Action? a) { try { a?.Invoke(); } catch { } }
    }
}
