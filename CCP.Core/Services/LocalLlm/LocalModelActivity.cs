using System;
using System.Threading;
using Serilog;

namespace ConditioningControlPanel.Services.LocalLlm
{
    /// <summary>"A local model is writing", counted over overlapping replies and safe from any thread.
    /// A transport holds <see cref="Begin"/> for one reply; heads pause heavy work while <see cref="IsWriting"/>.</summary>
    public sealed class LocalModelActivity
    {
        /// <summary>One pause never lasts longer, so a stuck model cannot hold the listeners off for good.</summary>
        public static readonly TimeSpan MaxPause = TimeSpan.FromMinutes(2);

        public static LocalModelActivity Shared { get; } = new();

        private readonly object _gate = new();
        private readonly TimeProvider _time;
        private ITimer? _limit;
        private int _open;
        private int _pause;

        public LocalModelActivity(TimeProvider? time = null) => _time = time ?? TimeProvider.System;

        public bool IsWriting => Volatile.Read(ref _open) > 0;

        /// <summary>Raised on the thread that caused the change. Two changes can arrive out of order:
        /// read <see cref="IsWriting"/> under the listener's own lock.</summary>
        public event Action? Changed;

        /// <summary>Dispose the result when the reply ends, fails or is cancelled.</summary>
        public IDisposable Begin()
        {
            int pause;
            bool started;
            lock (_gate)
            {
                started = _open++ == 0;
                if (started) _pause++;
                pause = _pause;
                if (started) _limit = _time.CreateTimer(_ => End(pause, all: true), null, MaxPause, Timeout.InfiniteTimeSpan);
            }
            if (started) RaiseChanged();
            return new Scope(this, pause);
        }

        // The pause number keeps a reply that outlived the limit from ending a later pause.
        private void End(int pause, bool all)
        {
            lock (_gate)
            {
                if (pause != _pause || _open == 0) return;
                _open = all ? 0 : _open - 1;
                if (_open > 0) return;
                _limit?.Dispose();
                _limit = null;
            }
            if (all) Log.Warning("Local model still writing after {Limit}: resuming paused work", MaxPause);
            RaiseChanged();
        }

        // A listener must never break the reply that triggered it.
        private void RaiseChanged()
        {
            try { Changed?.Invoke(); }
            catch (Exception ex) { Log.Warning(ex, "Local model activity listener failed"); }
        }

        private sealed class Scope(LocalModelActivity owner, int pause) : IDisposable
        {
            private int _ended;
            public void Dispose()
            {
                if (Interlocked.Exchange(ref _ended, 1) == 0) owner.End(pause, all: false);
            }
        }
    }
}
