using System;
using System.Threading;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Env = ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env;

namespace ConditioningControlPanel.Avalonia.Views.Features
{
    /// <summary>
    /// Click-to-open tile for a feature on the dashboard grid. Shows an icon + title; when
    /// locked, desaturates the content and overlays a padlock + required level. Ported from the
    /// WPF head; the property surface (Title, Icon, Glyph, LockLevel, IsLocked, IsActive,
    /// HelpSectionId, TierBadge, TeaseTier) and the Click / ToggleRequested events are the same,
    /// so a dashboard can be written against either.
    ///
    /// FX: hover = a 1.02 lift + 150ms rim-light, active = the glow and the ring breathing on one
    /// 3.5s clock. The breath pauses while the tile is not effectively visible (a hidden tab,
    /// via EffectiveVisibility), which WPF does not do.
    /// Tease livery uses TierFxBorder's shared frame clock; motion/performance gates retain the static rim.
    /// </summary>
    public partial class FeatureCard : UserControl
    {
        private const double ActiveGlowMinOpacity = 0.50;
        private const double ActiveGlowMaxOpacity = 0.90;
        private const double ActiveRingMinOpacity = 0.55;
        private const double ActiveRingMaxOpacity = 1.00;
        private const double ActiveBreathSeconds = 3.5;
        private const double RimLightOpacity = 0.85;
        private const double HoverLiftScale = 1.02;

        /// <summary>The art caches' render scale (the axaml repeats it): at least the hover lift (1.02) times
        /// HoverPop's 1.06, so a hovered plate is never an upscaled cache bitmap.</summary>
        internal const double ArtCacheScale = 1.1;
        private const int HoverMs = 150;
        private const double TeaseBlurRadius = 26;
        private const double TeaseBorderThickness = 2;
        private const double ContentClipRadius = 11;

        public static readonly StyledProperty<string> TitleProperty =
            AvaloniaProperty.Register<FeatureCard, string>(nameof(Title), "Feature");
        public static readonly StyledProperty<IImageBrushSource?> IconProperty =
            AvaloniaProperty.Register<FeatureCard, IImageBrushSource?>(nameof(Icon));
        public static readonly StyledProperty<string?> GlyphProperty =
            AvaloniaProperty.Register<FeatureCard, string?>(nameof(Glyph));
        public static readonly StyledProperty<int> LockLevelProperty =
            AvaloniaProperty.Register<FeatureCard, int>(nameof(LockLevel));
        public static readonly StyledProperty<bool> IsLockedProperty =
            AvaloniaProperty.Register<FeatureCard, bool>(nameof(IsLocked));
        public static readonly StyledProperty<bool> IsActiveProperty =
            AvaloniaProperty.Register<FeatureCard, bool>(nameof(IsActive));
        public static readonly StyledProperty<string?> HelpSectionIdProperty =
            AvaloniaProperty.Register<FeatureCard, string?>(nameof(HelpSectionId));
        public static readonly StyledProperty<string?> TierBadgeProperty =
            AvaloniaProperty.Register<FeatureCard, string?>(nameof(TierBadge));
        public static readonly StyledProperty<int> TeaseTierProperty =
            AvaloniaProperty.Register<FeatureCard, int>(nameof(TeaseTier));

        public static readonly RoutedEvent<RoutedEventArgs> ClickEvent =
            RoutedEvent.Register<FeatureCard, RoutedEventArgs>(nameof(Click), RoutingStrategies.Bubble);
        public static readonly RoutedEvent<RoutedEventArgs> ToggleRequestedEvent =
            RoutedEvent.Register<FeatureCard, RoutedEventArgs>(nameof(ToggleRequested), RoutingStrategies.Bubble);

        public string Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
        public IImageBrushSource? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }
        public string? Glyph { get => GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
        /// <summary>Required level for this feature. 0 means always unlocked.</summary>
        public int LockLevel { get => GetValue(LockLevelProperty); set => SetValue(LockLevelProperty, value); }
        public bool IsLocked { get => GetValue(IsLockedProperty); set => SetValue(IsLockedProperty, value); }
        /// <summary>Highlights the card with a glow + ring when the underlying feature is enabled.</summary>
        public bool IsActive { get => GetValue(IsActiveProperty); set => SetValue(IsActiveProperty, value); }
        /// <summary>ID of the HelpContentService entry behind the "?" icon. Null/unknown hides it.</summary>
        public string? HelpSectionId { get => GetValue(HelpSectionIdProperty); set => SetValue(HelpSectionIdProperty, value); }
        /// <summary>Short price tag pill, top-left ("TIER 1", "LAB", "SOON"). Null/blank hides it.</summary>
        public string? TierBadge { get => GetValue(TierBadgeProperty); set => SetValue(TierBadgeProperty, value); }
        /// <summary>0 = normal card, 1 = gold tease livery, 2+ = diamond. Blurs the art, veils it, wears a "?".</summary>
        public int TeaseTier { get => GetValue(TeaseTierProperty); set => SetValue(TeaseTierProperty, value); }

        public event EventHandler<RoutedEventArgs> Click { add => AddHandler(ClickEvent, value); remove => RemoveHandler(ClickEvent, value); }
        /// <summary>Raised by the toggle gesture (right-click by default; inverted on dashboard toggle tiles).</summary>
        public event EventHandler<RoutedEventArgs> ToggleRequested { add => AddHandler(ToggleRequestedEvent, value); remove => RemoveHandler(ToggleRequestedEvent, value); }

        private readonly Border _rootBorder, _imgIconMute, _depthSocket, _imgIconHost, _glyphHost, _rimLight, _activeBorder, _lockedOverlay, _tierBadgeHost, _v2BadgeHost;
        private readonly Grid _contentRoot, _teaseHost;
        private readonly TextBlock _txtTitle, _txtGlyph, _txtTeaseGlyph, _txtLockLabel, _txtTierBadge;
        private readonly Button _btnHelp;
        private readonly Border _activeGlow;   // the GlowLayer sibling (CardGlow)
        private double _glowBlur = -1;
        private readonly ScaleTransform _rootScale = new(1, 1);
        private readonly Transitions _hoverTransitions;
        private readonly Transitions? _rimTransitions;
        private BeatLoop? _breath;
        private IDisposable? _visibilityWatch;
        private Window? _hostWindow;
        private bool _hovered;
        private readonly DashboardCardDepth _depth;
        private NeonTile? _neon;
        internal DashboardCardDepth Depth => _depth;

        public FeatureCard()
        {
            AvaloniaXamlLoader.Load(this);
            _rootBorder = this.FindControl<Border>("RootBorder")!;
            _imgIconHost = this.FindControl<Border>("ImgIconHost")!;
            _imgIconMute = this.FindControl<Border>("ImgIconMute")!;
            _depthSocket = this.FindControl<Border>("DepthSocket")!;
            _glyphHost = this.FindControl<Border>("GlyphHost")!;
            _rimLight = this.FindControl<Border>("RimLight")!;
            _activeBorder = this.FindControl<Border>("ActiveBorder")!;
            _lockedOverlay = this.FindControl<Border>("LockedOverlay")!;
            _tierBadgeHost = this.FindControl<Border>("TierBadgeHost")!;
            _v2BadgeHost = this.FindControl<Border>("V2BadgeHost")!;
            _contentRoot = this.FindControl<Grid>("ContentRoot")!;
            _teaseHost = this.FindControl<Grid>("TeaseHost")!;
            _txtTitle = this.FindControl<TextBlock>("TxtTitle")!;
            _txtGlyph = this.FindControl<TextBlock>("TxtGlyph")!;
            _txtTeaseGlyph = this.FindControl<TextBlock>("TxtTeaseGlyph")!;
            _txtLockLabel = this.FindControl<TextBlock>("TxtLockLabel")!;
            _txtTierBadge = this.FindControl<TextBlock>("TxtTierBadge")!;
            _btnHelp = this.FindControl<Button>("BtnHelp")!;
            _activeGlow = this.FindControl<Border>("GlowLayer")!;
            // WPF FeatureCard.xaml.cs:352: the hover nudge that says which click does what, quiet over the "?" and the V2 corner.
            DashCardTip.Attach(this, () => DashboardDepth && DimWhenInactive && !IsLocked, () => new Control?[] { _btnHelp, _superCorner });

            _depth = new DashboardCardDepth(this, this.FindControl<Panel>("PressFace")!, this.FindControl<Border>("DepthBevel")!,
                () => DashboardDepth, () => DimWhenInactive && IsActive && !IsLocked,
                e => !IsLocked && !IsInHelp(e.Source));

            // Hover lift (WPF: MotionFx.HoverLift) as a transition on the root scale (the art pop is
            // Controls/HoverPop, driven from ApplyHover as WPF does); the 6px margin on RootBorder is the headroom the lift paints into.
            _hoverTransitions = new Transitions
            {
                new DoubleTransition { Property = ScaleTransform.ScaleXProperty, Duration = TimeSpan.FromMilliseconds(HoverMs), Easing = new QuadraticEaseOut() },
                new DoubleTransition { Property = ScaleTransform.ScaleYProperty, Duration = TimeSpan.FromMilliseconds(HoverMs), Easing = new QuadraticEaseOut() },
            };
            _rimTransitions = _rimLight.Transitions;
            RefreshHover();
            _rootBorder.RenderTransform = _rootScale;
            _activeGlow.RenderTransform = _rootScale;   // the glow lifts with the tile, as WPF's Effect did

            _contentRoot.SizeChanged += (_, _) => UpdateRoundedClip();
            PointerEntered += (_, _) => ApplyHover(true);
            PointerExited += (_, _) => ApplyHover(false);
            PointerReleased += OnPointerReleased;
            Unloaded += (_, _) =>
            {
                Env.MotionGateChanged -= RefreshFx;
                LocalizationManager.Instance.LanguageChanged -= OnLanguageChanged;
                Services.UI.NeonIcons.Changed -= OnNeonIconsChanged;
                HookWindow(null);
                _visibilityWatch?.Dispose();
                _visibilityWatch = null;
                ApplyActiveBreath(false);
                HelpPopover.Clear(_btnHelp);
            };
            Loaded += (_, _) =>
            {
                RefreshSign();
                Services.UI.NeonIcons.Changed -= OnNeonIconsChanged;
                Services.UI.NeonIcons.Changed += OnNeonIconsChanged;
                _depthSocket.IsVisible = DashboardDepth;
                HookWindow(TopLevel.GetTopLevel(this) as Window);
                Env.MotionGateChanged -= RefreshFx;
                Env.MotionGateChanged += RefreshFx;
                LocalizationManager.Instance.LanguageChanged -= OnLanguageChanged;
                LocalizationManager.Instance.LanguageChanged += OnLanguageChanged;
                // Improvement over WPF: the breath parks while a hidden tab holds the tile.
                _visibilityWatch = global::ConditioningControlPanel.Avalonia.Controls.EffectiveVisibility.Watch(this, RefreshFx);
                RefreshFx(); // re-arm after a detach/re-attach (tab switch)
                ApplyLockState();
                RefreshHelpTooltip();
            };

            ApplyLockState();
            RefreshHelpTooltip();
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (_rootBorder is null) return; // fired before the XAML loaded
            if (change.Property == TitleProperty) _txtTitle.Text = Title ?? "";
            else if (change.Property == IconProperty || change.Property == GlyphProperty) ApplyArt();
            else if (change.Property == LockLevelProperty || change.Property == IsLockedProperty) ApplyLockState();
            else if (change.Property == IsActiveProperty || change.Property == DimWhenInactiveProperty) ApplyActiveState();
            else if (change.Property == HelpSectionIdProperty) RefreshHelpTooltip();
            else if (change.Property == TierBadgeProperty) ApplyTierBadge();
            else if (change.Property == ShowV2BadgeProperty) _v2BadgeHost.IsVisible = ShowV2Badge;
            else if (change.Property == TeaseTierProperty) { ApplyTeaseState(); RefreshSign(); ApplyMute(0); }
        }

        private void ApplyArt()
        {
            var src = Icon;
            _txtGlyph.Text = Glyph ?? "";
            _imgIconHost.Background = src is null
                ? null
                : new ImageBrush(src) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Center };
            // ponytail: Avalonia 12.1 retains a BitmapCache across hidden-tab artwork changes. Replace
            // the cache with the picture so a mod switch cannot resurrect the previous plate.
            _imgIconHost.CacheMode = new BitmapCache { RenderAtScale = ArtCacheScale };
            var grey = Helpers.CardArtDesaturate.Of(src);
            _imgIconMute.Background = grey is null ? null
                : new ImageBrush(grey) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Center };
            _imgIconHost.IsVisible = src is not null;
            _glyphHost.IsVisible = src is null && !string.IsNullOrEmpty(Glyph);
            RefreshSign();
        }

        private void OnNeonIconsChanged() => Dispatcher.UIThread.Post(() => { if (IsLoaded) RefreshSign(); });

        private void RefreshSign()
        {
            NeonTile.Apply(ref _neon, _imgIconHost, DashboardDepth && TeaseTier == 0 && Icon != null ? Name : null);
            if (IsLoaded)
            {
                ApplyRestOpacity();
                ApplyMute(0);
            }
        }

        private void ApplyTierBadge()
        {
            var text = TierBadge;
            if (string.IsNullOrWhiteSpace(text)) { _tierBadgeHost.IsVisible = false; return; }
            _txtTierBadge.Text = text;
            _tierBadgeHost.IsVisible = true;
            // A teased card's badge is worn in the livery metal, not in pink; the two properties
            // are written in whichever order the caller happens to use.
            if (TeaseTier > 0) ApplyTeaseState();
        }

        /// <summary>
        /// Puts on (or takes off) the tease costume. Reversible: TeaseTier = 0 rebinds the border
        /// and badge brushes to the theme resources instead of freezing them.
        /// </summary>
        private void ApplyTeaseState()
        {
            if (TeaseTier <= 0)
            {
                TierFxBorder.SetTier(_rootBorder, 0);
                _teaseHost.IsVisible = false;
                _imgIconHost.Effect = null;
                _glyphHost.Effect = null;
                _rootBorder[!Border.BorderBrushProperty] = this.GetResourceObservable("GlassBorderBrush").ToBinding();
                _rootBorder.BorderThickness = new Thickness(1);
                _tierBadgeHost[!Border.BorderBrushProperty] = this.GetResourceObservable("PinkBrush").ToBinding();
                _txtTierBadge[!TextBlock.ForegroundProperty] = this.GetResourceObservable("PinkBrush").ToBinding();
                return;
            }

            // Bound to the resource, not copied: a local value would be overwritten by the XAML
            // DynamicResource re-emitting on every attach, and misses before the card is attached.
            var liveryKey = TeaseTier >= 2 ? "Tier2DiamondBorderBrush" : "Tier1GoldBorderBrush";
            var livery = this.GetResourceObservable(liveryKey).ToBinding();

            // ONE BlurEffect shared by both art hosts: only one is ever visible (icon XOR glyph).
            var blur = new BlurEffect { Radius = TeaseBlurRadius };
            _imgIconHost.Effect = blur;
            _glyphHost.Effect = blur;

            _txtTeaseGlyph[!TextBlock.ForegroundProperty] = livery;
            _teaseHost.IsVisible = true;

            _rootBorder[!Border.BorderBrushProperty] = livery;
            _rootBorder.BorderThickness = new Thickness(TeaseBorderThickness);
            TierFxBorder.SetRimThickness(_rootBorder, TeaseBorderThickness);
            TierFxBorder.SetTier(_rootBorder, TeaseTier);
            _tierBadgeHost[!Border.BorderBrushProperty] = livery;
            _txtTierBadge[!TextBlock.ForegroundProperty] = livery;
        }

        private void RefreshHelpTooltip()
        {
            var id = HelpSectionId;
            if (string.IsNullOrWhiteSpace(id) || !HelpContentService.HasContent(id))
            {
                HelpPopover.Clear(_btnHelp);
                _btnHelp.IsVisible = false;
                ToolTip.SetTip(_btnHelp, null);
                return;
            }

            HelpPopover.Attach(_btnHelp, HelpContentService.GetContent(id));
            ToolTip.SetTip(_btnHelp, null);
            _btnHelp.IsVisible = true;
        }

        private void OnLanguageChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() => { if (IsLoaded) ApplyLockState(); });

        private void ApplyLockState()
        {
            if (IsLocked)
            {
                _lockedOverlay.IsVisible = true;
                _txtLockLabel.Text = LockLevel > 0 ? Loc.GetF("label_lvl_0", LockLevel) : Loc.Get("dialog_locked");
            }
            else
            {
                _lockedOverlay.IsVisible = false;
            }
            ApplyActiveState();
            RefreshHover();
        }

        private void ApplyActiveState()
        {
            // A locked feature can't really be "on" even if the underlying setting is true.
            var showActive = (IsActive || TutorialPreview) && !IsLocked;
            _activeBorder.IsVisible = showActive;
            ApplyRestOpacity();
            ApplyMute(Services.CardMuteRule.TransitionMs(Env.AllowTransitions, IsLoaded));
            ApplyActiveBreath(showActive);
        }

        private bool PaintActive => IsActive || TutorialPreview;

        /// <summary>WPF ApplyRestOpacity (:557): the ONE writer for ContentRoot.Opacity - lock, then
        /// inactive dim (held under the pointer on the dashboard), else full.</summary>
        private void ApplyRestOpacity()
        {
            _depth.Refresh();
            _neon?.Light(PaintActive && !IsLocked);
            _neon?.Hover(_hovered && !IsLocked && AmbientAllowed);
            _contentRoot.Opacity =
                IsLocked ? 0.35
                : DimWhenInactive && !PaintActive && (DashboardDepth || !_hovered) ? (_neon == null ? 0.62 : 0.79)
                : 1.0;
        }

        /// <summary>WPF ApplyMute (:579): the ONE writer for the grey layer and the title's muted weight.</summary>
        private void ApplyMute(int ms)
        {
            bool mute = Services.CardMuteRule.ShouldMute(DimWhenInactive, PaintActive, IsLocked, _hovered && !DashboardDepth, TeaseTier > 0);
            _txtTitle.Opacity = mute && _neon == null ? 0.72 : 1.0;
            // Keep a running fade when retargeting (WPF ApplyMute :579 starts from the displayed
            // opacity); replacing Transitions cancels it and the grey layer jumps.
            var duration = TimeSpan.FromMilliseconds(ms);
            if (ms <= 0) _imgIconMute.Transitions = null;
            else if (_imgIconMute.Transitions is not [DoubleTransition fade] || fade.Duration != duration || fade.Property != OpacityProperty)
                _imgIconMute.Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = duration, Easing = new QuadraticEaseOut() } };
            _imgIconMute.Opacity = mute ? 1.0 : 0.0;
        }

        /// <summary>WPF FeatureCard.RefreshFx (:613): re-reads the motion/tier/focus gates. Called by
        /// the shell's ApplyDashboardFxLoops on a motion/performance change and window activation.</summary>
        internal void RefreshFx()
        {
            if (!IsEffectivelyVisible) _depth.Park();
            ApplyActiveState();
            RefreshHover();
            TierFxBorder.Resume(_rootBorder);
        }

        // WPF FeatureCard.HookWindow: a card also owns its host lifecycle when used outside Home.
        private void HookWindow(Window? window)
        {
            if (ReferenceEquals(_hostWindow, window)) return;
            if (_hostWindow != null)
            {
                _hostWindow.Activated -= OnWindowStateish;
                _hostWindow.Deactivated -= OnWindowStateish;
                _hostWindow.PropertyChanged -= OnWindowPropertyChanged;
            }
            _hostWindow = window;
            if (window == null) return;
            window.Activated += OnWindowStateish;
            window.Deactivated += OnWindowStateish;
            window.PropertyChanged += OnWindowPropertyChanged;
        }

        private void OnWindowStateish(object? sender, EventArgs e) => RefreshFx();

        private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            // Avalonia raises Activated BEFORE setting IsActive, so the property notification
            // must also re-arm a card after focus returns (Deactivated sets it first).
            if (e.Property == Window.WindowStateProperty || e.Property == WindowBase.IsActiveProperty) RefreshFx();
        }

        /// <summary>WPF SetTutorialPreview (:535): the welcome guide lights the card it points at. Appearance
        /// only; the setting is untouched, and clearing it puts the card back to its truth.</summary>
        internal void SetTutorialPreview(bool active)
        {
            if (TutorialPreview == active) return;
            TutorialPreview = active;
            ApplyActiveState();
        }
        internal bool TutorialPreview { get; private set; }

        /// <summary>True while the breath clock runs (test seam).</summary>
        internal bool IsBreathing => _breath != null;

        /// <summary>WPF AmbientAllowed (:622): visibility + window focus + motion + tier.</summary>
        private bool AmbientAllowed =>
            IsEffectivelyVisible
            && (TopLevel.GetTopLevel(this) is not Window w || (w.IsActive && w.WindowState != WindowState.Minimized))
            && Env.AllowAmbientLoops;

        /// <summary>The glow and the ring share one 3.5s clock so the tile pulses as one object.
        /// WPF ApplyActiveBreath (:643): when ambient motion is not allowed both park at PEAK.</summary>
        private void ApplyActiveBreath(bool active)
        {
            _breath?.Stop();
            _breath = null;
            if (!active)
            {
                _activeGlow.Opacity = 0;
                _activeBorder.Opacity = 1;
                return;
            }
            var tier = Env.CurrentTier;
            bool glow = Env.AllowGlow(tier) && Env.Level != Models.MotionLevel.Off;
            if (glow) SetGlowBlur(Math.Min(CardGlow.BlurRadius, Env.MaxGlowBlurRadius(tier)));
            if (!AmbientAllowed)
            {
                _activeGlow.Opacity = glow ? ActiveGlowMaxOpacity : 0;
                _activeBorder.Opacity = ActiveRingMaxOpacity;
                return;
            }
            // WPF Breathe (FeatureCard.xaml.cs:679-688): 3.5 s, AutoReverse, SineEase InOut, 30 fps;
            // on the shared 30 fps beat instead of an infinite Animation (P82).
            _breath = new BeatLoop(this, t =>
            {
                double k = BeatLoop.Breath(t, ActiveBreathSeconds);
                _neon?.IlluminateAt(t);
                _activeGlow.Opacity = glow ? ActiveGlowMinOpacity + (ActiveGlowMaxOpacity - ActiveGlowMinOpacity) * k : 0;
                _activeBorder.Opacity = ActiveRingMinOpacity + (ActiveRingMaxOpacity - ActiveRingMinOpacity) * k;
            });
            _breath.Start();
        }

        private void SetGlowBlur(double blur)
        {
            if (blur == _glowBlur) return;
            _glowBlur = blur;
            CardGlow.Bind(_activeGlow, blur);
        }

        /// <summary>Rounded clip matching RootBorder's inner arc: a Border never clips its
        /// CHILDREN to its CornerRadius, so the full-bleed art would poke square corners past the frame.</summary>
        private void UpdateRoundedClip()
        {
            var b = _contentRoot.Bounds;
            _contentRoot.Clip = b.Width <= 0 || b.Height <= 0
                ? null
                : new RectangleGeometry(new Rect(0, 0, b.Width, b.Height)) { RadiusX = ContentClipRadius, RadiusY = ContentClipRadius };
        }

        private void ApplyHover(bool on)
        {
            if (_hovered == on) return;
            _hovered = on;
            RefreshHover();
            ApplyRestOpacity();
            ApplyMute(Services.CardMuteRule.TransitionMs(Env.AllowTransitions, IsLoaded));
            // A locked tile is not an affordance; lighting it up promises a click that does nothing.
            if (IsLocked) on = false;
            if (on && !DashboardDepth) HoverPop.Enter(_imgIconHost); else HoverPop.Leave(_imgIconHost);
        }

        private void RefreshHover()
        {
            // WPF MotionFx.HoverLift and rim-light: short transitions survive Reduced/Performance,
            // while Off cancels them before snapping to the requested endpoint.
            _rootScale.Transitions = Env.AllowTransitions ? _hoverTransitions : null;
            _rimLight.Transitions = Env.AllowTransitions ? _rimTransitions : null;
            bool on = _hovered && !IsLocked;
            _rootScale.ScaleX = _rootScale.ScaleY = on && !DashboardDepth ? HoverLiftScale : 1;
            _rimLight.Opacity = on ? RimLightOpacity : 0;
        }

        private bool _dashboardDepth;
        public bool DashboardDepth
        {
            get => _dashboardDepth;
            set
            {
                _dashboardDepth = value;
                if (_depthSocket is null) return;
                RefreshSign();
                _depthSocket.IsVisible = value;
                ApplyRestOpacity();
                ApplyMute(0);
                RefreshHover();
                // #4144: a card turning into a Home tile under the pointer drops its art pop too.
                if (value) HoverPop.Leave(_imgIconHost);
            }
        }
        public static readonly StyledProperty<bool> DimWhenInactiveProperty =
            AvaloniaProperty.Register<FeatureCard, bool>(nameof(DimWhenInactive));
        public bool DimWhenInactive { get => GetValue(DimWhenInactiveProperty); set => SetValue(DimWhenInactiveProperty, value); }
        public static readonly StyledProperty<bool> ShowV2BadgeProperty =
            AvaloniaProperty.Register<FeatureCard, bool>(nameof(ShowV2Badge));
        /// <summary>WPF ShowV2Badge (FeatureCard.xaml.cs:264): the champagne "v2" pill while the
        /// feature owns a Back Room v2 style. Opt-in and reversible; callers own the ownership read.</summary>
        public bool ShowV2Badge { get => GetValue(ShowV2BadgeProperty); set => SetValue(ShowV2BadgeProperty, value); }

        private bool IsInHelp(object? source) =>
            source is Visual src && (src == _btnHelp || _btnHelp.IsVisualAncestorOf(src));

        private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            // Swallow clicks that originate inside the help button so the user can hover/click
            // the "?" without also opening the feature popup.
            if (e.Source is Visual src && (src == _btnHelp || _btnHelp.IsVisualAncestorOf(src))) return;

            if (e.InitialPressMouseButton is not (MouseButton.Left or MouseButton.Right)) return;
            bool right = e.InitialPressMouseButton == MouseButton.Right;
            bool toggle = Services.UI.DashboardClickRules.IsToggle(right, DashboardDepth, DimWhenInactive, CoreSettings.Current.DashboardInvertClicks);
            if (PressedSuperCorner(e, toggle)) return;   // the V2 corner (FeatureCard.Super.cs)
            if (!toggle)
            {
                if (right) e.Handled = true;
                RaiseEvent(new RoutedEventArgs(ClickEvent, this));
            }
            else
            {
                // A locked feature cannot be enabled by either physical button.
                if (IsLocked) return;
                e.Handled = true;
                RaiseEvent(new RoutedEventArgs(ToggleRequestedEvent, this));
            }
        }
    }
}
