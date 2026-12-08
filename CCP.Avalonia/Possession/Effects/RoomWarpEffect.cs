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
    private double _width0, _height0;
    private SizeToContent _sizeToContent0 = SizeToContent.Manual;
    private PixelPoint _position0;
    private int _shrunk;
    private PossessionLease? _lease;
    private Canvas? _layer;
    private Border? _wash;
    private IFrameSource? _frames;
    private TimeSpan? _start;
    private double _angle, _sag, _opacity;
    private bool _subscribed, _returning;
    private double _returnMs, _returnAngle, _returnSag, _returnOpacity;
    private TaskCompletionSource? _returned;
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

    protected override bool CanApplyCore(PossessionContext ctx, PossessionTarget? target) =>
        Volatile.Read(ref _liveCount) == 0 && ctx.Host is IAvaloniaPossessionHost host && host.GhostLayer != null
        && CanvasOf(host) is { IsEffectivelyVisible: true } canvas && !PossessionLease.IsLeased(canvas);

    protected override async Task ApplyCoreAsync(PossessionContext ctx, PossessionTarget? target, CancellationToken ct)
    {
        if (ctx.Host is not IAvaloniaPossessionHost host || CanvasOf(host) is not { } canvas || host.GhostLayer is not { } layer) return;
        if (Interlocked.CompareExchange(ref _liveCount, 1, 0) != 0)
            throw new InvalidOperationException("The room is already warped.");
        _ownsRoom = true;
        await ChargeAndPossessAsync(canvas, ct).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();
        _lease = PossessionLease.Take(canvas);
        if (_lease == null) return;
        Live.Add(this);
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
        _window = host.PossessionWindow;
        _lockdown = LockdownService.Current;
        if (_lockdown != null) _lockdown.EscapeAttempted += OnEscape;
        // WPF RoomWarpEffect.cs:244-251: the wash deepens with the rung while the room stays warped.
        if (App.Possession is { } director)
        {
            _onRung = r => global::Avalonia.Threading.Dispatcher.UIThread.Post(() => RetargetWash(r));
            _rungSource = director;
            director.RungChanged += _onRung;
        }
    }

    private void OnEscape(EscapeAttempt attempt)
    {
        var w = _window;
        if (w == null || w.WindowState != WindowState.Normal || _shrunk >= 40) return;
        double width = double.IsNaN(w.Width) ? w.Bounds.Width : w.Width;
        double height = double.IsNaN(w.Height) ? w.Bounds.Height : w.Height;
        double nextWidth = width - 1, nextHeight = height - 1;
        if (nextWidth < Math.Max(w.MinWidth, 400) || nextHeight < Math.Max(w.MinHeight, 300)) return;
        var position = w.Position;
        var screen = w.Screens.ScreenFromPoint(position) ?? w.Screens.Primary;
        if (screen == null) return;
        double scale = screen.Scaling;
        var next = new PixelPoint(position.X + (int)Math.Round(2 * scale), position.Y + (int)Math.Round(2 * scale));
        if (next.X + nextWidth * scale > screen.WorkingArea.Right || next.Y + nextHeight * scale > screen.WorkingArea.Bottom) return;
        if (_shrunk == 0)
        {
            // WPF RoomWarpEffect.cs:314: capture SizeToContent before squeezing; Avalonia Window.Show
            // writes LocalValue on Width/Height, so SizeToContent itself determines content-sized axes.
            _sizeToContent0 = w.SizeToContent;
            _width0 = width; _height0 = height; _position0 = position;
            if (_sizeToContent0 != SizeToContent.Manual) w.SizeToContent = SizeToContent.Manual;
        }
        w.Width = nextWidth; w.Height = nextHeight; w.Position = next;
        _shrunk++;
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

    private void UnhookRung()
    {
        if (_rungSource != null && _onRung != null) _rungSource.RungChanged -= _onRung;
        _rungSource = null;
        _onRung = null;
        StopWash();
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
        if (_lockdown != null) _lockdown.EscapeAttempted -= OnEscape;
        _lockdown = null;
        UnhookRung();
        if (duration <= TimeSpan.Zero || _lease == null || _frames == null) { Finish(); return; }
        Park();
        _returning = true;
        _returnMs = Math.Clamp(duration.TotalMilliseconds, 300, 900);
        _returnAngle = _lease.Rotate.Angle;
        _returnSag = _lease.Translate.Y;
        _returnOpacity = _wash?.Opacity ?? 0;
        _start = null;
        var returned = _returned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _frames.Subscribe(OnFrame);
        _subscribed = true;
        // A hidden window may stop producing frames. Do not leave the lease behind indefinitely.
        if (await Task.WhenAny(returned.Task, Task.Delay(TimeSpan.FromMilliseconds(_returnMs + 100))).ConfigureAwait(true) != returned.Task)
            Finish();
        await returned.Task.ConfigureAwait(true);
    }

    private void Park()
    {
        if (!_subscribed) return;
        _frames?.Unsubscribe(OnFrame);
        _subscribed = false;
    }

    private void Finish()
    {
        UnhookRung();
        Park();
        if (_shrunk > 0 && _window is { } window)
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
            if (window.WindowState == WindowState.Normal) window.Position = _position0;
        }
        _shrunk = 0; _window = null;
        _sizeToContent0 = SizeToContent.Manual;
        _start = null;
        if (_wash != null) _layer?.Children.Remove(_wash);
        _wash = null;
        _layer = null;
        _lease?.ReleaseImmediate();
        _lease = null;
        _frames = null;
        _returning = false;
        Live.Remove(this);
        if (_ownsRoom) { _ownsRoom = false; Interlocked.Exchange(ref _liveCount, 0); }
        _returned?.TrySetResult();
        _returned = null;
    }

    internal static void UndoAllLive()
    {
        foreach (var effect in Live.ToArray())
            // A room already easing home (released by the director) finishes its bounded return, as on WPF;
            // stopping it at once would be a panic cleanup stricter than WPF (owner call, as DropEffect).
            if (!effect._returning) _ = effect.UndoAsync(TimeSpan.Zero);
    }
}
