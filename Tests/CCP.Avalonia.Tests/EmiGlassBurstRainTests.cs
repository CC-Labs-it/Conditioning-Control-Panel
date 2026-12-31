using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.EmiDesk;
using ConditioningControlPanel.Services.Safety;
using Xunit;

namespace CCP.Avalonia.Tests;

public class EmiGlassBurstRainTests
{
    private const string TinyGif = "R0lGODlhBAAEAIEAAP8AAAAAAAAAAAAAACH/C05FVFNDQVBFMi4wAwEAAAAh+QQAAwAAACwAAAAABAAEAAAICQABCBxIsCCAgAAh+QQBAwABACwAAAAABAAEAIEA/wAAAAAAAAAAAAAICQABCBxIsCCAgAAh+QQBAwABACwAAAAABAAEAIEAAP8AAAAAAAAAAAAICQABCBxIsCCAgAA7";

    private static Point GlassCenter(EmiDeskWindow desk) =>
        desk.FindControl<Control>("BodyRoot")!.TranslatePoint(desk.GlassRect.Center, desk)!.Value;

    private static async Task WithDesk(string prefix, Func<string, EmiDeskWindow, Task> body)
    {
        var root = Directory.CreateTempSubdirectory(prefix).FullName;
        try
        {
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                AmbientBeatLoopsTests.Setup();
                var saved = (CoreSettings.ServiceProvider, CorePaths.EffectiveAssetsProvider,
                    EmiDeskWindow.GlassPick, EmiDeskWindow.GlassRollWrong, EmiState.Current.BedtimeUntil);
                var settings = new SettingsService();
                CoreSettings.ServiceProvider = () => settings;
                CorePaths.EffectiveAssetsProvider = () => root;
                EmiDeskWindow.GlassRollWrong = () => false;
                var desk = new EmiDeskWindow();
                try
                {
                    PanicAftermath.EndQuiet(); EmiLineEngine.Instance.ResetForTests();
                    EmiState.Current.BedtimeUntil = DateTime.MinValue; CoreSettings.Current.EmiDeskGlass = true;
                    desk.Show(); Dispatcher.UIThread.RunJobs();
                    await body(root, desk);
                }
                finally
                {
                    PanicAftermath.EndQuiet(); desk.ShutDown(); EmiLineEngine.Instance.ResetForTests();
                    (CoreSettings.ServiceProvider, CorePaths.EffectiveAssetsProvider,
                        EmiDeskWindow.GlassPick, EmiDeskWindow.GlassRollWrong, EmiState.Current.BedtimeUntil) = saved;
                }
            });
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public Task BurstChannelFeasibilityPainterTapAndPanic() => WithDesk("emi-glass-burst-", async (root, desk) =>
    {
        var savedFlash = (FlashOverlay.Present, FlashOverlay.OverlaysAvailable, FlashOverlay.After,
            FlashOverlay.VoiceLead, ScreenList.QueryOverride);
        var scheduled = new List<Action>();
        FlashOverlay.Present = (_, _, _) => true; FlashOverlay.OverlaysAvailable = () => true;
        FlashOverlay.After = (action, _) => scheduled.Add(action); FlashOverlay.VoiceLead = () => Task.CompletedTask;
        ScreenList.QueryOverride = _ => desk.Screens.All.ToArray();
        string[]? seenPool = null;
        EmiDeskWindow.GlassPick = p => { seenPool = p.ToArray(); return p.Contains("burst") ? "burst" : "offair"; };
        try
        {
            FlashOverlay.CloseAll(final: false); CoreSettings.Current.FlashAudioEnabled = false;
            CoreSettings.Current.MotionLevel = MotionLevel.Reduced;
            Assert.False(EmiOffers.EffectFeasible("burst"));
            var flip = DateTime.UtcNow.AddSeconds(61);
            desk.PollGlass(flip); Assert.DoesNotContain("burst", seenPool!); desk.StopChainForPanic();

            var imagesDir = Directory.CreateDirectory(System.IO.Path.Combine(root, "images"));
            File.WriteAllBytes(System.IO.Path.Combine(imagesDir.FullName, "one.gif"), Convert.FromBase64String(TinyGif));
            File.WriteAllBytes(System.IO.Path.Combine(imagesDir.FullName, "two.gif"), Convert.FromBase64String(TinyGif));
            Assert.True(EmiOffers.EffectFeasible("burst"));

            flip = DateTime.UtcNow.AddSeconds(61);
            desk.PollGlass(flip); Assert.Contains("burst", seenPool!); Assert.Equal("burst", desk.GlassChannel);
            desk.AdvanceGlass(flip.AddMilliseconds(220));
            var canvas = Assert.IsType<Canvas>(Assert.Single(desk.GlassHost.Children));
            var tiles = canvas.Children.OfType<Image>().ToArray();
            Assert.Equal(2, tiles.Length); Assert.All(tiles, t => Assert.IsType<RotateTransform>(t.RenderTransform));
            var opacity = tiles.Select(t => t.Opacity).ToArray();
            desk.AdvanceGlass(flip.AddMilliseconds(520)); Assert.NotEqual(opacity, tiles.Select(t => t.Opacity).ToArray());
            CoreSettings.Current.MotionLevel = MotionLevel.Off;
            opacity = tiles.Select(t => t.Opacity).ToArray();
            desk.AdvanceGlass(flip.AddMilliseconds(820)); Assert.NotEqual(opacity, tiles.Select(t => t.Opacity).ToArray());

            var point = GlassCenter(desk);
            desk.MouseDown(point, MouseButton.Left); Assert.True(desk.GlassIsLive);
            desk.MouseUp(point, MouseButton.Left); Assert.False(desk.GlassIsLive);
            for (int i = 0; i < 200 && scheduled.Count == 0; i++) await Task.Delay(20);
            Assert.NotEmpty(scheduled); scheduled[0](); Assert.NotEmpty(FlashOverlay.Active);
            FlashOverlay.CloseAll(final: false); Assert.Empty(FlashOverlay.Active);

            scheduled.Clear();
            flip = DateTime.UtcNow.AddSeconds(61);
            desk.PollGlass(flip); desk.AdvanceGlass(flip.AddMilliseconds(220));
            desk.StopChainForPanic(); Assert.False(desk.GlassIsLive); Assert.Empty(desk.GlassHost.Children);

            flip = DateTime.UtcNow.AddSeconds(61);
            desk.PollGlass(flip); desk.AdvanceGlass(flip.AddMilliseconds(220));
            PanicAftermath.ArmQuiet();
            desk.MouseDown(point, MouseButton.Left); desk.MouseUp(point, MouseButton.Left);
            await Task.Delay(60); Dispatcher.UIThread.RunJobs();
            Assert.False(desk.GlassIsLive); Assert.Empty(scheduled); Assert.Empty(FlashOverlay.Active);
        }
        finally
        {
            FlashOverlay.CloseAll(final: false);
            (FlashOverlay.Present, FlashOverlay.OverlaysAvailable, FlashOverlay.After,
                FlashOverlay.VoiceLead, ScreenList.QueryOverride) = savedFlash;
        }
    });

    [Fact]
    public Task RainGlassTapRespectsPanicAndCleansUp() => WithDesk("emi-glass-rain-tap-", async (root, desk) =>
    {
        try
        {
            ChaosGifCascadeOverlay.CloseActive();
            ChaosGifCascadeOverlay.SkipPlatformChecksForTests = true; ChaosGifCascadeOverlay.ManualFramesForTests = true;
            var imagesDir = Directory.CreateDirectory(System.IO.Path.Combine(root, "images"));
            File.WriteAllBytes(System.IO.Path.Combine(imagesDir.FullName, "a.gif"), Convert.FromBase64String(TinyGif));

            Assert.True(desk.TryShowRainChannel()); Assert.NotEmpty(desk.GlassHost.Children);
            desk.StopChainForPanic(); Assert.Empty(desk.GlassHost.Children);

            Assert.True(desk.TryShowRainChannel());
            var prevPick = EmiGifRain.LastPick; var point = GlassCenter(desk);
            PanicAftermath.ArmQuiet();
            desk.MouseDown(point, MouseButton.Left); desk.MouseUp(point, MouseButton.Left);
            Assert.Empty(desk.GlassHost.Children); Assert.Same(prevPick, EmiGifRain.LastPick); Assert.Null(ChaosGifCascadeOverlay.Active);

            PanicAftermath.EndQuiet();
            Assert.True(desk.TryShowRainChannel());
            desk.MouseDown(point, MouseButton.Left); desk.MouseUp(point, MouseButton.Left);
            Assert.Empty(desk.GlassHost.Children); Assert.NotNull(EmiGifRain.LastPick);
            await EmiGifRain.LastPick!; Dispatcher.UIThread.RunJobs();
            Assert.NotNull(ChaosGifCascadeOverlay.Active);
            desk.StopChainForPanic(); Assert.Null(ChaosGifCascadeOverlay.Active);
        }
        finally
        {
            EmiGifRain.Stop();
            var decodes = ChaosGifCascadeOverlay.Active?.PendingDecodes;
            ChaosGifCascadeOverlay.CloseActive();
            foreach (var t in new[] { decodes, ChaosGifCascadeOverlay.LastDecode })
                if (t != null) try { await t.WaitAsync(TimeSpan.FromSeconds(10)); } catch { }
            Dispatcher.UIThread.RunJobs();
            ChaosGifCascadeOverlay.SkipPlatformChecksForTests = false; ChaosGifCascadeOverlay.ManualFramesForTests = false;
        }
    });

    [Fact]
    public Task BurstWithoutDeskWindowFiresNothing() => WithDesk("emi-burst-nohost-", (root, desk) =>
    {
        var oldFire = EmiOffers.FireMoment;
        var moments = new List<string>();
        EmiOffers.FireMoment = (m, _) => moments.Add(m);
        try
        {
            Assert.Null(EmiDeskService.Instance.Window);
            EmiOffers.FireBurst(fromAsk: false, host: null);
            Assert.Empty(moments);
        }
        finally { EmiOffers.FireMoment = oldFire; }
        return Task.CompletedTask;
    });
}
