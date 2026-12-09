using System;
using System.Collections.Generic;
using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Metadata;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls.Rows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Safety;

namespace ConditioningControlPanel.Avalonia.Views.Features
{
    /// <summary>What a section holds. Each theme wears one fixed section hue (never a hand-picked shade).</summary>
    public enum SectionTheme { Main, Look, Sound, Timing, Interaction, Advanced, Shop }

    /// <summary>
    /// PORTED from WPF <c>Features/OptionSection.cs</c> (lane R0, 2026-12-09): a named, foldable group of
    /// option rows on a Studio page: a bold title in the theme's hue (22 SemiBold Fredoka), a chevron, a
    /// short "2 on" summary while closed, and a body that eases open and shut. The rows written inside it
    /// in XAML land in <see cref="Rows"/> (the body panel), so their names, handlers and own visibility
    /// stay the host's; only the body is shown or hidden. Open or closed is remembered per
    /// <see cref="Key"/> on this PC (<see cref="OptionSectionState"/>).
    ///
    /// <para>Readable Rows: the body wears the section hue as the inherited <see cref="RowHue"/>, and on a
    /// page that sets <c>rows:RowHue.TintSliders="True"</c> its sliders fill in that hue.</para>
    ///
    /// <para>Avalonia differences: a Control hosting a private StackPanel rather than a StackPanel
    /// subclass (a second [Content] property beside Panel.Children is ambiguous to the XAML compiler);
    /// the open/close ease runs on a 60 Hz DispatcherTimer (WPF DoubleAnimation), same durations and
    /// the same Motion and Gentle Visuals rules.</para>
    /// </summary>
    public class OptionSection : Control
    {
        public static readonly StyledProperty<string?> TitleProperty =
            AvaloniaProperty.Register<OptionSection, string?>(nameof(Title), string.Empty);

        public static readonly StyledProperty<SectionTheme> ThemeProperty =
            AvaloniaProperty.Register<OptionSection, SectionTheme>(nameof(Theme), SectionTheme.Main);

        public static readonly StyledProperty<bool> IsOpenProperty =
            AvaloniaProperty.Register<OptionSection, bool>(nameof(IsOpen), true);

        /// <summary>The title, usually <c>{loc:Str section_*}</c> (a live binding).</summary>
        public string? Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

        /// <summary>WPF name kept: the section's colour theme (not a ControlTheme; the base
        /// <c>StyledElement.Theme</c> is hidden on purpose so XAML <c>Theme="Look"</c> reads as in WPF).</summary>
        public new SectionTheme Theme { get => GetValue(ThemeProperty); set => SetValue(ThemeProperty, value); }

        public bool IsOpen { get => GetValue(IsOpenProperty); set => SetValue(IsOpenProperty, value); }

        /// <summary>Stable id the open state is remembered under, e.g. "bubblepop.gaze". Empty = not remembered.</summary>
        public string Key { get; set; } = string.Empty;

        /// <summary>Open on a PC that never touched this section.</summary>
        public bool DefaultOpen { get; set; } = true;

        /// <summary>The section's rows (XAML content goes here).</summary>
        [Content]
        public global::Avalonia.Controls.Controls Rows => _body.Children;

        // The theme hue brush, held as a live resource binding so a mod retheme reaches the rows.
        private static readonly StyledProperty<IBrush?> SectionHueBrushProperty =
            AvaloniaProperty.Register<OptionSection, IBrush?>("SectionHueBrush");

        private readonly StackPanel _root = new();
        private readonly Border _header;
        private readonly TextBlock _title = new();
        private readonly TextBlock _summary = new();
        private readonly Path _chevron;
        private readonly RotateTransform _chevronTurn = new(90);
        private readonly Border _rule;
        private readonly Border _clip;
        private readonly StackPanel _body = new();
        private IDisposable? _hueBinding;
        private DispatcherTimer? _anim;
        private bool _restored, _instant;
        private int _gen;

        internal const int OpenMs = 220, CloseMs = 170;

        public OptionSection()
        {
            _rule = new Border { Height = 1, Margin = new Thickness(0, 6, 0, 0) };
            _rule.Bind(Border.BackgroundProperty, _rule.GetResourceObservable("GlassBorderBrush"));

            _chevron = new Path
            {
                Data = Geometry.Parse("M 0,0 L 4.5,4.5 L 0,9"),
                StrokeThickness = 2.2,
                StrokeLineCap = PenLineCap.Round,
                StrokeJoin = PenLineJoin.Round,
                Width = 10, Height = 10,
                Stretch = Stretch.None,
                Margin = new Thickness(1, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new RelativePoint(0.3, 0.5, RelativeUnit.Relative),
                RenderTransform = _chevronTurn,
            };

            // The section name leads the rows (owner 2026-11-17, "bigger compared to the options so we got
            // hierarchy"): Readable Rows sets rows at 16 Bold Nunito, so the name is 22 SemiBold Fredoka.
            _title.FontFamily = RowFonts.Fredoka;
            _title.FontSize = RowFonts.SectionTitleSize;
            _title.FontWeight = FontWeight.SemiBold;
            _title.VerticalAlignment = VerticalAlignment.Center;
            _title.TextTrimming = TextTrimming.CharacterEllipsis;

            _summary.FontSize = 11.5;
            _summary.FontWeight = FontWeight.SemiBold;
            _summary.VerticalAlignment = VerticalAlignment.Center;
            _summary.Margin = new Thickness(10, 0, 0, 0);
            _summary.Bind(TextBlock.ForegroundProperty, _summary.GetResourceObservable("TextMutedBrush"));

            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
            Grid.SetColumn(_title, 1);
            Grid.SetColumn(_summary, 2);
            row.Children.Add(_chevron);
            row.Children.Add(_title);
            row.Children.Add(_summary);

            _header = new SectionHeader(this)
            {
                Child = row,
                Background = Brushes.Transparent,   // the whole strip is the hit target
                Padding = new Thickness(0, 11, 0, 8),
                Cursor = new Cursor(StandardCursorType.Hand),
                Focusable = true,
                IsTabStop = true,
            };
            _header.PointerReleased += (_, e) =>
            {
                if (e.InitialPressMouseButton != MouseButton.Left) return;
                Toggle();
                e.Handled = true;
            };
            _header.KeyDown += (_, e) =>
            {
                if (e.Key is global::Avalonia.Input.Key.Enter or global::Avalonia.Input.Key.Space) { Toggle(); e.Handled = true; }
            };
            _header.PointerEntered += (_, _) => _title.Opacity = 1;
            _header.PointerExited += (_, _) => _title.Opacity = 0.92;
            _title.Opacity = 0.92;

            _clip = new Border { Child = _body };

            _root.Children.Add(_rule);
            _root.Children.Add(_header);
            _root.Children.Add(_clip);
            LogicalChildren.Add(_root);
            VisualChildren.Add(_root);

            // A toggle inside flips the closed summary live.
            AddHandler(ToggleButton.IsCheckedChangedEvent, (_, _) => RefreshSummary());
            // A slider or picker moved (a preset loaded while it was shut): the "changed" count follows. The
            // row's own handler runs first (it sits on the row), so the setting is already written.
            AddHandler(RangeBase.ValueChangedEvent, (_, _) => { if (!IsOpen) RefreshSummary(); });
            AddHandler(SelectingItemsControl.SelectionChangedEvent, (_, _) => { if (!IsOpen) RefreshSummary(); });
            Loaded += (_, _) => { RestoreOnce(); OpenForChangedFold(); UpdateRule(); RefreshSummary(); };

            ApplyHue();
            SnapTo(IsOpen);
        }

        protected override void OnInitialized()
        {
            base.OnInitialized();
            RestoreOnce();
        }

        /// <summary>The fixed theme table. Keys are existing section hues, never hand-picked shades.</summary>
        internal static string HueKey(SectionTheme theme) => theme switch
        {
            SectionTheme.Look => "SectionHueDataBrush",
            SectionTheme.Sound => "SectionHueAudioBrush",
            SectionTheme.Timing => "SectionHuePerformanceBrush",
            SectionTheme.Interaction => "SectionHueDevicesBrush",
            SectionTheme.Advanced => "SectionHueNotificationsBrush",
            SectionTheme.Shop => "SectionHueStartupBrush",
            _ => "SectionHueStudioBrush",
        };

        private void ApplyHue()
        {
            _hueBinding?.Dispose();
            _hueBinding = Bind(SectionHueBrushProperty, this.GetResourceObservable(HueKey(Theme)));
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == ThemeProperty) ApplyHue();
            else if (change.Property == SectionHueBrushProperty) OnSectionHueBrush(change.GetNewValue<IBrush?>());
            else if (change.Property == RowHue.TintSlidersProperty) ApplySliderFill();
            else if (change.Property == TitleProperty) OnTitleChanged();
            else if (change.Property == IsOpenProperty) OnIsOpenChanged(change.GetNewValue<bool>());
        }

        /// <summary>Readable Rows: the rows inside wear the section hue (inherited <see cref="RowHue"/>).</summary>
        private void OnSectionHueBrush(IBrush? brush)
        {
            _title.Foreground = brush;
            _chevron.Stroke = brush;
            if (brush is ISolidColorBrush solid) RowHue.SetHue(_body, solid.Color);
            else _body.ClearValue(RowHue.HueProperty);
            ApplySliderFill();
        }

        /// <summary>The section's hue now (tests).</summary>
        internal Color? SectionHue => GetValue(SectionHueBrushProperty) is ISolidColorBrush s ? s.Color : null;

        /// <summary>The body panel (tests).</summary>
        internal StackPanel Body => _body;

        /// <summary>The title text block (tests and stills).</summary>
        internal TextBlock TitlePart => _title;

        /// <summary>Readable Rows: on a page that opts in (<see cref="RowHue.TintSlidersProperty"/>) the sliders fill in the section hue.</summary>
        private void ApplySliderFill()
        {
            if (RowHue.GetTintSliders(this) && GetValue(SectionHueBrushProperty) is { } b)
                RowHue.SetSliderFill(_body, b);
            else _body.ClearValue(RowHue.SliderFillProperty);
        }

        private void OnTitleChanged()
        {
            _title.Text = Title ?? string.Empty;
            AutomationProperties.SetName(_header, Title ?? string.Empty);
        }

        public void Toggle()
        {
            IsOpen = !IsOpen;
            OptionSectionState.Remember(Key, IsOpen);
        }

        private void RestoreOnce()
        {
            if (_restored) return;
            _restored = true;
            bool open = OptionSectionState.Resolve(Key, DefaultOpen);
            if (open != IsOpen) { _instant = true; IsOpen = open; _instant = false; }
        }

        /// <summary>
        /// A More options fold inside that its page opened (a row in it is off its default) opens a
        /// closed section too, unless this PC chose to close it: a changed setting is never hidden.
        /// </summary>
        private void OpenForChangedFold()
        {
            if (IsOpen || OptionSectionState.HasChoice(Key)) return;
            if (!HasOpenFold(_body)) return;
            _instant = true; IsOpen = true; _instant = false;
        }

        private static bool HasOpenFold(ILogical root)
        {
            foreach (var child in root.LogicalChildren)
            {
                if (child is MoreFold { IsOpen: true }) return true;
                if (HasOpenFold(child)) return true;
            }
            return false;
        }

        private void OnIsOpenChanged(bool open)
        {
            RefreshSummary();
            if (ControlAutomationPeer.FromElement(_header) is SectionHeaderPeer peer)
                peer.RaiseState(!open, open);

            int ms = _instant || !IsLoaded ? 0 : DurationMs(open ? OpenMs : CloseMs);
            if (ms <= 0) { SnapTo(open); return; }
            Animate(open, ms);
        }

        /// <summary>Full motion as authored, Reduced halves, Off is instant; Gentle only lengthens (300 ms floor).
        /// WPF NavRailRules.Ms + GentleVisuals.RiseMs.</summary>
        internal static int DurationMs(int fullMs, MotionLevel level, bool gentle)
        {
            int ms = level switch { MotionLevel.Off => 0, MotionLevel.Reduced => fullMs / 2, _ => fullMs };
            if (ms <= 0) return 0;
            return GentleVisuals.RiseMs(ms, gentle);
        }

        private static int DurationMs(int fullMs)
        {
            try { return DurationMs(fullMs, MotionNow, GentleVisuals.On); }
            catch { return 0; }
        }

        /// <summary>WPF MotionFx.Level on this head: the setting capped by the OS and Gentle Visuals.</summary>
        internal static MotionLevel MotionNow => global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.Level;

        private void SnapTo(bool open)
        {
            _gen++;
            _anim?.Stop();
            _anim = null;
            _clip.Height = double.NaN;
            _clip.ClipToBounds = false;
            _body.Opacity = 1;
            _clip.IsVisible = open;
            _chevronTurn.Angle = open ? 90 : 0;
        }

        private void Animate(bool open, int ms)
        {
            int gen = ++_gen;
            _anim?.Stop();
            double width = _clip.Bounds.Width > 0 ? _clip.Bounds.Width : Bounds.Width;
            double from = _clip.IsVisible ? _clip.Bounds.Height : 0;
            double fromOpacity = open ? 0 : _body.Opacity;
            double fromAngle = _chevronTurn.Angle, toAngle = open ? 90 : 0;
            _clip.IsVisible = true;
            _body.Measure(new Size(width > 0 ? width : double.PositiveInfinity, double.PositiveInfinity));
            double to = open ? _body.DesiredSize.Height : 0;
            _clip.ClipToBounds = true;
            _clip.Height = from;
            var watch = Stopwatch.StartNew();
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) => { });
            timer.Tick += (_, _) =>
            {
                if (gen != _gen) { timer.Stop(); return; }
                double t = Math.Clamp(watch.Elapsed.TotalMilliseconds / ms, 0, 1);
                // Cubic ease: out while opening, in while closing (WPF CubicEase); the chevron eases out.
                double e = open ? 1 - Math.Pow(1 - t, 3) : t * t * t;
                double chev = 1 - Math.Pow(1 - t, 3);
                _clip.Height = from + (to - from) * e;
                _body.Opacity = fromOpacity + ((open ? 1 : 0) - fromOpacity) * e;
                _chevronTurn.Angle = fromAngle + (toAngle - fromAngle) * chev;
                if (t >= 1)
                {
                    timer.Stop();
                    SnapTo(open);
                }
            };
            _anim = timer;
            timer.Start();
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            UpdateRule();
            _root.Measure(availableSize);
            return _root.DesiredSize;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            _root.Arrange(new Rect(finalSize));
            return finalSize;
        }

        /// <summary>The rule above the header shows only when something sits above this section.</summary>
        private void UpdateRule()
        {
            bool above = false;
            if (Parent is Panel p)
            {
                foreach (var sib in p.Children)
                {
                    if (ReferenceEquals(sib, this)) break;
                    if (sib.IsVisible) { above = true; }
                }
            }
            if (_rule.IsVisible != above) _rule.IsVisible = above;
            var pad = new Thickness(0, above ? 11 : 4, 0, 8);
            if (_header.Padding != pad) _header.Padding = pad;
        }

        /// <summary>Closed: how many switches inside are on ("2 on") and how many sliders or pickers are off their
        /// default ("1 changed"), so a changed setting is never hidden behind a closed title.</summary>
        private void RefreshSummary()
        {
            int on = IsOpen ? 0 : SwitchesOn;
            int changed = IsOpen ? 0 : ValuesChanged;
            _summary.Text = SummaryText(on, changed,
                LocalizationManager.Instance?["studio_section_count_on"], LocalizationManager.Instance?["studio_section_count_changed"]);
        }

        /// <summary>The closed summary: "2 on", "1 changed", "2 on · 1 changed", or nothing.</summary>
        internal static string SummaryText(int on, int changed, string? onFormat, string? changedFormat)
        {
            static string Fmt(string? f, string fallback, int n)
            {
                try { return string.Format(string.IsNullOrEmpty(f) ? fallback : f, n); }
                catch (FormatException) { return string.Format(fallback, n); }
            }
            var parts = new List<string>(2);
            if (on > 0) parts.Add(Fmt(onFormat, "{0} on", on));
            if (changed > 0) parts.Add(Fmt(changedFormat, "{0} changed", changed));
            return string.Join(" · ", parts);
        }

        // ---------------------------------------------------------------- changed values

        /// <summary>
        /// The <see cref="AppSettings"/> property a slider or picker row writes, e.g.
        /// <c>feat:OptionSection.Setting="PinkFilterTargetMonitor"</c>. A closed section counts the rows whose
        /// setting differs from a fresh <c>new AppSettings()</c> (the real defaults, never the control's XAML value).
        /// </summary>
        public static readonly AttachedProperty<string?> SettingProperty =
            AvaloniaProperty.RegisterAttached<OptionSection, Control, string?>("Setting");

        public static string? GetSetting(AvaloniaObject d) => d.GetValue(SettingProperty);
        public static void SetSetting(AvaloniaObject d, string? value) => d.SetValue(SettingProperty, value);

        private static readonly Lazy<AppSettings?> Defaults = new(() =>
        {
            try { return new AppSettings(); } catch { return null; }
        });

        private static readonly Dictionary<string, System.Reflection.PropertyInfo?> Props = new();

        /// <summary>How many tagged rows in the body are off their default right now.</summary>
        internal int ValuesChanged
        {
            get
            {
                try { return CountChanged(_body, CurrentSettings(), Defaults.Value); }
                catch { return 0; }
            }
        }

        /// <summary>The live settings (a seam for the headless tests).</summary>
        internal static Func<object?> CurrentSettings = () => App.Settings?.Current;

        /// <summary>Recount the closed summary now (tests; a page whose rows changed without a routed event).</summary>
        internal void Recount() => RefreshSummary();

        /// <summary>The closed summary as shown.</summary>
        internal string SummaryShown => _summary.Text ?? string.Empty;

        /// <summary>Rows (tagged with <see cref="SettingProperty"/>) whose setting in <paramref name="current"/> differs from
        /// <paramref name="defaults"/>, skipping rows hidden by the host. An unknown name counts as unchanged.</summary>
        internal static int CountChanged(ILogical root, object? current, object? defaults)
        {
            if (current == null || defaults == null) return 0;
            int n = 0;
            foreach (var child in root.LogicalChildren)
            {
                if (child is Visual { IsVisible: false }) continue;
                if (child is AvaloniaObject d && GetSetting(d) is { Length: > 0 } name && Prop(current.GetType(), name) is { } p
                    && !SameValue(p.GetValue(current), p.GetValue(defaults))) n++;
                n += CountChanged(child, current, defaults);
            }
            return n;
        }

        private static System.Reflection.PropertyInfo? Prop(Type t, string name)
        {
            lock (Props)
            {
                if (Props.TryGetValue(name, out var p)) return p;
                p = t.GetProperty(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public);
                if (p != null && (!p.CanRead || p.GetIndexParameters().Length > 0)) p = null;
                return Props[name] = p;
            }
        }

        /// <summary>Equal, with numbers compared as numbers (a slider writes 0.30000000000000004 for 0.3).</summary>
        internal static bool SameValue(object? a, object? b)
        {
            if (a is null || b is null) return a is null && b is null;
            if (IsNumber(a) && IsNumber(b))
            {
                double x = Convert.ToDouble(a, System.Globalization.CultureInfo.InvariantCulture);
                double y = Convert.ToDouble(b, System.Globalization.CultureInfo.InvariantCulture);
                return Math.Abs(x - y) <= 1e-6 * Math.Max(1, Math.Max(Math.Abs(x), Math.Abs(y)));
            }
            if (a is string sa && b is string sb) return string.Equals(sa, sb, StringComparison.Ordinal);
            return a.Equals(b);
        }

        private static bool IsNumber(object o) => o is double or float or decimal or int or long or short or byte or uint or ulong or ushort or sbyte;

        /// <summary>How many switches in the body are on.</summary>
        internal int SwitchesOn => CountOn(_body);

        /// <summary>Switches (ToggleStyle check boxes) that are on, skipping rows hidden by the host.</summary>
        internal static int CountOn(ILogical root)
        {
            int n = 0;
            foreach (var child in root.LogicalChildren)
            {
                if (child is Visual { IsVisible: false }) continue;
                if (child is CheckBox cb && cb.IsChecked == true && IsSwitch(cb)) n++;
                n += CountOn(child);
            }
            return n;
        }

        private static bool IsSwitch(CheckBox cb)
        {
            if (cb.Theme == null) return false;
            return cb.TryFindResource("ToggleStyle", out var t) && ReferenceEquals(cb.Theme, t);
        }

        // ---------------------------------------------------------------- automation

        private sealed class SectionHeader : Border
        {
            private readonly OptionSection _owner;
            public SectionHeader(OptionSection owner) { _owner = owner; }
            protected override AutomationPeer OnCreateAutomationPeer() => new SectionHeaderPeer(this, _owner);
        }

        private sealed class SectionHeaderPeer : ControlAutomationPeer, IExpandCollapseProvider
        {
            private readonly OptionSection _owner;
            public SectionHeaderPeer(Control el, OptionSection owner) : base(el) { _owner = owner; }

            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;
            protected override string GetClassNameCore() => nameof(OptionSection);
            protected override bool IsKeyboardFocusableCore() => true;
            protected override string? GetNameCore() => _owner.Title ?? string.Empty;

            public ExpandCollapseState ExpandCollapseState =>
                _owner.IsOpen ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;

            public bool ShowsMenu => false;

            public void Expand() { if (!_owner.IsOpen) _owner.Toggle(); }
            public void Collapse() { if (_owner.IsOpen) _owner.Toggle(); }

            internal void RaiseState(bool wasOpen, bool isOpen) =>
                RaisePropertyChangedEvent(ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty,
                    wasOpen ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed,
                    isOpen ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed);
        }
    }

    /// <summary>
    /// Where each section's open state lives: <c>AppSettings.StudioSectionsOpen</c>, this PC only
    /// (left out of backups, presets and the session journal). The rules are pure for tests.
    /// </summary>
    public static class OptionSectionState
    {
        /// <summary>The remembered choice, or the section's default when this PC never chose.</summary>
        public static bool Resolve(IReadOnlyDictionary<string, bool>? store, string? key, bool defaultOpen)
        {
            if (string.IsNullOrEmpty(key) || store == null) return defaultOpen;
            return store.TryGetValue(key, out var open) ? open : defaultOpen;
        }

        /// <summary>True when this PC ever opened or closed the section by hand.</summary>
        public static bool HasChoice(IReadOnlyDictionary<string, bool>? store, string? key) =>
            !string.IsNullOrEmpty(key) && store != null && store.ContainsKey(key);

        public static bool HasChoice(string? key)
        {
            try { return HasChoice(App.Settings?.Current?.StudioSectionsOpen, key); }
            catch { return false; }
        }

        /// <summary>Writes the choice; false when there is no key to remember it under.</summary>
        public static bool Remember(IDictionary<string, bool>? store, string? key, bool open)
        {
            if (string.IsNullOrEmpty(key) || store == null) return false;
            store[key] = open;
            return true;
        }

        public static bool Resolve(string? key, bool defaultOpen)
        {
            try { return Resolve(App.Settings?.Current?.StudioSectionsOpen, key, defaultOpen); }
            catch { return defaultOpen; }
        }

        public static void Remember(string? key, bool open)
        {
            try
            {
                var s = App.Settings?.Current;
                if (s == null) return;
                if (Remember(s.StudioSectionsOpen, key, open))
                    App.Settings?.Save(suppressCloudBackup: true);
            }
            catch (Exception ex) { Serilog.Log.Debug("OptionSection: {E}", ex.Message); }
        }
    }
}
