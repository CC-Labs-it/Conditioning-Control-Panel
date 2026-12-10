using Avalonia.Controls;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Chaster;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF ChasterTabView.Scrap.cs:155-182: the settle and the swing are BeginAnimation on the same
/// RotateTransform, so a board that moves while the scrap still settles replaces the settle. Here each
/// is a tween; two left running would write the angle in turn and the scrap would jitter.</summary>
public sealed class ChasterScrapTweenTests
{
    [Fact]
    public void A_swing_during_the_settle_replaces_the_settle() => AvaloniaTestDispatcher.Run(() =>
    {
        var old = CoreSettings.Current.MotionLevel;
        CoreSettings.Current.MotionLevel = MotionLevel.Full;
        var tab = new ChasterTabView();
        var window = new Window { Content = tab };
        try
        {
            window.Show();
            tab.ScrapSettle();
            var settle = tab.ScrapTiltTween;
            Assert.NotNull(settle);
            Assert.True(settle!.IsEnabled);
            tab.ScrapSwing(2.5 + 2.2, 340);
            var swing = tab.ScrapTiltTween;
            Assert.NotSame(settle, swing);
            Assert.False(settle.IsEnabled);
            Assert.True(swing!.IsEnabled);
            // a new visit settles again and takes the angle back from the swing
            tab.ScrapSettle();
            Assert.False(swing.IsEnabled);
            // Evidence still for the lane report (only when asked for): the scrap at rest on its pin.
            if (System.Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } dir)
            {
                CoreSettings.Current.MotionLevel = MotionLevel.Off;
                window.Width = 1100; window.Height = 900;
                tab.AddedRow.IsVisible = true;
                tab.PaintScrap(new LadderBoard("2026-12", new[] { new LadderRow(1, "Alpha", true, 9000, false), new LadderRow(2, "Locked 1A", false, 5000, false) },
                    new LadderRow(23, "Me", true, 100, true), false));
                tab.ScrapSettle();
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                System.IO.Directory.CreateDirectory(dir);
                using var frame = global::Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(window);
                frame?.Save(System.IO.Path.Combine(dir, "z19-chaster-scrap-rest.png"));
            }
        }
        finally { window.Close(); CoreSettings.Current.MotionLevel = old; }
    });
}
