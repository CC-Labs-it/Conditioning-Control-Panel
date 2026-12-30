using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;

namespace ConditioningControlPanel.Avalonia
{
    /// <summary>
    /// <c>ShowDialog</c> that survives a hidden owner. Avalonia throws "Cannot show window with
    /// non-visible owner" when the shell sits in the tray or behind the launcher; WPF shows the
    /// dialog anyway, modal against every window. So a hidden owner is swapped for any visible
    /// window the player can reach from the taskbar (the launcher, a game) and the dialog stays modal; with none
    /// it opens ownerless with its own taskbar entry and the task still yields the value passed to
    /// <c>Close(result)</c>. A tray overlay, the tube or EMI's desk never owns it. In the parent namespace,
    /// so every view sees it without a using.
    /// </summary>
    internal static class OwnedDialog
    {
        // Close(object) stores the result here; ShowDialog reads it back on Closed. No public getter.
        private static readonly FieldInfo? DialogResult =
            typeof(Window).GetField("_dialogResult", BindingFlags.Instance | BindingFlags.NonPublic);

        internal static bool IsUsableOwner(Window? candidate, Window? dialog) =>
            candidate is { IsVisible: true }
            && candidate.WindowState != WindowState.Minimized
            && !ReferenceEquals(candidate, dialog);

        public static Task<T> ShowDialogSafe<T>(this Window dialog, Window? owner)
        {
            if (!IsUsableOwner(owner, dialog))
                owner = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?
                    .Windows.FirstOrDefault(w => w.ShowInTaskbar && IsUsableOwner(w, dialog));
            if (owner != null) return dialog.ShowDialog<T>(owner);
            // Nothing on screen to sit over (the panel in the tray or minimized): its own taskbar entry keeps it
            // reachable, even for a dialog that hides from the taskbar when owned.
            dialog.ShowInTaskbar = true;
            if (dialog.WindowStartupLocation == WindowStartupLocation.CenterOwner)
                dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            var done = new TaskCompletionSource<T>();
            dialog.Closed += (_, _) =>
                done.TrySetResult(DialogResult?.GetValue(dialog) is T r ? r : default!);
            dialog.Show();
            return done.Task;
        }

        public static Task ShowDialogSafe(this Window dialog, Window? owner) => dialog.ShowDialogSafe<object?>(owner);

        /// <summary>On real Linux X11/XWayland, ShowDialog sets WM_TRANSIENT_FOR and _NET_WM_WINDOW_TYPE_DIALOG,
        /// which causes KWin/Mutter to center the window on the owner's monitor and block fullscreen over panels.
        /// Showing top-level while disabling the owner keeps modal interaction without WM dialog clamping.
        /// Windows and headless runs (even with DISPLAY set) stay on ShowDialogSafe. Tests can override this seam.</summary>
        internal static Func<bool> UseTopLevelFullscreenDialog = () =>
            OperatingSystem.IsLinux() && Platform.X11Overlay.IsAvailable
            && (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?
                .Windows.Any(w => Platform.X11Overlay.BackendOf(w.TryGetPlatformHandle()) == Platform.OverlayBackend.X11) == true;

        public static Task<T> ShowFullscreenDialogSafe<T>(this Window dialog, Window? owner)
        {
            if (!UseTopLevelFullscreenDialog()) return dialog.ShowDialogSafe<T>(owner);
            if (owner is not { IsVisible: true })
                owner = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?
                    .Windows.FirstOrDefault(w => w.IsVisible && w.ShowInTaskbar && w != dialog);
            bool disabledOwner = false;
            if (owner != null && owner.IsEnabled)
            {
                owner.IsEnabled = false;
                disabledOwner = true;
            }
            if (owner == null) dialog.ShowInTaskbar = true;
            var done = new TaskCompletionSource<T>();
            EventHandler? onOwnerClosed = null;
            void RestoreOwner()
            {
                if (owner == null) return;
                if (onOwnerClosed != null) { owner.Closed -= onOwnerClosed; onOwnerClosed = null; }
                if (disabledOwner) { owner.IsEnabled = true; disabledOwner = false; }
                if (owner.IsVisible) owner.Activate();
            }
            if (owner != null)
            {
                onOwnerClosed = (_, _) => { if (dialog.IsVisible) dialog.Close(); };
                owner.Closed += onOwnerClosed;
            }
            dialog.Closed += (_, _) =>
            {
                RestoreOwner();
                done.TrySetResult(DialogResult?.GetValue(dialog) is T r ? r : default!);
            };
            try { dialog.Show(); }
            catch
            {
                RestoreOwner();
                throw;
            }
            return done.Task;
        }

        public static Task ShowFullscreenDialogSafe(this Window dialog, Window? owner) =>
            dialog.ShowFullscreenDialogSafe<object?>(owner);
    }
}
