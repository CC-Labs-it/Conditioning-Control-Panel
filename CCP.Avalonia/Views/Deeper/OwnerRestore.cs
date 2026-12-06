using Avalonia.Controls;
using Avalonia.Threading;

namespace ConditioningControlPanel.Avalonia.Views.Deeper;

internal static class OwnerRestore
{
    internal static void OnClosed(Window window)
    {
        if (window.Owner is not Window owner) return;
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                if (owner.WindowState != WindowState.Minimized && owner.IsLoaded)
                    owner.Activate();
            }
            catch { }
        }, DispatcherPriority.ApplicationIdle);
    }
}
