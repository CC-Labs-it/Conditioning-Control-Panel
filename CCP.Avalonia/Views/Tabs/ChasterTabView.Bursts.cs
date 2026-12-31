// PORTED from ConditioningControlPanel/Views/Tabs/ChasterTabView.Fx.cs:683-752 (FxPreset, FxKeyTurned, FxRow,
// FxSwitch, FxConsentShown, FxConsentOk) and :944-998 (BurstAt, Shockwave, Ring); callers WPF ChasterTabView.xaml.cs
// :1012,1020,1034,1166,1182-1183,1401. Panic (StopFxForPanic) stops every burst, ring and key flicker.
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Services.Chaster;
using Env = ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env;

namespace ConditioningControlPanel.Avalonia.Views.Tabs;

public partial class ChasterTabView
{
    private const double ShockwaveMs = 480, ShockwaveFrom = 16, ShockwaveTo = 260, KeyFlickerStepMs = 28, KeyFlickerMs = 260;
    private static readonly Color JackpotColour = Color.FromRgb(0xE0, 0xB0, 0x52), CustomColour = Color.FromRgb(0xC9, 0xA6, 0xFF);

    private sealed record ShockRing(Ellipse Ring, ScaleTransform Scale, long Start, double DelayMs, double Alpha);
    private readonly List<ShockRing> _rings = new();
    private BeatLoop? _ringBeat, _keyFlicker;
    private List<ScaleTransform> _flickerRows = new();
    private long _flickerStart;

    internal static Color PresetColour(string id) =>
        id == TabPresets.Gentle ? EarnColour : id == TabPresets.Strict ? CostColour : id == TabPresets.Circe ? JackpotColour : CustomColour;

    private void FxPreset(Control tile, Color hue) { FxPop(tile, 1.05); BurstAt(tile, hue, 44); Shockwave(tile, hue); }

    /// <summary>A key turned: the rows it opens light one after another, 28 ms apart (to 1.06 at 40 % of 260 ms).</summary>
    private void FxKeyTurned()
    {
        StopKeyFlicker();
        if (!Env.AllowTransitions || !IsEffectivelyVisible) return;
        _flickerRows = _priceToggles.Values.Where(r => r.IsChecked == true).Select(r => EnsureScale(r)).OfType<ScaleTransform>().ToList();
        if (_flickerRows.Count == 0) return;
        _flickerStart = BeatLoop.Time.GetTimestamp();
        _keyFlicker = new BeatLoop(this, _ => StepKeyFlicker()) { OnParked = StopKeyFlicker };
        _keyFlicker.Start();
    }

    private void StepKeyFlicker()
    {
        double ms = BeatLoop.Time.GetElapsedTime(_flickerStart).TotalMilliseconds;
        for (int i = 0; i < _flickerRows.Count; i++)
        {
            double u = Math.Clamp((ms - KeyFlickerStepMs * i) / KeyFlickerMs, 0, 1);
            _flickerRows[i].ScaleX = _flickerRows[i].ScaleY = u < 0.4
                ? 1 + 0.06 * (1 - (1 - u / 0.4) * (1 - u / 0.4))
                : 1.06 - 0.06 * InOut((u - 0.4) / 0.6);
        }
        if (ms >= KeyFlickerStepMs * (_flickerRows.Count - 1) + KeyFlickerMs) StopKeyFlicker();
    }

    private void StopKeyFlicker()
    {
        _keyFlicker?.Stop(); _keyFlicker = null;
        foreach (var s in _flickerRows) s.ScaleX = s.ScaleY = 1;
        _flickerRows.Clear();
    }

    private void FxRow(ToggleButton row, bool on)
    {
        if (on && row.BorderBrush is ISolidColorBrush hue) BurstAt(row, hue.Color, 16);
    }

    private void FxSwitch(bool on)
    {
        FxPop(SwitchPill, 1.08);
        if (on) { BurstAt(SwitchPill, CostColour, 30); Shockwave(SwitchPill, CostColour); }
    }

    /// <summary>WPF MotionFx.StaggerIn on the one card (MotionFx.cs:187-223): a 220 ms fade AND a 10 px rise over
    /// 260 ms. The slide is attached there because Fx.cs:99-107 gives ConsentCard a scale + translate group at load,
    /// which StaggerIn's EnsureTranslate finds.</summary>
    private void FxConsentShown()
    {
        FinishArrival();
        if (!Env.AllowTransitions) return;
        ConsentCard.Opacity = 0;
        var slide = new TranslateTransform { Y = 10 };
        if (ConsentCard.RenderTransform is TransformGroup group) group.Children.Add(slide);
        else if (ConsentCard.RenderTransform is Transform existing) ConsentCard.RenderTransform = new TransformGroup { Children = { existing, slide } };
        else ConsentCard.RenderTransform = slide;
        _arrivalCards.Add((ConsentCard, slide, 0));
        _arrivalRiseMs = ConditioningControlPanel.Services.Safety.GentleVisuals.RiseMs(220);
        _arrivalSlideMs = ConditioningControlPanel.Services.Safety.GentleVisuals.RiseMs(260);
        _arrivalStart = ArrivalTime.GetTimestamp();
        _arrivalBeat ??= new BeatLoop(this, _ => StepArrival());
        _arrivalBeat.Start();
    }

    private void FxConsentOk() { BurstAt(BtnConsentOk, JackpotColour, 44); Shockwave(BtnConsentOk, JackpotColour); FxPop(SwitchPill, 1.1); }

    private void BurstAt(Control anchor, Color colour, int count)
    {
        // BurstLayer.Burst holds AllowFeedbackParticles; WPF BurstAt (MotionFx.AllowParticles) also stands down under PanelQuiet.
        if (Env.PanelQuiet || !anchor.IsEffectivelyVisible || anchor.Bounds.Width <= 0 || anchor.Bounds.Height <= 0) return;
        if (anchor.TranslatePoint(new Point(anchor.Bounds.Width / 2, anchor.Bounds.Height / 2), BurstHost) is not { } centre) return;
        // The small canvas moves to the anchor: a burst's travel and dot size scale with its canvas.
        Canvas.SetLeft(BurstLayer, centre.X - BurstLayer.Width / 2);
        Canvas.SetTop(BurstLayer, centre.Y - BurstLayer.Height / 2);
        BurstLayer.Burst(BurstLayer.Width / 2, BurstLayer.Height / 2, colour, count);
    }

    /// <summary>Two rings out of the anchor's centre: a bright one and a thin echo 90 ms behind.</summary>
    private void Shockwave(Control anchor, Color colour)
    {
        if (!Env.AllowTransitions || !anchor.IsEffectivelyVisible || anchor.Bounds.Width <= 0) return;
        if (anchor.TranslatePoint(new Point(anchor.Bounds.Width / 2, anchor.Bounds.Height / 2), ShockwaveCanvas) is not { } centre) return;
        Ring(centre, colour, 0, 2.2, 0.85);
        Ring(centre, colour, 90, 1.5, 0.45);
        _ringBeat ??= new BeatLoop(ShockwaveCanvas, _ => StepRings()) { OnParked = StopRings };
        _ringBeat.Start();
    }

    private void Ring(Point centre, Color colour, double delayMs, double thickness, double alpha)
    {
        double start = ShockwaveFrom / ShockwaveTo;
        var scale = new ScaleTransform(start, start);
        var ring = new Ellipse
        {
            Width = ShockwaveTo, Height = ShockwaveTo, Stroke = new SolidColorBrush(colour), StrokeThickness = thickness,
            Opacity = 0, IsHitTestVisible = false, RenderTransformOrigin = RelativePoint.Center, RenderTransform = scale,
        };
        Canvas.SetLeft(ring, centre.X - ShockwaveTo / 2);
        Canvas.SetTop(ring, centre.Y - ShockwaveTo / 2);
        ShockwaveCanvas.Children.Add(ring);
        _rings.Add(new ShockRing(ring, scale, BeatLoop.Time.GetTimestamp(), delayMs, alpha));
    }

    /// <summary>16 to 260 px over 480 ms (quad out), alpha to 80 % by 35 %, then to nothing.</summary>
    private void StepRings()
    {
        double start = ShockwaveFrom / ShockwaveTo;
        foreach (var r in _rings.ToArray())
        {
            double u = (BeatLoop.Time.GetElapsedTime(r.Start).TotalMilliseconds - r.DelayMs) / ShockwaveMs;
            if (u < 0) continue;
            if (u >= 1) { ShockwaveCanvas.Children.Remove(r.Ring); _rings.Remove(r); continue; }
            r.Scale.ScaleX = r.Scale.ScaleY = start + (1 - start) * (1 - (1 - u) * (1 - u));
            r.Ring.Opacity = u < 0.35 ? r.Alpha * (1 - 0.2 * u / 0.35) : r.Alpha * 0.8 * (1 - (u - 0.35) / 0.65);
        }
        if (_rings.Count == 0) _ringBeat?.Stop();
    }

    private void StopRings()
    {
        _ringBeat?.Stop();
        foreach (var r in _rings) ShockwaveCanvas.Children.Remove(r.Ring);
        _rings.Clear();
    }

    private void StopBursts() { BurstLayer.Stop(); StopRings(); StopKeyFlicker(); FinishArrival(); }

    private static double InOut(double v) => v < 0.5 ? 2 * v * v : 1 - 2 * (1 - v) * (1 - v);
}
