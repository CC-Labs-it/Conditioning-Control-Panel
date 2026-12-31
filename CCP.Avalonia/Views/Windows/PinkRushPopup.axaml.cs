using System;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using ConditioningControlPanel.Localization;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    /// <summary>
    /// Popup window shown when Pink Rush activates, with a live countdown timer.
    ///
    /// PORTED from ConditioningControlPanel/Windows/PinkRushPopup.xaml.cs. Deviations:
    ///  - The constructor takes the boost's end time instead of re-reading
    ///    <c>CoreSettings.Current.PinkRushEndTime</c> on every tick. The render harness needs a
    ///    parameterless constructor that DRAWS, and headless that setting is null, which on the
    ///    WPF path closes the popup immediately - a blank PNG. Call shape is
    ///    <c>new PinkRushPopup(CoreSettings.Current.PinkRushEndTime.Value)</c>.
    ///  - <c>DoubleAnimation</c> on Opacity becomes a <see cref="DoubleTransition"/> plus a plain
    ///    Opacity assignment - Avalonia animates through the property system, not a Storyboard.
    ///  - WPF PositionWindow/PassiveToastWindow reuse AchievementPopup.PlacePassive, which
    ///    applies scaled corner placement and the X11/Win32 no-activate shim before showing.
    ///  - <c>App.Logger</c> becomes Serilog's static <c>Log</c>.
    /// </summary>
    public partial class PinkRushPopup : Window
    {
        private const double FadeMs = 300;

        private readonly DispatcherTimer _countdownTimer;
        private readonly DateTime _endTime;
        private readonly TextBlock _txtCountdown;

        /// <summary>Render/design constructor: a sample 60s boost so --render-view can draw it.</summary>
        internal PinkRushPopup() : this(DateTime.Now.AddSeconds(60))
        {
            // The fade-in cannot complete inside a headless render's two dispatcher passes, so the
            // PNG would capture a fully transparent window. Skip the animation for the render.
            Transitions = null;
            Opacity = 1;
        }

        /// <param name="endTime">When the boost expires - <c>AppSettings.PinkRushEndTime</c> on WPF.</param>
        public PinkRushPopup(DateTime endTime)
        {
            AvaloniaXamlLoader.Load(this);

            _endTime = endTime;
            _txtCountdown = this.FindControl<TextBlock>("TxtCountdown")!;

            // Mod overrides for the title and subtitle. Both TextBlocks carry a plain literal in
            // the markup (no {loc:Str} binding), so assigning Text is safe. CoreMods answers with
            // the vanilla default when no mod layer is up, which is what App.Mods == null gave WPF.
            this.FindControl<TextBlock>("TxtPinkRushTitle")!.Text = CoreMods.PinkRushName;
            this.FindControl<TextBlock>("TxtPinkRushSubtitle")!.Text = CoreMods.PinkRushDescription;

            AchievementPopup.PlacePassive(this, 20);

            _countdownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _countdownTimer.Tick += CountdownTimer_Tick;
            _countdownTimer.Start();

            // Update immediately
            UpdateCountdown();

            // Fade in
            Transitions = new Transitions
            {
                new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(FadeMs) }
            };
            Opacity = 0;
            Loaded += (_, _) => Opacity = 1;

            this.FindControl<Button>("BtnClose")!.Click += BtnClose_Click;
            AddHandler(InputElement.PointerPressedEvent, Window_PointerPressed, handledEventsToo: false);
        }

        private void CountdownTimer_Tick(object? sender, EventArgs e) => UpdateCountdown();

        private void UpdateCountdown()
        {
            var remaining = _endTime - DateTime.Now;
            if (remaining.TotalSeconds <= 0)
            {
                _countdownTimer.Stop();
                FadeOutAndClose();
                return;
            }

            _txtCountdown.Text = Loc.GetF("pink_rush_remaining", (int)remaining.TotalSeconds);
        }

        private void FadeOutAndClose()
        {
            try
            {
                Opacity = 0;
                DispatcherTimer.RunOnce(() => { try { Close(); } catch { /* already closing */ } },
                    TimeSpan.FromMilliseconds(FadeMs));
            }
            catch
            {
                try { Close(); } catch { /* already closing */ }
            }
        }

        private void BtnClose_Click(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e)
        {
            _countdownTimer.Stop();
            FadeOutAndClose();
        }

        private void Window_PointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            _countdownTimer.Stop();
            FadeOutAndClose();
        }

        protected override void OnClosed(EventArgs e)
        {
            _countdownTimer.Stop();
            base.OnClosed(e);
        }
    }
}
