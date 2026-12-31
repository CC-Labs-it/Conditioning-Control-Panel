using System;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace ConditioningControlPanel.Avalonia.Controls
{
    /// <summary>
    /// One wheel notch moves a plain ScrollViewer 48 DIP, as on WPF, instead of Avalonia's 50.
    ///
    /// <para>WPF: <c>ScrollViewer.OnMouseWheel</c> calls <c>ScrollContentPresenter.MouseWheelDown/Up</c>, which move
    /// the offset by the constant <c>ScrollViewer._mouseWheelDelta</c> = 48 (dotnet/wpf ScrollContentPresenter.cs
    /// MouseWheelUp/Down, ScrollViewer.cs:2919). The system "lines per notch" setting is NOT read there (only a
    /// VirtualizingStackPanel with item or pixel scrolling reads it), so neither is it here. Avalonia 12.2.1's
    /// <c>ScrollContentPresenter.OnPointerWheelChanged</c> moves <c>delta * 50</c>; with the panel inside the shell's
    /// Viewbox that was the 55 DIP per notch the desk run measured (1210 item 6) where WPF draws 48 x the same scale.</para>
    ///
    /// <para>How: Avalonia keeps the 50 in a protected override, so this runs beside it for every
    /// ScrollContentPresenter in the app, the custom ScrollViewer templates included. On the way down the presenter
    /// notes its offset; on the way back up, right after its own wheel handler ran, a move that is exactly
    /// Avalonia's (old offset minus delta x 50, clamped) is replaced by WPF's (old offset minus delta x 48, clamped).
    /// Anything else that moved it (a custom handler such as <c>Helpers/ParentWheel</c>, snap points, a logical
    /// scroller with its own ScrollSize) leaves a different offset and is not touched, and a notch a control inside
    /// took (KeywordTriggersPanel, the skill tree, the Deeper timeline, the leaderboard) never reaches it.</para>
    ///
    /// <para>Kept on purpose: the step scales with the notch fraction (a precision touchpad's small deltas move
    /// a little), where WPF moves 48 for every wheel message whatever its size; a notched wheel (delta 1) is the
    /// same on both. Avalonia's scroll chaining (a nested viewer at its end hands the notch outward) and its
    /// Shift+wheel sideways scroll also stay; the sideways step is WPF's 48 too (MouseWheelLeft/Right).</para>
    /// </summary>
    internal static class WpfWheelStep
    {
        /// <summary>WPF ScrollViewer._mouseWheelDelta.</summary>
        internal const double WpfStep = 48;

        /// <summary>Avalonia 12.2.1 ScrollContentPresenter.OnPointerWheelChanged, non-logical case.</summary>
        internal const double AvaloniaStep = 50;

        private sealed class Seen
        {
            public PointerWheelEventArgs? Args;
            public Vector Offset;
        }

        private static readonly ConditionalWeakTable<ScrollContentPresenter, Seen> Before = new();
        private static bool _installed;

        internal static void Install()
        {
            if (_installed) return;
            _installed = true;
            InputElement.PointerWheelChangedEvent.AddClassHandler<ScrollContentPresenter>(OnTunnel,
                RoutingStrategies.Tunnel, handledEventsToo: true);
            // Registered after InputElement's own class handler (its static constructor), so this runs right after
            // the presenter's OnPointerWheelChanged at the same element on the bubble pass.
            InputElement.PointerWheelChangedEvent.AddClassHandler<ScrollContentPresenter>(OnBubble,
                RoutingStrategies.Bubble, handledEventsToo: true);
        }

        private static void OnTunnel(ScrollContentPresenter p, PointerWheelEventArgs e)
        {
            var seen = Before.GetOrCreateValue(p);
            seen.Args = e;
            seen.Offset = p.Offset;
        }

        private static void OnBubble(ScrollContentPresenter p, PointerWheelEventArgs e)
        {
            if (!Before.TryGetValue(p, out var seen) || !ReferenceEquals(seen.Args, e)) return;
            seen.Args = null;
            var old = seen.Offset;
            var now = p.Offset;
            if (now == old) return;
            if (p.Child is global::Avalonia.Controls.Primitives.ILogicalScrollable { IsLogicalScrollEnabled: true }) return;

            var delta = WheelDelta(e, p.FlowDirection);
            var avalonia = Step(old, delta, p.Extent, p.Viewport, AvaloniaStep);
            if (now != avalonia) return;   // someone else moved it, or snap points did: not Avalonia's plain step
            var wpf = Step(old, delta, p.Extent, p.Viewport, WpfStep);
            if (wpf != now) p.SetCurrentValue(ScrollContentPresenter.OffsetProperty, wpf);
        }

        /// <summary>The delta the presenter scrolls by: Shift on a vertical-only wheel swaps to sideways, and a
        /// right-to-left flow mirrors X (Avalonia ScrollContentPresenter.OnPointerWheelChanged).</summary>
        internal static Vector WheelDelta(PointerWheelEventArgs e, FlowDirection flow)
        {
            var delta = e.Delta;
            if (e.KeyModifiers == KeyModifiers.Shift && Math.Abs(delta.X) < 1e-12) return new Vector(delta.Y, delta.X);
            return flow == FlowDirection.RightToLeft ? delta.WithX(-delta.X) : delta;
        }

        /// <summary>The offset after one wheel message at <paramref name="step"/> DIP a notch, clamped to the
        /// scrollable range, on each axis that can scroll (the same arithmetic as Avalonia's presenter).</summary>
        internal static Vector Step(Vector old, Vector delta, Size extent, Size viewport, double step)
        {
            double x = old.X, y = old.Y;
            if (extent.Height > viewport.Height)
            {
                y += -delta.Y * step;
                y = Math.Max(y, 0);
                y = Math.Min(y, extent.Height - viewport.Height);
            }
            if (extent.Width > viewport.Width)
            {
                x += -delta.X * step;
                x = Math.Max(x, 0);
                x = Math.Min(x, extent.Width - viewport.Width);
            }
            return new Vector(x, y);
        }
    }
}
