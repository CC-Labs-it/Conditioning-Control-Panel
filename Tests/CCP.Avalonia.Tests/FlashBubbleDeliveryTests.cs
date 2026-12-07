using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF bubble picture delivery (FlashService.cs:787-859, FlashLayer.cs:435-446) and the
/// bubble flash's motion (bdbf614d15, a24b6bd0c0): the lead flies out of the bubble, then moves.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class FlashBubbleDeliveryTests
{
    private const string FaceUri = "avares://CCP.Avalonia/Resources/features/flash.png";

    [Fact]
    public void The_entrance_starts_as_the_face_circle_and_lands_on_the_target()
    {
        var start = FlashOverlay.DeliverySample(500, 300, 80, 100, 100, 400, 200, 0, MotionLevel.Full);
        Assert.Equal((460d, 260d, 80d, 80d, 0d), start);
        var end = FlashOverlay.DeliverySample(500, 300, 80, 100, 100, 400, 200, FlashOverlay.DeliverySeconds, MotionLevel.Full);
        Assert.Equal((100d, 100d, 400d, 200d, 1d), end);
        Assert.Equal((100d, 100d, 400d, 200d, 1d), FlashOverlay.DeliverySample(500, 300, 80, 100, 100, 400, 200, 0, MotionLevel.Off));
        // Centred on the bubble, kept on its screen.
        Assert.Equal(new PixelRect(300, 250, 400, 100), FlashOverlay.AtBubble(new PixelRect(0, 0, 400, 100), new PixelRect(0, 0, 1920, 1080), 500, 300));
        Assert.Equal(new PixelRect(1520, 0, 400, 100), FlashOverlay.AtBubble(new PixelRect(0, 0, 400, 100), new PixelRect(0, 0, 1920, 1080), 1900, 10));
    }

    [Fact]
    public void A_bubble_hands_over_its_centre_and_face_only_while_its_picture_shows() => AvaloniaTestDispatcher.Run(() =>
    {
        var flash = new FlashPayload { ImagePath = "face.png" };
        var b = new AmbientBubble { Screen = -1, X = 100, Y = 200, Size = 100, Spec = new EffectBubbleSpec { VariantId = "flash", Payload = flash } };
        BubbleOverlay.PrepareFlashDelivery(b);
        Assert.Null(flash.OriginPx);   // no face on screen yet: a plain burst
        using var face = new Bitmap(AssetLoader.Open(new System.Uri(FaceUri)));
        BubbleOverlay.TeaseFaces[b] = (new() { face }, 100, Environment.TickCount64, false);
        try
        {
            BubbleOverlay.PrepareFlashDelivery(b);
            Assert.Equal((150d, 250d), flash.OriginPx!.Value);
            Assert.Equal(60, flash.FaceDiameterPx, 6);   // WPF BubbleFace.Diameter: .60 of the sprite
        }
        finally { BubbleOverlay.TeaseFaces.Remove(b); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task The_lead_flies_out_of_the_bubble_then_drifts_and_panic_clears_it(bool panicInFlight) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var s = CoreSettings.Current;
        var saved = (s.FlashMotionStyle, s.MotionLevel, s.GentleVisuals, s.FlashGlowEnabled, s.FlashClickable);
        var seams = (FlashOverlay.OverlaysAvailable, FlashOverlay.Present, FlashOverlay.VoiceLead, FlashOverlay.After, FlashOverlay.Clock,
            PrizeOwnership.IsGranted, UiMotionPreference.OsProbe, UiMotionPreference.CacheStamp);
        var clock = new SteppedClock();
        var path = Path.Combine(Path.GetTempPath(), $"ccp-bubble-face-{Guid.NewGuid():N}.png");
        var host = new Window();
        try
        {
            using (var src = AssetLoader.Open(new System.Uri(FaceUri))) using (var dst = File.Create(path)) src.CopyTo(dst);
            FlashOverlay.CloseAll(final: false);
            (s.FlashMotionStyle, s.MotionLevel, s.GentleVisuals, s.FlashGlowEnabled, s.FlashClickable) =
                (FlashMotionStyle.Pendulum, MotionLevel.Full, false, false, false);
            PrizeOwnership.IsGranted = _ => true;
            UiMotionPreference.OsProbe = () => true;
            UiMotionPreference.CacheStamp = long.MinValue;
            FlashOverlay.OverlaysAvailable = () => true;
            FlashOverlay.Present = (_, _, _) => true;
            FlashOverlay.VoiceLead = () => Task.CompletedTask;
            FlashOverlay.After = (action, _) => action();
            FlashOverlay.Clock = clock;
            host.Show();
            var bounds = host.Screens.All[0].Bounds;
            double cx = bounds.X + bounds.Width / 2.0, cy = bounds.Y + bounds.Height / 2.0;

            // A panic while the bubble's picture still loads: nothing spawns afterwards.
            FlashOverlay.TriggerOwned(host, 1, 60_000, null, false, null, delivery: new FlashOverlay.Delivered(path, cx, cy, 80));
            PanicSurfaces.All.Single(x => x.Id == "flash").Stop(null);
            await Task.Delay(200);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(FlashOverlay.Active);

            FlashOverlay.TriggerOwned(host, 1, 60_000, null, false, null, delivery: new FlashOverlay.Delivered(path, cx, cy, 80));
            for (int i = 0; i < 300 && FlashOverlay.Active.Count == 0; i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
            var (w, target) = Assert.Single(FlashOverlay.Active);
            var k = w.DesktopScaling > 0 ? w.DesktopScaling : 1;
            Assert.NotNull(w.Delivery);
            Assert.Equal(FlashMotionStyle.DriftBounce, w.MotionStyle);   // a24b6bd0c0: never a tilted rope
            Assert.InRange(Math.Abs(cx - (target.X + target.Width / 2.0)), 0, 1);
            // First frame: the bubble's face circle.
            Assert.Equal(80, w.Width * k, 1);
            Assert.Equal(new PixelPoint((int)Math.Round(cx - 40), (int)Math.Round(cy - 40)), w.Position);

            var m = FlashOverlay.Drifting.Single(e => e.Window == w).Motion;
            var held = (m.X, m.Y);
            clock.Now += TimeSpan.TicksPerSecond / 10;
            FlashOverlay.DriftTick();
            Assert.Equal(held, (m.X, m.Y));   // bdbf614d15: the motion waits for the landing
            Assert.NotNull(w.Delivery);

            if (panicInFlight)
            {
                PanicSurfaces.All.Single(x => x.Id == "flash").Stop(null);
                Dispatcher.UIThread.RunJobs();
                Assert.False(w.IsVisible);
                Assert.Empty(FlashOverlay.Active);
                Assert.Empty(FlashOverlay.Drifting);
                Assert.False(FlashOverlay.DriftRunning);
                return;
            }

            clock.Now += TimeSpan.TicksPerSecond / 2;
            FlashOverlay.DriftTick();
            Assert.Null(w.Delivery);
            Assert.Equal(target.Position, w.Position);
            Assert.Equal(target.Width, w.Width * k, 1);
            clock.Now += TimeSpan.TicksPerSecond / 2;
            FlashOverlay.DriftTick();
            Assert.NotEqual(held, (m.X, m.Y));   // landed: it moves like the rest
        }
        finally
        {
            FlashOverlay.CloseAll(final: false);
            host.Close();
            (s.FlashMotionStyle, s.MotionLevel, s.GentleVisuals, s.FlashGlowEnabled, s.FlashClickable) = saved;
            (FlashOverlay.OverlaysAvailable, FlashOverlay.Present, FlashOverlay.VoiceLead, FlashOverlay.After, FlashOverlay.Clock,
                PrizeOwnership.IsGranted, UiMotionPreference.OsProbe, UiMotionPreference.CacheStamp) = seams;
            File.Delete(path);
        }
    });

    private sealed class SteppedClock : TimeProvider
    {
        public long Now = 1_000_000;
        public override long GetTimestamp() => Now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }
}
