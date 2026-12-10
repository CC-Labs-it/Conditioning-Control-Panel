using Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Services.PrizeCounter;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    /// <summary>WPF LauncherWindow (ICounterSheetDoor): the counter sheet slides down under the launcher's top bar,
    /// its wallet chip left clear as the door. Mounted with the window (WPF LauncherWindow.xaml.cs:71), so its page
    /// warms 1.2 s after the launcher shows and the first press does not wait on a cold page.</summary>
    public partial class LauncherWindow : Games.ICounterSheetDoor
    {
        private CounterSheetView? _counterSheet;

        CounterSheetView? Games.ICounterSheetDoor.CounterSheet =>
            _counterSheet ??= this.FindControl<Panel>("RootGrid") is { } root && this.FindControl<Control>("TitleBar") is { } bar
                // WPF xaml.cs:71 mounts it at the veil's index: the Lockdown veil stays the top layer over the sheet too.
                ? CounterSheetView.Mount(this, root, bar, CounterSheetRules.FromLauncher, () => this.FindControl<Control>("SpChip"),
                    insertAt: this.FindControl<Control>("LockdownVeil") is { } veil ? root.Children.IndexOf(veil) : -1)
                : null;

        /// <summary>WPF constructor's Mount: the sheet is in the tree from the start (its warm-up waits for the window).</summary>
        private void MountCounterSheet()
        {
            if (((Games.ICounterSheetDoor)this).CounterSheet is { } sheet && this.FindControl<Control>("LockdownVeil") is { IsVisible: true })
                sheet.SetVeiled(true);   // a veil already up when the sheet mounts (HookVeil runs first)
        }
    }
}
