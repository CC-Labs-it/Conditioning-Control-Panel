// The dressing smoke (owner 2026-12-14, "when she is dressing up, lets fill the tube with smoke, thick, so it covers
// her changing"): while she changes, her 3D tube fills with thick smoke that hides her, and the smoke clears to show her
// in what she wears now. It rolls in when her dressing room opens, stays thick while the room is open and while the
// look she left it in is baked for the tube (Platform/Avatar3dLookBaker), and clears once the tube plays the clips of
// that look. A room closed with nothing changed, or a look that cannot be baked now (the bake stood down, failed or
// is not running), clears it at once and she keeps the clips she plays (the bake's landing plays the usual reveal).
//
// The smoke was rendered ahead of time in Blender the way the tube's steam and puffs were (ccp-avatar
// build/tube3d/work/smoke): a roll in, a seamless thick loop and a clear, on the tube layers' shared crop, in its own
// layer between her clip and the glass, never hit-tested. Its files are optional: a pack without them keeps the room
// as it was. Under full cover she is also faded out (her clip's outer host), so a pose that reaches past the glass or
// a heel over the floor cap never shows through; she is faded back in as the clear starts, still under the smoke.
//
// Motion: Full plays the three pieces (the hold on the loop, or on its still where the tube's loops may not run);
// Reduced, which Gentle Visuals and the OS animation switch cap the level at, slowly fades a still smoke frame in and
// out (Gentle Visuals only lengthens the fades); Off cuts the same still in and out. Panic, a hidden tube or the 3D
// tube going away end it at once.

using System;
using System.Threading.Tasks;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services.Safety;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.AvatarTube;

public partial class AvatarTubeWindow
{
    /// <summary>The smoke's files, beside the other tube layers in her pack. Any one missing: no smoke.</summary>
    internal static readonly string[] SmokeFiles = { "smoke_in.webp", "smoke_loop.webp", "smoke_out.webp", "still_smoke.png" };

    internal const string SmokeStill = "still_smoke.png";

    /// <summary>The still's fade in and out under Reduced and Gentle (Gentle Visuals may lengthen both).</summary>
    internal const int SmokeFadeInMs = 1200, SmokeFadeOutMs = 1200;

    /// <summary>Her fade under the smoke: out once the cover is full, back in as the clear starts.</summary>
    internal const int SmokeHerOutMs = 250, SmokeHerInMs = 300;

    /// <summary>The longest the clear waits for her new clip to be up after the swap.</summary>
    internal static readonly TimeSpan SmokeReplayWait = TimeSpan.FromSeconds(3);

    /// <summary>How the smoke moves for a tube motion state.</summary>
    internal enum SmokeMotion { Cut, Fade, Shots }

    /// <summary>Motion Off (no one-shots) cuts the still in and out; Reduced (the loops at half speed, where Gentle
    /// Visuals and the OS switch put the level) fades the still; Full plays the roll in, the loop and the clear.</summary>
    internal static SmokeMotion SmokeMotionRule(Tube3dMotionState motion)
        => !motion.OneShots ? SmokeMotion.Cut : motion.Rate < 1 ? SmokeMotion.Fade : SmokeMotion.Shots;

    /// <summary>Schedules the fades' ends (a seam: tests run them by hand).</summary>
    internal Func<Action, TimeSpan, IDisposable> SmokeScheduler { get; set; } = (action, delay) => DispatcherTimer.RunOnce(action, delay);

    /// <summary>Whether her dressing room is down (a seam).</summary>
    internal Func<bool> SmokeRoomOpen { get; set; } = static () => DressingRoomHost.IsOpen;

    /// <summary>Whether the look bake is working on this look now (a seam).</summary>
    internal Func<string, bool> SmokeBakeRunning { get; set; } = static look => Avatar3dLookBaker.Baking == look;

    private Image? _smokeImg;
    private Image SmokeImage => _smokeImg ??= this.FindControl<Image>("ImgTube3dSmoke")!;

    private RainClipPlayer? _smokeShot, _smokeLoop, _smokeNext;
    private IDisposable? _smokeTimer;
    private int _smokeGen;
    private bool _smokeWatching, _smokeClearAfterIn, _smokeClearQueued;
    private Action? _smokeSwapAfterIn;
    private string? _smokeAwait;

    /// <summary>null, "in" (rolling in), "thick" (full cover) or "out" (clearing).</summary>
    internal string? SmokeState { get; private set; }

    /// <summary>The look the smoke waits for while its clips bake, else null.</summary>
    internal string? SmokeWaitingFor => _smokeAwait;

    internal RainClipPlayer? SmokeShotPlayer => _smokeShot;
    internal RainClipPlayer? SmokeLoopPlayer => _smokeLoop;

    /// <summary>The latest smoke load; tests await it.</summary>
    internal Task SmokeSettled { get; private set; } = Task.CompletedTask;

    private void WatchDressingSmoke()
    {
        if (_smokeWatching) return;
        _smokeWatching = true;
        DressingRoomHost.Opened += OnDressingRoomOpenedForSmoke;
        DressingRoomHost.Closed += OnDressingRoomClosedForSmoke;
        Avatar3dLookBaker.ProgressChanged += OnSmokeBakeProgress;
    }

    private void ReleaseDressingSmoke()
    {
        if (_smokeWatching)
        {
            DressingRoomHost.Opened -= OnDressingRoomOpenedForSmoke;
            DressingRoomHost.Closed -= OnDressingRoomClosedForSmoke;
            Avatar3dLookBaker.ProgressChanged -= OnSmokeBakeProgress;
        }
        _smokeWatching = false;
        EndSmokeNow();
    }

    private bool SmokeFilesPresent()
    {
        foreach (var name in SmokeFiles) if (Tube3dFile(name) == null) return false;
        return true;
    }

    /// <summary>Her dressing room opened: the smoke rolls in (3D tube only).</summary>
    internal void OnDressingRoomOpenedForSmoke()
    {
        try
        {
            if (!_t3On || _avatarSetsClosed || !SmokeFilesPresent()) return;
            _smokeAwait = null;
            _smokeClearAfterIn = _smokeClearQueued = false;
            _smokeSwapAfterIn = null;
            if (SmokeState is "in" or "thick") return;
            FinishLookReveal();   // a reveal from the last close ends first (its swap runs)
            if (!IsVisible) { EnterSmokeThick(); return; }   // shown later already covered, no roll in
            StartSmokeIn();
        }
        catch (Exception ex) { Log.Debug("Avatar tube: the dressing smoke did not start ({Error})", ex.Message); }
    }

    /// <summary>The room closed. Panic ends the smoke now; otherwise, once the look watch and the bake have heard the
    /// close, the smoke holds for a bake of her new look or clears.</summary>
    internal void OnDressingRoomClosedForSmoke(string reason)
    {
        if (SmokeState == null) return;
        if (reason == DressingRoomHost.ClosePanic) { EndSmokeNow(); return; }
        Dispatcher.UIThread.Post(AfterRoomClosedForSmoke);
    }

    private void OnSmokeBakeProgress(string? look, double done)
    {
        if (look == null && _smokeAwait != null) Dispatcher.UIThread.Post(AfterRoomClosedForSmoke);   // the bake ended
    }

    /// <summary>The smoke holds while the room is open or her new look bakes; anything else clears it.</summary>
    internal void AfterRoomClosedForSmoke()
    {
        if (SmokeState is null or "out" || _smokeClearQueued || _smokeClearAfterIn) return;
        if (SmokeRoomOpen()) return;
        if (_smokeAwait is { } look && SmokeBakeRunning(look)) return;
        if (_smokeAwait != null) Log.Information("Avatar tube: the smoke clears, her new look is not baking now");
        ClearSmoke();
    }

    /// <summary>The look reveal's door while the smoke covers her: the swap runs under the smoke, and the smoke
    /// clears once her clip of the new look is up. False when there is no smoke to hide the change.</summary>
    internal bool SwapUnderSmoke(Action? swap)
    {
        if (SmokeState is not ("in" or "thick")) return false;
        _smokeAwait = null;
        if (SmokeState == "in") { _smokeSwapAfterIn = swap; _smokeClearAfterIn = true; return true; }
        _ = SwapThenClear(swap);
        return true;
    }

    private async Task SwapThenClear(Action? swap)
    {
        int gen = _smokeGen;
        _smokeClearQueued = true;
        RunSwap(swap);
        var replay = LookReplaySettled;
        if (!replay.IsCompleted)
        {
            try { await Task.WhenAny(replay, Task.Delay(SmokeReplayWait)); }
            catch (Exception ex) { Log.Debug("Avatar tube: her clip under the smoke: {E}", ex.Message); }
        }
        if (gen != _smokeGen) return;
        _smokeClearQueued = false;
        ClearSmoke();
    }

    // ---------------------------------------------------------------- in

    private void StartSmokeIn()
    {
        int gen = ++_smokeGen;
        DisposeSmokePlayers();
        var img = SmokeImage;
        img.Transitions = null; img.Opacity = 1; img.IsVisible = true;
        SmokeState = "in";
        RequestInputShape();
        var motion = Tube3dMotion();
        switch (SmokeMotionRule(motion))
        {
            case SmokeMotion.Cut:
                img.Source = Tube3dBitmap(SmokeStill);
                SmokeCovered(0);
                return;
            case SmokeMotion.Fade:
                img.Source = Tube3dBitmap(SmokeStill);
                img.Opacity = 0;
                int ms = GentleVisuals.RiseMs(GentleVisuals.FadeMs(SmokeFadeInMs));
                img.Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(ms) } };
                img.Opacity = 1;
                _smokeTimer = SmokeScheduler(() => { if (gen == _smokeGen && SmokeState == "in") SmokeCovered(SmokeHerOutMs); }, TimeSpan.FromMilliseconds(ms));
                return;
            default:
                SmokeSettled = PlaySmokeIn(gen, motion);
                return;
        }
    }

    private async Task PlaySmokeIn(int gen, Tube3dMotionState motion)
    {
        var shot = NewTube3dPlayer(SmokeImage, loop: false, 1);
        var next = motion.Loops ? NewTube3dPlayer(SmokeImage, loop: true, motion.Rate) : null;
        _smokeShot = shot; _smokeNext = next;
        shot.Completed += OnSmokeInCompleted;
        try { await Task.WhenAll(LoadTube3d(shot, "smoke_in.webp"), next == null ? Task.CompletedTask : LoadTube3d(next, "smoke_loop.webp")); }
        catch (Exception ex) { Log.Debug("Avatar tube: the smoke's roll in failed to load ({Error})", ex.Message); }
        if (gen != _smokeGen) return;   // ended meanwhile; whoever ended it disposed the players
        if (!shot.IsReady) { EnterSmokeThick(); return; }   // a broken file: straight to full cover
        shot.Reveal();
    }

    private void OnSmokeInCompleted(RainClipPlayer sender)
    {
        if (!ReferenceEquals(sender, _smokeShot)) return;
        _smokeShot = null;
        var next = _smokeNext; _smokeNext = null;
        if (next is { IsReady: true } && Tube3dMotion().Loops && IsVisible)
        {
            _smokeLoop = next;
            next.Reveal();   // loop frame 0 follows the roll in's last frame in the same turn
        }
        else
        {
            next?.Dispose();
            SmokeImage.Source = Tube3dBitmap(SmokeStill);   // the still is the loop's frame 0
        }
        sender.Dispose();
        SmokeCovered(SmokeHerOutMs);
    }

    /// <summary>Full cover: she fades out under it, and a close that came during the roll in clears now.</summary>
    private void SmokeCovered(int herMs)
    {
        SmokeState = "thick";
        SetHerSmokeOpacity(0, herMs);
        if (!_smokeClearAfterIn) return;
        _smokeClearAfterIn = false;
        var swap = _smokeSwapAfterIn; _smokeSwapAfterIn = null;
        if (swap != null) _ = SwapThenClear(swap); else ClearSmoke();
    }

    /// <summary>Straight to full cover, no roll in: the loop from frame 0 (or the still), her faded out at once.</summary>
    private void EnterSmokeThick()
    {
        int gen = ++_smokeGen;
        DisposeSmokePlayers();
        var img = SmokeImage;
        img.Transitions = null; img.Opacity = 1; img.IsVisible = true;
        img.Source = Tube3dBitmap(SmokeStill);
        SmokeState = "thick";
        SetHerSmokeOpacity(0, 0);
        RequestInputShape();
        var motion = Tube3dMotion();
        if (!IsVisible || SmokeMotionRule(motion) != SmokeMotion.Shots || !motion.Loops) return;
        SmokeSettled = StartSmokeLoop(gen, motion.Rate);
    }

    private async Task StartSmokeLoop(int gen, double rate)
    {
        var loop = NewTube3dPlayer(SmokeImage, loop: true, rate);
        try { await LoadTube3d(loop, "smoke_loop.webp"); }
        catch (Exception ex) { Log.Debug("Avatar tube: the smoke loop failed to load ({Error})", ex.Message); }
        if (gen != _smokeGen || !loop.IsReady) { loop.Dispose(); return; }   // the still stays up
        _smokeLoop = loop;
        loop.Reveal();
    }

    // ---------------------------------------------------------------- out

    /// <summary>Starts the clear (or ends at once where nothing may move or nothing shows).</summary>
    internal void ClearSmoke()
    {
        if (SmokeState is null or "out") return;
        _smokeAwait = null;
        if (SmokeState == "in" && _smokeShot != null) { _smokeClearAfterIn = true; return; }   // the roll in lands first
        if (!IsVisible || !_t3On) { EndSmokeNow(); return; }
        var motion = Tube3dMotion();
        var mode = SmokeMotionRule(motion);
        if (mode == SmokeMotion.Cut) { EndSmokeNow(); return; }
        int gen = ++_smokeGen;
        _smokeTimer?.Dispose(); _smokeTimer = null;
        SmokeState = "out";
        if (mode == SmokeMotion.Fade)
        {
            DisposeSmokeShots();
            SetHerSmokeOpacity(1, GentleVisuals.RiseMs(SmokeHerInMs));
            var img = SmokeImage;
            int ms = GentleVisuals.FadeMs(SmokeFadeOutMs);
            img.Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(ms) } };
            img.Opacity = 0;
            _smokeTimer = SmokeScheduler(() => { if (gen == _smokeGen) EndSmokeNow(); }, TimeSpan.FromMilliseconds(ms));
            return;
        }
        SmokeSettled = PlaySmokeOut(gen);
    }

    private async Task PlaySmokeOut(int gen)
    {
        var shot = NewTube3dPlayer(SmokeImage, loop: false, 1);
        _smokeShot = shot;
        shot.Completed += sender => { if (ReferenceEquals(sender, _smokeShot)) EndSmokeNow(); };
        try { await LoadTube3d(shot, "smoke_out.webp"); }
        catch (Exception ex) { Log.Debug("Avatar tube: the smoke's clear failed to load ({Error})", ex.Message); }
        if (gen != _smokeGen) return;
        if (!shot.IsReady) { EndSmokeNow(); return; }
        // the clear starts on loop frame 0: a running loop plays out its turn first, so the smoke never jumps
        if (_smokeLoop is { IsReady: true, IsComplete: false } loop)
        {
            loop.Loop = false;
            loop.Completed += sender => { if (gen == _smokeGen && ReferenceEquals(sender, _smokeLoop)) RevealSmokeOut(shot); };
            return;
        }
        RevealSmokeOut(shot);
    }

    private void RevealSmokeOut(RainClipPlayer shot)
    {
        if (!ReferenceEquals(shot, _smokeShot)) return;
        var loop = _smokeLoop; _smokeLoop = null;
        shot.Reveal();
        loop?.Dispose();
        SetHerSmokeOpacity(1, GentleVisuals.RiseMs(SmokeHerInMs));   // back under the smoke's first, still full frames
    }

    /// <summary>Ends the smoke now: no players, the layer empty and hidden, her fully back.</summary>
    internal void EndSmokeNow()
    {
        ++_smokeGen;
        bool had = SmokeState != null;
        SmokeState = null;
        _smokeAwait = null;
        _smokeClearAfterIn = _smokeClearQueued = false;
        _smokeSwapAfterIn = null;
        _smokeTimer?.Dispose(); _smokeTimer = null;
        DisposeSmokePlayers();
        if (_smokeImg != null || had)
        {
            var img = SmokeImage;
            img.Transitions = null; img.Opacity = 1; img.Source = null; img.IsVisible = false;
        }
        if (had) { SetHerSmokeOpacity(1, 0); RequestInputShape(); }
    }

    // ---------------------------------------------------------------- gates

    /// <summary>The motion gate moved: a piece in flight lands on its end state; the hold follows the new gate.</summary>
    private void OnSmokeMotionChanged()
    {
        if (SmokeState == null) return;
        var motion = Tube3dMotion();
        var mode = SmokeMotionRule(motion);
        if (SmokeState == "out") { if (mode != SmokeMotion.Shots || _smokeShot == null) EndSmokeNow(); return; }
        if (SmokeState == "in" && mode == SmokeMotion.Shots && _smokeShot != null) return;   // its end reads the gate again
        if (SmokeState == "in" && mode == SmokeMotion.Fade && _smokeTimer != null) return;
        bool looping = _smokeLoop != null;
        if (mode == SmokeMotion.Shots && motion.Loops && looping) { _smokeLoop!.Rate = motion.Rate; return; }
        var clearAfter = _smokeClearAfterIn; var swap = _smokeSwapAfterIn;
        EnterSmokeThick();
        if (clearAfter) { _smokeClearAfterIn = true; _smokeSwapAfterIn = swap; SmokeCovered(0); }
    }

    /// <summary>Hidden (fullscreen, dismissed): the players stop and a clear ends; the cover is kept and shows
    /// again, already thick, with the tube.</summary>
    private void OnSmokeVisibility()
    {
        if (SmokeState == null) return;
        if (SmokeState == "out" || (!IsVisible && _smokeClearAfterIn)) { EndSmokeNow(); return; }
        if (!IsVisible) { ++_smokeGen; _smokeTimer?.Dispose(); _smokeTimer = null; DisposeSmokePlayers(); SmokeState = "thick"; return; }
        EnterSmokeThick();
    }

    private void DisposeSmokeShots()
    {
        var shot = _smokeShot; var next = _smokeNext;
        _smokeShot = _smokeNext = null;
        shot?.Dispose(); next?.Dispose();
    }

    private void DisposeSmokePlayers()
    {
        DisposeSmokeShots();
        var loop = _smokeLoop; _smokeLoop = null;
        loop?.Dispose();
    }

    /// <summary>Her clip's outer host (the click squash's): the look reveal fades the inner one, so the two never
    /// fight over one opacity.</summary>
    private void SetHerSmokeOpacity(double to, int ms)
    {
        if (this.FindControl<Grid>("ClickBounceHost") is not { } host) return;
        host.Transitions = ms > 0 ? new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(ms) } } : null;
        host.Opacity = to;
    }
}
