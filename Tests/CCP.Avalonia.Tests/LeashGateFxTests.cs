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
            Assert.Equal(sparks, gate.GetLogicalDescendants().OfType<Ellipse>().Count());
            var pip = gate.GetLogicalDescendants().OfType<Border>().Single(b => (string?)b.Tag == "leash-pip-done");
            if (motion != MotionLevel.Off) Assert.Equal(motion == MotionLevel.Full ? 1.4 : 1.2, Assert.IsType<ScaleTransform>(pip.RenderTransform).ScaleX, 2);
            gate.Dismiss();
            Assert.Equal(1, gate.Opacity);
            if (pip.RenderTransform is ScaleTransform pipScale) Assert.Equal(1, pipScale.ScaleX);
            Assert.Empty(gate.GetLogicalDescendants().OfType<Ellipse>());
        }
        finally
        {
            gate.Dismiss(); host.Close(); BeatLoop.Time = oldClock;
            (settings.MotionLevel, settings.PerformanceMode, settings.AutoPerformanceMode, settings.GentleVisuals) = old;
        }
    });

    [Fact]
    public void StampCuePlaysOnFreshPresentationOnly() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current == null) AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
            .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var old = (CoreAudio.PlayOneShotProvider, CoreModArt.AudioOverridePathProvider, CoreAudio.IsOutputSuppressedProvider, LeashSound.Rules, CoreSettings.Current.MasterVolume);
        var file = System.IO.Path.GetTempFileName();
        var played = new System.Collections.Generic.List<string>();
        var gate = new LeashGateCard();
        try
        {
            CoreSettings.Current.MasterVolume = 50;
            CoreAudio.PlayOneShotProvider = (_, _, tag, _, _) => played.Add(tag);
            CoreModArt.AudioOverridePathProvider = _ => file;
            CoreAudio.IsOutputSuppressedProvider = () => false;
            LeashSound.Rules = new LeashSfxRules();
            var now = DateTimeOffset.UtcNow;
            var p = new Punishment("p", PunishKind.Lines, 3, null, new LeashPerson("h", "Vex", null), now, now.AddHours(1));
            gate.Present(p, 0);
            LeashSound.Rules = new LeashSfxRules();
            gate.Present(p, 0);
            Assert.Equal(new[] { "leash-stamp" }, played);
            gate.Dismiss(); gate.Present(p, 0);
            Assert.Equal(new[] { "leash-stamp", "leash-stamp" }, played);
        }
        finally
        {
            gate.Dismiss(); System.IO.File.Delete(file);
            (CoreAudio.PlayOneShotProvider, CoreModArt.AudioOverridePathProvider, CoreAudio.IsOutputSuppressedProvider, LeashSound.Rules, CoreSettings.Current.MasterVolume) = old;
        }
    });

}
