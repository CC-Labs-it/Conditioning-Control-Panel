using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Companion;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The look reveal (owner pick 2026-12-10): the tube's answer to the dressing room closing on a new look. The
/// 3D tube's puff, the drawn tube's dip, the swap at the densest moment, and the cuts (Motion Off, hidden, a detach).</summary>
public sealed partial class AvatarTubeWindowingTests
{
    private sealed class Held : IDisposable
    {
        public readonly Action Run; public readonly TimeSpan Delay; public bool Disposed;
        public Held(Action run, TimeSpan delay) { Run = run; Delay = delay; }
        public void Dispose() => Disposed = true;
    }

    private static List<Held> HoldReveals(AvatarTubeWindow tube)
    {
        var held = new List<Held>();
        tube.LookRevealScheduler = (run, delay) => { var h = new Held(run, delay); held.Add(h); return h; };
        return held;
    }

    [Fact]
    public Task LookReveal_TheTubesPuffRisesTheSwapHappensAtItsPeakAndThePuffGoes() => Run3d(detached: false, async (main, tube, rig) =>
    {
        var held = HoldReveals(tube);
        int swaps = 0;
        tube.PlayLookReveal(() => swaps++);
        await tube.LookRevealSettled;
        Assert.Equal("puff", tube.LookRevealPlaying);
        Assert.NotNull(Layer(tube, "ImgTube3dPuff").Source);
        Assert.Equal(0, swaps);   // she is not changed before she has faded into the haze
        var host = tube.FindControl<Grid>("AvatarBounceHost")!;
        double peakMs = AvatarTubeWindow.LookRevealPeakFrame * 1000.0 / AvatarTubeWindow.LookRevealPuffFps;
        var fadeOut = Assert.Single(held);   // her fade starts so that it bottoms out on the vent's densest frame
        Assert.Equal(peakMs - AvatarTubeWindow.LookDipOutMs, fadeOut.Delay.TotalMilliseconds, 3);
        Assert.Equal(1.0, host.Opacity);
        fadeOut.Run();
        Assert.Equal(0.0, host.GetBaseValue(Visual.OpacityProperty));
        Assert.Equal(0, swaps);
        var peak = held[^1];
        Assert.Equal(AvatarTubeWindow.LookDipOutMs, peak.Delay.TotalMilliseconds, 3);

        peak.Run();
        Assert.Equal(1, swaps);
        Assert.Equal(1.0, host.GetBaseValue(Visual.OpacityProperty));   // back in, in her new look
        Assert.Equal("puff", tube.LookRevealPlaying);   // the steam thins out after the swap
        for (int i = 0; i < 4; i++) rig.Step(tube, 100);   // the stand-in puff has 3 frames
        Assert.Null(tube.LookRevealPlaying);
        Assert.Null(Layer(tube, "ImgTube3dPuff").Source);
        Assert.Equal(1, swaps);   // never twice
        Assert.Equal("back_attached.webp", tube.Tube3dBackName);   // the chamber's loop was never touched
    });

    [Fact]
    public Task LookReveal_MotionOffCutsTheSwapRunsAtOnceAndNothingPlays() => Run3d(detached: false, async (main, tube, rig) =>
    {
        var held = HoldReveals(tube);
        rig.Motion = new(false, 1, false);
        int swaps = 0;
        tube.PlayLookReveal(() => swaps++);
        await tube.LookRevealSettled;
        Assert.Equal(1, swaps);
        Assert.Null(tube.LookRevealPlaying);
        Assert.Empty(held);
        Assert.Null(Layer(tube, "ImgTube3dPuff").Source);
    });

    [Fact]
    public Task LookReveal_GentleOrReducedRunsThePuffAtHalfSpeedSoItsPeakComesLater() => Run3d(detached: false, async (main, tube, rig) =>
    {
        var held = HoldReveals(tube);
        rig.Motion = new(true, 0.5, true);
        tube.PlayLookReveal(null);
        await tube.LookRevealSettled;
        Assert.Equal("puff", tube.LookRevealPlaying);
        var fadeOut = Assert.Single(held);
        fadeOut.Run();
        Assert.Equal(2 * AvatarTubeWindow.LookRevealPeakFrame * 1000.0 / AvatarTubeWindow.LookRevealPuffFps,
            fadeOut.Delay.TotalMilliseconds + held[^1].Delay.TotalMilliseconds, 3);   // her fade still bottoms out on the peak
    });

    [Fact]
    public Task LookReveal_AHiddenTubeFinishesTheRevealAtOnce() => Run3d(detached: false, async (main, tube, rig) =>
    {
        HoldReveals(tube);
        int swaps = 0;
        tube.PlayLookReveal(() => swaps++);
        await tube.LookRevealSettled;
        tube.Hide();   // panic, fullscreen or dismissed
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, swaps);
        Assert.Null(tube.LookRevealPlaying);
        Assert.Null(Layer(tube, "ImgTube3dPuff").Source);

        tube.PlayLookReveal(() => swaps++);   // and while it is hidden none plays
        Assert.Equal(2, swaps);
        Assert.Null(tube.LookRevealPlaying);
    });

    [Fact]
    public Task LookReveal_ADetachOwnsThePuffLayerAndEndsARevealInFlight() => Run3d(detached: false, async (main, tube, rig) =>
    {
        HoldReveals(tube);
        int swaps = 0;
        tube.PlayLookReveal(() => swaps++);
        await tube.LookRevealSettled;
        ClickMenu(tube, "MenuItemDetach");
        Assert.Equal(1, swaps);
        Assert.Null(tube.LookRevealPlaying);
        await tube.Tube3dSettled;
        Assert.Equal("detach", tube.Tube3dOneShot);
        Assert.True(tube.Tube3dPuffPlayer!.IsReady);   // the detach's own puff plays on

        tube.PlayLookReveal(() => swaps++);   // and a reveal never starts over a one-shot
        Assert.Equal(2, swaps);
        Assert.Null(tube.LookRevealPlaying);
    });

    [Fact]
    public Task LookReveal_TheDrawnTubeDipsHerOutAndBackIn() => Run3d(detached: false, async (main, tube, rig) =>
    {
        rig.ModTube = true;   // a mod's own chamber: the drawn tube
        tube.RefreshTubeGlass();
        await tube.Tube3dSettled;
        Assert.False(tube.Tube3dShowing);
        var held = HoldReveals(tube);
        tube.LookRevealLevel = () => MotionLevel.Full;
        int swaps = 0;
        tube.PlayLookReveal(() => swaps++);
        var host = tube.FindControl<Grid>("AvatarBounceHost")!;
        Assert.Equal("dip", tube.LookRevealPlaying);
        Assert.Equal(0.0, host.GetBaseValue(Visual.OpacityProperty));   // fading out (the transition runs on the clock)
        Assert.Equal(0, swaps);
        Assert.Equal(AvatarTubeWindow.LookDipOutMs, Assert.Single(held).Delay.TotalMilliseconds, 3);

        held[0].Run();   // out: the swap, then back in
        Assert.Equal(1, swaps);
        Assert.Equal(1.0, host.GetBaseValue(Visual.OpacityProperty));   // fading back in
        Assert.Equal(2, held.Count);
        held[1].Run();
        Assert.Null(tube.LookRevealPlaying);
        Assert.Null(host.Transitions);

        tube.LookRevealLevel = () => MotionLevel.Off;   // Motion Off: a cut
        tube.PlayLookReveal(() => swaps++);
        Assert.Equal(2, swaps);
        Assert.Null(tube.LookRevealPlaying);
        Assert.Equal(1, host.Opacity);
    });

    [Fact]
    public Task LookReveal_LeavingTheRoomInALookWithNoBakedClipsPlaysNoReveal() => Run3d(detached: false, async (main, tube, rig) =>
    {
        // preview bug 4: the reveal played with nothing to swap in, so she came back in the default look and the
        // player read it as "the tube reloaded the default"
        HoldReveals(tube);
        var look = new string('a', 32);
        tube.LookDressingSink = _ => { };             // her line has its own test
        tube.LookSwapFor = _ => null;                 // not baked yet
        tube.OnHerLookChanged(look);
        await tube.LookRevealSettled;
        Assert.Equal(0, tube.LookReveals);
        Assert.Null(tube.LookRevealPlaying);
        Assert.Null(Layer(tube, "ImgTube3dPuff").Source);

        int swaps = 0;
        tube.LookSwapFor = _ => () => swaps++;        // baked already: the reveal plays and swaps
        tube.OnHerLookChanged(look);
        await tube.LookRevealSettled;
        Assert.Equal(1, tube.LookReveals);
        Assert.Equal("puff", tube.LookRevealPlaying);
        tube.FinishLookReveal();
        Assert.Equal(1, swaps);
    });

    [Fact]
    public Task LookReveal_ALookNotBakedYetGetsOneGettingDressedLineAndOnlyThat() => Run3d(detached: false, async (main, tube, rig) =>
    {
        // owner pick B for preview bug 4: one line in her bubble when the room closes on a look with no baked clips
        HoldReveals(tube);
        var said = new List<string>();
        tube.LookDressingSink = said.Add;
        var look = new string('b', 32);
        tube.LookSwapFor = _ => null;                 // not baked yet
        tube.OnHerLookChanged(look);
        Assert.Equal(new[] { ConditioningControlPanel.Localization.Loc.Get("tube_look_dressing_wait") }, said);
        Assert.NotEqual("tube_look_dressing_wait", said[0]);   // the key resolves to text
        Assert.Equal(0, tube.LookReveals);

        tube.OnHerLookChanged(null);                  // back to her start look: nothing bakes, nothing said
        Assert.Single(said);

        ConditioningControlPanel.Services.Safety.PanicAftermath.ArmQuiet();
        try
        {
            tube.OnHerLookChanged(look);              // the quiet after a panic: nothing said
            Assert.Single(said);
        }
        finally { ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet(); }

        tube.LookSwapFor = _ => () => { };            // baked already: the reveal, no line
        tube.OnHerLookChanged(look);
        await tube.LookRevealSettled;
        Assert.Single(said);
        Assert.Equal(1, tube.LookReveals);
    });

    [Fact]
    public Task LookWatch_ANewLookIsHandedOutOnceAndOnlyAfterTheRoomCloses() => Run3d(detached: false, (main, tube, rig) =>
    {
        bool open = true;
        var seen = new List<string?>();
        var savedRoom = Avatar3dLookWatch.RoomOpen;
        Avatar3dLookWatch.ResetForTests();
        try
        {
            Avatar3dLookWatch.RoomOpen = () => open;
            Avatar3dLookWatch.Start();
            Avatar3dLookWatch.Changed += h => seen.Add(h);
            CoreSettings.Current.Avatar3dLook = "{\"v\":1,\"look\":\"warrior\",\"parts\":[],\"hair\":\"own\",\"tints\":{},\"morphs\":{}}";
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(seen);   // saves while the room is down are the room's own

            open = false;
            Avatar3dLookWatch.Check();   // the room closed
            Assert.Single(seen);
            Assert.NotNull(seen[0]);
            Avatar3dLookWatch.Check();   // nothing new: nothing more
            Assert.Single(seen);

            CoreSettings.Current.Avatar3dLook = "";   // the account's copy put her back in her start look
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, seen.Count);
            Assert.Null(seen[1]);
        }
        finally
        {
            Avatar3dLookWatch.ResetForTests();
            Avatar3dLookWatch.RoomOpen = savedRoom;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task LookBake_ReturningFromClassicUsesTheCompletedLookWithoutASecondIdleLoad() => Run3d(detached: false, async (main, tube, rig) =>
    {
        var saved = (Avatar3dLookBaker.CacheRoot, Avatar3dLookWatch.SavedLook, Avatar3dLookWatch.RoomOpen);
        var previous = Avatar3dShipped.Look;
        var root = Path.Combine(rig.Dir, "looks");
        const string record = "{\"v\":1,\"look\":\"warrior\",\"parts\":[\"outfit_warrior_top\"],\"hair\":\"own\",\"tints\":{},\"morphs\":{}}";
        var hash = Avatar3dLookHash.Of(record)!;
        int replays = 0;
        try
        {
            CoreSettings.Current.AvatarGeneration = "v1";
            Avatar3dShipped.WearLook(null, null);
            Avatar3dLookBaker.CacheRoot = () => root;
            Avatar3dLookWatch.SavedLook = () => record;
            Avatar3dLookWatch.RoomOpen = () => false;
            tube.LookReplay = () => replays++;
            var writer = new Avatar3dLookCache(root).Begin(hash);
            writer.Add("emotes/idle.webp", Convert.FromBase64String(Tube3dLoop));
            writer.Complete();
            tube.OnHerLookBaked(hash);
            await tube.RefreshRainPlayback();
            Assert.Null(Avatar3dShipped.Look);

            CoreSettings.Current.AvatarGeneration = "v2";
            Assert.Equal(hash, Avatar3dShipped.Look?.Hash);
            Assert.Null(tube.LookRevealPlaying);

            CoreSettings.Current.AvatarGeneration = "v1";
            Avatar3dLookWatch.SavedLook = () => "";
            Assert.Equal(hash, Avatar3dShipped.Look?.Hash);
            CoreSettings.Current.AvatarGeneration = "v2";
            Assert.Null(Avatar3dShipped.Look);
            Assert.Equal(0, replays);
        }
        finally
        {
            (Avatar3dLookBaker.CacheRoot, Avatar3dLookWatch.SavedLook, Avatar3dLookWatch.RoomOpen) = saved;
            Avatar3dShipped.WearLook(previous?.Hash, previous?.Pack);
        }
    });

    [Fact]
    public Task LookBake_ABakedLookSwapsInAtThePuffAndHerStartLookGoesBackToTheShippedClips() => Run3d(detached: false, async (main, tube, rig) =>
    {
        var held = HoldReveals(tube);
        var root = Path.Combine(rig.Dir, "looks");
        var savedRoot = Avatar3dLookBaker.CacheRoot;
        var savedLook = Avatar3dLookWatch.SavedLook;
        Avatar3dLookBaker.CacheRoot = () => root;
        int replays = 0;
        tube.LookReplay = () => replays++;
        const string record = "{\"v\":1,\"look\":\"warrior\",\"parts\":[\"outfit_warrior_top\"],\"hair\":\"own\",\"tints\":{},\"morphs\":{}}";
        var hash = Avatar3dLookHash.Of(record)!;
        try
        {
            Assert.Null(tube.BakedLookSwap(hash));   // not baked yet: she keeps the clips she plays
            Assert.Null(tube.BakedLookSwap(null));   // already on the shipped clips
            var w = new Avatar3dLookCache(root).Begin(hash);
            w.Add("emotes/idle.webp", new byte[] { 1, 2, 3 });
            Assert.Null(tube.BakedLookSwap(hash));   // a bake still running is never worn
            w.Complete();

            // the bake lands for the look she wears: the reveal plays again, and the swap waits for the puff's peak
            Avatar3dLookWatch.SavedLook = () => record;
            tube.OnHerLookBaked(new string('c', 32));   // another look's bake: nothing
            Assert.Null(tube.LookRevealPlaying);
            tube.OnHerLookBaked(hash);
            await tube.LookRevealSettled;
            Assert.Equal("puff", tube.LookRevealPlaying);
            Assert.Null(Avatar3dShipped.Look);
            Assert.Single(held).Run();               // she fades out
            Assert.Null(Avatar3dShipped.Look);
            held[^1].Run();                          // the vent's peak: the swap
            Assert.Equal(hash, Avatar3dShipped.Look?.Hash);
            Assert.Equal(1, replays);
            Assert.Null(tube.BakedLookSwap(hash));   // worn already

            var back = tube.BakedLookSwap(null);     // she leaves the room in her start look again
            Assert.NotNull(back);
            back!();
            Assert.Null(Avatar3dShipped.Look);
            Assert.Equal(2, replays);
        }
        finally
        {
            Avatar3dLookBaker.CacheRoot = savedRoot;
            Avatar3dLookWatch.SavedLook = savedLook;
            Avatar3dShipped.WearLook(null, null);
        }
    });
}
