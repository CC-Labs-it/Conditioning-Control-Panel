using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Controls.Fx;
using ConditioningControlPanel.Services.PrizeCounter;
using ConditioningControlPanel.Services.Safety;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Controls
{
    /// <summary>The door's wallet chip while the sheet is down (WPF CounterSheetView.cs:884-976): ON IS PRESSED IN, and a
    /// press while a modal holds the door only nudges the chip.</summary>
    internal sealed partial class CounterSheetView
    {
        /// <summary>The pressed-in values, held above the chip's styles and template (Animation priority) and undone as a
        /// whole, so hover and press styles come back exactly as they were.</summary>
        private readonly List<IDisposable> _pressed = new();

        /// <summary>The chip sits in its well (tests).</summary>
        internal bool ChipPressedIn { get; private set; }

        private void PressChip(bool on)
        {
            if (on == ChipPressedIn) return;
            ChipPressedIn = on;
            Control? chip = null;
            try { chip = _walletChip?.Invoke(); } catch (Exception ex) { Log.Debug("PrizeSheet: wallet chip: {E}", ex.Message); }
            try { PressChip(chip, on, _pressed); } catch (Exception ex) { Log.Debug("PrizeSheet: chip press: {E}", ex.Message); }
        }

        /// <summary>WPF PressChip (:935): while its sheet is down the wallet chip sits in a well (the house
        /// <c>DepthPressedShade</c> over its own fill, the <c>DepthPressedBevel</c> rim at 2, no Effect) and its face drops a
        /// pixel; it pops back as the sheet goes up. <paramref name="held"/> carries the values to undo.</summary>
        internal static void PressChip(Control? chip, bool on, List<IDisposable> held)
        {
            foreach (var d in held) d.Dispose();
            held.Clear();
            if (chip == null) return;
            if (on && Well(chip) is { } well)
            {
                var (bg, rim, thick) = well switch
                {
                    Border => (Border.BackgroundProperty, Border.BorderBrushProperty, Border.BorderThicknessProperty),
                    ContentPresenter => (ContentPresenter.BackgroundProperty, ContentPresenter.BorderBrushProperty, ContentPresenter.BorderThicknessProperty),
                    _ => (TemplatedControl.BackgroundProperty, TemplatedControl.BorderBrushProperty, TemplatedControl.BorderThicknessProperty),
                };
                void Hold<T>(StyledProperty<T> p, T value) { if (well.SetValue(p, value, BindingPriority.Animation) is { } undo) held.Add(undo); }
                if (PressedFill(well, well.GetValue(bg)) is { } fill) Hold(bg, fill);
                if (Resource(well, "DepthPressedBevel") is { } bevel) Hold(rim, bevel);
                Hold(thick, new Thickness(2));
            }
            if (Face(chip) is { } t) t.Y = on ? 1 : 0;
            foreach (var tag in ShopTag.In(chip)) tag.PressedIn = on;   // WPF :950: its gold SHOP tag sits in with it
        }

        /// <summary>The part that draws the chip's pill: the wallet's own outline, a button's template root, or the chip.</summary>
        private static Control? Well(Control chip)
        {
            var host = chip is SparkleWallet wallet ? wallet.FindControl<Button>("WalletButton") ?? (Control)wallet : chip;
            if (host is not TemplatedControl templated) return host is Border ? host : null;
            return templated.GetVisualChildren().FirstOrDefault() is Control root and (Border or ContentPresenter) ? root : templated;
        }

        private static IBrush? Resource(Control at, string key)
            => at.TryFindResource(key, at.ActualThemeVariant, out var v) && v is IBrush b ? b : null;

        /// <summary>WPF PressedFill (:955): the chip's own fill with the house <c>DepthPressedShade</c> laid over it, as one
        /// brush; null when either is missing.</summary>
        internal static IBrush? PressedFill(Control at, IBrush? basis)
        {
            if (basis == null || Resource(at, "DepthPressedShade") is not { } shade) return null;
            var unit = new RectangleGeometry(new Rect(0, 0, 1, 1));
            var group = new DrawingGroup();
            group.Children.Add(new GeometryDrawing { Brush = basis, Geometry = unit });
            group.Children.Add(new GeometryDrawing { Brush = shade, Geometry = unit });
            return new DrawingBrush(group) { Stretch = Stretch.Fill };
        }

        /// <summary>WPF Face (:968): the chip's face (its content) with a translate of its own; null when something else
        /// owns its transform.</summary>
        internal static TranslateTransform? Face(Control chip)
        {
            var face = chip is ContentControl { Content: Control f } ? f : chip;
            if (face.RenderTransform is TranslateTransform t) return t;
            if (face.RenderTransform is { } rt && rt.Value != Matrix.Identity) return null;
            var made = new TranslateTransform();
            face.RenderTransform = made;
            return made;
        }

        private static Control FaceOf(Control chip) => chip is ContentControl { Content: Control f } ? f : chip;

        /// <summary>Is a dialog up over the door (the door's own) or anywhere on the thread (WPF IsWindowEnabled and
        /// ComponentDispatcher.IsThreadModal). Settable for tests.</summary>
        internal static Func<Window, (bool DoorEnabled, bool ThreadModal)> ModalState { get; set; } = door =>
        {
            static bool Dialog(Window w) => w.IsVisible && w.IsDialog;
            bool enabled = !door.OwnedWindows.Any(Dialog);
            bool modal = !enabled || (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime life && life.Windows.Any(Dialog));
            return (enabled, modal);
        };

        /// <summary>The chip's nudges so far (tests).</summary>
        internal int Nudges { get; private set; }

        /// <summary>WPF NudgeIfBusy (:887): a wallet press while a modal holds the door or the thread does not open the sheet
        /// under it (any window draws above the in-tree sheet); the chip gives a small shake instead
        /// (<see cref="SheetHostRules.OnDoorPress"/>). True = the press is spent here.</summary>
        public bool NudgeIfBusy()
        {
            var (enabled, modal) = (true, false);
            try { (enabled, modal) = ModalState(DoorWindow); } catch (Exception ex) { Log.Debug("PrizeSheet: modal check: {E}", ex.Message); }
            if (SheetHostRules.OnDoorPress(enabled, modal) == SheetHostRules.DoorPress.Open) return false;
            Log.Information("PrizeSheet: a modal is up over {From}, the wallet only nudges", _from);
            Nudges++;
            double amp = SheetHostRules.NudgeDip(AmbientFxCanvas.Env.Level, GentleVisuals.On);
            try
            {
                if (amp > 0 && _walletChip?.Invoke() is { } chip && Face(chip) is not null)
                {
                    var shake = new Animation { Duration = TimeSpan.FromMilliseconds(280) };
                    double[] xs = { 0, -amp, amp, -amp / 2, amp / 3, 0 };
                    for (int i = 0; i < xs.Length; i++)
                        shake.Children.Add(new KeyFrame { Cue = new Cue(i / (double)(xs.Length - 1)), Setters = { new Setter(TranslateTransform.XProperty, xs[i]) } });
                    _ = shake.RunAsync(FaceOf(chip));
                }
            }
            catch (Exception ex) { Log.Debug("PrizeSheet: nudge: {E}", ex.Message); }
            return true;
        }
    }
}
