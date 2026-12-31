using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using Env = ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env;

namespace ConditioningControlPanel.Avalonia.Views.Tabs;

public partial class ChasterTabView
{
    internal static TimeProvider ArrivalTime = TimeProvider.System;
    private readonly List<(Control Card, TranslateTransform Slide, int Delay)> _arrivalCards = new();
    private IDisposable? _arrivalVisibility;
    private BeatLoop? _arrivalBeat;
    private long _arrivalStart;
    private bool _arrivalShown;
    private int _arrivalRiseMs = 220;
    private int _arrivalSlideMs = 260;
    private int _arrivalGeneration;

    private void InitArrival()
    {
        AttachedToVisualTree += (_, _) =>
        {
            _arrivalVisibility = EffectiveVisibility.Watch(this, ArrivalVisibilityChanged);
            Env.MotionGateChanged += ArrivalMotionChanged;
            ArrivalVisibilityChanged();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _arrivalVisibility?.Dispose(); _arrivalVisibility = null;
            Env.MotionGateChanged -= ArrivalMotionChanged;
            _arrivalShown = false;
            FinishArrival();
        };
    }

    private void ArrivalVisibilityChanged()
    {
        bool shown = IsEffectivelyVisible;
        if (shown == _arrivalShown) return;
        _arrivalShown = shown;
        if (!shown) { FinishArrival(); return; }
        int generation = _arrivalGeneration;
        Dispatcher.UIThread.Post(() => { if (generation == _arrivalGeneration && _arrivalShown && IsEffectivelyVisible) StartArrival(); }, DispatcherPriority.Loaded);
    }

    private void ArrivalMotionChanged() { if (!Env.AllowTransitions) FinishArrival(); }

    private void StartArrival()
    {
        FinishArrival();
        if (!Env.AllowTransitions) return;
        IEnumerable<Control> cards = FactRow.IsVisible
            ? new Control[] { HeroCard }.Concat(FactRow.Children.OfType<Control>())
            : new Control[] { HeroCard, StatTab, StatToday, StatRun, PricesHeader, BtnPresetGentle, BtnPresetStrict,
                BtnPresetCirce, BtnPresetCustom, CostBoard, EarnBoard, JackpotRow, FootRow };
        int slot = 0;
        foreach (var card in cards)
        {
            if (!card.IsEffectivelyVisible) continue;
            var slide = card.RenderTransform as TranslateTransform ?? new TranslateTransform();
            slide.Y = 10;
            if (card.RenderTransform == slide) { }
            else if (card.RenderTransform is TransformGroup group) group.Children.Add(slide);
            else if (card.RenderTransform is Transform existing) card.RenderTransform = new TransformGroup { Children = { existing, slide } };
            else card.RenderTransform = slide;
            card.Opacity = 0;
            _arrivalCards.Add((card, slide, 40 * Math.Min(slot++, 6)));
        }
        // Gentle visuals: a fade only lengthens, with the 300 ms rise floor.
        _arrivalRiseMs = ConditioningControlPanel.Services.Safety.GentleVisuals.RiseMs(220);
        _arrivalSlideMs = ConditioningControlPanel.Services.Safety.GentleVisuals.RiseMs(260);
        _arrivalStart = ArrivalTime.GetTimestamp();
        if (_arrivalCards.Count == 0) return;
        _arrivalBeat ??= new BeatLoop(this, _ => StepArrival());
        _arrivalBeat.Start();
    }

    internal void StepArrival()
    {
        if (!IsEffectivelyVisible || !Env.AllowTransitions) { FinishArrival(); return; }
        double ms = ArrivalTime.GetElapsedTime(_arrivalStart).TotalMilliseconds;
        foreach (var (card, slide, delay) in _arrivalCards)
        {
            double p = Math.Clamp((ms - delay) / _arrivalRiseMs, 0, 1);
            card.Opacity = 1 - (1 - p) * (1 - p);
            double rise = Math.Clamp((ms - delay) / _arrivalSlideMs, 0, 1);
            slide.Y = 10 * (1 - rise) * (1 - rise);
        }
        if (ms >= 240 + _arrivalSlideMs) FinishArrival();
    }

    internal void FinishArrival()
    {
        _arrivalGeneration++;
        _arrivalBeat?.Stop();
        foreach (var (card, slide, _) in _arrivalCards) { card.Opacity = 1; slide.Y = 0; if (card.RenderTransform is TransformGroup group) group.Children.Remove(slide); }
        _arrivalCards.Clear();
    }
}
