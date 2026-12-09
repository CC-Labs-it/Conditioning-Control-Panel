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
}
