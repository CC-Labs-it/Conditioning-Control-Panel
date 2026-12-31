// Turn her in the tube (owner 2026-12-15: "i wanna be able to rotate the avatar in the tube like i do in the dressing
// room"). She is baked clips here, not live 3D, so her set carries one more clip, "turn": her rest pose turned a full
// circle in even steps (Assets/web/dressing/bake, TURN in tube/performances.js), frame 0 the picture every clip starts and
// ends on. A sideways drag on her scrubs it under the hand; letting go brings her round to the front the short way with a
// soft ease, and idle resumes on the shared rest frame. Under Motion Reduced, Motion Off and Gentle Visuals the drag stays
// and the ease goes: she fades back to the front instead.
//
// A press on her used to fire the click at once. With a turn clip it fires on the release instead, unchanged in every
// effect (glow, bounce, emote, bark, double click chat, 50 clicks), and only when the pointer did not move past
// TurnThresholdDip; a drag never clicks. While she can turn, a drag on HER turns her and no longer moves a detached tube
// (the glass and the shell still do). A set without the clip (Rain, the classic avatars, an older baked look, a pack built
// before the clip) never turns: the press clicks at once, as before.
//
// Nothing reacts to the turn itself. She keeps talking through it (voice and bubble); a clip a line or reaction asks for
// while she turns waits for the release (the latest one wins). Panic, a hide and a set change end a turn at once.

using System;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Companion;
using ConditioningControlPanel.Services.Safety;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.AvatarTube;

public partial class AvatarTubeWindow
{
    /// <summary>The turntable clip's name in her set.</summary>
    internal const string TurnClip = "turn";

    /// <summary>DIP the pointer must travel sideways (and more sideways than up or down) before a press is a turn.</summary>
    internal const double TurnThresholdDip = 6;

    /// <summary>One full turn takes a drag of this many of her standing heights, as the dressing room's turn does.</summary>
    internal const double TurnHeightsPerTurn = 2;

    /// <summary>Her standing height as a share of the clip's canvas (475 of 618 px).</summary>
    internal const double TurnStandingShare = 475.0 / 618.0;

    /// <summary>The turn layer's fade in and out (Gentle Visuals only lengthens it).</summary>
    internal const int TurnFadeMs = 120;

    /// <summary>How long the decoded frames stay after the last turn or hover.</summary>
    internal static readonly TimeSpan TurnKeep = TimeSpan.FromSeconds(60);

    internal enum TurnPhase { None, Pressed, Turning, Returning }

    private TurnPhase _turnPhase;
    private Point _turnPressAt;
    private double _turnAngle, _turnGrabAngle, _turnGrabX;
    private bool _turnClickVoid, _turnPressInReturn;
    private IPointer? _turnPointer;
    private TurnTablePlayer? _turn;
    private Uri? _turnSource;
    private System.Threading.Tasks.Task? _turnLoading;
    private string? _turnDeferred;
    private int _turnGen;
    private bool _turnLayerUp;
    private BeatLoop? _turnEase;
    private double _turnEaseFrom, _turnEaseTo, _turnEaseMs;
    private IDisposable? _turnFadeDone, _turnKeepTimer;
    private Image? _turnImg;

    /// <summary>The layer the turn shows on (above both clip layers).</summary>
    private Image TurnImage => _turnImg ??= this.FindControl<Image>("ImgAvatarTurn")!;

    /// <summary>Where her turn clip is for the look she wears, or null when she cannot turn (a seam: tests point it at a
    /// small file).</summary>
    internal Func<Uri?> TurnClipSource { get; set; } = static () => null;

    /// <summary>Whether the release may ease her back (a seam): only at Motion Full, never under Gentle Visuals.</summary>
    internal Func<bool> TurnEaseAllowed { get; set; } = static () => AmbientFxCanvas.Env.Level == MotionLevel.Full && !GentleVisuals.On;

    /// <summary>Runs work after a delay on the UI thread (a seam: tests fire it by hand).</summary>
    internal Func<Action, TimeSpan, IDisposable> TurnScheduler { get; set; } = static (work, delay) => DispatcherTimer.RunOnce(work, delay);

    internal TurnPhase TurnState => _turnPhase;
    internal double TurnAngle => _turnAngle;
    internal TurnTablePlayer? TurnPlayer => _turn;
    internal System.Threading.Tasks.Task TurnLoaded => _turnLoading ?? System.Threading.Tasks.Task.CompletedTask;
    internal bool TurnLayerShowing => _turnLayerUp;
    internal string? TurnDeferredClip => _turnDeferred;

    /// <summary>Her shipped set's turn clip, or the worn look's own: a baked look whose pack has no turn clip (baked before
    /// the clip existed) never borrows the start look's, so she simply does not turn.</summary>
    private Uri? HerTurnClip()
    {
        if (_rainMap == null || _rainFolder != Avatar3dShipped.EmotesFolder) return null;
        if (Avatar3dShipped.Look is { } look && !look.Pack.Has(Avatar3dPack.EmotesPrefix + TurnClip + ".webp")) return null;
        try { return ShippedAsset.ResolveUri($"{_rainFolder}/{TurnClip}.webp"); }
        catch (Exception ex) { Log.Debug("Avatar tube: turn clip lookup failed ({Error})", ex.Message); return null; }
    }

    /// <summary>She can turn now: her clips play, the tube shows, and her set has the turn clip.</summary>
    private bool CanTurn() => _rainMap != null && !_avatarSetsClosed && IsVisible && !IsPortraitMode && TurnClipSource() != null;

    private void InitTurn()
    {
        TurnClipSource = HerTurnClip;
        InitPokes();
        _avatarBorder.PointerMoved += (_, e) => { if (ReferenceEquals(e.Pointer, _turnPointer)) TurnMove(e.GetPosition(this)); };
        _avatarBorder.PointerReleased += (_, e) => { if (ReferenceEquals(e.Pointer, _turnPointer)) TurnRelease(); };
        _avatarBorder.PointerCaptureLost += (_, e) => { if (ReferenceEquals(e.Pointer, _turnPointer)) TurnCaptureLost(); };
        _avatarBorder.PointerEntered += (_, _) => PrepareTurn();   // decoded ahead, before the first drag
    }

    /// <summary>A left press on her. True when it belongs to the turn (the click waits for the release); false when she
    /// cannot turn and the click fires at once, as before.</summary>
    internal bool TurnPress(Point at, IPointer? pointer)
    {
        if (!CanTurn()) return false;
        PrepareTurn();
        _turnPressInReturn = _turnPhase == TurnPhase.Returning;
        StopTurnEase();
        _turnPhase = TurnPhase.Pressed;
        _turnPressAt = at;
        _turnClickVoid = false;
        _turnPointer = pointer;
        try { pointer?.Capture(_avatarBorder); } catch (Exception ex) { Log.Debug("Avatar tube: turn capture failed ({Error})", ex.Message); }
        return true;
    }

    /// <summary>The pointer moved while pressed on her.</summary>
    internal void TurnMove(Point at)
    {
        if (_turnPhase == TurnPhase.Pressed)
        {
            double dx = at.X - _turnPressAt.X, dy = at.Y - _turnPressAt.Y;
            if (Math.Abs(dx) >= TurnThresholdDip && Math.Abs(dx) >= Math.Abs(dy))
            {
                _turnPhase = TurnPhase.Turning;
                _turnGrabX = at.X;
                _turnGrabAngle = _turnAngle;
                ShowTurnLayer();
                return;
            }
            if (Math.Abs(dy) >= 2 * TurnThresholdDip) _turnClickVoid = true;   // an up or down drag: no turn and no click
            return;
        }
        if (_turnPhase != TurnPhase.Turning) return;
        _turnAngle = _turnGrabAngle + (at.X - _turnGrabX) * TurnDegreesPerDip();
        ShowTurnAngle();
    }

    /// <summary>The button came up.</summary>
    internal void TurnRelease()
    {
        var phase = _turnPhase;
        ReleaseTurnPointer();
        if (phase == TurnPhase.Pressed)
        {
            bool inReturn = _turnPressInReturn;
            _turnPhase = TurnPhase.None;
            // a click on her mid-return: the return goes on from where it stopped, first, so the clip the click asks for
            // waits for her to face the front instead of being replaced there
            if (inReturn) LetGoOfTurn();
            if (!_turnClickVoid) FireAvatarClick(_turnPressAt);
            return;
        }
        if (phase == TurnPhase.Turning) LetGoOfTurn();
    }

    private void TurnCaptureLost()
    {
        if (_turnPhase == TurnPhase.Pressed) { _turnPhase = TurnPhase.None; _turnPointer = null; if (_turnPressInReturn) LetGoOfTurn(); return; }
        if (_turnPhase == TurnPhase.Turning) { _turnPointer = null; LetGoOfTurn(); }
    }

    /// <summary>Today's click on her, as the press used to fire it; with her poke clips the reaction is the poke's
    /// (AvatarTubeWindow.Poke.cs) instead of the random click emote.</summary>
    internal void FireAvatarClick(Point at)
    {
        CoreBark.NotifyAvatarClicked();
        if (!PokeAt(at)) RainClickEmote();
        HandleAvatarClick();
    }

    private void ReleaseTurnPointer()
    {
        var p = _turnPointer;
        _turnPointer = null;
        try { if (p?.Captured != null && ReferenceEquals(p.Captured, _avatarBorder)) p.Capture(null); } catch { }
    }

    /// <summary>Degrees of turn per DIP of drag: one full turn over <see cref="TurnHeightsPerTurn"/> of her drawn heights.</summary>
    internal double TurnDegreesPerDip()
    {
        double h = this.FindControl<Image>(RainActiveImageName)?.Bounds.Height ?? 0;
        if (!(h > 0)) h = 306;
        double her = h * TurnStandingShare * Math.Max(0.1, _portraitLayoutScale);
        return 360.0 / (TurnHeightsPerTurn * her);
    }

    /// <summary>The frame of a <paramref name="frames"/>-step turn closest to <paramref name="degrees"/>.</summary>
    internal static int TurnFrameFor(double degrees, int frames)
    {
        if (frames <= 0 || double.IsNaN(degrees) || double.IsInfinity(degrees)) return 0;
        int i = (int)Math.Round(degrees / 360.0 * frames);
        return ((i % frames) + frames) % frames;
    }

    /// <summary>Where a return ends: the front nearest to <paramref name="degrees"/>, so she comes round the short way.</summary>
    internal static double TurnHome(double degrees) => Math.Round(degrees / 360.0) * 360.0;

    /// <summary>How long a return of <paramref name="degrees"/> takes (a quarter turn about 0.4 s, a half turn 0.6 s).</summary>
    internal static double TurnReturnMs(double degrees) => Math.Clamp(200 + 400 * Math.Abs(degrees) / 180.0, 200, 600);

    /// <summary>The soft ease of the return (cubic ease-out, 0 to 1).</summary>
    internal static double TurnEaseOut(double t) { t = Math.Clamp(t, 0, 1); return 1 - Math.Pow(1 - t, 3); }

    // ---- frames

    /// <summary>Decodes her turn clip ahead (on hover or a press), or drops it when she cannot turn or wears another look.</summary>
    internal void PrepareTurn()
    {
        var source = _rainMap != null && !_avatarSetsClosed ? TurnClipSource() : null;
        KeepTurnFrames();
        if (source == null) { if (_turnPhase == TurnPhase.None && !_turnLayerUp) DropTurnFrames(); return; }
        if (source == _turnSource && (_turn != null || _turnLoading is { IsCompleted: false })) return;
        if (_turnPhase == TurnPhase.None && !_turnLayerUp) { _turn?.Dispose(); _turn = null; }
        _turnSource = source;
        _turnLoading = LoadTurnFrames(source);
    }

    private async System.Threading.Tasks.Task LoadTurnFrames(Uri source)
    {
        TurnTablePlayer? player = null;
        try { player = await TurnTablePlayer.LoadAsync(TurnImage, source); }
        catch (Exception ex) { Log.Debug("Avatar tube: turn clip did not load ({Error})", ex.Message); }
        if (source != _turnSource || _avatarSetsClosed) { player?.Dispose(); return; }
        if (player == null) { _turnSource = null; return; }
        if (_turn != null && !ReferenceEquals(_turn, player)) { if (_turnLayerUp) _turn.Hide(); _turn.Dispose(); }
        _turn = player;
        Log.Debug("Avatar tube: turn clip ready, {Frames} frames, {MB:F1} MB, decoded in {Ms:F0} ms", player.FrameCount, player.Bytes / 1e6, player.DecodeMs);
        if (_turnPhase == TurnPhase.Turning) { if (_turnLayerUp) ShowTurnAngle(); else ShowTurnLayer(); }
    }

    /// <summary>The decoded frames stay while she is turned or hovered; a minute after the last of those they go.</summary>
    private void KeepTurnFrames()
    {
        _turnKeepTimer?.Dispose();
        _turnKeepTimer = TurnScheduler(() =>
        {
            _turnKeepTimer = null;
            if (_turnPhase == TurnPhase.None && !_turnLayerUp) DropTurnFrames();
            else KeepTurnFrames();
        }, TurnKeep);
    }

    private void DropTurnFrames()
    {
        _turn?.Dispose(); _turn = null;
        _turnSource = null; _turnLoading = null;
    }

    // ---- layers

    private Image[] ClipLayers() => new[] { this.FindControl<Image>("ImgAvatarAnimated")!, this.FindControl<Image>("ImgAvatarAnimatedB")! };

    /// <summary>The turn layer fades in over her clip, which holds still underneath and fades out (no gap in her
    /// outline: a side view is narrower than the pose under it).</summary>
    private void ShowTurnLayer()
    {
        if (_turn == null) return;   // still decoding: LoadTurnFrames puts it up when ready
        ++_turnGen;
        _turnFadeDone?.Dispose(); _turnFadeDone = null;
        RainActivePlayer?.Pause();
        var img = TurnImage;
        img.Tag = TurnClip;
        if (!_turnLayerUp) ApplyTubeLayoutOffsets();   // the same scale and feet as her clips
        _turnLayerUp = true;
        ShowTurnAngle();
        var fade = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(GentleVisuals.FadeMs(TurnFadeMs)) } };
        img.Transitions = fade;
        img.IsVisible = true;
        img.Opacity = 1;
        foreach (var layer in ClipLayers()) { layer.Transitions = fade; layer.Opacity = 0; }
    }

    private void ShowTurnAngle()
    {
        if (_turn == null || !_turnLayerUp) return;
        _turn.Show(TurnFrameFor(_turnAngle, _turn.FrameCount));
    }

    /// <summary>The button is up: the soft ease home, or straight to the front's fade where the ease is off.</summary>
    private void LetGoOfTurn()
    {
        _turnPhase = TurnPhase.None;
        if (!_turnLayerUp)
        {
            // let go before the frames were ready: her clip never stopped; only a clip that waited is played
            _turnAngle = 0;
            if (_turnDeferred is { } waited) { _turnDeferred = null; _ = PlayRainClip(waited); }
            return;
        }
        double home = TurnHome(_turnAngle);
        if (!TurnEaseAllowed() || Math.Abs(home - _turnAngle) < 0.01) { _turnAngle = home; FinishTurn(); return; }
        _turnPhase = TurnPhase.Returning;
        _turnEaseFrom = _turnAngle; _turnEaseTo = home; _turnEaseMs = TurnReturnMs(home - _turnAngle);
        StopTurnEase();
        _turnEase = new BeatLoop(TurnImage, seconds => StepTurnReturn(seconds * 1000), TimeSpan.FromSeconds(1.0 / 60)) { OnParked = () => { if (_turnPhase == TurnPhase.Returning) CancelTurn(); } };
        _turnEase.Start();
    }

    /// <summary>One step of the return, <paramref name="ms"/> after it began.</summary>
    internal void StepTurnReturn(double ms)
    {
        if (_turnPhase != TurnPhase.Returning) return;
        double k = TurnEaseOut(ms / _turnEaseMs);
        _turnAngle = _turnEaseFrom + (_turnEaseTo - _turnEaseFrom) * k;
        ShowTurnAngle();
        if (ms < _turnEaseMs) return;
        StopTurnEase();
        _turnPhase = TurnPhase.None;
        FinishTurn();
    }

    private void StopTurnEase() { _turnEase?.Stop(); _turnEase = null; }

    /// <summary>Back at the front (or let go without the ease): the clip that waited, else an idle, starts under the turn
    /// layer on the shared rest frame, then the turn layer fades off it.</summary>
    private async void FinishTurn()
    {
        _turnAngle = 0;
        int gen = ++_turnGen;
        var clip = _turnDeferred ?? PickRainIdle();
        _turnDeferred = null;
        var before = RainActivePlayer;
        try { await PlayRainClip(clip); }
        catch (Exception ex) { Log.Debug("Avatar tube: clip after the turn failed ({Error})", ex.Message); }
        if (gen != _turnGen || _turnPhase != TurnPhase.None) return;   // turned again meanwhile, or cancelled
        if (ReferenceEquals(RainActivePlayer, before) || RainActivePlayer is not { IsReady: true })
        {
            // nothing new came up: the clip she held while turning goes on
            RestoreClipLayers();
            before?.Resume();
        }
        FadeOffTurnLayer(gen);
        KeepTurnFrames();
    }

    private void FadeOffTurnLayer(int gen)
    {
        var img = TurnImage;
        int ms = GentleVisuals.FadeMs(TurnFadeMs);
        img.Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(ms) } };
        img.Opacity = 0;
        _turnFadeDone?.Dispose();
        _turnFadeDone = TurnScheduler(() => { _turnFadeDone = null; if (gen == _turnGen && _turnPhase == TurnPhase.None) HideTurnLayer(); }, TimeSpan.FromMilliseconds(ms + 20));
    }

    private void HideTurnLayer()
    {
        var img = TurnImage;
        img.Transitions = null;
        img.Opacity = 0;
        img.IsVisible = false;
        _turn?.Hide();
        _turnLayerUp = false;
    }

    private void RestoreClipLayers()
    {
        var layers = ClipLayers();
        for (int i = 0; i < layers.Length; i++) { layers[i].Transitions = null; layers[i].Opacity = i == _rainLayer ? 1 : 0; }
    }

    /// <summary>Ends a turn at once (panic, a hide, a set change, a close): no ease, no fade, the clip she held comes
    /// back, nothing waiting is played.</summary>
    internal void CancelTurn()
    {
        bool layer = _turnLayerUp, busy = _turnPhase != TurnPhase.None;
        StopTurnEase();
        ReleaseTurnPointer();
        _turnPhase = TurnPhase.None;
        _turnDeferred = null;
        _turnAngle = 0;
        ++_turnGen;
        _turnFadeDone?.Dispose(); _turnFadeDone = null;
        if (layer) { HideTurnLayer(); RestoreClipLayers(); }
        if ((layer || busy) && IsVisible) RainActivePlayer?.Resume();
    }

    /// <summary>A clip asked for while she turns waits for the release (PlayRainClip). True when it was held.</summary>
    private bool HoldClipForTurn(string clip)
    {
        if (_turnPhase is not (TurnPhase.Turning or TurnPhase.Returning)) return false;   // a plain press, or the turn's own end
        _turnDeferred = clip;
        return true;
    }
}
