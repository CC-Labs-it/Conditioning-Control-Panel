using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Pointer = Avalonia.Input.Pointer;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.GoonGame;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class FriendsDrawerLookTests
{
    private static void Init()
    {
        if (Application.Current == null)
            AppBuilder.Configure<ConditioningControlPanel.Avalonia.App>()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register).UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    private static T Find<T>(Control root, string tag) where T : Control =>
        root.GetLogicalDescendants().OfType<T>().First(c => c.Tag as string == tag);

    private static Border HeaderOf(FriendsDrawer drawer)
    {
        var outer = Assert.IsType<Grid>(drawer.Child);
        var root = Assert.IsType<Grid>(outer.Children[0]);
        return Assert.IsType<Border>(root.Children[0]);
    }

    private static void Hover(Button button, bool on, IPointer? pointer = null, Visual? root = null) =>
        button.RaiseEvent(new PointerEventArgs(
            on ? InputElement.PointerEnteredEvent : InputElement.PointerExitedEvent,
            button, pointer ?? new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true),
            root ?? button, default, 0, PointerPointProperties.None, KeyModifiers.None));

    // WPF FriendsDrawer.cs:109-128,166-172 and FriendsLook.cs:56-57.
    [Fact]
    public Task PopupHasShadowAndHeaderGradient_PageOmitsShadow() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Init();
        using var svc = FriendsDrawerTests.Service().Svc;
        await svc.RefreshAsync();

        var popup = new FriendsDrawer(svc);
        var page = new FriendsDrawer(svc, asPage: true);

        Assert.False(popup.ClipToBounds);
        Assert.Null(popup.Effect);
        Assert.Equal(1, popup.BoxShadow.Count);
        var shadow = popup.BoxShadow[0];
        Assert.Equal((0d, 10d, 30d, 0d), (shadow.OffsetX, shadow.OffsetY, shadow.Blur, shadow.Spread));
        Assert.Equal(Color.FromArgb(0x8C, 0, 0, 0), shadow.Color);

        Assert.Null(page.Effect);
        Assert.Equal(0, page.BoxShadow.Count);

        foreach (var drawer in new[] { popup, page })
        {
            var head = HeaderOf(drawer);
            var grad = Assert.IsType<LinearGradientBrush>(head.Background);
            Assert.Equal(new RelativePoint(0, 0, RelativeUnit.Relative), grad.StartPoint);
            Assert.Equal(new RelativePoint(0, 1, RelativeUnit.Relative), grad.EndPoint);
            Assert.Equal(2, grad.GradientStops.Count);
            Assert.Equal((Color.FromRgb(0x2C, 0x14, 0x50), 0d), (grad.GradientStops[0].Color, grad.GradientStops[0].Offset));
            Assert.Equal((Color.FromRgb(0x1C, 0x12, 0x33), 1d), (grad.GradientStops[1].Color, grad.GradientStops[1].Offset));
        }
    });

    // WPF FriendsLook.cs:51,108-132 and FriendsDrawer per-pill hoverBg arguments.
    [Fact]
    public Task PillButtonsUseWpfHoverColoursAndRestoreOnLeave() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Init();
        using var svc = FriendsDrawerTests.Service().Svc;
        await svc.RefreshAsync();
        var drawer = new FriendsDrawer(svc)
        {
            CanJoinTables = () => true,
            Tables = () => GoonOpenTablesApi.Parse("""{"ok":true,"tables":[{"code":"MIA123","name":"Mia","friend":true,"friendId":"u_on","cardSec":60}]}"""),
        };
        drawer.Render();

        var buttonHover = Color.FromRgb(0x3A, 0x1F, 0x66);
        var softHover = Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF);
        var mint = Color.FromRgb(0x5F, 0xFF, 0xD0);
        var pink = Color.FromRgb(0xFF, 0x5F, 0xB4);
        var red = Color.FromRgb(0xFF, 0x5F, 0x7A);

        void AssertHoverColour(Button button, Color expectedHover)
        {
            var rest = button.Background;
            var pointerOver = Assert.IsAssignableFrom<ISolidColorBrush>(button.Resources["ButtonBackgroundPointerOver"]);
            Assert.Equal(expectedHover, pointerOver.Color);
            var pressed = Assert.IsAssignableFrom<ISolidColorBrush>(button.Resources["ButtonBackgroundPressed"]);
            Assert.Equal(expectedHover, pressed.Color);
            Hover(button, true);
            Assert.Equal(expectedHover, Assert.IsAssignableFrom<ISolidColorBrush>(button.Background).Color);
            Hover(button, false);
            Assert.Same(rest, button.Background);
        }

        // Default ButtonHover (#3A1F66)
        AssertHoverColour(Find<Button>(drawer, "friends-decline"), buttonHover);
        AssertHoverColour(Find<Button>(drawer, "friends-me-status"), buttonHover);
        AssertHoverColour(Find<Button>(drawer, "friends-copy"), buttonHover);

        // Soft Hover wash (#14FFFFFF)
        AssertHoverColour(Find<Button>(drawer, "friends-settings"), softHover);
        AssertHoverColour(Find<Button>(drawer, "friends-notices"), softHover);
        AssertHoverColour(Find<Button>(drawer, "friends-blocked-toggle"), softHover);
        AssertHoverColour(Find<Button>(drawer, "friends-add-open"), softHover);
        AssertHoverColour(Find<Button>(drawer, "friends-request-more"), softHover);
        AssertHoverColour(Find<Button>(drawer, "friends-copy-link"), softHover);

        // Accent-kept pills
        AssertHoverColour(Find<Button>(drawer, "friends-accept"), mint);
        AssertHoverColour(Find<Button>(drawer, "friends-table-join"), pink);

        // Disabled pill does not change background on hover
        var addGo = Find<Button>(drawer, "friends-add-go");
        Assert.False(addGo.IsEnabled);
        var addGoRest = addGo.Background;
        Assert.Equal(mint, Assert.IsAssignableFrom<ISolidColorBrush>(addGo.Resources["ButtonBackgroundPointerOver"]).Color);
        Hover(addGo, true);
        Assert.Same(addGoRest, addGo.Background);

        // Confirm Red pill keeps Red on hover
        await drawer.RunMenuAsync(svc.Snapshot.Friends.Single(f => f.Id == "u_on"), "block");
        AssertHoverColour(Find<Button>(drawer, "friends-confirm-yes"), red);
        AssertHoverColour(Find<Button>(drawer, "friends-confirm-keep"), buttonHover);

        // Poke chip keeps its Pink override on both Resources and Background
        drawer.OpenPickerFor("u_on", "poke");
        var pokeChip = drawer.GetLogicalDescendants().OfType<Button>().First(b => (b.Tag as string)?.StartsWith("friends-poke:") == true);
        AssertHoverColour(pokeChip, pink);

        // Invite tile sets Lilac border on hover
        drawer.OpenPickerFor("u_on", "invite");
        var inviteTile = Find<Button>(drawer, "friends-invite:backroom");
        Assert.Same(FriendsDrawer.Lilac, inviteTile.Resources["ButtonBorderBrushPointerOver"]);
    });

    // WPF FriendsLook.cs:125-135 and MotionFx.cs:23-26,136-161.
    [Theory]
    [InlineData(MotionLevel.Full)]
    [InlineData(MotionLevel.Reduced)]
    [InlineData(MotionLevel.Off)]
    public Task PillHoverLiftAndPressSquishFollowWpfMotion(MotionLevel level) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Init();
        var settings = CoreSettings.Current;
        var old = (settings.MotionLevel, settings.GentleVisuals, UiMotionPreference.OsProbe);
        settings.MotionLevel = level;
        settings.GentleVisuals = false;
        UiMotionPreference.OsProbe = () => true;
        UiMotionPreference.CacheStamp = long.MinValue;
        using var svc = FriendsDrawerTests.Service().Svc;
        await svc.RefreshAsync();
        var drawer = new FriendsDrawer(svc);
        var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        try
        {
            var button = Find<Button>(drawer, "friends-decline");
            var rest = button.Background;
            Assert.Equal(RelativePoint.Center, button.RenderTransformOrigin);
            var scale = Assert.IsType<ScaleTransform>(button.RenderTransform);
            Assert.Equal(1d, scale.ScaleX);
            Assert.Equal(1d, scale.ScaleY);

            void Check(double expectedScale, int expectedMs)
            {
                Assert.Equal(expectedScale, scale.GetBaseValue(ScaleTransform.ScaleXProperty).GetValueOrDefault(1d));
                Assert.Equal(expectedScale, scale.GetBaseValue(ScaleTransform.ScaleYProperty).GetValueOrDefault(1d));
                if (level == MotionLevel.Off)
                {
                    Assert.Null(scale.Transitions);
                    Assert.Equal(expectedScale, scale.ScaleX);
                    Assert.Equal(expectedScale, scale.ScaleY);
                }
                else
                {
                    Assert.NotNull(scale.Transitions);
                    Assert.Equal(2, scale.Transitions.Count);
                    foreach (var t in scale.Transitions)
                    {
                        var dt = Assert.IsType<DoubleTransition>(t);
                        Assert.Equal(TimeSpan.FromMilliseconds(expectedMs), dt.Duration);
                        Assert.IsType<QuadraticEaseOut>(dt.Easing);
                    }
                }
            }

            Hover(button, true, pointer, drawer);
            Check(1.02, 150);
            var transitions = scale.Transitions;

            button.RaiseEvent(new PointerPressedEventArgs(button, pointer, drawer, default, 0,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
            Check(0.97, 80);
            if (level != MotionLevel.Off) Assert.Same(transitions, scale.Transitions);

            button.RaiseEvent(new PointerReleasedEventArgs(button, pointer, drawer, default, 0,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
            Check(1, 80);

            Hover(button, true, pointer, drawer);
            Check(1.02, 150);

            // Disabling while hovered restores resting background and scale
            button.IsEnabled = false;
            Assert.Same(rest, button.Background);
            Check(1, 150);

            // Hovering while disabled does not lift
            Hover(button, true, pointer, drawer);
            Assert.Same(rest, button.Background);
            Check(1, 150);
        }
        finally
        {
            (settings.MotionLevel, settings.GentleVisuals, UiMotionPreference.OsProbe) = old;
            UiMotionPreference.CacheStamp = long.MinValue;
        }
    });

    // Verifies smooth QuadraticEaseOut interpolation on a real Window clock without snapping on interruption.
    [Fact]
    public Task PillLiftInterpolatesAndTransitionsSmoothlyIntoPress() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Init();
        var settings = CoreSettings.Current;
        var old = (settings.MotionLevel, settings.GentleVisuals, UiMotionPreference.OsProbe);
        settings.MotionLevel = MotionLevel.Full;
        settings.GentleVisuals = false;
        UiMotionPreference.OsProbe = () => true;
        UiMotionPreference.CacheStamp = long.MinValue;
        using var svc = FriendsDrawerTests.Service().Svc;
        await svc.RefreshAsync();
        var drawer = new FriendsDrawer(svc);
        var window = new Window { Width = 420, Height = 650, Content = drawer };
        var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var button = Find<Button>(drawer, "friends-decline");
            var scale = Assert.IsType<ScaleTransform>(button.RenderTransform);
            var clock = new StepClock();
            scale.SetValue(StepClock.Property, clock.Instance);

            Hover(button, true, pointer, window);
            clock.Step(0);
            clock.Step(60);
            var midHover = 1 + 0.02 * 0.64; // QuadraticEaseOut at 60 / 150 ms
            Assert.Equal(midHover, scale.ScaleX, 6);
            Assert.Equal(midHover, scale.ScaleY, 6);

            button.RaiseEvent(new PointerPressedEventArgs(button, pointer, window, default, 0,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
            Assert.Equal(midHover, scale.ScaleX, 6); // no snap when interrupted
            clock.Step(60);
            clock.Step(100);
            var midPress = midHover + (0.97 - midHover) * 0.75; // 40 / 80 ms
            Assert.Equal(midPress, scale.ScaleX, 6);
            Assert.Equal(midPress, scale.ScaleY, 6);
        }
        finally
        {
            window.Close();
            (settings.MotionLevel, settings.GentleVisuals, UiMotionPreference.OsProbe) = old;
            UiMotionPreference.CacheStamp = long.MinValue;
        }
    });

    [Fact]
    public Task ExternalFilledAccentPillsKeepHoverContrastAndSingleLift() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Init();
        var settings = CoreSettings.Current;
        var old = (settings.MotionLevel, settings.GentleVisuals, UiMotionPreference.OsProbe);
        settings.MotionLevel = MotionLevel.Full;
        settings.GentleVisuals = false;
        UiMotionPreference.OsProbe = () => true;
        UiMotionPreference.CacheStamp = long.MinValue;
        var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        var card = new ConditioningControlPanel.Avalonia.Views.Controls.Leash.LeashSelfCard();
        var knock = new ConditioningControlPanel.Avalonia.Views.Overlays.KnockCard();
        try
        {
            var cut = Find<Button>(card, "leash-cut");
            var cutScale = Assert.IsType<ScaleTransform>(cut.RenderTransform);
            var cutRest = cut.Background;
            Assert.Same(FriendsDrawer.Mint, cutRest);
            Hover(cut, true, pointer, card);
            Assert.Same(FriendsDrawer.Mint, cut.Background);
            Assert.Equal(1.02, cutScale.GetBaseValue(ScaleTransform.ScaleXProperty).GetValueOrDefault(1d), 6);
            Hover(cut, false, pointer, card);
            Assert.Same(cutRest, cut.Background);
            Assert.Equal(1.0, cutScale.GetBaseValue(ScaleTransform.ScaleXProperty).GetValueOrDefault(1d), 6);

            var go = Assert.IsType<Button>(knock.GoButton);
            var goScale = Assert.IsType<ScaleTransform>(go.RenderTransform);
            Hover(go, true, pointer, knock);
            Assert.Same(FriendsDrawer.Mint, go.Background);
            var transitions = goScale.Transitions;
            Assert.NotNull(transitions);
            Hover(go, false, pointer, knock);
            Hover(go, true, pointer, knock);
            Assert.Same(goScale, go.RenderTransform);
            Assert.Same(transitions, goScale.Transitions);

            Hover(knock.NotNowButton, true, pointer, knock);
            Assert.Same(Brushes.Transparent, knock.NotNowButton.Background);
            Hover(knock.NotNowButton, false, pointer, knock);
        }
        finally
        {
            (settings.MotionLevel, settings.GentleVisuals, UiMotionPreference.OsProbe) = old;
            UiMotionPreference.CacheStamp = long.MinValue;
        }
        return Task.CompletedTask;
    });

    // WPF LeashLevelHelp.cs:46-48 passes Transparent hover; WPF FriendNotices.cs:412-438 local Pill has no hover colour.
    [Fact]
    public Task LeashGuideToggleAndNoticeCloseKeepTransparentHover() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Init();
        try
        {
            var help = new ConditioningControlPanel.Avalonia.Views.Controls.Leash.LeashLevelHelp(
                ConditioningControlPanel.Services.Leash.LeashIntensity.Standard, lines: true);
            ConditioningControlPanel.Avalonia.Views.Overlays.FriendNotices.Present(null,
                new ConditioningControlPanel.Services.Friends.FriendNotice(
                    ConditioningControlPanel.Services.Friends.NoticeKind.Poke, "a", "Friend", DateTimeOffset.UtcNow, 6000),
                new ConditioningControlPanel.Avalonia.Views.Overlays.NoticeLook { Line = "poked you:" });
            var notices = ConditioningControlPanel.Avalonia.Views.Overlays.FriendNotices.Current!;
            Dispatcher.UIThread.RunJobs();
            var close = notices.GetLogicalDescendants().OfType<Button>().First(b => b.Tag as string == "friend-notice-close");
            foreach (var button in new[] { Find<Button>(help, "leash-guide-toggle"), close })
            {
                Assert.Same(Brushes.Transparent, button.Resources["ButtonBackgroundPointerOver"]);
                Assert.Same(Brushes.Transparent, button.Resources["ButtonBackgroundPressed"]);
                Hover(button, true);
                Assert.Same(Brushes.Transparent, button.Background);
                Hover(button, false);
                Assert.Same(Brushes.Transparent, button.Background);
            }
        }
        finally { ConditioningControlPanel.Avalonia.Views.Overlays.FriendNotices.CloseAll(); }
        return Task.CompletedTask;
    });

    private sealed class StepClock
    {
        private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly Type Base = typeof(Animatable).Assembly.GetType("Avalonia.Animation.ClockBase", throwOnError: true)!;
        private static readonly MethodInfo Pulse = Base.GetMethod("Pulse", Any | BindingFlags.Instance)!;
        public static readonly AvaloniaProperty Property =
            (AvaloniaProperty)typeof(Animatable).GetField("ClockProperty", Any | BindingFlags.Static)!.GetValue(null)!;
        public readonly object Instance = Activator.CreateInstance(Base, nonPublic: true)!;
        public void Step(double ms) => Pulse.Invoke(Instance, new object[] { TimeSpan.FromMilliseconds(ms) });
    }
}
