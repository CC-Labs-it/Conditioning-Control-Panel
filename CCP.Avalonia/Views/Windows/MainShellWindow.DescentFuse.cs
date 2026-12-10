// Port of ConditioningControlPanel/MainWindow/MainWindow.DescentFuse.cs: the header spark, its
// hover readout and the corner clock, driven by Core DescentCountdownService (App.DescentCountdown).
// Plus the live zero opener of WPF Services/Descent/DescentShowDirector.cs:130-170.
//
// Zero handling and the bounded post-zero retry are in MainShellWindow.DescentFuseShows.cs. The
// shows themselves are retired on both heads (DescentFuseWindow.ShowsRetired, WPF DescentFuseWindow.xaml.cs:173),
// so their room sounds play on neither.
using System;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Styling;
using ConditioningControlPanel.Services.Descent;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        private static readonly IBrush FuseGoldBrush = new ImmutableSolidColorBrush(Color.FromRgb(0xE0, 0xB0, 0x52));
        private static readonly IBrush FuseNeutralDigits = new ImmutableSolidColorBrush(Color.FromRgb(0xC9, 0xC4, 0xD6));

        private int _fuseLastDimStep;
        private bool _fuseClosed;
        private TextBlock? _fuseTooltipDigits;
        private global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop? _fuseBreath;

        /// <summary>WPF InitializeDescentFuse: two subscriptions and one catch-up paint.</summary>
        internal void InitializeDescentFuse()
        {
            try
            {
                var fuse = App.DescentCountdown;
                if (fuse is null) return;
                void PhaseChanged(object? sender, DescentFusePhaseChangedEventArgs e) { if (!_fuseClosed) ApplyFusePhase(e.Current); }
                void Tick(object? sender, TimeSpan remaining) { if (!_fuseClosed) OnFuseTick(remaining); }
                var settings = CoreSettings.Current;
                void SettingsChanged(object? sender, PropertyChangedEventArgs e)
                {
                    if (e.PropertyName != nameof(settings.DescentMigrationCompleted)) return;
                    // WPF DescentMigrationService.cs:233-234 calls MainWindow.DescentFuse.cs:60-64.
                    // An ack can arrive after zero has disarmed the countdown's timer.
                    if (Dispatcher.UIThread.CheckAccess()) RefreshFuseChrome();
                    else Dispatcher.UIThread.Post(RefreshFuseChrome);
                }
                fuse.PhaseChanged += PhaseChanged;
                fuse.Tick += Tick;
                InitializeFuseShows(fuse);
                settings.PropertyChanged += SettingsChanged;
                // WPF MainWindow.DescentFuse.cs:101-109 guards shutdown; also release subscriptions here.
                Closed += (_, _) =>
                {
                    _fuseClosed = true;
                    fuse.PhaseChanged -= PhaseChanged;
                    fuse.Tick -= Tick;
                    settings.PropertyChanged -= SettingsChanged;
                    _fuseBreath?.Stop();
                };
                // AttachModSwitch already painted the live step; avoid a second palette rewrite.
                _fuseLastDimStep = fuse.DimStep;
                ApplyFusePhase(fuse.LastAnnouncedPhase);
            }
            catch (Exception ex) { Log.Debug("[Fuse] Header surfaces could not be wired: {E}", ex.Message); }
        }

        // WPF MainWindow.DescentFuse.cs:122-129,209-213: repaint only when the step changes.
        private void RefreshFuseChrome()
        {
            if (_fuseClosed) return;
            var step = App.DescentCountdown?.DimStep ?? 0;
            if (step == _fuseLastDimStep) return;
            _fuseLastDimStep = step;
            RefreshThemeAwareElements();
        }

        private void OnFuseTick(TimeSpan remaining)
        {
            var text = DescentFuseCopy.TMinus(remaining);
            if (_fuseTooltipDigits != null) _fuseTooltipDigits.Text = text;
            if (Named<Border>("FuseCornerReadout") is { IsVisible: true })
            {
                if (Named<TextBlock>("FuseCornerDigits") is { } digits) digits.Text = text;
                ApplyFusePresence();
            }
            RefreshFuseChrome();
        }

        /// <summary>WPF ApplyFusePhase: the whole surface state for a phase, from scratch.</summary>
        internal void ApplyFusePhase(DescentFusePhase phase)
        {
            if (Named<Grid>("FuseSparkHost") is { } spark)
            {
                var show = phase >= DescentFusePhase.Whisper && phase < DescentFusePhase.Zero;
                spark.IsVisible = show;
                var glyph = Named<Control>("FuseSparkGlyph");
                if (show && _fuseBreath is null && glyph != null)
                {
                    // WPF MotionFx.GlowBreath(glyph, 0.45, 1.0, 3.8) (MotionFx.cs:230-246: AutoReverse,
                    // SineEase InOut, 30 fps) on the beat (P82); reduced motion parks it lit.
                    _fuseBreath = new global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop(glyph, t =>
                        glyph.Opacity = 0.45 + 0.55 * global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop.Breath(t, 3.8));
                    if (ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.AllowAmbientLoops) _fuseBreath.Start();
                }
                else if (!show && _fuseBreath != null)
                {
                    _fuseBreath.Stop();
                    _fuseBreath = null;
                    if (glyph != null) glyph.Opacity = 1.0;
                }
                // The last-hour size bump, snapped (WPF FuseSparkScale).
                if (spark.RenderTransform is ScaleTransform scale)
                    scale.ScaleX = scale.ScaleY = show && phase >= DescentFusePhase.Vigil ? 1.25 : 1.0;

                // The hover readout arrives at Clock and not before.
                if (phase >= DescentFusePhase.Clock && phase < DescentFusePhase.Zero)
                {
                    var remaining = DescentFuseCopy.TMinus(App.DescentCountdown?.Remaining ?? TimeSpan.Zero);
                    // Built once and kept (WPF BuildFuseTooltip), so ticks retype it in place.
                    if (_fuseTooltipDigits != null) _fuseTooltipDigits.Text = remaining;
                    else ToolTip.SetTip(spark, NewFuseTip(_fuseTooltipDigits = new TextBlock
                    {
                        Text = remaining,
                        [!TextBlock.FontFamilyProperty] = new DynamicResourceExtension("Font.Mono"),
                        FontSize = 14,
                        Foreground = FuseNeutralDigits,
                    }));
                }
                else
                {
                    ToolTip.SetTip(spark, null);
                    _fuseTooltipDigits = null;
                }
            }

            if (Named<Border>("FuseCornerReadout") is { } corner)
            {
                var show = phase >= DescentFusePhase.Vigil && phase < DescentFusePhase.Zero;
                corner.IsVisible = show;
                if (show && Named<TextBlock>("FuseCornerDigits") is { } digits)
                {
                    // Terminal turns the digits gold.
                    digits.Foreground = phase >= DescentFusePhase.Terminal ? FuseGoldBrush : FuseNeutralDigits;
                    digits.Text = DescentFuseCopy.TMinus(App.DescentCountdown?.Remaining ?? TimeSpan.Zero);
                    ApplyFusePresence();
                }
            }
            RefreshFuseChrome();
        }

        private static Border NewFuseTip(TextBlock digits) => new()
        {
            Child = digits,
            Background = new SolidColorBrush(Color.FromArgb(0xE0, 0x0A, 0x05, 0x14)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xE0, 0xB0, 0x52)),
            BorderThickness = new global::Avalonia.Thickness(1),
            Padding = new global::Avalonia.Thickness(9, 4, 9, 4),
        };

        /// <summary>WPF ApplyFusePresence: only when the server actually said N (0 is a reading).</summary>
        private void ApplyFusePresence()
        {
            if (Named<TextBlock>("FuseCornerPresence") is not { } line) return;
            var count = App.DescentCountdown?.VigilCount;
            line.IsVisible = count is >= 0;
            if (count is >= 0) line.Text = DescentFuseCopy.Presence(count.Value);
        }

        /// <summary>WPF DescentShowDirector live zero: nothing to reveal to an answered account.</summary>
        internal static DescentFuseWindow? OpenLiveFuseShow()
        {
            var s = CoreSettings.Current;
            if (s.DescentMigrationCompleted || DescentMigrationChoices.IsValid(s.PendingDescentMigrationChoice))
            {
                Log.Information("[Fuse] Zero, but the question is already answered - no live show.");
                return null;
            }
            return DescentFuseWindow.Open(DescentShowKind.Live);
        }
        /// <summary>
        /// WPF DescentShowDirector.RunFirstLightReveal (:428-475): bring the shell forward, then
        /// <see cref="BeginSpiralFirstLight"/>. No arguments, no server; since the ceremony retired
        /// the owner's capture rig is its only caller there too. No window = the reveal is skipped,
        /// the unlock is not lost.
        /// </summary>
        internal static void RunFirstLightReveal()
        {
            if (!global::Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
            {
                global::Avalonia.Threading.Dispatcher.UIThread.Post(RunFirstLightReveal);
                return;
            }
            try
            {
                Log.Information("[Fuse] First light: the spiral is being revealed to this account for the first time.");
                if (Current is not { IsLoaded: true } main)
                {
                    Log.Debug("[Fuse] First light: no main window - the spiral is unlocked, the reveal is skipped.");
                    return;
                }
                try
                {
                    if (main.WindowState == WindowState.Minimized) main.WindowState = WindowState.Normal;
                    main.Activate();
                }
                catch (Exception ex) { Log.Debug("[Fuse] First light could not bring the window forward: {Error}", ex.Message); }
                main.BeginSpiralFirstLight();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "[Fuse] The first-light reveal failed on the way to the spiral room. The spiral itself is unlocked.");
            }
        }

        /// <summary>WPF MainWindow.SpiralRoom.cs:96: navigate through the real door FIRST (the
        /// tab's entry repaint must not stomp the reveal), then let the room play it.</summary>
        internal void BeginSpiralFirstLight()
        {
            try
            {
                ShowTab(SpiralRoom.TabKey);
                Named<Tabs.SpiralTabView>("SpiralTab")?.BeginFirstLight();
            }
            catch (Exception ex) { Log.Warning(ex, "[Spiral] the first light could not open in the room"); }
        }
    }
}
