using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services.EmiDesk;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk
{
    /// <summary>
    /// EMI's face renderer: the Avalonia port of WPF Services/EmiDesk/EmiFace.cs (itself a port of
    /// <c>Resources/web/arcademy/emi/face.js</c>). Text drawn on a virtual 152 x 137 canvas in
    /// <c>#FF69B4</c>, fill + 5 px round stroke, scaled to the element. Every number is LOCKED by
    /// EMI-DESIGN-LOCK.md: glyph fills 95 % of the fit box, lift +2 % of box height (sideways faces
    /// too), kaomoji +10 % size / +10 % lift, THINKING dots 30 % size and -28 % lift, classic
    /// sideways faces rotate 90 degrees. Fit is against the INK box (geometry bounds), padded by
    /// the stroke width.
    /// </summary>
    public sealed class EmiFace : Control
    {
        public const double VirtualWidth = 152.0;
        public const double ScreenAspect = 0.903;
        public static readonly double VirtualHeight = Math.Round(VirtualWidth * ScreenAspect);
        public static readonly Color Pink = Color.FromRgb(0xFF, 0x69, 0xB4);

        private const double FillFrac = 0.95;
        private const double Thick = 5.0;
        private const double LiftPercent = 2.0;

        internal static readonly IBrush PinkBrush = new SolidColorBrush(Pink).ToImmutable();
        internal static readonly IPen PinkPen = new ImmutablePen(new SolidColorBrush(Pink).ToImmutable(), Thick,
            lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

        // The bundled Noto Sans Mono first, then the WPF system fallback chain.
        public static readonly FontFamily FaceFont = FontGuard.Startup.Family(AppFonts.Mono + ", Noto Sans Mono, Cascadia Mono, Consolas, " +
            "Noto Sans Symbols 2, Segoe UI Symbol, Segoe UI Emoji, Nirmala UI, MS Gothic, Courier New, monospace");

        private string? _face = "0_0";
        private bool _small;
        private bool _flat;

        public string? Face
        {
            get => _face;
            set { if (_face == value) return; _face = value; InvalidateVisual(); }
        }

        // Set by EmiDeskWindow.DrawFace and mirrored by EmiDock (WPF binds both).
        public bool Small
        {
            get => _small;
            set { if (_small == value) return; _small = value; InvalidateVisual(); }
        }

        public bool Flat
        {
            get => _flat;
            set { if (_flat == value) return; _flat = value; InvalidateVisual(); }
        }

        /// <summary>WPF EmiFace.Blink's closed frame length (EmiFace.cs:301).</summary>
        internal const int BlinkMs = 110;

        private global::Avalonia.Threading.DispatcherTimer? _blinkTimer;
        private string? _blinkRestore;

        /// <summary>
        /// WPF EmiFace.Blink (EmiFace.cs:291-327): a single eye-blink on whatever face is up, 110 ms of <c>-_-</c> then
        /// back, the middle frame of the canon <c>blink</c> chain. Safe to call while a chain runs (the chain's next frame
        /// simply wins); a second call restarts the timer rather than stacking.
        /// </summary>
        public void Blink()
        {
            try
            {
                var restore = Face;
                if (string.IsNullOrEmpty(restore) || restore == "-_-") restore = "0_0";
                _blinkTimer?.Stop();
                Face = "-_-";
                if (_blinkTimer == null)
                {
                    _blinkTimer = new global::Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(BlinkMs) };
                    _blinkTimer.Tick += OnBlinkTick;
                }
                _blinkRestore = restore;
                _blinkTimer.Start();
            }
            catch (Exception ex) { Log.Debug(ex, "[EmiDesk] Blink failed"); }
        }

        private void OnBlinkTick(object? sender, EventArgs e)
        {
            try
            {
                _blinkTimer?.Stop();
                if (Face == "-_-") Face = _blinkRestore ?? "0_0";
            }
            catch (Exception ex) { Log.Debug(ex, "[EmiDesk] Blink tick failed"); }
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double w = double.IsInfinity(availableSize.Width) ? VirtualWidth : availableSize.Width;
            double h = double.IsInfinity(availableSize.Height) ? VirtualHeight : availableSize.Height;
            return new Size(w, h);
        }

        public override void Render(DrawingContext dc)
        {
            try
            {
                double aw = Bounds.Width, ah = Bounds.Height;
                var t = _face;
                if (aw <= 0 || ah <= 0 || string.IsNullOrEmpty(t)) return;
                using (dc.PushClip(new Rect(0, 0, aw, ah)))
                using (dc.PushTransform(Matrix.CreateScale(aw / VirtualWidth, ah / VirtualHeight)))
                    Paint(dc, t!, _small, _flat);
            }
            catch (Exception ex) { Log.Debug(ex, "[EmiDesk] face render failed"); }
        }

        /// <summary>The fitted geometry and the transform that places it (test seam).</summary>
        internal static (Geometry? Geo, Rect Ink, Matrix Place, double FontSize) Layout(string t, bool small, bool flat)
        {
            const double W = VirtualWidth;
            double H = VirtualHeight;

            bool side = !flat && EmiFaceRules.IsSide(t);
            bool kao = EmiFaceRules.IsKao(t);
            double fill = FillFrac * (kao ? 1.10 : 1.0);

            double boxW = (side ? H : W) * fill;
            double boxH = (side ? W : H) * fill;

            double fs = Math.Max(6, Math.Floor(boxH));
            if (small) fs = Math.Max(6, Math.Floor(boxH * 0.30));

            var geo = Build(t, fs, out var ink);
            double pad = Thick;
            double fitW = boxW - pad * 2, fitH = boxH - pad * 2;
            double k = small ? 1.0 : Math.Min(Math.Min(fitW / Math.Max(1, ink.Width), fitH / Math.Max(1, ink.Height)), 1.0);
            if (k < 1)
            {
                fs = Math.Max(4, Math.Floor(fs * k));
                geo = Build(t, fs, out ink);
            }
            if (!small && (ink.Width > fitW || ink.Height > fitH))
            {
                fs = Math.Max(4, Math.Floor(fs * Math.Min(fitW / ink.Width, fitH / ink.Height)));
                geo = Build(t, fs, out ink);
            }

            double liftPct = small ? -0.28 : (LiftPercent + (kao ? 10 : 0)) / 100.0;
            double lift = -liftPct * (side ? W : H);

            var m = Matrix.CreateTranslation(-(ink.X + ink.Width / 2.0), lift - (ink.Y + ink.Height / 2.0));
            if (side) m *= Matrix.CreateRotation(Math.PI / 2);
            m *= Matrix.CreateTranslation(W / 2.0, H / 2.0);
            return (geo, ink, m, fs);
        }

        private static void Paint(DrawingContext dc, string t, bool small, bool flat)
        {
            var (geo, _, m, _) = Layout(t, small, flat);
            if (geo == null) return;
            using (dc.PushTransform(m))
                dc.DrawGeometry(PinkBrush, PinkPen, geo);
        }

        private static Geometry? Build(string t, double fs, out Rect ink)
        {
            var ft = new FormattedText(t, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(FaceFont), Math.Max(1.0, fs), PinkBrush);
            var geo = ft.BuildGeometry(new Point(0, 0));
            var b = geo?.Bounds ?? default;
            ink = b.Width <= 0 || b.Height <= 0 ? new Rect(0, 0, 1, 1) : b;
            return geo;
        }
    }
}
