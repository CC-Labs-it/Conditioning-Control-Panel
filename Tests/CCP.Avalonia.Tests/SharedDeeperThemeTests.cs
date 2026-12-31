using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Deeper;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel;
using ConditioningControlPanel.Models;
using Xunit;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class SharedDeeperThemeTests
{
    // WPF Controls.xaml:377,498; MainWindow.xaml:2237,2296.
    [Fact]
    public Task PinkAndOutlineButtonsSuppressKeyboardFocusAdorners() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        foreach (var (key, kind, suppress) in new[]
        {
            ("PinkButton", HudPlankKind.Plank, true), ("PinkButton", HudPlankKind.Chunky, true),
            ("OutlineButton", HudPlankKind.Plank, true), ("ActionButton", HudPlankKind.Plank, false),
            ("SecondaryButton", HudPlankKind.Plank, false),
        })
        {
            var button = new Button { Theme = Theme(key), Content = "Test" };
            HudPlank.SetKind(button, kind);
            var window = new Window { Content = button, Width = 200, Height = 100 };
            window.Show(); Dispatcher.UIThread.RunJobs();
            try
            {
                Assert.NotNull(button.Template);
                Assert.NotNull(AdornerLayer.GetAdornerLayer(button)!.DefaultFocusAdorner);
                Assert.Equal(suppress, button.IsSet(Control.FocusAdornerProperty));
                if (suppress) Assert.Null(button.FocusAdorner);
            }
            finally { window.Close(); }
        }
        var oldProvider = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        MainShellWindow? shell = null;
        try
        {
            shell = new MainShellWindow();
            shell.Show(); Dispatcher.UIThread.RunJobs();
            var start = shell.Named<Button>("BtnStart")!;
            var layer = AdornerLayer.GetAdornerLayer(start)!;
            Assert.NotNull(layer);
            Assert.True(start.Focus(NavigationMethod.Tab));
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(layer.Children, child => AdornerLayer.GetAdornedElement(child) == start);
        }
        finally { shell?.Close(); CoreSettings.ServiceProvider = oldProvider; }
        return Task.CompletedTask;
    });

    [Fact]
    public Task TimelineRowsKeepTheirLocalReplacementChrome() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        // WPF Views/Deeper/DeeperEditorWindow.xaml:1112-1146 replaces Inputs.xaml rows.
        Setup();
        var editor = new DeeperEditorWindow();
        try
        {
            editor.Show();
            var list = editor.ItemsListBox;
            list.SelectedIndex = 0;
            list.ScrollIntoView(0);
            Dispatcher.UIThread.RunJobs();
            var row = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0));
            Assert.NotSame(Theme("InputListBoxItemTheme"), row.Theme);
            Assert.Same(Application.Current!.FindResource(typeof(ListBoxItem)), row.Theme);
            Assert.Equal(new CornerRadius(3), row.CornerRadius);
            Assert.Equal(new Thickness(6, 3), row.Padding);
            var plate = row.GetVisualDescendants().OfType<global::Avalonia.Controls.Presenters.ContentPresenter>()
                .Single(p => p.Name == "PART_ContentPresenter");
            Assert.Equal(new CornerRadius(3), plate.CornerRadius);
            Assert.Same(editor.FindResource("DeeperAccentTransparent40Brush"), plate.Background);
            row.IsEnabled = false;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, row.Opacity); // no Inputs.xaml 0.45 fade in the replacement template
        }
        finally { editor.Close(); }
        return Task.CompletedTask;
    });

    private static void Setup()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }
    private static ControlTheme Theme(string key) => (ControlTheme)Application.Current!.FindResource(key)!;
    private static Border Plate(Control control) => control.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "bd");

    [Fact]
    public Task RoundButtonsKeepCallerColorsAndMatchHoverPressDisabled() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        foreach (var (key, radius) in new[] { ("DeeperRoundButton", 8), ("DeeperRoundIconButton", 6) })
        {
            var button = new Button { Theme = Theme(key), Content = "Test", Width = 120, Height = 40,
                Background = Brushes.Red, BorderBrush = Brushes.Blue, BorderThickness = new Thickness(2), Padding = new Thickness(9), FontSize = 17 };
            var window = new Window { Content = button, Width = 200, Height = 100 };
            window.Show(); HeadlessFrame.Publish(window);
            try
            {
                var plate = Plate(button);
                Assert.Equal(new CornerRadius(radius), plate.CornerRadius);
                Assert.Same(button.Background, plate.Background);
                Assert.Same(button.BorderBrush, plate.BorderBrush);
                Assert.Equal(button.Padding, plate.Padding);
                Assert.Equal(17, button.FontSize);
                window.MouseMove(new Point(100, 50)); Dispatcher.UIThread.RunJobs();
                Assert.Equal(0.85, plate.Opacity);
                window.MouseDown(new Point(100, 50), MouseButton.Left); Dispatcher.UIThread.RunJobs();
                Assert.Equal(0.70, plate.Opacity);
                window.MouseUp(new Point(100, 50), MouseButton.Left);
                button.IsEnabled = false; Dispatcher.UIThread.RunJobs();
                Assert.Equal(0.40, plate.Opacity);
            }
            finally { window.Close(); }
        }
        await Task.CompletedTask;
    });

    [Fact]
    public Task CheckedIconUsesTheAccentAndSixPixelCorners() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var toggle = new ToggleButton { Theme = Theme("DeeperRoundIconToggleButton"), Content = "Lock", Background = Brushes.Transparent };
        var window = new Window { Content = toggle, Width = 200, Height = 100 };
        window.Show(); HeadlessFrame.Publish(window);
        try
        {
            Assert.Equal(new CornerRadius(6), Plate(toggle).CornerRadius);
            Assert.Same(toggle.Background, Plate(toggle).Background);
            window.MouseMove(new Point(100, 50));
            window.MouseDown(new Point(100, 50), MouseButton.Left);
            window.MouseUp(new Point(100, 50), MouseButton.Left); Dispatcher.UIThread.RunJobs();
            Assert.True(toggle.IsChecked);
            Assert.Equal(Application.Current!.FindResource("DeeperAccentTransparent20Brush"), Plate(toggle).Background);
            Assert.Equal(0.85, Plate(toggle).Opacity);
        }
        finally { window.Close(); }
        await Task.CompletedTask;
    });

    [Fact]
    public Task ActionSecondaryOutlinePressIn80msAndReleaseWithBackEase03() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var release = (Transitions)Application.Current!.FindResource("PressReleaseTransitions")!;
        var press = (Transitions)Application.Current!.FindResource("PressDownTransitions")!;
        var releaseTween = Assert.IsType<TransformOperationsTransition>(Assert.Single(release));
        Assert.Equal(TimeSpan.FromMilliseconds(150), releaseTween.Duration);
        var ease = Assert.IsType<global::ConditioningControlPanel.Avalonia.Theme.BackEaseOutAmplitude>(releaseTween.Easing);
        Assert.Equal(0.3, ease.Amplitude);
        // WPF BackEase EaseOut, Amplitude 0.3: 1 - (x^3 - 0.3 x sin(pi x)), x = 1 - t.
        Assert.Equal(0.0, ease.Ease(0), 9);
        Assert.Equal(0.629068, ease.Ease(0.2), 5);
        Assert.Equal(1.025, ease.Ease(0.5), 9);
        Assert.Equal(1.0, ease.Ease(1), 9);
        Assert.Equal(TimeSpan.FromMilliseconds(80), Assert.IsType<TransformOperationsTransition>(Assert.Single(press)).Duration);
        foreach (var key in new[] { "ActionButton", "SecondaryButton", "OutlineButton" })
        {
            var button = new Button { Theme = Theme(key), Content = "Test", Width = 120, Height = 40 };
            var window = new Window { Content = button, Width = 200, Height = 100 };
            window.Show(); HeadlessFrame.Publish(window);
            try
            {
                var border = button.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "border");
                Assert.Same(release, border.Transitions);
                var clock = new TestAnimationClock();
                border.SetValue(TestAnimationClock.Property, clock.Instance);
                double Scale() => border.RenderTransform?.Value.M11 ?? 1.0;   // settled release = no transform
                // Press: 80 ms linear 1 -> 0.97 (the 150 ms BackEase would sit at 0.9811 at 30 ms, not done at 80).
                window.MouseMove(new Point(100, 50));
                window.MouseDown(new Point(100, 50), MouseButton.Left); Dispatcher.UIThread.RunJobs();
                Assert.Same(press, border.Transitions);
                clock.Step(0); clock.Step(40);
                Assert.Equal(0.985, Scale(), 4);
                clock.Step(80);
                Assert.Equal(0.97, Scale(), 4);
                // Release: 150 ms BackEase 0.3 0.97 -> 1 (the 80 ms linear tween would read 0.98125 at 30 ms).
                window.MouseUp(new Point(100, 50), MouseButton.Left); Dispatcher.UIThread.RunJobs();
                Assert.Same(release, border.Transitions);
                clock.Step(1000); clock.Step(1030);
                Assert.Equal(0.97 + 0.03 * 0.629068, Scale(), 4);
                clock.Step(1075);
                Assert.Equal(0.97 + 0.03 * 1.025, Scale(), 4);
                clock.Step(1150);
                Assert.Equal(1.0, Scale(), 4);
            }
            finally { window.Close(); }
        }
        await Task.CompletedTask;
    });

    // WPF Controls.xaml:262-267,298-303; real consumer Features/SpiralFeatureControl.xaml:102-105.
    [Fact]
    public Task SpiralToggleUsesDirectionalKnobTimingAndOvershoot() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        CoreSettings.Current.SpiralRandomize = false;
        var view = new global::ConditioningControlPanel.Avalonia.Views.Features.SpiralFeatureControl();
        var window = new Window { Content = view, Width = 1000, Height = 800 };
        window.Show(); Dispatcher.UIThread.RunJobs();
        try
        {
            var toggle = view.FindControl<CheckBox>("ChkRandomize")!;
            // WPF 7.4.5: the switch sits in the Extras OptionSection, closed by default; open it (IsOpen alone never writes the remembered state).
            var extras = toggle.GetVisualAncestors().OfType<global::ConditioningControlPanel.Avalonia.Views.Features.OptionSection>().First();
            extras.IsOpen = true; Dispatcher.UIThread.RunJobs();
            Assert.Same(Theme("ToggleStyle"), toggle.Theme);
            var thumb = toggle.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "thumb");
            var clock = new StepClock();
            thumb.SetValue(StepClock.Property, clock.Instance);
            double X() => thumb.RenderTransform!.Value.M31;
            void CheckTransition(double milliseconds, double amplitude)
            {
                var tween = Assert.IsType<TransformOperationsTransition>(Assert.Single(thumb.Transitions!));
                Assert.Equal(TimeSpan.FromMilliseconds(milliseconds), tween.Duration);
                Assert.Equal(amplitude, Assert.IsType<global::ConditioningControlPanel.Avalonia.Theme.BackEaseOutAmplitude>(tween.Easing).Amplitude);
            }
            // Space exercises the same CheckBox event and persisted setting as a pointer click.
            Assert.True(toggle.Focus());
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " "); Dispatcher.UIThread.RunJobs();
            Assert.True(toggle.IsChecked);
            Assert.True(CoreSettings.Current.SpiralRandomize);
            CheckTransition(340, 0.6);
            clock.Step(0); clock.Step(170);
            Assert.Equal(22 * 1.175, X(), 4);
            clock.Step(340);
            Assert.Equal(22, X(), 4);
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " "); Dispatcher.UIThread.RunJobs();
            Assert.False(toggle.IsChecked);
            Assert.False(CoreSettings.Current.SpiralRandomize);
            CheckTransition(300, 0.35);
            clock.Step(340); clock.Step(490);
            Assert.Equal(22 * (1 - 1.05), X(), 4);
            clock.Step(640);
            Assert.Equal(0, X(), 4);
        }
        finally { window.Close(); }
        await Task.CompletedTask;
    });

    // WPF Controls.xaml:257,295 SnapshotAndReplace starts a reversal at the visible position.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ToggleReversesFromItsAnimatedPosition(bool reverseToOn) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var toggle = new CheckBox { Theme = Theme("ToggleStyle"), IsChecked = false };
        var other = new CheckBox { Theme = Theme("ToggleStyle"), IsChecked = false };
        var window = new Window { Content = new StackPanel { Children = { toggle, other } }, Width = 200, Height = 100 };
        window.Show(); Dispatcher.UIThread.RunJobs();
        try
        {
            Border Thumb(CheckBox box) => box.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "thumb");
            var thumb = Thumb(toggle);
            var transitions = thumb.Transitions;
            var original = Assert.Single(transitions!);
            var clock = new StepClock();
            thumb.SetValue(StepClock.Property, clock.Instance);
            double X() => thumb.RenderTransform!.Value.M31;
            toggle.IsChecked = true; Dispatcher.UIThread.RunJobs();
            clock.Step(0);
            double now = 85;
            if (reverseToOn)
            {
                clock.Step(340);
                toggle.IsChecked = false; Dispatcher.UIThread.RunJobs();
                clock.Step(340);
                now = 415;
            }
            clock.Step(now);
            var before = X();
            Assert.InRange(before, 1, 21); // interrupt travel, not a settled endpoint
            toggle.IsChecked = reverseToOn; Dispatcher.UIThread.RunJobs();
            Assert.Equal(before, X(), 6);
            var tween = Assert.IsType<TransformOperationsTransition>(Assert.Single(thumb.Transitions!));
            Assert.Equal(TimeSpan.FromMilliseconds(reverseToOn ? 340 : 300), tween.Duration);
            Assert.Equal(0.35, Assert.IsType<global::ConditioningControlPanel.Avalonia.Theme.BackEaseOutAmplitude>(
                Assert.IsType<TransformOperationsTransition>(Assert.Single(Thumb(other).Transitions!)).Easing).Amplitude);
            clock.Step(now);
            Assert.Equal(before, X(), 6);
            clock.Step(now + (reverseToOn ? 170 : 150));
            var target = reverseToOn ? 22 : 0;
            Assert.Equal(before + (target - before) * (reverseToOn ? 1.175 : 1.05), X(), 4);
            clock.Step(now + (reverseToOn ? 340 : 300));
            Assert.Equal(target, X(), 4);
            Assert.Same(transitions, thumb.Transitions);
            Assert.Same(original, tween);
            Assert.NotSame(thumb.Transitions, Thumb(other).Transitions);
        }
        finally { window.Close(); }
        await Task.CompletedTask;
    });

    // Restack b179 (#3773 #3989).
    // WPF Controls.xaml:272-277,308-314. Exercise a real click on the shared toggle.
    [Fact]
    public Task ToggleSparkSnapshotsTheOnDecayAndFadesOutOver80ms() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var toggle = new CheckBox { Theme = Theme("ToggleStyle"), Width = 44, Height = 22 };
        var window = new Window { Content = toggle, Width = 200, Height = 100 };
        window.Show(); Dispatcher.UIThread.RunJobs();
        try
        {
            var spark = toggle.GetVisualDescendants().OfType<global::Avalonia.Controls.Shapes.Ellipse>().Single(b => b.Name == "spark");
            var clock = new StepClock();
            spark.SetValue(StepClock.Property, clock.Instance);
            void Click()
            {
                window.MouseDown(new Point(100, 50), MouseButton.Left);
                window.MouseUp(new Point(100, 50), MouseButton.Left); Dispatcher.UIThread.RunJobs();
            }
            Click(); Assert.True(toggle.IsChecked);
            clock.Step(0); clock.Step(60);
            Assert.Equal(0.9, spark.Opacity, 4);
            clock.Step(100);
            double visible = spark.Opacity;
            Assert.InRange(visible, 0.7, 0.9);
            Click(); Assert.False(toggle.IsChecked);
            clock.Step(100); // Replacement starts at the visible ON value, without a snap.
            Assert.Equal(visible, spark.Opacity, 4);
            clock.Step(140);
            Assert.Equal(visible / 2, spark.Opacity, 4);
            clock.Step(180);
            Assert.Equal(0, spark.Opacity, 4);
            // A fresh ON restarts the one-shot; a settled OFF stays dark.
            Click(); clock.Step(200); clock.Step(260);
            Assert.Equal(0.9, spark.Opacity, 4);
            clock.Step(650);
            Assert.Equal(0, spark.Opacity, 4);
            Click(); clock.Step(700); clock.Step(780);
            Assert.Equal(0, spark.Opacity, 4);
            Click(); clock.Step(800); clock.Step(860);
            Assert.Equal(0.9, spark.Opacity, 4);
            window.Content = null; Dispatcher.UIThread.RunJobs();
            clock.Step(900);
            Assert.Equal(0, spark.Opacity, 4);
        }
        finally { window.Close(); }
        await Task.CompletedTask;
    });

    // WPF Controls.xaml:278-290,295-314: OFF leaves the scale clock alone; ON starts at 0.4.
    [Fact]
    public Task ToggleSparkGrowthContinuesOnOffAndRestartsOnEachOn() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var toggle = new CheckBox { Theme = Theme("ToggleStyle"), Width = 44, Height = 22 };
        var window = new Window { Content = toggle, Width = 200, Height = 100 };
        window.Show(); Dispatcher.UIThread.RunJobs();
        try
        {
            var spark = toggle.GetVisualDescendants().OfType<global::Avalonia.Controls.Shapes.Ellipse>().Single(b => b.Name == "spark");
            var clock = new StepClock();
            spark.SetValue(StepClock.Property, clock.Instance);
            void Click()
            {
                window.MouseDown(new Point(100, 50), MouseButton.Left);
                window.MouseUp(new Point(100, 50), MouseButton.Left); Dispatcher.UIThread.RunJobs();
            }
            double Scale() => spark.RenderTransform!.Value.M11;
            Click(); clock.Step(0); clock.Step(100);
            Assert.Equal(0.4 + 2.6 * (1 - Math.Pow(350.0 / 450, 2)), Scale(), 4);
            Click(); clock.Step(200);
            Assert.Equal(0.4 + 2.6 * (1 - Math.Pow(250.0 / 450, 2)), Scale(), 4);
            Click(); clock.Step(200);
            Assert.Equal(0.4, Scale(), 4);
            clock.Step(425);
            Assert.Equal(2.35, Scale(), 4);
            clock.Step(650);
            Assert.Equal(3, Scale(), 4);
            Click(); clock.Step(900);
            Assert.Equal(3, Scale(), 4);
        }
        finally { window.Close(); }
        await Task.CompletedTask;
    });

    [Fact]
    public Task BlinkTrainerIncludeVideosUsesTheSparkOnItsLiveToggle() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var settings = CoreSettings.Current;
        var old = settings.BlinkTrainerIncludeVideos;
        var premium = CoreEntitlement.HasPremiumProvider;
        CoreEntitlement.HasPremiumProvider = () => true;
        settings.BlinkTrainerIncludeVideos = false;
        var tab = new BlinkTrainerTabView { IsVisible = false };
        var window = new Window { Content = tab, Width = 1400, Height = 1800 };
        try
        {
            window.Show(); tab.IsVisible = true; Dispatcher.UIThread.RunJobs();
            var toggle = tab.FindControl<CheckBox>("ToggleBlinkTrainerIncludeVideos")!;
            Assert.Same(Theme("ToggleStyle"), toggle.Theme);
            Assert.True(toggle.Focus());
            var spark = toggle.GetVisualDescendants().OfType<global::Avalonia.Controls.Shapes.Ellipse>().Single(b => b.Name == "spark");
            var clock = new StepClock();
            spark.SetValue(StepClock.Property, clock.Instance);
            void Press()
            {
                window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                Dispatcher.UIThread.RunJobs();
            }
            Press(); Assert.True(settings.BlinkTrainerIncludeVideos);
            clock.Step(0); clock.Step(100);
            Press(); Assert.False(settings.BlinkTrainerIncludeVideos);
            clock.Step(200);
            Assert.Equal(0.4 + 2.6 * (1 - Math.Pow(250.0 / 450, 2)), spark.RenderTransform!.Value.M11, 4);
        }
        finally
        {
            window.Close(); CoreEntitlement.HasPremiumProvider = premium;
            settings.BlinkTrainerIncludeVideos = old;
        }
        await Task.CompletedTask;
    });

    /// <summary>Hand-stepped animation clock, so transitions advance only when the test says so. Avalonia 12 made
    /// IClock internal, and the headless render clock is real time, so this reaches Avalonia's own ClockBase by
    /// reflection; a rename there fails loudly here instead of silently passing.</summary>
    private sealed class StepClock
    {
        private const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        private static readonly Type Base = typeof(Animatable).Assembly.GetType("Avalonia.Animation.ClockBase", throwOnError: true)!;
        private static readonly System.Reflection.MethodInfo Pulse = Base.GetMethod("Pulse", Any | System.Reflection.BindingFlags.Instance)!;
        public static readonly AvaloniaProperty Property =
            (AvaloniaProperty)typeof(Animatable).GetField("ClockProperty", Any | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        public readonly object Instance = Activator.CreateInstance(Base, nonPublic: true)!;
        public void Step(double ms) => Pulse.Invoke(Instance, new object[] { TimeSpan.FromMilliseconds(ms) });
    }

    [Fact]
    public Task EditorPlayerAndHubUseTheSharedThemes() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var oldMotion = CoreSettings.Current.MotionLevel;
        CoreSettings.Current.MotionLevel = MotionLevel.Off;
        var editor = new DeeperEditorWindow(new Enhancement { MediaType = MediaTypes.Audio }, null);
        var player = new EnhancementPlayerWindow(null, null);
        var hub = new DeeperTabView();
        var host = new Window { Content = hub, Width = 1100, Height = 780 };
        try
        {
            editor.Show(); player.Show(); host.Show(); Dispatcher.UIThread.RunJobs();
            Assert.Same(Theme("DeeperRoundIconToggleButton"), editor.FindControl<ToggleButton>("BtnCreatorLockToggle")!.Theme);
            // Named buttons, not Contains-any: one stray themed button must not hide a lost implicit style.
            Assert.Same(Theme("DeeperRoundButton"), editor.FindControl<Button>("BtnEditorHelp")!.Theme);
            Assert.Same(Theme("DeeperRoundButton"), player.FindControl<Button>("BtnOpenInEditor")!.Theme);
            Assert.Same(Theme("DeeperRoundButton"), player.FindControl<Button>("BtnPickAudio")!.Theme);
            Assert.Same(Theme("DeeperRoundButton"), hub.FindControl<Button>("BtnDeeperOpenPlayer")!.Theme);
        }
        finally { editor.Close(); player.Close(); host.Close(); CoreSettings.Current.MotionLevel = oldMotion; }
        await Task.CompletedTask;
    });
    [Theory]
    [InlineData(MotionLevel.Full, 90, 140, 120)]
    [InlineData(MotionLevel.Reduced, 45, 70, 60)]
    [InlineData(MotionLevel.Off, 0, 0, 0)]
    public void HudPlankHonoursMotionDurations(MotionLevel level, int press, int release, int hover)
    {
        Assert.Equal(press, HudPlank.DurationFor(true, false, level));
        Assert.Equal(release, HudPlank.DurationFor(false, true, level));
        Assert.Equal(hover, HudPlank.DurationFor(false, false, level));
    }

    [Theory]
    [InlineData(MotionLevel.Full, false, false, MotionLevel.Reduced)]
    [InlineData(MotionLevel.Full, true, true, MotionLevel.Reduced)]
    [InlineData(MotionLevel.Off, false, true, MotionLevel.Off)]
    public void HudPlankUsesOsAndGentleMotionCaps(MotionLevel setting, bool os, bool gentle, MotionLevel expected)
    {
        var oldProbe = ConditioningControlPanel.Avalonia.Platform.UiMotionPreference.OsProbe;
        var oldMotion = CoreSettings.Current.MotionLevel;
        var oldGentle = CoreSettings.Current.GentleVisuals;
        try
        {
            ConditioningControlPanel.Avalonia.Platform.UiMotionPreference.OsProbe = () => os;
            ConditioningControlPanel.Avalonia.Platform.UiMotionPreference.CacheStamp = long.MinValue;
            CoreSettings.Current.MotionLevel = setting;
            CoreSettings.Current.GentleVisuals = gentle;
            Assert.Equal(expected, HudPlank.Level);
        }
        finally
        {
            ConditioningControlPanel.Avalonia.Platform.UiMotionPreference.OsProbe = oldProbe;
            ConditioningControlPanel.Avalonia.Platform.UiMotionPreference.CacheStamp = long.MinValue;
            CoreSettings.Current.MotionLevel = oldMotion;
            CoreSettings.Current.GentleVisuals = oldGentle;
        }
    }

    [Theory]
    [InlineData(HudPlankKind.None, true, false, false, 0, 0)]
    [InlineData(HudPlankKind.Plank, true, false, false, 3, 0)]
    [InlineData(HudPlankKind.Chunky, true, false, false, 5, 0)]
    [InlineData(HudPlankKind.Plank, true, false, true, 5, -2)]
    [InlineData(HudPlankKind.Chunky, true, false, true, 7, -2)]
    [InlineData(HudPlankKind.Plank, true, true, true, 0, 2)]
    [InlineData(HudPlankKind.Chunky, true, true, true, 0, 2)]
    [InlineData(HudPlankKind.Plank, false, true, true, 0, 0)]
    [InlineData(HudPlankKind.Chunky, false, true, true, 0, 0)]
    public void HudPlankStateMatchesWpf(HudPlankKind kind, bool enabled, bool pressed, bool hovered,
        double drop, double travel)
    {
        Assert.Equal(drop, HudPlank.DropLength(kind, enabled, pressed, hovered));
        Assert.Equal(travel, HudPlank.Travel(enabled, pressed, hovered));
        if (kind != HudPlankKind.None)
            Assert.Equal(kind == HudPlankKind.Chunky ? 7 : 5, HudPlank.DropBaseHeight(kind));
    }

    [Fact]
    public void HudPlankReleasePassesTheWpfOvershootAtSixtyPercent()
    {
        // Releasing a hovered face: 2 -> -3 -> -2, sampled without a render clock.
        var spring = new HudPlank.ReleaseSpring(1.25);
        Assert.Equal(0, spring.Ease(0));
        Assert.Equal(1.25, spring.Ease(0.6));
        Assert.Equal(1.125, spring.Ease(0.8), 5);
        Assert.Equal(1, spring.Ease(1));
    }

    [Fact]
    public Task HudPlankFullMotionIsIndependentOfPriorGentleSetting() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var oldGentle = CoreSettings.Current.GentleVisuals;
        try
        {
            CoreSettings.Current.GentleVisuals = true;
            await HudPlanksRaiseTheStartRowAndTravelOnHoverPressRelease();
        }
        finally { CoreSettings.Current.GentleVisuals = oldGentle; }
    });

    [Fact]
    public Task HudPlanksRaiseTheStartRowAndTravelOnHoverPressRelease() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var settings = CoreSettings.Current;
        var oldMotion = settings.MotionLevel;
        var oldGentle = settings.GentleVisuals;
        var oldProbe = ConditioningControlPanel.Avalonia.Platform.UiMotionPreference.OsProbe;
        settings.MotionLevel = MotionLevel.Full;
        settings.GentleVisuals = false;
        ConditioningControlPanel.Avalonia.Platform.UiMotionPreference.OsProbe = () => true;
        ConditioningControlPanel.Avalonia.Platform.UiMotionPreference.CacheStamp = long.MinValue;
        static double Base(AvaloniaObject o, StyledProperty<double> p) => o.GetBaseValue(p) is { HasValue: true } v ? v.Value : double.NaN;
        try
        {
            Assert.Equal(MotionLevel.Full, HudPlank.Level);
            foreach (var (key, kind) in new[]
            {
                ("PinkButton", HudPlankKind.None), ("PinkButton", HudPlankKind.Plank), ("PinkButton", HudPlankKind.Chunky),
                ("SecondaryButton", HudPlankKind.None), ("SecondaryButton", HudPlankKind.Plank),
            })
            {
                var button = new Button { Theme = Theme(key), Content = "Test", Width = 120, Height = 40 };
                HudPlank.SetKind(button, kind);
                var window = new Window { Content = button, Width = 200, Height = 100 };
                window.Show(); Dispatcher.UIThread.RunJobs();
                try
                {
                    Control Part(string n) => button.GetVisualDescendants().OfType<Control>().Single(c => c.Name == n);
                    bool raised = kind != HudPlankKind.None;
                    Assert.Equal(raised, Part("DepthDrop").IsVisible);
                    Assert.Equal(raised, Part("DepthSheen").IsVisible);
                    Assert.Equal(raised, Part("DepthBevel").IsVisible);
                    if (key == "PinkButton") Assert.Equal(raised ? 0 : 1.5, ((Border)Part("border")).BorderThickness.Top);
                    bool chunky = kind == HudPlankKind.Chunky;
                    Assert.Same(Application.Current!.FindResource(chunky ? "DepthPlankSheen" : "DepthRaisedSheen"), ((Border)Part("DepthSheen")).Background);
                    Assert.Same(Application.Current!.FindResource(chunky ? "DepthPlankBevel" : "DepthRaisedBevel"), ((Border)Part("DepthBevel")).BorderBrush);
                    if (!raised) continue;

                    var drop = Part("DepthDrop");
                    double h = chunky ? 7 : 5;   // StartPx / RaisedPx + HoverLiftPx
                    Assert.Equal(h, drop.Height);
                    Assert.Equal(-h, drop.Margin.Bottom);
                    var slide = (TranslateTransform)Part("DepthFace").RenderTransform!;
                    var clock = new TestAnimationClock();
                    slide.SetValue(TestAnimationClock.Property, clock.Instance);
                    double Travel() => Base(slide, TranslateTransform.YProperty);
                    double Drop() => Base((ScaleTransform)drop.RenderTransform!, ScaleTransform.ScaleYProperty) * h;
                    // Rest: on the sheet, RaisedPx drop (StartPx for START).
                    Assert.Equal(0, Travel(), 3); Assert.Equal(chunky ? 5 : 3, Drop(), 3);
                    // Hover lifts 2 px and lengthens the drop by the same.
                    window.MouseMove(new Point(100, 50)); Dispatcher.UIThread.RunJobs();
                    Assert.Equal(-2, Travel(), 3); Assert.Equal(h, Drop(), 3);
                    // Press drops 2 px and the shadow goes; a plank SecondaryButton does not also squash.
                    window.MouseDown(new Point(100, 50), MouseButton.Left); Dispatcher.UIThread.RunJobs();
                    Assert.Equal(2, Travel(), 3); Assert.Equal(0, Drop(), 3);
                    if (key == "SecondaryButton") Assert.Null(Part("border").RenderTransform);
                    clock.Step(0); clock.Step(500);
                    Assert.Equal(2, slide.Y, 3);
                    // Release springs back through 1 px past rest at 60% of 140 ms (WPF keyframes): 2 -> -3 -> -2.
                    window.MouseUp(new Point(100, 50), MouseButton.Left); Dispatcher.UIThread.RunJobs();
                    Assert.Equal(-2, Travel(), 3);
                    clock.Step(1000); clock.Step(1084);
                    Assert.Equal(-3, slide.Y, 3);
                    clock.Step(1140);
                    Assert.Equal(-2, slide.Y, 3);
                    // A press that lands mid-hover-glide starts from where the face is, not the hover target.
                    window.MouseMove(new Point(5, 5)); Dispatcher.UIThread.RunJobs();
                    clock.Step(2000); clock.Step(2200);
                    Assert.Equal(0, slide.Y, 3);
                    window.MouseMove(new Point(100, 50)); Dispatcher.UIThread.RunJobs();
                    clock.Step(3000); clock.Step(3060);   // half of HoverMs, QuadraticEaseOut: 0 -> -1.5
                    Assert.Equal(-1.5, slide.Y, 2);
                    window.MouseDown(new Point(100, 50), MouseButton.Left); Dispatcher.UIThread.RunJobs();
                    clock.Step(3061);
                    Assert.InRange(slide.Y, -1.6, -1.3);
                    clock.Step(3300);
                    Assert.Equal(2, slide.Y, 3);
                    window.MouseUp(new Point(100, 50), MouseButton.Left); Dispatcher.UIThread.RunJobs();
                    clock.Step(4000); clock.Step(4300);
                    Assert.Equal(-2, slide.Y, 3);
                    // Disabled: flat, no shadow.
                    button.IsEnabled = false; Dispatcher.UIThread.RunJobs();
                    Assert.Equal(0, Travel(), 3); Assert.Equal(0, Drop(), 3);
                    // The headless Windows backend may clear hover on disable. Move outside,
                    // re-enable, then enter explicitly so this tests Off with a known pointer state.
                    window.MouseMove(new Point(5, 5)); Dispatcher.UIThread.RunJobs();
                    CoreSettings.Current.MotionLevel = MotionLevel.Off;
                    button.IsEnabled = true; Dispatcher.UIThread.RunJobs();
                    Assert.False(button.IsPointerOver);
                    Assert.Equal(0, slide.Y, 3);
                    window.MouseMove(new Point(100, 50)); Dispatcher.UIThread.RunJobs();
                    Assert.True(button.IsPointerOver);
                    Assert.Equal(-2, slide.Y, 3);
                    Assert.Null(slide.Transitions);
                    Assert.Equal(h, ((ScaleTransform)drop.RenderTransform!).ScaleY * h, 3);
                    CoreSettings.Current.MotionLevel = MotionLevel.Full;
                }
                finally { window.Close(); }
            }

            // The real callers: WPF MainWindow.xaml:2243-2427 (Remember, START, the caret, Save, Exit).
            var oldProvider = CoreSettings.ServiceProvider;
            var service = new SettingsService();
            CoreSettings.ServiceProvider = () => service;
            MainShellWindow? shell = null;
            try
            {
                shell = new MainShellWindow();
                shell.Show(); Dispatcher.UIThread.RunJobs();
                foreach (var (name, kind) in new[]
                {
                    ("BtnRemember", HudPlankKind.Plank), ("BtnStart", HudPlankKind.Chunky), ("BtnStartMenu", HudPlankKind.Plank),
                    ("BtnSaveAll", HudPlankKind.Plank), ("BtnExit", HudPlankKind.Plank),
                })
                {
                    var b = shell.Named<Button>(name)!;
                    Assert.Equal(kind, HudPlank.GetKind(b));
                    var drop = b.GetVisualDescendants().OfType<Border>().Single(x => x.Name == "DepthDrop");
                    Assert.True(drop.IsVisible, name);
                    Assert.Equal(kind == HudPlankKind.Chunky ? 7 : 5, drop.Height);
                    if (name == "BtnStart")
                    {
                        // WPF HeroFx.cs ApplyStartCharge: the idle START wears the three-stop charge gradient
                        // (MainShellWindow.HeroMoments.cs), not the plain accent brush.
                        var charge = Assert.IsType<LinearGradientBrush>(b.Background);
                        Assert.Equal(3, charge.GradientStops.Count);
                        Assert.NotNull(b.RenderTransform); // ignition dip belongs to the button, not DepthFace
                    }
                }
                var exit = new Button { Theme = shell.Named<Button>("BtnExit")!.Theme, Content = "Exit", Width = 120, Height = 40 };
                HudPlank.SetKind(exit, HudPlankKind.Plank);
                var exitHost = new Window { Content = exit, Width = 200, Height = 100 };
                exitHost.Show(); Dispatcher.UIThread.RunJobs();
                try
                {
                    var plate = exit.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "b");
                    Assert.Equal(Colors.Transparent, ((ISolidColorBrush)exit.Background!).Color);
                    exitHost.MouseMove(new Point(100, 50)); Dispatcher.UIThread.RunJobs();
                    Assert.Same(Application.Current!.FindResource("DangerBrush"), plate.Background);
                    Assert.Equal(Colors.White, ((ISolidColorBrush)exit.Foreground!).Color);
                }
                finally { exitHost.Close(); }
            }
            finally { shell?.Close(); CoreSettings.ServiceProvider = oldProvider; }
        }
        finally
        {
            settings.MotionLevel = oldMotion;
            settings.GentleVisuals = oldGentle;
            ConditioningControlPanel.Avalonia.Platform.UiMotionPreference.OsProbe = oldProbe;
            ConditioningControlPanel.Avalonia.Platform.UiMotionPreference.CacheStamp = long.MinValue;
        }
        await Task.CompletedTask;
    });
}
