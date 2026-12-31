using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Controls.Shapes;
using ConditioningControlPanel;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using Avalonia.Media;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Controls.Leash;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services.Leash;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class LeashGateFxTests
{
    [Fact]
    public Task HolderPhotoReplacesInitials() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current == null) AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
            .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var old = KnockCard.FetchPicture;
        int calls = 0;
        KnockCard.FetchPicture = _ => { calls++; return Task.FromResult(Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==")); };
        var gate = new LeashGateCard();
        try
        {
            var now = DateTimeOffset.UtcNow;
            gate.Present(new Punishment("p", PunishKind.Lines, 3, null,
                new LeashPerson("holder", "Vex", "https://example.com/" + Guid.NewGuid() + ".png"), now, now.AddHours(1)), 0);
            var disc = gate.GetLogicalDescendants().OfType<Border>().Single(b => b.CornerRadius.TopLeft == 13);
            await FriendsDrawerTests.Until(() => calls > 0);
            Assert.IsType<ImageBrush>(disc.Background);
            Assert.Null(disc.Child);
        }
        finally { gate.Dismiss(); KnockCard.FetchPicture = old; }
    });
    private sealed class Clock : TimeProvider
    {
        public long Ms;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Ms;
    }

    [Theory]
    [InlineData(MotionLevel.Full, 1.06, 8)]
    [InlineData(MotionLevel.Reduced, 1.03, 4)]
    [InlineData(MotionLevel.Off, 1.0, 0)]
    public void EntranceStampAndPipsRespectMotionAndDismiss(MotionLevel motion, double scale, int sparks) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current == null) AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
            .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var settings = CoreSettings.Current;
        var old = (settings.MotionLevel, settings.PerformanceMode, settings.AutoPerformanceMode, settings.GentleVisuals);
        var oldClock = BeatLoop.Time;
        var clock = new Clock();
        var gate = new LeashGateCard();
        var host = new Window { Width = 600, Height = 700, Content = gate };
        try
        {
            BeatLoop.Time = clock;
            settings.MotionLevel = motion; settings.PerformanceMode = false; settings.AutoPerformanceMode = false; settings.GentleVisuals = false;
            host.Show();
            var now = DateTimeOffset.UtcNow;
            var p = new Punishment("p", PunishKind.Lines, 3, null, new LeashPerson("h", "Vex", null), now, now.AddHours(1));
            gate.Present(p, 0);
            host.UpdateLayout();
            var card = gate.Children.OfType<Border>().Single();
            var cardScale = Assert.IsType<ScaleTransform>(card.RenderTransform);
            Assert.Equal(scale, cardScale.ScaleX, 2);
            Assert.Equal(motion == MotionLevel.Off ? 1 : 0, gate.Opacity);
            var stamp = gate.GetLogicalDescendants().OfType<Border>().Single(b => (string?)b.Tag == "leash-gate-stamp");
            if (motion != MotionLevel.Off)
            {
                var group = Assert.IsType<TransformGroup>(stamp.RenderTransform);
                clock.Ms = 180; BeatLoop.StepAll();
                Assert.Equal(motion == MotionLevel.Full ? 2.4 : 1.7, ((ScaleTransform)group.Children[0]).ScaleX, 2);
                Assert.Equal(motion == MotionLevel.Full ? -14 : -7, ((RotateTransform)group.Children[1]).Angle, 2);
                clock.Ms = 600; BeatLoop.StepAll();
                Assert.Equal(1, gate.Opacity);
                Assert.Equal(10, ((RotateTransform)group.Children[1]).Angle, 2);
            }
            gate.SetProgress(1, 3, true);
            var sparkDots = gate.GetLogicalDescendants().OfType<Border>().Where(b => (string?)b.Tag == "leash-gate-spark").ToList();
            Assert.Equal(sparks, sparkDots.Count);
            Assert.All(sparkDots, d => Assert.Equal(6, d.BoxShadow[0].Blur));   // WPF LeashFx.cs:169 Glow(colour, 6, 0.9)
            var pip = gate.GetLogicalDescendants().OfType<Border>().Single(b => (string?)b.Tag == "leash-pip-done");
            if (motion != MotionLevel.Off) Assert.Equal(motion == MotionLevel.Full ? 1.4 : 1.2, Assert.IsType<ScaleTransform>(pip.RenderTransform).ScaleX, 2);
            gate.Dismiss();
            Assert.Equal(1, gate.Opacity);
            if (pip.RenderTransform is ScaleTransform pipScale) Assert.Equal(1, pipScale.ScaleX);
            Assert.DoesNotContain(gate.GetLogicalDescendants().OfType<Border>(), b => (string?)b.Tag == "leash-gate-spark");
        }
        finally
        {
            gate.Dismiss(); host.Close(); BeatLoop.Time = oldClock;
            (settings.MotionLevel, settings.PerformanceMode, settings.AutoPerformanceMode, settings.GentleVisuals) = old;
        }
    });

    /// <summary>WPF LeashGateCard + LeashLook (audit e3 E3-1): the stamp is LeashLook.Stamp (mono 11 bold, 0.88, padding 6,2),
    /// the actions are LeashLook.Chunky (gradient, 33FFFFFF rim, radius 11, a 15 px drawn icon), the exits carry 14 px
    /// drawn icons, a done pip holds the drawn lock, and the bar fill glows (Glow(Pink, 10, 0.6)).</summary>
    [Fact]
    public void TheGateWearsWpfsLeashLook() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current == null) AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
            .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var settings = CoreSettings.Current;
        var oldMotion = settings.MotionLevel;
        settings.MotionLevel = MotionLevel.Off;   // the still shows the card at rest, not mid-entrance
        var gate = new LeashGateCard();
        var host = new Window { Width = 600, Height = 760, Content = gate };
        var evidence = Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR");
        void Still(string name)
        {
            if (string.IsNullOrEmpty(evidence)) return;
            System.IO.Directory.CreateDirectory(evidence);
            host.UpdateLayout();
            using var frame = host.CaptureRenderedFrame();
            frame?.Save(System.IO.Path.Combine(evidence, name));
        }
        try
        {
            host.Show();
            var now = DateTimeOffset.UtcNow;
            gate.Present(new Punishment("p", PunishKind.Lines, 3, null, new LeashPerson("h", "Vex", null), now, now.AddHours(1)), 1);
            gate.SetProgress(1, 3, false);
            host.UpdateLayout();
            Control Tagged(string tag) => gate.GetLogicalDescendants().OfType<Control>().First(c => (string?)c.Tag == tag);

            var stamp = Assert.IsType<Border>(Tagged("leash-gate-stamp"));
            Assert.Equal(0.88, stamp.Opacity, 3);
            Assert.Equal(new Thickness(6, 2, 6, 2), stamp.Padding);
            Assert.False(stamp.IsHitTestVisible);
            var word = Assert.IsType<TextBlock>(stamp.Child);
            Assert.Equal((11d, FontWeight.Bold), (word.FontSize, word.FontWeight));
            Assert.Contains("Consolas", word.FontFamily.ToString());

            var go = Assert.IsType<Button>(Tagged("leash-gate-go"));
            Assert.Equal((new CornerRadius(11), new Thickness(8, 7, 8, 7)), (go.CornerRadius, go.Padding));
            Assert.IsAssignableFrom<ILinearGradientBrush>(go.Background);
            Assert.Contains(go.GetLogicalDescendants().OfType<Control>(), c => (string?)c.Tag == "leash-icon:lock" && c.Width == 15);
            var pardon = Assert.IsType<Button>(Tagged("leash-gate-pardon"));
            Assert.IsAssignableFrom<ILinearGradientBrush>(pardon.Background);
            Assert.Contains(pardon.GetLogicalDescendants().OfType<Control>(), c => (string?)c.Tag == "leash-icon:star");
            Assert.Contains(Tagged("leash-gate-panic").GetLogicalDescendants().OfType<Control>(), c => (string?)c.Tag == "leash-icon:panic" && c.Width == 14);
            Assert.Contains(Tagged("leash-gate-cut").GetLogicalDescendants().OfType<Control>(), c => (string?)c.Tag == "leash-icon:scissors" && c.Width == 14);
            var pip = Assert.IsType<Border>(Tagged("leash-pip-done"));
            var box = Assert.IsType<Viewbox>(pip.Child);
            Assert.Equal(new Thickness(5), box.Margin);
            Assert.Equal("leash-icon:lock", (string?)((Control)box.Child!).Tag);
            Still("z18-leash-gate-lines.png");

            gate.Present(new Punishment("q", PunishKind.Pink, 5, null, new LeashPerson("h", "Vex", null), now, now.AddHours(1)), 0);
            gate.SetProgress(2, 5, false);
            host.UpdateLayout();
            var fill = Assert.IsType<Border>(Tagged("leash-gate-bar-fill"));
            Assert.Equal(10, fill.BoxShadow[0].Blur);
            Assert.Equal(Color.FromArgb(0x99, 0xFF, 0x5F, 0xB4), fill.BoxShadow[0].Color);
            Assert.Equal(336 * 0.4, fill.Width, 3);
            Still("z18-leash-gate-bar.png");
        }
        finally { gate.Dismiss(); host.Close(); settings.MotionLevel = oldMotion; }
    });
}
