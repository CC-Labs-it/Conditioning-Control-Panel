// WPF LauncherWindow.Backdrop.cs:26-43,213-275,283-355; Tiles.cs:100-116; Fx.cs:411-439.
using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ConditioningControlPanel.Avalonia.Controls;
using Env = ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

public partial class LauncherWindow
{
    private sealed class DepthLayer
    {
        public readonly TranslateTransform Shift = new();
        public readonly double Pixels;
        public Tween X, Y;
        public DepthLayer(double pixels) => Pixels = pixels;
    }

    // WPF Backdrop.cs: near layers follow the cursor, spirals move against it.
    private readonly DepthLayer[] _depth = { new(18), new(14), new(8), new(-12), new(-8.4) };
    private DateTime _lastParallax = DateTime.MinValue;
    private sealed class ArtDrift
    {
        public Image Art = null!;
        public readonly ScaleTransform Scale = new(1, 1);
        public bool Outward;
        /// <summary>WPF Backdrop.cs:113 `outward`: the tile's own first direction, which every resume heads for again.</summary>
        public bool Home;
        public double From = 1, To, T, Duration, ApplyIn;
    }
    private readonly List<ArtDrift> _artDrifts = new();
    private int _artSeed;
    private readonly ScaleTransform _wordmarkScale = new(1, 1);
    private double _wordmarkTime, _wordmarkApplyIn;

    // WPF Fx.cs:437-469: a 1.1 second pass after a random 25-40 second gap. The gap is a
    // DispatcherTimer as in WPF (StartWordmarkSheenTimer), so the frame clock can stop while it waits;
    // the tick asks for the clock again (EnsureFxClock) only when the pass is due.
    private double _wordmarkSheenElapsed = -1;
    private bool _wordmarkSheenStopped;
    private DispatcherTimer? _wordmarkSheenTimer;

    /// <summary>The armed gap until the next pass, or null while none is waiting (tests).</summary>
    internal TimeSpan? WordmarkSheenGap => _wordmarkSheenTimer is { IsEnabled: true } t ? t.Interval : null;

    private void StartWordmarkSheen()
    {
        _wordmarkSheenStopped = false;
        ResetWordmarkSheenGap();
    }

    private void ResetWordmarkSheenGap()
    {
        ParkWordmarkSheen();
        ArmWordmarkSheenGap();
    }

    private void ArmWordmarkSheenGap()
    {
        if (_wordmarkSheenTimer is null)
        {
            _wordmarkSheenTimer = new DispatcherTimer(DispatcherPriority.Background);
            _wordmarkSheenTimer.Tick += (_, _) => ElapseWordmarkSheenGap();
        }
        _wordmarkSheenTimer.Stop();
        if (_wordmarkSheenStopped) return;
        _wordmarkSheenTimer.Interval = TimeSpan.FromSeconds(Random.Shared.Next(25, 41));
        _wordmarkSheenTimer.Start();
    }

    /// <summary>Hidden, minimised, unfocused or panicked: the visual parks and no gap waits.</summary>
    private void StopWordmarkSheen()
    {
        _wordmarkSheenTimer?.Stop();
        ParkWordmarkSheen();
    }

    /// <summary>WPF OnWordmarkSheenTick: the next gap is armed at once, then the pass runs only while the
    /// launcher is live, focused and ambient loops are allowed (a refused tick waits for the next gap).
    /// Tests call it in place of waiting the 25-40 s.</summary>
    internal void ElapseWordmarkSheenGap()
    {
        if (_wordmarkSheenStopped || _wordmarkSheenTimer is not { IsEnabled: true }) return;
        ArmWordmarkSheenGap();
        if (!FxLive || !_fxActive || !Env.AmbientAllowedByLevel || !Wordmark.IsVisible) return;
        _wordmarkSheenElapsed = 0;
        EnsureFxClock();
    }

    private void ParkWordmarkSheen()
    {
        _wordmarkSheenElapsed = -1;
        WordmarkSheen.Opacity = 0;
    }

    internal static void StopWordmarkSheenForPanic()
    {
        if (_window is not { } w) return;
        w._wordmarkSheenStopped = true;
        w.StopWordmarkSheen();
    }

    /// <summary>One frame of the pass. Busy only while a pass runs: the gap never holds the clock.</summary>
    internal bool StepWordmarkSheen(double dt)
    {
        if (_wordmarkSheenStopped || !_fxActive || !Env.AmbientAllowedByLevel || !Wordmark.IsVisible)
        {
            ParkWordmarkSheen();
            return false;
        }
        if (_wordmarkSheenElapsed < 0) return false;
        _wordmarkSheenElapsed += dt;
        var u = Math.Min(1, _wordmarkSheenElapsed / 1.1);
        var eased = (1 - Math.Cos(Math.PI * u)) / 2;
        ((TranslateTransform)((TransformGroup)WordmarkSheen.RenderTransform!).Children[1]).X =
            -90 + (Wordmark.Bounds.Width + 110) * eased;
        WordmarkSheen.Opacity = 0.3 * (u <= 0.45 ? u / 0.45 : (1 - u) / 0.55);
        if (u >= 1) { ParkWordmarkSheen(); return false; }
        return true;
    }

    private void HookDepth()
    {
        // WPF LauncherWindow.xaml:357-365: only the logo drifts, inside the clipped wordmark.
        WordmarkImage.RenderTransformOrigin = RelativePoint.Center;
        WordmarkImage.RenderTransform = _wordmarkScale;
        GlowLayer.RenderTransform = _depth[0].Shift;
        PoolLayer.RenderTransform = _depth[1].Shift;
        Ambient.RenderTransform = _depth[2].Shift;
        AddHandler(PointerMovedEvent, (_, e) => { MoveDepth(e.GetPosition(this)); TrailAt(e.GetPosition(TrailCanvas)); }, handledEventsToo: true);
        PointerExited += (_, _) => TargetDepth(0, 0);
    }

    internal void MoveDepth(Point at)
    {
        if (!_fxActive || !FxLive || !TiltAllowed || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        var now = LauncherSfx.Clock.GetUtcNow().UtcDateTime;
        if ((now - _lastParallax).TotalMilliseconds < 33) return;
        _lastParallax = now;
        TargetDepth(Math.Clamp(at.X / Bounds.Width * 2 - 1, -1, 1),
            Math.Clamp(at.Y / Bounds.Height * 2 - 1, -1, 1));
    }

    private void TargetDepth(double nx, double ny)
    {
        foreach (var d in _depth)
        {
            double seconds = TiltAllowed && FxLive ? 0.26 : 0;
            d.X.Go(d.Shift.X, nx * d.Pixels, seconds);
            d.Y.Go(d.Shift.Y, ny * d.Pixels, seconds);
            if (seconds == 0) { d.Shift.X = d.X.To; d.Shift.Y = d.Y.To; }
        }
        EnsureFxClock();
    }

    private void ResetWordmarkDrift()
    {
        _wordmarkTime = 0;
        _wordmarkScale.ScaleX = _wordmarkScale.ScaleY = 1;
    }

    private void ParkDepth()
    {
        ResetWordmarkDrift();
        foreach (var d in _depth)
        {
            d.X.On = d.Y.On = false;
            d.Shift.X = d.Shift.Y = 0;
        }
    }

    internal void DecorateArt(Image art)
    {
        _artDrifts.RemoveAll(d => d.Art.Parent == null || !GamesGrid.IsVisualAncestorOf(d.Art));
        bool outward = (_artSeed++ & 1) == 0;
        var d = new ArtDrift { Art = art, Outward = outward, Home = outward };
        art.RenderTransformOrigin = RelativePoint.Center;
        art.RenderTransform = d.Scale;
        NextArtLeg(d);
        _artDrifts.Add(d);
        // Register before HoverPop: the drift pauses before its rig wraps our scale.
        art.PointerExited += (_, _) => ResumeArtLeg(d);
        HoverPop.SetIsEnabled(art, true);
    }

    /// <summary>WPF ResumeKenBurns (Backdrop.cs:299-321): a resume after a hover or a park heads for the tile's own
    /// first target again (the other end when already there), over 14 s scaled by the distance.</summary>
    private static void ResumeArtLeg(ArtDrift d)
    {
        d.Outward = d.Home;
        NextArtLeg(d);
    }

    /// <summary>WPF UnparkFx -> StartKenBurns (Backdrop.cs:283-295): every drift not under the pointer resumes.</summary>
    private void ResumeArtDrifts()
    {
        foreach (var d in _artDrifts)
            if (!d.Art.IsPointerOver) ResumeArtLeg(d);
    }

    private static void NextArtLeg(ArtDrift d)
    {
        d.From = d.Scale.ScaleX;
        d.To = d.Outward ? 1.07 : 1;
        if (Math.Abs(d.From - d.To) < 0.002) d.To = d.Outward ? 1 : 1.07;
        d.Duration = 14 * Math.Abs(d.To - d.From) / 0.07;
        d.T = d.ApplyIn = 0;
    }

    private bool StepDepth(double dt)
    {
        bool busy = false;
        foreach (var d in _depth)
        {
            if (d.X.On) { d.Shift.X = d.X.Step(dt); busy = true; }
            if (d.Y.On) { d.Shift.Y = d.Y.Step(dt); busy = true; }
        }
        if (!_fxActive || !Env.AmbientAllowedByLevel) return busy;
        _wordmarkTime += dt;
        if ((_wordmarkApplyIn -= dt) <= 0)
        {
            _wordmarkApplyIn = 0.1;
            double u = _wordmarkTime % 80 / 40;
            if (u > 1) u = 2 - u;
            _wordmarkScale.ScaleX = _wordmarkScale.ScaleY = 1 + 0.04 * (1 - Math.Cos(Math.PI * u)) / 2;
        }
        busy = true;
        if (PerfLow) return busy;
        foreach (var d in _artDrifts)
        {
            if (d.Art.IsPointerOver) continue;
            busy = true;
            d.T += dt;
            if ((d.ApplyIn -= dt) > 0) continue;
            d.ApplyIn = 1.0 / 12;
            double u = Math.Min(1, d.T / d.Duration);
            d.Scale.ScaleX = d.Scale.ScaleY = d.From + (d.To - d.From) * (1 - Math.Cos(Math.PI * u)) / 2;
            if (u >= 1) { d.Outward = d.To < 1.035; NextArtLeg(d); }
        }
        return busy;
    }
}
