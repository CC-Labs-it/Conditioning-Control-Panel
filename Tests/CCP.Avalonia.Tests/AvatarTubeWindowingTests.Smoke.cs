using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services.Safety;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The dressing smoke (owner 2026-12-14, "when she is dressing up, lets fill the tube with smoke, thick, so it
/// covers her changing"): it rolls in when her room opens, holds thick while the room is open and while her new look
/// bakes, and clears once her new clip is up; a room closed with nothing changed clears it at once. Panic ends it,
/// Motion Off cuts it, Reduced and Gentle fade a still. Runs on the same tiny stand-in files as the 3D tube's tests.</summary>
public sealed partial class AvatarTubeWindowingTests
{
    /// <summary>The smoke's stand-ins: the one-shot stand-in for the roll in and the clear, the loop stand-in for the
    /// hold, and a painted 4x4 still.</summary>
    private static void WriteSmokeFiles(string dir)
    {
        File.Copy(Path.Combine(dir, "detach_puff.webp"), Path.Combine(dir, "smoke_in.webp"), true);
        File.Copy(Path.Combine(dir, "detach_puff.webp"), Path.Combine(dir, "smoke_out.webp"), true);
        File.Copy(Path.Combine(dir, "back_attached.webp"), Path.Combine(dir, "smoke_loop.webp"), true);
        File.Copy(Path.Combine(dir, "still_back_attached.png"), Path.Combine(dir, "still_smoke.png"), true);
    }

    private sealed class SmokeRig
    {
        public bool RoomOpen = true, Baking;
        public readonly List<Held> Timers = new();
    }

    private static SmokeRig Smoke(AvatarTubeWindow tube, Tube3dRig rig)
    {
        WriteSmokeFiles(rig.Dir);
        var s = new SmokeRig();
        tube.SmokeRoomOpen = () => s.RoomOpen;
        tube.SmokeBakeRunning = _ => s.Baking;
        tube.SmokeScheduler = (run, delay) => { var h = new Held(run, delay); s.Timers.Add(h); return h; };
        tube.LookDressingSink = _ => { };
        return s;
    }

    private static double HerOpacity(AvatarTubeWindow tube) => tube.FindControl<Grid>("ClickBounceHost")!.GetBaseValue(Visual.OpacityProperty).GetValueOrDefault(1.0);

    /// <summary>Steps the shared clock until <paramref name="done"/> holds (at most two seconds).</summary>
    private static void StepUntil(AvatarTubeWindow tube, Tube3dRig rig, Func<bool> done)
    {
        for (int i = 0; i < 20 && !done(); i++) { rig.Step(tube, 100); Dispatcher.UIThread.RunJobs(); }
    }

    private static async Task Covered(AvatarTubeWindow tube, Tube3dRig rig)
    {
        tube.OnDressingRoomOpenedForSmoke();
        await tube.SmokeSettled;
        StepUntil(tube, rig, () => tube.SmokeState == "thick");
        await tube.SmokeSettled;
    }

    private static void CloseRoom(AvatarTubeWindow tube, SmokeRig s, string reason = DressingRoomHost.CloseBack)
    {
        s.RoomOpen = false;
        tube.OnDressingRoomClosedForSmoke(reason);
        Dispatcher.UIThread.RunJobs();   // the check runs once the look watch and the bake have heard the close
    }

    [Fact]
    public Task Smoke_OpeningTheRoomRollsTheSmokeInHoldsTheThickLoopAndHidesHer() => Run3d(detached: false, async (main, tube, rig) =>
    {
        var s = Smoke(tube, rig);
        var layer = Layer(tube, "ImgTube3dSmoke");
        Assert.False(layer.IsVisible);
        tube.OnDressingRoomOpenedForSmoke();
        await tube.SmokeSettled;
        Assert.Equal("in", tube.SmokeState);
        Assert.True(layer.IsVisible);
        Assert.NotNull(tube.SmokeShotPlayer);
        Assert.Equal(1.0, HerOpacity(tube));   // she is hidden only once the cover is full
        StepUntil(tube, rig, () => tube.SmokeState == "thick");
        Assert.Equal("thick", tube.SmokeState);
        Assert.Null(tube.SmokeShotPlayer);
        Assert.True(tube.SmokeLoopPlayer!.IsReady);   // the loop took over from the roll in's last frame
        Assert.IsType<WriteableBitmap>(layer.Source);
        Assert.Equal(0.0, HerOpacity(tube));
        Assert.Equal("back_attached.webp", tube.Tube3dBackName);   // the chamber's own loop never stopped
        // opened again while covered: nothing restarts
        var loop = tube.SmokeLoopPlayer;
        tube.OnDressingRoomOpenedForSmoke();
        Assert.Same(loop, tube.SmokeLoopPlayer);
    });

    [Fact]
    public Task Smoke_ARoomClosedWithNothingChangedClearsAtOnceOnTheLoopsTurn() => Run3d(detached: false, async (main, tube, rig) =>
    {
        var s = Smoke(tube, rig);
        await Covered(tube, rig);
        CloseRoom(tube, s);
        await tube.SmokeSettled;
        Assert.Equal("out", tube.SmokeState);
        // the clear waits for the loop's turn to end, so it starts on loop frame 0 with no jump
        Assert.NotNull(tube.SmokeLoopPlayer);
        Assert.False(tube.SmokeLoopPlayer!.Loop);
        StepUntil(tube, rig, () => tube.SmokeLoopPlayer == null);
        Assert.Null(tube.SmokeLoopPlayer);
        Assert.Equal("out", tube.SmokeState);
        Assert.Equal(1.0, HerOpacity(tube));   // she comes back under the clear's first, full frames
        StepUntil(tube, rig, () => tube.SmokeState == null);
        Assert.Null(tube.SmokeState);
        Assert.Null(Layer(tube, "ImgTube3dSmoke").Source);
        Assert.False(Layer(tube, "ImgTube3dSmoke").IsVisible);
    });

    [Fact]
    public Task Smoke_TheSmokeHoldsWhileHerNewLookBakesAndClearsOnceHerNewClipIsUp() => Run3d(detached: false, async (main, tube, rig) =>
    {
        var s = Smoke(tube, rig);
        await Covered(tube, rig);
        var look = new string('c', 32);
        tube.LookSwapFor = _ => null;   // not baked yet
        s.RoomOpen = false;
        tube.OnHerLookChanged(look);    // the look watch hears the close first
        s.Baking = true;                // and the bake starts on it
        CloseRoom(tube, s);
        Assert.Equal("thick", tube.SmokeState);
        Assert.Equal(look, tube.SmokeWaitingFor);
        Assert.Equal(0, tube.LookReveals);

        // the bake lands: the swap runs under the smoke, no puff or fade of hers plays, and the smoke clears
        int swaps = 0;
        tube.LookReplay = () => { };
        tube.PlayLookReveal(() => swaps++);
        Assert.Equal(1, swaps);
        Assert.Null(tube.LookRevealPlaying);
        Assert.Null(Layer(tube, "ImgTube3dPuff").Source);
        await tube.SmokeSettled;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("out", tube.SmokeState);
        StepUntil(tube, rig, () => tube.SmokeState == null);
        Assert.Null(tube.SmokeState);
        Assert.Equal(1.0, HerOpacity(tube));
        Assert.Equal(1, swaps);
    });

    [Fact]
    public Task Smoke_ABakeThatStopsOrNeverStartsClearsTheSmokeAndSheKeepsHerClips() => Run3d(detached: false, async (main, tube, rig) =>
    {
        var s = Smoke(tube, rig);
        await Covered(tube, rig);
        var look = new string('d', 32);
        tube.LookSwapFor = _ => null;
        s.RoomOpen = false;
        tube.OnHerLookChanged(look);
        s.Baking = true;
        CloseRoom(tube, s);
        Assert.Equal("thick", tube.SmokeState);
        s.Baking = false;                       // the engine started: the bake stood down
        tube.AfterRoomClosedForSmoke();         // as the bake's progress event posts it
        await tube.SmokeSettled;
        Assert.Equal("out", tube.SmokeState);
        Assert.Null(tube.SmokeWaitingFor);

        // a bake that never starts (on battery): the close clears at once
        StepUntil(tube, rig, () => tube.SmokeState == null);
        s.RoomOpen = true;
        await Covered(tube, rig);
        s.RoomOpen = false;
        tube.OnHerLookChanged(new string('e', 32));
        CloseRoom(tube, s);
        await tube.SmokeSettled;
        Assert.Equal("out", tube.SmokeState);
    });

    [Fact]
    public Task Smoke_PanicEndsTheSmokeAtOnce() => Run3d(detached: false, async (main, tube, rig) =>
    {
        var s = Smoke(tube, rig);
        await Covered(tube, rig);
        tube.PanicSilence();
        Dispatcher.UIThread.RunJobs();
        Assert.Null(tube.SmokeState);
        Assert.Null(tube.SmokeLoopPlayer);
        Assert.Null(Layer(tube, "ImgTube3dSmoke").Source);
        Assert.Equal(1.0, HerOpacity(tube));

        // the room's own panic close does the same, with no clear played
        s.RoomOpen = true;
        await Covered(tube, rig);
        CloseRoom(tube, s, DressingRoomHost.ClosePanic);
        Assert.Null(tube.SmokeState);
        Assert.Null(tube.SmokeShotPlayer);
        Assert.Equal(1.0, HerOpacity(tube));
    });

    [Fact]
    public Task Smoke_MotionOffCutsTheStillInAndOut() => Run3d(detached: false, async (main, tube, rig) =>
    {
        var s = Smoke(tube, rig);
        rig.Motion = new(false, 1, false);
        tube.OnDressingRoomOpenedForSmoke();
        await tube.SmokeSettled;
        Assert.Equal("thick", tube.SmokeState);   // no roll in
        Assert.Null(tube.SmokeShotPlayer);
        Assert.Null(tube.SmokeLoopPlayer);
        var layer = Layer(tube, "ImgTube3dSmoke");
        Assert.IsNotType<WriteableBitmap>(layer.Source);   // the still
        Assert.Null(layer.Transitions);
        Assert.Equal(0.0, HerOpacity(tube));
        Assert.Null(tube.FindControl<Grid>("ClickBounceHost")!.Transitions);
        CloseRoom(tube, s);
        Assert.Null(tube.SmokeState);   // no clear played
        Assert.Null(layer.Source);
        Assert.Equal(1.0, HerOpacity(tube));
        Assert.Empty(s.Timers);
    });

    [Fact]
    public Task Smoke_ReducedAndGentleFadeAStillInAndOutSlowly() => Run3d(detached: false, async (main, tube, rig) =>
    {
        var s = Smoke(tube, rig);
        rig.Motion = new(true, 0.5, true);   // Reduced, where Gentle Visuals caps the level
        var layer = Layer(tube, "ImgTube3dSmoke");
        tube.OnDressingRoomOpenedForSmoke();
        Assert.Equal("in", tube.SmokeState);
        Assert.Null(tube.SmokeShotPlayer);   // no roll in: a still
        Assert.IsNotType<WriteableBitmap>(layer.Source);
        var fadeIn = Assert.IsType<DoubleTransition>(Assert.Single(layer.Transitions!));
        Assert.True(fadeIn.Duration.TotalMilliseconds >= AvatarTubeWindow.SmokeFadeInMs);
        Assert.True(fadeIn.Duration.TotalMilliseconds >= GentleVisuals.RiseFloorMs);
        Assert.Equal(1.0, layer.GetBaseValue(Visual.OpacityProperty));
        Assert.Equal(fadeIn.Duration, Assert.Single(s.Timers).Delay);
        s.Timers[0].Run();
        Assert.Equal("thick", tube.SmokeState);
        Assert.Equal(0.0, HerOpacity(tube));

        CloseRoom(tube, s);
        Assert.Equal("out", tube.SmokeState);
        Assert.Equal(0.0, layer.GetBaseValue(Visual.OpacityProperty));
        var fadeOut = Assert.IsType<DoubleTransition>(Assert.Single(layer.Transitions!));
        Assert.True(fadeOut.Duration.TotalMilliseconds >= AvatarTubeWindow.SmokeFadeOutMs);
        Assert.Equal(1.0, HerOpacity(tube));
        s.Timers[^1].Run();
        Assert.Null(tube.SmokeState);
        Assert.Null(layer.Source);
    });

    [Fact]
    public Task Smoke_AHiddenTubeKeepsTheCoverAndShowsItAgainWithNoRollIn() => Run3d(detached: false, async (main, tube, rig) =>
    {
        var s = Smoke(tube, rig);
        await Covered(tube, rig);
        tube.Hide();
        Assert.Equal("thick", tube.SmokeState);
        Assert.Null(tube.SmokeLoopPlayer);
        tube.Show();
        await tube.SmokeSettled;
        Assert.Equal("thick", tube.SmokeState);
        Assert.Null(tube.SmokeShotPlayer);
        Assert.True(tube.SmokeLoopPlayer!.IsReady);
        Assert.Equal(0.0, HerOpacity(tube));

        // hidden while the smoke clears: it ends at once
        CloseRoom(tube, s);
        await tube.SmokeSettled;
        Assert.Equal("out", tube.SmokeState);
        tube.Hide();
        Assert.Null(tube.SmokeState);
        Assert.Equal(1.0, HerOpacity(tube));
    });

    [Fact]
    public Task Smoke_AClosedRoomDuringTheRollInClearsRightAfterIt() => Run3d(detached: false, async (main, tube, rig) =>
    {
        var s = Smoke(tube, rig);
        tube.OnDressingRoomOpenedForSmoke();
        await tube.SmokeSettled;
        Assert.Equal("in", tube.SmokeState);
        CloseRoom(tube, s);
        Assert.Equal("in", tube.SmokeState);   // the roll in lands first, so the smoke never jumps
        StepUntil(tube, rig, () => tube.SmokeState != "in");
        await tube.SmokeSettled;
        Assert.Equal("out", tube.SmokeState);
        StepUntil(tube, rig, () => tube.SmokeState == null);
        Assert.Null(tube.SmokeState);
    });

    [Fact]
    public Task Smoke_TakesNoInputSitsBetweenHerAndTheGlassAndNeedsItsFiles() => Run3d(detached: false, async (main, tube, rig) =>
    {
        var layer = Layer(tube, "ImgTube3dSmoke");
        Assert.False(layer.IsHitTestVisible);
        var parent = Assert.IsAssignableFrom<Panel>(layer.Parent);
        int smoke = parent.Children.IndexOf(layer);
        Assert.True(smoke > parent.Children.IndexOf(tube.FindControl<Border>("AvatarBorder")!));
        Assert.True(smoke > parent.Children.IndexOf(Layer(tube, "ImgTube3dPuff")));
        Assert.Equal(smoke + 1, parent.Children.IndexOf(Layer(tube, "ImgTube3dGlass")));

        // no smoke files (a pack from before the smoke): the room opens as it did, nothing covers her
        Smoke(tube, rig);
        File.Delete(Path.Combine(rig.Dir, "smoke_loop.webp"));
        tube.OnDressingRoomOpenedForSmoke();
        await tube.SmokeSettled;
        Assert.Null(tube.SmokeState);
        Assert.False(layer.IsVisible);
        Assert.Equal(1.0, HerOpacity(tube));
    });

    [Fact]
    public Task Smoke_TheDrawnTubeGetsNoSmokeAndTheSmokeGoesWithThe3dTube() => Run3d(detached: false, async (main, tube, rig) =>
    {
        Smoke(tube, rig);
        await Covered(tube, rig);
        rig.ModTube = true;   // a mod's own tube: the drawing is back, the smoke goes with her chamber
        tube.RefreshTubeGlass();
        Assert.False(tube.Tube3dShowing);
        Assert.Null(tube.SmokeState);
        Assert.False(Layer(tube, "ImgTube3dSmoke").IsVisible);
        Assert.Equal(1.0, HerOpacity(tube));
        tube.OnDressingRoomOpenedForSmoke();
        Assert.Null(tube.SmokeState);
        Assert.Equal(1.0, HerOpacity(tube));
    });
}
