// WPF: Services/Possession/Effects/RoomWarpEffect.cs:29-115, 154-223, 228-260 (rung wash), 263-365.
using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using ConditioningControlPanel.Services;
using Avalonia.Media;
using Avalonia.VisualTree;
using ConditioningControlPanel.Avalonia.Controls.Fx;
using ConditioningControlPanel.Services.Possession;

namespace ConditioningControlPanel.Avalonia.Possession;

/// <summary>The reversible room lean, initial wash and escape toll (rung wash updates are a later slice).</summary>
internal sealed class RoomWarpEffect : PossessionEffectBase
{
    private static readonly HashSet<RoomWarpEffect> Live = new();
    private static int _liveCount;
    private bool _ownsRoom;
    private LockdownService? _lockdown;
    private Window? _window;
    private Window? _closedWindow;
    private double _width0 = double.NaN, _height0 = double.NaN;
    private SizeToContent _sizeToContent0 = SizeToContent.Manual;
    private PixelPoint _position0;
    private bool _metricsCaptured;
    private int _shrunk;
    private int _generation;
    private PossessionLease? _lease;
    private Canvas? _layer;
    private Border? _wash;
    private IFrameSource? _frames;
    private TimeSpan? _start;
    private double _angle, _sag, _opacity;
    private bool _subscribed, _returning;
    private double _returnMs, _returnAngle, _returnSag, _returnOpacity;
    private TaskCompletionSource? _returned;
    private CancellationTokenSource? _returnDelayCts;
    private double _amp = 1;
    private PossessionDirector? _rungSource;
    private Action<PossessionRung>? _onRung;
    private TimeSpan? _washStart;
    private double _washFrom;
    private bool _washSubscribed;
    public override string Id => "roomwarp";
    public override PossessionRung MinRung => PossessionRung.Collapse;
    public override PossessionIntensity MinIntensity => PossessionIntensity.Eerie;
    public override bool IsBig => true;
    public override double Weight => 2;
    public override TimeSpan HoldFor => TimeSpan.Zero;
    protected override bool ChargeOnApply => false;
    protected override string? NameOverride => ConditioningControlPanel.Localization.Loc.Get("possession_target_room");

    private static Control? CanvasOf(IAvaloniaPossessionHost host)
    {
        var window = host.PossessionWindow;
        return window?.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == "DesignCanvas")
            ?? window?.GetVisualDescendants().OfType<Viewbox>().FirstOrDefault()?.Child as Control;
    }

    private static bool IsOpen(Window? window) => window is { IsVisible: true, PlatformImpl: not null };

    protected override bool CanApplyCore(PossessionContext ctx, PossessionTarget? target) =>
        Volatile.Read(ref _liveCount) == 0 && ctx.Host is IAvaloniaPossessionHost host && host.GhostLayer != null
        && IsOpen(host.PossessionWindow)
        && CanvasOf(host) is { IsEffectivelyVisible: true } canvas && !PossessionLease.IsLeased(canvas);

    protected override async Task ApplyCoreAsync(PossessionContext ctx, PossessionTarget? target, CancellationToken ct)
    {
        if (ctx.Host is not IAvaloniaPossessionHost host || CanvasOf(host) is not { } canvas || host.GhostLayer is not { } layer
            || !IsOpen(host.PossessionWindow))
            throw new OperationCanceledException(ct);
        var window = host.PossessionWindow!;
        if (Interlocked.CompareExchange(ref _liveCount, 1, 0) != 0)
            throw new InvalidOperationException("The room is already warped.");
        _ownsRoom = true;
        int generation = ++_generation;
        Live.Add(this);
        _closedWindow = window;
        window.Closed += OnWindowClosed;
        await ChargeAndPossessAsync(canvas, ct).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();
        if (generation != _generation || !IsOpen(window) || !canvas.IsEffectivelyVisible)
            throw new OperationCanceledException(ct);
        _lease = PossessionLease.Take(canvas);
        if (_lease == null) throw new OperationCanceledException(ct);
        _lease.SetOrigin(0.5, 0.5);
        double amp = _amp = ctx.Photosafe ? 0.5 : 1;
        _angle = (0.5 + ctx.Rng.NextDouble() * 0.5) * (ctx.Rng.Next(2) == 0 ? -1 : 1) * amp;
        _sag = 4 * amp;
        _opacity = WashFor(ctx.Rung);
        _layer = layer;
        _wash = new Border { Width = layer.Bounds.Width, Height = layer.Bounds.Height,
            Background = new SolidColorBrush(Color.FromRgb(0xdc, 0x14, 0x3c)), Opacity = 0, IsHitTestVisible = false };
        layer.Children.Add(_wash);
        _frames = host.PossessionFrames;
        _frames.Subscribe(OnFrame);
        _subscribed = true;
        _window = window;
        _lockdown = LockdownService.Current;
        if (_lockdown != null) _lockdown.EscapeAttempted += OnEscape;
        // WPF RoomWarpEffect.cs:244-251: the wash deepens with the rung while the room stays warped.
        if (App.Possession is { } director)
        {
            _onRung = r => global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (generation == _generation) RetargetWash(r);
            });
            _rungSource = director;
            director.RungChanged += _onRung;
        }
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (IsLive) _ = UndoAsync(TimeSpan.Zero);
        else Finish();
    }

    private void OnEscape(EscapeAttempt attempt)
    {
        var w = _window;
        if (w == null || _returning || !IsLive || !IsOpen(w) || w.WindowState != WindowState.Normal || _shrunk >= 40) return;
        try
        {
            double width = double.IsNaN(w.Width) ? w.Bounds.Width : w.Width;
            double height = double.IsNaN(w.Height) ? w.Bounds.Height : w.Height;
            double nextWidth = width - 1, nextHeight = height - 1;
            double minWidth = double.IsFinite(w.MinWidth) ? Math.Max(w.MinWidth, 400) : 400;
            double minHeight = double.IsFinite(w.MinHeight) ? Math.Max(w.MinHeight, 300) : 300;
            if (!double.IsFinite(nextWidth) || !double.IsFinite(nextHeight) || nextWidth < minWidth || nextHeight < minHeight) return;
            var position = w.Position;
            var screens = w.Screens;
            var screen = screens?.ScreenFromPoint(position) ?? screens?.Primary;
            if (screen == null) return;
            double scale = double.IsFinite(screen.Scaling) && screen.Scaling > 0 ? screen.Scaling : 1;
            var next = new PixelPoint(position.X + (int)Math.Round(2 * scale), position.Y + (int)Math.Round(2 * scale));
            if (next.X + nextWidth * scale > screen.WorkingArea.Right || next.Y + nextHeight * scale > screen.WorkingArea.Bottom) return;
            if (!_metricsCaptured)
            {
                // WPF RoomWarpEffect.cs:314: capture SizeToContent before squeezing; Avalonia Window.Show
                // writes LocalValue on Width/Height, so SizeToContent itself determines content-sized axes.
                _sizeToContent0 = w.SizeToContent;
                _width0 = width; _height0 = height; _position0 = position;
                _metricsCaptured = true;
                if (_sizeToContent0 != SizeToContent.Manual) w.SizeToContent = SizeToContent.Manual;
            }
            w.Width = nextWidth; w.Height = nextHeight; w.Position = next;
            _shrunk++;
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning("Possession roomwarp shrink failed: {Error}", ex.Message);
        }
    }

    /// <summary>WPF ApplyWashOpacity: 0.04 below It Knows, 0.08 from it, halved under photosafe.</summary>
    private double WashFor(PossessionRung rung) => (rung >= PossessionRung.ItKnows ? 0.08 : 0.04) * _amp;

    private void RetargetWash(PossessionRung rung)
    {
        if (_wash == null || _returning || _frames == null) return;
        _opacity = WashFor(rung);
        if (_subscribed) return;   // still leaning in: OnFrame eases to the new target
        _washFrom = _wash.Opacity;
        _washStart = null;
        if (!_washSubscribed) { _frames.Subscribe(OnWashFrame); _washSubscribed = true; }
    }

    // WPF eases the wash to the new rung over 1200 ms (RoomWarpEffect.cs:248).
    private void OnWashFrame(TimeSpan now)
    {
        _washStart ??= now;
        double t = Math.Clamp((now - _washStart.Value).TotalMilliseconds / 1200, 0, 1);
        double ease = t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
        if (_wash != null) _wash.Opacity = _washFrom + (_opacity - _washFrom) * ease;
        if (t >= 1) StopWash();
    }

    private void StopWash()
    {
        if (_washSubscribed) _frames?.Unsubscribe(OnWashFrame);
        _washSubscribed = false;
        _washStart = null;
    }

    private void UnhookEvents(bool unhookWindowClosed)
    {
        if (_lockdown != null) _lockdown.EscapeAttempted -= OnEscape;
        _lockdown = null;
        if (_rungSource != null && _onRung != null) _rungSource.RungChanged -= _onRung;
        _rungSource = null;
        _onRung = null;
        StopWash();
        if (unhookWindowClosed)
        {
            if (_closedWindow != null) _closedWindow.Closed -= OnWindowClosed;
            _closedWindow = null;
        }
    }

    private void OnFrame(TimeSpan now)
    {
        _start ??= now;
        double t = Math.Clamp((now - _start.Value).TotalMilliseconds / (_returning ? _returnMs : 900), 0, 1);
        double ease = t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
        if (_returning)
        {
            double remaining = 1 - ease;
            if (_lease != null) { _lease.Rotate.Angle = _returnAngle * remaining; _lease.Translate.Y = _returnSag * remaining; }
            if (_wash != null) _wash.Opacity = _returnOpacity * remaining;
            if (t >= 1) Finish();
        }
        else
        {
            if (_lease != null) { _lease.Rotate.Angle = _angle * ease; _lease.Translate.Y = _sag * ease; }
            if (_wash != null) _wash.Opacity = _opacity * ease;
            if (t >= 1) Park();
        }
    }

    // WPF RoomWarpEffect.cs:107-140: ease home on reassembly; zero is synchronous panic.
    protected override async Task UndoCoreAsync(TimeSpan duration)
    {
        UnhookEvents(unhookWindowClosed: false);
        if (duration <= TimeSpan.Zero || _lease == null || _frames == null) { Finish(); return; }
        Park();
        _returning = true;
        _returnMs = Math.Clamp(duration.TotalMilliseconds, 300, 900);
        _returnAngle = _lease.Rotate.Angle;
        _returnSag = _lease.Translate.Y;
        _returnOpacity = _wash?.Opacity ?? 0;
        _start = null;
        var returned = _returned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var delayCts = new CancellationTokenSource();
        _returnDelayCts = delayCts;
        _frames.Subscribe(OnFrame);
        _subscribed = true;
        try
        {
            // A hidden window may stop producing frames. Do not leave the lease behind indefinitely.
            await Task.WhenAny(returned.Task, Task.Delay(TimeSpan.FromMilliseconds(_returnMs + 100), delayCts.Token)).ConfigureAwait(true);
            if (!returned.Task.IsCompleted) Finish();
            await returned.Task.ConfigureAwait(true);
        }
        finally
        {
            if (ReferenceEquals(_returnDelayCts, delayCts)) _returnDelayCts = null;
            try { delayCts.Cancel(); } catch { }
        }
    }

    private void Park()
    {
        if (!_subscribed) return;
        _frames?.Unsubscribe(OnFrame);
        _subscribed = false;
    }

    private void Finish()
    {
        ++_generation;
        UnhookEvents(unhookWindowClosed: true);
        Park();
        if (_metricsCaptured && _window is { } window)
        {
            try
            {
                // WPF RoomWarpEffect.cs:332,341-361: gate manual pixel and position restore on Normal state,
                // but always undo our own SizeToContent pause so maximized or minimized windows do not stay Manual.
                bool contentSizesWidth = _sizeToContent0 is SizeToContent.Width or SizeToContent.WidthAndHeight;
                bool contentSizesHeight = _sizeToContent0 is SizeToContent.Height or SizeToContent.WidthAndHeight;
                if (window.WindowState == WindowState.Normal)
                {
                    if (!contentSizesWidth && !double.IsNaN(_width0) && _width0 > 0) window.Width = _width0;
                    if (!contentSizesHeight && !double.IsNaN(_height0) && _height0 > 0) window.Height = _height0;
                }
                if (contentSizesWidth) window.ClearValue(Layoutable.WidthProperty);
                if (contentSizesHeight) window.ClearValue(Layoutable.HeightProperty);
                if (_sizeToContent0 != SizeToContent.Manual && window.SizeToContent != _sizeToContent0)
                    window.SizeToContent = _sizeToContent0;
                if (window.WindowState == WindowState.Normal && window.PlatformImpl != null) window.Position = _position0;
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning("Possession roomwarp metric restore failed: {Error}", ex.Message);
            }
        }
        _metricsCaptured = false;
        _shrunk = 0; _window = null;
        _width0 = double.NaN; _height0 = double.NaN; _position0 = default;
        _sizeToContent0 = SizeToContent.Manual;
        _start = null;
        try { if (_wash != null) _layer?.Children.Remove(_wash); } catch { }
        _wash = null;
        _layer = null;
        try { _lease?.ReleaseImmediate(); } catch { }
        _lease = null;
        _frames = null;
        _returning = false;
        Live.Remove(this);
        if (_ownsRoom) { _ownsRoom = false; Interlocked.Exchange(ref _liveCount, 0); }
        _returned?.TrySetResult();
        _returned = null;
        try { _returnDelayCts?.Cancel(); } catch { }
    }

    internal static void UndoAllLive()
    {
        foreach (var effect in Live.ToArray())
            // A room already easing home (released by the director) finishes its bounded return, as on WPF;
            // stopping it at once would be a panic cleanup stricter than WPF (owner call, as DropEffect).
            if (!effect._returning) _ = effect.UndoAsync(TimeSpan.Zero);
    }
}
