using System;
using System.Threading.Tasks;

namespace ConditioningControlPanel.Services
{
    /// <summary>
    /// How the post-session recap may open, given what else is on screen. Pure so the rule is
    /// testable without WPF windows.
    ///
    /// A modal recap (ShowDialog) disables every other window on the UI thread. A lock card and a
    /// pop quiz are ownerless HWND_TOPMOST covers, so a modal recap opened under one leaves the
    /// card DISABLED (no answer, no typing) and the recap BURIED behind it (no Continue): the user
    /// has to Ctrl+Alt+Del to get the input queue back (ccp-bugs #1303). Same trap as a live video
    /// surface (#905), same answer: open the recap passively and let it wait.
    /// </summary>
    internal static class SessionSummaryPresentation
    {
        /// <summary>WPF ShowSessionSummaryWhenClear's retry pace (MainWindow/MainWindow.Presets.cs:1781).</summary>
        internal static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(200);

        /// <summary>WPF MainWindow/MainWindow.Presets.cs:1779: soft cap of 15 tries (about 3 s).</summary>
        internal const int SoftTries = 15;

        /// <summary>WPF MainWindow/MainWindow.Presets.cs:1779: while a teardown is in flight, up to 50 tries (about 10 s).</summary>
        internal const int CleaningTries = 50;

        /// <summary>WPF MainWindow/MainWindow.Presets.cs:1767-1779: one more 200 ms wait is due when the
        /// video side is busy (cleaning, playing, a browser session, open windows) and the try count is under
        /// the soft cap, or under the cleaning cap while a teardown is still running.</summary>
        internal static bool KeepWaiting(bool busy, bool cleaning, int attempt)
            => (busy || cleaning) && (attempt < SoftTries || (cleaning && attempt < CleaningTries));

        /// <summary>WPF MainWindow/MainWindow.Presets.cs:1761-1789: let the video side clear before opening
        /// the recap. <paramref name="videoBusy"/> is WPF's whole busy rule (cleaning, playing, browser
        /// session, open windows); <paramref name="cleaning"/> is its teardown flag, which alone stretches the
        /// wait from 15 to 50 tries. The head rechecks playback after this bounded wait.</summary>
        internal static async Task WaitForVideoAsync(Func<bool> videoBusy, Func<bool> cleaning, Func<TimeSpan, Task> delay, Func<bool> closed)
        {
            for (int attempt = 0; !closed() && KeepWaiting(videoBusy(), cleaning(), attempt); attempt++)
                await delay(RetryInterval);
        }

        internal enum Mode
        {
            /// <summary>Nothing blocking is up: modal, pulsed topmost, then dropped back.</summary>
            Modal,
            /// <summary>Something topmost owns the screen: non-modal, not activated, not topmost.</summary>
            Passive,
        }

        /// <param name="bubbleCountUp">The Bubble Count game is the same kind of cover (ownerless,
        /// topmost, waits for typed input) and its clip plays on its own lease, so the video flag
        /// does not see it.</param>
        internal static Mode Decide(bool videoUp, bool lockCardUp, bool popQuizUp, bool bubbleCountUp)
            => videoUp || lockCardUp || popQuizUp || bubbleCountUp ? Mode.Passive : Mode.Modal;
    }
}
