using System;
using System.Collections.Generic;
using System.Threading;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using ConditioningControlPanel.Services.UI;
using Avalonia.VisualTree;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Env = ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env;

namespace ConditioningControlPanel.Avalonia.Views.Features
{
    /// <summary>
    /// A mosaic tile carrying TWO features on one diagonal ("/") split: half A is the top-left
    /// triangle, half B the bottom-right. Left-click on a half opens it (ClickA/ClickB),
    /// right-click toggles it (ToggleA/ToggleB). Hovering a half sweeps the seam across the card
    /// until that half fills the square bar a corner peek, so the other half stays clickable.
    /// Ported from the WPF head; the geometry maths is verbatim.
    ///
    /// FX plumbing is deliberately copied from <see cref="FeatureCard"/> rather than shared
    /// through a base class, as in WPF. Motion/tier/window-focus/visibility gates read
    /// <see cref="Env"/> (the head's MotionFx/PerformanceProfile twin).
    /// Off halves fade to a cached grey twin; dashboard hover keeps an off half muted.
    /// </summary>
    public partial class SplitFeatureCard : UserControl
    {
        private const double ActiveGlowMinOpacity = 0.50;
        private const double ActiveGlowMaxOpacity = 0.90;
        private const double ActiveRingMinOpacity = 0.55;
        private const double ActiveRingMaxOpacity = 1.00;
        private const double ActiveBreathSeconds = 3.5;
        private const double RimLightOpacity = 0.85;
        private const double HoverLiftScale = 1.02;
        private const int HoverMs = 150;

        // ---- hover fill (the seam sweep) ----
        /// <summary>Seam parameter at rest: the 50/50 "/" diagonal.</summary>
        private const double SplitRest = 1.0;
        /// <summary>How much of the card the RECEDING half keeps: the corner peek, as a fraction of each edge.</summary>
        private const double SplitPeekFraction = 0.26;
        private const double SplitFillA = 2.0 - SplitPeekFraction;
        private const double SplitFillB = SplitPeekFraction;
        private const double SeamRestOpacity = 0.60;
        private const double SeamRestThickness = 1.2;
        private const double SeamFilledThickness = 2.4;
        private const double PeekScrimOpacity = 0.20;
        private const double TitleExpandedScale = 1.35;
        /// <summary>Half the ring's 5px stroke, so its OUTER edge lands on the card edge (WPF SplitFeatureCard.xaml.cs:71).</summary>
        private const double RingInset = 2.5;
        /// <summary>ContentRoot's clip radius (RootBorder 12 minus its 1px border).</summary>
        private const double ContentCornerRadius = 11;
        /// <summary>Resting opacity of a half whose feature is OFF (WPF InactiveHalfOpacity).</summary>
        private const double InactiveHalfOpacity = 0.62;
        private const int SplitReducedMs = 110;
        /// <summary>Pill margin + padding, taken off before capping the grown title's width.</summary>
        private const double TitlePillChrome = 34;
        private const int SplitExpandMs = 260;
        private const int SplitCollapseMs = 210;

        private static readonly Geometry EmptyGeometry = new PolylineGeometry(Array.Empty<Point>(), true);

        public static readonly StyledProperty<string> TitleAProperty =
            AvaloniaProperty.Register<SplitFeatureCard, string>(nameof(TitleA), "A");
        public static readonly StyledProperty<string> TitleBProperty =
            AvaloniaProperty.Register<SplitFeatureCard, string>(nameof(TitleB), "B");
        public static readonly StyledProperty<IImageBrushSource?> IconAProperty =
            AvaloniaProperty.Register<SplitFeatureCard, IImageBrushSource?>(nameof(IconA));
        public static readonly StyledProperty<IImageBrushSource?> IconBProperty =
            AvaloniaProperty.Register<SplitFeatureCard, IImageBrushSource?>(nameof(IconB));
        public static readonly StyledProperty<string?> HelpSectionIdAProperty =
            AvaloniaProperty.Register<SplitFeatureCard, string?>(nameof(HelpSectionIdA));
        public static readonly StyledProperty<string?> HelpSectionIdBProperty =
            AvaloniaProperty.Register<SplitFeatureCard, string?>(nameof(HelpSectionIdB));
        public static readonly StyledProperty<bool> IsActiveAProperty =
            AvaloniaProperty.Register<SplitFeatureCard, bool>(nameof(IsActiveA));
        public static readonly StyledProperty<bool> IsActiveBProperty =
            AvaloniaProperty.Register<SplitFeatureCard, bool>(nameof(IsActiveB));

        /// <summary>
        /// Where the seam sits, normalised: the seam is the line x/W + y/H = SplitProgress. 1 is
        /// the resting diagonal, SplitFillA pushes it towards the bottom-right corner, SplitFillB
        /// towards the top-left. A styled property purely so a DoubleTransition can drive it.
        /// </summary>
        private static readonly StyledProperty<double> SplitProgressProperty =
            AvaloniaProperty.Register<SplitFeatureCard, double>(nameof(SplitProgress), SplitRest);

        public static readonly RoutedEvent<RoutedEventArgs> ClickAEvent =
            RoutedEvent.Register<SplitFeatureCard, RoutedEventArgs>(nameof(ClickA), RoutingStrategies.Bubble);
        public static readonly RoutedEvent<RoutedEventArgs> ClickBEvent =
            RoutedEvent.Register<SplitFeatureCard, RoutedEventArgs>(nameof(ClickB), RoutingStrategies.Bubble);
        public static readonly RoutedEvent<RoutedEventArgs> ToggleAEvent =
            RoutedEvent.Register<SplitFeatureCard, RoutedEventArgs>(nameof(ToggleA), RoutingStrategies.Bubble);
        public static readonly RoutedEvent<RoutedEventArgs> ToggleBEvent =
            RoutedEvent.Register<SplitFeatureCard, RoutedEventArgs>(nameof(ToggleB), RoutingStrategies.Bubble);

        public string TitleA { get => GetValue(TitleAProperty); set => SetValue(TitleAProperty, value); }
        public string TitleB { get => GetValue(TitleBProperty); set => SetValue(TitleBProperty, value); }
        public IImageBrushSource? IconA { get => GetValue(IconAProperty); set => SetValue(IconAProperty, value); }
        public IImageBrushSource? IconB { get => GetValue(IconBProperty); set => SetValue(IconBProperty, value); }
        /// <summary>HelpContentService section for half A's "?"; no button when it has no content.</summary>
        public string? HelpSectionIdA { get => GetValue(HelpSectionIdAProperty); set => SetValue(HelpSectionIdAProperty, value); }
        /// <summary>HelpContentService section for half B's "?"; no button when it has no content.</summary>
        public string? HelpSectionIdB { get => GetValue(HelpSectionIdBProperty); set => SetValue(HelpSectionIdBProperty, value); }
        /// <summary>WPF DashboardDepth: on the dashboard an off half stays dim even while hovered.</summary>
        private bool _dashboardDepth;
        public bool DashboardDepth
        {
            get => _dashboardDepth;
            set { _dashboardDepth = value; if (_rootBorder != null) { RefreshSigns(); ApplyHalfRestOpacity(); RefreshDepth(); } }
        }
        public bool IsActiveA { get => GetValue(IsActiveAProperty); set => SetValue(IsActiveAProperty, value); }
        public bool IsActiveB { get => GetValue(IsActiveBProperty); set => SetValue(IsActiveBProperty, value); }
        private double SplitProgress { get => GetValue(SplitProgressProperty); set => SetValue(SplitProgressProperty, value); }

        public event EventHandler<RoutedEventArgs> ClickA { add => AddHandler(ClickAEvent, value); remove => RemoveHandler(ClickAEvent, value); }
        public event EventHandler<RoutedEventArgs> ClickB { add => AddHandler(ClickBEvent, value); remove => RemoveHandler(ClickBEvent, value); }
        public event EventHandler<RoutedEventArgs> ToggleA { add => AddHandler(ToggleAEvent, value); remove => RemoveHandler(ToggleAEvent, value); }
        public event EventHandler<RoutedEventArgs> ToggleB { add => AddHandler(ToggleBEvent, value); remove => RemoveHandler(ToggleBEvent, value); }

        private readonly Border _rootBorder, _halfHostA, _halfHostB, _titlePillA, _titlePillB, _rimLight;
        private readonly Grid _contentRoot;
        private NeonTile? _neonA, _neonB;
        private readonly Path _hoverWashA, _hoverWashB, _peekScrimA, _peekScrimB, _seamLine, _activeRingA, _activeRingB;
        private readonly TextBlock _txtTitleA, _txtTitleB;
        private readonly Border _activeGlow;   // the GlowLayer sibling (CardGlow)
        private double _glowBlur = -1;
        private readonly ScaleTransform _rootScale = new(1, 1), _titleScaleA = new(1, 1), _titleScaleB = new(1, 1);
        /// <summary>Drives SplitProgress. ONE instance, mutated per sweep: replacing it mid-flight
        /// drops the animated value and the seam snaps to the old target before the new sweep.</summary>
        private readonly DoubleTransition _splitTransition = new() { Property = SplitProgressProperty };
        private BeatLoop? _breath;
        private IDisposable? _visibilityWatch;
        private readonly Button _btnHelpA, _btnHelpB;
        private Window? _hostWindow;
        private bool _hovered;
        /// <summary>Which half the pointer has committed the card to: true = A, false = B, null = neither.</summary>
        private bool? _halfHover;

        private readonly Grid[] _regions = new Grid[2], _faces = new Grid[2];
        private readonly Border[] _sockets = new Border[2], _mute = new Border[2];
        private readonly Path[] _bevels = new Path[2];
        private readonly TranslateTransform[] _travel = { new(), new() };
        private readonly RotateTransform[] _tilt = { new(), new() };
        private readonly double[] _tiltTarget = new double[2];
        private bool? _pressedHalf;

        public SplitFeatureCard()
        {
            AvaloniaXamlLoader.Load(this);
            _rootBorder = this.FindControl<Border>("RootBorder")!;
            _halfHostA = this.FindControl<Border>("HalfHostA")!;
            _halfHostB = this.FindControl<Border>("HalfHostB")!;
            _titlePillA = this.FindControl<Border>("TitlePillA")!;
            _titlePillB = this.FindControl<Border>("TitlePillB")!;
            _rimLight = this.FindControl<Border>("RimLight")!;
            _contentRoot = this.FindControl<Grid>("ContentRoot")!;
            _hoverWashA = this.FindControl<Path>("HoverWashA")!;
            _hoverWashB = this.FindControl<Path>("HoverWashB")!;
            _peekScrimA = this.FindControl<Path>("PeekScrimA")!;
            _peekScrimB = this.FindControl<Path>("PeekScrimB")!;
            _seamLine = this.FindControl<Path>("SeamLine")!;
            _activeRingA = this.FindControl<Path>("ActiveRingA")!;
            _activeRingB = this.FindControl<Path>("ActiveRingB")!;
            _txtTitleA = this.FindControl<TextBlock>("TxtTitleA")!;
            _txtTitleB = this.FindControl<TextBlock>("TxtTitleB")!;
            _activeGlow = this.FindControl<Border>("GlowLayer")!;
            _btnHelpA = this.FindControl<Button>("BtnHelpA")!;
            _btnHelpB = this.FindControl<Button>("BtnHelpB")!;
            // WPF SplitFeatureCard.xaml.cs:247: the hover nudge, quiet over both "?" buttons and the V2 corners.
            DashCardTip.Attach(this, () => DashboardDepth, () => new Control?[] { _btnHelpA, _btnHelpB, _cornerA, _cornerB });
            for (int i = 0; i < 2; i++)
            {
                string side = i == 0 ? "A" : "B";
                _regions[i] = this.FindControl<Grid>("HalfRegion" + side)!;
                _faces[i] = this.FindControl<Grid>("HalfFace" + side)!;
                _sockets[i] = this.FindControl<Border>("HalfSocket" + side)!;
                _mute[i] = this.FindControl<Border>("HalfMute" + side)!;
                _bevels[i] = this.FindControl<Path>("DepthBevel" + side)!;
                _faces[i].RenderTransform = new TransformGroup { Children = { _tilt[i], _travel[i] } };
            }
            AddHandler(PointerPressedEvent, OnDepthPress, RoutingStrategies.Tunnel);
            AddHandler(PointerReleasedEvent, (_, _) => { _pressedHalf = null; RefreshDepth(); }, RoutingStrategies.Tunnel);
            PointerCaptureLost += (_, _) => { _pressedHalf = null; RefreshDepth(); };

            _rootScale.Transitions = ScaleTransitions(HoverMs, new QuadraticEaseOut());
            _titleScaleA.Transitions = ScaleTransitions(SplitExpandMs, new QuadraticEaseOut());
            _titleScaleB.Transitions = ScaleTransitions(SplitExpandMs, new QuadraticEaseOut());
            _rootBorder.RenderTransform = _rootScale;
            _activeGlow.RenderTransform = _rootScale;   // the glow lifts with the tile, as WPF's Effect did
            _titlePillA.RenderTransform = _titleScaleA;
            _titlePillB.RenderTransform = _titleScaleB;

            _contentRoot.SizeChanged += (_, _) =>
            {
                UpdateRoundedClip(); RebuildGeometry();
                PositionHelp();
                CapGrownTitle(_txtTitleA, _halfHover == true);   // WPF OnContentSizeChanged (SplitFeatureCard.xaml.cs:320-323)
                CapGrownTitle(_txtTitleB, _halfHover == false);
            };
            PointerEntered += (_, _) => ApplyHover(true);
            PointerExited += (_, _) => { _pressedHalf = null; ApplyHover(false); SetHalfHover(null); RefreshDepth(); };
            PointerMoved += (_, e) =>
            {
                SetHalfHover(IsInHalfA(e.GetPosition(_contentRoot)));
                TiltDepth(e);
            };
            PointerReleased += OnPointerReleased;
            Unloaded += (_, _) =>
            {
                _pressedHalf = null;
                RefreshDepth();
                _visibilityWatch?.Dispose();
                _visibilityWatch = null;
                UnhookWindow();
                Services.UI.NeonIcons.Changed -= OnNeonIconsChanged;
                ApplyActiveBreath(false);
                ResetSplit();
                HelpPopover.Clear(_btnHelpA);
                HelpPopover.Clear(_btnHelpB);
            };
            Loaded += (_, _) =>
            {
                RefreshSigns();
                Services.UI.NeonIcons.Changed -= OnNeonIconsChanged;
                Services.UI.NeonIcons.Changed += OnNeonIconsChanged;
                // Improvement over WPF: the breath parks while a hidden tab holds the tile.
                _visibilityWatch = EffectiveVisibility.Watch(this, ApplyActiveState);
                HookWindow(TopLevel.GetTopLevel(this) as Window);
                ApplyActiveState(); // re-arm the breath after a detach/re-attach (tab switch)
                RefreshHelp();
            };
            Transitions = new Transitions { _splitTransition };
            // Both halves start OFF and the property callbacks fire only on a change.
            ApplyHalfRestOpacity();
        }

        /// <summary>WPF RefreshFx: re-applies the motion/tier/focus gates; the shell calls it on Env.MotionGateChanged.</summary>
        internal void RefreshFx() => ApplyActiveState();

        /// <summary>True while the breath clock runs (test seam).</summary>
        internal bool IsBreathing => _breath != null;

        private void HookWindow(Window? window)
        {
            if (ReferenceEquals(_hostWindow, window)) return;
            UnhookWindow();
            _hostWindow = window;
            if (window == null) return;
            window.Activated += OnHostWindowStateish;
            window.Deactivated += OnHostWindowStateish;
            window.PropertyChanged += OnHostWindowProperty;
        }

        private void UnhookWindow()
        {
            if (_hostWindow == null) return;
            _hostWindow.Activated -= OnHostWindowStateish;
            _hostWindow.Deactivated -= OnHostWindowStateish;
            _hostWindow.PropertyChanged -= OnHostWindowProperty;
            _hostWindow = null;
        }

        private void OnHostWindowStateish(object? sender, EventArgs e) => ApplyActiveState();

        private void OnHostWindowProperty(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            // Activated fires before IsActive becomes true, including when a guide dialog closes.
            if (e.Property == Window.WindowStateProperty || e.Property == WindowBase.IsActiveProperty) ApplyActiveState();
        }

        private void RefreshHelp()
        {
            ApplyHelp(_btnHelpA, HelpSectionIdA);
            ApplyHelp(_btnHelpB, HelpSectionIdB);
            ApplyHelpForHover();
        }

        private static void ApplyHelp(Button button, string? id)
        {
            if (string.IsNullOrWhiteSpace(id) || !HelpContentService.HasContent(id))
            {
                HelpPopover.Clear(button);
                button.IsVisible = false;
                return;
            }
            HelpPopover.Attach(button, HelpContentService.GetContent(id));
            button.IsVisible = true;
        }

        /// <summary>While one half fills the tile, the other half's "?" steps aside with its title.</summary>
        private void ApplyHelpForHover()
        {
            ApplySuperHover();
            _btnHelpA.Opacity = _halfHover == false ? 0 : 1;
            _btnHelpA.IsHitTestVisible = _halfHover != false;
            _btnHelpB.Opacity = _halfHover == true ? 0 : 1;
            _btnHelpB.IsHitTestVisible = _halfHover != true;
        }

        /// <summary>An OFF half rests dim unless the pointer has committed a non-dashboard card to it.</summary>
        private void ApplyHalfRestOpacity(bool snapMute = false)
        {
            _neonA?.Light(IsActiveA);
            _neonB?.Light(IsActiveB);
            _neonA?.Hover(_halfHover == true && AmbientAllowed);
            _neonB?.Hover(_halfHover == false && AmbientAllowed);
            if (_neonA != null) _neonA.Opacity = IsActiveA ? 1 : .79;
            if (_neonB != null) _neonB.Opacity = IsActiveB ? 1 : .79;
            _halfHostA.Opacity = IsActiveA || (!DashboardDepth && _halfHover == true) ? 1.0 : InactiveHalfOpacity;
            _halfHostB.Opacity = IsActiveB || (!DashboardDepth && _halfHover == false) ? 1.0 : InactiveHalfOpacity;
            ApplyHalfMute(snapMute);
        }

        private void ApplyHalfMute(bool snap)
        {
            int ms = snap ? 0 : CardMuteRule.TransitionMs(Env.AllowTransitions, IsLoaded);
            for (int i = 0; i < 2; i++)
            {
                if (_mute[i] == null) continue;
                double target = CardMuteRule.ShouldMuteHalf(i == 0 ? IsActiveA : IsActiveB,
                    !DashboardDepth && _halfHover == (i == 0)) ? 1 : 0;
                if (ms == 0) Snap(_mute[i], () => _mute[i].Opacity = target);
                else
                {
                    _mute[i].Transitions = new Transitions
                    { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(ms), Easing = new QuadraticEaseOut() } };
                    _mute[i].Opacity = target;
                }
            }
        }

        /// <summary>WPF SweepAllowed: the sweep costs a geometry per frame, so it wants Full motion
        /// on a tier that pays for glow; below that the seam snaps to its end state.</summary>
        private static bool SweepAllowed =>
            Env.AllowTransitions && Env.AllowAmbientLoops && Env.AllowGlow(Env.CurrentTier);

        /// <summary>Sets a value with the target's transitions detached, so it lands without motion.</summary>
        private static void Snap(Animatable target, Action set)
        {
            var t = target.Transitions;
            target.Transitions = null;
            set();
            target.Transitions = t;
        }

        private static Transitions ScaleTransitions(int ms, Easing easing) => new()
        {
            new DoubleTransition { Property = ScaleTransform.ScaleXProperty, Duration = TimeSpan.FromMilliseconds(ms), Easing = easing },
            new DoubleTransition { Property = ScaleTransform.ScaleYProperty, Duration = TimeSpan.FromMilliseconds(ms), Easing = easing },
        };

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (_rootBorder is null) return; // fired before the XAML loaded
            if (change.Property == TitleAProperty)
            {
                _txtTitleA.Text = TitleA ?? "";
                CapGrownTitle(_txtTitleA, _halfHover == true);
            }
            else if (change.Property == TitleBProperty) _txtTitleB.Text = TitleB ?? "";
            else if (change.Property == IconAProperty) { ApplyIcon(_halfHostA, _mute[0], IconA); RefreshSigns(); }
            else if (change.Property == IconBProperty) { ApplyIcon(_halfHostB, _mute[1], IconB); RefreshSigns(); }
            else if (change.Property == IsActiveAProperty || change.Property == IsActiveBProperty) ApplyActiveState();
            else if (change.Property == HelpSectionIdAProperty || change.Property == HelpSectionIdBProperty) RefreshHelp();
            else if (change.Property == SplitProgressProperty) RebuildGeometry();
            else if (change.Property == IsVisibleProperty && !IsVisible)
            { _pressedHalf = null; ResetSplit(); RefreshDepth(); }
        }

        private void OnNeonIconsChanged() =>
            global::Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (IsLoaded) RefreshSigns(); });

        private void RefreshSigns()
        {
            NeonTile.Apply(ref _neonA, _halfHostA, DashboardDepth && IconA != null ? Name : null, 1);
            NeonTile.Apply(ref _neonB, _halfHostB, DashboardDepth && IconB != null ? Name : null, -1);
            PositionHelp();
            if (IsLoaded)
            {
                ApplyHalfRestOpacity();
                RebuildGeometry();
            }
        }

        // Keep help at the outside edge, clear of the glass on the resting diagonal.
        private void PositionHelp()
        {
            double offset = Math.Max(32, _contentRoot.Bounds.Height * .555);
            _btnHelpA.Margin = new Thickness(8, _neonA == null ? 32 : offset, 0, 0);
            _btnHelpB.Margin = new Thickness(0, 0, 8, _neonB == null ? 32 : offset);
        }

        private static void ApplyIcon(Border host, Border mute, IImageBrushSource? src)
        {
            host.Background = src == null
                ? null
                : new ImageBrush(src) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Center };
            var grey = CardArtDesaturate.Of(src);
            mute.Background = grey == null ? null : new ImageBrush(grey) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Center };
            // See FeatureCard.ApplyArt: invalidate the retained plate on an artwork change.
            host.CacheMode = new BitmapCache { RenderAtScale = FeatureCard.ArtCacheScale };
        }

        // ============================== geometry ==============================

        /// <summary>True when the point sits on half A's side of the seam AT THE SEAM'S CURRENT
        /// POSITION, so the test follows the fill right down to the corner wedge.</summary>
        private bool IsInHalfA(Point p)
        {
            double w = _contentRoot.Bounds.Width, h = _contentRoot.Bounds.Height;
            if (w <= 0 || h <= 0) return true;
            return p.X / w + p.Y / h <= SplitProgress;
        }

        /// <summary>Rounded clip for the whole content stack: the polygon clips have square outer
        /// corners, so without this the art pokes past the rounded frame at every card corner.</summary>
        private void UpdateRoundedClip()
        {
            var b = _contentRoot.Bounds;
            _contentRoot.Clip = b.Width <= 0 || b.Height <= 0
                ? null
                : new RectangleGeometry(new Rect(0, 0, b.Width, b.Height)) { RadiusX = 11, RadiusY = 11 };
        }

        /// <summary>Rebuilds every seam-dependent geometry. Runs on resize AND on every frame of the sweep.</summary>
        private void RebuildGeometry()
        {
            double w = _contentRoot.Bounds.Width, h = _contentRoot.Bounds.Height;
            if (w <= 0 || h <= 0) return;
            double k = SplitProgress;
            double opening = (k - SplitRest) / (SplitFillA - SplitRest);
            _neonA?.Sweep(opening);
            _neonB?.Sweep(opening);

            var regionA = RegionGeometry(true, k, w, h, 0);
            var regionB = RegionGeometry(false, k, w, h, 0);

            _regions[0].Clip = regionA;
            _regions[1].Clip = regionB;
            _bevels[0].Data = RegionGeometry(true, k, w, h, 1);
            _bevels[1].Data = RegionGeometry(false, k, w, h, 1);
            _hoverWashA.Data = regionA;
            _hoverWashB.Data = regionB;

            // Rings inset by their stroke so the outline hugs the region instead of being clipped.
            if (_activeRingA.IsVisible) _activeRingA.Data = RingGeometry(true, k, w, h);
            if (_activeRingB.IsVisible) _activeRingB.Data = RingGeometry(false, k, w, h);

            var (s1, s2) = SeamPoints(k, w, h);
            _seamLine.Data = new LineGeometry(s1, s2);

            ApplyPeekChrome(k, regionA, regionB);
        }

        /// <summary>The corner-peek chrome, a function of how far the fill has run: 0 at rest, 1 filled.
        /// The scrim goes on the RECEDING half; the seam brightens and thickens for both.</summary>
        private void ApplyPeekChrome(double k, Geometry regionA, Geometry regionB)
        {
            double fill = Math.Min(1.0, Math.Abs(k - SplitRest) / (SplitRest - SplitPeekFraction));
            bool aFilling = k > SplitRest;

            _peekScrimA.Data = regionA;
            _peekScrimB.Data = regionB;
            _peekScrimA.Opacity = aFilling ? 0 : fill * PeekScrimOpacity;
            _peekScrimB.Opacity = aFilling ? fill * PeekScrimOpacity : 0;

            _seamLine.Opacity = SeamRestOpacity + (1 - SeamRestOpacity) * fill;
            _seamLine.StrokeThickness = SeamRestThickness + (SeamFilledThickness - SeamRestThickness) * fill;
        }

        /// <summary>The seam's two endpoints on the card's edge for a given seam parameter.</summary>
        private static (Point A, Point B) SeamPoints(double k, double w, double h)
            => k <= SplitRest
                ? (new Point(k * w, 0), new Point(0, k * h))
                : (new Point(w, (k - SplitRest) * h), new Point((k - SplitRest) * w, h));

        /// <summary>One half's region: the card rectangle (optionally inset) clipped against the
        /// seam's half-plane. A real polygon clip, because the shape passes through triangle,
        /// pentagon, square and nothing as the seam sweeps.</summary>
        private static Geometry RegionGeometry(bool halfA, double k, double w, double h, double inset)
        {
            double l = inset, t = inset, r = w - inset, b = h - inset;
            if (r <= l || b <= t) return EmptyGeometry;

            // Insetting the diagonal means moving the line along its own normal, and the seam's
            // gradient is (1/w, 1/h) - so `inset` pixels are worth that much of k.
            double seamK = k + (halfA ? -1 : 1) * inset * Math.Sqrt(1.0 / (w * w) + 1.0 / (h * h));
            double sign = halfA ? 1.0 : -1.0;

            var rect = new[] { new Point(l, t), new Point(r, t), new Point(r, b), new Point(l, b) };
            var kept = new List<Point>(6);
            for (int i = 0; i < rect.Length; i++)
            {
                Point p1 = rect[i], p2 = rect[(i + 1) % rect.Length];
                double d1 = sign * (p1.X / w + p1.Y / h - seamK);
                double d2 = sign * (p2.X / w + p2.Y / h - seamK);
                if (d1 <= 0) AddVertex(kept, p1);
                if ((d1 <= 0) != (d2 <= 0))
                {
                    double f = d1 / (d1 - d2);
                    AddVertex(kept, new Point(p1.X + (p2.X - p1.X) * f, p1.Y + (p2.Y - p1.Y) * f));
                }
            }
            // The ends of the sweep put a corner exactly on the seam, which the clip walks into twice.
            if (kept.Count > 1 && Near(kept[0], kept[^1])) kept.RemoveAt(kept.Count - 1);
            if (kept.Count < 3) return EmptyGeometry;

            return new PolylineGeometry(kept, true);
        }

        /// <summary>One half's active ring: the region inset by half the stroke, its card corners
        /// rounded to the content clip's arc so the ring does not bare the card body there.</summary>
        private static Geometry RingGeometry(bool halfA, double k, double w, double h)
        {
            var region = RegionGeometry(halfA, k, w, h, RingInset);
            if (ReferenceEquals(region, EmptyGeometry) || w <= 2 * RingInset || h <= 2 * RingInset) return EmptyGeometry;
            double r = ContentCornerRadius - RingInset;
            var rounded = new RectangleGeometry(new Rect(RingInset, RingInset, w - 2 * RingInset, h - 2 * RingInset)) { RadiusX = r, RadiusY = r };
            return new CombinedGeometry(GeometryCombineMode.Intersect, rounded, region);
        }

        private static void AddVertex(List<Point> poly, Point p)
        {
            if (poly.Count > 0 && Near(poly[^1], p)) return;
            poly.Add(p);
        }

        private static bool Near(Point a, Point b) => Math.Abs(a.X - b.X) < 0.01 && Math.Abs(a.Y - b.Y) < 0.01;

        // ============================== input ==============================

        private void OnDepthPress(object? sender, PointerPressedEventArgs e)
        {
            var point = e.GetCurrentPoint(_contentRoot);
            if (!DashboardDepth || (!point.Properties.IsLeftButtonPressed && !point.Properties.IsRightButtonPressed)) return;
            _pressedHalf = IsInHalfA(point.Position);
            RefreshDepth();
        }

        private void TiltDepth(PointerEventArgs e)
        {
            bool allow = DashboardDepth && _pressedHalf == null && Env.Level != MotionLevel.Off
                && Env.CurrentTier != PerformanceTier.Performance;
            for (int i = 0; i < 2; i++)
            {
                var at = e.GetPosition(_faces[i]);
                var size = _faces[i].Bounds.Size;
                double angle = allow && _halfHover == (i == 0) && size.Width > 0 && size.Height > 0
                    ? DashboardDepthLaw.TiltFor(at.X / size.Width * 2 - 1, at.Y / size.Height * 2 - 1) : 0;
                TiltTo(i, angle, new LinearEasing());
            }
        }

        private void RefreshDepth()
        {
            if (_faces[0] == null) return;
            for (int i = 0; i < 2; i++)
            {
                bool active = DashboardDepth && (i == 0 ? IsActiveA : IsActiveB);
                bool pressed = _pressedHalf == (i == 0);
                bool hovered = _halfHover == (i == 0);
                _sockets[i].IsVisible = _bevels[i].IsVisible = DashboardDepth;
                _bevels[i].Opacity = pressed ? 1 : active ? 0.75 : 0.9;
                if (this.TryFindResource(DashboardDepthLaw.BevelKeyFor(pressed, active), out var lamp) && lamp is IBrush brush)
                    _bevels[i].Stroke = brush;
                double target = DashboardDepthLaw.TravelFor(DashboardDepth, pressed, active, hovered);
                double from = _travel[i].Y;
                int ms = DepthLaw.Ms(pressed ? DepthLaw.PressMs : DepthLaw.ReleaseMs, Env.Level);
                Easing easing = !pressed && target < from ? new DepthSpring(from, target) : new QuadraticEaseOut();
                if (target != from || !Env.AllowTransitions)
                    SetDepthValue(_travel[i], TranslateTransform.YProperty, target, ms, easing);
                if (!hovered || pressed || !DashboardDepth || Env.Level == MotionLevel.Off || Env.CurrentTier == PerformanceTier.Performance)
                    TiltTo(i, 0, new QuadraticEaseOut());
            }
        }

        // Pointer moves fire constantly: an unchanged target must not restart (or cancel) the running tween.
        private void TiltTo(int i, double angle, Easing easing)
        {
            if (angle == _tiltTarget[i]) return;
            _tiltTarget[i] = angle;
            SetDepthValue(_tilt[i], RotateTransform.AngleProperty, angle, DepthLaw.Ms(DepthLaw.HoverMs, Env.Level), easing);
        }

        private void SetDepthValue<T>(T transform, StyledProperty<double> property, double value, int ms, Easing easing)
            where T : Transform
        {
            if (ms <= 0 || !IsLoaded || !IsEffectivelyVisible)
            { Snap(transform, () => transform.SetValue(property, value)); return; }
            var duration = TimeSpan.FromMilliseconds(ms);
            // Reuse the transform's one transition when nothing about it changed; a new set cancels the tween.
            if (transform.Transitions is not [DoubleTransition t] || t.Property != property || t.Duration != duration
                || t.Easing.GetType() != easing.GetType() || easing is DepthSpring)
                transform.Transitions = new Transitions
                {
                    new DoubleTransition { Property = property, Duration = duration, Easing = easing }
                };
            transform.SetValue(property, value);
        }

        // WPF's release keyframes: 65% reaches one pixel above rest, then settles.
        private sealed class DepthSpring(double from, double target) : Easing
        {
            public override double Ease(double progress)
            {
                double peak = 1 + DepthLaw.ReleaseOvershootPx / (from - target);
                if (progress <= 0.65)
                {
                    double t = progress / 0.65;
                    return peak * (1 - (1 - t) * (1 - t));
                }
                double u = (progress - 0.65) / 0.35;
                double ease = u < 0.5 ? 2 * u * u : 1 - Math.Pow(-2 * u + 2, 2) / 2;
                return peak + (1 - peak) * ease;
            }
        }

        private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            // Purely positional, against the seam where it is DRAWN at that instant - the corner
            // wedge is on screen precisely so it can be clicked. A press on a "?" never opens or
            // toggles the half under it.
            if (e.Source is Visual src && (src == _btnHelpA || src == _btnHelpB
                || _btnHelpA.IsVisualAncestorOf(src) || _btnHelpB.IsVisualAncestorOf(src))) return;
            if (e.InitialPressMouseButton is not (MouseButton.Left or MouseButton.Right)) return;
            bool halfA = IsInHalfA(e.GetPosition(_contentRoot));
            bool right = e.InitialPressMouseButton == MouseButton.Right;
            bool toggle = DashboardDepthLaw.ToggleFor(DashboardDepth,
                global::ConditioningControlPanel.CoreSettings.Current.DashboardInvertClicks, right);
            if (PressedSuperCorner(e, toggle, ref halfA)) return;   // the V2 corners (SplitFeatureCard.Super.cs)
            if (right || toggle) e.Handled = true;
            var routed = toggle ? (halfA ? ToggleAEvent : ToggleBEvent) : (halfA ? ClickAEvent : ClickBEvent);
            RaiseEvent(new RoutedEventArgs(routed, this));
        }

        /// <summary>Commits the card to a half: the wash flips, the seam sweeps, its title grows.
        /// Null hands the card back to the 50/50 split. Idempotent: PointerMoved calls this on every pixel.</summary>
        private void SetHalfHover(bool? halfA)
        {
            if (_halfHover == halfA) return;
            _halfHover = halfA;
            ApplyHelpForHover();
            ApplyHalfRestOpacity();
            RefreshDepth();

            _hoverWashA.Opacity = halfA == true ? 1 : 0;
            _hoverWashB.Opacity = halfA == false ? 1 : 0;

            double target = halfA switch { true => SplitFillA, false => SplitFillB, _ => SplitRest };
            bool expanding = halfA != null;
            // WPF: a to-only DoubleAnimation; here the one transition, retuned so expand and
            // collapse keep their own durations and easings.
            _splitTransition.Duration = TimeSpan.FromMilliseconds(expanding ? SplitExpandMs : SplitCollapseMs);
            _splitTransition.Easing = expanding ? new CubicEaseOut() : new CubicEaseIn();
            if (SweepAllowed) SplitProgress = target;
            else Snap(this, () => SplitProgress = target); // gated off: the static end state
            ApplyTitleEmphasis(halfA);
        }

        /// <summary>The filled half's title grows into the card; the other one gets out of the way.</summary>
        private void ApplyTitleEmphasis(bool? halfA)
        {
            bool animate = Env.AllowTransitions;
            int ms = !SweepAllowed ? SplitReducedMs : halfA == null ? SplitCollapseMs : SplitExpandMs;
            CapGrownTitle(_txtTitleA, halfA == true);
            CapGrownTitle(_txtTitleB, halfA == false);
            EmphasiseTitle(_titlePillA, _titleScaleA, grown: halfA == true, hidden: halfA == false, animate, ms);
            EmphasiseTitle(_titlePillB, _titleScaleB, grown: halfA == false, hidden: halfA == true, animate, ms);
        }

        private static void EmphasiseTitle(Border pill, ScaleTransform scale, bool grown, bool hidden, bool animate, int ms)
        {
            foreach (var t in (IEnumerable<ITransition>?)scale.Transitions ?? Array.Empty<ITransition>())
                if (t is DoubleTransition d) d.Duration = TimeSpan.FromMilliseconds(ms);
            foreach (var t in (IEnumerable<ITransition>?)pill.Transitions ?? Array.Empty<ITransition>())
                if (t is DoubleTransition d) d.Duration = TimeSpan.FromMilliseconds(ms);
            double to = grown ? TitleExpandedScale : 1.0, opacity = hidden ? 0.0 : 1.0;
            if (animate) { scale.ScaleX = scale.ScaleY = to; pill.Opacity = opacity; return; }
            Snap(scale, () => scale.ScaleX = scale.ScaleY = to);
            Snap(pill, () => pill.Opacity = opacity);
        }

        /// <summary>A render scale is applied after measure, so a grown pill would run its longer
        /// localised titles under ClipToBounds with no ellipsis. Cap the width the scale leaves it.</summary>
        private void CapGrownTitle(TextBlock text, bool grown)
        {
            // WPF SplitFeatureCard.xaml.cs:690-698: a V2 corner pushes the pill in, and a resting name ends in an
            // ellipsis where the seam would cut it.
            double w = _contentRoot.Bounds.Width;
            bool halfA = ReferenceEquals(text, _txtTitleA);
            if (halfA && Name is ("ComboVideoBubble" or "ComboSpiralPink") && w > 0 && _contentRoot.Bounds.Height > 0)
            {
                // Fit the two words between the star and the diagonal, including longer translations.
                double inset = _cornerA == null ? 8 : 26;
                _titlePillA.Margin = new Thickness(inset, 3, 0, 0);
                double clear = _cornerA == null ? 2 : 8;   // the star's edge leans over the pill: without this it cuts the first letter
                _titlePillA.Padding = new Thickness(clear, 0, 2, 0);
                text.TextWrapping = TextWrapping.Wrap;
                text.TextAlignment = TextAlignment.Center;
                text.MaxLines = 2;
                text.LineHeight = 11.5;
                text.Padding = new Thickness(0, 0, 0, 3);   // the tight line leaves no room for a y or a p: a TextBlock cuts them off
                text.MaxWidth = Math.Max(40, grown
                    ? (w - inset - 6) / TitleExpandedScale - 2 - clear
                    : w * (1 - 28 / _contentRoot.Bounds.Height) - inset - 6 - clear);
                var face = new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch);
                double longest = 1;
                foreach (string word in (text.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    longest = Math.Max(longest, new FormattedText(word, System.Globalization.CultureInfo.CurrentUICulture,
                        text.FlowDirection, face, 11, Brushes.White).Width);
                text.FontSize = Math.Clamp(11 * (text.MaxWidth - 1) / longest, 9, 11);
                return;
            }
            double corner = (halfA ? _cornerA : _cornerB) != null ? CornerInset - 8 : 0;
            text.MaxWidth = grown && w > 0
                ? Math.Max(40, (w - TitlePillChrome - corner) / TitleExpandedScale)
                : RestRoom(halfA);
        }

        /// <summary>WPF RestRoom (:166-177): the room a resting title has before it meets the seam. The pill sits
        /// about 27 px in from its edge, and the seam has come that far across by then.</summary>
        internal double RestRoom(bool halfA)
        {
            double w = _contentRoot.Bounds.Width, h = _contentRoot.Bounds.Height;
            if (w <= 0 || h <= 0) return double.PositiveInfinity;
            double inset = (halfA ? _cornerA : _cornerB) != null ? CornerInset : 8;
            return Math.Max(30, w * (1 - 27 / h) - inset - 19);
        }

        /// <summary>Drops any in-flight fill back to the resting split, without motion.</summary>
        private void ResetSplit()
        {
            _halfHover = null;
            ApplyHelpForHover();
            ApplyHalfRestOpacity(snapMute: true);
            RefreshDepth();
            Transitions = null; // no motion on the way back
            SplitProgress = SplitRest;
            Transitions = new Transitions { _splitTransition };
            // Assigning a value it already holds raises no change, so rebuild explicitly.
            RebuildGeometry();
            _hoverWashA.Opacity = 0;
            _hoverWashB.Opacity = 0;
            CapGrownTitle(_txtTitleA, false);
            CapGrownTitle(_txtTitleB, false);
            EmphasiseTitle(_titlePillA, _titleScaleA, grown: false, hidden: false, animate: false, ms: 0);
            EmphasiseTitle(_titlePillB, _titleScaleB, grown: false, hidden: false, animate: false, ms: 0);
        }

        // ============================== FX (kept in step with FeatureCard) ==============================

        private void ApplyActiveState()
        {
            RefreshDepth();
            _activeRingA.IsVisible = IsActiveA;
            _activeRingB.IsVisible = IsActiveB;
            ApplyHalfRestOpacity();
            // RebuildGeometry only draws the rings that are on screen, so a ring that just came on
            // needs this to get its geometry.
            RebuildGeometry();
            ApplyActiveBreath(IsActiveA || IsActiveB);
        }

        /// <summary>The card-level glow breathes when EITHER half is on (the drop shadow cannot be
        /// halved); the per-half rings breathe with it.</summary>
        private void ApplyActiveBreath(bool active)
        {
            _breath?.Stop();
            _breath = null;
            _activeRingA.Opacity = ActiveRingMaxOpacity;
            _activeRingB.Opacity = ActiveRingMaxOpacity;
            if (!active) { _activeGlow.Opacity = 0; return; }

            var tier = Env.CurrentTier;
            bool glow = Env.AllowGlow(tier) && Env.Level != MotionLevel.Off;
            if (glow) SetGlowBlur(Math.Min(CardGlow.BlurRadius, Env.MaxGlowBlurRadius(tier)));
            // Visibility + window focus + motion + tier, exactly WPF's AmbientAllowed: parked at peak.
            if (!AmbientAllowed) { _activeGlow.Opacity = glow ? ActiveGlowMaxOpacity : 0; return; }

            // WPF Breathe: 3.5 s, AutoReverse, SineEase InOut, 30 fps; on the shared 30 fps beat
            // instead of an infinite Animation (P82). Only the ring of a half that is on breathes.
            bool a = IsActiveA, b = IsActiveB;
            _breath = new BeatLoop(this, t =>
            {
                double k = BeatLoop.Breath(t, ActiveBreathSeconds);
                if (a) _neonA?.IlluminateAt(t);
                if (b) _neonB?.IlluminateAt(t);
                double ring = ActiveRingMinOpacity + (ActiveRingMaxOpacity - ActiveRingMinOpacity) * k;
                _activeGlow.Opacity = glow ? ActiveGlowMinOpacity + (ActiveGlowMaxOpacity - ActiveGlowMinOpacity) * k : 0;
                if (a) _activeRingA.Opacity = ring;
                if (b) _activeRingB.Opacity = ring;
            });
            _breath.Start();
        }

        private void SetGlowBlur(double blur)
        {
            if (blur == _glowBlur) return;
            _glowBlur = blur;
            CardGlow.Bind(_activeGlow, blur);
        }

        private bool AmbientAllowed =>
            IsEffectivelyVisible
            && (_hostWindow == null || (_hostWindow.IsActive && _hostWindow.WindowState != WindowState.Minimized))
            && Env.AllowAmbientLoops;

        private void ApplyHover(bool on)
        {
            if (_hovered == on) return;
            _hovered = on;
            // WPF: no lift on a dashboard (depth) card; Motion Off snaps the rim and the lift.
            double lift = on && !DashboardDepth ? HoverLiftScale : 1;
            if (Env.AllowTransitions)
            {
                _rootScale.ScaleX = _rootScale.ScaleY = lift;
                _rimLight.Opacity = on ? RimLightOpacity : 0;
                return;
            }
            Snap(_rootScale, () => _rootScale.ScaleX = _rootScale.ScaleY = lift); // WPF HoverLift snaps to the lift
            Snap(_rimLight, () => _rimLight.Opacity = on ? RimLightOpacity : 0);
        }
    }
}
