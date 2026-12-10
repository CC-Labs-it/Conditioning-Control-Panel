using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Launcher;
using ConditioningControlPanel.Services.Lobby;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Ring five, lane z8 (audit d7): the launcher's door reel cross-fade, the Play button's press-out, the
/// tile shortcut hover and a lobby join feeding Continue, each as WPF 7.4.5 does it.</summary>
public sealed class LauncherParityZ8Tests
{
    private static void Run(Action<MainShellWindow> body, MotionLevel motion = MotionLevel.Full)
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var service = new SettingsService();
            CoreSettings.ServiceProvider = () => service;
            CoreSettings.Current.Welcomed = true;
            CoreSettings.Current.HasAcceptedAgeVerification = true;
            CoreSettings.Current.MotionLevel = motion;
            CoreSettings.Current.LauncherLastPlayedId = "";
            CoreSettings.Current.LauncherSeenNewIds = new List<string>();
            var (oldIn, oldLab) = (CoreAccount.IsLoggedInProvider, CoreEntitlement.HasLabProvider);
            CoreAccount.IsLoggedInProvider = () => true;
            CoreEntitlement.HasLabProvider = () => true;
            var shell = new MainShellWindow();
            try
            {
                shell.Show();
                Dispatcher.UIThread.RunJobs();
                body(shell);
            }
            finally
            {
                LauncherWindow.Instance?.Close();
                LauncherWindow.Boot = BootDecision.PanelFirst;
                ConditioningControlPanel.Avalonia.Platform.StartupLadder.ResetForTests();
                LockdownService.Current = null;
                ConditioningControlPanel.Services.UI.NavBadges.ResetForTests();
                (CoreAccount.IsLoggedInProvider, CoreEntitlement.HasLabProvider) = (oldIn, oldLab);
                shell.Close();
                CoreSettings.ServiceProvider = null;
            }
        });
    }

    private static LauncherWindow OpenLauncher(MainShellWindow shell)
    {
        Assert.True(LauncherWindow.BackToLauncher(shell));
        shell.StepLauncherFade(1);
        Dispatcher.UIThread.RunJobs();
        var w = LauncherWindow.Instance!;
        for (int i = 0; i < 40; i++) w.StepFx(0.05);
        return w;
    }

    private static IImage Pixel(byte shade)
    {
        var bmp = new WriteableBitmap(new PixelSize(4, 4), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var fb = bmp.Lock())
        {
            var px = new int[16];
            Array.Fill(px, unchecked((int)(0xFF000000u | ((uint)shade << 16) | ((uint)shade << 8) | shade)));
            System.Runtime.InteropServices.Marshal.Copy(px, 0, fb.Address, px.Length);
        }
        return bmp;
    }

    private static string? Evidence => Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } d ? d : null;

    /// <summary>A still for the lane's proof folder (only when CCP_TEST_EVIDENCE_DIR is set).</summary>
    private static void Save(Window window, string name)
    {
        if (Evidence is not { } dir) return;
        System.IO.Directory.CreateDirectory(dir);
        // The still is taken mid-tween on a stepped launcher: park its real-time FX clock, or the render frames below
        // would run the tween on to its end and the next assertion would read the wrong frame.
        if (window is LauncherWindow lw)
            (typeof(LauncherWindow).GetField("_fxClock", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .GetValue(lw) as ConditioningControlPanel.Avalonia.Controls.Fx.FrameClock)?.Stop();
        for (int i = 0; i < 3; i++) { window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
        HeadlessRendering.RenderLiveTree(window);
        using var frame = window.CaptureRenderedFrame();
        frame?.Save(System.IO.Path.Combine(dir, name));
    }

    /// <summary>Real Scrolller stills for the proof run (the owner's capture rule), flat shades otherwise.</summary>
    private static IImage[] ReelPictures()
    {
        const string pics = "C:/tc-ad/pics/2026-11-26/stills";
        if (Evidence != null && System.IO.Directory.Exists(pics))
        {
            var files = System.IO.Directory.GetFiles(pics, "OnePieceSwimsuits_*").Take(3).ToArray();
            if (files.Length == 3) return files.Select(f => (IImage)new Bitmap(f)).ToArray();
        }
        return new[] { Pixel(0x20), Pixel(0x80), Pixel(0xE0) };
    }

    private static void Hover(Control c, bool on) => ((IPseudoClasses)c.Classes).Set(":pointerover", on);

    // WPF LauncherDoorCard.OnReelTick (:559-589): the arriving picture goes over the leaving one (ZIndex 1/0) and
    // fades 0 to 1 over 1.1 s on SineEase InOut, in BOTH directions; the leaving one drops to 0 when it lands.
    [Fact]
    public void Door_reel_cross_fades_on_a_sine_whichever_layer_was_in_front() => Run(shell =>
    {
        var w = OpenLauncher(shell);
        w.SeedDoorReelForTests(0, ReelPictures());

        // Layer 0 in front: layer 1 arrives on top.
        w.TurnDoorReelsForTests();
        var r = w.DoorReel(0);
        Assert.True(r.Z1 > r.Z0, "the arriving picture must sit over the leaving one");
        w.StepFx(0.275);
        Assert.Equal((1 - Math.Cos(Math.PI * 0.25)) / 2, w.DoorReel(0).Opacity1, 2);   // sine in-out, not linear (0.25)
        w.StepFx(0.275);
        Assert.Equal(0.5, w.DoorReel(0).Opacity1, 2);
        Assert.Equal(1, w.DoorReel(0).Opacity0, 3);   // the leaving picture stays whole underneath
        for (int i = 0; i < 12; i++) w.StepFx(0.05);
        r = w.DoorReel(0);
        Assert.Equal((1, 0.0, 1.0), (r.Front, Math.Round(r.Opacity0, 3), Math.Round(r.Opacity1, 3)));

        // Layer 1 in front now: layer 0 arrives, and it too goes on top (the half the audit saw cut hard).
        w.TurnDoorReelsForTests();
        r = w.DoorReel(0);
        Assert.True(r.Z0 > r.Z1, "the arriving picture must sit over the leaving one");
        w.StepFx(0.55);
        Assert.Equal(0.5, w.DoorReel(0).Opacity0, 2);
        Assert.Equal(1, w.DoorReel(0).Opacity1, 3);
        for (int i = 0; i < 12; i++) w.StepFx(0.05);
        r = w.DoorReel(0);
        Assert.Equal((0, 1.0, 0.0), (r.Front, Math.Round(r.Opacity0, 3), Math.Round(r.Opacity1, 3)));
    });

    // The proof stills for the reel, apart from the asserting test: rendering a frame can park the launcher's FX, which
    // lands a fade early, so nothing is asserted after a still here.
    [Fact]
    public void Door_reel_mid_fade_stills() => Run(shell =>
    {
        if (Evidence == null) return;
        var w = OpenLauncher(shell);
        w.SeedDoorReelForTests(0, ReelPictures());
        w.TurnDoorReelsForTests();
        w.StepFx(0.55);
        Save(w, "z8-door-reel-mid-fade-forward.png");
        for (int i = 0; i < 12; i++) w.StepFx(0.05);
        w.TurnDoorReelsForTests();
        w.StepFx(0.55);
        Save(w, "z8-door-reel-mid-fade-back.png");
    });

    // WPF LauncherWindow.xaml:115-155 (LauncherPlay): fill to 1 and rim to 0.35 over 0.14 s on hover; both back over
    // 0.22 s when the pointer leaves (linear, as WPF's DoubleAnimation without an easing). Measured on a stepped clock.
    [Fact]
    public void Play_fill_and_rim_move_in_over_014_and_out_over_022() => Run(shell =>
    {
        var w = OpenLauncher(shell);
        w.OpenDoorPage(LauncherDoor.Games);
        Dispatcher.UIThread.RunJobs();
        var theme = (ControlTheme)w.FindResource("LauncherPlay")!;
        var play = w.FindControl<UniformGrid>("GamesGrid")!.GetVisualDescendants().OfType<Button>().First(b => ReferenceEquals(b.Theme, theme));
        var fill = play.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Fill");
        var rim = play.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Rim");
        var clock = new StepClock();
        play.SetValue(StepClock.Property, clock.Instance);
        Assert.Same(clock.Instance, fill.GetValue(StepClock.Property));
        Assert.Equal((0.0, 1.0), (fill.Opacity, rim.Opacity));

        var trace = new System.Text.StringBuilder();
        void Note(string at) => trace.Append($"{at}: {fill.Opacity:0.###}/{rim.Opacity:0.###} tr={fill.Transitions?.Count}/{(fill.Transitions?.Count > 0 ? ((DoubleTransition)fill.Transitions[0]).Duration.TotalMilliseconds : -1)} po={play.Classes.Contains(":pointerover")}; ");
        Hover(play, true);
        Note("hover");
        Dispatcher.UIThread.RunJobs();
        Note("jobs");
        clock.Step(1000);
        Note("1000");
        clock.Step(1070);   // half of 0.14 s
        Note("1070");
        Dispatcher.UIThread.RunJobs();
        Note("jobs2");
        Assert.True(Math.Abs(fill.Opacity - 0.5) < 0.01, trace.ToString());
        Assert.Equal(0.5, fill.Opacity, 2);
        Assert.Equal(1 - 0.65 * 0.5, rim.Opacity, 2);
        clock.Step(1200);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((1.0, 0.35), (Math.Round(fill.Opacity, 3), Math.Round(rim.Opacity, 3)));
        Save(w, "z8-play-hover.png");

        Hover(play, false);
        Dispatcher.UIThread.RunJobs();
        clock.Step(2000);
        clock.Step(2110);   // half of 0.22 s
        Dispatcher.UIThread.RunJobs();
        Note("2110");
        Assert.True(Math.Abs(fill.Opacity - 0.5) < 0.01, trace.ToString());
        Assert.Equal(0.5, fill.Opacity, 2);
        Assert.Equal(0.35 + 0.65 * 0.5, rim.Opacity, 2);
        Save(w, "z8-play-pressing-out.png");
        clock.Step(2300);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((0.0, 1.0), (Math.Round(fill.Opacity, 3), Math.Round(rim.Opacity, 3)));
    }, MotionLevel.Off);

    // Avalonia 12 keeps IClock internal: pulse a ClockBase by hand (as FriendsDrawerHoverTests.StepClock).
    private sealed class StepClock
    {
        private const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        private static readonly Type Base = typeof(Animatable).Assembly.GetType("Avalonia.Animation.ClockBase", throwOnError: true)!;
        private static readonly System.Reflection.MethodInfo Pulse = Base.GetMethod("Pulse", Any | System.Reflection.BindingFlags.Instance)!;
        public static readonly AvaloniaProperty Property = (AvaloniaProperty)typeof(Animatable)
            .GetField("ClockProperty", Any | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        public readonly object Instance = Activator.CreateInstance(Base, nonPublic: true)!;
        public void Step(double ms) => Pulse.Invoke(Instance, new object[] { TimeSpan.FromMilliseconds(ms) });
    }

    // WPF MainWindow.InviteTicket.cs:160-182: the header ticket's tilt walks its keyframes in straight lines (no easing
    // on an EasingDoubleKeyFrame), and the pop is a 140 ms quadratic-out rise to 1.12 played back on AutoReverse.
    [Fact]
    public void Invite_ticket_wobble_follows_the_WPF_curves()
    {
        var (tilt, scale) = MainShellWindow.InviteTicketPose(0.0175);
        Assert.Equal(-8 - 14 * 0.25, tilt, 6);
        (_, scale) = MainShellWindow.InviteTicketPose(0.070);
        Assert.Equal(1 + 0.12 * 0.75, scale, 6);
        (_, scale) = MainShellWindow.InviteTicketPose(0.210);
        Assert.Equal(1 + 0.12 * 0.75, scale, 6);
        Assert.Equal((-8.0, 1.0), MainShellWindow.InviteTicketPose(0.420));
    }

    // WPF Tiles.cs:165-172 + LauncherWindow.xaml:88-111 (LauncherIconButton): a 32 px disc on SurfaceBgBrush whose
    // hover turns it ElevatedSurfaceBrush; no Fluent hover or press plate.
    [Fact]
    public void Tile_shortcut_hovers_to_the_elevated_surface() => Run(shell =>
    {
        var w = OpenLauncher(shell);
        w.OpenDoorPage(LauncherDoor.Games);
        Dispatcher.UIThread.RunJobs();
        var btn = w.FindControl<UniformGrid>("GamesGrid")!.GetVisualDescendants().OfType<Button>().First(b => Equals(b.Tag, "tile-shortcut"));
        Assert.Same(w.FindResource("LauncherIconButton"), btn.Theme);
        Assert.Equal((32.0, 32.0), (btn.Width, btn.Height));
        var bg = btn.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Bg");
        Assert.Same(w.FindResource("SurfaceBgBrush"), bg.Background);
        Hover(btn, true);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(w.FindResource("ElevatedSurfaceBrush"), bg.Background);
        Save(w, "z8-shortcut-hover.png");
        Hover(btn, false);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(w.FindResource("SurfaceBgBrush"), bg.Background);
    }, MotionLevel.Off);

    // WPF JoinFromDrop (LauncherWindow.Lobby.cs:259-266) runs chess and Goon joins through LauncherHost.LaunchGame,
    // whose NoteLaunched (LauncherHost.cs:380-381) makes the game what Continue offers next.
    [Theory, InlineData(LobbyGame.Chess, "p_table", "piecebypiece"), InlineData(LobbyGame.Goon, "XY98ZT", "goon")]
    public void A_lobby_join_is_what_Continue_offers_next(LobbyGame game, string key, string listed) => Run(shell =>
    {
        var oldDue = MainShellWindow.LeashGateDueProvider;
        MainShellWindow.LeashGateDueProvider = () => false;
        var launcher = new LauncherWindow();
        typeof(LauncherWindow).GetField("_panel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(launcher, shell);
        launcher.ReadLobbyGates = () => LobbyGates.From(true, true, true);
        var opened = new Window();
        Window? answer = null;
        launcher.OpenLobbyGame = _ => answer;
        var join = typeof(LauncherWindow).GetMethod("JoinLobbyRow", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        try
        {
            launcher.Show();
            // A refused open (no window) remembers nothing.
            join.Invoke(launcher, new object[] { new LobbyRow { Game = game, State = LobbyRowState.Open, Key = key } });
            Assert.Equal("", CoreSettings.Current.LauncherLastPlayedId);
            answer = opened;
            opened.Show();
            join.Invoke(launcher, new object[] { new LobbyRow { Game = game, State = LobbyRowState.Open, Key = key } });
            Assert.Equal(listed, CoreSettings.Current.LauncherLastPlayedId);
        }
        finally
        {
            MainShellWindow.LeashGateDueProvider = oldDue;
            opened.Close();
            launcher.Close();
        }
    }, MotionLevel.Off);
}

/// <summary>WPF App.xaml.cs:4313-4326: a boot with the panel hidden keeps the splash up until the launcher is on screen
/// (RouteBootSurface first, then CloseSplash), so there is never a moment with neither.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class LauncherBootSplashOrderTests
{
    [Fact]
    public Task The_launcher_is_up_before_the_splash_starts_to_fade() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        LifecycleTestPump.Setup();
        var (front, boot) = (App.BringToFront, App.BootLauncher);
        var splash = SplashScreen.ShowOnOwnThread()!;
        var shell = new Window();
        var launcher = new Window();
        bool? splashUpWhenLauncherCame = null;
        try
        {
            App.BringToFront = _ => { };
            App.BootLauncher = () => launcher;
            shell.Opened += (_, _) => { shell.Hide(); launcher.Show(); splashUpWhenLauncherCame = splash.IsVisible; };
            var start = App.StartBehindSplash(splash, async step => await step(0.5, "x"), () => shell);
            await LifecycleTestPump.UntilAsync(() => start.IsCompleted, "Startup did not complete.");
            await start;
            Assert.True(splashUpWhenLauncherCame);
            Assert.True(launcher.IsVisible);
            await LifecycleTestPump.UntilAsync(() => !splash.IsVisible, "The splash fade did not close its window.");
            Assert.True(launcher.IsVisible);
        }
        finally
        {
            (App.BringToFront, App.BootLauncher) = (front, boot);
            splash.CloseImmediate(); shell.Close(); launcher.Close(); Dispatcher.UIThread.RunJobs();
        }
    });
}
