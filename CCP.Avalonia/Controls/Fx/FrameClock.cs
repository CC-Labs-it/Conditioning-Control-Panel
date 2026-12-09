using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Motion;

namespace ConditioningControlPanel.Avalonia.Controls.Fx
{
    /// <summary>
    /// Where frame callbacks come from. The live one is <see cref="TopLevelFrameSource"/>
    /// (Avalonia's own animation frame, one per composed frame); tests inject a fake and step it.
    /// The timestamp handed to a subscriber is the frame's render time.
    /// </summary>
    public interface IFrameSource
    {
        void Subscribe(Action<TimeSpan> onFrame);
        void Unsubscribe(Action<TimeSpan> onFrame);
    }

    /// <summary>
    /// IMPORTED from trunk (614a56560, 073afa0aa, a59d831c2; CCP_FRAME_STATS dropped). PORTED from
    /// ConditioningControlPanel/Controls/FrameClock.cs (perf pass, 2026-10-07).
    ///
    /// <para>A frame-locked replacement for a DispatcherTimer driving an effect. WPF ticked from
    /// CompositionTarget.Rendering; the Avalonia twin rides <see cref="TopLevel.RequestAnimationFrame"/>
    /// through one shared <see cref="TopLevelFrameSource"/> per window, so every tick lands right
    /// before a frame is composed, and it skips whole frames to hold <see cref="Interval"/>: at
    /// 30 fps on a 60 Hz screen that is exactly every second frame, where a free-running 33 ms timer
    /// drifts against the refresh and shows as an uneven step (judder) however fast the PC is.</para>
    ///
    /// <para>Same surface as the timer it replaces: Interval, IsEnabled, Start, Stop, Tick. The
    /// window's frame request stops as soon as no clock listens, so a parked effect costs nothing.</para>
    ///
    /// <para>Off a window (owner not attached yet, or no owner given) it falls back to a 16 ms
    /// dispatcher pump: still ticks, never frame-locked. Everything that matters starts its clock
    /// from Loaded, so the fallback is a safety net, not a path.</para>
    /// </summary>
    public sealed class FrameClock
    {
        private readonly FrameGate _gate = new();
        private readonly Visual? _owner;
        private readonly IFrameSource? _injected;
        private IFrameSource? _source;
        private readonly Action<TimeSpan> _onFrame;

        /// <summary>A clock that finds its window from <paramref name="owner"/> at every Start.</summary>
        public FrameClock(Visual owner) : this() => _owner = owner;

        /// <summary>A clock on an explicit frame source (tests, benches).</summary>
        public FrameClock(IFrameSource source) : this() => _injected = source;

        private FrameClock() => _onFrame = OnFrame;

        public TimeSpan Interval
        {
            get => _gate.Interval;
            set => _gate.Interval = value;
        }

        public bool IsEnabled { get; private set; }

        public event EventHandler? Tick;

        /// <summary>The visual this clock was made for (CCP_FRAME_STATS names the running clocks by it).</summary>
        internal Visual? Owner => _owner;

        /// <summary>True when the last Start found a window to lock to (tests, bench).</summary>
        internal bool IsFrameLocked => _source is TopLevelFrameSource;

        public void Start()
        {
            if (IsEnabled) return;
            IsEnabled = true;
            _gate.Reset();
            _source = _injected ?? Resolve();
            _source.Subscribe(_onFrame);
        }

        public void Stop()
        {
            if (!IsEnabled) return;
            IsEnabled = false;
            _source?.Unsubscribe(_onFrame);
            _source = null;
        }

        private IFrameSource Resolve()
        {
            var top = _owner == null ? null : TopLevel.GetTopLevel(_owner);
            // The first frame-locked effect on a window asks which Skia backend draws it (lane perf).
            if (top != null) Platform.SoftwareRender.Probe(top);
            return top != null ? TopLevelFrameSource.For(top) : DispatcherFrameSource.Shared;
        }

        private void OnFrame(TimeSpan now)
        {
            if (!IsEnabled) return;
            if (_source is TopLevelFrameSource src && src.Gated(this)) return;
            bool due = _source is TopLevelFrameSource top ? top.BeatDue(_gate, now) : _gate.Due(now);
            if (!due) return;
            Tick?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// One per window: asks the window for the next animation frame while anybody listens, and
    /// fans the frame out to every subscribed <see cref="FrameClock"/>. The request is one-shot in
    /// Avalonia, so it is re-armed after each frame only while the list is not empty: the last
    /// Unsubscribe lets the window go idle.
    /// </summary>
    public sealed class TopLevelFrameSource : IFrameSource
    {
        private static readonly ConditionalWeakTable<TopLevel, TopLevelFrameSource> Table = new();
        // Process-wide shared beats keyed by interval ms: active windows (e.g. MainShellWindow +
        // AvatarTubeWindow) share one beat epoch and park timer so they request frames in phase
        // instead of waking the render thread out of phase at 2x the rate.
        private static readonly Dictionary<long, SharedBeat> SharedBeats = new();
        private static readonly List<WeakReference<TopLevelFrameSource>> ActiveSources = new();

        private readonly WeakReference<TopLevel> _top;
        private readonly List<Action<TimeSpan>> _subs = new();
        private readonly Dictionary<long, (long Epoch, long FrameSeq)> _lastWindowBeat = new();
        private Action<TimeSpan>[] _snapshot = Array.Empty<Action<TimeSpan>>();
        private bool _requested;
        private bool _closed;
        private long _frameSeq;
        private SharedBeat? _parkedOn;
        private readonly Action<TimeSpan> _callback;
        internal Action<TopLevel, Action<TimeSpan>>? RequestFrameOverride;

        private TopLevelFrameSource(TopLevel top)
        {
            _top = new WeakReference<TopLevel>(top);
            _callback = OnFrame;
            if (top.PlatformImpl == null) _closed = true;
            else top.Closed += OnTopClosed;
        }

        public static TopLevelFrameSource For(TopLevel top) => Table.GetValue(top, t => new TopLevelFrameSource(t));

        /// <summary>Clocks listening right now (tests).</summary>
        internal int SubscriberCount => _subs.Count;

        /// <summary>The clocks listening right now, as "owner type@interval" (CCP_FRAME_STATS).</summary>
        internal string DescribeSubscribers() => string.Join(", ",
            System.Linq.Enumerable.Select(_snapshot, s => s.Target is FrameClock c
                ? $"{c.Owner?.GetType().Name ?? "?"}{(c.Owner is StyledElement { Name: { } n } ? "#" + n : "")}@{c.Interval.TotalMilliseconds:F0}ms"
                : s.Target?.GetType().Name ?? "?"));

        /// <summary>True while a frame request is outstanding (tests).</summary>
        internal bool IsRequesting => _requested;

        public void Subscribe(Action<TimeSpan> onFrame)
        {
            if (_closed) return;
            if (!_top.TryGetTarget(out var top) || top.PlatformImpl == null) { OnTopClosed(top, EventArgs.Empty); return; }
            if (_subs.Contains(onFrame)) return;
            _subs.Add(onFrame);
            _snapshot = _subs.ToArray();
            AddActiveSource(this);
            Request();
        }

        public void Unsubscribe(Action<TimeSpan> onFrame)
        {
            if (!_subs.Remove(onFrame)) return;
            _snapshot = _subs.ToArray();
            if (_subs.Count == 0) GoIdle();
        }

        private void OnTopClosed(object? sender, EventArgs e)
        {
            if (sender is TopLevel top) top.Closed -= OnTopClosed;
            _closed = true;
            _requested = false;
            _subs.Clear();
            _snapshot = Array.Empty<Action<TimeSpan>>();
            GoIdle();
        }

        private void GoIdle()
        {
            Unpark();
            Wake(false);
            _lastWindowBeat.Clear();
            if (RemoveActiveSource(this) == 0) ClearSharedBeats();
        }

        private static void AddActiveSource(TopLevelFrameSource src)
        {
            bool found = false;
            for (int i = ActiveSources.Count - 1; i >= 0; i--)
            {
                if (!ActiveSources[i].TryGetTarget(out var target)) ActiveSources.RemoveAt(i);
                else if (ReferenceEquals(target, src)) found = true;
            }
            if (!found) ActiveSources.Add(new WeakReference<TopLevelFrameSource>(src));
        }

        private static int RemoveActiveSource(TopLevelFrameSource src)
        {
            for (int i = ActiveSources.Count - 1; i >= 0; i--)
            {
                if (!ActiveSources[i].TryGetTarget(out var target) || ReferenceEquals(target, src))
                    ActiveSources.RemoveAt(i);
            }
            return ActiveSources.Count;
        }

        internal static int ActiveSourceCountForTests
        {
            get
            {
                for (int i = ActiveSources.Count - 1; i >= 0; i--)
                    if (!ActiveSources[i].TryGetTarget(out _)) ActiveSources.RemoveAt(i);
                return ActiveSources.Count;
            }
        }

        private static void ClearSharedBeats()
        {
            foreach (var beat in SharedBeats.Values) beat.Stop();
            SharedBeats.Clear();
        }

        /// <summary>Test isolation hook: stops every shared beat timer and clears process-wide epochs.</summary>
        internal static void ResetSharedBeatsForTests()
        {
            foreach (var wr in ActiveSources.ToArray())
            {
                if (wr.TryGetTarget(out var src))
                {
                    src.Unpark();
                    src._lastWindowBeat.Clear();
                }
            }
            ActiveSources.Clear();
            ClearSharedBeats();
        }

        /// <summary>Frames requested by every window's clocks since start (PerfBench idle rate, tests).</summary>
        internal static long FrameRequests;

        private void Request()
        {
            Unpark();
            Wake(false);
            if (_closed || _requested || _subs.Count == 0) return;
            if (!_top.TryGetTarget(out var top) || top.PlatformImpl == null) { OnTopClosed(top, EventArgs.Empty); return; }
            _requested = true;
            System.Threading.Interlocked.Increment(ref FrameRequests);
            try
            {
                if (RequestFrameOverride != null) RequestFrameOverride(top, _callback);
                else top.RequestAnimationFrame(_callback);
            }
            catch
            {
                _requested = false;
                throw;
            }
        }

        /// <summary>True when <paramref name="clock"/>'s owner draws nothing on this window: detached or moved off it,
        /// hidden (itself or any ancestor: a hidden tab or page), or the window minimised. Such a clock skips its
        /// ticks and asks for no frames, the way <c>BeatLoop.Parked</c> does for the ambient loops.</summary>
        internal bool Gated(FrameClock clock) =>
            clock.Owner is { } o && _top.TryGetTarget(out var top)
            && (TopLevel.GetTopLevel(o) != top || !o.IsEffectivelyVisible
                || top is Window { WindowState: WindowState.Minimized });

        private bool _asleep;

        // Every listener is gated: nothing to draw, so no frames and no timer. Whatever ungates a clock (a show,
        // an attach, a tab switch) runs a layout pass, and a restore changes WindowState; either wakes the source.
        private void Sleep(TopLevel top)
        {
            if (_asleep || _closed) return;
            _asleep = true;
            top.LayoutUpdated += OnWake;
            top.PropertyChanged += OnTopChanged;
        }

        private void OnWake(object? sender, EventArgs e) => Wake(true);

        private void OnTopChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Window.WindowStateProperty || e.Property == Visual.IsVisibleProperty) Wake(true);
        }

        private void Wake(bool request)
        {
            if (!_asleep) return;
            _asleep = false;
            if (_top.TryGetTarget(out var top))
            {
                top.LayoutUpdated -= OnWake;
                top.PropertyChanged -= OnTopChanged;
            }
            if (request && !_closed) Request();
        }

        /// <summary>True while every listener is gated and the source waits for a show or restore (tests).</summary>
        internal bool IsAsleep => _asleep;

        // ---- the shared beat (Home lag, 2026-10-09; cross-window coalescing, 2026-12-08) -----
        //
        // Clocks of the same interval share one process-wide FrameGate, epoch and park timer across
        // all active windows so MainShellWindow and AvatarTubeWindow request frames in phase at 30 Hz
        // instead of waking the shared render thread out of phase at 60 Hz.

        internal sealed class SharedBeat
        {
            public readonly FrameGate Gate;
            public TimeSpan Frame = TimeSpan.MinValue;
            public long Epoch;
            public TimeSpan EpochTime = TimeSpan.MinValue;
            public TimeSpan TargetDue = TimeSpan.MinValue;
            public DispatcherTimer? Timer;
            public readonly List<WeakReference<TopLevelFrameSource>> Parked = new();

            public SharedBeat(TimeSpan interval) => Gate = new FrameGate { Interval = interval };

            public void Park(TopLevelFrameSource src, TimeSpan due, TimeSpan wait)
            {
                PruneDead();
                if (!Contains(src)) Parked.Add(new WeakReference<TopLevelFrameSource>(src));
                if (Timer == null)
                {
                    Timer = new DispatcherTimer(DispatcherPriority.Render);
                    Timer.Tick += (_, _) => OnTimerTick();
                }
                if (!Timer.IsEnabled || due < TargetDue)
                {
                    if (Timer.IsEnabled) Timer.Stop();
                    TargetDue = due;
                    Timer.Interval = wait;
                    Timer.Start();
                }
            }

            public void Unpark(TopLevelFrameSource src)
            {
                for (int i = Parked.Count - 1; i >= 0; i--)
                {
                    if (!Parked[i].TryGetTarget(out var target) || ReferenceEquals(target, src))
                        Parked.RemoveAt(i);
                }
                if (Parked.Count == 0) Stop();
            }

            public void Stop()
            {
                Timer?.Stop();
                TargetDue = TimeSpan.MinValue;
                foreach (var wr in Parked)
                    if (wr.TryGetTarget(out var target) && target._parkedOn == this) target._parkedOn = null;
                Parked.Clear();
            }

            private bool Contains(TopLevelFrameSource src)
            {
                foreach (var wr in Parked)
                    if (wr.TryGetTarget(out var target) && ReferenceEquals(target, src)) return true;
                return false;
            }

            private void PruneDead()
            {
                for (int i = Parked.Count - 1; i >= 0; i--)
                    if (!Parked[i].TryGetTarget(out _)) Parked.RemoveAt(i);
            }

            private void OnTimerTick()
            {
                Timer?.Stop();
                TargetDue = TimeSpan.MinValue;
                var wake = new List<TopLevelFrameSource>(Parked.Count);
                foreach (var wr in Parked)
                {
                    if (wr.TryGetTarget(out var target))
                    {
                        if (target._parkedOn == this) target._parkedOn = null;
                        wake.Add(target);
                    }
                }
                Parked.Clear();
                foreach (var target in wake)
                {
                    try { target.OnSharedBeatWake(this); }
                    catch (Exception ex) { Serilog.Log.Debug("FrameClock shared beat wake: {E}", ex.Message); }
                }
            }
        }

        private void Unpark()
        {
            if (_parkedOn == null) return;
            var beat = _parkedOn;
            _parkedOn = null;
            beat.Unpark(this);
        }

        private void OnSharedBeatWake(SharedBeat beat)
        {
            if (_parkedOn == beat) _parkedOn = null;
            if (_closed) return;
            Request();
        }

        /// <summary>True when the shared beat for <paramref name="own"/>'s interval is due on this frame.</summary>
        internal bool BeatDue(FrameGate own, TimeSpan now)
        {
            long key = (long)Math.Round(own.Interval.TotalMilliseconds);
            if (!SharedBeats.TryGetValue(key, out var beat))
                SharedBeats[key] = beat = new SharedBeat(own.Interval);
            if (beat.Frame != now)
            {
                beat.Frame = now;
                if (beat.Gate.Due(now))
                {
                    beat.Epoch++;
                    beat.EpochTime = now;
                    if (Platform.SoftwareRender.FrameStats)
                        System.Threading.Interlocked.Increment(ref Platform.SoftwareRender.BeatTicks);
                }
            }
            if (beat.Epoch == 0) return false;
            if (_lastWindowBeat.TryGetValue(key, out var seen))
            {
                if (seen.FrameSeq == _frameSeq) return true;
                if (seen.Epoch == beat.Epoch) return false;
            }
            if ((now - beat.EpochTime).TotalMilliseconds > FrameGate.SlackMs) return false;
            _lastWindowBeat[key] = (beat.Epoch, _frameSeq);
            return true;
        }

        private void OnFrame(TimeSpan now)
        {
            if (_closed) { _requested = false; return; }
            _frameSeq++;
            foreach (var s in _snapshot)
            {
                if (_closed) break;
                try { s(now); }
                catch (Exception ex) { Serilog.Log.Debug("FrameClock subscriber: {E}", ex.Message); }
            }
            // Re-armed from inside the callback, the way Avalonia means it: MediaContext queues it for
            // the next pulse and its animation timer (or the compositor) brings that pulse round.
            // Posting the re-arm instead schedules an immediate render op and spins the dispatcher.
            _requested = false;
            if (_closed || _subs.Count == 0) return;
            var wait = UntilNextBeat(now, out var due, out var beat);
            if (wait <= TimeSpan.Zero) { Request(); return; }
            if (wait == TimeSpan.MaxValue)
            {
                if (!_closed && _subs.Count > 0 && _top.TryGetTarget(out var top) && top.PlatformImpl != null) Sleep(top);
                return;
            }
            // Nothing is due before the next beat: park on the shared beat timer so every window at
            // this interval wakes on the same dispatcher tick instead of asking for frames out of phase.
            Unpark();
            _parkedOn = beat;
            beat!.Park(this, due, wait);
        }

        /// <summary>True while the source waits on a shared timer for the next beat instead of a frame (tests).</summary>
        internal bool IsParked => _parkedOn?.Timer?.IsEnabled == true;

        /// <summary>The shared one-shot timer a parked source waits on (tests).</summary>
        internal DispatcherTimer? ParkTimer => _parkedOn?.Timer;

        /// <summary>How long after <paramref name="now"/> the first listener can tick; zero when one may tick on
        /// the very next frame (a raw subscriber, a clock that never ticked, or a beat within 2 ms);
        /// <see cref="TimeSpan.MaxValue"/> when every listener is gated.</summary>
        internal TimeSpan UntilNextBeat(TimeSpan now) => UntilNextBeat(now, out _, out _);

        private TimeSpan UntilNextBeat(TimeSpan now, out TimeSpan due, out SharedBeat? earliestBeat)
        {
            due = TimeSpan.MaxValue;
            earliestBeat = null;
            foreach (var s in _snapshot)
            {
                if (s.Target is not FrameClock c) return TimeSpan.Zero;
                if (!c.IsEnabled || Gated(c)) continue;
                if (!SharedBeats.TryGetValue((long)Math.Round(c.Interval.TotalMilliseconds), out var beat)) return TimeSpan.Zero;
                var next = beat.Gate.NextDue;
                if (next == TimeSpan.MinValue) return TimeSpan.Zero;
                if (next < due) { due = next; earliestBeat = beat; }
            }
            if (due == TimeSpan.MaxValue) return due;
            // +1 ms so a timer that fires a hair early does not bring a frame that is not due yet.
            var wait = due - now + TimeSpan.FromMilliseconds(1);
            return wait > TimeSpan.FromMilliseconds(2) ? wait : TimeSpan.Zero;
        }
    }

    /// <summary>
    /// The off-window fallback: a 16 ms dispatcher pump stamped with a stopwatch. Shared, and
    /// stopped when the last clock leaves, like the window source.
    /// </summary>
    internal sealed class DispatcherFrameSource : IFrameSource
    {
        public static readonly DispatcherFrameSource Shared = new();

        private readonly List<Action<TimeSpan>> _subs = new();
        private readonly System.Diagnostics.Stopwatch _sw = System.Diagnostics.Stopwatch.StartNew();
        private DispatcherTimer? _timer;

        public void Subscribe(Action<TimeSpan> onFrame)
        {
            if (_subs.Contains(onFrame)) return;
            _subs.Add(onFrame);
            if (_timer == null)
            {
                _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
                _timer.Tick += (_, _) =>
                {
                    var now = _sw.Elapsed;
                    foreach (var s in _subs.ToArray())
                    {
                        try { s(now); }
                        catch (Exception ex) { Serilog.Log.Debug("FrameClock fallback subscriber: {E}", ex.Message); }
                    }
                };
            }
            if (!_timer.IsEnabled) _timer.Start();
        }

        public void Unsubscribe(Action<TimeSpan> onFrame)
        {
            _subs.Remove(onFrame);
            if (_subs.Count == 0) _timer?.Stop();
        }
    }
}
