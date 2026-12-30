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
    }
}
