// WPF ChasterTabView.Fx.cs:80-89 (hover lifts), :161-182 (GlowDigits, hero clock count-up),
// :662-681 (FxBooked), :756-777 (FxLinking, FxLinked), :899-911 (FxPop), MotionFx.cs:147-167,198-222 (Odometer, CapBloom).
// CTA press squish stays in ChasterTabView.Press.cs (PR #5894).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Chaster;
using ConditioningControlPanel.Services.Safety;
using Env = ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env;
namespace ConditioningControlPanel.Avalonia.Views.Tabs;

public partial class ChasterTabView
{
    private const double HoverLiftScale = 1.02, HoverSeconds = 0.15, PopSeconds = 0.38;
    private const double ClockCountSeconds = 0.9, ClockHoldSeconds = 1.2, CapFillSeconds = 0.6, CapBloomFadeSeconds = 0.45;

    private sealed class ScaleState
    {
        public ScaleTransform Scale = null!; public double BaseTarget = 1, From = 1, To = 1, PopPeak;
        public long StartTicks, PopStartTicks; public bool BaseActive, PopActive; public bool IsBusy => BaseActive || PopActive;
    }

    private Control[] _hoverCards = Array.Empty<Control>();
    private readonly Dictionary<Control, ScaleState> _scales = new();
    private BeatLoop? _fxBeat, _clockOdometer;
    private DropShadowEffect _clockGlow = null!;
    private IDisposable? _fxVis, _numVis, _preVis;
    private long _clockHoldStart, _capBloomStartTicks;
    private bool _clockHolding, _capBloomActive; private double _capBloomRiseSeconds;
    private int _fxBurstGeneration;

    private void FxInit()
    {
        _clockGlow = (DropShadowEffect)this.FindResource("HeroClockGlow")!;
        _hoverCards = new Control[] { StatTab, StatToday, StatRun, BtnPresetGentle, BtnPresetStrict, BtnPresetCirce, BtnPresetCustom };
        foreach (var card in _hoverCards)
        {
            var self = card;
            EnsureScale(self);
            self.PointerEntered += (_, _) => HoverLift(self, true);
            self.PointerExited += (_, _) => HoverLift(self, false);
        }
        AttachedToVisualTree += (_, _) =>
        {
            _fxVis = EffectiveVisibility.Watch(this, OnFxVisibilityChanged);
            _numVis = EffectiveVisibility.Watch(NumbersPanel, SyncHoverStates);
            _preVis = EffectiveVisibility.Watch(PresetRow, SyncHoverStates);
            Env.MotionGateChanged += OnFxMotionGateChanged;
            CoreMods.ModChanged += OnFxModChanged;
            GlowDigits(); SyncHoverStates();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _fxVis?.Dispose(); _numVis?.Dispose(); _preVis?.Dispose(); _fxVis = _numVis = _preVis = null;
            Env.MotionGateChanged -= OnFxMotionGateChanged;
            CoreMods.ModChanged -= OnFxModChanged;
            StopTransientFx();
        };
    }

    internal void StopFxForPanic() { _linkCometPanicked = true; StopTransientFx(); }
    private void StopTransientFx() { Interlocked.Increment(ref _fxBurstGeneration); StopLinkComet(); StopTagTug(); StopBursts(); StopCalendarSheetSwing(); HeroTitle.StopSwings(); foreach (var row in _rowPops.Keys.ToArray()) CancelRowPop(row); StopInteractionFx(resetBase: true); StopClockCountUp(snap: true); StopCalendarDraw(); }
    private void OnFxVisibilityChanged() { if (!IsEffectivelyVisible) StopTransientFx(); else { GlowDigits(); SyncHoverStates(); } }
    private void OnFxMotionGateChanged()
    {
        GlowDigits();
        if (!Env.AllowFeedbackParticles || Env.PanelQuiet) BurstLayer.Stop();
        if (Env.Level != MotionLevel.Full) HeroTitle.StopSwings();
        if (!Env.AllowTransitions) { StopBursts(); StopInteractionFx(resetBase: false); StopClockCountUp(snap: true); }
    }
    private void OnFxModChanged(object? sender, ModPackage mod) => Dispatcher.UIThread.Post(GlowDigits);
    private bool IsScalePopActive(Control el) => _scales.TryGetValue(el, out var s) && s.PopActive;

    /// <summary>WPF ChasterTabView.Fx.cs:662: balance pops and bursts, card shockwaves, tags pop, sheet nudges, padlocks jolt and spark.</summary>
    private void FxBooked(int seconds, string eventId)
    {
        var colour = eventId == CircesTab.JackpotEventId ? JackpotColour : seconds > 0 ? CostColour : EarnColour;
        FxPop(TxtBalance, 1.14);
        BurstAt(TxtBalance, colour, 36);
        Shockwave(StatTab, colour);
        FxPop(PaperTag, 1.06);
        FxPop(TxtTagAmount, 1.12);
        if (CalendarTag.IsVisible) FxPop(CalendarTag, 1.2);
        if (_calendarRing != null) FxPop(_calendarRing, 1.18);
        NudgeCalendarSheet();
        HeroTitle.Jolt();
        if (HeroTitle.IsVisible && HeroTitle.Padlocks.LastOrDefault() is { } padlock)
            BurstAt(padlock, CostColour, 18);
    }

    /// <summary>WPF ChasterTabView.Fx.cs:756: a comet laps the hero rim while the link wait is open.</summary>
    private void FxLinking(bool on) { _linking = on; _linkCometPanicked = false; RefreshLinkComet(); }

    /// <summary>WPF ChasterTabView.Fx.cs:769: the link landed, so the hero throws a shower.</summary>
    private void FxLinked() { BurstAt(HeroCard, JackpotColour, 70); Shockwave(HeroCard, JackpotColour); }

    /// <summary>WPF ChasterTabView.Fx.cs:168: digits glow only when the tier allows glow, capped at the tier blur.</summary>
    internal void GlowDigits()
    {
        var tier = Env.CurrentTier;
        if (!Env.AllowGlow(tier)) { HeroClock.Classes.Remove("hero-clock-glow"); return; }
        (_clockGlow.Color, _clockGlow.Opacity, _clockGlow.BlurRadius) = (Env.GlowColor, 0.45, Math.Min(22, Env.MaxGlowBlurRadius(tier)));
        if (!HeroClock.Classes.Contains("hero-clock-glow")) HeroClock.Classes.Add("hero-clock-glow");
    }

    /// <summary>WPF ChasterTabView.Fx.cs:161 &amp; MotionFx.Odometer: count the lead hero clock digit 0 -> value over 0.9 s.</summary>
    internal void StartClockCountUp()
    {
        StopClockCountUp(snap: false);
        if (_clockLead is not { } lead) return;
        if (!Env.AllowTransitions || !IsEffectivelyVisible || lead.Value < 1) { lead.Block.Text = FormatLead(lead.Value); return; }
        (_clockHolding, _clockHoldStart) = (true, BeatLoop.Time.GetTimestamp());
        _clockOdometer = new BeatLoop(HeroClock, seconds =>
        {
            double p = Math.Clamp(seconds / ClockCountSeconds, 0, 1);
            lead.Block.Text = FormatLead(lead.Value * (1 - (1 - p) * (1 - p)));
            if (p < 1) return;
            lead.Block.Text = FormatLead(lead.Value);
            _clockOdometer?.Stop(); _clockOdometer = null;
        }) { OnParked = () => StopClockCountUp(snap: true) };
        _clockOdometer.Start();
    }

    private void StopClockCountUp(bool snap)
    {
        _clockOdometer?.Stop(); _clockOdometer = null; _clockHolding = false;
        if (snap && _clockLead is { } lead) lead.Block.Text = FormatLead(lead.Value);
    }

    private static string FormatLead(double v) => string.Format(CultureInfo.CurrentCulture, "{0:0}", v);
    private bool IsClockLeadHeld() => _clockOdometer?.IsRunning == true || (_clockHolding && BeatLoop.Time.GetElapsedTime(_clockHoldStart).TotalSeconds < ClockHoldSeconds);

    private void HoverLift(Control card, bool on)
    {
        if (GetOrCreateScale(card) is not { } state) return;
        double target = on ? HoverLiftScale : 1.0, current = state.Scale.ScaleX;
        state.BaseTarget = target;
        if (!Env.AllowTransitions || VisualRoot == null || !IsEffectivelyVisible || Math.Abs(current - target) < 1e-4)
        { state.BaseActive = false; ApplyScale(state); MaybeStopFxBeat(); return; }
        (state.From, state.To, state.StartTicks, state.BaseActive) = (current, target, BeatLoop.Time.GetTimestamp(), true);
        StartFxBeat();
    }

    internal void FxPop(Control element, double peak)
    {
        if (!Env.AllowTransitions || VisualRoot == null || !IsEffectivelyVisible || GetOrCreateScale(element) is not { } state) return;
        (state.PopPeak, state.PopStartTicks, state.PopActive) = (peak, BeatLoop.Time.GetTimestamp(), true);
        StartFxBeat();
    }

    private void StartCapBloom()
    {
        if (!Env.AllowTransitions || VisualRoot == null || !IsEffectivelyVisible) { StopCapBloom(); return; }
        // WPF MotionFx.BarFill rises over 0.12 s (0.48 -> 0.60 s); Gentle visuals lifts that rise to its 300 ms floor.
        (_capBloomActive, _capBloomStartTicks, _capBloomRiseSeconds) = (true, BeatLoop.Time.GetTimestamp(), GentleVisuals.RiseMs(120) / 1000.0);
        CapBloom.Opacity = 0; StartFxBeat();
    }

    private void StopCapBloom() { _capBloomActive = false; CapBloom.Opacity = 0; MaybeStopFxBeat(); }
    private void StartFxBeat() { _fxBeat ??= new BeatLoop(this, _ => StepInteractionFx()) { OnParked = () => StopInteractionFx(resetBase: true) }; _fxBeat.Start(); }
    private void MaybeStopFxBeat() { if (!_capBloomActive && !_scales.Values.Any(s => s.IsBusy)) _fxBeat?.Stop(); }

    /// <summary>Rechecks pointer-over state after visibility changes, refreshes, or rebuilds.</summary>
    internal void SyncHoverStates()
    {
        bool live = VisualRoot != null && IsEffectivelyVisible;
        foreach (var card in _hoverCards)
        {
            bool hovered = live && card.IsEffectivelyVisible && card.IsPointerOver;
            double wanted = hovered ? HoverLiftScale : 1.0;
            if (_scales.TryGetValue(card, out var state))
            { if (Math.Abs(state.BaseTarget - wanted) > 1e-6 || (!hovered && !state.BaseActive && Math.Abs(state.Scale.ScaleX - 1.0) > 1e-4)) HoverLift(card, hovered); }
            else if (hovered) HoverLift(card, true);
        }
    }

    private void StepInteractionFx()
    {
        if (!IsEffectivelyVisible) { StopInteractionFx(resetBase: true); return; }
        bool any = false;
        foreach (var state in _scales.Values) if (state.IsBusy) { ApplyScale(state); if (state.IsBusy) any = true; }
        if (_capBloomActive)
        {
            double t = BeatLoop.Time.GetElapsedTime(_capBloomStartTicks).TotalSeconds;
            double riseStart = CapFillSeconds * 0.8, peakAt = riseStart + _capBloomRiseSeconds, endAt = peakAt + CapBloomFadeSeconds;
            CapBloom.Opacity = t <= riseStart ? 0 : t < peakAt ? Math.Clamp((t - riseStart) / _capBloomRiseSeconds, 0, 1)
                : t < endAt ? Math.Clamp(1 - (t - peakAt) / CapBloomFadeSeconds, 0, 1) : 0;
            if (t >= endAt) _capBloomActive = false; else any = true;
        }
        if (!any) _fxBeat?.Stop();
    }

    private static void ApplyScale(ScaleState state)
    {
        double baseScale = state.BaseTarget, popFactor = 1.0;
        if (state.BaseActive)
        {
            double u = Math.Clamp(BeatLoop.Time.GetElapsedTime(state.StartTicks).TotalSeconds / HoverSeconds, 0, 1);
            baseScale = state.From + (state.To - state.From) * (1 - (1 - u) * (1 - u));
            if (u >= 1) { state.BaseActive = false; baseScale = state.To; }
        }
        if (state.PopActive)
        {
            double u = Math.Clamp(BeatLoop.Time.GetElapsedTime(state.PopStartTicks).TotalSeconds / PopSeconds, 0, 1);
            if (u < 0.35) { double v = u / 0.35; popFactor = 1 + (state.PopPeak - 1) * (1 - (1 - v) * (1 - v)); }
            else { double v = (u - 0.35) / 0.65; popFactor = state.PopPeak + (1 - state.PopPeak) * (v < 0.5 ? 2 * v * v : 1 - 2 * (1 - v) * (1 - v)); }
            if (u >= 1) { state.PopActive = false; popFactor = 1.0; }
        }
        state.Scale.ScaleX = state.Scale.ScaleY = baseScale * popFactor;
    }

    private void StopInteractionFx(bool resetBase)
    {
        _fxBeat?.Stop(); _capBloomActive = false; CapBloom.Opacity = 0;
        foreach (var s in _scales.Values) { s.BaseActive = s.PopActive = false; if (resetBase) s.BaseTarget = 1.0; s.Scale.ScaleX = s.Scale.ScaleY = s.BaseTarget; }
    }

    private ScaleState? GetOrCreateScale(Control el) => _scales.TryGetValue(el, out var s) ? s : EnsureScale(el) is { } sc ? (_scales[el] = new ScaleState { Scale = sc }) : null;

    private static ScaleTransform? EnsureScale(Control el)
    {
        if (!el.IsSet(Visual.RenderTransformOriginProperty)) el.RenderTransformOrigin = RelativePoint.Center;
        if (el.RenderTransform is ScaleTransform s) return s;
        if (el.RenderTransform is TransformGroup g)
            return g.Children.OfType<ScaleTransform>().FirstOrDefault() ?? AddScale(g);
        var fresh = new ScaleTransform(1, 1);
        if (el.RenderTransform is null) { el.RenderTransform = fresh; return fresh; }
        if (el.RenderTransform is TranslateTransform t) { el.RenderTransform = new TransformGroup { Children = { fresh, t } }; return fresh; }
        return null;
    }

    private static ScaleTransform AddScale(TransformGroup g) { var a = new ScaleTransform(1, 1); g.Children.Insert(0, a); return a; }
}
