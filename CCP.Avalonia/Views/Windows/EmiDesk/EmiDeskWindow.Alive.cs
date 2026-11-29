using System;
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
    private DispatcherTimer? _gazeTimer;
    internal Func<PixelPoint?> AlivePointer = () => OperatingSystem.IsWindows()
        ? Win32Overlay.CursorPosition() : X11Pointer.Read()?.At;
    internal Func<DateTime> AliveUtcNow = () => DateTime.UtcNow;
    internal double AliveGazeX => _gazeShift.X;
    internal bool? AliveWaylandOverride, AliveX11Override;
    internal Func<(PixelPoint At, bool OverWindow)?> AliveXPointer = () =>
    {
        var result = X11Pointer.Read(out bool overWindow);
        return result is null ? null : (result.Value.At, overWindow);
    };
    private Point? _surfacePointer;
    private Point _aliveLastCursor;
    private DateTime _aliveLastTick = DateTime.MinValue;
    private bool _apInside;
    private DateTime _apCoolUntil = DateTime.MinValue;
    private DateTime _lingerFrom = DateTime.MinValue;
    private int _lingerStage;
    private int _lingerPets0;
    private DateTime _lastPokeAt = DateTime.MinValue;

    // Wordless wave A chains (WPF EmiDeskWindow.Alive.cs:80-96).
    private static readonly EmiChain PerkChain = new(
        "perk", "APPROACH (walked up)",
        new[] { new EmiFrame(EmiAlive.PerkFace, EmiAlive.PerkHoldMs) }, BodyFrame: "idle");
    private static readonly EmiChain LingerChain = new(
        "linger", "HOVER LINGER (expectant)",
        new[] { new EmiFrame(EmiAlive.LingerFace, EmiAlive.LingerHoldMs) }, BodyFrame: "idle");
    private static readonly EmiChain LingerAwayChain = new(
        "lingerAway", "HOVER LINGER (look away)",
        new[] { new EmiFrame(EmiAlive.LingerAwayFace, EmiAlive.LingerHoldMs) }, BodyFrame: "idle");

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


    private void StartGaze()
    {
        StopGaze();
        if (PresentationActive || _closingForGood) return;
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
        _surfacePointer = null;
        _gazeShift.X = _gazeShift.Y = 0;
        // Preserve _apCoolUntil across hide/show (WPF EmiDeskWindow.Alive.cs:155-207).
        _aliveLastTick = DateTime.MinValue;
        _apInside = false;
        _lingerFrom = DateTime.MinValue;
        _lingerStage = 0;
    }

    private void OnGazeTick(object? sender, EventArgs e) => PollGaze();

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
        return EmiAlive.CanPerk(Busy(), ChainLive, AskLive || RainAskLive, hold, _dragging, _resizing);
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
        // A refused read has no gaze target. Ease home so a lost Wayland pointer cannot freeze it.
        double x = 0, y = 0;
        if (cursor is { } at && AmbientFxCanvas.Env.Level == MotionLevel.Full && !Busy() && !_dragging && !_resizing)
            (x, y) = EmiAlive.GazeTarget(at.X, at.Y, bodyX, bodyY, width, height, _bodyWidth);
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
            return;
        }
        var now = AliveUtcNow();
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
}
