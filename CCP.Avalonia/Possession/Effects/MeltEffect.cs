// WPF Services/Possession/Effects/MeltEffect.cs:17-163.
// Avalonia divergence: uses a PossessionGhost sharp snapshot plus a once-baked Skia-blurred overlay
// on GhostLayer instead of assigning BlurEffect to the target or mutating BlurEffect.Radius per frame.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using ConditioningControlPanel.Avalonia.Controls.Fx;
using ConditioningControlPanel.Services.Possession;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Possession;

internal sealed class MeltEffect : PossessionEffectBase
{
    private static readonly PossessionRole[] TargetRoles = { PossessionRole.Card, PossessionRole.Button };

    private sealed class Sag
    {
        public readonly ScaleTransform Scale = new(1, 1);
        public readonly SkewTransform Skew = new();
        public readonly TranslateTransform Translate = new();

        public static Sag Attach(Control control)
        {
            var s = new Sag();
            control.RenderTransformOrigin = new RelativePoint(0.5, 1, RelativeUnit.Relative);
            var group = new TransformGroup();
            group.Children.Add(s.Scale);
            group.Children.Add(s.Skew);
            group.Children.Add(s.Translate);
            control.RenderTransform = group;
            return s;
        }

        public void Set(double amount)
        {
            Skew.AngleY = 6 * amount;
            Scale.ScaleY = 1 - 0.08 * amount;
            Translate.Y = 6 * amount;
        }
    }

    private Control? _element;
    private Canvas? _layer;
    private IAvaloniaPossessionHost? _host;
    private IFrameSource? _frames;
    private PossessionGhost? _ghost;
    private PossessionLease? _lease;
    private Bitmap? _blurredBitmap;
    private Image? _blurredImage;
    private Sag? _sharpSag, _blurSag;
    private CancellationToken _token;
    private TimeSpan? _start;
    private double _amount, _from, _to, _duration, _amplitude;
    private bool _returning;
    private TaskCompletionSource? _returned;

    public override string Id => "melt";
    public override PossessionRung MinRung => PossessionRung.Melt;
    public override bool IsBig => true;
    public override double Weight => 4;
    public override TimeSpan HoldFor => TimeSpan.FromSeconds(25);
    public override IReadOnlyList<PossessionRole> Roles => TargetRoles;
    protected override bool ChargeOnApply => false;

    protected override bool CanApplyCore(PossessionContext ctx, PossessionTarget? target) =>
        ctx.Host is IAvaloniaPossessionHost { GhostLayer: not null } host
        && target?.Visual is Control element
        && host.BoundsOnGhostLayer(element) is { Width: > 0, Height: > 0 };

    protected override Task ApplyCoreAsync(PossessionContext ctx, PossessionTarget? target, CancellationToken ct)
    {
        if (ctx.Host is not IAvaloniaPossessionHost host || host.GhostLayer is not { } layer || target?.Visual is not Control element)
            return Task.CompletedTask;
        _element = element; _layer = layer; _host = host; _frames = host.PossessionFrames; _token = ct;
        _amplitude = ctx.Photosafe ? 0.5 : 1;
        element.PointerEntered += Enter;
        element.PointerExited += Leave;
        if (element.IsPointerOver) Enter(element, null!);
        return Task.CompletedTask;
    }

    private async void Enter(object? sender, PointerEventArgs e)
    {
        var element = _element;
        if (element == null) return;
        // The base effect's token is the one cancel path: undo and panic cancel it before UndoCoreAsync.
        var token = _token;
        try
        {
            await ChargeAndPossessAsync(element, token).ConfigureAwait(true);
            if (token.IsCancellationRequested || _element != element) return;
            // WPF MeltEffect.cs:69-70: the lease is the ownership claim; another effect holding it means no melt.
            if (_lease == null)
            {
                if (PossessionLease.IsLeased(element)) return;
                _lease = PossessionLease.Take(element);
            }
            if (_ghost == null && !InstallOverlay(element)) { _lease?.ReleaseImmediate(); _lease = null; return; }
            AnimateTo(1, 900);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Serilog.Log.Warning("Possession melt failed: {Error}", ex.Message); }
    }

    private void Leave(object? sender, PointerEventArgs e)
    {
        if (_ghost != null) AnimateTo(0, 600);
    }

    private bool InstallOverlay(Control element)
    {
        if (_layer is not { } layer || PossessionGhost.Capture(element, layer) is not { } ghost) return false;
        if (ghost.Image.Source is not RenderTargetBitmap sharp) { ghost.Dispose(); return false; }

        _sharpSag = Sag.Attach(ghost.Image);
        _blurredBitmap = BakeBlur(sharp, 2 * _amplitude, TopLevel.GetTopLevel(element)?.RenderScaling ?? 1);
        if (_blurredBitmap != null)
        {
            _blurredImage = new Image
            {
                Source = _blurredBitmap, Width = ghost.Image.Width, Height = ghost.Image.Height,
                Stretch = Stretch.Fill, IsHitTestVisible = false, Opacity = 0,
            };
            _blurSag = Sag.Attach(_blurredImage);
            ghost.AddExtra(_blurredImage, Canvas.GetLeft(ghost.Image), Canvas.GetTop(ghost.Image));
        }

        // Keep hit-testing alive on the hidden control so hover exit/re-entry and clicks keep working.
        ghost.Hide(disableHitTesting: false);
        _ghost = ghost;
        _frames?.Subscribe(Frame);
        // WPF sags the live control; here press/release re-snapshot it so pressed state and changed captions show.
        element.AddHandler(InputElement.PointerPressedEvent, Resnap, handledEventsToo: true);
        element.AddHandler(InputElement.PointerReleasedEvent, Resnap, handledEventsToo: true);
        return true;
    }

    private void Resnap(object? sender, PointerEventArgs e)
    {
        if (_ghost is not { Image.Source: RenderTargetBitmap sharp } ghost || _element is not { } element) return;
        ghost.Refresh();
        if (_blurredImage == null) return;
        var old = _blurredBitmap;
        _blurredBitmap = BakeBlur(sharp, 2 * _amplitude, TopLevel.GetTopLevel(element)?.RenderScaling ?? 1);
        _blurredImage.Source = _blurredBitmap;
        old?.Dispose();
    }

    private static Bitmap? BakeBlur(RenderTargetBitmap source, double radius, double scale)
    {
        try
        {
            var size = source.PixelSize;
            if (size.Width <= 0 || size.Height <= 0) return null;
            var fmt = global::Avalonia.Platform.PixelFormat.Bgra8888;
            var alpha = global::Avalonia.Platform.AlphaFormat.Premul;
            using var staging = new WriteableBitmap(size, source.Dpi, fmt, alpha);
            using var locked = staging.Lock();
            source.CopyPixels(locked);
            var info = new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var sk = new SKBitmap();
            sk.InstallPixels(info, locked.Address, locked.RowBytes);
            using var blurred = new SKBitmap(info);
            float sigma = (float)((0.57735 * radius + 0.5) * Math.Max(1, scale));
            using (var canvas = new SKCanvas(blurred))
            using (var filter = SKImageFilter.CreateBlur(sigma, sigma))
            using (var paint = new SKPaint { ImageFilter = filter })
            {
                canvas.Clear(SKColors.Transparent);
                canvas.DrawBitmap(sk, 0, 0, paint);
            }
            return new Bitmap(fmt, alpha, blurred.GetPixels(), size, source.Dpi, blurred.RowBytes);
        }
        catch (Exception ex) { Serilog.Log.Debug("Possession melt blur bake failed: {Error}", ex.Message); return null; }
    }

    private void AnimateTo(double target, double duration) { _from = _amount; _to = target; _duration = duration; _start = null; }

    private void Frame(TimeSpan now)
    {
        if (_ghost == null) return;
        // The overlay follows the live control and goes when it is hidden (tab switch) or scrolled out of the tree.
        if (_element == null || _host?.BoundsOnGhostLayer(_element) is not { } bounds) { DropOverlay(); _returned?.TrySetResult(); return; }
        Canvas.SetLeft(_ghost.Image, bounds.X); Canvas.SetTop(_ghost.Image, bounds.Y);
        if (_blurredImage != null) { Canvas.SetLeft(_blurredImage, bounds.X); Canvas.SetTop(_blurredImage, bounds.Y); }
        _start ??= now;
        double t = Math.Clamp((now - _start.Value).TotalMilliseconds / _duration, 0, 1);
        _amount = _from + (_to - _from) * (_to > _from ? HeadEffect.CubicOut(t) : HeadEffect.CubicInOut(t));
        double amount = _amount * _amplitude;
        _sharpSag?.Set(amount);
        _blurSag?.Set(amount);
        if (_blurredImage != null) _blurredImage.Opacity = Math.Clamp(_amount, 0, 1);
        if (_returning && t >= 1) _returned?.TrySetResult();
        else if (t >= 1 && _to == 0) DropOverlay();   // firmed up: give the control back; the next Enter re-captures
    }

    protected override async Task UndoCoreAsync(TimeSpan duration)
    {
        if (_element != null) { _element.PointerEntered -= Enter; _element.PointerExited -= Leave; }
        if (duration > TimeSpan.Zero && _ghost != null && _frames != null)
        {
            double ms = Math.Clamp(duration.TotalMilliseconds, 300, 900);
            _returning = true;
            AnimateTo(0, ms);
            var returned = _returned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            // A stopped frame source must not leave the overlay stuck on the ghost layer indefinitely.
            await Task.WhenAny(returned.Task, Task.Delay(TimeSpan.FromMilliseconds(ms + 100))).ConfigureAwait(true);
        }
        Finish();
    }

    private void DropOverlay()
    {
        _frames?.Unsubscribe(Frame);
        _element?.RemoveHandler(InputElement.PointerPressedEvent, Resnap);
        _element?.RemoveHandler(InputElement.PointerReleasedEvent, Resnap);
        if (_blurredImage != null) _blurredImage.Source = null;
        _ghost?.Dispose(); _ghost = null;
        _lease?.ReleaseImmediate(); _lease = null;
        _blurredBitmap?.Dispose(); _blurredBitmap = null; _blurredImage = null;
        _sharpSag = _blurSag = null;
        _amount = 0; _start = null;
    }

    private void Finish()
    {
        DropOverlay();
        _element = null; _layer = null; _host = null; _frames = null; _returning = false;
        _returned?.TrySetResult(); _returned = null;
    }
}
