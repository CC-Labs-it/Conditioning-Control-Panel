using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Possession;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Possession;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The three Lockdown shipping blockers (docs/avalonia-decisions.html, Lockdown / Emergency
/// Exit): the phrase path works under Strict Lock through the real controls, keys are ignored only at
/// the global layer, and a killed run gets its panic key and Strict Lock back.</summary>
public sealed class LockdownTests
{
    private static void EnsureApp()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    [Fact]
    public async Task DurationPickerIncludesFortyAndFiftyMinutesInOrder()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            EnsureApp();
            var tab = new LockdownTabView();
            var picker = tab.FindControl<ComboBox>("CmbLockdownDuration")!;
            Assert.Equal(new[] { "5", "10", "15", "20", "30", "40", "50", "60", "120", "240" },
                picker.Items.OfType<ComboBoxItem>().Select(item => item.Tag?.ToString()).ToArray());
            Assert.Equal("20", ((ComboBoxItem)picker.SelectedItem!).Tag?.ToString());
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task LockdownArtworkUsesTheShippedSideHeroAndEmergencyPlates()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            EnsureApp();
            var tab = new LockdownTabView();
            var win = new Window { Content = tab };
            win.Show();
            try
            {
                var side = tab.FindControl<Image>("ImgLockdownFeature");
                Assert.NotNull(side);
                Assert.NotNull(side.Source);
                Assert.True(ConditioningControlPanel.Avalonia.Controls.HoverPop.GetIsEnabled(side));
                Assert.Equal(new Thickness(10), side.Margin);
                var hero = Assert.IsType<global::Avalonia.Media.ImageBrush>(
                    tab.FindControl<Border>("LockdownHeroArt")!.Background);
                Assert.Same(side.Source, hero.Source);
                Assert.NotNull(Assert.IsType<global::Avalonia.Media.ImageBrush>(
                    tab.FindControl<Border>("EEFacePlate")!.Background).Source);
            }
            finally { win.Close(); }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task ArtworkWaitsForAttachAndResolvesTheSideOnlyOnceOnFirstShow()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            EnsureApp();
            var previous = CoreModArt.OverridePathProvider;
            var reads = 0;
            CoreModArt.OverridePathProvider = path => { reads++; return null; };
            Window? win = null;
            try
            {
                var tab = new LockdownTabView();
                Assert.Equal(0, reads);
                Assert.Null(tab.FindControl<Image>("ImgLockdownFeature")!.Source);
                win = new Window { Content = tab };
                win.Show();
                Assert.Equal(1, reads);
                Assert.NotNull(tab.FindControl<Image>("ImgLockdownFeature")!.Source);
                Assert.NotNull(Assert.IsType<global::Avalonia.Media.ImageBrush>(
                    tab.FindControl<Border>("EEFacePlate")!.Background).Source);
            }
            finally { win?.Close(); CoreModArt.OverridePathProvider = previous; }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task ArtworkTracksModSwitchesOnlyWhileAttachedAndRefreshesOnReattach()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            EnsureApp();
            var previous = CoreModArt.OverridePathProvider;
            var tab = new LockdownTabView();
            var win = new Window { Content = tab };
            var png = Path.GetTempFileName();
            using (var source = global::Avalonia.Platform.AssetLoader.Open(
                new Uri("avares://CCP.Avalonia/Resources/lockdown/emergency_exit.png")))
            using (var target = File.Create(png)) source.CopyTo(target);
            try
            {
                win.Show();
                var side = tab.FindControl<Image>("ImgLockdownFeature")!;
                var before = side.Source;
                var requested = false;
                CoreModArt.OverridePathProvider = path =>
                {
                    if (path == "lockdown_icon.png") { requested = true; return png; }
                    throw new InvalidOperationException("Emergency Exit must use built-in art");
                };
                void Switch() => CoreMods.RaiseModChanged(null,
                    new ConditioningControlPanel.Models.ModPackage(new ConditioningControlPanel.Models.ModManifest(), null, false));
                Switch();
                Dispatcher.UIThread.RunJobs();
                Assert.True(requested);
                Assert.NotSame(before, side.Source);
                Assert.Same(side.Source, Assert.IsType<global::Avalonia.Media.ImageBrush>(
                    tab.FindControl<Border>("LockdownHeroArt")!.Background).Source);
                using var expected = new global::Avalonia.Media.Imaging.Bitmap(png);
                Assert.Equal(expected.PixelSize, Assert.IsType<global::Avalonia.Media.Imaging.Bitmap>(side.Source).PixelSize);
                win.Content = null;
                requested = false;
                Switch();
                Dispatcher.UIThread.RunJobs();
                Assert.False(requested);
                CoreModArt.OverridePathProvider = null;
                win.Content = tab;
                Assert.NotSame(before, side.Source);
                Assert.NotEqual(expected.PixelSize, Assert.IsType<global::Avalonia.Media.Imaging.Bitmap>(side.Source).PixelSize);
            }
            finally { win.Close(); CoreModArt.OverridePathProvider = previous; File.Delete(png); }
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmergencyExitPressUsesSixtyMsOutAndOneFortyMsHome(bool repressDuringRelease)
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            EnsureApp();
            using var ld = LockdownService.Current = new LockdownService();
            var tab = new LockdownTabView();
            var win = new Window { Content = tab, Width = 1200, Height = 1000 };
            win.Show();
            try
            {
                ld.Activate(TimeSpan.FromMinutes(30));
                Dispatcher.UIThread.RunJobs();
                tab.BtnEmergencyExit.BringIntoView();
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                var root = tab.FindControl<Grid>("EERoot")!;
                // Same stepped ClockBase pattern as SharedDeeperThemeTests. Avalonia 12 keeps
                // the clock contract internal; no wall-clock sleeps or timing races here.
                const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                var clockType = typeof(global::Avalonia.Animation.Animatable).Assembly
                    .GetType("Avalonia.Animation.ClockBase", throwOnError: true)!;
                var clock = Activator.CreateInstance(clockType, nonPublic: true)!;
                var pulse = clockType.GetMethod("Pulse", any | System.Reflection.BindingFlags.Instance)!;
                var clockProperty = (AvaloniaProperty)typeof(global::Avalonia.Animation.Animatable)
                    .GetField("ClockProperty", any | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
                root.SetValue(clockProperty, clock);
                void Step(double ms) => pulse.Invoke(clock, new object[] { TimeSpan.FromMilliseconds(ms) });
                void ScaleIs(double expected)
                {
                    Assert.Equal(expected, root.RenderTransform!.Value.M11, 5);
                    Assert.Equal(expected, root.RenderTransform.Value.M22, 5);
                }
                var p = tab.BtnEmergencyExit.TranslatePoint(new Point(40, 40), win)!.Value;
                win.MouseDown(p, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                // Fluent also scales the outer button on its own clock. The WPF press belongs
                // to EERoot only, so the hit target must stay put during the animation.
                Assert.Equal(global::Avalonia.Matrix.Identity, tab.BtnEmergencyExit.RenderTransform!.Value);
                var down = Assert.IsType<global::Avalonia.Animation.TransformOperationsTransition>(Assert.Single(root.Transitions!));
                Assert.Equal(TimeSpan.FromMilliseconds(60), down.Duration);
                Assert.IsType<global::Avalonia.Animation.Easings.QuadraticEaseOut>(down.Easing);
                // WPF LockdownTabView.xaml.cs:330-342: EaseOut halfway down, then settled.
                Step(0); Step(30);
                ScaleIs(0.97375);
                Step(60);
                ScaleIs(0.965);
                win.MouseUp(p, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                var up = Assert.IsType<global::Avalonia.Animation.TransformOperationsTransition>(Assert.Single(root.Transitions!));
                Assert.Equal(TimeSpan.FromMilliseconds(140), up.Duration);
                Assert.IsType<global::Avalonia.Animation.Easings.QuadraticEaseInOut>(up.Easing);
                Step(1000); Step(1070);
                ScaleIs(0.9825);
                Step(1140);
                ScaleIs(1.0);

                // The click must not reflow the card under the cursor (an unbounded notice line
                // widened the card 119 px on Linux, 2026-11-06; WPF shows no notice at all).
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(p, tab.BtnEmergencyExit.TranslatePoint(new Point(40, 40), win)!.Value);

                // WPF BeginAnimation (LockdownTabView.xaml.cs:330-342) starts a reversal
                // from the current animated scale, including release before the press settles.
                win.MouseDown(p, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                Step(2000); Step(2030);
                ScaleIs(0.97375);
                var reversalSamples = new System.Collections.Generic.List<double>();
                root.PropertyChanged += (_, e) =>
                {
                    if (e.Property == Visual.RenderTransformProperty && root.RenderTransform is { } transform)
                        reversalSamples.Add(transform.Value.M11);
                };
                win.MouseUp(p, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                Assert.All(reversalSamples, scale => Assert.InRange(scale, 0.97375 - 0.000001, 1.0));
                ScaleIs(0.97375); // no jump to the old press target
                Step(3000); Step(3070);
                ScaleIs(0.986875);
                if (repressDuringRelease)
                {
                    reversalSamples.Clear();
                    win.MouseDown(p, MouseButton.Left);
                    Dispatcher.UIThread.RunJobs();
                    Assert.All(reversalSamples, scale => Assert.InRange(scale, 0.965 - 0.000001, 0.986875 + 0.000001));
                    ScaleIs(0.986875); // no jump to the old release target
                    Step(4000); Step(4030);
                    ScaleIs(0.97046875);
                    Step(4060);
                    ScaleIs(0.965);
                    win.MouseUp(p, MouseButton.Left);
                    Dispatcher.UIThread.RunJobs();
                    Step(5000); Step(5140);
                }
                else Step(3140);
                ScaleIs(1.0);

                // WPF LockdownTabView.xaml:466: MouseLeave releases even under capture.
                win.MouseDown(p, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                Step(6000); Step(6030);
                ScaleIs(0.97375);
                win.MouseMove(new Point(1, 1), RawInputModifiers.LeftMouseButton);
                Dispatcher.UIThread.RunJobs();
                Step(7000); Step(7140);
                ScaleIs(1.0);
                win.MouseMove(p, RawInputModifiers.LeftMouseButton);
                Dispatcher.UIThread.RunJobs();
                Step(8000); Step(8060);
                ScaleIs(1.0); // MouseEnter does not start another WPF press
                win.MouseUp(p, MouseButton.Left);
                win.MouseDown(p, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                Step(9000); Step(9030);
                ScaleIs(0.97375); // a new mouse-down arms the press again
                Step(9060);
                ScaleIs(0.965);
                win.MouseUp(p, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                Step(10000); Step(10140);
                ScaleIs(1.0);
            }
            finally
            {
                ld.Deactivate();
                LockdownService.Current = null;
                win.Close();
            }
            return Task.CompletedTask;
        });
    }

    private static void Arm(bool forceStrict, bool disablePanic)
    {
        var s = CoreSettings.Current;
        s.PanicKeyEnabled = true;
        s.PanicKey = "F8";
        s.StrictLockEnabled = false;
        s.LockdownForceStrictLock = forceStrict;
        s.LockdownDisablePanicKey = disablePanic;
    }

    /// <summary>Row C8: Settings > Devices holds the panic checkbox only when the Lockdown really switched the panic
    /// key off; a Lockdown that could not write its recovery file forced nothing and holds nothing.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThePanicCheckboxHoldFollowsWhatTheLockdownReallyForced(bool written)
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            EnsureApp();
            Arm(forceStrict: true, disablePanic: true);
            using var ld = LockdownService.Current = new LockdownService { RecoveryWriter = (_, _) => written };
            var devices = new ConditioningControlPanel.Avalonia.Views.Controls.AppSettings.DevicesSettingsSection();
            try
            {
                ld.Activate(TimeSpan.FromMinutes(30));
                devices.ApplyLockdownHold();
                Assert.Equal(!written, devices.FindControl<CheckBox>("ChkNoPanic")!.IsEnabled);
                Assert.Equal(written, ConditioningControlPanel.Services.LockdownStrictHold.HoldsNow);
            }
            finally
            {
                ld.Deactivate();
                LockdownService.Current = null;
            }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task ExitInstructionsAreVisibleThroughoutAnActiveLockdown()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            EnsureApp();
            using var ld = LockdownService.Current = new LockdownService();
            var tab = new LockdownTabView();
            var win = new Window { Content = tab };
            try
            {
                win.Show();
                var instructions = tab.FindControl<TextBlock>("TxtLockdownExitHow");
                Assert.NotNull(instructions);
                Assert.False(instructions.IsEffectivelyVisible);

                ld.Activate(TimeSpan.FromMinutes(30));
                Dispatcher.UIThread.RunJobs();

                Assert.True(instructions.IsEffectivelyVisible);
                Assert.Contains("let me out", instructions.Text);
                Assert.True(PossessionTree.GetExclude(instructions));
                Assert.False(tab.TxtLockdownExit.IsEffectivelyVisible);

                ld.Deactivate();
                Dispatcher.UIThread.RunJobs();
                Assert.False(instructions.IsEffectivelyVisible);
            }
            finally
            {
                ld.Deactivate();
                LockdownService.Current = null;
                win.Close();
            }

            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task PhraseTypedThroughTheRealControlsEndsALockdownUnderStrictLock()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            EnsureApp();
            Arm(forceStrict: true, disablePanic: true);
            var ld = LockdownService.Current = new LockdownService();
            var tab = new LockdownTabView();
            var win = new Window { Content = tab, Width = 1200, Height = 1000 };
            win.Show();
            try
            {
                ld.Activate(TimeSpan.FromMinutes(30));
                Dispatcher.UIThread.RunJobs();
                Assert.True(CoreSettings.Current.StrictLockEnabled);
                Assert.True(tab.LockdownActivePanel.IsVisible);
                Assert.False(tab.LockdownSetupPanel.IsVisible);

                // The slab opens a game (WPF LockdownTabView.xaml.cs:355-365, no notice); the phrase still works.
                tab.BtnEmergencyExit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.NotNull(EmergencyExitWindow.Current);
                Assert.False(tab.TxtLockdownExit.IsVisible);
                Assert.True(ld.IsActive);

                void FiveTaps()
                {
                    Dispatcher.UIThread.RunJobs();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();   // hit testing reads the last frame
                    Dispatcher.UIThread.RunJobs();
                    var p = tab.TxtLockdownTimer.TranslatePoint(
                        new Point(20, tab.TxtLockdownTimer.Bounds.Height / 2), win)!.Value;   // on the digits
                    for (var i = 0; i < 5; i++)
                    {
                        win.MouseDown(p, MouseButton.Left);
                        win.MouseUp(p, MouseButton.Left);
                        Dispatcher.UIThread.RunJobs();
                    }
                }
                void Type(string text)
                {
                    tab.TxtLockdownExit.Focus();
                    win.KeyTextInput(text);
                    win.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                    Dispatcher.UIThread.RunJobs();
                }

                FiveTaps();
                Assert.True(tab.TxtLockdownExit.IsVisible);
                Type("let me in");                      // wrong: box cleared + hidden, still locked
                Assert.False(tab.TxtLockdownExit.IsVisible);
                Assert.True(ld.IsActive);

                FiveTaps();
                Type("let me out");
                Dispatcher.UIThread.RunJobs();
                Assert.False(ld.IsActive);
                Assert.Null(EmergencyExitWindow.Current);
                Assert.False(CoreSettings.Current.StrictLockEnabled);   // the pre-lockdown value
                Assert.True(CoreSettings.Current.PanicKeyEnabled);
                Assert.True(tab.LockdownSetupPanel.IsVisible);
            }
            finally
            {
                ld.Dispose();
                LockdownService.Current = null;
                win.Close();
            }
            return Task.CompletedTask;
        });
    }

    /// <summary>Activate with the shell hidden (tray / behind the launcher): Avalonia's ShowDialog
    /// threw "Cannot show window with non-visible owner"; WPF shows the consent anyway, so the
    /// dialog opens ownerless and its answer still activates.</summary>
    [Fact]
    public async Task ActivateWithTheShellHiddenShowsTheConsentAndActivates()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            EnsureApp();
            Arm(forceStrict: false, disablePanic: false);
            var oldPremium = CoreEntitlement.HasPremiumProvider;
            CoreEntitlement.HasPremiumProvider = () => true;
            var ld = LockdownService.Current = new LockdownService();
            var shell = new MainShellWindow();
            WarningDialog? shown = null;
            void OnOpened(object? s, RoutedEventArgs e) => shown ??= s as WarningDialog;
            using var hook = Window.WindowOpenedEvent.AddClassHandler<WarningDialog>(OnOpened);
            try
            {
                shell.Show();
                Dispatcher.UIThread.RunJobs();
                shell.Hide();
                var tab = shell.Named<LockdownTabView>("LockdownTab")!;
                tab.CmbLockdownDuration.SelectedIndex = 0;
                tab.BtnActivateLockdown.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();

                Assert.NotNull(shown);
                Assert.True(shown!.IsVisible);
                shown.FindControl<CheckBox>("ChkConfirm")!.IsChecked = true;
                shown.FindControl<Button>("BtnConfirm")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Assert.True(ld.IsActive);
            }
            finally
            {
                shown?.Close();
                CoreEntitlement.HasPremiumProvider = oldPremium;
                ld.Dispose();
                LockdownService.Current = null;
                shell.RequestExit();
            }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task GlobalPanicStopAndExitAreRefusedUnderLockdownAndWorkAfter()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            EnsureApp();
            Arm(forceStrict: false, disablePanic: false);   // panic flag stays on: only Lockdown refuses
            var s = CoreSettings.Current;
            var ld = LockdownService.Current = new LockdownService();
            var shell = new MainShellWindow();
            shell.Show();
            var closed = false;
            shell.Closed += (_, _) => closed = true;
            var t0 = new DateTime(2026, 1, 1, 12, 0, 0);
            try
            {
                CoreEngine.StoppedHook = shell.OnEngineStopped;
                s.FlashEnabled = true;
                shell.StartEngine();
                ld.Activate(TimeSpan.FromMinutes(30));
                Assert.True(s.PanicKeyEnabled);

                shell.HandlePanicKeyPress(t0);
                shell.HandlePanicKeyPress(t0.AddSeconds(0.5));   // a double press would exit
                MainShellWindow.StopEverything();                // tray panic
                shell.RequestExit();
                shell.Close();                                   // the X
                Dispatcher.UIThread.RunJobs();
                Assert.True(CoreEngine.IsRunning);
                Assert.False(closed);

                // A TextBox in the same window still takes keys: only the global layer is ignored.
                var box = new TextBox();
                shell.Content = box;
                Dispatcher.UIThread.RunJobs();
                box.Focus();
                shell.KeyTextInput("typed");
                Assert.Equal("typed", box.Text);

                ld.Deactivate();
                shell.HandlePanicKeyPress(t0.AddSeconds(10));
                Assert.False(CoreEngine.IsRunning);
            }
            finally
            {
                CoreEngine.StoppedHook = null;
                CoreEngine.Stop();
                ld.Dispose();
                LockdownService.Current = null;
                s.FlashEnabled = false;
                shell.RequestExit();
            }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task APresetLoadedMidLockdownCannotSwitchStrictLockOff()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            EnsureApp();
            Arm(forceStrict: true, disablePanic: false);
            var s = CoreSettings.Current;
            s.BubbleCountStrictLock = true;
            var ld = LockdownService.Current = new LockdownService();
            var shell = new MainShellWindow();
            shell.Show();
            try
            {
                var tab = shell.Named<PresetsTabView>("PresetsTab")!;
                var loose = ConditioningControlPanel.Models.Preset.FromSettings(s, "Loose");
                loose.StrictLockEnabled = loose.BubbleCountStrictLock = false;
                ld.Activate(TimeSpan.FromMinutes(30));
                Assert.True(tab.LoadPreset(loose));
                Assert.True(s.StrictLockEnabled && s.BubbleCountStrictLock);   // WPF LockdownStrictHold.Keep
                ld.Deactivate();
                Assert.True(tab.LoadPreset(loose));
                Assert.False(s.BubbleCountStrictLock);                         // no lockdown: the preset wins
            }
            finally
            {
                ld.Dispose();
                LockdownService.Current = null;
                s.BubbleCountStrictLock = false;
                shell.RequestExit();
            }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task TheSlabTripsTheWireHoldsChasterAndShowsNoNoticeLikeWpf()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            EnsureApp();
            Arm(forceStrict: true, disablePanic: true);
            CoreSettings.Current.HideLockdownTimer = true;
            var ld = LockdownService.Current = new LockdownService();
            var chaster = ConditioningControlPanel.Avalonia.Platform.ChasterHead.Service =
                ConditioningControlPanel.Avalonia.Platform.ChasterHead.Create("sandbox", null);
            var holds = 0;
            chaster.LockChanged += () => holds++;
            string? kind = null;
            ld.EscapeAttempted += a => kind = a.Kind;
            var tab = new LockdownTabView();
            var win = new Window { Content = tab };
            win.Show();
            try
            {
                ld.Activate(TimeSpan.FromMinutes(30));
                Dispatcher.UIThread.RunJobs();
                string[] VisibleText() => tab.GetVisualDescendants().OfType<TextBlock>()
                    .Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "").ToArray();
                var beforeClick = VisibleText();

                tab.BtnEmergencyExit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(ConditioningControlPanel.Services.Possession.EscapeKinds.EmergencyExit, kind);
                Assert.Equal(1, holds);
                // WPF BtnEmergencyExit_Click only opens the games. The hint is already visible.
                var shown = VisibleText();
                Assert.Equal(beforeClick, shown);
                Assert.Single(shown, t => t.Contains("let me out"));
                Assert.DoesNotContain(shown, t => t.Contains("29:5") || t.Contains("not on this build"));
                Assert.True(ld.IsActive);
            }
            finally
            {
                ld.Dispose();
                LockdownService.Current = null;
                ConditioningControlPanel.Avalonia.Platform.ChasterHead.Service = null;
                CoreSettings.Current.HideLockdownTimer = false;
                win.Close();
            }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void RemainingFollowsAMonotonicUtcClockNotTheWallClock()
    {
        Arm(forceStrict: false, disablePanic: false);
        var now = new DateTime(2026, 10, 25, 0, 30, 0, DateTimeKind.Utc);   // the EU fall-back night
        using var ld = new LockdownService { UtcNow = () => now };
        ld.Activate(TimeSpan.FromMinutes(30));
        now = now.AddMinutes(10);
        Assert.Equal(TimeSpan.FromMinutes(20), ld.Remaining);   // local time went back an hour; UTC did not
        ld.Deactivate();
        Assert.Equal(TimeSpan.FromMinutes(10), ld.LastActiveDuration);
    }

    [Fact]
    public async Task TheTimerRunningOutEndsTheLockdown()
    {
        Arm(forceStrict: true, disablePanic: true);
        var now = DateTime.UtcNow;
        using var ld = new LockdownService { UtcNow = () => now };
        ld.Activate(TimeSpan.FromMinutes(5));
        now = now.AddMinutes(6);
        for (var i = 0; i < 40 && ld.IsActive; i++) await Task.Delay(100);   // the 1 s countdown tick
        Assert.False(ld.IsActive);
        Assert.True(CoreSettings.Current.PanicKeyEnabled);
        Assert.False(CoreSettings.Current.StrictLockEnabled);
    }

    /// <summary>Row B144: re-based on a settings service over a file of the test's own. The record now goes only
    /// with a save that reached disk, so the test proves the deletion through a real save and reads the values back
    /// from disk with a fresh service (it used to read memory with no settings service at all).</summary>
    [Fact]
    public void AKilledLockdownGetsThePanicKeyAndStrictLockBackOnTheNextStart()
    {
        var oldProvider = CoreSettings.ServiceProvider;
        var dir = Directory.CreateTempSubdirectory("ccp-lockdown-killed-").FullName;
        var settingsPath = Path.Combine(dir, "settings.json");
        var record = Path.Combine(CorePaths.UserData, "lockdown_recovery.json");
        var service = new SettingsService(settingsPath);
        CoreSettings.ServiceProvider = () => service;
        var killed = new LockdownService();
        try
        {
            Arm(forceStrict: true, disablePanic: true);
            Assert.True(service.TrySaveImmediate());
            killed.Activate(TimeSpan.FromMinutes(30));
            Assert.True(service.TrySaveImmediate());   // an ordinary save puts the Lockdown's values on disk
            Assert.False(new SettingsService(settingsPath).Current.PanicKeyEnabled);
            Assert.True(File.Exists(record));

            // The process dies here: no Deactivate. The next start runs the recovery first.
            service = new SettingsService(settingsPath);
            LockdownService.RecoverIfNeeded();
            Assert.False(File.Exists(record));
            var disk = new SettingsService(settingsPath).Current;
            Assert.True(disk.PanicKeyEnabled);
            Assert.False(disk.StrictLockEnabled);
        }
        finally
        {
            killed.Dispose();
            CoreSettings.ServiceProvider = oldProvider;
            try { File.Delete(record); } catch { }
            Directory.Delete(dir, true);
        }
    }

    /// <summary>WPF 605c451ae: an empty or broken recovery file (a kill mid-write) still means a lockdown was
    /// interrupted, and the settings on disk may carry its panic-off. It fails OPEN (LockdownExitRule.UnreadableRecovery):
    /// panic on, Strict Lock off. It used to restore nothing, leaving the panic key off for good.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("{\"StrictLockEnabled\":tr")]
    [InlineData("null")]
    public void AnUnreadableRecoveryFile_FailsOpen(string content)
    {
        // Row B144: re-based on a settings service of the test's own; the file goes with the save, read from disk.
        var oldProvider = CoreSettings.ServiceProvider;
        var dir = Directory.CreateTempSubdirectory("ccp-lockdown-unreadable-").FullName;
        var settingsPath = Path.Combine(dir, "settings.json");
        var path = Path.Combine(CorePaths.UserData, "lockdown_recovery.json");
        var service = new SettingsService(settingsPath);
        CoreSettings.ServiceProvider = () => service;
        try
        {
            (service.Current.PanicKeyEnabled, service.Current.StrictLockEnabled) = (false, true);   // a lockdown's own values, left on disk
            Assert.True(service.TrySaveImmediate());
            Directory.CreateDirectory(CorePaths.UserData);
            File.WriteAllText(path, content);
            LockdownService.RecoverIfNeeded();
            Assert.False(File.Exists(path));
            var disk = new SettingsService(settingsPath).Current;
            Assert.True(disk.PanicKeyEnabled);
            Assert.False(disk.StrictLockEnabled);
        }
        finally
        {
            CoreSettings.ServiceProvider = oldProvider;
            try { File.Delete(path); } catch { }
            Directory.Delete(dir, true);
        }
    }

    /// <summary>WPF 605c451ae LockdownExitRule.PhraseMatches: the same words typed full-width, with a doubled space
    /// or a touch keyboard's period still open the lockdown; other words never do.</summary>
    [Theory]
    [InlineData("let me out", true)]
    [InlineData("ｌｅｔ　ｍｅ　ｏｕｔ", true)]
    [InlineData("Let  me out.", true)]
    [InlineData("let me in", false)]
    [InlineData("please let me out", false)]
    public void TheExitPhrase_IsForgivingAboutTyping_NeverAboutWords(string typed, bool opens)
    {
        Arm(forceStrict: true, disablePanic: true);
        using var ld = new LockdownService();
        ld.Activate(TimeSpan.FromMinutes(30));
        Assert.Equal(opens, ld.TryExitWithPhrase(typed));
        Assert.Equal(!opens, ld.IsActive);
        if (ld.IsActive) ld.Deactivate();
        Assert.True(CoreSettings.Current.PanicKeyEnabled);
    }

    /// <summary>WPF LockdownTabView.xaml:455-456,552-553 and Possession.cs:81-86: both lockdown escape
    /// controls carry Exclude (inherited to their subtrees) so neither the Possession target walk nor
    /// PossessionPointer ever tracks or claims them.</summary>
    [Fact]
    public async Task EmergencyExitAndSecretExitBoxAreExcludedFromPossessionAndPointerTracking()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            EnsureApp();
            Arm(forceStrict: false, disablePanic: false);
            var ld = LockdownService.Current = new LockdownService();
            var shell = new MainShellWindow();
            var pointer = new PossessionPointer();
            var hovered = 0;
            var pressed = 0;
            pointer.HoverChanged += c => { if (c != null) hovered++; };
            pointer.Pressed += _ => pressed++;
            try
            {
                shell.Show();
                shell.ShowTab("lockdown");
                ld.Activate(TimeSpan.FromMinutes(30));
                Dispatcher.UIThread.RunJobs();
                var tab = shell.Named<LockdownTabView>("LockdownTab")!;
                tab.TxtLockdownExit.IsVisible = true;
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();

                var eeRoot = tab.FindControl<Grid>("EERoot")!;
                Assert.True(PossessionTree.GetExclude(tab.BtnEmergencyExit));
                Assert.True(PossessionTree.GetExclude(tab.TxtLockdownExit));
                Assert.True(PossessionTree.GetExclude(eeRoot));

                Assert.Null(PossessionPointer.Interesting(tab.BtnEmergencyExit));
                Assert.Null(PossessionPointer.Interesting(eeRoot));
                Assert.Null(PossessionPointer.Interesting(tab.TxtLockdownExit));
                Assert.All(tab.BtnEmergencyExit.GetVisualDescendants(), v => Assert.Null(PossessionPointer.Interesting(v)));
                Assert.All(tab.TxtLockdownExit.GetVisualDescendants(), v => Assert.Null(PossessionPointer.Interesting(v)));

                pointer.Attach(shell);
                var now = DateTime.Now;
                pointer.Move(new Point(10, 10), tab.BtnEmergencyExit, now);
                pointer.Press(new Point(10, 10), tab.BtnEmergencyExit, now.AddMilliseconds(20));
                pointer.Move(new Point(20, 20), eeRoot, now.AddMilliseconds(40));
                pointer.Move(new Point(30, 30), tab.TxtLockdownExit, now.AddMilliseconds(60));
                pointer.Press(new Point(30, 30), tab.TxtLockdownExit, now.AddMilliseconds(80));
                Assert.Null(pointer.Hovered);
                Assert.Null(pointer.LastClicked);
                Assert.Equal(0, hovered);
                Assert.Equal(0, pressed);

                shell.InvalidatePossessionTargets();
                var targets = ((IPossessionHost)shell).Targets;
                Assert.DoesNotContain(targets, t => t.Visual is Visual v && (v == tab.BtnEmergencyExit || tab.BtnEmergencyExit.IsVisualAncestorOf(v)));
                Assert.DoesNotContain(targets, t => t.Visual is Visual v && (v == tab.TxtLockdownExit || tab.TxtLockdownExit.IsVisualAncestorOf(v)));
            }
            finally
            {
                pointer.Detach();
                ld.Dispose();
                LockdownService.Current = null;
                shell.RequestExit();
                shell.Close();
            }
            return Task.CompletedTask;
        });
    }
}
