namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    /// <summary>
    /// WPF Services/Browser/BrowserFullscreenGate.cs (ccp-bugs #1565, #1570, #1585, #1589, #1596, #1649).
    /// Moves the embedded browser's fullscreen switch out of the native fullscreen and web message callbacks
    /// by recording the latest wanted state and posting at most one drain at Normal priority. Also holds
    /// transient page exits around an app-started takeover's enter. Esc, F11, panic and session teardown
    /// never pass through here; they Clear directly. UI thread only, so no locking.
    /// </summary>
    internal sealed class BrowserFullscreenGate
    {
        private bool? _pending;
        private bool _drainQueued;
        private int _transition;

        /// <summary>How long after the takeover script is injected its fullscreen still counts as app-started.</summary>
        internal const long TakeoverArmMs = 20_000;

        /// <summary>How long page exits are held after a takeover's enter wish or applied enter.</summary>
        internal const long TakeoverHoldMs = 2_500;

        /// <summary>How long after the takeover script asks for fullscreen the enter still counts as app-started.</summary>
        internal const long TakeoverAskMs = 5_000;

        private long _takeoverArmedUntil = long.MinValue;
        private long _holdUntil = long.MinValue;
        private bool _takeoverLive;

        /// <summary>Records the latest wanted state. True when the caller must post exactly one drain.</summary>
        internal bool Request(bool fullscreen)
        {
            _pending = fullscreen;
            if (_drainQueued) return false;
            _drainQueued = true;
            return true;
        }

        /// <summary>The drain: hands back the latest wish (null when it was cleared) and frees the slot.</summary>
        internal bool? Take()
        {
            _drainQueued = false;
            var wish = _pending;
            _pending = null;
            return wish;
        }

        /// <summary>A synchronous exit (Esc, panic, session teardown) drops a queued enter and ends a
        /// takeover's hold and arm: the app no longer wants that video fullscreen.</summary>
        internal void Clear()
        {
            _pending = null;
            _takeoverArmedUntil = long.MinValue;
            _holdUntil = long.MinValue;
            _takeoverLive = false;
        }

        /// <summary>The next enter belongs to an app-started takeover (its script was just injected).</summary>
        internal void ArmTakeover(long nowMs)
        {
            _takeoverArmedUntil = nowMs + TakeoverArmMs;
            _takeoverLive = true;
        }

        /// <summary>The takeover script asks for fullscreen now. Arms again only for a takeover that was
        /// injected and not ended since: after Esc, panic or teardown (Clear) a late ask arms nothing.</summary>
        internal bool NoteTakeoverAsk(long nowMs)
        {
            if (!_takeoverLive) return false;
            if (nowMs + TakeoverAskMs > _takeoverArmedUntil) _takeoverArmedUntil = nowMs + TakeoverAskMs;
            return true;
        }

        /// <summary>True while an app-started takeover's enter is still expected.</summary>
        internal bool TakeoverArmed(long nowMs) => nowMs <= _takeoverArmedUntil;

        /// <summary>A takeover asked to enter: hold page exits until the enter is applied.</summary>
        internal void NoteEnterWish(long nowMs)
        {
            if (nowMs <= _takeoverArmedUntil) _holdUntil = nowMs + TakeoverHoldMs;
        }

        /// <summary>The enter was applied. True when it is a takeover's: the hold starts from now and the arm is used up.</summary>
        internal bool NoteEnterApplied(long nowMs)
        {
            if (nowMs > _takeoverArmedUntil) return false;
            _takeoverArmedUntil = long.MinValue;
            _takeoverLive = false;
            _holdUntil = nowMs + TakeoverHoldMs;
            return true;
        }

        /// <summary>True while a page exit (fsExit, the page's fullscreen-off message, the engine's exit) must be held.</summary>
        internal bool HoldsExit(long nowMs) => nowMs <= _holdUntil;

        /// <summary>Only a change is applied: entering while in, or leaving while out, does nothing.</summary>
        internal static bool ShouldApply(bool? wish, bool isFullscreen) => wish.HasValue && wish.Value != isFullscreen;

        /// <summary>Starts a new enter or exit; deferred steps of older ones see a stale token.</summary>
        internal int BeginTransition() => ++_transition;

        internal bool IsCurrent(int token) => token == _transition;
    }
}
