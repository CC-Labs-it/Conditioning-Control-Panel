using System.Threading;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;

namespace ConditioningControlPanel.Avalonia.Views.Tabs;

public partial class ChasterTabView
{
    private PerimeterCometAdorner? _linkComet;
    private bool _linking;
    private bool _linkCometPanicked;

    // WPF ChasterTabView.Fx :756: the wait laps the hero at six seconds, ambient-only.
    private void RefreshLinkComet()
    {
        StopLinkComet();
        if (_linking && !_linkCometPanicked && IsEffectivelyVisible && AmbientFxCanvas.Env.AllowAmbientLoops)
            _linkComet = PerimeterCometAdorner.Attach(HeroCard, HeroCard.CornerRadius.TopLeft, 6);
    }

    private void StopLinkComet()
    {
        PerimeterCometAdorner.Detach(_linkComet);
        _linkComet = null;
    }

    private void PostLinkComet()
    {
        var generation = Volatile.Read(ref _fxBurstGeneration);
        Dispatcher.UIThread.Post(() => { if (generation == Volatile.Read(ref _fxBurstGeneration) && _attached) RefreshLinkComet(); }, DispatcherPriority.Loaded);
    }

    private void HookLinkComet()
    {
        AttachedToVisualTree += (_, _) => AmbientFxCanvas.Env.MotionGateChanged += RefreshLinkComet;
        DetachedFromVisualTree += (_, _) => AmbientFxCanvas.Env.MotionGateChanged -= RefreshLinkComet;
        // Visibility propagation and the layer can finish after OnTabShown/Loaded.
        Loaded += (_, _) => PostLinkComet();
        DetachedFromVisualTree += (_, _) => StopLinkComet();
        PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty) return;
            if (!IsVisible) StopLinkComet();
            else PostLinkComet();
        };
    }
}
