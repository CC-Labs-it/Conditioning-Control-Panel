namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    /// <summary>
    /// WPF Services/Browser/BrowserFullscreenGate.cs:43-131 (ccp-bugs #1649), the takeover exit hold only.
    /// Moving the page into the fullscreen host can drop its HTML5 fullscreen for a moment and the takeover
    /// script answers with fsExit. For a takeover the app started, those page exits are held for a short
    /// time around the enter. Esc, F11, panic and session teardown never pass through here; they Clear.
    /// UI thread only, so no locking.
    /// </summary>
    internal sealed class BrowserFullscreenGate
    {
        /// <summary>How long after the takeover script is injected its fullscreen still counts as app-started.</summary>
        internal const long TakeoverArmMs = 20_000;

        /// <summary>How long page exits are held after a takeover's applied enter.</summary>
        internal const long TakeoverHoldMs = 2_500;

        /// <summary>How long after the takeover script asks for fullscreen the enter still counts as app-started.</summary>
        internal const long TakeoverAskMs = 5_000;

        private long _takeoverArmedUntil = long.MinValue;
        private long _holdUntil = long.MinValue;
        private bool _takeoverLive;
        private int _transition;

        /// <summary>Any exit ends a takeover's hold and arm: the app no longer wants that video fullscreen.</summary>
        internal void Clear()
        {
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

        /// <summary>Starts a new enter or exit; deferred steps of older ones see a stale token.</summary>
        internal int BeginTransition() => ++_transition;

        internal bool IsCurrent(int token) => token == _transition;
    }
}
