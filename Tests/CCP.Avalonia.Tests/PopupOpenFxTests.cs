using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Media.Transformation;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Lane j9: WPF's popup open animations (PopupAnimation Fade / Slide, 150 ms linear) on the head.</summary>
public sealed class PopupOpenFxTests
{
    private static void Setup()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    private static Task Run(Action body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var keep = PopupOpenFx.Allowed;
        try { body(); }
        finally { PopupOpenFx.Allowed = keep; }
        return Task.CompletedTask;
    });

    [Fact]
    public Task FadeRunsOpacityOver150MsLinear() => Run(() =>
    {
        PopupOpenFx.Allowed = () => true;
        var child = new Border { Width = 100, Height = 40 };
        var popup = new Popup { Child = child };
        PopupOpenFx.Play(popup, child, PopupOpenFx.Motion.Fade);
        var t = Assert.Single(child.Transitions!.OfType<DoubleTransition>());
        Assert.Equal(Visual.OpacityProperty, t.Property);
        Assert.Equal(TimeSpan.FromMilliseconds(150), t.Duration);
        Assert.IsType<global::Avalonia.Animation.Easings.LinearEasing>(t.Easing);
    });

    [Fact]
    public Task SlideRunsTheContentDownFromItsOwnHeight() => Run(() =>
    {
        PopupOpenFx.Allowed = () => true;
        var child = new Border { Width = 100, Height = 40 };
        var popup = new Popup { Child = child };
        PopupOpenFx.Play(popup, child, PopupOpenFx.Motion.Slide);
        var t = Assert.Single(child.Transitions!.OfType<TransformOperationsTransition>());
        Assert.Equal(Visual.RenderTransformProperty, t.Property);
        Assert.Equal(TimeSpan.FromMilliseconds(150), t.Duration);
        Assert.Equal(TransformOperations.Parse("none").ToString(), child.RenderTransform?.ToString());
    });

    [Theory]
    [InlineData(PopupOpenFx.Motion.Fade)]
    [InlineData(PopupOpenFx.Motion.Slide)]
    public Task MotionOffOpensAtRest(PopupOpenFx.Motion motion) => Run(() =>
    {
        PopupOpenFx.Allowed = () => false;
        var child = new Border { Width = 100, Height = 40, Opacity = 0.3 };
        var popup = new Popup { Child = child };
        PopupOpenFx.Play(popup, child, motion);
        Assert.Null(child.Transitions);
        Assert.Equal(1, child.Opacity);
    });

    // ---- the close half: WPF's transparent Fade popup fades OUT over the same 150 ms (Popup.HideWindow) ----------

    /// <summary>A shown window with a FadePopup (Fade) on a button, opened; the body runs on the UI thread.</summary>
    private static Task RunOpen(bool motion, Func<Window, FadePopup, Border, Func<int>, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var keep = PopupOpenFx.Allowed;
        PopupOpenFx.Allowed = () => motion;
        var anchor = new Button { Width = 40, Height = 20 };
        var host = new Panel { Children = { anchor } };
        var window = new Window { Width = 400, Height = 300, Content = host };
        var child = new Border { Width = 120, Height = 60 };
        var popup = new FadePopup { PlacementTarget = anchor, Child = child };
        PopupOpenFx.SetAnimation(popup, PopupOpenFx.Motion.Fade);
        host.Children.Add(popup);
        int closed = 0;
        popup.Closed += (_, _) => closed++;
        try
        {
            window.Show();
            popup.IsOpen = true;
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.True(popup.IsOpen);
            await body(window, popup, child, () => closed);
        }
        finally
        {
            PopupOpenFx.Allowed = keep;
            window.Close();
        }
    });

    [Fact]
    public Task TheCloseFadesOutOver150MsThenTheWindowGoes() => RunOpen(motion: true, async (_, popup, child, closed) =>
    {
        popup.IsOpen = false;
        Assert.True(popup.IsOpen);                  // held for the fade
        Assert.True(popup.IsClosing);
        Assert.False(FadePopup.IsUp(popup));        // reads as closed, as WPF's IsOpen does
        Assert.False(child.IsHitTestVisible);       // WPF HideWindow: SetHitTestable(false)
        var fade = Assert.Single(child.Transitions!.OfType<DoubleTransition>());
        Assert.Equal(Visual.OpacityProperty, fade.Property);
        Assert.Equal(TimeSpan.FromMilliseconds(150), fade.Duration);
        Assert.IsType<global::Avalonia.Animation.Easings.LinearEasing>(fade.Easing);
        Assert.Equal(0, closed());

        await Task.Delay(400);
        Assert.False(popup.IsOpen);
        Assert.False(popup.IsClosing);
        Assert.Equal(1, closed());
        Assert.Null(child.Transitions);             // rested for the next open
        Assert.Equal(1, child.Opacity);
        Assert.True(child.IsHitTestVisible);
    });

    [Fact]
    public Task AnOpenDuringTheFadeOutTakesItBackUp() => RunOpen(motion: true, async (_, popup, child, closed) =>
    {
        popup.IsOpen = false;
        Assert.True(popup.IsClosing);
        popup.IsOpen = true;
        Assert.False(popup.IsClosing);
        Assert.True(FadePopup.IsUp(popup));
        Assert.True(child.IsHitTestVisible);
        var fade = Assert.Single(child.Transitions!.OfType<DoubleTransition>());
        Assert.Equal(TimeSpan.FromMilliseconds(150), fade.Duration);

        await Task.Delay(400);
        Assert.True(popup.IsOpen);
        Assert.Equal(0, closed());
        Assert.Equal(1, child.Opacity);
    });

    [Fact]
    public Task MotionOffClosesAtOnce() => RunOpen(motion: false, (_, popup, child, closed) =>
    {
        popup.IsOpen = false;
        Assert.False(popup.IsOpen);
        Assert.False(popup.IsClosing);
        Assert.Equal(1, closed());
        Assert.Equal(1, child.Opacity);
        return Task.CompletedTask;
    });

    [Fact]
    public Task APanicClosesAFadingPopupNow() => RunOpen(motion: true, (_, popup, child, closed) =>
    {
        popup.IsOpen = false;
        Assert.True(popup.IsClosing);
        FadePopup.SettleAll();
        Assert.False(popup.IsOpen);
        Assert.False(popup.IsClosing);
        Assert.Equal(1, closed());
        Assert.Null(child.Transitions);
        Assert.Equal(1, child.Opacity);
        Assert.True(child.IsHitTestVisible);
        Assert.Contains(global::ConditioningControlPanel.Avalonia.Views.Windows.PanicSurfaces.All, s => s.Id == "popup-fades");
        return Task.CompletedTask;
    });

    [Fact]
    public Task TheWindowGoingAwayEndsTheFadeWithNothingLeftHalfFaded() => RunOpen(motion: true, (window, popup, child, _) =>
    {
        popup.IsOpen = false;
        Assert.True(popup.IsClosing);
        window.Close();
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.False(popup.IsOpen);
        Assert.False(popup.IsClosing);
        Assert.Equal(1, child.Opacity);
        Assert.True(child.IsHitTestVisible);
        return Task.CompletedTask;
    });

    [Fact]
    public Task ALightDismissCloseFadesOutAndFinishes() => RunOpen(motion: true, async (_, popup, child, closed) =>
    {
        // Light dismiss and an owner-window deactivate close through IsOpen (SetCurrentValue), so they take the same
        // 150 ms fade and always finish it.
        popup.IsLightDismissEnabled = true;
        popup.SetCurrentValue(Popup.IsOpenProperty, false);
        Assert.True(popup.IsClosing);
        await Task.Delay(400);
        Assert.False(popup.IsOpen);
        Assert.Equal(1, closed());
        Assert.Equal(1, child.Opacity);
    });
}
