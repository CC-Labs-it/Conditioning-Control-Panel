// WPF Services/Possession/Effects/DissolveEffect.cs:19-162.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using ConditioningControlPanel.Avalonia.Controls.Fx;
using ConditioningControlPanel.Services.Possession;

namespace ConditioningControlPanel.Avalonia.Possession;

internal sealed class DissolveEffect : PossessionEffectBase
{
    private static readonly PossessionRole[] TargetRoles = { PossessionRole.Toggle, PossessionRole.Button };
    private sealed record Tile(Image Image, Rectangle Plate, TranslateTransform Move, RotateTransform Rotate,
        double X, double Y, double Angle);
    private readonly List<Tile> _tiles = new();
    private Control? _element;
    private Canvas? _layer;
    private PossessionLease? _lease;
    private PossessionGhost? _ghost;
    private IFrameSource? _frames;
    private CancellationToken _token;
    private TimeSpan? _start;
    private int _crumbles;
    private bool _busy;

    public override string Id => "dissolve";
    public override PossessionRung MinRung => PossessionRung.Melt;
    public override PossessionIntensity MinIntensity => PossessionIntensity.Eerie;
    public override bool IsBig => true;
    public override double Weight => 3;
    public override TimeSpan HoldFor => TimeSpan.FromSeconds(20);
    public override IReadOnlyList<PossessionRole> Roles => TargetRoles;
    protected override bool ChargeOnApply => false;

    protected override bool CanApplyCore(PossessionContext ctx, PossessionTarget? target) =>
        ctx.Host is IAvaloniaPossessionHost { GhostLayer: not null } && target?.Visual is Control;

    protected override Task ApplyCoreAsync(PossessionContext ctx, PossessionTarget? target, CancellationToken ct)
    {
        if (ctx.Host is not IAvaloniaPossessionHost { GhostLayer: { } layer } host || target?.Visual is not Control element)
            return Task.CompletedTask;
        if (PossessionLease.IsLeased(element)) return Task.CompletedTask;
        _lease = PossessionLease.Take(element);
        _element = element; _layer = layer; _frames = host.PossessionFrames; _token = ct;
        element.PointerEntered += Enter;
        if (element.IsPointerOver) _ = CrumbleAsync(ct);
        return Task.CompletedTask;
    }

    private void Enter(object? sender, PointerEventArgs e) => _ = CrumbleAsync(_token);

    private async Task CrumbleAsync(CancellationToken ct)
    {
        if (_busy || _crumbles >= 2 || _element == null || _layer == null) return;
        _busy = true;
        try
        {
            var element = _element;
            await ChargeAndPossessAsync(element, ct).ConfigureAwait(true);
            if (ct.IsCancellationRequested || !ReferenceEquals(_element, element) || _layer == null) return;
            var ghost = PossessionGhost.Capture(element, _layer);
            if (ghost == null) return;
            _ghost = ghost;
            var bitmap = (RenderTargetBitmap)ghost.Image.Source!;
            if (bitmap.PixelSize.Width < 6 || bitmap.PixelSize.Height < 3) { ghost.Dispose(); _ghost = null; return; }
            var random = Context!.Rng;
            double amplitude = Context.Photosafe ? 0.5 : 1;
            double left = Canvas.GetLeft(ghost.Image), top = Canvas.GetTop(ghost.Image);
            double width = ghost.Image.Width / 6, height = ghost.Image.Height / 3;
            for (int row = 0; row < 3; row++)
            for (int col = 0; col < 6; col++)
            {
                int x0 = col * bitmap.PixelSize.Width / 6, x1 = (col + 1) * bitmap.PixelSize.Width / 6;
                int y0 = row * bitmap.PixelSize.Height / 3, y1 = (row + 1) * bitmap.PixelSize.Height / 3;
                var move = new TranslateTransform(); var rotate = new RotateTransform();
                var transform = new TransformGroup(); transform.Children.Add(rotate); transform.Children.Add(move);
                var image = new Image { Width = width, Height = height, IsHitTestVisible = false,
                    Source = new CroppedBitmap { Source = bitmap, SourceRect = new PixelRect(x0, y0, x1 - x0, y1 - y0) },
                    RenderTransform = transform, RenderTransformOrigin = RelativePoint.Center };
                var plate = new Rectangle { Width = width, Height = height, IsHitTestVisible = false,
                    Fill = new SolidColorBrush(EmberAttribution.Ember), Opacity = 0,
                    RenderTransform = transform, RenderTransformOrigin = RelativePoint.Center };
                ghost.AddExtra(image, left + col * width, top + row * height);
                ghost.AddExtra(plate, left + col * width, top + row * height);
                _tiles.Add(new Tile(image, plate, move, rotate, (20 + random.NextDouble() * 40) * amplitude * (random.Next(2) == 0 ? -1 : 1),
                    (20 + random.NextDouble() * 40) * amplitude, 25 * amplitude * (random.Next(2) == 0 ? -1 : 1)));
            }
            ghost.Image.IsVisible = false;
            ghost.Hide();
            _crumbles++;
            _start = null;
            _frames?.Subscribe(Frame);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Serilog.Log.Warning("Possession dissolve failed: {Error}", ex.Message); ClearGhost(); }
        finally { if (_ghost == null) _busy = false; }
    }

    private void Frame(TimeSpan now)
    {
        _start ??= now;
        double ms = Math.Max(0, (now - _start.Value).TotalMilliseconds);
        double scatter = Math.Clamp(ms / 900, 0, 1);
        double reform = Math.Clamp((ms - 2500) / 600, 0, 1);
        double outEase = HeadEffect.CubicOut(scatter), back = 1 - HeadEffect.CubicOut(reform);
        foreach (var tile in _tiles)
        {
            tile.Move.X = tile.X * outEase * back;
            tile.Move.Y = tile.Y * scatter * scatter * back;
            tile.Rotate.Angle = tile.Angle * outEase * back;
            tile.Image.Opacity = Math.Clamp((1 - 0.92 * scatter * scatter) * back + reform, 0, 1);
            tile.Plate.Opacity = ms < 225 ? 0.45 * ms / 225 : ms < 900 ? 0.45 * (900 - ms) / 675 : 0;
        }
        if (ms >= 3140) { ClearGhost(); _busy = false; }
    }

    private void ClearGhost()
    {
        _frames?.Unsubscribe(Frame);
        _tiles.Clear(); _ghost?.Dispose(); _ghost = null; _start = null;
    }

    protected override Task UndoCoreAsync(TimeSpan duration)
    {
        if (_element != null) _element.PointerEntered -= Enter;
        ClearGhost();
        _lease?.ReleaseImmediate(); _lease = null;
        _element = null; _layer = null; _frames = null; _crumbles = 0; _busy = false;
        return Task.CompletedTask;
    }
}
