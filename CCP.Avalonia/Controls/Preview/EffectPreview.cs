using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ConditioningControlPanel.Avalonia;
using ConditioningControlPanel.Avalonia.Controls.Fx;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using SkiaSharp;
using AvaloniaApp = ConditioningControlPanel.Avalonia.App;

namespace ConditioningControlPanel.Controls.Preview
{
    /// <summary>
    /// PORTED from WPF <c>Controls/Preview/EffectPreview.cs</c> (lane R0, 2026-12-09). The live preview in the
    /// side-art card of a Studio effect page (pilot, owner 2026-11-24): a framed SLICE of a plain desktop
    /// filling the whole card, where the effect plays with fake pictures and answers clicks. No buttons, no
    /// caption, no words. XAML: <c>&lt;pv:EffectPreview Scene="flash"/&gt;</c> with
    /// <c>xmlns:pv="using:ConditioningControlPanel.Controls.Preview"</c> (the namespace the preview files
    /// already carry on this head).
    ///
    /// <para>A scene id names its class by convention: "bubbles" is <c>Scenes.BubblesPreviewScene</c> (case
    /// ignored), so a new scene is one new file and needs no edit here. A name with no class yet draws the
    /// empty framed slice and never throws.</para>
    ///
    /// <para>The desktop is static: painted once per size into a cached image. The scene rasters at
    /// <see cref="RasterScale"/> (half by default, Bgra8888) over ONLY the band of the slice the page's
    /// ScrollViewer shows, then that small image is stretched over the band with linear sampling (the
    /// AGENTS.md Skia stretch rule).</para>
    ///
    /// <para>Wakes when touched (<see cref="PreviewDriver"/>): a watched setting changes (a hook on
    /// AppSettings' PropertyChanged that follows <c>CurrentReplaced</c>, so no per-page plumbing), a click in
    /// it, the page opening. The 30 fps <see cref="FrameClock"/> runs only while awake, loaded, visible, the
    /// window active and the motion gate open (<see cref="PreviewGate"/>). On this head the gate reads
    /// <c>AmbientFxCanvas.Env</c> (level, tier, <c>AllowAmbientLoops</c>) plus the engine / session /
    /// Lockdown stand-down (as <c>App.SeedWinter</c> does) and re-checks on <c>MotionGateChanged</c> and on a
    /// mod change. While the engine or a session runs it holds still.</para>
    ///
    /// <para>Avalonia differences: the slice is one custom Skia draw operation per frame (WPF: a cached
    /// WriteableBitmap, an FxSurface child and an overlay child); the scene image is rastered on the UI
    /// thread and owned by that operation, so the render thread never touches a live scene. The preview also
    /// draws nothing and never ticks while its page is narrower than <see cref="HideBelowPageWidth"/>
    /// (WPF gets this from the page's AdaptiveSideArt collapsing the card's column; the guard here is the
    /// same rule for a page that hosts it without one).</para>
    /// </summary>
    public sealed class EffectPreview : Control
    {
        public static readonly StyledProperty<string?> SceneProperty =
            AvaloniaProperty.Register<EffectPreview, string?>(nameof(Scene));

        /// <summary>Which scene plays: "flash", or any id whose class is Scenes.&lt;Id&gt;PreviewScene.</summary>
        public string? Scene
        {
            get => GetValue(SceneProperty);
            set => SetValue(SceneProperty, value);
        }

        public static readonly StyledProperty<bool> WakeOnPageInputProperty =
            AvaloniaProperty.Register<EffectPreview, bool>(nameof(WakeOnPageInput));

        /// <summary>
        /// On a page whose settings raise no change event of their own (the Haptics tab keeps most of its
        /// values in a plain nested object), the preview wakes whenever a slider, switch or dropdown of its
        /// own page is touched. Off by default: Studio pages wake on the settings their scene watches.
        /// </summary>
        public bool WakeOnPageInput
        {
            get => GetValue(WakeOnPageInputProperty);
            set => SetValue(WakeOnPageInputProperty, value);
        }

        public static readonly StyledProperty<bool> WholeDesktopProperty =
            AvaloniaProperty.Register<EffectPreview, bool>(nameof(WholeDesktop));

        /// <summary>A landscape card (roomy pages, owner 2026-12-24) draws the whole small desktop instead of a slice.</summary>
        public bool WholeDesktop
        {
            get => GetValue(WholeDesktopProperty);
            set => SetValue(WholeDesktopProperty, value);
        }

        /// <summary>The owner rule: the preview shows only on a page at least this wide (DIP).</summary>
        public const double HideBelowPageWidth = 700;

        /// <summary>Tests: the pixel scale the desktop is painted at, instead of the window's render scaling.</summary>
        internal static double? DesktopScaleOverride;

        /// <summary>Tests: the motion gate inputs (level, panel quiet, ambient loops allowed, tier allows motion).</summary>
        internal static Func<(MotionLevel Level, bool PanelQuiet, bool AllowAmbient, bool TierMotion)>? GateOverride;

        private const int FaultLimit = 5;
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static readonly IBrush BezelBrush = new global::Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.FromRgb(0x06, 0x05, 0x0d));
        private static readonly IPen EdgeLine = new global::Avalonia.Media.Immutable.ImmutablePen(Color.FromRgb(0x45, 0x40, 0x6e).ToUInt32(), 1.5);
        private static readonly IPen EdgeBand = new global::Avalonia.Media.Immutable.ImmutablePen(Color.FromRgb(0x10, 0x0e, 0x20).ToUInt32(), 3.5);

        private readonly FrameClock _clock;
        private readonly PreviewSettingsHook _hook;
        private PreviewDriver? _driver;
        private IPreviewScene? _scene;
        private Window? _window;
        private ScrollViewer? _scroll;
        private Control? _page;
        private SKImage? _desk, _furniture;
        private (int W, int H) _deskSize, _furnitureSize;
        private SKSurface? _band;
        private (int W, int H) _bandSize;
        private Rect _screen, _fxRect;
        private int _faults;
        private bool _hooked, _wasVisible;
        private readonly List<INotifyPropertyChanged> _nested = new();
        private Control? _inputRoot;
        private EventHandler<RoutedEventArgs>? _inputHandler;

        public EffectPreview()
        {
            ClipToBounds = true;
            Focusable = false;
            RasterScale = 0.5;
            _clock = new FrameClock(this) { Interval = TimeSpan.FromMilliseconds(33), PauseForGame = true };
            _clock.Tick += (_, _) => OnFrame();
            _hook = new PreviewSettingsHook(OnSettingChanged);
            try { AutomationProperties.SetName(this, LocalizationManager.Instance["section_preview"]); } catch { }
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        /// <summary>The driver (tests).</summary>
        internal PreviewDriver? Driver => _driver;
        /// <summary>True while the frame clock runs (tests).</summary>
        internal bool IsTicking => _clock.IsEnabled;
        /// <summary>Share of the screen's pixels the scene rasters at (half by default; tests mimic a 150% screen).</summary>
        internal double RasterScale { get; set; }
        /// <summary>The scene's raster window inside the element (tests).</summary>
        internal Rect RasterBand => _fxRect;
        /// <summary>The screen inside the bezel (tests).</summary>
        internal Rect ScreenRect => _screen;
        /// <summary>The live scene, or null when the name has no class yet (tests).</summary>
        internal IPreviewScene? SceneInstance => _scene;

        /// <summary>
        /// A scene id names its class by convention: "bubbles" is Scenes.BubblesPreviewScene (case ignored),
        /// so a new scene is one new file and needs no edit here. Unknown, abstract or throwing = null.
        /// </summary>
        internal static IPreviewScene? Create(string? id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            try
            {
                var type = typeof(EffectPreview).Assembly.GetType(
                    typeof(EffectPreview).Namespace + ".Scenes." + id.Trim() + "PreviewScene", throwOnError: false, ignoreCase: true);
                if (type == null || type.IsAbstract || !typeof(IPreviewScene).IsAssignableFrom(type)) return null;
                return Activator.CreateInstance(type, nonPublic: true) as IPreviewScene;
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug("EffectPreview: scene {Id} could not be built: {E}", id, ex.Message);
                return null;
            }
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == SceneProperty) OnSceneChanged();
            else if (change.Property == IsVisibleProperty) OnVisibilityMaybeChanged();
            else if (change.Property == WakeOnPageInputProperty && IsLoaded)
            {
                if (WakeOnPageInput) HookPageInput(FindPage(this));
                else UnhookPageInput();
            }
        }

        private void OnSceneChanged()
        {
            _scene?.Dispose();
            _scene = Create(Scene);
            _driver = _scene == null ? null : new PreviewDriver(_scene, () => Clock.Elapsed.TotalSeconds);
            InvalidateArrange();
            InvalidateVisual();
        }

        /// <summary>Use this scene (tests and pages that build their own).</summary>
        internal void UseScene(IPreviewScene scene, Func<double>? clock = null)
        {
            _scene?.Dispose();
            _scene = scene;
            _driver = new PreviewDriver(scene, clock ?? (() => Clock.Elapsed.TotalSeconds));
            InvalidateArrange();
            InvalidateVisual();
        }

        // ---------------------------------------------------------------- layout

        protected override Size MeasureOverride(Size availableSize) => new(0, 0);   // the card's size comes from the options column

        protected override Size ArrangeOverride(Size finalSize)
        {
            var b = PreviewDesktop.Bezel;
            _screen = new Rect(b, b, Math.Max(0, finalSize.Width - 2 * b), Math.Max(0, finalSize.Height - 2 * b));
            var band = _screen.Intersect(VisibleInSelf(finalSize));
            _fxRect = band.Width <= 0 || band.Height <= 0 ? new Rect(_screen.X, _screen.Y, 0, 0) : band;
            try { _scene?.Layout(new SKRect(0, 0, (float)_screen.Width, (float)_screen.Height), VisibleInScreen()); }
            catch (Exception ex) { Fault(ex); }
            Evaluate();
            InvalidateVisual();
            return finalSize;
        }

        /// <summary>The part of this element its page ScrollViewer shows right now (own coordinates).</summary>
        private Rect VisibleInSelf(Size size)
        {
            var full = new Rect(size);
            if (_scroll == null) return full;
            try
            {
                var m = _scroll.TransformToVisual(this);
                if (m == null) return full;
                var seen = new Rect(_scroll.Bounds.Size).TransformToAABB(m.Value);
                var hit = seen.Intersect(full);
                return hit.Width <= 0 || hit.Height <= 0 ? new Rect(0, 0, 0, 0) : hit;
            }
            catch (Exception) { return full; }
        }

        private SKRect VisibleInScreen()
        {
            if (_fxRect.Height <= 0) return new SKRect(0, 0, (float)_screen.Width, 0);
            return new SKRect((float)(_fxRect.X - _screen.X), (float)(_fxRect.Y - _screen.Y),
                (float)(_fxRect.Right - _screen.X), (float)(_fxRect.Bottom - _screen.Y));
        }

        /// <summary>False while the page is narrower than <see cref="HideBelowPageWidth"/>.</summary>
        internal bool PageWideEnough
        {
            get
            {
                var page = _page ?? FindPage(this);
                return page == null || page.Bounds.Width <= 0 || page.Bounds.Width >= HideBelowPageWidth;
            }
        }

        // ---------------------------------------------------------------- drawing

        public override void Render(DrawingContext dc)
        {
            double w = Bounds.Width, h = Bounds.Height;
            // Avalonia raises nothing here when an ANCESTOR is shown again (WPF IsVisibleChanged does), but a
            // hidden visual never renders: a render after being hidden is the page opening again.
            if (!_wasVisible && IsLoaded) Dispatcher.UIThread.Post(OnVisibilityMaybeChanged);
            if (w <= 0 || h <= 0 || !PageWideEnough) return;
            var r = PreviewDesktop.OuterRadius;
            dc.DrawRectangle(BezelBrush, null, new Rect(0, 0, w, h), r, r);
            dc.DrawRectangle(null, EdgeBand, Inset(new Rect(0, 0, w, h), 3.25), r - 3, r - 3);
            dc.DrawRectangle(null, EdgeLine, Inset(new Rect(0, 0, w, h), 0.75), r - 0.75, r - 0.75);
            if (_screen.Width <= 0 || _screen.Height <= 0) return;
            var desk = Bake(true, ref _desk, ref _deskSize);
            if (desk == null) return;
            var furniture = _scene is IPreviewWallpaperScene ? Bake(false, ref _furniture, ref _furnitureSize) : null;
            var scene = RasterScene();
            dc.Custom(new SliceOp(new Rect(0, 0, w, h), _screen, desk, scene, _fxRect, furniture));
        }

        private double Scale()
        {
            if (DesktopScaleOverride is { } s) return s;
            try { return TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0; } catch { return 1.0; }
        }

        private SKImage? Bake(bool wallpaper, ref SKImage? cache, ref (int W, int H) cacheSize)
        {
            double scale = Scale();
            int pw = Math.Max(1, (int)Math.Ceiling(_screen.Width * scale)), ph = Math.Max(1, (int)Math.Ceiling(_screen.Height * scale));
            if (cache != null && cacheSize == (pw, ph)) return cache;
            try
            {
                var info = new SKImageInfo(pw, ph, SKColorType.Bgra8888, SKAlphaType.Premul);
                using var surface = SKSurface.Create(info);
                if (surface != null)
                {
                    surface.Canvas.Clear(SKColors.Transparent);
                    surface.Canvas.Scale(pw / (float)_screen.Width, ph / (float)_screen.Height);
                    if (WholeDesktop) PreviewDesktop.PaintWhole(surface.Canvas, (float)_screen.Width, (float)_screen.Height, wallpaper);
                    else PreviewDesktop.Paint(surface.Canvas, (float)_screen.Width, (float)_screen.Height, wallpaper);
                    surface.Canvas.Flush();
                    // The old image may still sit in a frame the compositor has not drawn yet: it is left to the
                    // finalizer rather than disposed here (a resize is rare).
                    cache = surface.Snapshot();
                    cacheSize = (pw, ph);
                }
            }
            catch (Exception ex) { Serilog.Log.Debug("EffectPreview desktop: {E}", ex.Message); }
            return cache;
        }

        /// <summary>The scene over the visible band, rastered now at <see cref="RasterScale"/>; the draw operation owns it.</summary>
        private SKImage? RasterScene()
        {
            var scene = _scene;
            if (scene == null || _fxRect.Width <= 0 || _fxRect.Height <= 0) return null;
            try
            {
                double k = Scale() * Math.Clamp(RasterScale, 0.1, 2.0);
                int pw = Math.Max(1, (int)Math.Ceiling(_fxRect.Width * k)), ph = Math.Max(1, (int)Math.Ceiling(_fxRect.Height * k));
                if (_band == null || _bandSize != (pw, ph))
                {
                    _band?.Dispose();
                    _band = SKSurface.Create(new SKImageInfo(pw, ph, SKColorType.Bgra8888, SKAlphaType.Premul));
                    _bandSize = (pw, ph);
                }
                if (_band == null) return null;
                var c = _band.Canvas;
                c.Clear(SKColors.Transparent);
                c.Save();
                c.Scale(pw / (float)_fxRect.Width, ph / (float)_fxRect.Height);
                c.Translate((float)(_screen.X - _fxRect.X), (float)(_screen.Y - _fxRect.Y));
                var screen = new SKRect(0, 0, (float)_screen.Width, (float)_screen.Height);
                c.ClipRoundRect(new SKRoundRect(screen, PreviewDesktop.ScreenRadius, PreviewDesktop.ScreenRadius), antialias: true);
                scene.Render(c, screen, VisibleInScreen());
                c.Restore();
                c.Flush();
                return _band.Snapshot();
            }
            catch (Exception ex) { Fault(ex); return null; }
        }

        /// <summary>
        /// The slice in one Skia pass on the render thread: the desktop, the scene band stretched with linear
        /// sampling, and over a wallpaper scene the desktop's windows, icons and taskbar. It owns the scene
        /// image (disposed with the operation); the desktop images are shared and never disposed here.
        /// </summary>
        private sealed class SliceOp : ICustomDrawOperation
        {
            private readonly Rect _screen, _band;
            private readonly SKImage _desk;
            private readonly SKImage? _scene, _furniture;

            public SliceOp(Rect bounds, Rect screen, SKImage desk, SKImage? scene, Rect band, SKImage? furniture)
            {
                Bounds = bounds; _screen = screen; _desk = desk; _scene = scene; _band = band; _furniture = furniture;
            }

            public Rect Bounds { get; }
            public bool HitTest(Point p) => false;
            public bool Equals(ICustomDrawOperation? other) => false;
            public void Dispose() => _scene?.Dispose();

            public void Render(ImmediateDrawingContext context)
            {
                var lease = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
                if (lease == null) return;
                using var leased = lease.Lease(); global::ConditioningControlPanel.Avalonia.Platform.GpuSweep.Tick(leased.GrContext);
                var c = leased.SkCanvas;
                var screen = new SKRect((float)_screen.X, (float)_screen.Y, (float)_screen.Right, (float)_screen.Bottom);
                var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);
                c.Save();
                try
                {
                    c.ClipRoundRect(new SKRoundRect(screen, PreviewDesktop.ScreenRadius, PreviewDesktop.ScreenRadius), antialias: true);
                    c.DrawImage(_desk, screen, sampling);
                    if (_scene != null && _band.Width > 0 && _band.Height > 0)
                        c.DrawImage(_scene, new SKRect((float)_band.X, (float)_band.Y, (float)_band.Right, (float)_band.Bottom), sampling);
                    if (_furniture != null) c.DrawImage(_furniture, screen, sampling);
                }
                catch (Exception ex) { Serilog.Log.Debug("EffectPreview slice: {E}", ex.Message); }
                finally { c.Restore(); }
            }
        }

        /// <summary>Paint the scene band now (tests and one-off repaints).</summary>
        internal void Repaint() => InvalidateVisual();

        // ---------------------------------------------------------------- lifecycle

        private void OnLoaded(object? sender, RoutedEventArgs e)
        {
            try
            {
                HookWindow(TopLevel.GetTopLevel(this) as Window);
                _scroll = this.FindAncestorOfType<ScrollViewer>();
                if (_scroll != null) { _scroll.ScrollChanged += OnScrollChanged; InvalidateArrange(); }
                _page = FindPage(this);
                if (_page != null) _page.SizeChanged += OnPageSizeChanged;
                if (!_hooked)
                {
                    _hooked = true;
                    CoreMods.ModChanged += OnModChanged;
                    global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.MotionGateChanged += OnAmbientChanged;
                    if (AvaloniaApp.Settings != null) AvaloniaApp.Settings.CurrentReplaced += OnSettingsReplaced;
                    _hook.Rebind();
                    HookNested();
                }
                if (WakeOnPageInput) HookPageInput(_page);
                OnVisibilityMaybeChanged();
            }
            catch (Exception ex) { Serilog.Log.Debug("EffectPreview.OnLoaded: {E}", ex.Message); }
        }

        private void OnUnloaded(object? sender, RoutedEventArgs e)
        {
            try
            {
                _clock.Stop();
                UnhookWindow();
                if (_scroll != null) _scroll.ScrollChanged -= OnScrollChanged;
                _scroll = null;
                if (_page != null) _page.SizeChanged -= OnPageSizeChanged;
                _page = null;
                if (_hooked)
                {
                    _hooked = false;
                    CoreMods.ModChanged -= OnModChanged;
                    global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.MotionGateChanged -= OnAmbientChanged;
                    if (AvaloniaApp.Settings != null) AvaloniaApp.Settings.CurrentReplaced -= OnSettingsReplaced;
                    _hook.Unhook();
                    UnhookNested();
                }
                UnhookPageInput();
                _wasVisible = false;
            }
            catch (Exception ex) { Serilog.Log.Debug("EffectPreview.OnUnloaded: {E}", ex.Message); }
        }

        /// <summary>The page was opened (loaded and shown): the preview plays its first burst.</summary>
        private void OnVisibilityMaybeChanged()
        {
            bool now = IsLoaded && IsEffectivelyVisible;
            if (now && !_wasVisible && _driver != null)
            {
                try { Evaluate(); _driver.Open(); } catch (Exception ex) { Fault(ex); }
            }
            _wasVisible = now;
            Evaluate();
            if (now) InvalidateVisual();
        }

        private void OnScrollChanged(object? sender, ScrollChangedEventArgs e) => InvalidateArrange();

        private void OnPageSizeChanged(object? sender, SizeChangedEventArgs e)
        {
            if (e.WidthChanged) { Evaluate(); InvalidateVisual(); }
        }

        private void OnAmbientChanged()
        {
            if (Dispatcher.UIThread.CheckAccess()) Evaluate();
            else Dispatcher.UIThread.Post(Evaluate);
        }

        private void OnModChanged(object? sender, ModPackage mod)
        {
            try { Dispatcher.UIThread.Post(Evaluate); } catch { }
        }

        private void OnSettingsReplaced()
        {
            try { Dispatcher.UIThread.Post(() => { _hook.Rebind(); HookNested(); }); } catch { }
        }

        /// <summary>
        /// Settings objects that live INSIDE AppSettings and raise their own change events (Haptics and its
        /// audio sync) reach the scene through the same handler, under their own property names.
        /// </summary>
        private void HookNested()
        {
            UnhookNested();
            var haptics = AvaloniaApp.Settings?.Current?.Haptics;
            if (haptics is INotifyPropertyChanged h) { h.PropertyChanged += OnSettingChanged; _nested.Add(h); }
            if (haptics?.AudioSync is INotifyPropertyChanged a) { a.PropertyChanged += OnSettingChanged; _nested.Add(a); }
        }

        private void UnhookNested()
        {
            foreach (var n in _nested) n.PropertyChanged -= OnSettingChanged;
            _nested.Clear();
        }

        private static Control? FindPage(Visual from)
        {
            for (var d = from.GetVisualParent(); d != null; d = d.GetVisualParent())
                if (d is UserControl page) return page;
            return null;
        }

        /// <summary>Wake on any slider, switch or dropdown of <paramref name="page"/> (see <see cref="WakeOnPageInput"/>).</summary>
        internal void HookPageInput(Control? page)
        {
            UnhookPageInput();
            if (page == null) return;
            _inputRoot = page;
            _inputHandler = (_, _) => Poke();
            page.AddHandler(RangeBase.ValueChangedEvent, _inputHandler, RoutingStrategies.Bubble, handledEventsToo: true);
            page.AddHandler(ToggleButton.IsCheckedChangedEvent, _inputHandler, RoutingStrategies.Bubble, handledEventsToo: true);
            page.AddHandler(SelectingItemsControl.SelectionChangedEvent, _inputHandler, RoutingStrategies.Bubble, handledEventsToo: true);
        }

        private void UnhookPageInput()
        {
            if (_inputRoot != null && _inputHandler != null)
            {
                _inputRoot.RemoveHandler(RangeBase.ValueChangedEvent, _inputHandler);
                _inputRoot.RemoveHandler(ToggleButton.IsCheckedChangedEvent, _inputHandler);
                _inputRoot.RemoveHandler(SelectingItemsControl.SelectionChangedEvent, _inputHandler);
            }
            _inputRoot = null;
            _inputHandler = null;
        }

        /// <summary>Start the wake window without naming a setting (a control of the page was touched).</summary>
        internal void Poke()
        {
            if (_driver == null) return;
            try
            {
                Evaluate();
                if (_driver.Wake()) { Evaluate(); InvalidateVisual(); }
            }
            catch (Exception ex) { Fault(ex); }
        }

        private void OnSettingChanged(object? sender, PropertyChangedEventArgs e)
        {
            var name = e.PropertyName;
            if (name == null || _driver == null || !_driver.Watches(name)) return;
            void Apply()
            {
                try
                {
                    if (_driver == null) return;
                    Evaluate();
                    if (_driver.SettingChanged(name)) { Evaluate(); InvalidateVisual(); }
                }
                catch (Exception ex) { Fault(ex); }
            }
            if (Dispatcher.UIThread.CheckAccess()) Apply();
            else Dispatcher.UIThread.Post(Apply);
        }

        /// <summary>A watched setting changed (tests drive this without a real AppSettings instance).</summary>
        internal void NotifySetting(string name) => OnSettingChanged(this, new PropertyChangedEventArgs(name));

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            // Never a window drag from inside the preview, and nothing below it sees the click.
            e.Handled = true;
            Click(e.GetPosition(this));
        }

        /// <summary>A click at <paramref name="p"/> (element coordinates).</summary>
        internal void Click(Point p)
        {
            if (_driver == null || !_screen.Contains(p) || !PageWideEnough) return;
            try
            {
                Evaluate();
                if (_driver.Click(new SKPoint((float)(p.X - _screen.X), (float)(p.Y - _screen.Y)))) { Evaluate(); InvalidateVisual(); }
            }
            catch (Exception ex) { Fault(ex); }
        }

        private void HookWindow(Window? window)
        {
            if (ReferenceEquals(_window, window)) return;
            UnhookWindow();
            _window = window;
            if (_window == null) return;
            _window.Activated += OnWindowStateish;
            _window.Deactivated += OnWindowStateish;
            _window.PropertyChanged += OnWindowProperty;
        }

        private void UnhookWindow()
        {
            if (_window == null) return;
            _window.Activated -= OnWindowStateish;
            _window.Deactivated -= OnWindowStateish;
            _window.PropertyChanged -= OnWindowProperty;
            _window = null;
        }

        private void OnWindowStateish(object? sender, EventArgs e) => Evaluate();

        private void OnWindowProperty(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Window.WindowStateProperty) Evaluate();
        }

        /// <summary>The gate inputs on this head: the motion level, the panel stand-down (engine, session,
        /// Lockdown), the ambient loop gate and whether the performance tier allows motion.</summary>
        internal static (MotionLevel Level, bool PanelQuiet, bool AllowAmbient, bool TierMotion) GateNow()
        {
            if (GateOverride is { } over) return over();
            bool lockdown = false;
            try { lockdown = global::ConditioningControlPanel.Services.LockdownService.Current?.IsActive == true; } catch { }
            bool quiet = global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.PanelQuiet
                         || CoreSession.IsEngineRunning || CoreSession.IsSessionRunning || lockdown;
            return (global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.Level, quiet,
                global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.AllowAmbientLoops,
                global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.AllowAmbientMotion(
                    global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.CurrentTier));
        }

        /// <summary>The single gate: pace from the motion rules, the clock only while everything says it may run.</summary>
        private void Evaluate()
        {
            var d = _driver;
            if (d == null) { _clock.Stop(); return; }
            try
            {
                var g = GateNow();
                d.Pace = PreviewGate.Pace(g.Level, g.PanelQuiet, g.AllowAmbient, g.TierMotion);
                var w = _window;
                d.CanShow = _faults < FaultLimit && _fxRect.Height > 0 && PageWideEnough
                    && PreviewGate.CanShow(IsLoaded, IsEffectivelyVisible, w == null || w.IsActive, w?.WindowState == WindowState.Minimized);
                if (d.WantsClock) _clock.Start();
                else _clock.Stop();
            }
            catch (Exception ex) { _clock.Stop(); Serilog.Log.Debug("EffectPreview.Evaluate: {E}", ex.Message); }
        }

        private void OnFrame()
        {
            try
            {
                // An ancestor hidden (a tab switched away) stops the clock; the next render reopens it.
                if (!IsEffectivelyVisible) { _wasVisible = false; Evaluate(); return; }
                if (_driver == null || !_driver.Frame()) { _clock.Stop(); return; }
                InvalidateVisual();
            }
            catch (Exception ex) { Fault(ex); }
        }

        /// <summary>One clock frame now (tests: the headless platform has no frame source).</summary>
        internal void StepFrame() => OnFrame();

        private void Fault(Exception ex)
        {
            _faults++;
            Serilog.Log.Debug("EffectPreview: {E}", ex.Message);
            if (_faults >= FaultLimit) _clock.Stop();
        }

        private static Rect Inset(Rect r, double by) => new(r.X + by, r.Y + by, Math.Max(0, r.Width - 2 * by), Math.Max(0, r.Height - 2 * by));
    }

    /// <summary>
    /// WPF <c>Features/SettingsHook</c> for the preview: remembers WHICH AppSettings instance the handler is
    /// attached to, so the detach targets that object rather than whatever <c>App.Settings.Current</c> is now
    /// (a cloud restore or a reset swaps the instance and raises CurrentReplaced).
    /// </summary>
    internal sealed class PreviewSettingsHook
    {
        private readonly PropertyChangedEventHandler _handler;
        private AppSettings? _hooked;

        internal PreviewSettingsHook(PropertyChangedEventHandler handler) => _handler = handler;

        /// <summary>Detaches from the previously hooked instance and attaches to the current one.</summary>
        internal void Rebind()
        {
            Unhook();
            _hooked = AvaloniaApp.Settings?.Current;
            if (_hooked != null) _hooked.PropertyChanged += _handler;
        }

        internal void Unhook()
        {
            if (_hooked != null) _hooked.PropertyChanged -= _handler;
            _hooked = null;
        }
    }
}
