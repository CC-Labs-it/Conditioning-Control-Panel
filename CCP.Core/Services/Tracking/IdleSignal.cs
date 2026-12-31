using System;

namespace ConditioningControlPanel.Services
{
    /// <summary>
    /// What the head's activity tracker (WPF <c>Services/Tracking/ActivityTracker.cs</c>: idle after 180 s with no
    /// keyboard or mouse input, checked every 10 s) offers its listeners: the current state and the flip.
    /// </summary>
    public interface IIdleSource
    {
        /// <summary>No input for the idle threshold, as of the tracker's last check.</summary>
        bool IsIdle { get; }

        /// <summary>Raised when <see cref="IsIdle"/> flips; true when the player became idle (WPF ActivityTracker.IdleStateChanged).</summary>
        event EventHandler<bool>? IdleStateChanged;
    }

    /// <summary>
    /// The one place a listener (the IdleStateChanged bark today) hears the tracker, whichever order the two start in:
    /// the head sets <see cref="Source"/> once its tracker runs, and every listener subscribes here, never to the tracker.
    /// </summary>
    public static class IdleSignal
    {
        private static readonly object Gate = new();
        private static IIdleSource? _source;

        /// <summary>WPF App.ActivityTracker: null until the head starts one, as WPF's.</summary>
        public static IIdleSource? Source
        {
            get { lock (Gate) return _source; }
            set
            {
                lock (Gate)
                {
                    if (ReferenceEquals(_source, value)) return;
                    if (_source != null) _source.IdleStateChanged -= Relay;
                    _source = value;
                    if (value != null) value.IdleStateChanged += Relay;
                }
            }
        }

        /// <summary>The source's flips, relayed on the thread that raised them.</summary>
        public static event EventHandler<bool>? IdleStateChanged;

        private static void Relay(object? sender, bool idle) => IdleStateChanged?.Invoke(sender, idle);
    }
}
