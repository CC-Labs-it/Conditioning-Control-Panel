using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Services.Companion;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Pokes on her in the tube (AvatarTubeWindow.Poke.cs): where the click lands picks the reaction, it starts at
/// once, laugh and tickle laugh aloud from her pool, panic stops a poke and its laughs, a set without poke clips keeps the
/// random click emote, and a drag never pokes.</summary>
public sealed class AvatarTubePokeTests
{
    private static readonly string[] Pool = { "laugh_a.mp3", "laugh_b.mp3", "laugh_c.mp3" };

    private sealed class Sounds
    {
        public readonly List<(Action Fire, TimeSpan Delay)> Timers = new();
        public readonly List<string> Played = new();
        public int Stopped;
    }

    private static Sounds Wire(AvatarTubeTurnTests.Rig rig, long[] clock)
    {
        var s = new Sounds();
        var tube = rig.Tube;
        rig.Service.Current.MasterVolume = 60;
        tube.RainClock = () => clock[0];
        tube.PokeClipsAvailable = () => true;
        tube.PokeLaughPool = () => Pool;
        tube.ClipSoundMod = () => "builtin-sissyhypno";
        tube.ClipSoundCarriesHer = _ => true;
        tube.ClipSoundSource = name => new byte[] { 1, 2, 3 };
        tube.ClipSoundPlayer = (data, name, gain, tag) => { s.Played.Add(name); return () => s.Stopped++; };
        tube.ClipSoundScheduler = (fire, delay) => { var t = (fire, delay); s.Timers.Add(t); return new Off(() => s.Timers.Remove(t)); };
        return s;
    }

    private sealed class Off(Action off) : IDisposable { public void Dispose() => off(); }

    /// <summary>The window point over her clip at (<paramref name="x"/>, <paramref name="y"/>) in clip pixels.</summary>
    private static Point At(AvatarTubeWindow tube, double x, double y)
    {
        var img = tube.FindControl<Image>(tube.RainActiveImageName)!;
        double w = img.Bounds.Width, h = img.Bounds.Height, s = Math.Min(w / 384, h / 618);
        var local = new Point((w - 384 * s) / 2 + x * s, (h - 618 * s) / 2 + y * s);
        return img.TranslatePoint(local, tube)!.Value;
    }

    private static async Task Settle(AvatarTubeWindow tube, string clip)
    {
        for (int i = 0; i < 40 && tube.RainClip != clip; i++) await Task.Delay(25);
        Assert.Equal(clip, tube.RainClip);
    }

    private static readonly string[] PokeClips = TubePoke.Clips.ToArray();

    [Fact]
    public Task WhereTheClickLandsPicksTheReactionAtOnce() => AvatarTubeTurnTests.Run(async () =>
    {
        using var rig = new AvatarTubeTurnTests.Rig(PokeClips);
        long[] clock = { 100_000 };
        var sounds = Wire(rig, clock);
        await rig.Start();
        var tube = rig.Tube;
        tube.TurnClipSource = () => null;   // the press clicks at once, as without a turn clip
        tube.UpdateLayout();
        var p = tube.PokeClipPoint(At(tube, 190, 140))!.Value;
        Assert.InRange(p.X, 189, 191); Assert.InRange(p.Y, 139, 141);   // the window point maps back into clip pixels

        tube.FireAvatarClick(At(tube, 190, 140));
        await Settle(tube, TubePoke.Pat);   // no 2 s hold, no 3 s cooldown
        Assert.Equal(1, rig.Engine.Progress.AvatarClickCount);   // every other click effect stays
        clock[0] += 1000;
        tube.FireAvatarClick(At(tube, 190, 190));
        await Settle(tube, TubePoke.Face);
        clock[0] += 1000;
        tube.FireAvatarClick(At(tube, 190, 250));   // chest: she keeps doing what she was doing
        await Task.Delay(100);
        Assert.Equal(TubePoke.Face, tube.RainClip);
        Assert.Equal(3, rig.Engine.Progress.AvatarClickCount);
        clock[0] += 1000;
        tube.FireAvatarClick(At(tube, 190, 450));
        await Settle(tube, TubePoke.Startle);
        Assert.Empty(sounds.Played);
    });

    [Fact]
    public Task AClickInTheFirstFrameAfterASwapStillFindsHer() => AvatarTubeTurnTests.Run(async () =>
    {
        using var rig = new AvatarTubeTurnTests.Rig(PokeClips);
        long[] clock = { 100_000 };
        Wire(rig, clock);
        await rig.Start();
        var tube = rig.Tube;
        tube.TurnClipSource = () => null;
        // the window fits itself to the screen just after it opens; a point taken before that is somewhere else afterwards
        for (int still = 0, i = 0; still < 4 && i < 80; i++) { var was = tube.Bounds.Size; await Task.Delay(25); still = tube.Bounds.Size == was ? still + 1 : 0; }
        tube.UpdateLayout();
        var tummy = At(tube, 190, 320);
        string before = tube.RainActiveImageName;
        await tube.PlayRainClip("idle");   // the next clip goes on the other layer, shown this frame and not laid out yet
        Assert.NotEqual(before, tube.RainActiveImageName);
        Assert.Equal(0, tube.FindControl<Image>(tube.RainActiveImageName)!.Bounds.Width);
        clock[0] += 1000;
        tube.FireAvatarClick(tummy);
        await Settle(tube, TubePoke.Laugh);
    });

    [Fact]
    public Task AClickWhileSheComesRoundIsAnsweredWhenSheFacesTheFront() => AvatarTubeTurnTests.Run(async () =>
    {
        using var rig = new AvatarTubeTurnTests.Rig(PokeClips);
        long[] clock = { 100_000 };
        Wire(rig, clock);
        await rig.Start();
        var tube = rig.Tube;
        for (int still = 0, i = 0; still < 4 && i < 80; i++) { var was = tube.Bounds.Size; await Task.Delay(25); still = tube.Bounds.Size == was ? still + 1 : 0; }
        tube.UpdateLayout();
        var tummy = At(tube, 190, 320);
        tube.PrepareTurn();
        await tube.TurnLoaded;
        tube.TurnEaseAllowed = () => true;
        Assert.True(tube.TurnPress(tummy, null));
        tube.TurnMove(new Point(tummy.X + AvatarTubeWindow.TurnThresholdDip, tummy.Y));
        tube.TurnMove(new Point(tummy.X + AvatarTubeWindow.TurnThresholdDip + 60, tummy.Y));
        tube.TurnRelease();
        Assert.Equal(AvatarTubeWindow.TurnPhase.Returning, tube.TurnState);
        Assert.True(tube.TurnPress(tummy, null));
        tube.TurnRelease();
        Assert.Equal(AvatarTubeWindow.TurnPhase.Returning, tube.TurnState);
        Assert.Equal(TubePoke.Laugh, tube.TurnDeferredClip);
        tube.StepTurnReturn(10_000);
        await Settle(tube, TubePoke.Laugh);
    });

    [Fact]
    public Task TummyLaughsAloudFromHerPoolNeverTheSameTwiceInARow() => AvatarTubeTurnTests.Run(async () =>
    {
        using var rig = new AvatarTubeTurnTests.Rig(PokeClips);
        long[] clock = { 100_000 };
        var sounds = Wire(rig, clock);
        await rig.Start();
        var tube = rig.Tube;
        tube.TurnClipSource = () => null;
        tube.UpdateLayout();
        tube.FireAvatarClick(At(tube, 190, 320));
        await Settle(tube, TubePoke.Laugh);
        Assert.Equal(new[] { 350.0 }, sounds.Timers.Select(t => t.Delay.TotalMilliseconds).Where(ms => ms == 350));
        foreach (var t in sounds.Timers.Where(t => t.Delay.TotalMilliseconds == 350).ToArray()) t.Fire();
        Assert.Single(sounds.Played);
        sounds.Timers.Clear();

        clock[0] += 1000;
        tube.FireAvatarClick(At(tube, 190, 320));
        await Settle(tube, TubePoke.Tickle);
        var tickle = sounds.Timers.Select(t => t.Delay.TotalMilliseconds).Where(ms => ms is 350 or 2300).OrderBy(ms => ms).ToArray();
        Assert.Equal(new[] { 350.0, 2300.0 }, tickle);
        foreach (var t in sounds.Timers.Where(t => t.Delay.TotalMilliseconds is 350 or 2300).OrderBy(t => t.Delay).ToArray()) t.Fire();
        Assert.Equal(3, sounds.Played.Count);
        sounds.Timers.Clear();
        for (int i = 1; i < sounds.Played.Count; i++) Assert.NotEqual(sounds.Played[i - 1], sounds.Played[i]);
        Assert.All(sounds.Played, n => Assert.Contains(n, Pool));

        // muted: the reaction plays, the laugh does not
        rig.Service.Current.MasterVolume = 0;
        clock[0] += 1000;
        tube.FireAvatarClick(At(tube, 190, 140));
        await Settle(tube, TubePoke.Pat);
        clock[0] += 1000;
        tube.FireAvatarClick(At(tube, 190, 320));
        await Settle(tube, TubePoke.Laugh);
        foreach (var t in sounds.Timers.ToArray()) t.Fire();
        Assert.Equal(3, sounds.Played.Count);
    });

    [Fact]
    public Task PanicStopsAPokeAndItsLaughsAtOnce() => AvatarTubeTurnTests.Run(async () =>
    {
        using var rig = new AvatarTubeTurnTests.Rig(PokeClips);
        long[] clock = { 100_000 };
        var sounds = Wire(rig, clock);
        await rig.Start();
        var tube = rig.Tube;
        tube.TurnClipSource = () => null;
        tube.UpdateLayout();
        tube.FireAvatarClick(At(tube, 190, 320));
        await Settle(tube, TubePoke.Laugh);
        clock[0] += 1000;
        tube.FireAvatarClick(At(tube, 190, 320));
        await Settle(tube, TubePoke.Tickle);
        Assert.True(tube.PokeLaughPending);
        foreach (var t in sounds.Timers.Where(t => t.Delay.TotalMilliseconds == 350).ToArray()) t.Fire();   // the first laugh is playing
        Assert.Single(sounds.Played);
        var pending = sounds.Timers.ToArray();
        tube.PanicSilence();
        Assert.True(sounds.Stopped >= 1);   // the laugh that played is cut
        Assert.False(tube.PokeLaughPending);
        foreach (var t in pending) t.Fire();   // a timer that still fires plays nothing
        Assert.Single(sounds.Played);
        await Settle(tube, "idle");   // the poke clip is gone, she is back on her rest pose
        Assert.Equal(0, tube.PokeLadder.Combo);
    });

    [Fact]
    public Task WithoutPokeClipsTheClickKeepsTheRandomEmote() => AvatarTubeTurnTests.Run(async () =>
    {
        using var rig = new AvatarTubeTurnTests.Rig(PokeClips);
        long[] clock = { 100_000 };
        Wire(rig, clock);
        await rig.Start();
        var tube = rig.Tube;
        tube.TurnClipSource = () => null;
        tube.PokeClipsAvailable = () => false;   // an older cached look, a pack before the pokes, every other companion
        tube.UpdateLayout();
        clock[0] += 5000;
        tube.FireAvatarClick(At(tube, 190, 140));   // on her head
        await Settle(tube, "giggle");   // the set's click emote, as today
        Assert.Equal(0, tube.PokeLadder.Combo);
    });

    [Fact]
    public Task ADragIsATurnNeverAPoke() => AvatarTubeTurnTests.Run(async () =>
    {
        using var rig = new AvatarTubeTurnTests.Rig(PokeClips);
        long[] clock = { 100_000 };
        Wire(rig, clock);
        await rig.Start();
        var tube = rig.Tube;
        tube.UpdateLayout();
        var head = At(tube, 190, 140);
        Assert.True(tube.TurnPress(head, null));
        await tube.TurnLoaded;
        tube.TurnMove(head + new Point(60, 0));
        tube.TurnEaseAllowed = () => false;
        tube.TurnRelease();
        await Task.Delay(100);
        Assert.Equal(0, tube.PokeLadder.Combo);
        Assert.NotEqual(TubePoke.Pat, tube.RainClip);
        // a press and release on her head with the turn clip is a poke, on the release
        clock[0] += 1000;
        tube.UpdateLayout();   // the clip after the turn is on the other layer: as on screen, it is laid out before the next click
        head = At(tube, 190, 140);
        Assert.True(tube.TurnPress(head, null));
        tube.TurnRelease();
        await Settle(tube, TubePoke.Pat);
    });
}
