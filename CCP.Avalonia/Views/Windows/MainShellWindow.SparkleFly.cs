using Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services.Prizes;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    /// <summary>WPF MainWindow.SparkleFly.cs: the panel's side of the Sparkles flight; stars land on the header
    /// wallet's star, drawn on the event FX layer over the whole window.</summary>
    public partial class MainShellWindow
    {
        private PanelSparkleFlightHost? _sparkleFlightHost;

        private void InitializeSparkleFly()
        {
            _sparkleFlightHost ??= new PanelSparkleFlightHost(this);
            SparkleFlightDirector.Register(_sparkleFlightHost);
        }

        /// <summary>Where the panel's stars start for a source (tests read it).</summary>
        internal Control? SparkleOriginFor(SparkleSource source) => _sparkleFlightHost?.OriginFor(source);

        private void ShutdownSparkleFly()
        {
            if (_sparkleFlightHost != null) SparkleFlightDirector.Unregister(_sparkleFlightHost);
        }

        private sealed class PanelSparkleFlightHost : ISparkleFlightHost
        {
            private readonly MainShellWindow _w;
            public PanelSparkleFlightHost(MainShellWindow w) => _w = w;
            public Window Window => _w;
            public Panel? FlightPanel => _w.Named<Grid>("EventFxHost");
            public Control? WalletStar => _w.HeaderWallet?.Star;
            // WPF MainWindow.SparkleFly.cs:31-33: a winter gift flies from the present on the title bar; a
            // level-up came from "you": the profile bubble, the same honest origin THE BANK uses.
            public Control? OriginFor(SparkleSource source) =>
                source == SparkleSource.Gift ? WinterGiftButton.Current
                : source == SparkleSource.Discovery ? _w._exploreStep
                : source == SparkleSource.LevelUp ? _w.Named<Control>("BtnProfileBubble") : null;
            public void HoldCount(int value) => _w.HeaderWallet?.HoldShown(value);
            // The header readout has no tween: a release is always a snap.
            public void ReleaseCount(bool snap = false) { _w.HeaderWallet?.ReleaseShown(); _w.RefreshSparkleWalletBalance(); }
            public void Kick(bool settle) => _w.HeaderWallet?.Kick(settle);
        }
    }
}
