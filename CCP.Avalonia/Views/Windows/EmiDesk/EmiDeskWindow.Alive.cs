using System;
using System.Threading;
using Avalonia;
using Avalonia.Threading;
using Avalonia.Input;
using Avalonia.Interactivity;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.EmiDesk;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;

public partial class EmiDeskWindow
{
    private static readonly Random AliveRng = new();
    private DispatcherTimer? _gazeTimer;
    /// <summary>The desktop cursor a new desk's gaze reads (Win32 on Windows, X11 elsewhere). The Avalonia test
    /// assembly sets it to "no pointer": the runner's real cursor parked over a headless desk started an approach
    /// perk, a chain that kept the glass shut and was still live after the QA chord (Windows CI shard 0).</summary>
    internal static Func<PixelPoint?> OsPointer = () => OperatingSystem.IsWindows()
        ? Win32Overlay.CursorPosition() : X11Pointer.Read()?.At;
    internal Func<PixelPoint?> AlivePointer = () => OsPointer();
    internal Func<DateTime> AliveUtcNow = () => DateTime.UtcNow;
    internal double AliveGazeX => _gazeShift.X;
    internal double AliveGazeY => _gazeShift.Y;
    internal bool? AliveWaylandOverride, AliveX11Override;
    internal Func<bool>? PropBeatOverride;
    internal Func<EmiFidget>? FidgetPickOverride;
    internal DateTime FidgetDue = DateTime.MaxValue, StretchDue = DateTime.MaxValue;
    internal Func<(PixelPoint At, bool OverWindow)?> AliveXPointer = () =>
    {
        var result = X11Pointer.Read(out bool overWindow);
        return result is null ? null : (result.Value.At, overWindow);
    };
    private Point? _surfacePointer;
    private double _gazeNudgeX, _gazeNudgeY;
    private DateTime _gazeNudgeUntil = DateTime.MinValue;
    private Point _aliveLastCursor;
    private DateTime _aliveLastTick = DateTime.MinValue;
    private bool _apInside;
    private DateTime _apCoolUntil = DateTime.MinValue;
    private DateTime _lingerFrom = DateTime.MinValue;
    private int _lingerStage;
    private int _lingerPets0;
    private DateTime _lastPokeAt = DateTime.MinValue;
    private readonly EmiAlive.FidgetScheduler _fidgets = new();
    private CancellationTokenSource? _weightShiftAnim;

    // Wordless wave A chains (WPF EmiDeskWindow.Alive.cs:80-112).
    private static readonly EmiChain PerkChain = new(
        "perk", "APPROACH (walked up)",
        new[] { new EmiFrame(EmiAlive.PerkFace, EmiAlive.PerkHoldMs) }, BodyFrame: "idle");
    private static readonly EmiChain LingerChain = new(
        "linger", "HOVER LINGER (expectant)",
        new[] { new EmiFrame(EmiAlive.LingerFace, EmiAlive.LingerHoldMs) }, BodyFrame: "idle");
    private static readonly EmiChain LingerAwayChain = new(
        "lingerAway", "HOVER LINGER (look away)",
        new[] { new EmiFrame(EmiAlive.LingerAwayFace, EmiAlive.LingerHoldMs) }, BodyFrame: "idle");
    private static readonly EmiChain TwitchChain = new("fidgetTwitch", "FIDGET (antenna twitch)",
        new[] { new EmiFrame(EmiChains.RestFace, 500) }, BodyFrame: "idle");
    private static readonly EmiChain StretchChain = new("stretch", "STRETCH (rare)",
        new[] { new EmiFrame(EmiAlive.StretchFace, EmiAlive.StretchUpMs + EmiAlive.StretchDownMs), new EmiFrame(EmiAlive.StretchSettleFace, 700) },
        BodyFrame: "idle");

    private static bool AliveMotionOk { get { try { return AmbientFxCanvas.Env.Level == MotionLevel.Full; } catch { return true; } } }

    // Wayland exposes pointer coordinates only for surfaces owned by this client. Store them in
    // body DIPs, not screen coordinates: a native Wayland window has no reliable global origin.
    private void WireGazePointer()
    {
        PointerEntered += OnGazePointer;
        AddHandler(PointerMovedEvent, OnGazePointer, RoutingStrategies.Bubble, handledEventsToo: true);
        PointerExited += (_, e) => { if (e.Pointer.Type == PointerType.Mouse) _surfacePointer = null; };
    }

    private void OnGazePointer(object? sender, PointerEventArgs e)
    {
        if (e.Pointer.Type == PointerType.Mouse) _surfacePointer = e.GetPosition(_bodyRoot);
    }

    private void ResetGaze() { _gazeNudgeX = _gazeNudgeY = _gazeShift.X = _gazeShift.Y = 0; _gazeNudgeUntil = DateTime.MinValue; }

    private void StartGaze()
    {
        StopGaze();
        if (PresentationActive || _closingForGood) return;
        HookPropLockdown();
        var now = AliveUtcNow();
        FidgetDue = now.AddMilliseconds(FidgetDelayMs());
        StretchDue = now.AddMilliseconds(_fidgets.NextStretchDelayMs());
        _gazeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(EmiAlive.PollMs) };
        _gazeTimer.Tick += OnGazeTick;
        _gazeTimer.Start();
    }

    private void StopGaze()
    {
        if (_gazeTimer != null)
        {
            _gazeTimer.Stop();
            _gazeTimer.Tick -= OnGazeTick;
            _gazeTimer = null;
        }
        StopFidgets();
        _surfacePointer = null;
        ResetGaze();
        // Preserve _apCoolUntil across hide/show (WPF EmiDeskWindow.Alive.cs:155-207).
        _aliveLastTick = DateTime.MinValue;
        _apInside = false;
        _lingerFrom = DateTime.MinValue;
        _lingerStage = 0;
    }

    private void OnGazeTick(object? sender, EventArgs e) { try { PollGaze(); } catch (Exception ex) { Log.Debug(ex, "[EmiDesk] alive tick failed"); } }

    internal void NoteAlivePoke(DateTime now)
    {
        _lastPokeAt = now;
        _lingerStage = 2;
    }

    private bool CanPerk()
    {
        bool hold = false;
        try { hold = EmiLineEngine.Instance?.HoldActive == true; }
        catch (Exception ex) { Log.Debug(ex, "[EmiDesk] hold probe threw"); }
        return EmiAlive.CanPerk(Busy(), ChainLive, AskLive, hold, _dragging, _resizing);
    }

    private void NudgeGaze(double dirX, double dirY, int ms)
    {
        try { _gazeNudgeX = EmiAlive.GazeNudge(dirX, _bodyWidth); _gazeNudgeY = EmiAlive.GazeNudge(dirY, _bodyWidth); _gazeNudgeUntil = AliveUtcNow().AddMilliseconds(Math.Max(1, ms)); }
        catch (Exception ex) { Log.Debug(ex, "[EmiDesk] gaze nudge failed"); }
    }

    internal void PollGaze()
    {
        if (!IsVisible || _closingForGood) return;
        bool wayland = AliveWaylandOverride ?? LeashHead.WaylandSession;
        Point? cursor = null;
        double bodyX = 0, bodyY = 0, width = 0, height = 0;
        if (wayland && _surfacePointer is { } local)
        {
            cursor = local;
            bodyX = bodyY = 0;
            width = _bodyWidth;
            height = _bodyWidth * BodyAspect;
        }
        else
        {
            PixelPoint? pointer;
            if (wayland)
            {
                // XWayland can retain the last position after focus leaves X. It is useful only
                // with an X11 desk and a confirmed X surface under the pointer.
                bool x11 = AliveX11Override ?? X11Overlay.BackendOf(TryGetPlatformHandle()) == OverlayBackend.X11;
                var sample = x11 ? AliveXPointer() : null;
                pointer = sample is { OverWindow: true } ? sample.Value.At : null;
            }
            else pointer = AlivePointer();
            if (pointer is { } position)
            {
                double s = DipScale > 0 ? DipScale : 1.0;
                var body = BodyScreenRect;
                cursor = new Point(position.X / s, position.Y / s);
                bodyX = body.X / s; bodyY = body.Y / s;
                width = body.Width / s; height = body.Height / s;
            }
        }
        if (cursor is not null && (width <= 0 || height <= 0)) return;
        var now = AliveUtcNow();
        // A refused read has no gaze target. Ease home so a lost Wayland pointer cannot freeze it.
        double x = 0, y = 0;
        if (AliveMotionOk && !Busy() && !_dragging && !_resizing)
            (x, y) = now < _gazeNudgeUntil ? (_gazeNudgeX, _gazeNudgeY)
                : cursor is { } at ? EmiAlive.GazeTarget(at.X, at.Y, bodyX, bodyY, width, height, _bodyWidth) : (0, 0);
        _gazeShift.X = EmiAlive.Ease(_gazeShift.X, x, EmiAlive.GazeEasePerPoll);
        _gazeShift.Y = EmiAlive.Ease(_gazeShift.Y, y, EmiAlive.GazeEasePerPoll);
        if (Math.Abs(_gazeShift.X - x) + Math.Abs(_gazeShift.Y - y) < .02)
        {
            _gazeShift.X = x;
            _gazeShift.Y = y;
        }
        if (cursor is not { } pos)
        {
            _aliveLastTick = DateTime.MinValue;
            _apInside = false;
            _lingerFrom = DateTime.MinValue;
            _lingerStage = 0;
            StepFidgets(now);
            return;
        }
        // Track speed relative to body origin so Wayland surface and X11 screen handoffs do not spike.
        var rel = new Point(pos.X - bodyX, pos.Y - bodyY);
        double speed = 0;
        if (_aliveLastTick != DateTime.MinValue)
        {
            double ms = (now - _aliveLastTick).TotalMilliseconds;
            if (ms > 0)
            {
                double dx = rel.X - _aliveLastCursor.X, dy = rel.Y - _aliveLastCursor.Y;
                speed = Math.Sqrt(dx * dx + dy * dy) / ms;
            }
        }
        _aliveLastCursor = rel;
        _aliveLastTick = now;

        StepApproach(pos, bodyX, bodyY, width, height, now, speed);
        StepLinger(pos, new Rect(bodyX, bodyY, width, height), now);
        StepFidgets(now);
    }

    private void StepApproach(Point cursor, double bodyX, double bodyY, double width, double height, DateTime now, double speed)
    {
        bool inside = EmiAlive.WithinApproach(cursor.X, cursor.Y, bodyX, bodyY, width, height);
        if (inside == _apInside) return;
        _apInside = inside;
        if (!inside || now < _apCoolUntil) return;
        _apCoolUntil = now.AddMilliseconds(EmiAlive.ApproachCooldownMs);
        if (!CanPerk()) return;
        if (speed > EmiAlive.GlanceSpeedDipPerMs) PlayChain("glance", bodyFrameOverride: "idle");
        else PlayChain(PerkChain);
    }

    private void StepLinger(Point cursor, Rect body, DateTime now)
    {
        if (!body.Contains(cursor))
        {
            _lingerFrom = DateTime.MinValue;
            _lingerStage = 0;
            return;
        }
        if (_lingerFrom == DateTime.MinValue)
        {
            _lingerFrom = now;
            _lingerStage = 0;
            try { _lingerPets0 = EmiState.Current.PetsTotal; }
            catch (Exception ex) { Log.Debug(ex, "[EmiDesk] linger pet count read failed"); }
            return;
        }
        double held = (now - _lingerFrom).TotalMilliseconds;
        bool touched = _lastPokeAt >= _lingerFrom;
        try { touched = touched || EmiState.Current.PetsTotal > _lingerPets0; }
        catch (Exception ex) { Log.Debug(ex, "[EmiDesk] linger pet count read failed"); }
        if (_lingerStage == 0 && held >= EmiAlive.LingerMs)
        {
            _lingerStage = 1;
            if (!touched && CanPerk()) PlayChain(LingerChain);
            return;
        }
        if (_lingerStage == 1 && held >= EmiAlive.LingerAwayMs)
        {
            _lingerStage = 2;
            if (!touched && CanPerk()) PlayChain(LingerAwayChain);
        }
    }

    // WPF EmiDeskWindow.Alive.cs:458-681: fidget wheel, weight shift, and rare stretch.
    private void StepFidgets(DateTime now)
    {
        try
        {
            if (now >= StretchDue)
            {
                if (!CanPerk()) return;
                StretchDue = now.AddMilliseconds(_fidgets.NextStretchDelayMs());
                FidgetDue = now.AddMilliseconds(FidgetDelayMs());
                RunStretch();
                return;
            }
            if (now < FidgetDue || !CanPerk()) return;
            FidgetDue = now.AddMilliseconds(FidgetDelayMs());
            var kind = FidgetPickOverride?.Invoke() ?? _fidgets.Next();
            if (RunFidget(kind, now)) { NoteFidget("[EmiDesk] fidget {Kind}", kind, null); return; }
            var alt = FidgetPickOverride?.Invoke() ?? _fidgets.Next();
            NoteFidget("[EmiDesk] fidget {Kind} declined, {Alt} instead", kind, alt);
            RunFidget(alt, now);
        }
        catch (Exception ex) { Log.Debug(ex, "[EmiDesk] fidget step failed"); }
    }

    private static void NoteFidget(string template, EmiFidget kind, EmiFidget? alt)
    {
        var lvl = EmiDebug.Enabled ? Serilog.Events.LogEventLevel.Information : Serilog.Events.LogEventLevel.Debug;
        if (alt is EmiFidget a) Log.Write(lvl, template, kind, a); else Log.Write(lvl, template, kind);
    }

    private int FidgetDelayMs() { int authored = _fidgets.NextDelayMs(); return EmiDebug.FidgetMs ?? authored; }

    private bool RunFidget(EmiFidget kind, DateTime now)
    {
        try
        {
            switch (kind)
            {
                case EmiFidget.Twitch: if (!AliveMotionOk) return false; PlayChain(TwitchChain); MoveOffset(true, EmiAlive.TwitchDip, 220, 1); return true;
                case EmiFidget.WeightShift: if (!AliveMotionOk) return false; RunWeightShift(); return true;
                case EmiFidget.Glance: PlayChain("glance", bodyFrameOverride: "idle"); NudgeGaze(AliveRng.Next(2) == 0 ? -1 : 1, 0, 900); return true;
                case EmiFidget.Prop: if (!RunPropBeat()) return false; NudgeGaze(1, 1, EmiProps.HoldMs); return true;
                case EmiFidget.Screen: return GlassRestedFor(EmiAlive.ScreenBeatRestMs, now) && TryFlipGlassNow(now);
                default: return false;
            }
        }
        catch (Exception ex) { Log.Debug(ex, "[EmiDesk] fidget {Kind} failed", kind); return false; }
    }

    // Dismiss, close and panic: no fidget or stretch fires until StartGaze rearms the wheel.
    internal void StopFidgets()
    {
        FidgetDue = StretchDue = DateTime.MaxValue;
        CancelWeightShift();
        HideProp(animate: false);
        if (!_wobbleLive) _wobbleRotate.Angle = 0;
    }

    private void CancelWeightShift()
    {
        try { _weightShiftAnim?.Cancel(); _weightShiftAnim?.Dispose(); } catch (Exception ex) { Log.Debug(ex, "[EmiDesk] weight shift cancel failed"); }
        _weightShiftAnim = null;
    }

    private void RunWeightShift()
    {
        try
        {
            CancelWeightShift(); CancelWobbleSettle();
            double deg = AliveRng.Next(2) == 0 ? -EmiAlive.WeightShiftDeg : EmiAlive.WeightShiftDeg;
            double travel = EmiAlive.WeightShiftTravelMs, hold = EmiAlive.WeightShiftHoldMs, total = travel * 2 + hold;
            var cts = _weightShiftAnim = new CancellationTokenSource();
            Tween(total, cts.Token, p =>
            {
                if (_wobbleLive) { CancelWeightShift(); return; }
                double t = p * total;
                _wobbleRotate.Angle = t < travel ? deg * SineInOut(t / travel)
                    : t < travel + hold ? deg : deg * (1 - SineInOut((t - travel - hold) / travel));
                if (p >= 1) { if (!_wobbleLive) _wobbleRotate.Angle = 0; _weightShiftAnim = null; cts.Dispose(); }
            });
        }
        catch (Exception ex) { Log.Debug(ex, "[EmiDesk] weight shift failed"); }
    }

    private void RunStretch()
    {
        try
        {
            PlayChain(StretchChain);
            if (!AliveMotionOk) return;
            CancelCrt();
            double up = EmiAlive.StretchUpMs, down = EmiAlive.StretchDownMs, total = up + down;
            var cts = _crtAnim = new CancellationTokenSource();
            Tween(total, cts.Token, p =>
            {
                double t = p * total, u = t <= up ? t / up : (t - up) / down;
                double s = t <= up ? 1 + (EmiAlive.StretchScale - 1) * (1 - Math.Pow(1 - u, 3))
                    : EmiAlive.StretchScale + (1 - EmiAlive.StretchScale) * (u < .5 ? 4 * u * u * u : 1 - Math.Pow(-2 * u + 2, 3) / 2);
                _crtScale.ScaleX = _crtScale.ScaleY = s;
                if (p >= 1) { _crtAnim = null; cts.Dispose(); }
            });
            Log.Debug("[EmiDesk] stretch");
        }
        catch (Exception ex) { Log.Debug(ex, "[EmiDesk] stretch failed"); }
    }
}
