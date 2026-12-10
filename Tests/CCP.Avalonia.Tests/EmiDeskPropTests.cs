using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.EmiDesk;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public class EmiDeskPropTests
{
    private static void Setup()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    [Fact]
    public Task PlateTracksBodyAndChainAndHideClearIt() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        // Never the real cursor: on a CI desktop it can rest over her, and the hover chain takes the prop down mid-test.
        var desk = new EmiDeskWindow { AlivePointer = () => null };
        try
        {
            desk.Show(); Dispatcher.UIThread.RunJobs();
            var image = desk.FindControl<Image>("PropImage")!;
            foreach (var prop in EmiProps.All)
            {
                desk.ShowProp(prop.Key);
                Assert.True(desk.PropUp);
                Assert.True(image.IsVisible);
                Assert.NotNull(image.Source);
                foreach (double width in new[] { 220.0, 360.0 })
                {
                    desk.ApplyBodyWidth(width);
                    double bh = width * EmiDeskWindow.BodyAspect;
                    Assert.Equal(width * (1 - EmiProps.RightFrac), image.Margin.Right, 6);
                    Assert.Equal(bh * (1 - EmiProps.BottomFrac), image.Margin.Bottom, 6);
                    Assert.Equal(bh * EmiProps.TopFrac(prop), bh - image.Margin.Bottom - image.Height, 5);
                    var transforms = Assert.IsType<TransformGroup>(image.RenderTransform);
                    Assert.Equal(prop.TiltDeg, Assert.IsType<RotateTransform>(transforms.Children[0]).Angle);
                }
            }
            desk.Say("hello");
            Assert.False(desk.PropUp);
            desk.Hide(); Dispatcher.UIThread.RunJobs();
            Assert.False(image.IsVisible);
            Assert.Null(image.Source);
            desk.Show(); desk.ShowProp("phone");
            desk.ShutDown();
            Assert.False(image.IsVisible);
            Assert.Null(image.Source);
        }
        finally { desk.ShutDown(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task RiseSlidesAndHideStopsItImmediately() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var oldMotion = CoreSettings.Current.MotionLevel;
        var oldGentle = CoreSettings.Current.GentleVisuals;
        var oldProbe = UiMotionPreference.OsProbe;
        CoreSettings.Current.MotionLevel = MotionLevel.Full;
        CoreSettings.Current.GentleVisuals = false;
        UiMotionPreference.OsProbe = () => true;
        UiMotionPreference.CacheStamp = long.MinValue;
        // Never the real cursor: on a CI desktop it can rest over her, and the hover chain takes the prop down mid-test.
        var desk = new EmiDeskWindow { AlivePointer = () => null };
        try
        {
            desk.Show(); Dispatcher.UIThread.RunJobs();
            var image = desk.FindControl<Image>("PropImage")!;
            desk.ShowProp("phone");
            var rise = Assert.IsType<TranslateTransform>(Assert.IsType<TransformGroup>(image.RenderTransform).Children[1]);
            Assert.Equal(image.Height * EmiProps.RiseFrac, rise.Y, 5);
            for (int i = 0; i < 50 && rise.Y > 0; i++)
            {
                await Task.Delay(20);
                Dispatcher.UIThread.RunJobs();
            }
            Assert.Equal(0, rise.Y, 5);
            desk.HideProp();
            Assert.True(image.IsVisible);
            desk.Hide(); Dispatcher.UIThread.RunJobs();
            Assert.False(image.IsVisible);
            Assert.Null(image.Source);
            Assert.Equal(0, rise.Y);
        }
        finally
        {
            desk.ShutDown();
            CoreSettings.Current.MotionLevel = oldMotion;
            CoreSettings.Current.GentleVisuals = oldGentle;
            UiMotionPreference.OsProbe = oldProbe;
            UiMotionPreference.CacheStamp = long.MinValue;
        }
    });

    [Fact]
    public Task HoldEndsAndMissingArtDeclines() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        // Never the real cursor: on a CI desktop it can rest over her, and the hover chain takes the prop down mid-test.
        var desk = new EmiDeskWindow { AlivePointer = () => null };
        string path = EmiProps.Path("phone")!;
        string backup = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            desk.Show(); Dispatcher.UIThread.RunJobs();
            var image = desk.FindControl<Image>("PropImage")!;
            File.Move(path, backup);
            desk.ShowProp("phone");
            Assert.False(desk.PropUp);
            Assert.False(image.IsVisible);
            File.Move(backup, path);
            desk.ShowProp("phone", 40);
            Assert.True(desk.PropUp);
            for (int i = 0; i < 100 && image.IsVisible; i++)
            {
                await Task.Delay(20);
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
            }
            Assert.False(desk.PropUp);
            Assert.False(image.IsVisible);
            Assert.Null(image.Source);
        }
        finally
        {
            if (File.Exists(backup)) File.Move(backup, path);
            desk.ShutDown();
        }
    });

    private static Task WithIsolatedDesk(Func<EmiDeskWindow, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var tempDir = Path.Combine(Path.GetTempPath(), "ccp-emi-props-" + Guid.NewGuid().ToString("N"));
        using var scope = new EmiTestScope();
        var oldSettings = CoreSettings.ServiceProvider;
        var oldProbe = UiMotionPreference.OsProbe;
        var oldLockdown = LockdownService.Current;
        EmiDeskWindow? desk = null;
        try
        {
            Directory.CreateDirectory(tempDir);
            var settings = new SettingsService(Path.Combine(tempDir, "settings.json"));
            CoreSettings.ServiceProvider = () => settings;
            UiMotionPreference.OsProbe = () => true;
            UiMotionPreference.CacheStamp = long.MinValue;
            CoreSettings.Current.MotionLevel = MotionLevel.Full;
            CoreSettings.Current.GentleVisuals = false;
            CoreSettings.Current.MasterVolume = 0;
            EmiState.Current.BedtimeUntil = DateTime.MinValue;
            // Never the real cursor: on a CI desktop it can rest over her and interrupt the prop beat.
            desk = new EmiDeskWindow { AlivePointer = () => null };
            desk.Show();
            Dispatcher.UIThread.RunJobs();
            await body(desk);
        }
        finally
        {
            desk?.ShutDown();
            Dispatcher.UIThread.RunJobs();
            SettingsService.DisarmAllPendingSaves();
            LockdownService.Current = oldLockdown;
            UiMotionPreference.OsProbe = oldProbe;
            UiMotionPreference.CacheStamp = long.MinValue;
            CoreSettings.ServiceProvider = oldSettings;
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    });

    [Fact]
    public Task PropFidgetShowsPlateAndClearsOnCompletion() => WithIsolatedDesk(async desk =>
    {
        var now = DateTime.UtcNow;
        var image = desk.FindControl<Image>("PropImage")!;
        var rise = Assert.IsType<TranslateTransform>(Assert.IsType<TransformGroup>(image.RenderTransform).Children[1]);
        var validKeys = EmiProps.All.Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
        int[] rolls = { 0, 0, 1 };
        int rollAt = 0;

        desk.AliveUtcNow = () => now;
        desk.StretchDue = DateTime.MaxValue;
        desk.FidgetPickOverride = () => EmiFidget.Prop;
        desk.PropRoll = count => rolls[rollAt++] % count;
        desk.FidgetDue = now;
        desk.PollGaze();

        Assert.True(desk.PropUp);
        string firstKey = Assert.IsType<string>(desk.PropKey);
        Assert.Contains(firstKey, validKeys);
        Assert.Equal(EmiProps.All[0].Key, firstKey);
        Assert.True(image.IsVisible);
        Assert.NotNull(image.Source);
        Assert.True(desk.PropHasPendingWork);
        Assert.Equal("prop", desk.ChainPlayer.Current?.Id);
        Assert.Equal(EmiProps.Face, desk.Face);

        // Step the reading frame to the done face, then complete the chain to clear the plate.
        desk.ChainPlayer.ElapsePendingHold();
        Assert.Equal(EmiProps.DoneFace, desk.Face);
        desk.ChainPlayer.ElapsePendingHold();
        Assert.False(desk.ChainLive);
        Assert.False(desk.PropUp);

        // Gaze nudge (1, 1) set by the prop fidget applies once Busy() clears within the HoldMs window.
        now = now.AddMilliseconds(100);
        desk.PollGaze();
        Assert.True(desk.AliveGazeX > 0 && desk.AliveGazeY > 0);

        for (int i = 0; i < 60 && (image.IsVisible || desk.PropHasPendingWork); i++)
        {
            await Task.Delay(20);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.False(image.IsVisible);
        Assert.Null(image.Source);
        Assert.False(desk.PropHasPendingWork);
        Assert.Equal(0, rise.Y, 5);

        // Next prop beat rejects a duplicate roll (0) and picks a different prop key (1).
        desk.FidgetDue = now;
        desk.PollGaze();
        Assert.True(desk.PropUp);
        Assert.NotEqual(firstKey, desk.PropKey);
        Assert.Equal(EmiProps.All[1].Key, desk.PropKey);
        Assert.Equal(3, rollAt);
        desk.ChainPlayer.ElapsePendingHold();
        desk.ChainPlayer.ElapsePendingHold();
        for (int i = 0; i < 60 && (image.IsVisible || desk.PropHasPendingWork); i++)
        {
            await Task.Delay(20);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.False(image.IsVisible);
        Assert.Null(image.Source);
        Assert.False(desk.PropHasPendingWork);
    });

    [Fact]
    public Task PropFidgetPanicLockdownAndCloseCancelAndClearCleanly() => WithIsolatedDesk(async desk =>
    {
        var now = DateTime.UtcNow;
        var image = desk.FindControl<Image>("PropImage")!;
        var rise = Assert.IsType<TranslateTransform>(Assert.IsType<TransformGroup>(image.RenderTransform).Children[1]);

        desk.AliveUtcNow = () => now;
        desk.StretchDue = DateTime.MaxValue;
        desk.FidgetPickOverride = () => EmiFidget.Prop;

        // Panic cancels the prop chain, timer and animation immediately with no slide left running.
        desk.FidgetDue = now;
        desk.PollGaze();
        Assert.True(desk.PropUp);
        Assert.True(image.IsVisible);
        Assert.True(desk.PropHasPendingWork);

        desk.StopChainForPanic();
        Assert.False(desk.PropUp);
        Assert.False(image.IsVisible);
        Assert.Null(image.Source);
        Assert.False(desk.PropHasPendingWork);
        Assert.False(desk.ChainLive);
        Assert.Equal(0, rise.Y, 5);
        await Task.Delay(60);
        Dispatcher.UIThread.RunJobs();
        Assert.False(image.IsVisible);
        Assert.False(desk.PropHasPendingWork);

        // Lockdown clears any active plate immediately and declines new prop beats while active.
        using var lockdown = new LockdownService();
        LockdownService.Current = lockdown;
        desk.FidgetDue = now;
        desk.PollGaze();
        Assert.True(desk.PropUp);
        Assert.True(image.IsVisible);
        Assert.True(desk.PropHasPendingWork);

        try
        {
            lockdown.Activate(TimeSpan.FromMinutes(5));
            Dispatcher.UIThread.RunJobs();
            Assert.False(desk.PropUp);
            Assert.False(image.IsVisible);
            Assert.Null(image.Source);
            Assert.False(desk.PropHasPendingWork);
            Assert.False(desk.ChainLive);
            Assert.Equal(EmiChains.RestFace, desk.Face);
            Assert.True(desk.IdleBeatsRunning);
            Assert.Equal(0, rise.Y, 5);

            desk.FidgetDue = now;
            desk.PollGaze();
            desk.ShowProp("phone");
            Assert.False(desk.PropUp);
            Assert.False(image.IsVisible);
            Assert.False(desk.PropHasPendingWork);
        }
        finally
        {
            lockdown.Deactivate();
        }

        // Window Close cancels all prop timers/tokens, clears the plate and rejects post-close ShowProp.
        desk.FidgetDue = now;
        desk.PollGaze();
        Assert.True(desk.PropUp);
        Assert.True(image.IsVisible);
        Assert.True(desk.PropHasPendingWork);

        desk.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.False(desk.PropUp);
        Assert.False(image.IsVisible);
        Assert.Null(image.Source);
        Assert.False(desk.PropHasPendingWork);
        Assert.False(desk.ChainLive);
        Assert.Equal(0, rise.Y, 5);

        desk.ShowProp("phone");
        await Task.Delay(60);
        Dispatcher.UIThread.RunJobs();
        Assert.False(desk.PropUp);
        Assert.False(image.IsVisible);
        Assert.False(desk.PropHasPendingWork);
    });

    [Fact]
    public Task PropClearedByAskSpeakLineAndPat() => WithIsolatedDesk(desk =>
    {
        var now = DateTime.UtcNow;
        var engine = EmiLineEngine.FromJson(EmiDeskChainWiringTests.QuietLines);
        desk.AliveUtcNow = () => now;
        desk.StretchDue = DateTime.MaxValue;
        desk.FidgetPickOverride = () => EmiFidget.Prop;

        // ShowAsk interrupts a live prop beat and clears the prop.
        desk.FidgetDue = now;
        desk.PollGaze();
        Assert.True(desk.PropUp);
        var reply = new LineDraw("r", "p", "", "^_^", null, 1, false, 0);
        desk.ShowAsk(new AskDraw("a", "m", "q?", "^_^", new[] { "y", "n" }, reply, reply, "", null), engine);
        Assert.False(desk.PropUp);
        Assert.True(desk.AskLive);
        Assert.False(desk.ChainLive);
        desk.CancelAsk(visual: false);
        EmiLineEngine.Instance.ResetForTests();

        // Hold SpeakLine interrupts a live prop beat without going through PlayChain.
        desk.FidgetDue = now;
        desk.PollGaze();
        Assert.True(desk.PropUp);
        desk.SpeakLine(new LineDraw("hold", "", "", "o_o", null, 3, true, 5000), engine);
        Assert.False(desk.PropUp);
        Assert.True(desk.HoldPending);
        Assert.False(desk.ChainLive);
        desk.ExpireHold();

        // Wordless face-only SpeakLine interrupts a live prop beat without going through PlayChain.
        desk.FidgetDue = now;
        desk.PollGaze();
        Assert.True(desk.PropUp);
        desk.SpeakLine(new LineDraw("wordless", "", "", "o_o", null, 3, false, 0), engine);
        Assert.False(desk.PropUp);
        Assert.Equal("o_o", desk.Face);
        Assert.False(desk.ChainLive);

        // PetFromClick / StartPatFeedback interrupts a live prop when no chain blocks the click.
        desk.ShowProp("phone");
        Assert.True(desk.PropUp);
        Assert.False(desk.ChainLive);
        desk.PetFromClick();
        Assert.False(desk.PropUp);
        Assert.Equal("^_^", desk.Face);

        return Task.CompletedTask;
    });
}
