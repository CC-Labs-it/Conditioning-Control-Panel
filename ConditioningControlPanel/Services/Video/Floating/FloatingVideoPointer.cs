using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;

namespace ConditioningControlPanel.Services.Video.Floating
{
    /// <summary>What the pointer router needs from a floating frame.</summary>
    internal interface IFloatingPointerTarget
    {
        IntPtr Hwnd { get; }
        /// <summary>Left button went down on this window (device px). True = it wants the moves.</summary>
        bool PointerDown(Point px);
        void PointerMove(Point px);
        void PointerUp(Point px);
    }

    /// <summary>
    /// ONE low-level mouse hook for every floating video window. This is how a press reaches the
    /// frame when the pointer is over the video itself: the default engine paints the clip in a
    /// WebView2 child HWND (another process), so WPF never sees that mouse; the hook does, and
    /// asks Windows which top-level window sits under the point. The same route serves the plain
    /// WPF window of the LibVLC path, so both engines drag the same way.
    ///
    /// The hook only LISTENS: it never swallows a press, so the page still gets its click (the
    /// attention targets live in there) and so does the WPF window. Moves are wired only while a
    /// window is held.
    ///
    /// ccp-bugs #1808: the hook runs on its OWN thread (ownThread: true), so a UI stall never
    /// holds every click on the PC while a floating video is up. The hook callbacks (OnDown, OnMove,
    /// OnUp) therefore touch nothing but a posted work item: the hit test, the target list and every
    /// frame call run on the UI thread. Moves are coalesced (the latest point wins), so a stalled UI
    /// thread is never handed a backlog of moves.
    /// </summary>
    internal static class FloatingVideoPointer
    {
        private static readonly List<IFloatingPointerTarget> Targets = new();
        private static GlobalMouseHook? _hook;
        private static IFloatingPointerTarget? _held;

        /// <summary>The latest move not yet handed to the UI thread (hook thread writes, UI reads).</summary>
        private static long _pendingMoveX, _pendingMoveY;
        private static int _movePosted;   // 1 while a move work item is queued

        /// <summary>UI thread.</summary>
        public static void Register(IFloatingPointerTarget target)
        {
            if (Targets.Contains(target)) return;
            Targets.Add(target);
            if (_hook != null) return;
            _hook = new GlobalMouseHook(ownThread: true) { LeftDown = OnDown, LeftUp = OnUp };
            _hook.Start();
        }

        public static void Unregister(IFloatingPointerTarget target)
        {
            Targets.Remove(target);
            if (ReferenceEquals(_held, target)) Let();
            if (Targets.Count > 0 || _hook == null) return;
            var hook = _hook;
            _hook = null;
            try { hook.Dispose(); } catch (Exception ex) { Diag.Swallowed(ex); }
        }

        /// <summary>The held window let go by itself (lost button-up, a stop).</summary>
        public static void Released(IFloatingPointerTarget target)
        {
            if (ReferenceEquals(_held, target)) Let();
        }

        private static void Let()
        {
            _held = null;
            if (_hook != null) _hook.MouseMove = null;
        }

        /// <summary>HOOK THREAD: hand the press to the UI thread and let it through at once.</summary>
        private static bool OnDown(Point px)
        {
            Post(() => Down(px));
            return false;   // never swallowed: the page and the window still get their click
        }

        /// <summary>HOOK THREAD: keep the latest point; at most one move is queued at a time.</summary>
        private static void OnMove(Point px)
        {
            Interlocked.Exchange(ref _pendingMoveX, BitConverter.DoubleToInt64Bits(px.X));
            Interlocked.Exchange(ref _pendingMoveY, BitConverter.DoubleToInt64Bits(px.Y));
            if (Interlocked.Exchange(ref _movePosted, 1) == 0) Post(Move);
        }

        /// <summary>HOOK THREAD: hand the release to the UI thread (queued after the press and moves).</summary>
        private static void OnUp(Point px) => Post(() => Up(px));

        /// <summary>UI thread: which floating window is under the press, and does it want the moves?</summary>
        private static void Down(Point px)
        {
            try
            {
                if (Targets.Count == 0) return;
                var root = GetAncestor(WindowFromPoint(new POINT { X = (int)px.X, Y = (int)px.Y }), GA_ROOT);
                if (root == IntPtr.Zero) return;
                foreach (var t in Targets.ToArray())
                {
                    if (t.Hwnd != root) continue;
                    if (t.PointerDown(px))
                    {
                        _held = t;
                        if (_hook != null) _hook.MouseMove = OnMove;
                    }
                    break;
                }
            }
            catch (Exception ex) { Diag.Swallowed(ex); }
        }

        /// <summary>UI thread: the latest move point.</summary>
        private static void Move()
        {
            Interlocked.Exchange(ref _movePosted, 0);
            var px = new Point(BitConverter.Int64BitsToDouble(Interlocked.Read(ref _pendingMoveX)),
                               BitConverter.Int64BitsToDouble(Interlocked.Read(ref _pendingMoveY)));
            try { _held?.PointerMove(px); }
            catch (Exception ex) { Diag.Swallowed(ex); }
        }

        /// <summary>UI thread.</summary>
        private static void Up(Point px)
        {
            var held = _held;
            if (held == null) return;
            Let();
            try { held.PointerUp(px); }
            catch (Exception ex) { Diag.Swallowed(ex); }
        }

        /// <summary>Queue work on the UI thread without waiting (safe from the hook thread). One
        /// priority for press, moves and release, so the dispatcher keeps their order.</summary>
        private static void Post(Action work)
        {
            try
            {
                var disp = Application.Current?.Dispatcher;
                if (disp == null || disp.HasShutdownStarted) return;
                disp.BeginInvoke(work, System.Windows.Threading.DispatcherPriority.Input);
            }
            catch (Exception ex) { Diag.Swallowed(ex); }
        }

        private const uint GA_ROOT = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(POINT pt);

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    }

    /// <summary>Pure rule behind FloatingVideoFrame's per-frame move: a step that rounds to the
    /// spot the window was last moved to needs no SetWindowPos (ccp-bugs #1808).</summary>
    internal static class FloatingVideoMoveRule
    {
        internal static bool SameSpot(double x, double y, int lastX, int lastY)
            => (int)Math.Round(x) == lastX && (int)Math.Round(y) == lastY;
    }
}
