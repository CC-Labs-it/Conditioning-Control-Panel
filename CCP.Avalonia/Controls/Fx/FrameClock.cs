using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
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

        /// <summary>When true, cadence-controlled windows pause this clock while unfocused (endless ambient loops).
        /// Defaults to false so finite/stateful clocks finish cleanly while unfocused on a second monitor.</summary>
        internal bool PauseWhenInactive { get; set; }

        /// <summary>When true, this clock keeps ticking while an external 3D game shell pauses ambient clocks
        /// (mandatory video reveal/vanish and floating frame motion must never stall behind an external shell).</summary>
        internal bool RunDuringExternalGame { get; set; }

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
            if (_source is TopLevelFrameSource src)
            {
                if (src.Gated(this)) return;
                if (!src.BeatDue(this, now)) return;
            }
            else if (!_gate.Due(now)) return;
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

        /// <summary>Focused idle window before an opted-in window steps its beat down to 15 Hz (tests may override).</summary>
        internal static TimeSpan CalmIdleAfter = TimeSpan.FromSeconds(5);

        /// <summary>Minimum beat interval while an opted-in window is in calm idle (15 Hz, exact 2x of 30 Hz).</summary>
        internal static readonly TimeSpan CalmIdleInterval = TimeSpan.FromSeconds(1.0 / 15);

        /// <summary>Monotonic clock for calm-idle detection (tests may inject a stepped TimeProvider).</summary>
        internal static TimeProvider CadenceTime = TimeProvider.System;

        /// <summary>True while any external 3D game shell (Electron or --webkit-race, any game) is open: ambient shell clocks stay paused.</summary>
        private static volatile bool _externalGamePaused;
        private static readonly object ExternalGameLock = new();
        private static int _externalGameSessions;

        /// <summary>One external game shell started; the first one pauses every ambient clock. Thread-safe.</summary>
        internal static void EnterExternalGame()
        {
            lock (ExternalGameLock) { _externalGameSessions++; SetExternalGamePaused(true); }
        }

        /// <summary>One external game shell ended; clocks resume when the last one has. Thread-safe.</summary>
        internal static void ExitExternalGame()
        {
            lock (ExternalGameLock) { if (_externalGameSessions > 0 && --_externalGameSessions == 0) SetExternalGamePaused(false); }
        }

        internal static int ExternalGameSessions { get { lock (ExternalGameLock) return _externalGameSessions; } }
        internal static bool ExternalGamePaused
        {
            get => _externalGamePaused;
            set => SetExternalGamePaused(value);
        }

        private static void SetExternalGamePaused(bool paused)
        {
            if (_externalGamePaused == paused) return;
            _externalGamePaused = paused;
            void Apply()
            {
                for (int i = ActiveSources.Count - 1; i >= 0; i--)
                {
                    if (!ActiveSources[i].TryGetTarget(out var src))
                    {
                        ActiveSources.RemoveAt(i);
                        continue;
                    }
                    if (src._closed) continue;
                    if (paused && !src.HasActiveSubscriberDuringExternalGame())
                    {
                        src.Unpark();
                        if (src._top.TryGetTarget(out var top) && top.PlatformImpl != null)
                            src.Sleep(top);
                    }
                    else if (src._subs.Count > 0 && (!src._windowInactive || src.HasActiveSubscriberWhileInactive()))
                    {
                        src.Wake(true);
                    }
                }
            }
            if (Dispatcher.UIThread.CheckAccess()) Apply();
            else Dispatcher.UIThread.Post(Apply);
        }

        private readonly WeakReference<TopLevel> _top;
        private readonly List<Action<TimeSpan>> _subs = new();
        private readonly Dictionary<long, (SharedBeat Beat, long Epoch, long FrameSeq, TimeSpan TickTime, TimeSpan Interval)> _lastWindowBeat = new();
        private Action<TimeSpan>[] _snapshot = Array.Empty<Action<TimeSpan>>();
        private bool _requested;
        private bool _closed;
        private long _frameSeq;
        private SharedBeat? _parkedOn;
        private bool _cadenceEnabled;
        private bool _everActivated;
        private bool _windowInactive;
        private bool _inCalmIdle;
        private readonly IdleFramePressure _pressure = new();
        private long _lastActivityStamp;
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
            if ((_externalGamePaused && onFrame.Target is not FrameClock { RunDuringExternalGame: true })
                || (_windowInactive && onFrame.Target is FrameClock { PauseWhenInactive: true }))
            {
                if (!HasActiveSubscriberWhileInactive()) { Unpark(); Sleep(top); }
                return;
            }
            Request();
        }

        public void Unsubscribe(Action<TimeSpan> onFrame)
        {
            if (!_subs.Remove(onFrame)) return;
            _snapshot = _subs.ToArray();
            if (_subs.Count == 0) { GoIdle(); return; }
            if (PausedByExternalGame() || (_windowInactive && !HasActiveSubscriberWhileInactive()))
            {
                Unpark();
                if (_top.TryGetTarget(out var top) && top.PlatformImpl != null) Sleep(top);
            }
        }

        private void OnTopClosed(object? sender, EventArgs e)
        {
            var top = sender as TopLevel ?? (_top.TryGetTarget(out var t) ? t : null);
            if (top != null) top.Closed -= OnTopClosed;
            UnhookCadence(top);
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
            lock (ExternalGameLock) { _externalGameSessions = 0; _externalGamePaused = false; }
            CalmIdleAfter = TimeSpan.FromSeconds(5);
            CadenceTime = TimeProvider.System;
        }

        /// <summary>Opt-in cadence control for decorative shell windows (MainShellWindow only):
        /// pauses ticks while unfocused after first activation, and steps 30 Hz loops down to 15 Hz
        /// after <see cref="CalmIdleAfter"/> without pointer/key input.</summary>
        internal void EnableWindowCadenceControl() => HookWindowActivity(pressureOnly: false);

        internal bool WatchesPressure { get; private set; }
        internal void WatchIdlePressure() => HookWindowActivity(pressureOnly: true);

        private bool _behind, _eases;

        /// <summary>Another program is in front and the pointer is not on this window either (tests).</summary>
        internal bool IsBehind => _behind;

        /// <summary>While the player works in another program every loop of this window keeps moving, at 15 pictures a
        /// second instead of 30: a panel left open beside other work took most of a processor core (2026-12-24). Nothing
        /// stops or skips (the full stop of wave 3 froze entrances half way). The pointer on the window, or the window in
        /// front, brings the full rate back at once.</summary>
        internal void EaseBehindOtherPrograms()
        {
            // Opened comes again after every stay in the tray.
            if (_closed || _eases || !_top.TryGetTarget(out var top) || top is not Window win) return;
            _eases = true;
            // One of our own windows in front (the avatar, a dialog) is not another program.
            Window? front = win.IsActive ? win : (Application.Current?.ApplicationLifetime as global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?
                .Windows.FirstOrDefault(w => w.IsActive);
            // Weighed a moment later: the next window is in front only after the last one has been told that it no longer is.
            void Weigh() => Dispatcher.UIThread.Post(() => SetBehind(front is not { IsVisible: true } && !win.IsPointerOver), DispatcherPriority.Background);
            var watch = WindowBase.IsActiveProperty.Changed.AddClassHandler<Window>((w, _) =>
            {
                if (w.IsActive) front = w;
                else if (front == w) front = null;
                if (front == win) SetBehind(false); else Weigh();
            });
            win.PointerEntered += (_, _) => SetBehind(false);
            win.PointerExited += (_, _) => Weigh();
            win.Closed += (_, _) => watch.Dispose();
            Weigh();   // it may have opened behind another program
        }

        internal void SetBehind(bool behind)
        {
            if (_closed || _behind == behind) return;
            _behind = behind;
            if (behind || !_inCalmIdle) return;
            _inCalmIdle = false;
            if (!_windowInactive && _subs.Count > 0 && _parkedOn != null) Request();
        }

        private void HookWindowActivity(bool pressureOnly)
        {
            if (_closed || _cadenceEnabled || WatchesPressure) return;
            if (!_top.TryGetTarget(out var top) || top is not Window win || top.PlatformImpl == null) return;
            _cadenceEnabled = !pressureOnly;
            WatchesPressure = pressureOnly;
            _lastActivityStamp = CadenceTime.GetTimestamp();
            if (win.IsActive) _everActivated = true;
            win.Activated += OnWindowActivated;
            if (!pressureOnly)
            {
                win.Deactivated += OnWindowDeactivated;
                win.PropertyChanged += OnCadencePropertyChanged;
            }
            win.AddHandler(InputElement.PointerMovedEvent, OnPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
            win.AddHandler(InputElement.PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
            win.AddHandler(InputElement.PointerWheelChangedEvent, OnPointerWheelChanged, RoutingStrategies.Tunnel, handledEventsToo: true);
            win.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        }

        private void UnhookCadence(TopLevel? top)
        {
            if (!_cadenceEnabled && !WatchesPressure) return;
            ResetPressure();
            WatchesPressure = false;
            _cadenceEnabled = false;
            _windowInactive = false;
            _inCalmIdle = false;
            if (top is Window win)
            {
                win.Activated -= OnWindowActivated;
                win.Deactivated -= OnWindowDeactivated;
                win.PropertyChanged -= OnCadencePropertyChanged;
                win.RemoveHandler(InputElement.PointerMovedEvent, OnPointerMoved);
                win.RemoveHandler(InputElement.PointerPressedEvent, OnPointerPressed);
                win.RemoveHandler(InputElement.PointerWheelChangedEvent, OnPointerWheelChanged);
                win.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
            }
        }

        internal bool IsCadenceControlEnabled => _cadenceEnabled;
        internal bool IsUnfocusedPaused => _windowInactive;
        internal bool IsCalmIdle => _behind || IsResting;
        private bool IsResting =>
            _cadenceEnabled
            && !_windowInactive
            && CalmIdleAfter >= TimeSpan.Zero
            && CadenceTime.GetElapsedTime(_lastActivityStamp) >= CalmIdleAfter;

        private bool HasActiveSubscriberDuringExternalGame()
        {
            foreach (var s in _snapshot)
                if (s.Target is FrameClock { IsEnabled: true, RunDuringExternalGame: true } c && !Gated(c))
                    return true;
            return false;
        }

        private bool PausedByExternalGame() => _externalGamePaused && !HasActiveSubscriberDuringExternalGame();

        private bool HasActiveSubscriberWhileInactive()
        {
            if (PausedByExternalGame()) return false;
            foreach (var s in _snapshot)
            {
                if (s.Target is not FrameClock c) return !_externalGamePaused;
                if (c.IsEnabled && (!c.PauseWhenInactive || !_windowInactive) && !Gated(c)) return true;
            }
            return false;
        }

        private void OnWindowActivated(object? sender, EventArgs e)
        {
            try { if (WatchesPressure) RecordUserActivity(); else SetWindowActive(true); }
            catch (Exception ex) { Serilog.Log.Debug("FrameClock cadence handler: {E}", ex.Message); }
        }

        private void OnWindowDeactivated(object? sender, EventArgs e)
        {
            try { SetWindowActive(false); }
            catch (Exception ex) { Serilog.Log.Debug("FrameClock cadence handler: {E}", ex.Message); }
        }

        private void OnCadencePropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            try
            {
                if (e.Property == WindowBase.IsActiveProperty && e.NewValue is bool active)
                    SetWindowActive(active);
            }
            catch (Exception ex) { Serilog.Log.Debug("FrameClock cadence handler: {E}", ex.Message); }
        }

        internal void SetWindowActive(bool active)
        {
            if (_closed || !_cadenceEnabled) return;
            if (!_top.TryGetTarget(out var top) || top.PlatformImpl == null) { OnTopClosed(top, EventArgs.Empty); return; }
            if (active)
            {
                _everActivated = true;
                bool wasInactive = _windowInactive;
                _windowInactive = false;
                RecordUserActivity();
                if (wasInactive && _subs.Count > 0)
                {
                    Wake(false);
                    Request();
                }
            }
            else if (_everActivated && !_windowInactive)
            {
                _windowInactive = true;
                _inCalmIdle = false;
                if (!HasActiveSubscriberWhileInactive())
                {
                    Unpark();
                    if (_subs.Count > 0) Sleep(top);
                }
            }
        }

        private void OnPointerMoved(object? sender, PointerEventArgs e)
        {
            try { RecordUserActivity(); }
            catch (Exception ex) { Serilog.Log.Debug("FrameClock cadence handler: {E}", ex.Message); }
        }

        private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            try { RecordUserActivity(); }
            catch (Exception ex) { Serilog.Log.Debug("FrameClock cadence handler: {E}", ex.Message); }
        }

        private void OnPointerWheelChanged(object? sender, PointerWheelEventArgs e)
        {
            try { RecordUserActivity(); }
            catch (Exception ex) { Serilog.Log.Debug("FrameClock cadence handler: {E}", ex.Message); }
        }

        private void OnKeyDown(object? sender, KeyEventArgs e)
        {
            try { RecordUserActivity(); }
            catch (Exception ex) { Serilog.Log.Debug("FrameClock cadence handler: {E}", ex.Message); }
        }

        internal void RecordUserActivity()
        {
            if (_closed || (!_cadenceEnabled && !WatchesPressure)) return;
            ResetPressure();
            if (!_top.TryGetTarget(out var top) || top.PlatformImpl == null) { OnTopClosed(top, EventArgs.Empty); return; }
            _lastActivityStamp = CadenceTime.GetTimestamp();
            if (_inCalmIdle)
            {
                _inCalmIdle = false;
                if (!_windowInactive && _subs.Count > 0 && _parkedOn != null)
                    Request();
            }
        }

        private void ResetPressure()
        {
            if (_pressure.Reset()) AmbientFxCanvas.Env.SetLinuxIdlePressure(false);
        }

        private bool ExpectFastFrames()
        {
            foreach (var s in _snapshot)
                if (s.Target is FrameClock c && c.IsEnabled && c.Interval.TotalMilliseconds <= 67 && !Gated(c))
                    return true;
            return false;
        }

        private TimeSpan EffectiveInterval(FrameClock clock)
        {
            var interval = clock.Interval;
            if (IsCalmIdle && interval < CalmIdleInterval)
                return CalmIdleInterval;
            return interval;
        }

        /// <summary>Frames requested by every window's clocks since start (PerfBench idle rate, tests).</summary>
        internal static long FrameRequests;

        private void Request()
        {
            if (_closed || _subs.Count == 0) { Unpark(); return; }
            if (PausedByExternalGame() || (_windowInactive && !HasActiveSubscriberWhileInactive()))
            {
                Unpark();
                if (_top.TryGetTarget(out var inactiveTop) && inactiveTop.PlatformImpl != null) Sleep(inactiveTop);
                return;
            }
            Unpark();
            Wake(false);
            if (_requested) return;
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
            (_externalGamePaused && !clock.RunDuringExternalGame)
            || (_windowInactive && clock.PauseWhenInactive)
            || (clock.Owner is { } o && _top.TryGetTarget(out var top)
                && (TopLevel.GetTopLevel(o) != top || !o.IsEffectivelyVisible
                    || top is Window { WindowState: WindowState.Minimized }));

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

        private void OnWake(object? sender, EventArgs e)
        {
            if (!PausedByExternalGame() && (!_windowInactive || HasActiveSubscriberWhileInactive())) Wake(true);
        }

        private void OnTopChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (!PausedByExternalGame() && (!_windowInactive || HasActiveSubscriberWhileInactive())
                && (e.Property == Window.WindowStateProperty || e.Property == Visual.IsVisibleProperty))
                Wake(true);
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
            private readonly struct ParkedEntry
            {
                public readonly WeakReference<TopLevelFrameSource> Source;
                public readonly TimeSpan Due;
                public ParkedEntry(TopLevelFrameSource source, TimeSpan due) =>
                    (Source, Due) = (new WeakReference<TopLevelFrameSource>(source), due);
            }

            public readonly FrameGate Gate;
            public TimeSpan Frame = TimeSpan.MinValue;
            public long Epoch;
            public TimeSpan EpochTime = TimeSpan.MinValue;
            public TimeSpan TargetDue = TimeSpan.MinValue;
            public DispatcherTimer? Timer;
            private long _armedStamp;
            private readonly List<ParkedEntry> _parked = new();

            public SharedBeat(TimeSpan interval) => Gate = new FrameGate { Interval = interval };

            public void Park(TopLevelFrameSource src, TimeSpan due, TimeSpan wait)
            {
                PruneDead();
                Upsert(src, due);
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
                    _armedStamp = System.Diagnostics.Stopwatch.GetTimestamp();
                    Timer.Start();
                }
            }

            public void Unpark(TopLevelFrameSource src)
            {
                var nextDue = TimeSpan.MaxValue;
                for (int i = _parked.Count - 1; i >= 0; i--)
                {
                    if (!_parked[i].Source.TryGetTarget(out var target) || ReferenceEquals(target, src))
                        _parked.RemoveAt(i);
                    else if (_parked[i].Due < nextDue)
                        nextDue = _parked[i].Due;
                }
                if (_parked.Count == 0) { Stop(); return; }
                // If the unparked source held the earliest TargetDue, slide the timer out to the next remaining due
                // so we do not fire an unnecessary intermediate tick for a stopped faster window.
                if (Timer != null && Timer.IsEnabled && TargetDue != TimeSpan.MinValue && nextDue > TargetDue)
                {
                    var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(_armedStamp);
                    var wait = Timer.Interval - elapsed + (nextDue - TargetDue);
                    if (wait < TimeSpan.FromMilliseconds(1)) wait = TimeSpan.FromMilliseconds(1);
                    Timer.Stop();
                    TargetDue = nextDue;
                    Timer.Interval = wait;
                    _armedStamp = System.Diagnostics.Stopwatch.GetTimestamp();
                    Timer.Start();
                }
            }

            public void Stop()
            {
                Timer?.Stop();
                TargetDue = TimeSpan.MinValue;
                _armedStamp = 0;
                foreach (var entry in _parked)
                    if (entry.Source.TryGetTarget(out var target) && target._parkedOn == this) target._parkedOn = null;
                _parked.Clear();
            }

            private void Upsert(TopLevelFrameSource src, TimeSpan due)
            {
                for (int i = 0; i < _parked.Count; i++)
                {
                    if (_parked[i].Source.TryGetTarget(out var target) && ReferenceEquals(target, src))
                    {
                        _parked[i] = new ParkedEntry(src, due);
                        return;
                    }
                }
                _parked.Add(new ParkedEntry(src, due));
            }

            private void PruneDead()
            {
                for (int i = _parked.Count - 1; i >= 0; i--)
                    if (!_parked[i].Source.TryGetTarget(out _)) _parked.RemoveAt(i);
            }

            private void OnTimerTick()
            {
                var armedInterval = Timer?.Interval ?? TimeSpan.Zero;
                var elapsed = _armedStamp != 0 ? System.Diagnostics.Stopwatch.GetElapsedTime(_armedStamp) : TimeSpan.Zero;
                var overrun = elapsed - armedInterval;
                if (overrun < TimeSpan.Zero) overrun = TimeSpan.Zero;
                Timer?.Stop();
                _armedStamp = 0;
                var firedDue = TargetDue;
                TargetDue = TimeSpan.MinValue;
                var cutoff = firedDue == TimeSpan.MinValue
                    ? TimeSpan.MaxValue
                    : firedDue + overrun + TimeSpan.FromMilliseconds(FrameGate.SlackMs);
                var wake = new List<TopLevelFrameSource>(_parked.Count);
                var nextDue = TimeSpan.MaxValue;
                for (int i = _parked.Count - 1; i >= 0; i--)
                {
                    var entry = _parked[i];
                    if (!entry.Source.TryGetTarget(out var target))
                    {
                        _parked.RemoveAt(i);
                        continue;
                    }
                    if (entry.Due <= cutoff)
                    {
                        _parked.RemoveAt(i);
                        if (target._parkedOn == this) target._parkedOn = null;
                        wake.Add(target);
                    }
                    else if (entry.Due < nextDue)
                    {
                        nextDue = entry.Due;
                    }
                }
                wake.Reverse();
                // Keep slower harmonic sources armed before waking earlier sources, subtracting any timer overrun.
                if (_parked.Count > 0 && nextDue < TimeSpan.MaxValue && Timer != null)
                {
                    var remaining = (firedDue == TimeSpan.MinValue ? Gate.Interval : nextDue - firedDue) - overrun;
                    if (remaining < TimeSpan.FromMilliseconds(1)) remaining = TimeSpan.FromMilliseconds(1);
                    TargetDue = nextDue;
                    Timer.Interval = remaining;
                    _armedStamp = System.Diagnostics.Stopwatch.GetTimestamp();
                    Timer.Start();
                }
                foreach (var target in wake)
                {
                    try { target.OnSharedBeatWake(this); }
                    catch (Exception ex) { Serilog.Log.Debug("FrameClock shared beat wake: {E}", ex.Message); }
                }
            }
        }

        private static bool HasActiveBaseSubscriber(long baseKey)
        {
            for (int i = ActiveSources.Count - 1; i >= 0; i--)
            {
                if (!ActiveSources[i].TryGetTarget(out var src))
                {
                    ActiveSources.RemoveAt(i);
                    continue;
                }
                if (src._closed) continue;
                bool calm = src.IsCalmIdle;
                foreach (var s in src._snapshot)
                {
                    if (s.Target is not FrameClock c || !c.IsEnabled || src.Gated(c)) continue;
                    var eff = calm && c.Interval < CalmIdleInterval ? CalmIdleInterval : c.Interval;
                    if ((long)Math.Round(eff.TotalMilliseconds) == baseKey)
                        return true;
                }
            }
            return false;
        }

        private static SharedBeat? ResolveBeat(TimeSpan interval, bool create, out int multiplier)
        {
            double ms = interval.TotalMilliseconds;
            long key = (long)Math.Round(ms);

            // Coalesce harmonic multiples (e.g. 66.7 ms = 2x 33.3 ms) onto a faster base beat that
            // currently has at least one active mult == 1 subscriber and baseMs >= 25.0, so transient
            // 16 ms one-shots or orphaned faster buckets never hijack 30 Hz / 15 Hz beats.
            SharedBeat? bestBase = null;
            int bestMult = 1;
            double bestBaseMs = 0;
            foreach (var kvp in SharedBeats)
            {
                var candidate = kvp.Value;
                double baseMs = candidate.Gate.Interval.TotalMilliseconds;
                if (baseMs < 25.0 || baseMs >= ms - 2.0) continue;
                int mult = (int)Math.Round(ms / baseMs);
                if (mult < 2 || mult > 4) continue;
                if (Math.Abs(ms - mult * baseMs) > 2.0) continue;
                if (!HasActiveBaseSubscriber(kvp.Key)) continue;
                if (baseMs > bestBaseMs)
                {
                    bestBase = candidate;
                    bestMult = mult;
                    bestBaseMs = baseMs;
                }
            }
            if (bestBase != null)
            {
                multiplier = bestMult;
                return bestBase;
            }

            multiplier = 1;
            if (SharedBeats.TryGetValue(key, out var exact)) return exact;
            if (!create) return null;
            SharedBeats[key] = exact = new SharedBeat(interval);
            return exact;
        }

        /// <summary>Number of process-wide shared beat buckets currently allocated (tests).</summary>
        internal static int SharedBeatCountForTests => SharedBeats.Count;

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
        internal bool BeatDue(FrameGate own, TimeSpan now) => BeatDue(own.Interval, own.Interval, now);

        internal bool BeatDue(FrameClock clock, TimeSpan now) => BeatDue(clock.Interval, EffectiveInterval(clock), now);

        private bool BeatDue(TimeSpan baseInterval, TimeSpan interval, TimeSpan now)
        {
            var beat = ResolveBeat(interval, create: true, out int mult)!;
            long key = (long)Math.Round(baseInterval.TotalMilliseconds);
            bool hasSeen = _lastWindowBeat.TryGetValue(key, out var seen);
            if (hasSeen)
            {
                if (seen.FrameSeq == _frameSeq && seen.TickTime == now) return true;
                double minElapsed = (mult > 1
                    ? Math.Min(seen.Interval.TotalMilliseconds, Math.Min(interval.TotalMilliseconds, mult * beat.Gate.Interval.TotalMilliseconds))
                    : Math.Min(seen.Interval.TotalMilliseconds, interval.TotalMilliseconds)) - FrameGate.SlackMs;
                // Guard cross-beat transitions (calm-idle switches or uncoalescing onto a fresh bucket)
                // before advancing beat.Gate so early frames never double-tick or shift a fresh beat's phase.
                if (!ReferenceEquals(seen.Beat, beat) && (now - seen.TickTime).TotalMilliseconds < minElapsed)
                    return false;
            }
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
            if (hasSeen && ReferenceEquals(seen.Beat, beat))
            {
                if (seen.Epoch == beat.Epoch) return false;
                double minElapsed = (mult > 1
                    ? Math.Min(seen.Interval.TotalMilliseconds, Math.Min(interval.TotalMilliseconds, mult * beat.Gate.Interval.TotalMilliseconds))
                    : Math.Min(seen.Interval.TotalMilliseconds, interval.TotalMilliseconds)) - FrameGate.SlackMs;
                if (mult > 1 && (beat.Epoch - seen.Epoch) < mult && (now - seen.TickTime).TotalMilliseconds < minElapsed)
                    return false;
            }
            if ((now - beat.EpochTime).TotalMilliseconds > FrameGate.SlackMs) return false;
            _lastWindowBeat[key] = (beat, beat.Epoch, _frameSeq, now, interval);
            return true;
        }

        private void OnFrame(TimeSpan now)
        {
            if (_closed) { _requested = false; Unpark(); return; }
            if (PausedByExternalGame() || (_windowInactive && !HasActiveSubscriberWhileInactive()))
            {
                _requested = false;
                Unpark();
                if (_subs.Count > 0 && _top.TryGetTarget(out var inactiveTop) && inactiveTop.PlatformImpl != null)
                    Sleep(inactiveTop);
                return;
            }
            if (WatchesPressure)
            {
                if (!CoreSettings.Current.AutoPerformanceMode) ResetPressure();
                else if (_pressure.Sample(now, CadenceTime.GetElapsedTime(_lastActivityStamp) >= CalmIdleAfter && ExpectFastFrames()))
                    AmbientFxCanvas.Env.SetLinuxIdlePressure(true);
            }
            _frameSeq++;
            foreach (var s in _snapshot)
            {
                if (_closed) break;
                if (_externalGamePaused && s.Target is not FrameClock { RunDuringExternalGame: true }) continue;
                if (_windowInactive && s.Target is FrameClock { PauseWhenInactive: true }) continue;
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
            if (PausedByExternalGame()) return TimeSpan.MaxValue;
            bool calm = IsCalmIdle;
            _inCalmIdle = calm;
            foreach (var s in _snapshot)
            {
                if (s.Target is not FrameClock c) { if (_externalGamePaused) continue; return TimeSpan.Zero; }
                if (!c.IsEnabled || Gated(c)) continue;
                var interval = calm && c.Interval < CalmIdleInterval ? CalmIdleInterval : c.Interval;
                var beat = ResolveBeat(interval, create: false, out int mult);
                long key = (long)Math.Round(c.Interval.TotalMilliseconds);
                bool hasSeen = _lastWindowBeat.TryGetValue(key, out var seen);
                if (beat == null)
                {
                    if (!hasSeen) return TimeSpan.Zero;
                    beat = ResolveBeat(interval, create: true, out mult)!;
                }
                var next = beat.Gate.NextDue;
                if (next == TimeSpan.MinValue && !hasSeen) return TimeSpan.Zero;
                if (hasSeen)
                {
                    if (ReferenceEquals(seen.Beat, beat))
                    {
                        if (mult > 1 && next != TimeSpan.MinValue)
                        {
                            long epochsLeft = mult - (beat.Epoch - seen.Epoch);
                            if (epochsLeft > 1)
                                next += TimeSpan.FromTicks(beat.Gate.Interval.Ticks * (epochsLeft - 1));
                        }
                    }
                    else
                    {
                        double minElapsed = (mult > 1
                            ? Math.Min(seen.Interval.TotalMilliseconds, Math.Min(interval.TotalMilliseconds, mult * beat.Gate.Interval.TotalMilliseconds))
                            : Math.Min(seen.Interval.TotalMilliseconds, interval.TotalMilliseconds)) - FrameGate.SlackMs;
                        var ownDue = seen.TickTime + TimeSpan.FromMilliseconds(Math.Max(0, minElapsed));
                        if (next == TimeSpan.MinValue || (mult == 1 && next < now))
                        {
                            next = ownDue;
                        }
                        else if (next + TimeSpan.FromMilliseconds(2) < ownDue)
                        {
                            long stepTicks = beat.Gate.Interval.Ticks;
                            if (stepTicks > 0)
                            {
                                long diff = (ownDue - next).Ticks;
                                long steps = (diff + stepTicks - 1) / stepTicks;
                                next += TimeSpan.FromTicks(steps * stepTicks);
                            }
                            else
                            {
                                next = ownDue;
                            }
                        }
                    }
                }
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
        private Action<TimeSpan>[] _snapshot = Array.Empty<Action<TimeSpan>>();
        private readonly System.Diagnostics.Stopwatch _sw = System.Diagnostics.Stopwatch.StartNew();
        private DispatcherTimer? _timer;

        public void Subscribe(Action<TimeSpan> onFrame)
        {
            if (_subs.Contains(onFrame)) return;
            _subs.Add(onFrame);
            _snapshot = _subs.ToArray();
            if (_timer == null)
            {
                _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
                _timer.Tick += (_, _) =>
                {
                    var paused = TopLevelFrameSource.ExternalGamePaused;
                    var now = _sw.Elapsed;
                    foreach (var s in _snapshot)
                    {
                        if (paused && s.Target is not FrameClock { RunDuringExternalGame: true }) continue;
                        try { s(now); }
                        catch (Exception ex) { Serilog.Log.Debug("FrameClock fallback subscriber: {E}", ex.Message); }
                    }
                };
            }
            if (!_timer.IsEnabled) _timer.Start();
        }

        public void Unsubscribe(Action<TimeSpan> onFrame)
        {
            if (!_subs.Remove(onFrame)) return;
            _snapshot = _subs.ToArray();
            if (_subs.Count == 0) _timer?.Stop();
        }
    }
}
