// The look reveal (owner pick 2026-12-10, "a small transition and show what we equip once closed the wardrobe"): when
// the dressing room closes on a new look, the tube answers with a short reveal in its own spirit. With her 3D tube the
// chamber's pipes vent their steam (the one-shot puff layer, detach_puff.webp, which plays over the pipes only) and she
// fades into the chamber's haze and back out of it, the bottom of her fade on the vent's densest frame; on the drawn
// tube she dips out and back in. The reveal has an IN and an OUT, and whatever changes on her (the baked clips of the
// new look, when they exist) changes while she is faded out.
//
// Until her clips for that look are baked the tube keeps the clips it plays and plays no reveal (a reveal that changed
// nothing read as "she reloaded the default", preview bug 4); she says one line in her bubble instead ("Give me a couple
// of minutes to change into that.", owner pick B), and the bake's landing plays the reveal with the swap
// (AvatarTubeWindow.LookBake.cs). Motion Off cuts (the swap
// happens at once, nothing plays), Gentle Visuals only lengthens the dip and runs the puff at the loops' half speed, a
// hidden tube (panic, fullscreen, dismissed) never plays one and finishes one in flight at once, and a detach or attach
// one-shot owns the puff layer: it cuts a reveal in flight.

using System;
using System.Threading.Tasks;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Companion;
using ConditioningControlPanel.Services.Safety;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.AvatarTube;

public partial class AvatarTubeWindow
{
    /// <summary>The puff the reveal plays: the detach one-shot's steam, without the pipes.</summary>
    internal const string LookRevealPuff = "detach_puff.webp";

    /// <summary>The puff's densest frame (measured on her shipped detach_puff.webp: 72 frames at 24 fps, the pipes'
    /// steam peaks at frame 23 and is gone by frame 64). Her fade bottoms out and the swap happens there.</summary>
    internal const int LookRevealPeakFrame = 23, LookRevealPuffFps = 24;

    /// <summary>The drawn tube's dip: out, then back in, before Gentle Visuals lengthens either.</summary>
    internal const int LookDipOutMs = 260, LookDipInMs = 420;

    /// <summary>Schedules the reveal's swap and the dip's way back (a seam: tests run them by hand).</summary>
    internal Func<Action, TimeSpan, IDisposable> LookRevealScheduler { get; set; } = (action, delay) => DispatcherTimer.RunOnce(action, delay);

    /// <summary>The motion level the drawn tube's dip reads (a seam).</summary>
    internal Func<MotionLevel> LookRevealLevel { get; set; } = static () => AmbientFxCanvas.Env.Level;

    private RainClipPlayer? _lookPuffPlayer;
    private IDisposable? _lookRevealTimer;
    private Action? _lookRevealSwap;
    private int _lookRevealGen;
    private bool _lookRevealWatching;

    /// <summary>The reveal's puff player while one plays (the desk proof steps it by hand).</summary>
    internal RainClipPlayer? LookPuffPlayer => _lookPuffPlayer;

    /// <summary>"puff" or "dip" while a reveal plays, else null.</summary>
    internal string? LookRevealPlaying { get; private set; }

    /// <summary>Reveals played so far (tests).</summary>
    internal int LookReveals { get; private set; }

    /// <summary>The latest reveal's load; tests await it.</summary>
    internal Task LookRevealSettled { get; private set; } = Task.CompletedTask;

    /// <summary>True when the tube shows the 3D companion's set (the same rule as her dressing room's door, without
    /// the files): only her look changes are revealed here.</summary>
    internal bool HerSetOnTube()
    {
        try
        {
            bool gateOn = RainGateOn();
            return DressingRoom.DoorOpen(gateOn, gateOn ? V2FolderFor(CoreMods.ActiveModId) : null, ChosenGeneration(CoreMods.ActiveModId), true);
        }
        catch (Exception ex) { Log.Debug("Avatar tube: her set check failed ({Error})", ex.Message); return false; }
    }

    private void WatchLookReveal()
    {
        if (_lookRevealWatching) return;
        _lookRevealWatching = true;
        Avatar3dLookWatch.Start();
        Avatar3dLookWatch.Changed += OnHerLookChanged;
        WatchLookBake();
        WatchDressingSmoke();   // the smoke that covers her while she changes (AvatarTubeWindow.Smoke.cs)
        PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty && !IsVisible) FinishLookReveal(); };
    }

    private void ReleaseLookReveal()
    {
        if (_lookRevealWatching) { Avatar3dLookWatch.Changed -= OnHerLookChanged; ReleaseLookBake(); }
        _lookRevealWatching = false;
        ReleaseDressingSmoke();
        FinishLookReveal();
    }

    /// <summary>She left the room in another look: the reveal with the swap when her clips for it are ready. With no
    /// clips to swap in yet nothing plays (preview bug 4: a reveal that changed nothing read as "she reloaded the
    /// default"); the bake's landing plays the reveal with the swap (<see cref="OnHerLookBaked"/>).</summary>
    internal void OnHerLookChanged(string? look)
    {
        if (_avatarSetsClosed || !HerSetOnTube()) return;
        if ((LookSwapFor ?? BakedLookSwap)(look) is { } swap) { PlayLookReveal(swap); return; }
        // owner pick B (preview bug 4): a look with no baked clips yet gets one line in her bubble, text only
        if (look != null && Avatar3dShipped.Look?.Hash != look)
        {
            if (SmokeState is "in" or "thick") _smokeAwait = look;   // the dressing smoke holds while it bakes
            SayGettingDressed();
        }
    }

    /// <summary>Where the "getting dressed" line goes (a seam: tests catch it; null = her bubble).</summary>
    internal Action<string>? LookDressingSink { get; set; }

    /// <summary>One preset line in her bubble while her clips for the new look bake: the bubble's own rules decide
    /// whether it shows (hidden or muted tube, a game, an AI line up), never in the quiet after a panic, and no
    /// recorded clip goes with it.</summary>
    private void SayGettingDressed()
    {
        if (PanicAftermath.TriggersSilenced()) return;
        var line = Loc.Get("tube_look_dressing_wait");
        if (LookDressingSink is { } sink) sink(line); else Giggle(line);
    }

    /// <summary>
    /// Plays the reveal and runs <paramref name="swap"/> (may be null) at its densest moment. Motion Off, a hidden
    /// tube or a one-shot on the puff layer: the swap runs at once and nothing plays. A reveal in flight finishes first
    /// (its swap runs), so two never stack.
    /// </summary>
    internal void PlayLookReveal(Action? swap)
    {
        FinishLookReveal();
        if (SwapUnderSmoke(swap)) return;   // the dressing smoke hides the change and clears on her new clip
        if (_avatarSetsClosed || !IsVisible) { RunSwap(swap); return; }
        if (_t3On)
        {
            var motion = Tube3dMotion();
            if (!motion.OneShots || _t3Shot != null) { RunSwap(swap); return; }
            LookRevealSettled = PlayLookPuff(swap, motion.Rate);
            return;
        }
        if (LookRevealLevel() == MotionLevel.Off) { RunSwap(swap); return; }
        PlayLookDip(swap);
    }

    private async Task PlayLookPuff(Action? swap, double rate)
    {
        int gen = ++_lookRevealGen;
        LookRevealPlaying = "puff";
        LookReveals++;
        _lookRevealSwap = swap;
        var puff = NewTube3dPlayer(Tube3dPuffImage, loop: false, rate);
        _lookPuffPlayer = puff;
        puff.Completed += sender =>
        {
            if (!ReferenceEquals(sender, _lookPuffPlayer)) return;
            FinishLookReveal();
        };
        try { await LoadTube3d(puff, LookRevealPuff); }
        catch (Exception ex) { Log.Debug("Avatar tube: the reveal's puff failed to load ({Error})", ex.Message); }
        if (gen != _lookRevealGen) return;   // finished meanwhile (hidden, a one-shot, another reveal); its swap ran
        if (!puff.IsReady) { FinishLookReveal(); return; }   // no puff to hide behind: the swap runs now
        puff.Reveal();
        // the steam sits over the pipes only: she fades into the chamber's haze so that her fade bottoms out on the
        // vent's densest frame, changes there, and comes back while the steam thins
        // a one-shot delay to the puff's peak frame, not a frame loop
        double peakMs = TimeSpan.FromSeconds((double)LookRevealPeakFrame / LookRevealPuffFps / (rate > 0 ? rate : 1)).TotalMilliseconds;
        int outMs = GentleVisuals.FadeMs(LookDipOutMs), inMs = GentleVisuals.RiseMs(GentleVisuals.FadeMs(LookDipInMs));
        var host = this.FindControl<Grid>("AvatarBounceHost");
        _lookRevealTimer = LookRevealScheduler(() =>
        {
            if (gen != _lookRevealGen) return;
            FadeHer(host, 0, outMs);
            _lookRevealTimer = LookRevealScheduler(() =>
            {
                if (gen != _lookRevealGen) return;
                RunPendingSwap();
                FadeHer(host, 1, inMs);
            }, TimeSpan.FromMilliseconds(outMs));
        }, TimeSpan.FromMilliseconds(Math.Max(0, peakMs - outMs)));
    }

    private static void FadeHer(Grid? host, double to, int ms)
    {
        if (host == null) return;
        host.Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(ms) } };
        host.Opacity = to;
    }

    private void PlayLookDip(Action? swap)
    {
        if (this.FindControl<Grid>("AvatarBounceHost") is not { } host) { RunSwap(swap); return; }
        int gen = ++_lookRevealGen;
        LookRevealPlaying = "dip";
        LookReveals++;
        _lookRevealSwap = swap;
        int outMs = GentleVisuals.FadeMs(LookDipOutMs), inMs = GentleVisuals.RiseMs(GentleVisuals.FadeMs(LookDipInMs));
        host.Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(outMs) } };
        host.Opacity = 0;
        _lookRevealTimer = LookRevealScheduler(() =>
        {
            if (gen != _lookRevealGen) return;
            RunPendingSwap();
            host.Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(inMs) } };
            host.Opacity = 1;
            _lookRevealTimer = LookRevealScheduler(() => { if (gen == _lookRevealGen) FinishLookReveal(); }, TimeSpan.FromMilliseconds(inMs));
        }, TimeSpan.FromMilliseconds(outMs));
    }

    /// <summary>Ends a reveal in flight at once: its swap runs if it has not, the puff goes, she is fully back.</summary>
    internal void FinishLookReveal()
    {
        ++_lookRevealGen;
        _lookRevealTimer?.Dispose(); _lookRevealTimer = null;
        var puff = _lookPuffPlayer; _lookPuffPlayer = null;
        if (puff != null)
        {
            puff.Dispose();
            if (_t3PuffPlayer == null) Tube3dPuffImage.Source = null;   // a detach's own puff keeps its layer
        }
        if (LookRevealPlaying != null && this.FindControl<Grid>("AvatarBounceHost") is { } host) { host.Transitions = null; host.Opacity = 1; }
        LookRevealPlaying = null;
        RunPendingSwap();
    }

    private void RunPendingSwap()
    {
        var swap = _lookRevealSwap; _lookRevealSwap = null;
        RunSwap(swap);
    }

    private static void RunSwap(Action? swap)
    {
        if (swap == null) return;
        try { swap(); }
        catch (Exception ex) { Log.Warning("Avatar tube: her look swap failed ({Error})", ex.Message); }
    }

    /// <summary>What the reveal swaps for <paramref name="look"/> (a seam; null = <see cref="BakedLookSwap"/>: her baked
    /// clips for that look when they exist, the shipped ones for her start look, else nothing and she keeps hers).</summary>
    internal Func<string?, Action?>? LookSwapFor { get; set; }
}
