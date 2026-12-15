// The 3D tube (owner 2026-12-09, lane TUBE3D-APP): her chamber rendered ahead of time in Blender, played as layers around
// her clips in place of the drawn tube.png / tube2.png. Back to front: the back loop (ImgTube3dBack, in the drawn frame's
// place), her clip (unchanged), the steam loop, the detach / attach puff while it plays, the glass. Every layer shares one
// crop of the drawing's square framing, so the four Images sit on one rect of the 780x1080 design canvas.
//
// It shows only with her set in the V2 slot (the 3D switch on, the slot not Rain's, the pill on 3D), her tube files
// embedded, no mod tube art and no Midnight Glass wanted (owners of that bought skin keep the drawn midnight tube until a
// 3D midnight variant exists). Otherwise nothing here runs and the drawn tube is exactly as before.
//
// The chamber never moves between states, so she keeps the ATTACHED layout in both. A user's detach / attach plays the
// one-shot (pipes reel in or out, a puff of steam) and lands on the other state's loop at frame 0; a move the code makes
// (chaos run, the egg, a restore, a mod change) cuts straight to the other loop. Docked on main's right every layer is
// mirrored about her centre, as the drawn frame is (ApplyTubeArtFlip, AvatarTubeWindow.ArtBounds.cs); her clip is not. The loops follow the motion gates:
// stills with Motion Off or on the CPU path's lighter tier; half speed under Motion Reduced and Gentle Visuals. They keep
// running while the show runs (owner 2026-12-09, see Tube3dMotionRule). One-shots stop only for Motion Off. Hidden
// (panic, fullscreen, dismiss) every player stops.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Companion;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.AvatarTube;

public partial class AvatarTubeWindow
{
    /// <summary>Her tube layers' folder: shipped only inside her encrypted pack (Helpers.Avatar3dShipped), never in git.</summary>
    internal const string Tube3dFolder = Helpers.Avatar3dShipped.TubeFolder;

    /// <summary>Every file the 3D tube needs; a missing one keeps the drawn tube.</summary>
    internal static readonly string[] Tube3dFiles =
    {
        "tube3d.json", "back_attached.webp", "back_detached.webp", "steam.webp", "glass.png",
        "detach_back.webp", "detach_puff.webp", "attach_back.webp", "attach_puff.webp",
        "still_back_attached.png", "still_back_detached.png", "still_steam.png",
    };

    /// <summary>What the loops may do right now. <c>Rate</c> is their speed while they run.</summary>
    internal readonly record struct Tube3dMotionState(bool Loops, double Rate, bool OneShots);

    /// <summary>The motion rule. Loops run only with motion on, the tier allowing ambient motion (not the CPU path's
    /// lighter tier). They keep running while the show is on screen (owner 2026-12-09: the tube is part of what the
    /// show draws, like her clips, so it is not the panel's stand-down); Reduced, which
    /// Gentle Visuals and the OS animation switch cap the level at, plays them at half speed. A one-shot is the user's
    /// own action, so only Motion Off cuts it.
    /// <para>Not <c>Env.AllowAmbientLoops</c> itself: that gate is closed for any level below Full, so the half speed
    /// for Reduced and Gentle could never play. With the level at Full the two agree.</para></summary>
    internal static Tube3dMotionState Tube3dMotionRule(MotionLevel level, bool tierAllowsMotion)
        => new(level != MotionLevel.Off && tierAllowsMotion,
               level == MotionLevel.Reduced ? 0.5 : 1.0,
               level != MotionLevel.Off);

    /// <summary>When the 3D tube replaces the drawing: her set in the V2 slot (switch on, the slot not Rain's, the pill
    /// on 3D, the same rule as her dressing room's door), her tube files present, no mod tube art, no Midnight Glass.</summary>
    internal static bool Tube3dWantedRule(bool gateOn, string? v2Folder, string? generation, bool filesPresent, bool modTube, bool midnight)
        => gateOn && !string.IsNullOrEmpty(v2Folder) && !RainV2Gate.IsRainFolder(v2Folder) && AvatarGenerationRule.IsV2(generation)
           && filesPresent && !modTube && !midnight;

    /// <summary>Where a 3D tube file is, or null when it is missing (a seam: tests point it at a folder of tiny files).
    /// Shipped, that is her encrypted pack (a <c>ccp-avatar3d:///tube/...</c> URI); a build without it has none.</summary>
    internal Func<string, Uri?> Tube3dFile { get; set; } = static name =>
    {
        try { return Helpers.ShippedAsset.ResolveUri($"{Tube3dFolder}/{name}"); }
        catch (Exception ex) { Log.Debug("Avatar tube: 3D tube file {Name} lookup failed ({Error})", name, ex.Message); return null; }
    };

    /// <summary>The motion gate (a seam). Re-read on <c>AmbientFxCanvas.Env.MotionGateChanged</c>.</summary>
    internal Func<Tube3dMotionState> Tube3dMotion { get; set; } = static () => Tube3dMotionRule(
        AmbientFxCanvas.Env.Level, AmbientFxCanvas.Env.AllowAmbientMotion(AmbientFxCanvas.Env.CurrentTier));

    /// <summary>Mod tube art (a seam): a mod's own chamber wins over hers.</summary>
    internal Func<bool> Tube3dModTube { get; set; } = static () => CoreModArt.HasOverride("tube.png") || CoreModArt.HasOverride("tube2.png");

    /// <summary>Midnight Glass bought and switched on (a seam over <see cref="MidnightGlassWanted"/>).</summary>
    internal Func<bool> Tube3dMidnight { get; set; } = MidnightGlassWanted;

    /// <summary>The clock every layer runs on (a seam: tests step it and tick through BeatLoop.StepAll).</summary>
    internal Func<long> Tube3dClock { get; set; } = static () => Environment.TickCount64;

    private Image? _t3BackImg, _t3SteamImg, _t3PuffImg, _t3GlassImg;
    private Image Tube3dBackImage => _t3BackImg ??= this.FindControl<Image>("ImgTube3dBack")!;
    private Image Tube3dSteamImage => _t3SteamImg ??= this.FindControl<Image>("ImgTube3dSteam")!;
    private Image Tube3dPuffImage => _t3PuffImg ??= this.FindControl<Image>("ImgTube3dPuff")!;
    private Image Tube3dGlassImage => _t3GlassImg ??= this.FindControl<Image>("ImgTube3dGlass")!;

    private bool _t3On, _t3Detached, _t3UserToggle, _t3Watching, _t3FlipHeld;
    private string? _t3Shot, _t3BackName;
    private RainClipPlayer? _t3BackPlayer, _t3SteamPlayer, _t3ShotPlayer, _t3PuffPlayer, _t3NextPlayer;
    private int _t3Gen;
    private Task _t3Pending = Task.CompletedTask;
    private readonly Dictionary<string, Bitmap> _t3Bitmaps = new();

    /// <summary>True while the 3D tube replaces the drawing.</summary>
    internal bool Tube3dShowing => _t3On;
    /// <summary>The state the 3D tube shows or is heading to.</summary>
    internal bool Tube3dDetached => _t3Detached;
    /// <summary>"detach" or "attach" while a one-shot plays, else null.</summary>
    internal string? Tube3dOneShot => _t3Shot;
    /// <summary>The file on the back layer: a loop, a one-shot or a still.</summary>
    internal string? Tube3dBackName => _t3BackName;
    internal RainClipPlayer? Tube3dBackPlayer => _t3BackPlayer;
    internal RainClipPlayer? Tube3dSteamPlayer => _t3SteamPlayer;
    internal RainClipPlayer? Tube3dShotPlayer => _t3ShotPlayer;
    internal RainClipPlayer? Tube3dPuffPlayer => _t3PuffPlayer;
    /// <summary>The latest load; tests await it.</summary>
    internal Task Tube3dSettled => _t3Pending;

    private static string Tube3dLoopName(bool detached) => detached ? "back_detached.webp" : "back_attached.webp";
    private static string Tube3dStillName(bool detached) => detached ? "still_back_detached.png" : "still_back_attached.png";

    private void InitTube3d()
    {
        PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) OnTube3dVisibility(); };
    }

    private bool Tube3dWanted()
    {
        try
        {
            // The switch first: while it is off (every user today) nothing below is read, the wallet file included.
            if (!RainGateOn()) return false;
            var v2 = V2FolderFor(CoreMods.ActiveModId);
            var generation = CoreSettings.Current?.AvatarGeneration;
            if (!Tube3dWantedRule(true, v2, generation, true, false, false)) return false;
            bool files = true;
            foreach (var name in Tube3dFiles) if (Tube3dFile(name) == null) { files = false; break; }
            return Tube3dWantedRule(true, v2, generation, files, Tube3dModTube(), Tube3dMidnight());
        }
        catch (Exception ex) { Log.Debug("Avatar tube: 3D tube check failed ({Error})", ex.Message); return false; }
    }

    /// <summary>The pill, the slot or the files changed: re-paint the glass when the 3D tube comes or goes.
    /// Nothing happens (no decode of the drawing) while the answer stays the same.</summary>
    private void SyncTube3d()
    {
        if (Tube3dWanted() == _t3On) return;
        RefreshTubeGlass();
        ApplyTubeLayoutOffsets();
    }

    /// <summary>SetTubeStyle's first step. True while the 3D tube shows, and then the drawn path is skipped.</summary>
    private bool ApplyTube3d(bool detached)
    {
        if (!Tube3dWanted()) { if (_t3On) TearDownTube3d(); return false; }
        if (this.FindControl<AmbientFxCanvas>("TubeMotes") is { } motes) { motes.Stop(); motes.IsVisible = false; }
        _tubeMotesStarted = false;   // the steam takes the motes' place
        _imgTubeFrame.IsVisible = false;
        if (!_t3On)
        {
            _t3On = true;
            _t3Detached = detached;
            if (!_t3Watching) { AmbientFxCanvas.Env.MotionGateChanged += OnTube3dMotionChanged; _t3Watching = true; }
            Tube3dGlassImage.Source = Tube3dBitmap("glass.png");
            foreach (var img in new[] { Tube3dBackImage, Tube3dSteamImage, Tube3dPuffImage, Tube3dGlassImage }) img.IsVisible = true;
            Log.Information("Tube style changed to: 3D ({State})", detached ? "detached" : "attached");
            EnterTube3dState();
            return true;
        }
        if (detached == _t3Detached) { if (_t3Shot == null) ReleaseTube3dFlipHold(); return true; }   // a repaint in place: the layers already show this state
        _t3Detached = detached;
        if (_t3UserToggle && _t3Shot == null && IsVisible && Tube3dMotion().OneShots) _t3Pending = PlayTube3dShot(detached ? "detach" : "attach");
        else EnterTube3dState();   // a code move, a second toggle mid-shot, or Motion Off: a straight cut
        return true;
    }

    /// <summary>Cuts to the current state: its loop from frame 0, or its still when loops may not run or the tube is
    /// hidden. Cancels a one-shot and any load in flight.</summary>
    private void EnterTube3dState()
    {
        int gen = ++_t3Gen;
        _t3Shot = null;
        DisposeTube3dShot();
        ReleaseTube3dFlipHold();   // a detach from a right dock that did not play (or was cut) drops its mirror now
        RequestInputShape();   // a detached window region is cut to the resting chamber again
        var motion = Tube3dMotion();
        if (!IsVisible || !motion.Loops) { ShowTube3dStills(); return; }
        if (Tube3dBackImage.Source == null) SetTube3dStill(Tube3dBackImage, Tube3dStillName(_t3Detached), back: true);
        if (Tube3dSteamImage.Source == null) SetTube3dStill(Tube3dSteamImage, "still_steam.png", back: false);
        _t3Pending = StartTube3dLoops(gen, motion.Rate);
    }

    private async Task StartTube3dLoops(int gen, double rate)
    {
        string name = Tube3dLoopName(_t3Detached);
        var back = NewTube3dPlayer(Tube3dBackImage, loop: true, rate);
        var steam = _t3SteamPlayer is { IsReady: true } ? null : NewTube3dPlayer(Tube3dSteamImage, loop: true, rate);
        if (_t3SteamPlayer != null) _t3SteamPlayer.Rate = rate;
        try { await Task.WhenAll(LoadTube3d(back, name), steam == null ? Task.CompletedTask : LoadTube3d(steam, "steam.webp")); }
        catch (Exception ex) { Log.Debug("Avatar tube: 3D loops failed to load ({Error})", ex.Message); }
        if (gen != _t3Gen) { back.Dispose(); steam?.Dispose(); return; }
        if (back.IsReady) { var old = _t3BackPlayer; _t3BackPlayer = back; _t3BackName = name; back.Reveal(); if (!ReferenceEquals(old, back)) old?.Dispose(); }
        else back.Dispose();   // the still stays up
        if (steam != null)
        {
            if (steam.IsReady) { var old = _t3SteamPlayer; _t3SteamPlayer = steam; steam.Reveal(); old?.Dispose(); }
            else steam.Dispose();
        }
    }

    /// <summary>A user's detach or attach: the one-shot's back and puff start together on frame 0 (the start state's
    /// loop frame 0), the end state's loop waits loaded and held, and the one-shot's end reveals it at frame 0.</summary>
    private async Task PlayTube3dShot(string kind)
    {
        int gen = ++_t3Gen;
        DisposeTube3dShot();
        _t3Shot = kind;
        var motion = Tube3dMotion();
        var shot = NewTube3dPlayer(Tube3dBackImage, loop: false, 1);
        var puff = NewTube3dPlayer(Tube3dPuffImage, loop: false, 1);
        var next = motion.Loops ? NewTube3dPlayer(Tube3dBackImage, loop: true, motion.Rate) : null;
        _t3ShotPlayer = shot; _t3PuffPlayer = puff; _t3NextPlayer = next;
        shot.Completed += OnTube3dShotCompleted;
        puff.Completed += sender => { if (ReferenceEquals(sender, _t3PuffPlayer)) { _t3PuffPlayer = null; sender.Dispose(); RequestInputShape(); } };
        try
        {
            await Task.WhenAll(LoadTube3d(shot, kind + "_back.webp"), LoadTube3d(puff, kind + "_puff.webp"),
                next == null ? Task.CompletedTask : LoadTube3d(next, Tube3dLoopName(_t3Detached)));
        }
        catch (Exception ex) { Log.Debug("Avatar tube: 3D one-shot failed to load ({Error})", ex.Message); }
        if (gen != _t3Gen) return;   // cut by a second toggle, a code move, panic or a hide; those disposed the players
        if (!shot.IsReady) { EnterTube3dState(); return; }   // a broken file cuts
        var oldBack = _t3BackPlayer; _t3BackPlayer = null;
        _t3BackName = kind + "_back.webp";
        shot.Reveal();
        if (puff.IsReady) puff.Reveal(); else { _t3PuffPlayer = null; puff.Dispose(); }
        oldBack?.Dispose();
        if (_t3SteamPlayer != null) _t3SteamPlayer.Rate = motion.Rate;
    }

    private void OnTube3dShotCompleted(RainClipPlayer sender)
    {
        if (!ReferenceEquals(sender, _t3ShotPlayer)) return;
        _t3Shot = null;
        _t3ShotPlayer = null;
        ReleaseTube3dFlipHold();   // landed free: the detached tube reads unmirrored, as WPF's does
        RequestInputShape();   // landed: the detached window region is cut to the resting chamber
        var next = _t3NextPlayer; _t3NextPlayer = null;
        var motion = Tube3dMotion();
        if (next is { IsReady: true } && motion.Loops && IsVisible)
        {
            next.Rate = motion.Rate;
            _t3BackPlayer = next; _t3BackName = Tube3dLoopName(_t3Detached);
            next.Reveal();   // frame 0 of the end state's loop, put up in the same turn the one-shot ends
            sender.Dispose();
            return;
        }
        next?.Dispose();
        // Loops closed, or the loop not loaded yet: the end state's still, then its loop when that may run.
        SetTube3dStill(Tube3dBackImage, Tube3dStillName(_t3Detached), back: true);
        sender.Dispose();
        if (motion.Loops && IsVisible) _t3Pending = StartTube3dLoops(++_t3Gen, motion.Rate);
    }

    private RainClipPlayer NewTube3dPlayer(Image target, bool loop, double rate)
    {
        var player = new RainClipPlayer(target) { Loop = loop, Rate = rate, Held = true, Now = Tube3dClock };
        player.Pause();   // held and paused until Reveal, so two layers start on one frame
        return player;
    }

    private Task LoadTube3d(RainClipPlayer player, string name)
        => Tube3dFile(name) is { } uri ? player.Load(uri) : Task.CompletedTask;

    private void ShowTube3dStills()
    {
        SetTube3dStill(Tube3dBackImage, Tube3dStillName(_t3Detached), back: true);
        SetTube3dStill(Tube3dSteamImage, "still_steam.png", back: false);
        Tube3dPuffImage.Source = null;
        StopTube3dPlayers();
    }

    private void SetTube3dStill(Image target, string name, bool back)
    {
        target.Source = Tube3dBitmap(name);
        if (back) _t3BackName = name;
    }

    /// <summary>The one-shot's players and the held loop behind them, disposed. The back layer keeps whatever it shows.</summary>
    private void DisposeTube3dShot()
    {
        FinishLookReveal();   // the look reveal's puff shares the puff layer: a cut or a one-shot ends it first
        var shot = _t3ShotPlayer; var puff = _t3PuffPlayer; var next = _t3NextPlayer;
        _t3ShotPlayer = _t3PuffPlayer = _t3NextPlayer = null;
        // A one-shot on the back layer would leave it empty when it stops: the end state's still goes up first.
        if (_t3BackName is "detach_back.webp" or "attach_back.webp") SetTube3dStill(Tube3dBackImage, Tube3dStillName(_t3Detached), back: true);
        shot?.Dispose(); puff?.Dispose(); next?.Dispose();
        Tube3dPuffImage.Source = null;
    }

    private void StopTube3dPlayers()
    {
        DisposeTube3dShot();
        var back = _t3BackPlayer; var steam = _t3SteamPlayer;
        _t3BackPlayer = _t3SteamPlayer = null;
        back?.Dispose(); steam?.Dispose();   // a still is the Source by now, so Stop leaves the layer as it is
    }

    private Bitmap? Tube3dBitmap(string name)
    {
        if (_t3Bitmaps.TryGetValue(name, out var known)) return known;
        try
        {
            if (Tube3dFile(name) is not { } uri) return null;
            using var stream = Helpers.Avatar3dShipped.OpenMedia(uri);
            var bitmap = new Bitmap(stream);
            _t3Bitmaps[name] = bitmap;
            return bitmap;
        }
        catch (Exception ex) { Log.Debug("Avatar tube: 3D tube picture {Name} failed ({Error})", name, ex.Message); return null; }
    }

    private void OnTube3dMotionChanged()
    {
        if (!_t3On || _avatarSetsClosed) return;
        OnSmokeMotionChanged();   // the dressing smoke follows the same gate (AvatarTubeWindow.Smoke.cs)
        var motion = Tube3dMotion();
        if (_t3Shot != null) { if (!motion.OneShots) EnterTube3dState(); return; }   // otherwise its end reads the gate again
        bool running = _t3BackPlayer != null;
        if (motion.Loops && running)
        {
            _t3BackPlayer!.Rate = motion.Rate;
            if (_t3SteamPlayer != null) _t3SteamPlayer.Rate = motion.Rate;
            return;
        }
        if (!motion.Loops && !running && _t3Pending.IsCompleted) return;
        EnterTube3dState();
    }

    private void OnTube3dVisibility()
    {
        if (!_t3On || _avatarSetsClosed) return;
        EnterTube3dState();   // hidden: stills and no players; shown: the loop again from frame 0
        OnSmokeVisibility();
    }

    /// <summary>Panic: a one-shot in flight cuts to its end state (the window hides as before, which stops the rest).</summary>
    private void CutTube3dShot()
    {
        if (_t3On && _t3Shot != null) EnterTube3dState();
    }

    /// <summary>Back to the drawing: every player stopped, the layers hidden and emptied, the drawn frame visible.</summary>
    private void TearDownTube3d()
    {
        _t3On = false;
        ++_t3Gen;
        _t3Shot = null;
        EndSmokeNow();   // the dressing smoke goes with the 3D tube
        StopTube3dPlayers();
        ReleaseTube3dFlipHold();
        foreach (var img in new[] { Tube3dBackImage, Tube3dSteamImage, Tube3dPuffImage, Tube3dGlassImage }) { img.Source = null; img.IsVisible = false; }
        _t3BackName = null;
        foreach (var bitmap in _t3Bitmaps.Values) bitmap.Dispose();
        _t3Bitmaps.Clear();
        if (_t3Watching) { AmbientFxCanvas.Env.MotionGateChanged -= OnTube3dMotionChanged; _t3Watching = false; }
        _imgTubeFrame.IsVisible = true;
        Log.Information("Avatar tube: 3D tube off, the drawn tube is back");
    }

    private void ReleaseTube3d()
    {
        if (_t3On) TearDownTube3d();
        if (_t3Watching) { AmbientFxCanvas.Env.MotionGateChanged -= OnTube3dMotionChanged; _t3Watching = false; }
    }

    /// <summary>The 3D tube's solid pixels for the input shape: the current state's back still and the glass, on the
    /// back layer's box. The chamber is the attached one in both states, so a detached tube's empty corners pass
    /// clicks through and the body takes them. Mirrored on a right dock, as the layers are drawn (the box comes through
    /// their transform, the mask runs are reflected inside it).</summary>
    private void AddTube3dShape(List<PixelRect> rects, double s)
    {
        if (!_t3On || !Tube3dBackImage.IsVisible || WindowBox(Tube3dBackImage, s) is not { } dest) return;
        bool any = false;
        foreach (var name in new[] { Tube3dStillName(_t3Detached), "glass.png" })
            if (Tube3dBitmap(name) is { } art && TubeArtMask.For(art) is { } mask) { TubeInputShape.AddArt(rects, mask, dest, IsTube3dArtFlipped); any = true; }
        if (!any) TubeInputShape.AddBox(rects, dest);
    }

    /// <summary>True for the 3D layers, which the input shape reads through <see cref="AddTube3dShape"/>, not as boxes.</summary>
    private bool IsTube3dLayer(Control child)
        => ReferenceEquals(child, Tube3dBackImage) || ReferenceEquals(child, Tube3dSteamImage)
           || ReferenceEquals(child, Tube3dPuffImage) || ReferenceEquals(child, Tube3dGlassImage) || ReferenceEquals(child, SmokeImage);
}
