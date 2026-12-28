using System;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    /// <summary>The "Press ESC to skip" line of a Bubble Count round. Escape does not skip while a round is strict or a
    /// Lockdown runs (<see cref="BubbleCountScheduler.RoundKey"/>), so the line follows both, also when the Lockdown
    /// starts or ends with the round on screen.</summary>
    internal static class LockdownEscHint
    {
        public static void Follow(Window window, Control hint, bool strict)
        {
            void Show() => hint.IsVisible = !strict && LockdownService.Current?.IsActive != true;
            void Changed() { if (Dispatcher.UIThread.CheckAccess()) Show(); else Dispatcher.UIThread.Post(Show); }
            Show();
            LockdownService? lockdown = null;
            window.Opened += (_, _) =>
            {
                if (lockdown != null || (lockdown = LockdownService.Current) == null) return;
                lockdown.LockdownActivated += Changed;
                lockdown.LockdownDeactivated += Changed;
                Show();
            };
            window.Closed += (_, _) =>
            {
                if (lockdown == null) return;
                lockdown.LockdownActivated -= Changed;
                lockdown.LockdownDeactivated -= Changed;
                lockdown = null;
            };
        }
    }
}
