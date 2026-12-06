using Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Services.PrizeCounter;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    /// <summary>WPF LauncherWindow (ICounterSheetDoor): the counter sheet slides down under the launcher's top bar,
    /// its wallet chip left clear as the door. Mounted on the first press (WPF warms it 1.2 s after the launcher shows).</summary>
    public partial class LauncherWindow : Games.ICounterSheetDoor
    {
        private CounterSheetView? _counterSheet;

        CounterSheetView? Games.ICounterSheetDoor.CounterSheet =>
            _counterSheet ??= this.FindControl<Panel>("RootGrid") is { } root && this.FindControl<Control>("TitleBar") is { } bar
                ? CounterSheetView.Mount(this, root, bar, CounterSheetRules.FromLauncher, () => this.FindControl<Control>("SpChip"))
                : null;
    }
}
