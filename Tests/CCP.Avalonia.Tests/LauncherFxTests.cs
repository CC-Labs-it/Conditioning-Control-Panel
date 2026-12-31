using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Launcher;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Launcher slice 5 (WPF LauncherWindow.Fx/Choreo/Backdrop/Edge/Crossfade.cs): the frame clock runs
/// only while the launcher is shown and not minimised, honours the motion setting, and hover / Play beats
/// change state on a stepped clock. Sounds go through CoreAudio, captured here, never played.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class LauncherFxTests
{
    private static void Run(MotionLevel motion, Action<MainShellWindow, LauncherWindow, List<string>> body)
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var service = new SettingsService();
            CoreSettings.ServiceProvider = () => service;
            var s = CoreSettings.Current;
            s.Welcomed = true;
            s.HasAcceptedAgeVerification = true;
            s.WhatMovedCardShown = 1;   // P52: the upgrade-only What moved card would take the real clicks
            s.MotionLevel = motion;
            s.PerformanceMode = false;
            s.MasterVolume = 50;
            s.LauncherSoundEnabled = true;
            s.WinterSoundsMuted = false;
            var cues = new List<string>();
            var (oldIn, oldLab, oldAudio) = (CoreAccount.IsLoggedInProvider, CoreEntitlement.HasLabProvider, CoreAudio.PlayOneShotProvider);
            var (oldWinterClock, oldWinterSave) = (ConditioningControlPanel.Services.Season.WinterSeason.Clock, ConditioningControlPanel.Services.Season.WinterAudio.SaveAction);
            ConditioningControlPanel.Services.Season.WinterSeason.Clock = () => new DateTime(2026, 6, 1);
            ConditioningControlPanel.Services.Season.WinterAudio.SaveAction = () => { };
            CoreAudio.PlayOneShotProvider = (_, _, tag, _, _) => cues.Add(tag);
            var oldStoppable = CoreAudio.PlayStoppableProvider;
            CoreAudio.PlayStoppableProvider = (_, _, tag, _, done) => { cues.Add(tag); done?.Invoke(); return () => { }; };
            CoreAccount.IsLoggedInProvider = () => true;
            CoreEntitlement.HasLabProvider = () => true;
            var shell = new MainShellWindow();
            try
            {
                shell.Show();
                Dispatcher.UIThread.RunJobs();
                Assert.True(LauncherWindow.BackToLauncher(shell));
                shell.StepLauncherFade(1); // with motion on the door first fades the panel (WPF MainWindow.Launcher.cs)
                Dispatcher.UIThread.RunJobs();
                var launcher = LauncherWindow.Instance!;
                // Declutter 2026-11-15: the launcher opens on its doors; these tests drive the Games page's tiles.
                launcher.SeatDoorPage(global::ConditioningControlPanel.Services.Launcher.LauncherDoor.Games);
                launcher.UpdateLayout();
                // Eight Games tiles (T&C, WPF LauncherCatalogue.cs:262; Goon :330) overflow 800 px, so seating grows the
                // window once (WPF Windows/Launcher/LauncherWindow.xaml.cs:611,624); settle that resize before the body.
                Dispatcher.UIThread.RunJobs();
                launcher.UpdateLayout();
                body(shell, launcher, cues);
            }
            finally
            {
                LauncherWindow.Instance?.Close();
                LockdownService.Current = null;
                (CoreAccount.IsLoggedInProvider, CoreEntitlement.HasLabProvider, CoreAudio.PlayOneShotProvider) = (oldIn, oldLab, oldAudio);
                (ConditioningControlPanel.Services.Season.WinterSeason.Clock, ConditioningControlPanel.Services.Season.WinterAudio.SaveAction) = (oldWinterClock, oldWinterSave);
                shell.Close();
                CoreAudio.PlayStoppableProvider = oldStoppable;
                CoreSettings.ServiceProvider = null;
            }
        });
    }

    // WPF LauncherWindow.Fx.cs:437-469 and xaml:372. The 25-40 s gap is a timer, not frames: it never holds
    // the frame clock busy, and its tick (ElapseWordmarkSheenGap here) starts the pass.
    private static void AssertGapArmed(LauncherWindow w) =>
        Assert.InRange(w.WordmarkSheenGap!.Value, TimeSpan.FromSeconds(25), TimeSpan.FromSeconds(40));

    [Fact]
    public void WordmarkSheenPassesParksAndStopsOnPanic() => Run(MotionLevel.Full, (_, w, _) =>
    {
        var sheen = w.FindControl<global::Avalonia.Controls.Shapes.Rectangle>("WordmarkSheen")!;
        Assert.Equal(0, sheen.Opacity);
        AssertGapArmed(w);
        for (int i = 0; i < 240; i++) { Assert.False(w.StepWordmarkSheen(0.2)); Assert.Equal(0, sheen.Opacity); }
        w.ElapseWordmarkSheenGap();
        AssertGapArmed(w);   // the next gap counts from this pass, as WPF's repeating timer does
        Assert.True(w.StepWordmarkSheen(0.2));
        Assert.InRange(sheen.Opacity, 0.001, 0.3);
        var slide = (TranslateTransform)((TransformGroup)sheen.RenderTransform!).Children[1];
        double left = slide.X;
        w.StepFx(0.2);
        Assert.True(slide.X > left);
        for (int i = 0; i < 10 && w.StepWordmarkSheen(0.2); i++) { }
        Assert.Equal(0, sheen.Opacity);   // the 1.1 s pass ends and gives the clock back
        Assert.False(w.StepWordmarkSheen(0.2));
        w.ElapseWordmarkSheenGap();
        w.StepFx(0.2);
        Assert.True(sheen.Opacity > 0);
        PanicSurfaces.All.Single(x => x.Id == "launcher-wordmark-sheen").Stop(null);
        Assert.Equal(0, sheen.Opacity);
        Assert.Null(w.WordmarkSheenGap);
        w.ElapseWordmarkSheenGap();
        for (int i = 0; i < 250; i++) { w.StepFx(0.2); Assert.Equal(0, sheen.Opacity); }
        w.Hide();
        Assert.Equal(0, sheen.Opacity);
        Assert.Null(w.WordmarkSheenGap);
    });

    // WPF LauncherWindow.Fx.cs:192-230: deactivation parks; activation starts a fresh gap.
    [Fact]
    public void WordmarkSheenParksOnFocusLossAndRestartsItsGap() => Run(MotionLevel.Full, (_, w, _) =>
    {
        var sheen = w.FindControl<global::Avalonia.Controls.Shapes.Rectangle>("WordmarkSheen")!;
        w.OnFxActivated(false);
        Assert.Null(w.WordmarkSheenGap);
        w.OnFxActivated(true);
        AssertGapArmed(w);
        w.ElapseWordmarkSheenGap();
        w.StepFx(0.2);
        Assert.True(sheen.Opacity > 0);
        w.OnFxActivated(false);
        Assert.Equal(0, sheen.Opacity);
        Assert.Null(w.WordmarkSheenGap);
        w.ElapseWordmarkSheenGap();
        for (int i = 0; i < 250; i++) { w.StepFx(0.2); Assert.Equal(0, sheen.Opacity); }
        w.OnFxActivated(true);
        AssertGapArmed(w);
        for (int i = 0; i < 120; i++) { w.StepFx(0.2); Assert.Equal(0, sheen.Opacity); }
        w.ElapseWordmarkSheenGap();
        w.StepFx(0.2);
        Assert.True(sheen.Opacity > 0);
        PanicSurfaces.All.Single(x => x.Id == "launcher-wordmark-sheen").Stop(null);
        w.OnFxActivated(false);
        w.OnFxActivated(true);
        Assert.Null(w.WordmarkSheenGap);
        w.ElapseWordmarkSheenGap();
        for (int i = 0; i < 250; i++) { w.StepFx(0.2); Assert.Equal(0, sheen.Opacity); }
    });

    [Fact]
    public void WordmarkSheenStaysOffWithMotionOff() => Run(MotionLevel.Off, (_, w, _) =>
    {
        var sheen = w.FindControl<global::Avalonia.Controls.Shapes.Rectangle>("WordmarkSheen")!;
        w.ElapseWordmarkSheenGap();   // a due gap with ambient loops refused runs no pass
        for (int i = 0; i < 250; i++) { Assert.False(w.StepWordmarkSheen(0.2)); w.StepFx(0.2); Assert.Equal(0, sheen.Opacity); }
    });

    /// <summary>The intake tile: the last card (LauncherCards order); game cards sit before it.</summary>
    private static Border Tile(LauncherWindow w) => (Border)w.FindControl<UniformGrid>("GamesGrid")!.Children[^1];

    private static void Step(LauncherWindow w, double seconds)
    {
        for (double t = 0; t < seconds; t += 0.02) w.StepFx(0.02);
    }

    [Fact]
    public void SectionEyebrowsStayUppercaseAfterLanguageSwitch() => Run(MotionLevel.Full, (_, w, _) =>
    {
        var loc = LocalizationManager.Instance;
        var previous = loc.CurrentLanguage;
        try
        {
            loc.SetLanguage("en");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("THE PANEL", w.FindControl<TextBlock>("PanelEyebrow")!.Text);
            Assert.Equal("GAMES", w.FindControl<TextBlock>("GamesEyebrow")!.Text);
            loc.SetLanguage("fr");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Loc.Get("launcher_section_panel").ToUpperInvariant(), w.FindControl<TextBlock>("PanelEyebrow")!.Text);
            Assert.Equal(Loc.Get("launcher_section_games").ToUpperInvariant(), w.FindControl<TextBlock>("GamesEyebrow")!.Text);
        }
        finally { loc.SetLanguage(previous); Dispatcher.UIThread.RunJobs(); }
    });

    // WPF LauncherWindow.Fx.cs:258-268: the shown launcher starts all four ambient layers.
    [Fact]
    public void Ambient_IncludesEmbers() => Run(MotionLevel.Full, (_, w, _) =>
    {
        var ambient = w.FindControl<ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas>("Ambient")!;
        Assert.True((ambient.Layers & ConditioningControlPanel.Avalonia.Controls.AmbientFxLayers.Embers) != 0);
    });

    // WPF LauncherWindow.xaml.cs:626-645, MotionFx.cs:151-166/198-214.
    [Fact]
    public void Badge_WobblesEveryEightSeconds_PopsAndParks() => Run(MotionLevel.Full, (_, w, _) =>
    {
        w.OnFxActivated(true);
        var badge = w.FindControl<Image>("TierBadge")!;
        badge.Source = w.FindControl<Panel>("PanelArtPlate")!.Children.OfType<Image>().First().Source;
        badge.IsVisible = true;
        w.UpdateLayout();
        bool wobbled = false;
        for (int i = 0; i < 450; i++) { w.StepFx(0.02); wobbled |= ((RotateTransform)badge.RenderTransform!).Angle != 0; }
        Assert.True(wobbled);
        var big = (ScaleTransform)w.FindControl<Image>("TierBadgeBig")!.RenderTransform!;
        var seen = new List<double>();
        big.PropertyChanged += (_, e) => { if (e.Property == ScaleTransform.ScaleXProperty) seen.Add(big.ScaleX); };
        w.MouseMove(badge.TranslatePoint(new Point(badge.Bounds.Width / 2, badge.Bounds.Height / 2), w)!.Value);
        Assert.Equal(2, w.FindControl<Popup>("TierBadgePopup")!.VerticalOffset);   // WPF TierBadge.cs:80
        Step(w, 0.3);
        Assert.Equal(0.35, seen[0]);
        Assert.Contains(seen, v => v > 1);
        Assert.Equal(1, big.ScaleX, 3);
        w.Hide();
        Assert.Equal(0, ((RotateTransform)badge.RenderTransform!).Angle);
        Assert.False(w.FindControl<Popup>("TierBadgePopup")!.IsOpen);
    });

    // WPF TierBadge.cs:36-63: the wobble runs on its own 8 s timer, which the deactivation park (Fx.cs:200-219) never
    // stops; only ambient motion and the badge being on screen gate it. So a launcher behind another app still wobbles.
    [Fact]
    public void Badge_KeepsWobblingWhileTheLauncherIsNotFocused() => Run(MotionLevel.Full, (_, w, _) =>
    {
        var badge = w.FindControl<Image>("TierBadge")!;
        badge.Source = w.FindControl<Panel>("PanelArtPlate")!.Children.OfType<Image>().First().Source;
        badge.IsVisible = true;
        w.UpdateLayout();
        w.OnFxActivated(false);
        bool wobbled = false;
        for (int i = 0; i < 450; i++) { w.StepFx(0.02); wobbled |= ((RotateTransform)badge.RenderTransform!).Angle != 0; }
        Assert.True(wobbled);
    });

    [Fact]
    public void RunningDot_BreathesOnlyWithAmbientMotion_AndIdleDims() => Run(MotionLevel.Full, (shell, w, _) =>
    {
        try
        {
            CoreSettings.Current.FlashEnabled = true;
            shell.StartEngine();
            w.OnFxActivated(true);
            var dot = w.FindControl<global::Avalonia.Controls.Shapes.Ellipse>("RunningDot")!;
            Step(w, 0.1);
            Assert.InRange(dot.Opacity, 0.55, 0.6);
            Step(w, 2.4);
            Assert.InRange(dot.Opacity, 0.95, 1);
            CoreSettings.Current.MotionLevel = MotionLevel.Reduced;
            w.StepFx(0.02);
            Assert.Equal(1, dot.Opacity);
            CoreEngine.Stop();
            w.StepFx(0.02);
            Assert.Equal(0.35, dot.Opacity);
        }
        finally { CoreEngine.Stop(); }
    });

    // WPF LauncherWindow.Fx.cs:104-120, 187-237 and MotionFx.cs:75-77, 312-330.
    [Fact]
    public void RunningDot_BreathesOnlyWhileRunningWithFullMotion_AndStaysStillOtherwise() => Run(MotionLevel.Full, (shell, w, _) =>
    {
        try
        {
            var dot = w.FindControl<global::Avalonia.Controls.Shapes.Ellipse>("RunningDot")!;
            CoreSettings.Current.FlashEnabled = true;
            w.OnFxActivated(true);
            w.RefreshStatus();
            Assert.Equal(0.35, dot.Opacity);
            Step(w, 2.6);
            Assert.Equal(0.35, dot.Opacity);

            shell.StartEngine();
            w.RefreshStatus();
            Assert.Equal(0.55, dot.Opacity, 2);
            Step(w, 2.6);
            Assert.Equal(1.0, dot.Opacity, 2);
            Step(w, 2.6);
            Assert.Equal(0.55, dot.Opacity, 2);

            CoreSettings.Current.MotionLevel = MotionLevel.Reduced;
            ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.RaiseMotionGateChanged();
            Assert.Equal(1.0, dot.Opacity);
            Step(w, 2.6);
            Assert.Equal(1.0, dot.Opacity);

            CoreSettings.Current.MotionLevel = MotionLevel.Off;
            ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.RaiseMotionGateChanged();
            w.StepFx(0.05);
            Assert.False(w.FxTicking);
            Assert.Equal(1.0, dot.Opacity);

            CoreEngine.Stop();
            w.RefreshStatus();
            Assert.Equal(0.35, dot.Opacity);
            Assert.False(w.FxTicking);

            shell.StartEngine();
            w.RefreshStatus();
            Assert.Equal(1.0, dot.Opacity);
            Assert.False(w.FxTicking);

            CoreSettings.Current.MotionLevel = MotionLevel.Full;
            CoreSettings.Current.PerformanceMode = true;
            ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.RaiseMotionGateChanged();
            Assert.Equal(1.0, dot.Opacity);
            Step(w, 2.6);
            Assert.Equal(1.0, dot.Opacity);

            CoreSettings.Current.PerformanceMode = false;
            CoreSettings.Current.GentleVisuals = true;
            ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.RaiseMotionGateChanged();
            Assert.Equal(1.0, dot.Opacity);
            Step(w, 2.6);
            Assert.Equal(1.0, dot.Opacity);

            CoreSettings.Current.GentleVisuals = false;
            ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.RaiseMotionGateChanged();
            Assert.Equal(0.55, dot.Opacity, 2);
            Step(w, 2.6);
            Assert.Equal(1.0, dot.Opacity, 2);
        }
        finally
        {
            CoreSettings.Current.GentleVisuals = false;
            CoreSettings.Current.PerformanceMode = false;
            CoreEngine.Stop();
            ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.SyncShowRunning();
        }
    });

    [Fact]
    public void RunningDot_ParksOnDeactivateAndHide_AndStopsOnClose() => Run(MotionLevel.Full, (shell, w, _) =>
    {
        try
        {
            var dot = w.FindControl<global::Avalonia.Controls.Shapes.Ellipse>("RunningDot")!;
            CoreSettings.Current.FlashEnabled = true;
            shell.StartEngine();
            w.OnFxActivated(true);
            w.RefreshStatus();
            Step(w, 1.3);
            Assert.InRange(dot.Opacity, 0.7, 0.85);

            w.OnFxActivated(false);
            Assert.Equal(1.0, dot.Opacity);

            w.OnFxActivated(true);
            Assert.Equal(0.55, dot.Opacity, 2);
            Step(w, 1.3);
            Assert.InRange(dot.Opacity, 0.7, 0.85);

            w.WindowState = WindowState.Minimized;
            Assert.False(w.FxTicking);
            Assert.Equal(1.0, dot.Opacity);

            w.WindowState = WindowState.Normal;
            Assert.True(w.FxTicking);
            Assert.Equal(0.55, dot.Opacity, 2);
            Step(w, 1.3);
            Assert.InRange(dot.Opacity, 0.7, 0.85);

            w.Hide();
            Assert.False(w.FxTicking);
            Assert.Equal(1.0, dot.Opacity);

            w.Show();
            w.OnFxActivated(true);
            Step(w, 1.3);
            Assert.InRange(dot.Opacity, 0.7, 0.85);

            w.Close();
            Assert.False(w.FxTicking);
            Assert.Equal(1.0, dot.Opacity);

            w.RefreshStatus();
            w.OnFxActivated(true);
            ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.RaiseMotionGateChanged();
            w.StepFx(0.5);
            Assert.False(w.FxTicking);
            Assert.Equal(1.0, dot.Opacity);

            // Closed must unsubscribe MotionGateChanged, so an engine stop + gate pulse cannot mutate the closed dot.
            CoreEngine.Stop();
            ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.RaiseMotionGateChanged();
            Assert.Equal(1.0, dot.Opacity);
        }
        finally
        {
            CoreEngine.Stop();
            ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.SyncShowRunning();
        }
    });

    [Fact]
    public void RunningDot_StopsImmediatelyOnPanic_AndQueuedStartCannotResumeIt() => Run(MotionLevel.Full, (shell, w, _) =>
    {
        var oldHook = CoreEngine.StoppedHook;
        CoreEngine.StoppedHook = shell.OnEngineStopped;
        try
        {
            var dot = w.FindControl<global::Avalonia.Controls.Shapes.Ellipse>("RunningDot")!;
            CoreSettings.Current.FlashEnabled = true;
            shell.StartEngine();
            w.OnFxActivated(true);
            w.RefreshStatus();
            Step(w, 1.3);
            Assert.InRange(dot.Opacity, 0.7, 0.85);

            Dispatcher.UIThread.Post(() => w.RefreshStatus());
            PanicSurfaces.StopAll("running-dot panic test", shell);
            Assert.False(CoreEngine.IsRunning);
            Assert.Equal(0.35, dot.Opacity);

            Dispatcher.UIThread.RunJobs();
            Step(w, 2.6);
            Assert.Equal(0.35, dot.Opacity);

            ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();
            shell.StartEngine();
            w.RefreshStatus();
            Step(w, 1.3);
            Assert.InRange(dot.Opacity, 0.7, 0.85);

            PanicSurfaces.All.Single(s => s.Id == "launcher-running-dot").Stop(null);
            Assert.Equal(0.35, dot.Opacity);
            Step(w, 1.3);
            Assert.Equal(0.35, dot.Opacity);
        }
        finally
        {
            CoreEngine.StoppedHook = oldHook;
            CoreEngine.Stop();
            ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.SyncShowRunning();
            ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();
        }
    });

    [Fact]
    public void Stats_TweenThenRetarget_WithoutRestartOnTheStatusTick() => Run(MotionLevel.Full, (_, w, _) =>
    {
        Step(w, 2);
        CoreSettings.Current.PlayerLevel = 80;
        CoreSettings.Current.SkillPoints = 2000;
        CoreSettings.Current.PlayerXP = 100;
        w.RefreshStats();
        var level = w.FindControl<TextBlock>("StatLevel")!;
        var points = w.FindControl<TextBlock>("StatSparkles")!;
        var fill = w.FindControl<Border>("XpFill")!;
        double before = fill.Width;
        w.StepFx(0.1);
        Assert.InRange(int.Parse(level.Text!), 2, 79);
        Assert.NotEqual(2000.ToString("N0"), points.Text);
        Assert.True(fill.Width > before);
        double midway = fill.Width;
        w.RefreshStats(); // the one-second status tick must not reset the tween
        Assert.Equal(midway, fill.Width);
        Step(w, 1.2);
        Assert.Equal("80", level.Text);
        Assert.Equal(2000.ToString("N0"), points.Text);
        double target = fill.Width;
        CoreSettings.Current.PlayerXP = 0;
        w.RefreshStats();
        w.StepFx(0.1);
        Assert.InRange(fill.Width, 0.001, target - 0.001);
        w.Hide(); // no animation survives parking
        Assert.Equal(0, fill.Width);
    });

    [Fact]
    public void Stats_MotionOffSnaps_AndChangingTheGateSettlesInFlight() => Run(MotionLevel.Off, (_, w, _) =>
    {
        CoreSettings.Current.PlayerLevel = 70;
        CoreSettings.Current.SkillPoints = 1234;
        w.RefreshStats();
        Assert.Equal("70", w.FindControl<TextBlock>("StatLevel")!.Text);
        Assert.Equal(1234.ToString("N0"), w.FindControl<TextBlock>("StatSparkles")!.Text);
        CoreSettings.Current.MotionLevel = MotionLevel.Full;
        CoreSettings.Current.PlayerLevel = 90;
        w.RefreshStats();
        w.StepFx(0.1);
        Assert.NotEqual("90", w.FindControl<TextBlock>("StatLevel")!.Text);
        CoreSettings.Current.MotionLevel = MotionLevel.Off;
        w.StepFx(0.01);
        Assert.Equal("90", w.FindControl<TextBlock>("StatLevel")!.Text);
    });

    // WPF MotionFx.Odometer / BarFill (MotionFx.cs:237, 283): the stat numbers, the XP bar and the wallet chip snap while
    // the show is on screen (PanelQuiet: engine, session or Lockdown), whatever the motion level.
    [Fact]
    public void Stats_AndWalletChip_SnapWhileTheShowIsOnScreen() => Run(MotionLevel.Full, (_, w, _) =>
    {
        void ShowRunning(bool on) => ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.SetShowRunning(on);
        Step(w, 2);
        try
        {
            ShowRunning(true);
            Assert.True(ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.PanelQuiet);
            CoreSettings.Current.PlayerLevel = 80;
            CoreSettings.Current.SkillPoints = 2000;
            CoreSettings.Current.PlayerXP = 100;
            w.RefreshStats();
            w.RefreshAccount();
            Assert.Equal("80", w.FindControl<TextBlock>("StatLevel")!.Text);
            Assert.Equal(2000.ToString("N0"), w.FindControl<TextBlock>("StatSparkles")!.Text);
            Assert.Equal(2000.ToString("N0"), w.FindControl<TextBlock>("SpReadout")!.Text);
        }
        finally { ShowRunning(false); }
    });

    [Fact]
    public void CtaAndWanderingTileSheensParkOnHideAndMotionGate() => Run(MotionLevel.Full, (_, launcher, _) =>
    {
        Dispatcher.UIThread.RunJobs(); launcher.UpdateLayout();
        var cta = Assert.IsType<ConditioningControlPanel.Avalonia.Controls.CardSheenAdorner>(launcher.CtaSheen);
        Assert.True(cta.IsTicking);
        Assert.True(launcher.WanderTicking);
        launcher.WanderSheenPass();
        var wander = Assert.IsType<ConditioningControlPanel.Avalonia.Controls.CardSheenAdorner>(launcher.WanderSheen);
        Assert.True(wander.IsTicking);
        launcher.BuildTiles(); Dispatcher.UIThread.RunJobs(); launcher.UpdateLayout();
        Assert.False(wander.IsTicking); Assert.Null(launcher.WanderSheen);
        Assert.Same(cta, launcher.CtaSheen); Assert.True(cta.IsTicking); Assert.True(launcher.WanderTicking);   // rebuild restarts the wander only
        CoreSettings.Current.MotionLevel = MotionLevel.Reduced;
        ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.RaiseMotionGateChanged();
        Assert.Null(launcher.CtaSheen); Assert.False(cta.IsTicking); Assert.False(launcher.WanderTicking);
        CoreSettings.Current.MotionLevel = MotionLevel.Full;
        ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.RaiseMotionGateChanged();
        cta = Assert.IsType<ConditioningControlPanel.Avalonia.Controls.CardSheenAdorner>(launcher.CtaSheen);
        launcher.OnFxActivated(false);
        Assert.Null(launcher.CtaSheen); Assert.False(cta.IsTicking); Assert.False(launcher.WanderTicking);
        launcher.OnFxActivated(true);
        cta = Assert.IsType<ConditioningControlPanel.Avalonia.Controls.CardSheenAdorner>(launcher.CtaSheen);
        // WPF StartWanderingSheen returns on _perfLow: the Performance tier closes the ambient gate.
        CoreSettings.Current.PerformanceMode = true;
        ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.RaiseMotionGateChanged();
        Assert.False(launcher.WanderTicking); Assert.Null(launcher.CtaSheen);
        CoreSettings.Current.PerformanceMode = false;
        launcher.Hide();
        Assert.Null(launcher.CtaSheen); Assert.False(cta.IsTicking); Assert.False(launcher.WanderTicking);
    });

    [Fact]
    public void Clock_RunsOnlyWhileShownAndNotMinimised() => Run(MotionLevel.Full, (_, launcher, _) =>
    {
        Assert.True(launcher.FxTicking);
        Step(launcher, 0.5);
        Assert.NotEqual(0, launcher.SpiralTurn.Angle);   // the backdrop turns
        Assert.True(launcher.FxTicking);

        launcher.WindowState = WindowState.Minimized;
        Assert.False(launcher.FxTicking);
        launcher.WindowState = WindowState.Normal;
        Assert.True(launcher.FxTicking);

        launcher.Hide();
        Assert.False(launcher.FxTicking);
        launcher.StepFx(0.1);                            // a stray tick on a hidden launcher parks, never runs
        Assert.False(launcher.FxTicking);
    });

    [Fact]
    public void MotionOff_StopsTheClock_AndHoverSnaps() => Run(MotionLevel.Off, (shell, launcher, _) =>
    {
        launcher.StepFx(0.05);
        Assert.False(launcher.FxTicking);
        Assert.Equal(0, launcher.SpiralTurn.Angle);
        Assert.Equal(1, launcher.FindControl<Panel>("RootGrid")!.Opacity);

        var tile = Tile(launcher);
        launcher.TileHover(tile, true);
        Assert.Equal(1.02, ((TransformGroup)tile.RenderTransform!).Children.OfType<ScaleTransform>().Single().ScaleX, 3);

        // Play hides at once: no beat is held without motion.
        tile.GetVisualDescendants().OfType<Button>().First(b => !Equals(b.Tag, "tile-shortcut")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.False(launcher.IsVisible);
        Assert.True(shell.IsVisible);
    });

    [Fact]
    public void ReducedMotion_KeepsTransitions_ButNoAmbientSpin() => Run(MotionLevel.Reduced, (_, launcher, _) =>
    {
        Step(launcher, 0.5);
        Assert.Equal(0, launcher.SpiralTurn.Angle);      // ambient loops are Full-only
        Assert.True(launcher.FxTicking);                 // the edge still breathes (WPF gates it on transitions)
    });

    [Fact]
    public void Hover_LiftsGlowsAndBleeds_ThenSettles() => Run(MotionLevel.Full, (_, launcher, cues) =>
    {
        var tile = Tile(launcher);
        var scale = ((TransformGroup)tile.RenderTransform!).Children.OfType<ScaleTransform>().Single();
        var glow = launcher.FindControl<Border>("GlowLayer")!;
        launcher.TileHover(tile, true);
        Assert.Contains("launcher-hover", cues);
        Step(launcher, 0.5);
        Assert.Equal(1.02, scale.ScaleX, 3);
        Assert.Null(tile.Effect);
        var shadow = ((Panel)tile.Child!).Children.OfType<Border>().Single();
        Assert.InRange(shadow.BoxShadow[0].Color.A, (byte)177, (byte)179);
        Assert.Equal(0.45, glow.Opacity, 3);

        launcher.TileHover(tile, false);
        Step(launcher, 0.5);
        Assert.Equal(1, scale.ScaleX, 3);
        Assert.Equal(0.28, glow.Opacity, 3);
    });

    [Fact]
    public void PointerDepth_FollowsWpfDistances_AndSettlesOnLeave() => Run(MotionLevel.Full, (_, w, _) =>
    {
        w.OnFxActivated(true);
        var clock = new SteppedUtc();
        LauncherWindow.LauncherSfx.Clock = clock;
        try
        {
            w.MouseMove(new Point(w.Bounds.Width - 1, w.Bounds.Height - 1));
            Step(w, 0.3);
            var glow = (TranslateTransform)w.FindControl<Border>("GlowLayer")!.RenderTransform!;
            Assert.InRange(glow.X, 17, 18);
            Assert.InRange(glow.Y, 17, 18);
            var spiral = ((TransformGroup)w.FindControl<Panel>("SpiralLayer")!.RenderTransform!).Children.OfType<TranslateTransform>().Single();
            Assert.InRange(spiral.X, -12, -11);
            // Same clock instant: the 33 ms throttle must ignore a second move.
            w.MouseMove(new Point(w.Bounds.Width / 2, w.Bounds.Height / 2));
            Step(w, 0.3);
            Assert.InRange(glow.X, 17, 18);
            clock.Now += TimeSpan.FromMilliseconds(34);
            w.MoveDepth(new Point(1, 1)); // avoid an implicit render advancing wall time
            w.StepFx(0.13); // halfway through 260 ms: quadratic out covers 75 percent
            Assert.InRange(glow.X, -9.1, -8.8);
            double glowAtBlur = glow.X, spiralAtBlur = spiral.X;
            w.OnFxActivated(false);
            Assert.Equal(glowAtBlur, glow.X); // losing focus starts a tween, never a jump
            Assert.Equal(spiralAtBlur, spiral.X);
            w.StepFx(0.13);
            Assert.Equal(glowAtBlur * 0.25, glow.X, 6); // 260 ms quadratic ease-out
            Assert.Equal(spiralAtBlur * 0.25, spiral.X, 6);
            w.StepFx(0.14);
            Assert.Equal(0, glow.X);
            Assert.Equal(0, spiral.X);
            w.OnFxActivated(true);
            clock.Now += TimeSpan.FromSeconds(1);
            w.MouseMove(new Point(w.Bounds.Width / 2, w.Bounds.Height / 2));
            Step(w, 0.3);
            Assert.Equal(0, glow.X, 2);
        }
        finally { LauncherWindow.LauncherSfx.Clock = TimeProvider.System; }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deactivation_ParallaxSnapsWithoutTransitionsOrInPerformanceMode(bool performance) => Run(MotionLevel.Full, (_, w, _) =>
    {
        var clock = LauncherWindow.LauncherSfx.Clock;
        LauncherWindow.LauncherSfx.Clock = new SteppedUtc();
        try
        {
            w.OnFxActivated(true);
            w.MoveDepth(new Point(w.Bounds.Width, w.Bounds.Height));
            Step(w, 0.3);
            var glow = (TranslateTransform)w.FindControl<Border>("GlowLayer")!.RenderTransform!;
            Assert.InRange(glow.X, 17, 18);
            CoreSettings.Current.MotionLevel = performance ? MotionLevel.Full : MotionLevel.Off;
            CoreSettings.Current.PerformanceMode = performance;
            w.OnFxActivated(false);
            Assert.Equal(0, glow.X);
            Assert.Equal(0, glow.Y);
        }
        finally { LauncherWindow.LauncherSfx.Clock = clock; }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Depth_HideAndMinimizeSnapEvenDuringTheFocusReturn(bool minimize) => Run(MotionLevel.Full, (_, w, _) =>
    {
        var clock = LauncherWindow.LauncherSfx.Clock;
        LauncherWindow.LauncherSfx.Clock = new SteppedUtc();
        try
        {
            w.OnFxActivated(true);
            w.MoveDepth(new Point(w.Bounds.Width, w.Bounds.Height));
            Step(w, 0.3);
            var glow = (TranslateTransform)w.FindControl<Border>("GlowLayer")!.RenderTransform!;
            Assert.InRange(glow.X, 17, 18);
            w.OnFxActivated(false);
            Assert.InRange(glow.X, 17, 18);
            if (minimize) w.WindowState = WindowState.Minimized; else w.Hide();
            Assert.Equal(0, glow.X);
            Assert.Equal(0, glow.Y);
            Assert.False(w.FxTicking);
        }
        finally { LauncherWindow.LauncherSfx.Clock = clock; }
    });

    [Fact]
    public void TileDepth_SlidesArtAgainstPointer_TintsTitle_AndReturnsHome() => Run(MotionLevel.Full, (_, w, _) =>
    {
        Step(w, 1); // Measure hover after the show entrance has settled.
        var tile = Tile(w);
        var title = tile.GetVisualDescendants().OfType<TextBlock>().Single(t => t.FontSize == 19);
        var brush = (SolidColorBrush)title.Foreground!;
        var rest = brush.Color;
        var artHost = tile.GetVisualDescendants().OfType<Panel>().Single(p => p.RenderTransform is TranslateTransform);
        var shift = (TranslateTransform)artHost.RenderTransform!;
        var at = tile.TranslatePoint(new Point(tile.Bounds.Width * 0.9, tile.Bounds.Height * 0.9), w)!.Value;
        w.MouseMove(at);
        Step(w, 0.3);
        Assert.InRange(shift.X, -5.7, -5.5);
        Assert.InRange(shift.Y, -5.7, -5.5);
        Assert.NotEqual(rest, brush.Color);
        w.MouseMove(new Point(2, 2));
        Step(w, 0.3);
        Assert.Equal(0, shift.X, 3);
        Assert.Equal(0, shift.Y, 3);
        Assert.Equal(rest, brush.Color);
    });

    [Fact]
    public void TitleTint_FollowsHover_AndReturnsHome() => Run(MotionLevel.Full, (_, w, _) =>
    {
        var tile = Tile(w);
        var brush = (SolidColorBrush)tile.GetVisualDescendants().OfType<TextBlock>()
            .Single(t => t.FontSize == 19).Foreground!;
        var rest = brush.Color;
        w.TileHover(tile, true);
        Step(w, 0.18);
        Assert.NotEqual(rest, brush.Color);
        w.TileHover(tile, false);
        Step(w, 0.18);
        Assert.Equal(rest, brush.Color);
    });

    [Theory]
    [InlineData(MotionLevel.Off)]
    [InlineData(MotionLevel.Reduced)]
    public void ArtDrift_RespectsAmbientMotionSetting(MotionLevel motion) => Run(motion, (_, w, _) =>
    {
        var image = new Image();
        ((Panel)((Border)Tile(w)).Child!).Children.Add(image);
        w.DecorateArt(image);
        var scale = (ScaleTransform)image.RenderTransform!;
        double before = scale.ScaleX;
        Step(w, 2);
        Assert.Equal(before, scale.ScaleX);
        var wordmark = (ScaleTransform)w.FindControl<Image>("WordmarkImage")!.RenderTransform!;
        Assert.Equal(1, wordmark.ScaleX);
    });

    [Fact]
    public void ArtDrift_FollowsFourteenSecondSineLeg_AndParksOnDeactivation() => Run(MotionLevel.Full, (_, w, _) =>
    {
        var image = new Image();
        ((Panel)Tile(w).Child!).Children.Add(image);
        w.DecorateArt(image);
        Assert.True(ConditioningControlPanel.Avalonia.Controls.HoverPop.GetIsEnabled(image));
        var scale = (ScaleTransform)image.RenderTransform!;
        w.OnFxActivated(true);
        Step(w, 14.1);
        Assert.InRange(scale.ScaleX, 1.069, 1.071);
        w.OnFxActivated(false);
        double parked = scale.ScaleX;
        Step(w, 2);
        Assert.Equal(parked, scale.ScaleX);
        w.OnFxActivated(true);
        Step(w, 14.1);
        Assert.InRange(scale.ScaleX, 1, 1.001);
    });

    // WPF Backdrop.cs:110-123, 283-321: tiles alternate a home direction (out to 1.07 or in to 1); a park (deactivation)
    // pauses the drift, and the resume heads for the tile's OWN target again, not the way it was going when it stopped.
    // Both tiles start by growing (an "in" tile already sits at 1), so a resume half way up splits them.
    [Fact]
    public void ArtDrift_ResumeHeadsForTheTilesOwnTarget() => Run(MotionLevel.Full, (_, w, _) =>
    {
        var images = new[] { new Image(), new Image() };
        foreach (var image in images)
        {
            ((Panel)Tile(w).Child!).Children.Add(image);
            w.DecorateArt(image);
        }
        var scales = images.Select(i => (ScaleTransform)i.RenderTransform!).ToArray();
        w.OnFxActivated(true);
        Step(w, 7);
        var mid = scales.Select(sc => sc.ScaleX).ToArray();
        Assert.All(mid, m => Assert.InRange(m, 1.02, 1.05));
        w.OnFxActivated(false);
        w.OnFxActivated(true);
        Step(w, 1);
        Assert.Equal(1, Enumerable.Range(0, 2).Count(i => scales[i].ScaleX > mid[i]));
        Assert.Equal(1, Enumerable.Range(0, 2).Count(i => scales[i].ScaleX < mid[i]));
    });

    [Fact]
    public void WordmarkDrift_HasFortySecondLeg_AndResetsWhenHidden() => Run(MotionLevel.Full, (_, w, _) =>
    {
        var host = w.FindControl<Grid>("Wordmark")!;
        var image = w.FindControl<Image>("WordmarkImage")!;
        var title = host.GetVisualDescendants().OfType<TextBlock>().Single();
        var scale = Assert.IsType<ScaleTransform>(image.RenderTransform);
        Assert.True(host.ClipToBounds);
        Assert.Equal(RelativePoint.Center, image.RenderTransformOrigin);
        Assert.Null(host.RenderTransform);
        Assert.Null(((StackPanel)image.Parent!).RenderTransform);
        Assert.Null(title.RenderTransform);
        w.Hide(); w.Show();
        w.OnFxActivated(true);
        Step(w, 40.1);
        Assert.InRange(scale.ScaleX, 1.039, 1.041);
        Assert.Null(title.RenderTransform);
        Assert.Null(host.RenderTransform);
        w.OnFxActivated(false);
        Assert.Equal(1, scale.ScaleX);
        w.OnFxActivated(true);
        Step(w, 40.1);
        Assert.InRange(scale.ScaleX, 1.039, 1.041);
        w.Hide();
        Assert.Equal(1, scale.ScaleX);
    });

    [Fact]
    public void ArtHover_PausesDrift_AndLeaveResumesIt() => Run(MotionLevel.Full, (_, w, _) =>
    {
        var tile = Tile(w);
        var art = new Image { Width = 80, Height = 80,
            Source = new DrawingImage { Drawing = new GeometryDrawing
                { Brush = Brushes.HotPink, Geometry = new RectangleGeometry(new Rect(0, 0, 80, 80)) } } };
        ((Panel)tile.Child!).Children.Add(art);
        w.DecorateArt(art);
        var scale = (ScaleTransform)art.RenderTransform!;
        w.OnFxActivated(true);
        Step(w, 2);
        w.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var at = art.TranslatePoint(new Point(40, 40), w)!.Value;
        w.MouseMove(at);
        Assert.True(art.IsPointerOver);
        var before = scale.ScaleX;
        Step(w, 2);
        Assert.Equal(before, scale.ScaleX);
        w.MouseMove(new Point(2, 2));
        Assert.False(art.IsPointerOver);
        Step(w, 2);
        Assert.NotEqual(before, scale.ScaleX);
    });

    [Fact]
    public void GrantChanges_RevealAndRevokeRace_WithoutRestagingUnchangedTiles() => Run(MotionLevel.Full, (_, w, _) =>
    {
        // Driven through the head's real ownership store: a counter reply's snapshot lands via
        // PrizeOwnership.ApplySnapshot, which must raise PrizeGrants.GrantsChanged itself.
        var (old, oldSeam) = (ConditioningControlPanel.Services.Race.RacingAccess.IsGrantedProvider, PrizeOwnership.IsGranted);
        var (get, put) = (CoreSecrets.RetrieveProvider, CoreSecrets.StoreProvider);
        var secrets = new Dictionary<string, string?>();   // AuthToken lives in CoreSecrets
        CoreSecrets.RetrieveProvider = k => secrets.TryGetValue(k, out var v) ? v : null;
        CoreSecrets.StoreProvider = (k, v) => secrets[k] = v;
        var s = CoreSettings.Current;
        (s.UnifiedId, s.AuthToken, s.OfflineMode) = ("u-launch", "t-launch", false);
        PrizeOwnership.IsGranted = PrizeOwnership.Held;
        PrizeOwnership.ResetHeld();
        ConditioningControlPanel.Services.Race.RacingAccess.IsGrantedProvider = id => PrizeOwnership.IsGranted(id);
        var track = ConditioningControlPanel.Services.Prizes.PrizeGrants.RacingTrack(0);
        try
        {
            w.BuildTiles();
            var grid = w.FindControl<UniformGrid>("GamesGrid")!;
            var first = grid.Children[0];
            PrizeOwnership.ApplySnapshot("u-launch", 1, new[] { "unrelated.prize" });
            Assert.Same(first, grid.Children[0]);
            // WPF 7.2 LauncherCatalogue.cs:238: the Racing Thoughts tile is always revealed (Prime padlock), so a
            // track grant or revocation changes no tile and restages nothing.
            Assert.Contains(grid.Children.OfType<Border>(), b => Equals(b.Tag, "race"));
            PrizeOwnership.ApplySnapshot("u-launch", 2, new[] { "unrelated.prize", track });
            Assert.Same(first, grid.Children[0]);
            Assert.Contains(grid.Children.OfType<Border>(), b => Equals(b.Tag, "race"));
            PrizeOwnership.ApplySnapshot("u-launch", 3, new[] { "unrelated.prize" });
            Assert.Same(first, grid.Children[0]);
            Assert.Contains(grid.Children.OfType<Border>(), b => Equals(b.Tag, "race"));
        }
        finally
        {
            ConditioningControlPanel.Services.Race.RacingAccess.IsGrantedProvider = old;
            PrizeOwnership.IsGranted = oldSeam;
            PrizeOwnership.ResetHeld();
            (CoreSecrets.RetrieveProvider, CoreSecrets.StoreProvider) = (get, put);
        }
    });

    /// <summary>Owner decision 1b (fix3 pop): the play button's burst is the user's own action, so the CPU path's
    /// lighter tier keeps it; the user's own Performance mode drops it, as WPF Fx.cs:316.</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Play_BurstsOnTheCpuPath(bool userPerformance, bool present) => Run(MotionLevel.Full, (_, launcher, _) =>
    {
        try
        {
            Step(launcher, 0.4);
            CpuTier.On(userPerformance);
            Tile(launcher).GetVisualDescendants().OfType<Button>().First(b => !Equals(b.Tag, "tile-shortcut")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(present, launcher.BurstLayer.BurstCount > 0);
        }
        finally { CpuTier.Off(); }
    });

    [Fact]
    public void Play_HoldsTheHideForTheBeat_ShakesDimsAndFades() => Run(MotionLevel.Full, (shell, launcher, cues) =>
    {
        Assert.Contains("launcher-open", cues);
        Step(launcher, 0.4);                             // the fade-in lands
        var card = launcher.FindControl<Border>("PanelCard")!;
        Tile(launcher).GetVisualDescendants().OfType<Button>().First(b => !Equals(b.Tag, "tile-shortcut")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Contains("launcher-launch", cues);
        Assert.True(launcher.IsVisible);                 // held for the beat

        launcher.StepFx(0.05);
        Assert.NotEqual(0, launcher.ShakeSlide.X);
        Step(launcher, 0.3);
        Assert.Equal(0.55, card.Opacity, 2);             // the rest stepped back
        Assert.True(launcher.IsVisible);

        Step(launcher, 0.3);                             // FadeLeadMs + FadeOutMs = 450 ms
        Dispatcher.UIThread.RunJobs();
        Assert.False(launcher.IsVisible);
        Assert.True(shell.IsVisible);
        Assert.Equal(1, launcher.FindControl<Panel>("RootGrid")!.Opacity);
    });

    [Fact]
    public void Sounds_RespectTheLauncherSpeaker() => Run(MotionLevel.Full, (_, launcher, cues) =>
    {
        cues.Clear();
        CoreSettings.Current.LauncherSoundEnabled = false;
        launcher.TileHover(Tile(launcher), true);
        launcher.FindControl<Button>("BtnMinimize")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Empty(cues);
        CoreSettings.Current.LauncherSoundEnabled = true;
        launcher.WindowState = WindowState.Normal;
        launcher.FindControl<Button>("BtnMinimize")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(new[] { "launcher-click" }, cues);
    });

    /// <summary>WPF LauncherWindow.Sound.cs: a real click on the title-bar speaker mutes in silence,
    /// repaints (slash, dim cone, unmute tooltip); unmuting answers with one click.</summary>
    [Fact]
    public void SpeakerButton_ByRealClick_MutesQuietly_UnmutesWithANote() => Run(MotionLevel.Full, (_, launcher, cues) =>
    {
        var btn = launcher.FindControl<Button>("BtnSound")!;
        var slash = launcher.FindControl<global::Avalonia.Controls.Shapes.Path>("SoundSlash")!;
        void Press()
        {
            var p = btn.TranslatePoint(new Point(btn.Bounds.Width / 2, btn.Bounds.Height / 2), launcher)!.Value;
            launcher.MouseDown(p, MouseButton.Left);
            launcher.MouseUp(p, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.False(slash.IsVisible);
        Assert.Equal(Loc.Get("launcher_sound_mute"), ToolTip.GetTip(btn));
        cues.Clear();
        Press();
        Assert.False(CoreSettings.Current.LauncherSoundEnabled);
        Assert.True(slash.IsVisible);
        Assert.False(launcher.FindControl<global::Avalonia.Controls.Shapes.Path>("SoundWaves")!.IsVisible);
        Assert.Equal(Loc.Get("launcher_sound_unmute"), ToolTip.GetTip(btn));
        Assert.Empty(cues);
        Press();
        Assert.True(CoreSettings.Current.LauncherSoundEnabled);
        Assert.False(slash.IsVisible);
        Assert.Equal(new[] { "launcher-click" }, cues);
    });

    private sealed class SteppedUtc : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow.AddDays(1);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void Hover_ByRealPointer_PlaysTheThrottledMelody() => Run(MotionLevel.Full, (_, launcher, cues) =>
    {
        var clock = new SteppedUtc();
        LauncherWindow.LauncherSfx.Clock = clock;
        try
        {
            var tile = Tile(launcher);
            var scale = ((TransformGroup)tile.RenderTransform!).Children.OfType<ScaleTransform>().Single();
            var centre = tile.TranslatePoint(new Point(tile.Bounds.Width / 2, tile.Bounds.Height / 2), launcher)!.Value;
            cues.Clear();
            launcher.MouseMove(centre);
            Step(launcher, 0.4);
            Assert.Equal(1.02, scale.ScaleX, 3);
            launcher.MouseMove(new Point(2, 2));
            launcher.MouseMove(centre);                  // re-entered inside MinGapMs: no second note
            Assert.Single(cues, c => c == "launcher-hover");
            clock.Now += TimeSpan.FromMilliseconds(LauncherMelody.MinGapMs + 1);
            launcher.MouseMove(new Point(2, 2));
            launcher.MouseMove(centre);
            Assert.Equal(2, cues.Count(c => c == "launcher-hover"));
        }
        finally { LauncherWindow.LauncherSfx.Clock = TimeProvider.System; }
    });

    [Fact]
    public void Play_OffScreen_IsSilent() => Run(MotionLevel.Full, (shell, launcher, cues) =>
    {
        launcher.Hide();                                 // a game boot / handoff plays with the launcher off screen
        cues.Clear();
        launcher.Play(LauncherCards.Find("intake")!);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(cues);
        Assert.True(shell.IsVisible);
    });

    /// <summary>WPF LauncherHost.cs:360-366: a pending leash punishment sends a game tile to the gate on
    /// the panel instead of the game.</summary>
    [Fact]
    public void Play_UnderALeashPunishment_GoesToTheGate() => Run(MotionLevel.Full, (shell, launcher, _) =>
    {
        var (oldDue, oldGate) = (MainShellWindow.LeashGateDueProvider, MainShellWindow.PresentLeashGateProvider);
        int gates = 0;
        MainShellWindow.LeashGateDueProvider = () => true;
        MainShellWindow.PresentLeashGateProvider = _ => gates++;
        try
        {
            launcher.Hide();                             // off screen: no exit beat to wait out
            launcher.Play(LauncherCards.Find("intake")!);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, gates);
            Assert.NotEqual("gradedintake", shell.CurrentTab);
        }
        finally { (MainShellWindow.LeashGateDueProvider, MainShellWindow.PresentLeashGateProvider) = (oldDue, oldGate); }
    });

    [Fact]
    public void Deactivated_ParksTheSpirals() => Run(MotionLevel.Full, (_, launcher, _) =>
    {
        Step(launcher, 0.3);
        // Headless never moves activation between windows; drive the Deactivated/Activated handlers.
        launcher.OnFxActivated(false);
        double parked = launcher.SpiralTurn.Angle;
        Step(launcher, 0.5);
        Assert.Equal(parked, launcher.SpiralTurn.Angle);
        launcher.OnFxActivated(true);
        Step(launcher, 0.5);
        Assert.NotEqual(parked, launcher.SpiralTurn.Angle);
    });

    // ------------------------------------------------------------------ the sparkle trail (WPF Fx.cs:302-372, Choreo.cs:500-556)

    private static IEnumerable<global::Avalonia.Controls.Shapes.Ellipse> Sparks(LauncherWindow w) =>
        w.FindControl<Canvas>("TrailCanvas")!.Children.OfType<global::Avalonia.Controls.Shapes.Ellipse>();

    // TrailAt directly: a headless MouseMove runs the real frame clock on wall time, which retires the sparks.
    [Fact]
    public void Trail_SparksUnderThePointer_ThrottledCappedTintedAndGone() => Run(MotionLevel.Full, (_, w, _) =>
    {
        var clock = new SteppedUtc();
        LauncherWindow.LauncherSfx.Clock = clock;
        try
        {
            w.OnFxActivated(true);                        // headless never activates the window
            var canvas = w.FindControl<Canvas>("TrailCanvas")!;
            var tile = Tile(w);
            var centre = tile.TranslatePoint(new Point(tile.Bounds.Width / 2, tile.Bounds.Height / 2), w)!.Value;
            w.TileHover(tile, true);                      // the hovered tile's hue tints the trail
            w.TrailAt(centre);
            Assert.InRange(w.TrailLive, 3, 5);
            Assert.Equal(w.TrailLive, canvas.Children.Count);
            var hue = ((RadialGradientBrush)w.FindControl<Border>("GlowLayer")!.Background!).GradientStops[0].Color;
            Assert.All(Sparks(w), s => Assert.Equal(hue, ((ISolidColorBrush)s.Fill!).Color));
            int first = w.TrailLive;
            w.TrailAt(new Point(centre.X + 4, centre.Y)); // same instant: inside the 30 ms throttle
            Assert.Equal(first, w.TrailLive);

            for (int i = 0; i < 20; i++) { clock.Now += TimeSpan.FromMilliseconds(31); w.TrailAt(centre); }
            Assert.Equal(48, w.TrailLive);                // TrailMaxLive
            Assert.Contains(canvas.Children, c => c is global::Avalonia.Controls.Shapes.Path);   // every eighth a star

            Step(w, 0.6);                                 // sparks live 460 ms, stars 520 ms
            Assert.Equal(0, w.TrailLive);
            Assert.Empty(canvas.Children);

            w.TileHover(tile, false);
            clock.Now += TimeSpan.FromMilliseconds(31);
            w.TrailAt(new Point(4, 4));                   // nothing hovered: the particle colour
            Assert.All(Sparks(w), s => Assert.Equal(global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.ParticleColor,
                ((ISolidColorBrush)s.Fill!).Color));

            w.OnFxActivated(false);                       // WPF ParkFx clears the canvas and spawns nothing
            Assert.Empty(canvas.Children);
            clock.Now += TimeSpan.FromMilliseconds(31);
            w.TrailAt(centre);
            Assert.Equal(0, w.TrailLive);

            w.OnFxActivated(true);                        // the real pointer reaches it
            clock.Now += TimeSpan.FromMilliseconds(31);
            int spawned = w.TrailSpawned;
            w.MouseMove(centre);
            Assert.InRange(w.TrailSpawned - spawned, 3, 5);
        }
        finally { LauncherWindow.LauncherSfx.Clock = TimeProvider.System; }
    });

    [Fact]
    public void Trail_QuietAfterAShow_AndUnderTheVeil() => Run(MotionLevel.Full, (_, w, _) =>
    {
        var clock = new SteppedUtc();
        LauncherWindow.LauncherSfx.Clock = clock;
        try
        {
            Reopen(w);
            w.OnFxActivated(true);
            w.TrailAt(new Point(40, 40));
            Assert.Equal(0, w.TrailLive);                 // WPF MarkTransition: 650 ms after a show
            clock.Now += TimeSpan.FromMilliseconds(651);
            w.TrailAt(new Point(50, 40));
            Assert.True(w.TrailLive > 0);

            Step(w, 0.6);
            w.FindControl<Border>("LockdownVeil")!.IsVisible = true;
            clock.Now += TimeSpan.FromMilliseconds(31);
            w.TrailAt(new Point(40, 40));
            Assert.Equal(0, w.TrailLive);
        }
        finally { LauncherWindow.LauncherSfx.Clock = TimeProvider.System; }
    });

    [Fact]
    public void Trail_StaysOffBelowFullMotion() => Run(MotionLevel.Reduced, (_, w, _) =>
    {
        var clock = new SteppedUtc();
        LauncherWindow.LauncherSfx.Clock = clock;
        try
        {
            w.OnFxActivated(true);
            w.TrailAt(new Point(40, 40));
            Assert.Equal(0, w.TrailLive);
        }
        finally { LauncherWindow.LauncherSfx.Clock = TimeProvider.System; }
    });

    /// <summary>WPF LauncherWindow.xaml.cs:365 and :375: a mod row and Manage mods click. A MenuItem is no Button,
    /// so the window-wide click cue never hears them.</summary>
    [Fact]
    public void ModMenu_RowsClick() => Run(MotionLevel.Full, (_, w, cues) =>
    {
        var pill = w.FindControl<Button>("ModPill")!;
        pill.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var manage = pill.ContextMenu!.Items.OfType<MenuItem>().Last();
        cues.Clear();
        w.SwitchMod("no-such-mod");
        Assert.Equal(new[] { "launcher-click" }, cues);
        cues.Clear();
        manage.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(new[] { "launcher-click" }, cues);
    });

    [Fact]
    public void Close_DropsAPendingExit() => Run(MotionLevel.Full, (shell, launcher, _) =>
    {
        Tile(launcher).GetVisualDescendants().OfType<Button>().First(b => !Equals(b.Tag, "tile-shortcut")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(launcher.IsVisible);                 // held for the beat
        launcher.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.False(shell.IsVisible);                   // the held step never ran
    });

    // ------------------------------------------------------------------ the edge (WPF LauncherWindow.Edge.cs)

    private static void Frames(LauncherWindow w, int n)
    {
        for (int i = 0; i < n; i++) w.StepFx(0.02);
    }

    /// <summary>Hide + Show restarts the open cue with no dispatcher turn in between, so no real tick runs.</summary>
    private static (Border Glow, Border Glint) Reopen(LauncherWindow w)
    {
        w.Hide();
        w.Show();
        return (w.FindControl<Border>("EdgeGlow")!, w.FindControl<Border>("EdgeGlint")!);
    }

    [Fact]
    public void Edge_FlaresBreathesAndGlints_OnWpfTiming() => Run(MotionLevel.Full, (_, launcher, _) =>
    {
        var (glow, glint) = Reopen(launcher);
        Frames(launcher, 7);                              // FlareEdge: 0.85 at 140 ms
        Assert.Equal(0.85, glow.Opacity, 2);
        Assert.Equal(0.9 * 140 / 250, glint.Opacity, 2);  // RunGlint: fades in over 250 ms
        Frames(launcher, 18);                             // 500 ms: the glint holds 0.9
        Assert.Equal(0.9, glint.Opacity, 2);
        Frames(launcher, 20);                             // 900 ms: back to rest
        Assert.Equal(0.3, glow.Opacity, 2);
        Frames(launcher, 31);                             // 1.52 s: the glint is gone
        Assert.Equal(0, glint.Opacity);
        Frames(launcher, 130);                            // breath (from 0.92 s): 0.30 -> 0.44 over 3.2 s
        Assert.Equal(0.44, glow.Opacity, 2);
        Frames(launcher, 484);                            // 13.8 s: no idle glint yet
        Assert.Equal(0, glint.Opacity);
        Frames(launcher, 20);                             // 14.2 s: the idle glint passes (OnEdgeIdle, 14 s)
        Assert.True(glint.Opacity > 0.5, $"idle glint {glint.Opacity}");
    });

    /// <summary>Lane perf (WSLg on the CPU): the edge breath repainted the whole launcher every frame. On the
    /// software-render floor the open flare and glint still play, then the edge holds at rest and the clock stops.</summary>
    [Fact]
    public void Edge_HoldsAtRestBetweenFlaresOnTheCpuPath() => Run(MotionLevel.Full, (_, launcher, _) =>
    {
        global::ConditioningControlPanel.Avalonia.Platform.SoftwareRender.ResetForTests();
        try
        {
            global::ConditioningControlPanel.Avalonia.Platform.SoftwareRender.Report(true);
            var (glow, glint) = Reopen(launcher);
            Frames(launcher, 7);
            Assert.Equal(0.85, glow.Opacity, 2);              // the open flare still plays
            Frames(launcher, 80);                             // 1.74 s: flare and glint are done
            Assert.Equal(0.3, glow.Opacity, 2);
            Assert.Equal(0, glint.Opacity);
            Frames(launcher, 130);                            // no breath: still at rest
            Assert.Equal(0.3, glow.Opacity, 2);
        }
        finally { global::ConditioningControlPanel.Avalonia.Platform.SoftwareRender.ResetForTests(); }
    });

    [Fact]
    public void Edge_FocusBack_GlintsAtMostEveryFourSeconds() => Run(MotionLevel.Full, (_, launcher, cues) =>
    {
        var clock = new SteppedUtc();
        LauncherWindow.LauncherSfx.Clock = clock;
        try
        {
            var (_, glint) = Reopen(launcher);
            Frames(launcher, 80);                         // the open glint is done
            cues.Clear();
            clock.Now += TimeSpan.FromSeconds(3.9);
            launcher.OnFxActivated(true);                 // inside the 4 s gap: no second cue
            launcher.StepFx(0.1);
            Assert.DoesNotContain("launcher-edge", cues);
            Assert.Equal(0, glint.Opacity);

            clock.Now += TimeSpan.FromSeconds(0.2);       // 4.1 s since the open's cue
            launcher.OnFxActivated(true);
            launcher.StepFx(0.1);
            Assert.Contains("launcher-edge", cues);
            Assert.True(glint.Opacity > 0, "focus back runs the glint");
        }
        finally { LauncherWindow.LauncherSfx.Clock = TimeProvider.System; }
    });

    [Fact]
    public void Edge_ParksWhenMinimisedOrHidden() => Run(MotionLevel.Full, (_, launcher, _) =>
    {
        var (glow, glint) = Reopen(launcher);
        Frames(launcher, 7);
        launcher.WindowState = WindowState.Minimized;
        Assert.False(launcher.FxTicking);
        Assert.Equal(0.3, glow.Opacity);
        Assert.Equal(0, glint.Opacity);
        launcher.WindowState = WindowState.Normal;
        Frames(launcher, 7);
        launcher.Hide();
        Assert.False(launcher.FxTicking);
        Assert.Equal(0.3, glow.Opacity);
        Assert.Equal(0, glint.Opacity);
    });

    [Fact]
    public void Edge_WindowIsRounded_AndTheGlintTurnsInTheUnitBox() => Run(MotionLevel.Full, (_, launcher, _) =>
    {
        Assert.Equal(Win32Properties.WindowCornerPreference.Round, Win32Properties.GetWindowCornerPreference(launcher));
        Assert.Contains(WindowTransparencyLevel.Transparent, launcher.TransparencyLevelHint);
        Assert.Equal(0, ((ISolidColorBrush)launcher.Background!).Color.A);
        var frame = launcher.FindControl<Border>("WindowFrame")!;
        Assert.True(frame.ClipToBounds);
        Assert.Equal(new CornerRadius(8), frame.CornerRadius);
        launcher.WindowState = WindowState.Maximized;
        Assert.Equal(new CornerRadius(0), frame.CornerRadius);
        launcher.WindowState = WindowState.Normal;
        Assert.Equal(new CornerRadius(8), frame.CornerRadius);

        // WPF RelativeTransform: a quarter turn carries the band's right-middle end to the bottom-middle.
        // Ten Games tiles (Back Room and Arcademy since ffe82797ae) grow the window once by their overflow, to a square
        // 1280x1280 here (WPF LauncherWindow.xaml.cs:620-630 GrowToFitTiles, once per window, never fighting a resize).
        // A square box cannot tell a relative turn from an absolute one, so put the launcher back on WPF's 1280x800
        // (LauncherWindow.xaml:10) by hand first.
        launcher.Height = 800;
        Dispatcher.UIThread.RunJobs();
        launcher.UpdateLayout();
        var b = launcher.FindControl<Border>("EdgeGlint")!.Bounds;
        Assert.True(b.Width > b.Height && b.Height > 0, $"glint {b} window {launcher.Bounds}");
        launcher.EdgeGlintSpin.Angle = 90;
        launcher.ApplyGlintSpin();
        var p = new Point(b.Width, b.Height / 2) * launcher.EdgeGlintRel.Matrix;
        Assert.Equal(b.Width / 2, p.X, 3);
        Assert.Equal(b.Height, p.Y, 3);
    });
}
