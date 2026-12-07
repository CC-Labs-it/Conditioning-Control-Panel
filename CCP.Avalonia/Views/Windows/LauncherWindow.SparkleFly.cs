using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services.Prizes;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    /// <summary>WPF LauncherWindow.SparkleFly.cs: the launcher's side of the Sparkles flight; stars land on the wallet
    /// chip's star, the chip's number held while they fly. Nothing flies over the Lockdown veil.</summary>
    public partial class LauncherWindow
    {
        private bool _spFlightHold;
        private StarKick? _chipKick;
        private LauncherSparkleFlightHost? _flightHost;

        private void InitializeSparkleFly()
        {
            _flightHost ??= new LauncherSparkleFlightHost(this);
            SparkleFlightDirector.Register(_flightHost);
            Closed += (_, _) => SparkleFlightDirector.Unregister(_flightHost);
        }

        private sealed class LauncherSparkleFlightHost : ISparkleFlightHost
        {
            private readonly LauncherWindow _w;
            public LauncherSparkleFlightHost(LauncherWindow w) => _w = w;
            public Window Window => _w;
            public Panel? FlightPanel => _w.FindControl<Panel>("RootGrid");
            public Control? WalletStar => _w.SpChip.IsVisible && _w.FindControl<Control>("LockdownVeil") is not { IsVisible: true }
                ? SparkleStar.FindStar(_w.SpChip) : null;
            public Control? OriginFor(SparkleSource source) => null;
            public void HoldCount(int value) => _w.HoldChipCount(value);
            public void ReleaseCount(bool snap = false) => _w.ReleaseChipCount(snap);
            public void Kick(bool settle) => _w.KickChipStar(settle);
        }

        private void HoldChipCount(int value)
        {
            _spFlightHold = true;
            _spTween.On = false;
            _spShown = value;
            SpReadout.Text = value.ToString("N0");
        }

        private void ReleaseChipCount(bool snap)
        {
            _spFlightHold = false;
            var sp = MainShellWindow.WalletDisplayBalance(CoreSettings.Current.SkillPoints);
            // Panic: straight onto the balance, no tween.
            if (snap && !double.IsNaN(_spShown)) { _spTween.On = false; _spShown = sp; SpReadout.Text = sp.ToString("N0"); return; }
            RefreshSpReadout(countUp: false);
        }

        private void KickChipStar(bool settle)
        {
            if (!global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.AllowTransitions || SpChip.IsPressed
                || SparkleStar.FindStar(SpChip) is not { } star) return;
            if (_chipKick == null)
            {
                var scale = new ScaleTransform(1, 1);
                star.RenderTransformOrigin = RelativePoint.Center;
                star.RenderTransform = scale;
                _chipKick = new StarKick(star, scale);
            }
            _chipKick.Kick(settle, 0.22, 0.45);
        }
    }
}
