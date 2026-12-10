using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services.Super;
using ConditioningControlPanel.SuperCore;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Super Steam on this head: the fog rides the pink filter's tint windows.</summary>
public class SteamOverlayTests
{
    private static global::Avalonia.Platform.Screen Screen()
    {
        var s = (global::Avalonia.Platform.Screen)Activator.CreateInstance(typeof(global::Avalonia.Platform.PlatformScreen),
            new object[] { new global::Avalonia.Platform.PlatformHandle(new IntPtr(1), "headless-test") })!;
        typeof(global::Avalonia.Platform.Screen).GetProperty("Scaling")!.SetValue(s, 1.0);
        typeof(global::Avalonia.Platform.Screen).GetProperty("Bounds")!.SetValue(s, new PixelRect(0, 0, 800, 600));
        typeof(global::Avalonia.Platform.Screen).GetProperty("WorkingArea")!.SetValue(s, new PixelRect(0, 0, 800, 600));
        typeof(global::Avalonia.Platform.Screen).GetProperty("IsPrimary")!.SetValue(s, true);
        return s;
    }

    [Fact]
    public Task TheStageSwitchSwapsTheTintForTheFogAndBack() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var provider = CoreSettings.ServiceProvider;
        var settings = new ConditioningControlPanel.Services.SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var s = settings.Current;
        var (skip, query, hold) = (PinkFilterOverlay.SkipPlatformChecksForTests, ScreenList.QueryOverride, PinkFilterOverlay.PulseHold);
        var host = new Window();
        try
        {
            SteamOverlay.Seed();
            PinkFilterOverlay.Stop();
            PinkFilterOverlay.SkipPlatformChecksForTests = true;
            PinkFilterOverlay.PulseHold = true;
            ScreenList.QueryOverride = _ => new[] { Screen() };
            s.PinkFilterEnabled = true;
            s.GentleVisuals = false;
            host.Show();
            PinkFilterOverlay.Refresh(host);
            var tint = Assert.Single(PinkFilterOverlay.Shown);
            // No Super access in a test profile: the tint stays the flat wash.
            Assert.IsType<Border>(tint.Content);
            Assert.False(SteamOverlay.On);

            // The fog draws over the flat tint (two layers in WPF); the tint steps aside only behind its veil.
            SuperStageHost.SteamSurface(true);
            Assert.True(SteamOverlay.On);
            var fog = Assert.IsType<SteamCanvas>(tint.Steam);
            Assert.Contains(tint.Flat, ((Panel)tint.Content!).Children);

            // The picture is Core's; here it only has to draw a monitor's field without throwing.
            SuperStageHost.Stage.SteamOn = true;
            using (var surface = SKSurface.Create(new SKImageInfo(800, 600)))
            {
                fog.Draw(surface.Canvas);
                fog.Draw(surface.Canvas);
            }

            SuperStageHost.SteamSurface(false);
            Assert.False(SteamOverlay.On);
            Assert.IsType<Border>(tint.Content);
            Assert.Null(tint.Steam);

            // Closing the tint tells the stage, and the stage finds no surface to keep the fog on.
            SuperStageHost.SteamSurface(true);
            PinkFilterOverlay.Stop();
            Assert.False(SteamOverlay.On);
            Assert.False(SuperStageHost.Stage.SteamOn);
        }
        finally
        {
            SuperStageHost.Stop();
            PinkFilterOverlay.Stop();
            PinkFilterOverlay.SkipPlatformChecksForTests = skip;
            PinkFilterOverlay.PulseHold = hold;
            ScreenList.QueryOverride = query;
            host.Close();
            CoreSettings.ServiceProvider = provider;
        }
        return Task.CompletedTask;
    });

    /// <summary>WPF <c>SuperStageWpf.cs:20</c>: the stage's engine is up only with <c>App.CompositorEnabled</c>, the
    /// "Unified overlay renderer" switch, so with it off neither Steam nor the Whirlpool runs.</summary>
    [Fact]
    public Task TheUnifiedRendererSwitchOffKeepsTheStageDown() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var provider = CoreSettings.ServiceProvider;
        var settings = new ConditioningControlPanel.Services.SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var s = settings.Current;
        var (skip, query, hold) = (PinkFilterOverlay.SkipPlatformChecksForTests, ScreenList.QueryOverride, PinkFilterOverlay.PulseHold);
        var host = new Window();
        try
        {
            SteamOverlay.Seed();
            PinkFilterOverlay.Stop();
            PinkFilterOverlay.SkipPlatformChecksForTests = true;
            PinkFilterOverlay.PulseHold = true;
            ScreenList.QueryOverride = _ => new[] { Screen() };
            s.PinkFilterEnabled = true;
            s.GentleVisuals = false;
            host.Show();
            PinkFilterOverlay.Refresh(host);
            Assert.Single(PinkFilterOverlay.Shown);

            s.UnifiedOverlayHost = false;
            Assert.False(SuperStageHost.EngineUp());
            s.UnifiedOverlayHost = true;
            Assert.True(SuperStageHost.EngineUp());
        }
        finally
        {
            SuperStageHost.Stop();
            PinkFilterOverlay.Stop();
            PinkFilterOverlay.SkipPlatformChecksForTests = skip;
            PinkFilterOverlay.PulseHold = hold;
            ScreenList.QueryOverride = query;
            host.Close();
            CoreSettings.ServiceProvider = provider;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public void AFinishedWordClearsTheLiveWipeMarksSoThePlaceMustBeWipedAgain() => AvaloniaTestDispatcher.Run(() =>
    {
        var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        var tProp = typeof(SteamOverlay).GetProperty("T", flags)!;
        var poolProp = typeof(SteamOverlay).GetProperty("Pool", flags)!;
        var (t0, pool0) = (tProp.GetValue(null), poolProp.GetValue(null));
        try
        {
            SteamOverlay.Seed();
            poolProp.SetValue(null, new[] { "deeper" });
            SuperStageHost.Stage.SteamOn = true;
            var fog = new SteamCanvas();
            using var surface = SKSurface.Create(new SKImageInfo(1280, 720));
            var field = SuperStageHost.Stage.Field(new System.Drawing.Rectangle(0, 0, 1280, 720).ToString(), 0, 0, 1280, 720);
            // Everywhere wiped and fogged back: every place may speak (the first draw's snapshot sees it too).
            Array.Fill(field.Mem, 1f);
            Array.Fill(field.Fog, 1f);
            fog.Draw(surface.Canvas);

            SteamWordSlot? done = null;
            var spoke = new System.Collections.Generic.HashSet<SteamWordSlot>();
            double t = (double)tProp.GetValue(null)!;
            for (int i = 0; i < 400 && done == null; i++)
            {
                t += 0.1;
                tProp.SetValue(null, t);
                fog.Draw(surface.Canvas);
                foreach (var s in fog.Words.Slots)
                {
                    if (s.Phase == SteamWordPhase.Out) spoke.Add(s);
                    else if (s.Phase == SteamWordPhase.Hidden && spoke.Contains(s)) { done = s; break; }
                }
            }
            Assert.NotNull(done);
            // WPF SteamLayer steps the words on the live field: the marks under the word are gone there.
            int gx = Math.Clamp((int)(done!.X * field.W), 0, field.W - 1), gy = Math.Clamp((int)(done.Y * field.H), 0, field.H - 1);
            Assert.Equal(0f, field.Mem[gy * field.W + gx]);
        }
        finally
        {
            SuperStageHost.Stop();
            tProp.SetValue(null, t0);
            poolProp.SetValue(null, pool0);
        }
    });

    [Fact]
    public void TheSeedHandsTheMotionLevelAndTheBundledFace() => AvaloniaTestDispatcher.Run(() =>
    {
        var provider = CoreSettings.ServiceProvider;
        var settings = new ConditioningControlPanel.Services.SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        try
        {
            SteamOverlay.Seed();
            var s = settings.Current;
            s.GentleVisuals = false;
            s.MotionLevel = ConditioningControlPanel.Models.MotionLevel.Off;
            Assert.Equal(ConditioningControlPanel.Models.MotionLevel.Off, SuperStepAside.LevelProvider());
            s.MotionLevel = ConditioningControlPanel.Models.MotionLevel.Full;
            s.GentleVisuals = true;   // Gentle visuals caps the level, as WPF MotionFx.Level
            Assert.Equal(ConditioningControlPanel.Models.MotionLevel.Reduced, SuperStepAside.LevelProvider());

            Assert.NotNull(ConditioningControlPanel.Services.Compositor.SubliminalLayer.BundledFaceStream);
            using (var face = SteamOverlay.BundledFace("Fredoka (bundled)")) Assert.NotNull(face);
            Assert.Null(SteamOverlay.BundledFace("Arial"));
        }
        finally { CoreSettings.ServiceProvider = provider; }
    });
}
