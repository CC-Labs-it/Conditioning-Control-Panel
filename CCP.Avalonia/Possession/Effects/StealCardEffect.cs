// WPF Services/Possession/Effects/StealCardEffect.cs:31-193,279-371.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.VisualTree;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Possession;

namespace ConditioningControlPanel.Avalonia.Possession;

internal sealed class StealCardEffect : PossessionEffectBase
{
    private static readonly PossessionRole[] Card = { PossessionRole.Card };
    private readonly HashSet<string> _stolen = new(StringComparer.Ordinal);
    private LockdownService? _hooked;
    private PossessionGhost? _ghost;
    private ScaleTransform? _scale;
    private TranslateTransform? _translate;

    public override string Id => "stealcard";
    public override PossessionRung MinRung => PossessionRung.Collapse;
    public override bool IsBig => true;
    public override double Weight => 3;
    public override TimeSpan HoldFor => TimeSpan.FromSeconds(120);
    public override IReadOnlyList<PossessionRole> Roles => Card;

    protected override bool CanApplyCore(PossessionContext ctx, PossessionTarget? target)
    {
        var lockdown = LockdownService.Current;
        if (!ReferenceEquals(_hooked, lockdown))
        {
            if (_hooked != null) _hooked.LockdownActivated -= Reset;
            _hooked = lockdown;
            if (_hooked != null) _hooked.LockdownActivated += Reset;
            _stolen.Clear();
        }
        if (ctx.Host is not IAvaloniaPossessionHost host || host.GhostLayer is not { } layer ||
            target?.Visual is not Control card || card is Window || IsWindowChrome(card) || _stolen.Contains(target.Key) ||
            CoreEngine.Video?.IsPlaying == true || PossessionTree.IsOffLimits(card)) return false;
        if (host.BoundsOnGhostLayer(card) is not { } bounds || bounds.Width < 40 || bounds.Height < 24 ||
            (layer.Bounds.Width > 0 && bounds.Width > layer.Bounds.Width * .8) ||
            (layer.Bounds.Height > 0 && bounds.Height > layer.Bounds.Height * .7)) return false;
        return card.GetVisualDescendants().OfType<Control>().Any(c =>
            !IsWindowChrome(c) && c.IsEffectivelyVisible && c.IsEffectivelyEnabled && c.Bounds.Width > 0 && c.Bounds.Height > 0 &&
            c is Button or ToggleButton or Slider or ComboBox or TextBox or ListBoxItem);
    }

    // WPF PossessionEffectBase.cs:328 and StealCardEffect.cs:68,212.
    private static bool IsWindowChrome(Control control)
    {
        var name = control.Name ?? string.Empty;
        return name.Contains("close", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("minimi", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("maximi", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("titlebar", StringComparison.OrdinalIgnoreCase);
    }

    private void Reset() => _stolen.Clear();

    protected override async Task ApplyCoreAsync(PossessionContext ctx, PossessionTarget? target, CancellationToken ct)
    {
        if (target?.Visual is not Control card || ctx.Host is not IAvaloniaPossessionHost host || host.GhostLayer is not { } layer) return;
        var ghost = PossessionGhost.Capture(card, layer);
        if (ghost == null) return;
        _ghost = ghost;
        _stolen.Add(target.Key);
        ghost.Hide(true);
        _scale = new ScaleTransform(1, 1);
        ghost.Image.RenderTransformOrigin = RelativePoint.Center;
        ghost.Image.RenderTransform = _scale;
        var warden = PossessionAvaloniaHead.Warden;
        AvatarTubeWindow? tube = null;
        var lease = warden?.BeginSteal(ct, out tube);
        if (lease == null)
        {
            await AnimateAsync(ghost, _scale, 1, .06, 700, ct);
            return;
        }
        try
        {
            Point mouth;
            try
            {
                var a = card.PointToScreen(default);
                var b = card.PointToScreen(new Point(card.Bounds.Width, card.Bounds.Height));
                await tube!.GlideToScreenRectAsync(new PixelRect(a, new PixelSize(b.X - a.X, b.Y - a.Y)), lease.Token);
                lease.Token.ThrowIfCancellationRequested();
                await Task.Delay(500, lease.Token);
                var size = PixelSize.FromSize(new Size(tube.Width, tube.Height), tube.DesktopScaling);
                mouth = layer.PointToClient(new PixelPoint(tube.Position.X + size.Width / 2, tube.Position.Y + size.Height / 2));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Serilog.Log.Warning("Steal card tube glide failed: {Error}", ex.Message);
                await AnimateAsync(ghost, _scale, 1, .06, 700, lease.Token);
                return;
            }
            var centre = new Point(Canvas.GetLeft(ghost.Image) + ghost.Image.Width / 2, Canvas.GetTop(ghost.Image) + ghost.Image.Height / 2);
            _translate = new TranslateTransform();
            var group = new TransformGroup();
            group.Children.Add(_scale); group.Children.Add(_translate);
            ghost.Image.RenderTransform = group;
            await AnimateAsync(ghost, _scale, 1, .06, 700, lease.Token, _translate, mouth - centre);
        }
        finally { _ = warden!.EndStealAsync(lease, tube!); }
    }

    protected override async Task UndoCoreAsync(TimeSpan duration)
    {
        var ghost = _ghost;
        var scale = _scale;
        try
        {
            if (ghost != null && scale != null && duration > TimeSpan.Zero)
                await AnimateAsync(ghost, scale, scale.ScaleX, 1, Math.Clamp(duration.TotalMilliseconds, 260, 650), CancellationToken.None, _translate, default);
        }
        finally
        {
            ghost?.Dispose();
            _ghost = null;
            _scale = null;
            _translate = null;
        }
    }

    internal static void ApplyFrame(Image image, ScaleTransform scale, double from, double to, double opacityFrom, double t)
    {
        var eased = to < from ? t * t * t : 1 - Math.Pow(1 - t, 3);
        scale.ScaleX = scale.ScaleY = from + (to - from) * eased;
        // WPF StealCardEffect.cs:170-172 fades in over the first 40% of the return.
        var fadeT = to < from ? t : Math.Min(t / .4, 1);
        var fade = to < from ? eased : 1 - Math.Pow(1 - fadeT, 3);
        image.Opacity = opacityFrom + ((to < from ? 0 : 1) - opacityFrom) * fade;
    }

    private static async Task AnimateAsync(PossessionGhost ghost, ScaleTransform scale, double from, double to, double ms, CancellationToken ct, TranslateTransform? translate = null, Vector destination = default)
    {
        var start = Environment.TickCount64;
        var opacityFrom = ghost.Image.Opacity;
        var origin = new Vector(translate?.X ?? 0, translate?.Y ?? 0);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var t = Math.Clamp((Environment.TickCount64 - start) / ms, 0, 1);
            ApplyFrame(ghost.Image, scale, from, to, opacityFrom, t);
            if (translate != null)
            {
                var eased = to < from ? t * t * t : 1 - Math.Pow(1 - t, 3);
                translate.X = origin.X + (destination.X - origin.X) * eased;
                translate.Y = origin.Y + (destination.Y - origin.Y) * eased;
            }
            if (t >= 1) return;
            await Task.Delay(28, ct);
        }
    }
}
