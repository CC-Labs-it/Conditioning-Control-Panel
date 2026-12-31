using Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    /// <summary>The dressing room's sheet (Games.DressingRoomHost): a second counter sheet under the same header bar
    /// the wallet sits in, mounted on the first hanger press. It has no wallet hole in its scrim, so the counter's
    /// door is covered while the room is down.</summary>
    public partial class MainShellWindow : Games.IDressingRoomDoor
    {
        private CounterSheetView? _dressingSheet;

        CounterSheetView? Games.IDressingRoomDoor.DressingSheet =>
            _dressingSheet ??= HeaderWallet?.Parent?.Parent is Control bar && Named<Grid>("RootGrid") is { } root
                ? CounterSheetView.Mount(this, root, bar, "dressing", warm: false)   // DressingRoomHost warms it with its own page
                : null;
    }
}
