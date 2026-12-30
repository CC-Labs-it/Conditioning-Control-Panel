using System;
using System.Collections.Generic;
using System.ComponentModel;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Metadata;
using Avalonia.Styling;
using Avalonia.Threading;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Super;

namespace ConditioningControlPanel.Avalonia.Controls.Super;

/// <summary>
/// The gold V2 box at the foot of a feature page, ported from WPF Controls/SuperBox.cs. The BASIC
/// sign (free accounts), the star (the only control since WPF folded the three-way pick away at
/// :226), the effect's name with its v2 tag and help, one plain line, the weekly try corner, the labelled
/// "Use new version (V2)" switch row (WPF :228-239), then <see cref="Body"/>. LIT when <see cref="SuperAccess.IsUnlocked"/>, DIM otherwise (WPF Paint :319).
/// The sign's rare sheen (WPF :119-122, :388-435) is here too, as an ambient loop. The three-way SuperModePicker is not carried: WPF keeps it in the tree
/// collapsed (owner take two, 2026-11-15, WPF SuperBox.cs:86,249-251), so no WPF player sees it.
/// </summary>
public sealed class SuperBox : Border
{
    private static readonly Color Gold = Color.FromRgb(0xFF, 0xCF, 0x6B);
    private static readonly Color Mint = Color.FromRgb(0x5F, 0xFF, 0xD0);
    private const double RingR = 9;
    private const double DimOpacity = 0.5;

    public static readonly StyledProperty<SuperEffect> KindProperty =
        AvaloniaProperty.Register<SuperBox, SuperEffect>(nameof(Kind), SuperEffect.FlickerDeck);

    public SuperEffect Kind { get => GetValue(KindProperty); set => SetValue(KindProperty, value); }

    public static readonly StyledProperty<object?> BodyProperty =
        AvaloniaProperty.Register<SuperBox, object?>(nameof(Body));

    /// <summary>The effect's own rows under the switch. Never dimmed by the box.</summary>
    [Content]
    public object? Body { get => GetValue(BodyProperty); set => SetValue(BodyProperty, value); }

    private readonly Border _v2Tag;
    private readonly Border _signHost = new() { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _title = new() { FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(Gold), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _twist = new() { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Opacity = 0.7, Foreground = Brushes.White, Margin = new Thickness(0, 1, 0, 0) };
    private readonly Border _stripe = new()
    {
        Width = 3, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 10),
        CornerRadius = new CornerRadius(0, 2, 2, 0), IsHitTestVisible = false, Background = new SolidColorBrush(Gold),
    };
    private readonly TextBlock _baseOff = new() { FontSize = 11, FontStyle = FontStyle.Italic, Opacity = 0.6, Foreground = Brushes.White, Margin = new Thickness(0, 3, 0, 0) };
    private readonly TextBlock _unifiedOff = new() { FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#FFA500")), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0), IsVisible = false };
    private AppSettings? _hookedSettings;
    private SettingsService? _hookedService;
    private TopLevel? _hookedTopLevel;
    private bool _eventsHooked;
    private bool _closed;
    private readonly Grid _head = new() { Margin = new Thickness(0, 2, 0, 0), MinHeight = 22 };
    private readonly Button _help = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(7, 0, 0, 0) };
    private SuperEffect? _helpFor;
    private readonly Button _star;
    private readonly IconGlyph _starGlyph = new() { Kind = IconKind.Star, Variant = IconVariant.Filled, Size = 24 };
    private static readonly IBrush StarOn = new ImmutableSolidColorBrush(Gold);
    private static readonly IBrush StarOff = new ImmutableSolidColorBrush(Color.FromArgb(0x59, 0xFF, 0xFF, 0xFF));
    // WPF :101-107: the plain, labelled on/off for the V2 (ccp-bugs #1635: testers read the star as
    // "expand"). Same state as the star and the dashboard corner.
    private readonly CheckBox _v2Toggle = new() { VerticalAlignment = VerticalAlignment.Center, Cursor = new Cursor(StandardCursorType.Hand) };
    private readonly TextBlock _v2ToggleLabel = new() { FontSize = 13, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _v2ToggleLine = new() { FontSize = 11.5, Opacity = 0.7, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) };
    private readonly Grid _v2Row = new() { MinHeight = 36, Margin = new Thickness(0, 2, 0, 2), ColumnDefinitions = new ColumnDefinitions("*,Auto") };
    private bool _syncingToggle;
    private readonly StackPanel _corner = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
    private readonly ContentPresenter _body = new();
    private readonly Arc _ringArc = new()
    {
        Width = 2 * RingR, Height = 2 * RingR, StartAngle = -90, Stroke = new SolidColorBrush(Mint), StrokeThickness = 2,
        StrokeLineCap = PenLineCap.Round, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock _ringText = new() { FontSize = 8.5, FontWeight = FontWeight.Bold, Foreground = new SolidColorBrush(Mint), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _ring = new() { Width = 24, Height = 24, VerticalAlignment = VerticalAlignment.Center };
    // WPF :566 repaints the ring every 120 ms; here on the shared beat, which parks while the box is hidden.
    private global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop? _ringBeat;
    private bool _painted;
    // The supporter sign's rare sheen (WPF :119-122): a warm band masked by the sign itself.
    private readonly TierBadge _sign = new() { Tier = 1, MaxWidthOverride = 64, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly LinearGradientBrush _sheenBand;
    private readonly Rectangle _sheen = new() { IsHitTestVisible = false, Opacity = 0, IsVisible = false };
    private DispatcherTimer? _sheenTimer;
    private global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop? _sheenBeat;

    public SuperBox()
    {
        // The page's own option card chrome (SettingCardStyle), in gold (WPF :118).
        CornerRadius = new CornerRadius(12);
        Margin = new Thickness(0, 4, 0, 10);
        BorderThickness = new Thickness(2);

        _v2Tag = new Border
        {
            Padding = new Thickness(6, 1, 7, 2), CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(Color.FromArgb(0xD9, 0x1A, 0x1A, 0x2E)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0xE0, 0x8A)), BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0), IsHitTestVisible = false,
            Child = new TextBlock { Text = Loc.Get("badge_v2"), FontSize = 9, FontWeight = FontWeight.Bold, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xE0, 0x8A)) },
        };
        var cream = Color.FromRgb(0xFF, 0xF6, 0xE0);
        _sheenBand = new LinearGradientBrush
        {
            // WPF moves the band with a RelativeTransform; here the relative end points carry the same shift.
            StartPoint = new RelativePoint(-1, 0.2, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 0.8, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0, cream.R, cream.G, cream.B), 0.38),
                new GradientStop(cream, 0.5),
                new GradientStop(Color.FromArgb(0, cream.R, cream.G, cream.B), 0.62),
            },
        };
        _sheen.Fill = _sheenBand;
        _sheen.OpacityMask = new VisualBrush(_sign) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top };
        _signHost.Child = new Grid { HorizontalAlignment = HorizontalAlignment.Right, Children = { _sign, _sheen } };
        _head.Children.Add(_signHost);

        _star = new Button
        {
            Cursor = new Cursor(StandardCursorType.Hand), Template = ChipTemplate(),
            Background = Brushes.Transparent, BorderBrush = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(-6, 0, 4, 0), Content = _starGlyph,
        };
        _star.Click += (_, _) => OnStarPressed();
        ToolTip.SetShowOnDisabled(_star, true);

        _ring.Children.Add(new Ellipse { Width = 2 * RingR + 2, Height = 2 * RingR + 2, Stroke = new SolidColorBrush(Color.FromRgb(0x33, 0x26, 0x4F)), StrokeThickness = 2, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        _ring.Children.Add(_ringArc);
        _ring.Children.Add(_ringText);

        if (Application.Current?.TryFindResource("HelpButtonStyle", out var theme) == true && theme is ControlTheme ct) _help.Theme = ct;
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Children = { _title, _v2Tag, _help } };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 0, 2), Children = { titleRow, _twist } };

        var row = new Grid { MinHeight = 36, ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        Grid.SetColumn(text, 1);
        Grid.SetColumn(_corner, 2);
        row.Children.Add(_star);
        row.Children.Add(text);
        row.Children.Add(_corner);

        // The labelled switch row, laid out like the page's own option rows: words left, toggle right (WPF :228-239).
        if (Application.Current?.TryFindResource("ToggleStyle", out var toggleTheme) == true && toggleTheme is ControlTheme tt) _v2Toggle.Theme = tt;
        _v2Toggle.Click += (_, _) => OnToggleClicked();
        // A master enable is dosage, and the star is the same switch (ccp-bugs #2025).
        ConditioningControlPanel.Avalonia.Views.Features.SessionLock.SetOwned(_v2Toggle, true);
        ConditioningControlPanel.Avalonia.Views.Features.SessionLock.SetOwned(_star, true);
        var toggleText = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), Children = { _v2ToggleLabel, _v2ToggleLine } };
        Grid.SetColumn(_v2Toggle, 1);
        _v2Row.Classes.Add("optionline");   // Theme/RoomyRows.axaml puts the switch beside its words on a roomy page
        _v2Row.Children.Add(toggleText);
        _v2Row.Children.Add(_v2Toggle);

        var root = new StackPanel { Margin = new Thickness(16, 4, 16, 6), Children = { _head, row, _v2Row, _baseOff, _unifiedOff, _body } };
        Child = new Grid { Children = { _stripe, root } };

        Loaded += (_, _) =>
        {
            _closed = false;
            UnhookAll();
            SuperAccess.HookTierEvents();
            SuperAccess.HookBaseEvents();
            SuperAccess.Changed += OnAccessChanged;
            SuperPreview.StateChanged += OnPreviewChanged;
            AmbientFxCanvas.Env.MotionGateChanged += OnMotionGate;
            _eventsHooked = true;
            var top = TopLevel.GetTopLevel(this);
            if (top != null && top.PlatformImpl != null)
            {
                _hookedTopLevel = top;
                _hookedTopLevel.Closed += OnTopLevelClosed;
            }
            _hookedService = CoreSettings.Service;
            if (_hookedService != null) _hookedService.CurrentReplaced += RehookSettings;
            RehookSettings();
            ArmSheen();
        };
        Unloaded += (_, _) => UnhookAll();

        OnBodyChanged(null);
        Paint(lit: false);
    }

    /// <summary>Effects with a running lane on this head; each host lane adds its own. For any other effect the
    /// star and the weekly try stay off, so no free try is spent on nothing. Creep: the Steam fog on the
    /// tint windows (Views/Overlays/SteamOverlay); Afterglow: the line (Views/Overlays/AfterglowLineOverlay); FlickerDeck:
    /// the cards on the flash windows (Views/Overlays/FlashOverlay.Deck); InnerBloom (Froth): the ambient bubbles (Views/Overlays/BubbleOverlay);
    /// Vortex: the Whirlpool on the spiral windows (Views/Overlays/WhirlpoolOverlay); Scrawl: the stamps under the bouncing words
    /// (Views/Overlays/BouncingTextOverlay.Scrawl); LightsDown: the dim in and around the mandatory video windows
    /// (Views/Overlays/LightsDownOverlay); Undertow: the lens in the Brain Drain blur (Views/Overlays/BrainDrainOverlay +
    /// UndertowOverlay), only where that blur carries desktop frames (Windows, and Linux with a frame source from
    /// Views/Overlays/DesktopFrames). A Linux desktop with no frame source falls back to KWin's own blur with nothing to
    /// cut a lens in, so Undertow keeps the "coming soon" star there.</summary>
    internal static readonly HashSet<SuperEffect> HostedOnThisHead = Hosted();

    private static HashSet<SuperEffect> Hosted()
    {
        var set = new HashSet<SuperEffect> { SuperEffect.Creep, SuperEffect.Afterglow, SuperEffect.FlickerDeck, SuperEffect.InnerBloom, SuperEffect.Vortex, SuperEffect.Scrawl, SuperEffect.LightsDown };
        if (global::ConditioningControlPanel.Avalonia.Views.Overlays.UndertowOverlay.HostedHere) set.Add(SuperEffect.Undertow);
        return set;
    }

    /// <summary>True when the star draws on: hosted, unlocked and switched on.</summary>
    public bool StarLit { get; private set; }

    /// <summary>True when the box draws lit (tier or a running try), false when dim.</summary>
    public bool IsLit { get; private set; }

    internal Button Star => _star;

    /// <summary>The star as drawn now: Filled when on, Regular (the outline) when off (tests).</summary>
    internal IconVariant StarVariant => _starGlyph.Variant;
    internal Panel Corner => _corner;
    internal string? RingText => _corner.Children.Contains(_ring) ? _ringText.Text : null;

    /// <summary>WPF :268: a locked tier shakes the sign and gets the tier refusal (SuperDoor), others flip.</summary>
    internal void OnStarPressed()
    {
        if (!HostedOnThisHead.Contains(Kind)) return;
        if (!SuperDoor.Press(Kind)) Shake(_signHost);
        Refresh();
    }

    /// <summary>WPF :308: the labelled toggle was clicked, same rule as the star. A free account gets the
    /// refusal and the toggle springs back.</summary>
    /// <summary>True when a running session refuses the weekly try, as it holds the switch beside it (tests swap it).</summary>
    internal static Func<SuperBox, bool> SessionRefuses = box =>
        TopLevel.GetTopLevel(box) is ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow shell && shell.RefuseIfSessionFeatureLocked("super:" + box.Kind);

    internal void OnToggleClicked()
    {
        if (_syncingToggle) return;
        OnStarPressed();
        SyncToggle();
    }

    private void SyncToggle()
    {
        _syncingToggle = true;
        try { _v2Toggle.IsChecked = StarLit; }
        finally { _syncingToggle = false; }
    }

    /// <summary>The labelled "Use new version (V2)" toggle (tests and hosts).</summary>
    public CheckBox V2Toggle => _v2Toggle;

    /// <summary>The line under the toggle's label: what the switch does now (tests).</summary>
    internal string? V2ToggleLine => _v2ToggleLine.Text;

    /// <summary>The toggle label's opacity: dimmed for an account the V2 is locked to (tests).</summary>
    internal double V2ToggleLabelOpacity => _v2ToggleLabel.Opacity;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == KindProperty) Refresh();
        else if (change.Property == BodyProperty) OnBodyChanged(change.NewValue);
    }

    private void OnBodyChanged(object? body)
    {
        _body.Content = body;
        _body.IsVisible = body != null;
        // Hand the body to the logical tree now, not at the first measure: page sweeps that walk logical
        // descendants (the session lock's SessionLock.Owned dials, the v2 motion picker) reach it unmeasured.
        _body.UpdateChild();
    }

    /// <summary>True while the unified-overlay warning is visible (tests).</summary>
    internal bool UnifiedWarningVisible => _unifiedOff.IsVisible;

    /// <summary>Text of the unified-overlay warning (tests).</summary>
    internal string? UnifiedWarningText => _unifiedOff.Text;

    internal static bool RequiresUnifiedHost(SuperEffect effect) => effect is
        SuperEffect.Creep or
        SuperEffect.Afterglow or
        SuperEffect.FlickerDeck or
        SuperEffect.InnerBloom or
        SuperEffect.Vortex or
        SuperEffect.Undertow;

    private void OnTopLevelClosed(object? sender, EventArgs e)
    {
        _closed = true;
        UnhookAll();
    }

    private void UnhookAll()
    {
        if (_hookedTopLevel != null) _hookedTopLevel.Closed -= OnTopLevelClosed;
        _hookedTopLevel = null;
        if (_eventsHooked)
        {
            SuperAccess.Changed -= OnAccessChanged;
            SuperPreview.StateChanged -= OnPreviewChanged;
            AmbientFxCanvas.Env.MotionGateChanged -= OnMotionGate;
            _eventsHooked = false;
        }
        if (_hookedService != null) _hookedService.CurrentReplaced -= RehookSettings;
        _hookedService = null;
        UnhookSettings();
        StopRing();
        StopSheen();
    }

    private void RehookSettings()
    {
        UnhookSettings();
        _hookedSettings = CoreSettings.Current;
        _hookedSettings.PropertyChanged += OnSettingsPropertyChanged;
        Refresh();
    }

    private void UnhookSettings()
    {
        if (_hookedSettings != null) _hookedSettings.PropertyChanged -= OnSettingsPropertyChanged;
        _hookedSettings = null;
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppSettings.UnifiedOverlayHost))
            Ui(() => { if (!_closed && ReferenceEquals(sender, _hookedSettings)) Refresh(); });
    }

    private void OnAccessChanged(SuperEffect e) { if (e == Kind) Ui(() => { if (!_closed) Refresh(); }); }
    private void OnPreviewChanged() => Ui(() => { if (!_closed) Refresh(); });

    private static void Ui(Action a)
    {
        if (Dispatcher.UIThread.CheckAccess()) a();
        else Dispatcher.UIThread.Post(a);
    }

    /// <summary>True while a sheen sweep shows (tests).</summary>
    internal bool SheenShowing => _sheen.IsVisible;

    /// <summary>The sheen's opacity right now (tests).</summary>
    internal double SheenOpacity => _sheen.Opacity;

    /// <summary>WPF ArmSheen: the next sheen across the supporter sign, 8-13 s out, phased per box.</summary>
    private void ArmSheen()
    {
        if (_sheenTimer == null)
        {
            _sheenTimer = new DispatcherTimer(DispatcherPriority.Background);
            _sheenTimer.Tick += (_, _) => { ArmSheen(); TryPlaySheen(); };
        }
        _sheenTimer.Stop();
        _sheenTimer.Interval = TimeSpan.FromSeconds(SuperChromeJuice.SheenDelay(Random.Shared.NextDouble()));
        _sheenTimer.Start();
    }

    /// <summary>The sheen is ambient (WPF OnSheenTick): only while ambient loops run, so it stands down while
    /// the show or a Lockdown runs and is still under Reduced or Off motion. True when a sweep started.</summary>
    internal bool TryPlaySheen()
    {
        if (!IsEffectivelyVisible || !_sign.IsEffectivelyVisible || _sign.Bounds.Width <= 0 || _sign.Bounds.Height <= 0) return false;
        if (!SuperChromeJuice.SheenAllowed(AmbientFxCanvas.Env.AllowAmbientLoops, AmbientFxCanvas.Env.Level)) return false;
        _sheen.IsVisible = true;   // shown only for the sweep, so the sign-masked brush never renders the rest of the time
        StepSheen(0);
        // A finite 900 ms act: it finishes while the window is unfocused, and a hide or minimise ends it.
        _sheenBeat ??= new global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop(_sheen, StepSheen, pauseWhenInactive: false) { OnParked = StopSweep };
        _sheenBeat.Stop();
        _sheenBeat.Start();
        return true;
    }

    /// <summary>One frame of the 900 ms sweep (WPF PlaySheen): the band eases across with a sine in-out, and its
    /// opacity rises to the peak by 30 %, holds to 70 % and falls back to nothing.</summary>
    internal void StepSheen(double seconds)
    {
        double t = Math.Clamp(seconds / TimeSpan.FromMilliseconds(SuperChromeJuice.SheenMs).TotalSeconds, 0, 1);
        if (t >= 1) { StopSweep(); return; }
        double from = SuperChromeJuice.SheenOffset(0) - 0.5, to = SuperChromeJuice.SheenOffset(1) - 0.5;
        double shift = from + (to - from) * (1 - Math.Cos(Math.PI * t)) / 2;
        _sheenBand.StartPoint = new RelativePoint(shift, 0.2, RelativeUnit.Relative);
        _sheenBand.EndPoint = new RelativePoint(1 + shift, 0.8, RelativeUnit.Relative);
        double peak = SuperChromeJuice.SheenPeak;
        _sheen.Opacity = t < 0.3 ? peak * t / 0.3 : t <= 0.7 ? peak : peak * (1 - t) / 0.3;
    }

    private void StopSweep()
    {
        _sheenBeat?.Stop();
        _sheen.Opacity = 0;
        _sheen.IsVisible = false;
    }

    private void StopSheen()
    {
        _sheenTimer?.Stop();
        StopSweep();
    }

    /// <summary>The show started, a Lockdown began or motion went down: a sweep in flight ends now.</summary>
    private void OnMotionGate()
    {
        if (!SuperChromeJuice.SheenAllowed(AmbientFxCanvas.Env.AllowAmbientLoops, AmbientFxCanvas.Env.Level)) StopSweep();
    }

    /// <summary>LIT or DIM (WPF :319). A real change on a shown box eases (SuperChromeJuice.ChangeMs); the
    /// first paint and any offscreen paint land at once.</summary>
    private void Paint(bool lit)
    {
        int ms = IsLoaded && _painted && lit != IsLit ? SuperChromeJuice.ChangeMs(AmbientFxCanvas.Env.Level) : 0;
        _painted = true;
        IsLit = lit;
        Ease(this, ms, BorderBrushProperty, BackgroundProperty);
        BorderBrush = new SolidColorBrush(Color.FromArgb(lit ? (byte)0xB3 : (byte)0x4D, Gold.R, Gold.G, Gold.B));
        Background = new SolidColorBrush(Color.FromArgb(lit ? (byte)0x1C : (byte)0x0C, Gold.R, Gold.G, Gold.B));
        double o = lit ? 1.0 : DimOpacity;
        Fade(_title, o, ms);
        Fade(_twist, 0.7 * o, ms);
        Fade(_v2Tag, o, ms);
        Fade(_stripe, lit ? 0.9 : 0.35, ms);
        // The supporter sign is what a free player is asked for, so it stays readable.
        Fade(_signHost, lit ? 0.85 : 0.9, ms);
    }

    private static void Fade(Control c, double to, int ms)
    {
        Ease(c, ms, OpacityProperty);
        c.Opacity = to;
    }

    private static void Ease(Animatable target, int ms, params AvaloniaProperty[] props)
    {
        if (ms <= 0) { target.Transitions = null; return; }
        var all = new Transitions();
        var d = TimeSpan.FromMilliseconds(ms);
        foreach (var p in props)
            all.Add(p == OpacityProperty
                ? new DoubleTransition { Property = p, Duration = d, Easing = new CubicEaseOut() }
                : new BrushTransition { Property = p, Duration = d, Easing = new CubicEaseOut() });
        target.Transitions = all;
    }

    /// <summary>WPF SuperChrome.Shake: 400 ms, -4/+4/-3/+2 px with a 1.5 degree rock, halved when
    /// reduced, skipped when motion is off.</summary>
    private static void Shake(Control target)
    {
        var level = AmbientFxCanvas.Env.Level;
        if (level == MotionLevel.Off) return;
        double h = level == MotionLevel.Reduced ? 0.5 : 1.0;
        target.RenderTransformOrigin = RelativePoint.Center;
        if (target.RenderTransform is not TransformGroup)
            target.RenderTransform = new TransformGroup { Children = { new RotateTransform(), new TranslateTransform() } };
        var shake = new Animation { Duration = TimeSpan.FromMilliseconds(400) };
        foreach (var (t, x, a) in new[] { (0.2, -4.0, -1.5), (0.4, 4.0, 1.5), (0.6, -3.0, 0.0), (0.8, 2.0, 0.0), (1.0, 0.0, 0.0) })
            shake.Children.Add(new KeyFrame
            {
                Cue = new Cue(t),
                Setters = { new Setter(TranslateTransform.XProperty, x * h), new Setter(RotateTransform.AngleProperty, a * h) },
            });
        _ = shake.RunAsync(target);
    }

    /// <summary>Repaint every part from <see cref="SuperAccess"/> and <see cref="SuperPreview"/> (WPF :390-452).</summary>
    public void Refresh()
    {
        var effect = Kind;
        string name = Loc.Get("super_name_" + effect.ToString().ToLowerInvariant());
        _title.Text = name;
        if (_helpFor != effect)
        {
            _helpFor = effect;
            HelpPopover.Attach(_help, SuperDoor.Help(effect), new IconEntry(IconKind.Star, IconVariant.Filled, IconBrushes.Gold));
        }
        _twist.Text = SuperDoor.Twist(effect);

        bool paid = TierGate.HasPremium;
        bool trying = SuperPreview.Trying == effect;
        bool unlocked = SuperAccess.IsUnlocked(effect);
        bool thisWeek = !paid && SuperPreview.ThisWeek == effect;
        bool baseOn = SuperAccess.IsBaseOn(effect);
        bool hosted = HostedOnThisHead.Contains(effect);

        Paint(lit: unlocked);
        // IsShownOn (WPF :457): a V2 blocked by another setting (the Deck with Click off) reads off.
        StarLit = hosted && unlocked && SuperAccess.IsShownOn(effect);
        // Where the effect has no lane the switch stays off by itself: a lock lifting must not light it.
        foreach (var door in new Control[] { _star, _v2Toggle })
            if (!ConditioningControlPanel.Avalonia.Views.Features.SessionLock.HoldsToolTip(door)) ConditioningControlPanel.Avalonia.Views.Features.SessionLock.SetOwned(door, hosted);
        // A repaint while a session holds the switch never hands it back.
        _star.IsEnabled = hosted && !ConditioningControlPanel.Avalonia.Views.Features.SessionLock.HoldsToolTip(_star);
        // WPF :458-461: the states differ in shape, not only colour (filled on, the same vector's outline
        // off, ccp-bugs #1635), and the star's tip says what the switch does now.
        ToolTip.SetTip(_star, hosted ? Loc.Get(StarLit ? "super_v2_toggle_on" : "super_v2_toggle_off") : Loc.Get("label_coming_soon"));
        _starGlyph.Variant = StarLit ? IconVariant.Filled : IconVariant.Regular;
        _starGlyph.Foreground = StarLit ? StarOn : StarOff;
        AutomationProperties.SetName(_star, name);
        _v2ToggleLabel.Text = Loc.Get("super_v2_toggle");
        _v2ToggleLine.Text = Loc.Get(StarLit ? "super_v2_toggle_on" : "super_v2_toggle_off");
        _v2ToggleLabel.Opacity = unlocked ? 1.0 : DimOpacity;
        _v2Toggle.IsEnabled = hosted && !ConditioningControlPanel.Avalonia.Views.Features.SessionLock.HoldsToolTip(_v2Toggle);   // as the star: an effect with no lane on this head cannot be switched
        AutomationProperties.SetName(_v2Toggle, _v2ToggleLabel.Text);
        SyncToggle();
        _head.IsVisible = !paid;
        _baseOff.Text = Loc.Get("super_base_off");
        _baseOff.IsVisible = !baseOn && (trying || (unlocked && SuperAccess.IsSwitchedOn(effect)));
        _unifiedOff.Text = Loc.Get("super_unified_host_warning");
        _unifiedOff.IsVisible = RequiresUnifiedHost(effect) && !CoreSettings.Current.UnifiedOverlayHost;

        _corner.Children.Clear();
        StopRing();
        if (paid && !trying) return;

        if (trying)
        {
            _corner.Children.Add(_ring);
            StartRing();
        }
        else if (hosted && thisWeek && SuperPreview.CanTry(effect) && baseOn)
        {
            // WPF :436 shakes the folded (collapsed) picker on a refusal, which draws nothing.
            _corner.Children.Add(MakeChip(Loc.Get("super_try"), Mint, () => { if (!SessionRefuses(this)) SuperPreview.TryStart(effect); }));
        }
        else
        {
            if (thisWeek && SuperPreview.UsedThisWeek)
                _corner.Children.Add(new TextBlock
                {
                    Text = Loc.Get("super_back_monday"), FontSize = 10.5, Opacity = 0.65, Foreground = Brushes.White,
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0),
                });
            _corner.Children.Add(MakeChip(Loc.Get("super_get_basic"), Gold, () =>
                TierGate.DemandPremium(Loc.GetF("super_switch_name", name))));
        }
    }

    /// <summary>A small outlined chip in the box's own colours. The TextBlock keeps '_' out of access keys.</summary>
    private static Button MakeChip(string text, Color ink, Action click)
    {
        var b = new Button
        {
            Cursor = new Cursor(StandardCursorType.Hand), VerticalAlignment = VerticalAlignment.Center, Template = ChipTemplate(),
            Background = new SolidColorBrush(Color.FromArgb(0x24, ink.R, ink.G, ink.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0xB3, ink.R, ink.G, ink.B)),
            Foreground = new SolidColorBrush(ink),
            Content = new TextBlock { Text = text, FontSize = 10.5, FontWeight = FontWeight.SemiBold },
        };
        b.Click += (_, _) => click();
        return b;
    }

    private static IControlTemplate ChipTemplate() => new FuncControlTemplate<Button>((b, _) => new Border
    {
        CornerRadius = new CornerRadius(999), Padding = new Thickness(9, 2, 9, 3), BorderThickness = new Thickness(1),
        [!Border.BackgroundProperty] = b[!Button.BackgroundProperty],
        [!Border.BorderBrushProperty] = b[!Button.BorderBrushProperty],
        Child = new ContentPresenter
        {
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            [!ContentPresenter.ContentProperty] = b[!ContentControl.ContentProperty],
        },
    });

    private void StartRing()
    {
        UpdateRing();
        // The try counts down unfocused too (WPF's timer never paused), so it keeps ticking when inactive.
        _ringBeat ??= new global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop(this, _ => UpdateRing(), TimeSpan.FromMilliseconds(120), pauseWhenInactive: false);
        _ringBeat.Stop();
        _ringBeat.Start();
    }

    private void StopRing() => _ringBeat?.Stop();

    /// <summary>The ring's beat (tests).</summary>
    internal global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop? RingBeat => _ringBeat;

    /// <summary>The ring empties as the try runs out (WPF :523).</summary>
    private void UpdateRing()
    {
        double left = SuperPreview.SecondsLeft;
        _ringArc.SweepAngle = 360 * left / SuperPreviewRule.TrySeconds;
        _ringText.Text = Loc.GetF("super_try_left", (int)Math.Ceiling(left));
    }
}
