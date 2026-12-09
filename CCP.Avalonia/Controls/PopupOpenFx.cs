using System;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media.Transformation;
using Avalonia.Threading;

namespace ConditioningControlPanel.Avalonia.Controls;

/// <summary>
/// WPF <c>Popup.PopupAnimation</c> on open, for popups whose open and close the head drives directly (a combo box's
/// <c>IsDropDownOpen</c>, a help card's or a menu's own <c>IsOpen</c>). WPF's Popup runs both over its fixed
/// <c>AnimationDelayTime</c> of 150 ms with a plain linear DoubleAnimation on the popup root:
/// <list type="bullet">
/// <item><c>Slide</c>: the content's TranslateTransform.Y from minus its height to 0, clipped by the popup window, so
/// the list unrolls down from the edge it hangs from (from plus its height when the popup flipped above).</item>
/// <item><c>Fade</c>: opacity 0 to 1.</item>
/// </list>
/// With transitions off (Motion Off, or the system's animation setting) the popup opens at rest. The close is left to
/// the owner here; <see cref="InputPopupFx"/> carries the fade-out for the submenus whose open it owns.
/// </summary>
public static class PopupOpenFx
{
    public enum Motion { None, Fade, Slide }

    /// <summary>WPF Popup.AnimationDelayTime: 150 ms.</summary>
    public const int DurationMs = 150;
    /// <summary>How long after the motion the Transitions are taken off again (a margin past the last frame).</summary>
    private const int SettleMs = 60;

    public static readonly AttachedProperty<Motion> AnimationProperty =
        AvaloniaProperty.RegisterAttached<Popup, Motion>("Animation", typeof(PopupOpenFx));

    private static readonly AttachedProperty<object?> RunProperty =
        AvaloniaProperty.RegisterAttached<Control, object?>("Run", typeof(PopupOpenFx));

    public static Motion GetAnimation(Popup p) => p.GetValue(AnimationProperty);
    public static void SetAnimation(Popup p, Motion v) => p.SetValue(AnimationProperty, v);

    /// <summary>Test seam: the motion gate (AmbientFxCanvas.Env.AllowTransitions).</summary>
    internal static Func<bool> Allowed = () => AmbientFxCanvas.Env.AllowTransitions;

    static PopupOpenFx()
    {
        AnimationProperty.Changed.AddClassHandler<Popup>((p, e) =>
        {
            p.Opened -= OnOpened;
            if (e.NewValue is Motion m && m != Motion.None) p.Opened += OnOpened;
        });
    }

    private static void OnOpened(object? sender, EventArgs e)
    {
        if (sender is not Popup popup || popup.Child is not Control child) return;
        Play(popup, child, GetAnimation(popup));
    }

    /// <summary>Starts the open motion on <paramref name="child"/>; internal so a test can drive it without a window.</summary>
    internal static void Play(Popup popup, Control child, Motion motion)
    {
        try
        {
            child.Transitions = null;
            if (motion == Motion.None || !Allowed())
            {
                child.Opacity = 1;
                if (motion == Motion.Slide) child.RenderTransform = null;
                return;
            }
            var duration = TimeSpan.FromMilliseconds(DurationMs);
            if (motion == Motion.Fade)
            {
                child.Opacity = 0;
                child.Transitions = new Transitions { new DoubleTransition { Property = Visual.OpacityProperty, Duration = duration } };
                child.Opacity = 1;
            }
            else
            {
                double height = child.Bounds.Height;
                if (height <= 0) { child.Measure(Size.Infinity); height = child.DesiredSize.Height; }
                double from = OpensAbove(popup, child) ? height : -height;
                child.RenderTransform = TransformOperations.Parse(FormattableString.Invariant($"translateY({from}px)"));
                child.Transitions = new Transitions { new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = duration } };
                child.RenderTransform = TransformOperations.Parse("none");
            }
            // WPF's animations are FillBehavior Stop/HoldEnd on the popup root and gone with it: drop the transition
            // once it has run, so nothing else that later moves the child rides it.
            var run = new object();
            child.SetValue(RunProperty, run);
            DispatcherTimer.RunOnce(() => { if (ReferenceEquals(child.GetValue(RunProperty), run)) child.Transitions = null; },
                duration + TimeSpan.FromMilliseconds(SettleMs));
        }
        catch (Exception ex) { Serilog.Log.Debug("PopupOpenFx: {E}", ex.Message); }
    }

    /// <summary>WPF's animateFromBottom: the popup landed above its target (it flipped), so it slides up into place.</summary>
    private static bool OpensAbove(Popup popup, Control child)
    {
        try
        {
            if (popup.PlacementTarget is not Visual target) return false;
            var c = child.PointToScreen(new Point(0, 0));
            var t = target.PointToScreen(new Point(0, 0));
            return c.Y < t.Y;
        }
        catch { return false; }
    }
}
