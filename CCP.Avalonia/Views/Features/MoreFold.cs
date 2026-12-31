using System;
using System.Collections.Generic;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using ConditioningControlPanel.Avalonia.Controls.Fx;
using ConditioningControlPanel.Avalonia.Localization;
using ConditioningControlPanel.Services.Safety;

namespace ConditioningControlPanel.Avalonia.Views.Features
{
    /// <summary>
    /// WPF Features/MoreFold.cs: a panel's power-user rows behind one "More options" link. The rows
    /// are this panel's children in XAML (a plain StackPanel, so the host's x:Name rows still
    /// resolve). Closed by default; the host sets <see cref="IsOpen"/> when a row inside is off its
    /// default, so a changed setting is never hidden.
    /// A click on the link plays an IN (fade + short rise) and an OUT (fade, then fold); Motion Off
    /// snaps, Gentle visuals lengthens the fade (the same clock as <see cref="OptionSection"/>). A host
    /// setting IsOpen in code always snaps. Avalonia: the fades run on a frame-locked FrameClock and the
    /// rise on a TranslateTransform only where the row has no transform of its own (WPF DoubleAnimation
    /// with FillBehavior.Stop, so a row's own opacity is handed back at the end).
    /// </summary>
    public class MoreFold : StackPanel
    {
        public static readonly StyledProperty<bool> IsOpenProperty = AvaloniaProperty.Register<MoreFold, bool>(nameof(IsOpen));

        public bool IsOpen
        {
            get => GetValue(IsOpenProperty);
            set => SetValue(IsOpenProperty, value);
        }

        internal TextBlock Toggle { get; }

        private bool _animateNext;
        private int _gen;
        private FrameClock? _timer;
        private Action? _step;
        /// <summary>Rows mid-fade, with the opacity each had of its own before the fade took it.</summary>
        private readonly Dictionary<Control, double> _fading = new();
        private const int InMs = 200, OutMs = 140, RiseDip = 8;

        public MoreFold()
        {
            Toggle = new TextBlock
            {
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                Margin = new Thickness(0, 6, 0, 4),
                HorizontalAlignment = HorizontalAlignment.Left,
                Cursor = new Cursor(StandardCursorType.Hand),
                Background = Brushes.Transparent,
            };
            Toggle.Bind(TextBlock.ForegroundProperty, Toggle.GetResourceObservable("TextMutedBrush"));
            Toggle.PointerPressed += (_, e) => { Flip(); e.Handled = true; };
            // Keyboard-reachable like WPF's Hyperlink: Tab lands on it, Enter or Space toggles.
            Toggle.Focusable = true;
            Toggle.IsTabStop = true;
            Toggle.KeyDown += (_, e) =>
            {
                if (e.Key is not (Key.Enter or Key.Space)) return;
                Flip();
                e.Handled = true;
            };
            Toggle.GotFocus += (_, _) => Toggle.TextDecorations = TextDecorations.Underline;
            Toggle.LostFocus += (_, _) => Toggle.TextDecorations = null;
            Toggle.PointerEntered += (_, _) => Toggle.TextDecorations = TextDecorations.Underline;
            Toggle.PointerExited += (_, _) => Toggle.TextDecorations = null;
            Children.Add(Toggle);
            Children.CollectionChanged += (_, _) => Apply();
            Apply();
        }

        /// <summary>The link was used: the change animates.</summary>
        private void Flip()
        {
            _animateNext = true;
            try { IsOpen = !IsOpen; }
            finally { _animateNext = false; }
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == IsOpenProperty) Apply();
        }

        private void Apply()
        {
            int ms = _animateNext ? Ms(IsOpen ? InMs : OutMs) : 0;
            _gen++;
            _timer?.Stop();
            _step = null;
            if (ms <= 0)
            {
                EndFades();
                foreach (var child in Children)
                    if (!ReferenceEquals(child, Toggle)) child.IsVisible = IsOpen;
            }
            else Fade(IsOpen, ms);
            Toggle.Bind(TextBlock.TextProperty,
                (Binding)new StrExtension(IsOpen ? "fold_fewer_options" : "fold_more_options").ProvideValue(null!));
        }

        /// <summary>Hands every row mid-fade its own opacity back and drops the rise.</summary>
        private void EndFades()
        {
            foreach (var (row, own) in _fading)
            {
                row.Opacity = own;
                if (row.RenderTransform is TranslateTransform t) t.Y = 0;
            }
            _fading.Clear();
        }

        // The same clock as OptionSection: Off is instant, Reduced halves, Gentle only lengthens (300 ms floor).
        private static int Ms(int ms)
        {
            try { return OptionSection.DurationMs(ms, OptionSection.MotionNow, GentleVisuals.On); }
            catch { return 0; }
        }

        /// <summary>IN: from wherever it is to its own opacity, rising a few DIP; OUT: fade to nothing, then
        /// fold. A click back mid-fade starts a new generation, so a stale finish never folds a reopened row.</summary>
        private void Fade(bool open, int ms)
        {
            int gen = _gen;
            var rows = new List<(Control Row, double From, double To, TranslateTransform? Rise)>();
            foreach (var child in Children)
            {
                if (ReferenceEquals(child, Toggle)) continue;
                if (!open && !child.IsVisible) continue;
                if (!_fading.TryGetValue(child, out var own)) { own = child.Opacity; _fading[child] = own; }
                double from = open ? (child.IsVisible ? child.Opacity : 0) : child.Opacity;
                TranslateTransform? rise = null;
                if (open)
                {
                    child.IsVisible = true;
                    // Rise only where the row has no transform of its own.
                    if (child.RenderTransform == null) child.RenderTransform = new TranslateTransform();
                    rise = child.RenderTransform as TranslateTransform;
                }
                child.Opacity = from;
                rows.Add((child, from, open ? own : 0, rise));
            }
            var watch = Stopwatch.StartNew();
            int riseMs = open ? ms + 40 : ms;
            _step = () =>
            {
                if (gen != _gen) return;
                double el = watch.Elapsed.TotalMilliseconds;
                double t = Math.Clamp(el / ms, 0, 1);
                double tr = Math.Clamp(el / riseMs, 0, 1);
                double e = open ? 1 - (1 - t) * (1 - t) : t;            // QuadraticEase out for IN, linear OUT
                double er = 1 - (1 - tr) * (1 - tr);
                foreach (var (row, from, to, rise) in rows)
                {
                    row.Opacity = from + (to - from) * e;
                    if (rise != null) rise.Y = RiseDip * (1 - er);
                }
                if (t < 1 || tr < 1) return;
                _timer?.Stop();
                _step = null;
                if (!open) foreach (var (row, _, _, _) in rows) row.IsVisible = false;
                EndFades();
            };
            if (_timer == null)
            {
                _timer = new FrameClock(this) { Interval = TimeSpan.FromMilliseconds(16) };
                _timer.Tick += (_, _) => _step?.Invoke();
            }
            _timer.Start();
        }
    }
}
