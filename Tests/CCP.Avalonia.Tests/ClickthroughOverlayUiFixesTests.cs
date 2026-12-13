using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Friends;
using ConditioningControlPanel.Services.GoonGame;
using ConditioningControlPanel.Services.Lobby;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class ClickthroughOverlayUiFixesTests
{
    private static void Run(Action body) =>
        AvaloniaTestDispatcher.RunAsync(() => { body(); return Task.CompletedTask; }).GetAwaiter().GetResult();

    // ---- Task 1: Brain Drain multi-monitor MatchStream and damped Unblend ----

    [Fact]
    public void MatchStream_PartialShare_NeverReusesStreamForUnsharedMonitors()
    {
        var dp1 = (0, 0, 1920, 1080);
        var dp2 = (1920, 0, 1920, 1080);
        var dp3 = (3840, 0, 2560, 1440);
        var monitors = new[] { dp1, dp2, dp3 };
        // Portal shared only DP-3 (1.29x fractional scaling -> logical 1984x1116 at 3840,0).
        var streams = new[] { (3840, 0, 1984, 1116) };

        Assert.Equal(-1, DesktopFrameRules.MatchStream(streams, dp1, monitors));
        Assert.Equal(-1, DesktopFrameRules.MatchStream(streams, dp2, monitors));
        Assert.Equal(0, DesktopFrameRules.MatchStream(streams, dp3, monitors));
    }

    [Fact]
    public void MatchStream_PartialShare_OnlyRightSharedWithScaledLeft_MatchesRightOnly()
    {
        var left = (0, 0, 2560, 1440);
        var right = (2560, 0, 1920, 1080);
        var monitors = new[] { left, right };
        // Left is 2x scaled (logical width 1280), and only Right was shared.
        var streams = new[] { (1280, 0, 1920, 1080) };

        Assert.Equal(-1, DesktopFrameRules.MatchStream(streams, left, monitors));
        Assert.Equal(0, DesktopFrameRules.MatchStream(streams, right, monitors));
    }

    [Fact]
    public void MatchStream_SinglePhysicalMonitor_MatchesSingleStream()
    {
        var only = (0, 0, 2560, 1440);
        Assert.Equal(0, DesktopFrameRules.MatchStream(new[] { (0, 0, 1984, 1116) }, only, new[] { only }));
    }

    [Theory]
    [InlineData(50)]
    [InlineData(100)]
    public void UnblendDamped_StaysStableUnderLagAndFractionalShift(int blurStrength)
    {
        const int w = 32, h = 16, len = w * h * 4;
        double alpha = BrainDrainLook.AlphaFor(blurStrength);
        float sigma = BrainDrainLook.Sigma(blurStrength, downscale: 4);

        // True desktop: sharp colorful quadrants so blur and shift have real contrast.
        var desktop = new byte[len];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                bool right = x >= w / 2, bottom = y >= h / 2;
                desktop[i] = (byte)(right ? 40 : 180);      // B
                desktop[i + 1] = (byte)(bottom ? 190 : 60); // G
                desktop[i + 2] = (byte)(right ^ bottom ? 210 : 50); // R
                desktop[i + 3] = 255;
            }
        }

        byte[]? shown = null;
        byte[]? laggedShown = null;
        byte[]? lastDesktop = null;
        var fx = new BrainDrainFrameFx();

        for (int frame = 0; frame < 60; frame++)
        {
            // Compositor blends the LAGGED overlay (1 frame behind) with a 1-px fractional-scale shift.
            var screen = new byte[len];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = (y * w + x) * 4;
                    int sx = Math.Min(w - 1, x + 1);
                    int si = (y * w + sx) * 4;
                    if (laggedShown == null)
                    {
                        screen[i] = desktop[i]; screen[i + 1] = desktop[i + 1];
                        screen[i + 2] = desktop[i + 2]; screen[i + 3] = 255;
                    }
                    else
                    {
                        double k = laggedShown[si + 3] / 255.0;
                        double oneMinus = 1.0 - alpha * k;
                        for (int c = 0; c < 3; c++)
                            screen[i + c] = (byte)Math.Clamp((int)Math.Round(alpha * laggedShown[si + c] + oneMinus * desktop[i + c]), 0, 255);
                        screen[i + 3] = 255;
                    }
                }
            }

            Assert.True(DesktopFrameRules.UnblendDamped(screen, shown, lastDesktop, alpha, w, h, null));
            lastDesktop = (byte[])screen.Clone();

            var blurred = (byte[])screen.Clone();
            fx.Apply(blurred, w, h, sigma, melt: false, meltAmplitude: 0, phaseSeconds: 0, downscale: 4);
            laggedShown = shown;
            shown = blurred;
        }

        // Verify zero neon rainbow explosion: interior pixels remain inside the true desktop's color hull
        // (min channel 40, max channel 210) instead of slamming into 0/255 chromatic static.
        int saturated = 0;
        for (int y = 2; y < h - 2; y++)
        {
            for (int x = 2; x < w - 2; x++)
            {
                int i = (y * w + x) * 4;
                for (int c = 0; c < 3; c++)
                {
                    byte v = lastDesktop![i + c];
                    if (v <= 5 || v >= 250) saturated++;
                }
            }
        }
        Assert.Equal(0, saturated);
    }

    [Fact]
    public void UnblendDamped_PreservesUniformColorEdgeCoverageLensAndSlamGuard()
    {
        // Uniform color (120, 80, 200) at half Decal coverage (alpha 128 -> premul 60, 40, 100) stays exact.
        byte[] screen = { 120, 80, 200, 255, 50, 50, 50, 255 };
        byte[] overlay = { 60, 40, 100, 128, 240, 240, 240, 255 };
        byte[] last = { 120, 80, 200, 255, 50, 50, 50, 255 };
        // Pixel 1 is inside the Undertow lens centred at (1.5, 0.5) r=0.8 so it is untouched.
        Assert.True(DesktopFrameRules.UnblendDamped(screen, overlay, last, 0.7, 2, 1, (1.5, 0.5, 0.8)));
        Assert.InRange(screen[0], 119, 121);
        Assert.InRange(screen[1], 79, 81);
        Assert.InRange(screen[2], 199, 201);
        Assert.Equal(50, screen[4]);
        Assert.False(DesktopFrameRules.UnblendDamped(screen, overlay, last, 0.98, 2, 1, null));
    }

    // ---- Task 2: WebcamCalibrationWindow full-monitor sizing ----

    [Fact]
    public void WebcamCalibrationWindow_AppliesMonitorDipBoundsAndSupportsEscape() => Run(() =>
    {
        var win = new WebcamCalibrationWindow();
        try
        {
            Assert.True(win.CanResize);
            Assert.True(WebcamCalibrationWindow.ApplyMonitorBounds(win, new PixelRect(3840, 0, 2560, 1440), 1.29));
            Assert.Equal(WindowStartupLocation.Manual, win.WindowStartupLocation);
            Assert.Equal(WindowState.Normal, win.WindowState);
            Assert.Equal(new PixelPoint(3840, 0), win.Position);
            Assert.InRange(win.Width, 1984.0, 1985.0);
            Assert.InRange(win.Height, 1116.0, 1117.0);

            win.Show();
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            Assert.True(win.Bounds.Width > 1900, $"Expected full monitor width, got {win.Bounds}");
            Assert.True(win.Bounds.Height > 1100, $"Expected full monitor height, got {win.Bounds}");

            bool closed = false;
            win.Closed += (_, _) => closed = true;
            win.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Dispatcher.UIThread.RunJobs();
            Assert.True(closed);
        }
        finally
        {
            if (win.IsVisible) win.Close();
        }
    });

    // ---- Task 3: Launcher PanelCard visible with non-zero bounds and unit scale ----

    [Fact]
    public void LauncherWindow_PanelCardAndCtaStayVisibleWithUnitScaleAcrossLaunchBeatAndReshow() => Run(() =>
    {
        var oldMotion = CoreSettings.Current.MotionLevel;
        CoreSettings.Current.MotionLevel = MotionLevel.Full;
        var win = new LauncherWindow();
        try
        {
            win.Show();
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            var panelCard = win.FindControl<Border>("PanelCard")!;
            var panelCta = win.FindControl<Button>("PanelCta")!;

            Assert.True(panelCard.IsVisible);
            Assert.True(panelCard.Bounds.Width > 400, $"PanelCard width collapsed: {panelCard.Bounds}");
            Assert.True(panelCard.Bounds.Height > 500, $"PanelCard height collapsed: {panelCard.Bounds}");
            Assert.True(panelCta.IsVisible);
            Assert.True(panelCta.Bounds.Width > 300, $"PanelCta width collapsed: {panelCta.Bounds}");
            Assert.True(panelCta.Bounds.Height > 60, $"PanelCta height collapsed: {panelCta.Bounds}");

            var scale = Assert.IsType<ScaleTransform>(panelCard.RenderTransform);
            // StepFx(0) previously collapsed PanelCard to scale (0, 0) because _cardFx.Lift.To defaulted to 0.
            win.StepFx(0);
            Assert.Equal(1.0, scale.ScaleX, 3);
            Assert.Equal(1.0, scale.ScaleY, 3);

            // Trigger the panel launch exit beat and step through it: scale must pop >= 1.0, never shrink to 0.
            typeof(LauncherWindow).GetMethod("FxPanelLaunchBeat", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(win, null);
            for (int i = 0; i < 12; i++)
            {
                win.StepFx(0.04);
                Assert.True(scale.ScaleX >= 0.99, $"PanelCard ScaleX collapsed to {scale.ScaleX} on step {i}");
                Assert.True(scale.ScaleY >= 0.99, $"PanelCard ScaleY collapsed to {scale.ScaleY} on step {i}");
            }

            // Simulate parking and returning to the launcher.
            typeof(LauncherWindow).GetMethod("FxPark", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(win, null);
            typeof(LauncherWindow).GetMethod("FxOnShown", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(win, null);
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            Assert.Equal(1.0, scale.ScaleX, 3);
            Assert.Equal(1.0, scale.ScaleY, 3);
            Assert.Equal(1.0, panelCard.Opacity, 3);
            Assert.True(panelCard.Bounds.Width > 400 && panelCard.Bounds.Height > 500);
            Assert.True(panelCta.Bounds.Width > 300 && panelCta.Bounds.Height > 60);
        }
        finally
        {
            win.Close();
            CoreSettings.Current.MotionLevel = oldMotion;
        }
    });

    // ---- Task 4: Social -> Lobby join error feedback and Playing now clarity ----

    [Fact]
    public void LobbyRemoteJoin_ReportsFailuresInsteadOfFailingSilentlyAndMarksPlayingRows() => Run(() =>
    {
        var notifications = new List<(string Message, NotificationType Type)>();
        var timer = new FakeLobbyTimer();
        int rounds = 0;
        var service = new LobbyPoll(timer, () => true, () => Array.Empty<Friend>(),
            () => { rounds++; return Task.FromResult(PbpLobbyReply.Empty); },
            () => Task.FromResult(OpenTablesReply.Empty),
            () => Task.FromResult(((IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), true)));

        var page = new AvailableSubjectsTabView { CreateLobby = () => service };
        page.ReadGates = () => LobbyGates.From(true, false, false);
        page.Notify = (msg, type) => notifications.Add((msg, type));

        var window = new Window { Width = 1000, Height = 700, Content = page };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var openCard = new LobbyCardView(
                new LobbyRow { Game = LobbyGame.Remote, State = LobbyRowState.Open, Key = "u_sub", HostName = "Sub", RemoteTier = "full" },
                LobbyGates.From(true, false, false));
            var playingCard = new LobbyCardView(
                new LobbyRow { Game = LobbyGame.Remote, State = LobbyRowState.Playing, Key = null, HostName = "BusySub", RemoteTier = "full" },
                LobbyGates.From(true, false, false));

            Assert.True(openCard.HasButton);
            Assert.False(openCard.ShowStatusBadge);
            Assert.False(playingCard.HasButton);
            Assert.True(playingCard.ShowStatusBadge);
            Assert.Equal("In session", playingCard.StatusBadgeText);

            var button = new Button { DataContext = openCard };

            // 1. Conflict notifies and refreshes roster.
            int before = rounds;
            page.ClaimRemoteSubject = _ => Task.FromResult((RemoteClaimStatus.Conflict, (string?)null));
            page.OpenClaimUrl = _ => true;
            _ = page.PressRemoteRow(openCard, button);
            Dispatcher.UIThread.RunJobs();
            Assert.Single(notifications);
            Assert.Equal(NotificationType.Info, notifications[0].Type);
            Assert.True(rounds > before);

            // 2. Error notifies without silently doing nothing.
            notifications.Clear();
            before = rounds;
            page.ClaimRemoteSubject = _ => Task.FromResult((RemoteClaimStatus.Error, (string?)null));
            _ = page.PressRemoteRow(openCard, button);
            Dispatcher.UIThread.RunJobs();
            Assert.Single(notifications);
            Assert.Equal(NotificationType.Warning, notifications[0].Type);
            Assert.Equal(before, rounds);

            // 3. Browser open failure notifies user.
            notifications.Clear();
            page.ClaimRemoteSubject = _ => Task.FromResult((RemoteClaimStatus.Success, "https://example.test/#pin"));
            page.OpenClaimUrl = _ => false;
            _ = page.PressRemoteRow(openCard, button);
            Dispatcher.UIThread.RunJobs();
            Assert.Single(notifications);
            Assert.Equal(NotificationType.Warning, notifications[0].Type);
        }
        finally { window.Close(); }
    });

    // ---- Task 5: Library Folders highlights and focuses Folders zone ----

    [Fact]
    public void LibraryFoldersZone_HighlightsAndFocusesOnColdOpenAndClearsOnAssets() => Run(() =>
    {
        var oldMotion = CoreSettings.Current.MotionLevel;
        CoreSettings.Current.MotionLevel = MotionLevel.Full;
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();

            // Cold navigation directly to Library > Folders (AssetsTab lazily constructed on demand).
            shell.ShowTab("folders");
            Dispatcher.UIThread.RunJobs();

            var assets = shell.Named<AssetsTabView>("AssetsTab")!;
            Assert.True(assets.IsVisible);
            Assert.True(assets.IsFoldersZoneFocused);
            var zoneFolders = assets.FindControl<Border>("ZoneFolders")!;
            var browser = assets.FindControl<Border>("AssetBrowserSection")!;
            Assert.Contains("folders-focused", zoneFolders.Classes);
            Assert.Contains("folders-focused", browser.Classes);
            Assert.Equal(CorePaths.EffectiveAssets, assets.FindControl<TextBlock>("TxtAssetsFolderPath")!.Text);

            var adornerLayer = AdornerLayer.GetAdornerLayer(zoneFolders);
            Assert.NotNull(adornerLayer);
            Assert.Contains(adornerLayer!.Children, c => c is NavGlowRing && ReferenceEquals(AdornerLayer.GetAdornedElement(c), zoneFolders));

            // Switching to Library > Assets clears the Folders highlight.
            shell.ShowTab("assets");
            Dispatcher.UIThread.RunJobs();
            Assert.False(assets.IsFoldersZoneFocused);
            Assert.DoesNotContain("folders-focused", zoneFolders.Classes);
            Assert.DoesNotContain("folders-focused", browser.Classes);
        }
        finally
        {
            shell.Close();
            CoreSettings.Current.MotionLevel = oldMotion;
        }
    });

    private sealed class FakeLobbyTimer : IUiTimer
    {
        public TimeSpan Interval { get; set; }
        public event EventHandler? Tick { add { } remove { } }
        public void Start() { }
        public void Stop() { }
        public void OnUiThread(Action action) => action();
    }
}
