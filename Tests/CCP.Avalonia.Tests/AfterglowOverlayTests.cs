using System;
using System.Collections.Generic;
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

/// <summary>Super Afterglow on this head: every pool subliminal leaves a ghost in a line along the
/// bottom of one monitor, drawn on a passive subliminal stage. The gate is Core's SuperAccess, tested
/// WITHOUT the DEBUG override.</summary>
public partial class AfterglowOverlayTests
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

    /// <summary>A test profile with subliminals on, a stage that always configures and one screen.
    /// <paramref name="premium"/> is the real tier answer; the Afterglow star is switched on.</summary>
    private static Task With(bool premium, Action<ConditioningControlPanel.Models.AppSettings> body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var provider = CoreSettings.ServiceProvider;
        var settings = new ConditioningControlPanel.Services.SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var saved = (ConditioningControlPanel.CoreEntitlement.HasPremiumProvider, SharedOverlayHost.Configure, ScreenList.QueryOverride,
            AfterglowLineOverlay.SurfaceAvailable, AfterglowLineOverlay.HostProvider, Environment.GetEnvironmentVariable("CCP_SUPER_ALL"));
        var host = new Window();
        try
        {
            Environment.SetEnvironmentVariable("CCP_SUPER_ALL", null);   // the gate itself, never the DEBUG override
            ConditioningControlPanel.CoreEntitlement.HasPremiumProvider = () => premium;
            SharedOverlayHost.Configure = (_, _) => true;
            ScreenList.QueryOverride = _ => new[] { Screen() };
            AfterglowLineOverlay.SurfaceAvailable = () => true;
            AfterglowLineOverlay.HostProvider = () => host;
            var s = settings.Current;
            s.SubliminalEnabled = true;
            s.GentleVisuals = false;
            SuperAccess.Set(SuperEffect.Afterglow, true);
            host.Show();
            body(s);
        }
        finally
        {
            AfterglowLineOverlay.StopAll();
            (ConditioningControlPanel.CoreEntitlement.HasPremiumProvider, SharedOverlayHost.Configure, ScreenList.QueryOverride,
                AfterglowLineOverlay.SurfaceAvailable, AfterglowLineOverlay.HostProvider) = (saved.Item1, saved.Item2, saved.Item3, saved.Item4, saved.Item5);
            Environment.SetEnvironmentVariable("CCP_SUPER_ALL", saved.Item6);
            host.Close();
            CoreSettings.ServiceProvider = provider;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task AFreeAccountGetsNoGhostAndKeepsItsCards() => With(premium: false, _ =>
    {
        AfterglowLineOverlay.WordShown("good");
        Assert.False(AfterglowLineOverlay.Up);
        Assert.Equal(0, AfterglowLineOverlay.Count);
        Assert.False(AfterglowLineOverlay.RestsCard());
        Assert.Empty(AfterglowLineOverlay.ActiveTextRects());
    });

    [Fact]
    public Task TheLineFillsLightsTellsTheFogAndClears() => With(premium: true, s =>
    {
        Assert.True(AfterglowLineOverlay.RestsCard());   // Afterglow alone: the ambient card rests
        s.AfterglowAlsoBase = true;
        Assert.False(AfterglowLineOverlay.RestsCard());  // "Also show the normal subliminals"
        s.AfterglowLineWords = 2;

        AfterglowLineOverlay.WordShown("Deeper");
        Assert.True(AfterglowLineOverlay.Up);
        var band = Assert.Single(AfterglowLineOverlay.ActiveTextRects());
        Assert.True(band.Top > 300, "the line's band sits at the bottom of the monitor");
        AfterglowLineOverlay.WordShown("softer");
        Assert.Equal(2, AfterglowLineOverlay.Count);

        // The picture is Core's; here it only has to draw the monitor's line without throwing.
        var canvas = Assert.IsType<AfterglowLineCanvas>(AfterglowLineOverlay.Canvas);
        using (var surface = SKSurface.Create(new SKImageInfo(800, 600)))
        {
            AfterglowLineOverlay.Step(0.3);
            canvas.Draw(surface.Canvas);
            AfterglowLineOverlay.Step(AfterglowLine.LandSeconds);   // both landed: the finale starts
            Assert.Equal("deeper softer", AfterglowLineOverlay.FogLine);
            canvas.Draw(surface.Canvas);
        }

        AfterglowLineOverlay.Step(AfterglowLine.FinaleRise + AfterglowLineOptions.HoldMax + AfterglowLine.FinaleSink);
        Assert.Equal(0, AfterglowLineOverlay.Count);
        Assert.False(AfterglowLineOverlay.Up);
        Assert.Empty(AfterglowLineOverlay.ActiveTextRects());
    });

    [Fact]
    public Task StopAndTheStarGoingOffTakeTheLineDownAtOnce() => With(premium: true, _ =>
    {
        AfterglowLineOverlay.WordShown("good");
        Assert.True(AfterglowLineOverlay.Up);
        // Panic, Stop everything and the subliminal service stopping all reach CloseAll.
        SubliminalOverlay.CloseAll();
        Assert.False(AfterglowLineOverlay.Up);
        Assert.Equal(0, AfterglowLineOverlay.Count);

        AfterglowLineOverlay.WordShown("good");
        Assert.True(AfterglowLineOverlay.Up);
        SuperAccess.Set(SuperEffect.Afterglow, false);
        Assert.False(AfterglowLineOverlay.Up);
        AfterglowLineOverlay.WordShown("good");
        Assert.False(AfterglowLineOverlay.Up);
    });

    [Fact]
    public Task ARetiredOneShotLeavesTheLineAlone() => With(premium: true, _ =>
    {
        AfterglowLineOverlay.WordShown("good");
        SubliminalOverlay.CloseOwned(new object());
        SubliminalWhisperShow.StopOneShots();
        Assert.True(AfterglowLineOverlay.Up);
    });

    [Fact]
    public Task ARestedCardStillCountsAndLeavesItsGhost() => With(premium: true, _ =>
    {
        var (draw, rested) = (SubliminalWhisperShow.Draw, SubliminalWhisperShow.DrawRested);
        var log = new List<string>();
        try
        {
            SubliminalWhisperShow.Draw = t => log.Add("card " + t);
            SubliminalWhisperShow.DrawRested = t => log.Add("rested " + t);
            SubliminalWhisperShow.Phrase("no clip for this one");
            Assert.Equal(new[] { "rested no clip for this one" }, log);
            Assert.Equal(1, AfterglowLineOverlay.Count);
        }
        finally { (SubliminalWhisperShow.Draw, SubliminalWhisperShow.DrawRested) = (draw, rested); }
    });

    // WPF KeywordTriggerService.cs:1838 calls FlashSubliminal() (restCard false): a keyword's subliminal
    // flash draws its card even while Afterglow runs alone; only Core's ambient tick rests the card.
    [Fact]
    public Task AKeywordSubliminalFlashNeverRestsItsCard() => With(premium: true, s =>
    {
        var (draw, rested, show) = (SubliminalWhisperShow.Draw, SubliminalWhisperShow.DrawRested, CoreSubliminal.ShowProvider);
        var saved = (s.SubliminalPool, CoreSession.IsEngineRunningProvider, CoreSession.IsSessionRunningProvider);
        var log = new List<string>();
        var engine = new ConditioningControlPanel.Avalonia.Platform.KeywordAudioRuntime();
        try
        {
            Assert.True(AfterglowLineOverlay.RestsCard());
            SubliminalWhisperShow.Draw = t => log.Add("card " + t);
            SubliminalWhisperShow.DrawRested = t => log.Add("rested " + t);
            CoreSubliminal.ShowProvider = SubliminalWhisperShow.Phrase;
            s.SubliminalPool = new Dictionary<string, bool> { ["no clip for this one"] = true };
            s.KeywordTriggers = new List<ConditioningControlPanel.Models.KeywordTrigger> { new() { Keyword = "sit", CooldownSeconds = 0,
                VisualEffect = ConditioningControlPanel.Models.KeywordVisualEffect.SubliminalFlash, HapticEnabled = false, XPAward = 0 } };
            s.KeywordTriggersEnabled = true; s.KeywordTriggerIgnoreOwnFocus = false;
            s.KeywordTriggerAppScope = ConditioningControlPanel.Models.AwarenessAppScope.Everywhere;
            s.KeywordGlobalCooldownSeconds = 0; s.KeywordPerKeywordCooldownSeconds = 0;
            ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();
            CoreSession.IsEngineRunningProvider = () => true;
            CoreSession.IsSessionRunningProvider = () => false;
            engine.Start();
            foreach (var ch in "sit") engine.Character(ch);
            Assert.True(engine.LastDispatch.Wait(TimeSpan.FromSeconds(5)));
            Assert.Equal(new[] { "card no clip for this one" }, log);

            log.Clear();
            SubliminalWhisperShow.Phrase("no clip for this one");   // the ambient tick still rests it
            Assert.Equal(new[] { "rested no clip for this one" }, log);
        }
        finally
        {
            engine.Stop();
            (SubliminalWhisperShow.Draw, SubliminalWhisperShow.DrawRested, CoreSubliminal.ShowProvider) = (draw, rested, show);
            (s.SubliminalPool, CoreSession.IsEngineRunningProvider, CoreSession.IsSessionRunningProvider) = saved;
        }
    });

    // GAPS Z5-R. WPF EffectPayloadFiring.cs:46 Subliminal() and :166 Audio() call FlashSubliminal() (restCard
    // false), for a chaos run's pops and a bubble's pop alike: the card shows even while Afterglow runs alone.
    [Theory]
    [InlineData("chaos", "subliminal"), InlineData("chaos", "audio"), InlineData("bubble", "subliminal"), InlineData("bubble", "audio")]
    public Task AOneShotSubliminalPayloadNeverRestsItsCard(string route, string kind) => With(premium: true, s =>
    {
        var (draw, rested, show, pool) = (SubliminalWhisperShow.Draw, SubliminalWhisperShow.DrawRested, CoreSubliminal.ShowProvider, s.SubliminalPool);
        var bubbleHost = BubblePayloadHost.HostProvider;
        var log = new List<string>();
        try
        {
            Assert.True(AfterglowLineOverlay.RestsCard());
            SubliminalWhisperShow.Draw = t => log.Add("card " + t);
            SubliminalWhisperShow.DrawRested = t => log.Add("rested " + t);
            CoreSubliminal.ShowProvider = SubliminalWhisperShow.Phrase;
            BubblePayloadHost.HostProvider = () => null;
            s.SubliminalPool = new Dictionary<string, bool> { ["no clip for this one"] = true };
            ConditioningControlPanel.Services.Chaos.EffectPayload payload = kind == "audio"
                ? new ConditioningControlPanel.Services.Chaos.AudioPayload()
                : new ConditioningControlPanel.Services.Chaos.SubliminalPayload();
            if (route == "chaos") ConditioningControlPanel.Avalonia.App.FireChaosPayload(payload);
            else BubblePayloadHost.Fire(payload);
            Assert.Equal(new[] { "card no clip for this one" }, log);
            Assert.Equal(1, AfterglowLineOverlay.Count);   // the word still leaves its ghost

            log.Clear();
            SubliminalWhisperShow.Phrase("no clip for this one");   // the ambient tick still rests it
            Assert.Equal(new[] { "rested no clip for this one" }, log);
        }
        finally
        {
            SubliminalWhisperShow.StopBubbleWhisper();
            BubblePayloadHost.HostProvider = bubbleHost;
            (SubliminalWhisperShow.Draw, SubliminalWhisperShow.DrawRested, CoreSubliminal.ShowProvider, s.SubliminalPool) = (draw, rested, show, pool);
        }
    });

    [Fact]
    public Task AFinishedLineReachesTheFogAndClearsWithIt() => With(premium: true, s =>
    {
        s.AfterglowLineWords = 2;
        s.SteamWordsInFog = true;
        SteamOverlay.Seed();
        void Finish()
        {
            AfterglowLineOverlay.WordShown("Deeper");
            AfterglowLineOverlay.WordShown("softer");
            AfterglowLineOverlay.Step(0.3);
            AfterglowLineOverlay.Step(AfterglowLine.LandSeconds);
            Assert.Equal("deeper softer", AfterglowLineOverlay.FogLine);
            // The line on its own monitor sinks and goes; the fog keeps writing it.
            AfterglowLineOverlay.Step(AfterglowLine.FinaleRise + AfterglowLineOptions.HoldMax + AfterglowLine.FinaleSink);
            Assert.False(AfterglowLineOverlay.Up);
            Assert.Equal("deeper softer", AfterglowLineOverlay.FogLine);
        }
        try
        {
            Finish();
            SuperStageHost.Stage.SteamOn = true;
            var fog = new SteamCanvas();
            using var surface = SKSurface.Create(new SKImageInfo(1280, 720));
            fog.Draw(surface.Canvas);
            Assert.Equal("deeper softer", fog.Words.Line);

            // The fog going off (the Creep star going off reaches the same switch) forgets it.
            SuperStageHost.SteamSurface(false);
            Assert.Null(AfterglowLineOverlay.FogLine);
            SuperStageHost.Stage.SteamOn = true;
            fog.Draw(surface.Canvas);
            Assert.Null(fog.Words.Line);

            // Panic: the super-stage surface is Core SuperStageHost.Stop.
            Finish();
            SuperStageHost.Stop();
            Assert.Null(AfterglowLineOverlay.FogLine);

            // The Afterglow star going off.
            Finish();
            SuperAccess.Set(SuperEffect.Afterglow, false);
            Assert.Null(AfterglowLineOverlay.FogLine);
        }
        finally { SuperStageHost.Stop(); }
    });

    [Fact]
    public void TheRenderSampleDrawsALitLine()
    {
        var canvas = new AfterglowLineCanvas();
        using var surface = SKSurface.Create(new SKImageInfo(1100, 780));
        canvas.Draw(surface.Canvas);
        using var image = surface.Snapshot();
        using var pixels = image.PeekPixels();
        int lit = 0;
        for (int y = 600; y < 780; y += 4)
            for (int x = 0; x < 1100; x += 4)
                if (pixels.GetPixelColor(x, y).Alpha > 0) lit++;
        Assert.True(lit > 0, "the sample line paints near the bottom");
    }

    private static global::Avalonia.Platform.Screen ScreenAt(int x, bool primary)
    {
        var s = Screen();
        typeof(global::Avalonia.Platform.Screen).GetProperty("Bounds")!.SetValue(s, new PixelRect(x, 0, 800, 600));
        typeof(global::Avalonia.Platform.Screen).GetProperty("WorkingArea")!.SetValue(s, new PixelRect(x, 0, 800, 600));
        typeof(global::Avalonia.Platform.Screen).GetProperty("IsPrimary")!.SetValue(s, primary);
        return s;
    }

    /// <summary>Audit d5 A5: WPF's line claims the first engine host that passes the content target
    /// (AfterglowLineLayer.cs:56), hosts kept in the desktop's screen order (CompositorEngine.cs:416-431): with both
    /// monitors targeted and the primary second in that order, the line sits on the first, not on the primary.</summary>
    [Fact]
    public Task TheLineSitsOnTheFirstTargetedMonitorInScreenOrder() => With(premium: true, s =>
    {
        s.DualMonitorEnabled = true;
        s.GlobalTargetMonitor = ConditioningControlPanel.Services.UI.MonitorTarget.FollowGlobal;
        ScreenList.QueryOverride = _ => new[] { ScreenAt(0, primary: false), ScreenAt(800, primary: true) };
        AfterglowLineOverlay.WordShown("deeper");
        var band = Assert.Single(AfterglowLineOverlay.ActiveTextRects());
        Assert.InRange(band.X, 0, 799);
    });

    /// <summary>Audit d5 A5: the glow wears the colour the pink filter was last told to show (WPF PinkTintLayer.LastLook,
    /// read live on every render, AfterglowLineLayer.cs:139), so a recolour while words are up moves the glow.</summary>
    [Fact]
    public Task TheGlowFollowsTheLastShownTintLive() => With(premium: true, _ =>
    {
        var w = new TintOverlayWindow();
        PinkFilterOverlay.Paint(w, 10, 200, 30, 0.3);
        AfterglowLineOverlay.WordShown("deeper");
        AfterglowLineOverlay.Step(0.05);
        Assert.Equal(new SKColor(10, 200, 30), AfterglowLineOverlay.Glow);
        PinkFilterOverlay.Paint(w, 40, 60, 250, 0.3);
        AfterglowLineOverlay.Step(0.05);
        Assert.Equal(new SKColor(40, 60, 250), AfterglowLineOverlay.Glow);
        Assert.Equal(((byte)40, (byte)60, (byte)250), PinkFilterOverlay.LastColor);
        w.Close();
    });
}
