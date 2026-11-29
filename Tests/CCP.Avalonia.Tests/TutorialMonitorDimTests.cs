using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Tours;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

// WPF TutorialOverlay.xaml:8, TutorialOverlay.xaml.cs:52-59 and :360-424: the coach mark covers
// MainWindow's whole monitor. The satellite draws that outside the host window.
[Collection(RunsAloneCollection.Name)]
public class TutorialMonitorDimTests
{
    private sealed class Store : TutorialService.ITourCompletionStore
    {
        public bool Has(string name) => false;
        public void Latch(string name) { }
    }

    private static global::Avalonia.Platform.Screen MakeScreen(PixelRect bounds, double scaling)
    {
        var screen = (global::Avalonia.Platform.Screen)Activator.CreateInstance(typeof(global::Avalonia.Platform.PlatformScreen),
            new object[] { new global::Avalonia.Platform.PlatformHandle(new IntPtr(bounds.X + 1), "headless-test") })!;
        typeof(global::Avalonia.Platform.Screen).GetProperty("Scaling")!.SetValue(screen, scaling);
        typeof(global::Avalonia.Platform.Screen).GetProperty("Bounds")!.SetValue(screen, bounds);
        typeof(global::Avalonia.Platform.Screen).GetProperty("WorkingArea")!.SetValue(screen, bounds);
        typeof(global::Avalonia.Platform.Screen).GetProperty("IsPrimary")!.SetValue(screen, true);
        return screen;
    }

    private static long Area(PixelRect[] rects) => rects.Sum(r => (long)r.Width * r.Height);

    private static void AssertLeavesClear(PixelRect[] rects, PixelRect monitor, PixelRect hole)
    {
        Assert.All(rects, r => Assert.False(r.Intersects(hole), $"{r} covers the host {hole}"));
        Assert.Equal((long)monitor.Width * monitor.Height - (long)hole.Width * hole.Height, Area(rects));
    }

    [Fact]
    public void MixedScaleHostRectIsLeftClear()
    {
        // Satellite monitor at 100 %, host on a 200 % monitor: the host's frame is 800x600 px.
        var monitor = new PixelRect(1920, 0, 2560, 1440);
        var host = TutorialOverlay.HostPixelRect(new PixelPoint(2000, 100), new Size(400, 300), 2.0);
        Assert.Equal(new PixelRect(2000, 100, 800, 600), host);
        var rects = TutorialOverlay.MonitorDimRects(monitor, host);
        AssertLeavesClear(rects, new PixelRect(0, 0, 2560, 1440), new PixelRect(80, 100, 800, 600));
    }

    private static Task WithDialogTour(Action<Window, Window, TutorialOverlay> check, bool hideMain = false,
        double scale = 1.5, PixelPoint? dialogPos = null, Size? dialogSize = null, Func<Button>? makeTarget = null) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var previousStore = TutorialService.CompletionStore;
        var previousQuery = ScreenList.QueryOverride;
        TutorialService.CompletionStore = new Store();
        TutorialHead.Seed();
        TutorialHead.ResetForTests();
        var main = new Window { Width = 800, Height = 600, Content = new Button { Content = "Main" } };
        var size = dialogSize ?? new Size(400, 300);
        var target = makeTarget?.Invoke();
        var dialog = new Window { Width = size.Width, Height = size.Height,
            Content = target != null ? new Canvas { Children = { target } } : (object)new Button { Content = "Dialog" },
            WindowStartupLocation = WindowStartupLocation.Manual, Position = dialogPos ?? new PixelPoint(300, 200) };
        if (target?.Name is { } name) { var scope = new NameScope(); scope.Register(name, target); NameScope.SetNameScope(dialog, scope); }
        TutorialOverlay? overlay = null;
        TutorialStep? step = null;
        string? previousWindow = null;
        try
        {
            TutorialOverlay.ForceMonitorDimForTests = true;
            ScreenList.QueryOverride = _ => new[] { MakeScreen(new PixelRect(0, 0, 1920, 1080), scale) };
            TutorialHead.Service.Start(TutorialType.DeeperEditorInteractiveHTPart2);
            while (TutorialHead.Service.CurrentStep!.Id != "iht_play") TutorialHead.Service.Next();
            step = TutorialHead.Service.CurrentStep;
            previousWindow = step.TargetWindowTypeName;
            step.TargetWindowTypeName = null;
            main.Show();
            if (hideMain) main.Hide();   // shell in the tray, editor opened without an owner
            dialog.Show();
            dialog.UpdateLayout();
            overlay = new TutorialOverlay(dialog, main);
            overlay.Show();
            Dispatcher.UIThread.RunJobs();
            check(main, dialog, overlay);
        }
        finally
        {
            overlay?.Close();
            TutorialHead.ResetForTests();
            dialog.Close();
            main.Close();
            if (step != null) step.TargetWindowTypeName = previousWindow;
            TutorialService.CompletionStore = previousStore;
            ScreenList.QueryOverride = previousQuery;
            TutorialOverlay.ForceMonitorDimForTests = false;
            Dispatcher.UIThread.RunJobs();
        }
        return Task.CompletedTask;
    });

    // The client area only: the dialog's frame (title bar) stays dimmed and blocked, as in WPF.
    private static PixelRect HostRect(Window dialog) =>
        TutorialOverlay.HostPixelRect(dialog.PointToScreen(default), dialog.ClientSize, dialog.DesktopScaling);

    private static void PumpUntil(Func<bool> done)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();   // bounded by time, not turns
        while (!done() && sw.Elapsed < TimeSpan.FromSeconds(10)) Dispatcher.UIThread.RunJobs();
        Assert.True(done(), "timed out");
    }

    private static global::Avalonia.Controls.Shapes.Path DimPath(Window satellite) =>
        Assert.IsType<global::Avalonia.Controls.Shapes.Path>(satellite.Content);

    private static global::Avalonia.Animation.DoubleTransition OpacityFade(Control c) =>
        Assert.Single(c.Transitions!.OfType<global::Avalonia.Animation.DoubleTransition>(), t => t.Property == Visual.OpacityProperty);

    [Fact]
    public Task DialogTourCoversMainMonitorFromOwnedNonActivatingSatellite() => WithDialogTour((main, dialog, overlay) =>
    {
        var satellite = overlay.MonitorDimWindow;
        Assert.NotNull(satellite);
        Assert.True(satellite!.IsVisible);
        Assert.Same(dialog, satellite.Owner);   // above the dialog, so its frame stays covered
        Assert.False(satellite.ShowActivated);
        Assert.False(satellite.Topmost);
        Assert.False(satellite.ShowInTaskbar);
        Assert.Equal(new PixelPoint(0, 0), satellite.Position);
        Assert.Equal(1280, satellite.Width, 3);     // 1920 px at 150 %
        Assert.Equal(720, satellite.Height, 3);
        AssertLeavesClear(overlay.MonitorDimRegion!, new PixelRect(0, 0, 1920, 1080), HostRect(dialog));
        Assert.True(dialog.IsVisible);
    });

    [Fact]
    public Task HiddenShellAnchorsTheSatelliteOnTheDialog() => WithDialogTour((main, dialog, overlay) =>
    {
        var satellite = overlay.MonitorDimWindow;
        Assert.NotNull(satellite);
        Assert.True(satellite!.IsVisible);
        Assert.Same(dialog, satellite.Owner);
        AssertLeavesClear(overlay.MonitorDimRegion!, new PixelRect(0, 0, 1920, 1080), HostRect(dialog));
        dialog.Position = new PixelPoint(900, 500);   // move handler re-runs UpdateMonitorDim, must not throw
        Dispatcher.UIThread.RunJobs();
        AssertLeavesClear(overlay.MonitorDimRegion!, new PixelRect(0, 0, 1920, 1080), HostRect(dialog));
        Assert.False(main.IsVisible);
    }, hideMain: true);

    [Fact]
    public Task MovingTheDialogMovesTheClearRect() => WithDialogTour((main, dialog, overlay) =>
    {
        dialog.Position = new PixelPoint(900, 500);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new PixelPoint(900, 500), HostRect(dialog).Position);
        AssertLeavesClear(overlay.MonitorDimRegion!, new PixelRect(0, 0, 1920, 1080), HostRect(dialog));
    });

    [Fact]
    public Task NonBlockingStepDropsTheSatellite() => WithDialogTour((main, dialog, overlay) =>
    {
        var satellite = overlay.MonitorDimWindow!;
        CoreTutorial.RaiseStepChanged(null, new CoreTutorial.Step { BlockBackgroundClicks = false });
        Assert.Null(overlay.MonitorDimWindow);
        Assert.False(satellite.IsVisible);
        CoreTutorial.RaiseStepChanged(null, new CoreTutorial.Step { BlockBackgroundClicks = true });
        Assert.NotNull(overlay.MonitorDimWindow);
    });

    [Theory]
    [InlineData("skip")]
    [InlineData("finish")]
    public Task NormalEndFadesTheSatelliteWithTheCard(string ending) => WithDialogTour((main, dialog, overlay) =>
    {
        var satellite = overlay.MonitorDimWindow!;
        var path = DimPath(satellite);
        Assert.Equal(TimeSpan.FromMilliseconds(300), OpacityFade(path).Duration);   // faded in with the card
        Assert.True(path.Opacity < 1);   // mid fade-in, heading for 1
        Assert.Equal(1.0, path.GetBaseValue(Visual.OpacityProperty));
        if (ending == "skip") TutorialHead.Service.Skip();
        else CoreTutorial.RaiseFinished(null, true);   // completed from this blocking step
        Dispatcher.UIThread.RunJobs();
        Assert.True(satellite.IsVisible);   // still fading out
        Assert.Equal(TimeSpan.FromMilliseconds(200), OpacityFade(path).Duration);
        Assert.Equal(0.0, path.GetBaseValue(Visual.OpacityProperty));
        PumpUntil(() => !satellite.IsVisible);
        Assert.Null(overlay.MonitorDimWindow);
    });

    [Theory]
    [InlineData("panic")]
    [InlineData("panic-surfaces")]
    [InlineData("host-close")]
    public Task EndingTourClosesTheSatelliteAtOnce(string ending) => WithDialogTour((main, dialog, overlay) =>
    {
        var satellite = overlay.MonitorDimWindow!;
        Assert.True(satellite.IsVisible);
        switch (ending)
        {
            case "panic": TutorialHead.OnPanic(); break;
            case "panic-surfaces": PanicSurfaces.StopAll("tutorial monitor dim test"); break;
            case "host-close": dialog.Close(); break;
        }
        // No dispatcher pump: the satellite is gone within the same tick.
        Assert.False(satellite.IsVisible);
        Assert.Null(overlay.MonitorDimWindow);
    });

    // The panel's rect: the card window carries a 20 DIP transparent ring for the BoxShadow glow.
    private static Rect CardDipRect(Window cardHost, double scale) =>
        new(cardHost.Position.X / scale + 20, cardHost.Position.Y / scale + 20, cardHost.Width - 40, cardHost.Height - 40);

    [Fact]
    public Task MonitorCardWindowLeavesTwentyPxRingForTheGlow() => WithDialogTour((_, dialog, overlay) =>
    {
        var card = overlay.MonitorCardWindow;
        Assert.NotNull(card);
        card!.UpdateLayout();
        var panel = Assert.IsAssignableFrom<Control>(card.Content);
        Assert.Equal(new Thickness(20), panel.Margin);
        Assert.Equal(new Point(20, 20), panel.Bounds.Position);
        Assert.InRange(Math.Abs(card.Width - (panel.Bounds.Width + 40)), 0, 1);
        Assert.InRange(Math.Abs(card.Height - (panel.Bounds.Height + 40)), 0, 1);
        // The ring sits outside the clamped panel: the panel's top-left stays inside the 20 DIP monitor clamp.
        var rect = CardDipRect(card, 1.5);
        Assert.InRange(rect.Left, 20, 1280 - rect.Width - 20);
        Assert.InRange(rect.Top, 20, 720 - rect.Height - 20);
    });

    [Fact]
    public Task SmallDialogClampsCardToMonitorAndFlipsWhenClampingOverlapsTarget() =>
        WithDialogTour((_, dialog, overlay) =>
        {
            CoreTutorial.RaiseStepChanged(null, new CoreTutorial.Step
            {
                Id = "spot_bottom", Title = "Bottom step", Description = "Card sits below a small dialog on the monitor.",
                TargetElementName = "DialogTarget", TextPosition = CoreTutorial.StepPosition.Bottom,
                Advance = CoreTutorial.AdvanceTrigger.Manual, BlockBackgroundClicks = true,
            });
            Dispatcher.UIThread.RunJobs();
            var card = overlay.MonitorCardWindow;
            Assert.NotNull(card);
            Assert.Same(dialog, card!.Owner);
            Assert.False(card.ShowActivated);
            Assert.False(card.Topmost);
            Assert.False(card.ShowInTaskbar);
            var targetRect = new Rect(730 + 150, 410 + 180, 160, 40);
            var rect = CardDipRect(card, 1.0);
            Assert.False(rect.Intersects(targetRect));
            Assert.True(rect.Top >= targetRect.Bottom + 19);
            Assert.True(rect.Bottom > 410 + 260);
            Assert.InRange(rect.Left, 20, 1920 - rect.Width - 20);
            Assert.InRange(rect.Top, 20, 1080 - rect.Height - 20);

            dialog.Position = new PixelPoint(730, 810);
            Dispatcher.UIThread.RunJobs();
            var lowTarget = new Rect(730 + 150, 810 + 180, 160, 40);
            var flipped = CardDipRect(card, 1.0);
            Assert.False(flipped.Intersects(lowTarget));
            Assert.True(flipped.Bottom <= lowTarget.Top - 19);
        }, scale: 1.0, dialogPos: new PixelPoint(730, 410), dialogSize: new Size(460, 260), makeTarget: () =>
        {
            var t = new Button { Name = "DialogTarget", Content = "Target", Width = 160, Height = 40 };
            Canvas.SetLeft(t, 150); Canvas.SetTop(t, 180);
            return t;
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task DialogCenterStepSitsAtBottomOfMonitorThirtyPxUp(bool blockBackground) => WithDialogTour((_, dialog, overlay) =>
    {
        CoreTutorial.RaiseStepChanged(null, new CoreTutorial.Step
        {
            Id = "center_step", Title = "Center step", Description = "Sits at the bottom of the monitor.",
            TextPosition = CoreTutorial.StepPosition.Center, BlockBackgroundClicks = blockBackground,
        });
        Dispatcher.UIThread.RunJobs();
        var card = overlay.MonitorCardWindow;
        Assert.NotNull(card);
        Assert.True(card!.IsVisible);
        // 1920x1080 at 1.5x = 1280x720 DIPs; WPF TutorialOverlay.xaml.cs:968-981 places dialog Center steps 30 px above bottom.
        var rect = CardDipRect(card, 1.5);
        Assert.InRange(Math.Abs((rect.Left + rect.Width / 2) - 640), 0, 2);
        Assert.InRange(Math.Abs(rect.Bottom - (720 - 30)), 0, 2);
    });

    [Theory]
    [InlineData("panic")]
    [InlineData("panic-surfaces")]
    [InlineData("host-close")]
    [InlineData("escape")]
    [InlineData("hide-show")]
    [InlineData("card-closed-outside")]
    public Task MonitorCardClosesCleanlyOnPanicHostCloseEscapeAndHide(string mode) => WithDialogTour((_, dialog, overlay) =>
    {
        var card = overlay.MonitorCardWindow;
        Assert.NotNull(card);
        Assert.True(card!.IsVisible);
        switch (mode)
        {
            case "panic": TutorialHead.OnPanic(); Assert.False(card.IsVisible); Assert.Null(overlay.MonitorCardWindow); return;
            case "panic-surfaces": PanicSurfaces.StopAll("tutorial monitor card test"); Assert.False(card.IsVisible); Assert.Null(overlay.MonitorCardWindow); return;
            case "host-close": dialog.Close(); Assert.False(card.IsVisible); Assert.Null(overlay.MonitorCardWindow); return;
            case "escape":
                card.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, "");
                Dispatcher.UIThread.RunJobs();
                Assert.False(CoreTutorial.IsActive);
                PumpUntil(() => !card.IsVisible);
                Assert.Null(overlay.MonitorCardWindow);
                return;
            case "card-closed-outside":
                card.Close();
                Dispatcher.UIThread.RunJobs();
                Assert.False(card.IsVisible);
                Assert.Null(overlay.MonitorCardWindow);
                Assert.False(CoreTutorial.IsActive);
                return;
            case "hide-show":
                overlay.Hide(); Assert.False(card.IsVisible); Assert.Null(overlay.MonitorCardWindow);
                overlay.Show(); Dispatcher.UIThread.RunJobs();
                Assert.NotNull(overlay.MonitorCardWindow); Assert.True(overlay.MonitorCardWindow!.IsVisible);
                return;
        }
    });
}
