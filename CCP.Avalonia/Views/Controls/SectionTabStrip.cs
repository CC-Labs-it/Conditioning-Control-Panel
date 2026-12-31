// PORTED from ConditioningControlPanel/Controls/NavRail/SectionTabStrip.xaml(.cs) (nav rework
// 2026-10-06): the section page header - breadcrumb "Section > Page" (the section word returns to
// that section's last tab), the section's pills (filled = the tab on screen), the accent line.
// The rules are Core's NavStripTable, the table Core's NavSections, so both heads draw one truth.
//
// Pill paint (polish waves 2/3/7/9, sync6-nav-polish-b): the tray, the per-tab tints, the raised
// plates with their bevelled rim, the active ring and glow, the sliding active fill (NavStripRules).
//
// sync6-nav-polish-c: the leading glyph (a Fluent IconGlyph via IconMap.ForTab, wave 3), the
// sunken tray / pill drop bands / pressed-in fill (wave 10, SectionTabStrip.Fx.cs) and the hover
// lift / glyph wiggle / choose sparks / idle sheen (wave 7, same partial). The strip's one "?" help
// button (declutter wave 1; it replaced the per-pill badges): SectionTabStrip.Help.cs.
// Choose rings reuse NavGlow; the press squish shares WPF MotionFx's Core values.
// The "Moved" note (ShowMovedNote, WPF :503) landed in wire-ctrl-section-tab-strip-b.
// Remaining section edge effects are tracked in the parity ledger.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.UI;

namespace ConditioningControlPanel.Avalonia.Views.Controls
{
    public sealed partial class SectionTabStrip : UserControl
    {
        private static readonly IBrush FocusRing = new ImmutableSolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF));
        private static readonly IBrush BadgePlate = new ImmutableSolidColorBrush(NavStripRules.WithAlpha(NavStripRules.DarkInk, 0.85));

        /// <summary>One pill's parts and its paint (WPF PillParts :141).</summary>
        internal sealed class PillParts
        {
            public NavTab Tab = null!;
            public Button Pill = null!;
            public Border Ring = null!, Face = null!;
            public TextBlock Label = null!;
            public Color Tint;
            public IBrush RestText = Brushes.Gainsboro, Outline = Brushes.Transparent, ActiveRing = Brushes.Transparent;
            public IBrush Plate = Brushes.Transparent, Hover = Brushes.Transparent;
            public Thickness RestPadding;
            public IconGlyph? Glyph;
            public IBrush RestGlyph = Brushes.Gainsboro, ActiveGlyph = Brushes.Black;
            public Border Drop = null!;
            public TranslateTransform FaceShift = new(), HoverLift = new();
            public ScaleTransform PressScale = new(), HoverScale = new();
            public bool Pressed, Hovered;
            public System.Threading.CancellationTokenSource? FaceRun;
            // Declutter wave 1: the count badge slot (hidden while the provider says nothing).
            public Border? CountPlate;
            public TextBlock? Count;
            /// <summary>The big door's neon sign, in place of the glyph.</summary>
            public Features.NeonChip? Sign;
            /// <summary>The big door's lit fill with its gloss, as the tray's pills have theirs sliding under them.</summary>
            public Border? Fill, Gloss;
            public bool Big => Tab.Big;
        }

        // Declutter wave 1: the section word is the room title (larger, in the section hue).
        private readonly TextBlock _crumbSectionText = new() { FontSize = NavStripRules.CrumbTitleSize, FontWeight = FontWeight.ExtraBold };
        private readonly TextBlock _crumbSep = new() { FontSize = NavStripRules.CrumbPageSize, Margin = new Thickness(4, 0), VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _crumbPage = new() { FontSize = NavStripRules.CrumbPageSize, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        private readonly Button _crumbSection;
        private readonly StackPanel _crumbPanel;
        private string? _crumbKey;
        private System.Threading.CancellationTokenSource? _crumbFadeRun;
        internal System.Threading.Tasks.Task CrumbFadeCompletion { get; private set; } = System.Threading.Tasks.Task.CompletedTask;
        internal double CrumbOpacity => _crumbPanel.Opacity;
        // WPF SectionTabStrip PillGap 6 (each pill after the first carries a 6 px left margin).
        private readonly StackPanel _pillRow = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
        private readonly Border _track;
        private readonly Panel _trayHost;
        // The section's big door (NavTab.Big, Studio's "Presets and sessions"), beside the tray. Its
        // column is empty for every other section, so their strips lay out as they always did.
        private readonly Grid _bigHost = new() { VerticalAlignment = VerticalAlignment.Center };
        private readonly Grid _row;
        private readonly Border _accentLine = new() { Height = 2, CornerRadius = new CornerRadius(1), Opacity = 0.85 };
        // WPF SectionTabStrip.xaml:78 MovedNote: non-modal, never hit-testable, column 2 of the header row.
        private readonly TextBlock _movedNoteText = new() { FontSize = 12.5, FontWeight = FontWeight.SemiBold };
        private readonly Border _movedNote;
        private global::Avalonia.Threading.DispatcherTimer? _noteTimer, _noteFadeTimer;

        /// <summary>WPF :516: the note stays 3.2 s, then fades out over 300 ms.</summary>
        internal static readonly TimeSpan MovedNoteHold = TimeSpan.FromSeconds(3.2), MovedNoteFade = TimeSpan.FromMilliseconds(300);

        // P08: shorten both real dispatcher timers in tests; production keeps WPF :516-528 timings.
        internal TimeSpan? MovedNoteTimerIntervalOverride { get; set; }

        internal bool MovedNoteShown => _movedNote.IsVisible;
        internal string? MovedNoteTextForTests => _movedNoteText.Text;
        internal IBrush? MovedNoteBrush => _movedNoteText.Foreground;
        internal double MovedNoteOpacity => _movedNote.Opacity;
        // The lit tab's solid hue, sliding under the pills (WPF ActiveFill + PlaceFill :1018).
        private readonly Border _activeFill = new()
        {
            CornerRadius = new CornerRadius(19), HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center, Width = 0, IsVisible = false, IsHitTestVisible = false,
        };
        private readonly List<PillParts> _pills = new();
        private string? _section, _tab, _activePill;
        private IBrush _accent = Brushes.Transparent, _activeText = Brushes.Black;
        private Color _hue;

        /// <summary>A pill was chosen (click, Enter/Space, or a Left/Right/Home/End move).</summary>
        public event Action<NavTab>? TabRequested;

        /// <summary>A pill was built (WPF PillCreated): the host attaches its pin menu.</summary>
        public event Action<NavTab, Button>? PillCreated;

        /// <summary>The breadcrumb's section word was clicked.</summary>
        public event Action<string>? SectionRequested;

        /// <summary>Tier lock answer, set by the host (WPF NavStripRules.PillLocked).</summary>
        public Func<int, bool> PillLocked { get; set; } = tier => tier > 0;

        /// <summary>Tabs this head can open; a pill it cannot is not drawn (no dead clicks).</summary>
        public Func<NavTab, bool> CanOpen { get; set; } = _ => true;

        /// <summary>The Settings page word, re-read on a rebuild so a language switch renames it.</summary>
        public Func<string?>? SettingsPageLabel { get; set; }

        internal string? Section => _section;
        internal string? ActivePillKey => _activePill;
        internal IReadOnlyList<string> PillKeys => _pills.Select(p => p.Tab.Key).ToArray();
        internal Button? PillFor(string key) => Part(key)?.Pill;
        internal PillParts? Part(string key) => _pills.FirstOrDefault(p => p.Tab.Key == key);
        internal Border ActiveFill => _activeFill;
        internal Border Track => _track;
        internal Panel TrayHost => _trayHost;
        internal Button CrumbSection => _crumbSection;
        internal TextBlock CrumbSeparator => _crumbSep;
        internal TextBlock CrumbPage => _crumbPage;
        internal MotionLevel? MotionOverride { get; set; }
        private MotionLevel Level => MotionOverride ?? CoreSettings.Current.MotionLevel;
        internal string CrumbText => $"{_crumbSectionText.Text} {_crumbSep.Text} {_crumbPage.Text}".Trim();
        internal bool PillsShown => _trayHost.IsVisible && _trayHost.Opacity > 0;

        public SectionTabStrip()
        {
            TabRequested += FxOnChosen; // WPF runs choose effects only when navigation is requested.
            IsVisible = false;
            _movedNote = new Border
            {
                VerticalAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 4), Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x1B, 0x10, 0x26)),
                BorderThickness = new Thickness(1), IsVisible = false, Opacity = 0, IsHitTestVisible = false,
                Child = _movedNoteText,
            };
            _crumbSection = new Button
            {
                Content = _crumbSectionText, Padding = new Thickness(4, 1), Background = Brushes.Transparent,
                BorderThickness = new Thickness(2), BorderBrush = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand),
                VerticalAlignment = VerticalAlignment.Center, Template = new FuncControlTemplate<Button>((b, _) => new ContentPresenter
                {
                    CornerRadius = new CornerRadius(6),
                    [!ContentPresenter.ContentProperty] = b[!ContentControl.ContentProperty],
                    [!ContentPresenter.PaddingProperty] = b[!TemplatedControl.PaddingProperty],
                    [!ContentPresenter.BackgroundProperty] = b[!TemplatedControl.BackgroundProperty],
                    [!ContentPresenter.BorderBrushProperty] = b[!TemplatedControl.BorderBrushProperty],
                    [!ContentPresenter.BorderThicknessProperty] = b[!TemplatedControl.BorderThicknessProperty],
                }),
            };
            _crumbSection.PointerEntered += (_, _) => _crumbSection.Background = new SolidColorBrush(Color.Parse("#14FFFFFF"));
            _crumbSection.PointerExited += (_, _) => _crumbSection.Background = Brushes.Transparent;
            _crumbSection.GotFocus += (_, e) => { if (e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional) _crumbSection.BorderBrush = FocusRing; };
            _crumbSection.LostFocus += (_, _) => _crumbSection.BorderBrush = Brushes.Transparent;
            _crumbSep.Bind(TextBlock.ForegroundProperty, _crumbSep.GetResourceObservable("TextMutedBrush"));
            _crumbPage.Bind(TextBlock.ForegroundProperty, _crumbPage.GetResourceObservable("TextLightBrush"));
            _crumbSection.Click += (_, e) => { e.Handled = true; if (_section != null) SectionRequested?.Invoke(_section); };
            // WPF SectionTabStrip.xaml CrumbPanel Margin 4,0,9,0.
            var crumb = _crumbPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 9, 0), Children = { _crumbSection, _crumbSep, _crumbPage },
            };
            _track = new Border
            {
                CornerRadius = new CornerRadius(21), Padding = new Thickness(4), MinHeight = 49,   // WPF SectionTabStrip.xaml:59-63: 38 + 2 x 4 + 2 x 1.5 = 49
                // WPF lays the main window out unrounded, so the 1.5 rim stays 1.5; Avalonia's layout rounding
                // turned each side into 2 and the track into 50. Unrounded here as in WPF (PageDepthTests.TheBarStillFits1469).
                UseLayoutRounding = false,
                BorderThickness = new Thickness(1.5), BorderBrush = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
                Background = new SolidColorBrush(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF)),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                Child = new Panel { Children = { _activeFill, _pillRow } },
            };
            var trayHost = _trayHost = BuildDepthTray(_track);
            _pillRow.LayoutUpdated += (_, _) => { if (IsVisible) PositionFill(animate: false, onlyIfMoved: true); };
            _pillRow.AddHandler(KeyDownEvent, PillRow_KeyDown, RoutingStrategies.Tunnel);
            _bigHost.AddHandler(KeyDownEvent, PillRow_KeyDown, RoutingStrategies.Tunnel);
            _bigHost.SizeChanged += (_, _) => ReachBigDoor();
            // Declutter wave 1: ONE help button for the strip, in a last Auto column.
            _helpButton = BuildHelpButton();
            var row = _row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto"), Margin = new Thickness(0, 0, 0, 6) };
            Grid.SetColumn(trayHost, 1);
            Grid.SetColumn(_bigHost, 2);
            Grid.SetColumn(_movedNote, 3);
            Grid.SetColumn(_helpButton, 4);
            row.Children.Add(crumb);
            row.Children.Add(_bigHost);   // under the tray, whose spark and sheen layer reaches over it
            row.Children.Add(trayHost);
            row.Children.Add(_movedNote);
            row.Children.Add(_helpButton);
            Content = new StackPanel { Children = { row, _accentLine } };
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            LocalizationManager.Instance.LanguageChanged -= OnLanguageChanged;
            LocalizationManager.Instance.LanguageChanged += OnLanguageChanged;
            NavStripTable.BadgesChanged -= OnBadgesChanged;
            NavStripTable.BadgesChanged += OnBadgesChanged;
            RefreshBadges();
            UpdateSheenClock();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            LocalizationManager.Instance.LanguageChanged -= OnLanguageChanged;
            NavStripTable.BadgesChanged -= OnBadgesChanged;
            CloseConfirm();
            StopSheenClock();   // P65: a detached strip never ticks
            _crumbFadeRun?.Cancel();
            _crumbFadeRun?.Dispose();
            _crumbFadeRun = null;
            _noteTimer?.Stop();
            HideNote();
            base.OnDetachedFromVisualTree(e);
        }

        // WPF Rebind (P09): code-set labels are rebuilt on a language switch.
        private void OnLanguageChanged(object? sender, EventArgs e) =>
            global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (global::Avalonia.VisualTree.VisualExtensions.IsAttachedToVisualTree(this)) Rebuild();
            });

        /// <summary>The one-line "Moved: Social › Lobby" note, about three seconds, non-modal. WPF :503.</summary>
        public void ShowMovedNote(string text)
        {
            _movedNoteText.Text = text;
            var hue = NavStripRules.Accent(_section);
            _movedNote.BorderBrush = new SolidColorBrush(hue);
            _movedNoteText.Foreground = new SolidColorBrush(NavStripRules.WithAlpha(hue, NavStripRules.NoteTextAlpha));
            _noteFadeTimer?.Stop();
            var level = Level;
            // Fade in 150 ms (75 at Reduced), instant at Off.
            _movedNote.Transitions = level == MotionLevel.Off ? null : new global::Avalonia.Animation.Transitions
            {
                new global::Avalonia.Animation.DoubleTransition
                {
                    Property = OpacityProperty,
                    Duration = TimeSpan.FromMilliseconds(level == MotionLevel.Reduced ? 75 : 150),
                },
            };
            _movedNote.IsVisible = true;
            _movedNote.Opacity = 1;

            _noteTimer?.Stop();
            _noteTimer = new global::Avalonia.Threading.DispatcherTimer { Interval = MovedNoteTimerIntervalOverride ?? MovedNoteHold };
            _noteTimer.Tick += (_, _) => ExpireMovedNote();
            _noteTimer.Start();
        }

        /// <summary>The hold timer's tick (test seam): Off hides at once, else a 300 ms fade, then hidden.</summary>
        internal void ExpireMovedNote()
        {
            _noteTimer?.Stop();
            if (Level == MotionLevel.Off) { HideNote(); return; }
            _movedNote.Transitions = new global::Avalonia.Animation.Transitions
            {
                new global::Avalonia.Animation.DoubleTransition { Property = OpacityProperty, Duration = MovedNoteFade },
            };
            _movedNote.Opacity = 0;
            _noteFadeTimer?.Stop();
            _noteFadeTimer = new global::Avalonia.Threading.DispatcherTimer { Interval = MovedNoteTimerIntervalOverride ?? MovedNoteFade };
            _noteFadeTimer.Tick += (_, _) => HideNote();
            _noteFadeTimer.Start();
        }

        internal void StopNoteForPanic()
        {
            _noteTimer?.Stop();
            HideNote();
        }

        internal void HideNote()
        {
            _noteFadeTimer?.Stop();
            _movedNote.Transitions = null;
            _movedNote.Opacity = 0;
            _movedNote.IsVisible = false;
        }

        /// <summary>
        /// A language switch: forget the built pills and crumb, so the next <see cref="Show"/> writes
        /// them again in the new language without crossfading (WPF 1d6b12dcdb).
        /// </summary>
        public void Relabel()
        {
            _section = null;
            _crumbKey = null;
        }

        /// <summary>Rebuilds the pills (language switch, a tier change).</summary>
        public void Rebuild()
        {
            var section = _section;
            Relabel();
            Show(section, _tab, section == NavSections.Settings ? SettingsPageLabel?.Invoke() : null);
        }

        /// <summary>Show the header for a tab. <paramref name="pageLabel"/> overrides the
        /// breadcrumb's page word (Settings passes its current section's label). WPF Show.</summary>
        public void Show(string? section, string? tab, string? pageLabel = null)
        {
            if (!string.Equals(section, _section, StringComparison.OrdinalIgnoreCase)) CloseConfirm();
            _tab = tab;
            bool sectionChanged = !string.Equals(section, _section, StringComparison.OrdinalIgnoreCase);
            if (!NavStripTable.ShowsHeader(section))
            {
                IsVisible = false;
                _section = section;
                return;
            }
            IsVisible = true;

            if (!string.Equals(section, _section, StringComparison.OrdinalIgnoreCase))
            {
                _section = section;
                var hue = Hue(section);
                _hue = hue;
                _accent = new SolidColorBrush(hue);
                _activeText = new SolidColorBrush(NavStripRules.ActiveTextOn(hue));
                _activeFill.Background = _accent;
                // The tray: darker than the page wash, its top edge shaded so the pills sit IN it (WPF PaintFor :276).
                _track.Background = new SolidColorBrush(NavStripRules.TrackFill(hue));
                _track.BorderBrush = NavStripRules.TrackBorderBrush(hue);
                PaintDepth(hue);
                _crumbSectionText.Foreground = _accent;
                _accentLine.Background = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                    GradientStops = { new GradientStop(hue, 0), new GradientStop(Color.FromArgb(0, 0, 0, 0), 1) },
                };
                FixCrumbWidth(section!);
                BuildPills(section!);
            }
            // Hidden, not collapsed: the tray keeps the row's height, so Settings (no pills) has
            // the same header height as every other section.
            // A lone chip is only the way back: its own page needs none.
            bool tray = _pills.Count > 1 || (_pills.Count == 1 && !string.Equals(_pills[0].Tab.Key, NavStripTable.ActivePill(tab), StringComparison.OrdinalIgnoreCase));
            _trayHost.Opacity = tray ? 1 : 0;
            _trayHost.IsHitTestVisible = _trayHost.IsEnabled = tray;
            _trayFloor.IsVisible = _trayWellTop.IsVisible = _trayWellLeft.IsVisible = _trayWellFoot.IsVisible = tray;

            var sectionLabel = SafeLoc(NavSections.Find(section)?.LabelKey, section ?? string.Empty);
            var page = pageLabel ?? SafeLoc(NavStripTable.PageLabelKey(tab), string.Empty);
            _crumbSectionText.Text = sectionLabel;
            _crumbSep.Text = SafeLoc("nav_crumb_sep", "›");
            _crumbSep.IsVisible = !string.IsNullOrEmpty(page);
            _crumbPage.Text = page;
            var crumbKey = sectionLabel + "|" + page;
            if (crumbKey != _crumbKey)
            {
                if (_crumbKey != null) CrossfadeCrumb();
                _crumbKey = crumbKey;
            }
            ToolTip.SetTip(_crumbSection, sectionLabel);

            SetActive(NavStripTable.ActivePill(tab), animate: !sectionChanged);
        }

        // WPF Crossfade: the changed crumb fades from 0.25 to 1 in 150/75/0 ms.
        private void CrossfadeCrumb()
        {
            _crumbFadeRun?.Cancel();
            _crumbFadeRun?.Dispose();
            _crumbFadeRun = null;
            _crumbPanel.Opacity = 1;
            CrumbFadeCompletion = System.Threading.Tasks.Task.CompletedTask;
            if (Level == MotionLevel.Off) return;
            _crumbFadeRun = new System.Threading.CancellationTokenSource();
            var fade = new global::Avalonia.Animation.Animation
            {
                Duration = TimeSpan.FromMilliseconds(Level == MotionLevel.Reduced ? 75 : 150),
                Children = { Frame(0, OpacityProperty, 0.25), Frame(1, OpacityProperty, 1) },
            };
            CrumbFadeCompletion = fade.RunAsync(_crumbPanel, _crumbFadeRun.Token);
        }

        internal static Color Hue(string? section)
        {
            var rgb = NavStripTable.AccentRgb(section);
            return Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        }

        /// <summary>WPF FixCrumbWidth: the page word gets one fixed width per section (its longest
        /// page name), so the pills never move sideways when the page changes.</summary>
        private void FixCrumbWidth(string section)
        {
            double widest = 0;
            try
            {
                var typeface = new Typeface(_crumbPage.FontFamily, FontStyle.Normal, FontWeight.SemiBold);
                foreach (var t in NavSections.Find(section)?.Tabs ?? Array.Empty<NavTab>())
                    widest = Math.Max(widest, new FormattedText(SafeLoc(t.LabelKey, t.Key),
                        System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        typeface, _crumbPage.FontSize, Brushes.White).WidthIncludingTrailingWhitespace);
            }
            catch (Exception ex) { Serilog.Log.Debug("FixCrumbWidth({Section}): {E}", section, ex.Message); }
            _crumbPage.Width = widest > 0 ? Math.Ceiling(widest) + 2 : double.NaN;
        }

        private void BuildPills(string section)
        {
            CloseConfirm();
            _pillRow.Children.Clear();
            _bigHost.Children.Clear();
            _pills.Clear();
            CloseConfirm();
            _activePill = null;
            _activeFill.Width = 0;
            _activeFill.IsVisible = false;
            var tabs = NavStripTable.Pills(section);
            var hue = Hue(section);
            // The big door takes the free width (and shrinks in it); without one the tray has it.
            bool anyBig = tabs.Any(t => t.Big && CanOpen(t));
            _row.ColumnDefinitions[1].Width = anyBig ? GridLength.Auto : GridLength.Star;
            _row.ColumnDefinitions[2].Width = anyBig ? GridLength.Star : GridLength.Auto;
            // The big door is tall enough to catch snow by itself; the tray beside it takes its share too (ccp-bugs #2017).
            Overlays.SnowEdges.SetLedge(_track, anyBig ? true : null);
            for (int index = 0; index < tabs.Count; index++)
            {
                var tab = tabs[index];
                if (!CanOpen(tab)) continue;
                // WPF :665: the tab's own near-hue paints its outline, hover and the active ring; the
                // active FILL and the label rule stay the section's. The index is WPF's (every pill),
                // so a pill this head hides does not shift its neighbours' colours.
                var tint = NavStripRules.TabTint(section, index, tabs.Count);
                var parts = new PillParts
                {
                    Tab = tab, Tint = tint,
                    RestText = new SolidColorBrush(NavStripRules.RestTextOn(hue, tint)),
                    Outline = NavStripRules.OutlineBrush(tint),
                    ActiveRing = NavStripRules.ActiveRingBrush(tint),
                    Plate = NavStripRules.PlateBrush(tint, tab.Big ? NavStripRules.BigFillAlpha : NavStripRules.RestFillAlpha),
                    Hover = NavStripRules.PlateBrush(tint, tab.Big ? NavStripRules.BigHoverAlpha : NavStripRules.HoverFillAlpha),
                    RestGlyph = new SolidColorBrush(NavStripRules.RestGlyphOn(hue, tint)),
                    ActiveGlyph = new SolidColorBrush(NavStripRules.ActiveGlyphOn(hue, tint)),
                };
                var labelText = SafeLoc(tab.LabelKey, tab.Key);
                var label = new TextBlock
                {
                    Text = labelText, FontSize = NavStripRules.PillFontSize, FontWeight = FontWeight.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center, Foreground = parts.RestText,
                };
                if (tab.Big)
                {
                    parts.RestText = new SolidColorBrush(NavStripRules.TextLight);
                    label.FontSize = NavStripRules.BigFontSize;
                }
                var typeface = new Typeface(label.FontFamily, label.FontStyle, FontWeight.ExtraBold, label.FontStretch);
                label.MinWidth = Math.Ceiling(new FormattedText(labelText, System.Globalization.CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight, typeface, label.FontSize, Brushes.White).WidthIncludingTrailingWhitespace) + 1;
                label.TextAlignment = TextAlignment.Center;
                var content = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                // The leading glyph (wave 3, WPF :626): the tab's Fluent icon in its own tint; a
                // tab with no icon draws none. Decorative: the pill's name is the label.
                if (tab.Big)
                {
                    parts.Sign = new Features.NeonChip("session", NavStripRules.BigSignSize, NavStripRules.BigSignSize / 2)
                        { Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
                    content.Children.Add(parts.Sign);
                }
                else if (IconMap.ForTab(tab.Key) is { } icon)
                {
                    parts.Glyph = new IconGlyph
                    {
                        Kind = icon.Kind, Variant = icon.Variant, Brand = icon.Brand, Size = NavStripRules.GlyphSize,
                        Foreground = parts.RestGlyph, VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, NavStripRules.GlyphGap, 0),
                        RenderTransformOrigin = RelativePoint.Center, RenderTransform = new RotateTransform(),
                    };
                    content.Children.Add(parts.Glyph);
                }
                content.Children.Add(label);
                // The count badge slot ("5 on"): a dark plate like the tier sign's, so it reads the
                // same on the lit fill and on the tray. Fed by NavStripRules.BadgeText only.
                parts.Count = new TextBlock
                {
                    FontSize = NavStripRules.CountBadgeFontSize, FontWeight = FontWeight.Bold,
                    Foreground = parts.RestGlyph, VerticalAlignment = VerticalAlignment.Center,
                };
                parts.CountPlate = new Border
                {
                    Margin = new Thickness(NavStripRules.BadgeGap, 0, 0, 0), Padding = new Thickness(7, 1, 7, 2),
                    CornerRadius = new CornerRadius(8), Background = BadgePlate,
                    VerticalAlignment = VerticalAlignment.Center, IsVisible = false, Child = parts.Count,
                };
                content.Children.Add(parts.CountPlate);
                PaintBadge(parts);
                bool locked = PillLocked(tab.Tier);
                // Locked stays visible: the tier sign sits in the pill, the click still navigates
                // and the page's own gate explains the lock. Static on chrome.
                // A dark plate under the sign, so a neon tier sign reads the same on the solid hue
                // of the active pill as on the dark track (WPF :720).
                if (locked)
                    content.Children.Add(new Border
                    {
                        Width = NavStripRules.BadgePlateWidth, Height = NavStripRules.BadgePlateHeight,
                        Margin = new Thickness(NavStripRules.BadgeGap, 0, -6, 0), CornerRadius = new CornerRadius(7),
                        Background = BadgePlate, VerticalAlignment = VerticalAlignment.Center,
                        Child = new TierBadge
                        {
                            MotionOverride = false, Tier = tab.Tier, MaxWidthOverride = NavStripRules.BadgeMaxWidth,
                            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                        },
                    });
                // The face: a raised plate in the tab's tint inside a bevelled rim, drawn only when
                // NavStripRules.ShowsFace says so (PaintFace): at rest a pill is icon + label on the
                // tray. The border keeps its thickness while clear, so nothing moves. The 1 px ring
                // around it is the focus ring, so border + ring never grow the pill (WPF :744).
                double rightPad = NavStripRules.PillPadding + (locked ? NavStripRules.BadgePadExtra : 0);
                double height = tab.Big ? NavStripRules.BigHeight : NavStripRules.PillHeight;
                var face = new Border
                {
                    CornerRadius = new CornerRadius(height / 2 - 1),
                    Padding = tab.Big ? new Thickness(6, 0, rightPad + 4, 0) : new Thickness(NavStripRules.PillPadding, 0, rightPad, 0),
                    MinHeight = height - 2,
                    Background = Brushes.Transparent, BorderThickness = new Thickness(NavStripRules.RestFaceThickness),
                    BorderBrush = Brushes.Transparent,
                    // A narrow window makes the big door smaller, it never cuts its words.
                    Child = tab.Big ? new Viewbox { StretchDirection = StretchDirection.DownOnly, VerticalAlignment = VerticalAlignment.Center, Child = content } : content,
                    RenderTransform = parts.FaceShift,   // wave 10: lit = sunk, pressed = down
                };
                if (tab.Big)
                {
                    parts.Gloss = new Border { CornerRadius = new CornerRadius(height / 2 - 1), BorderThickness = new Thickness(1) };
                    parts.Fill = new Border
                    {
                        CornerRadius = new CornerRadius(height / 2 - 1), IsVisible = false, IsHitTestVisible = false,
                        Child = parts.Gloss, RenderTransform = parts.FaceShift,
                    };
                }
                var ring = new Border
                {
                    CornerRadius = new CornerRadius(height / 2), BorderThickness = new Thickness(1),
                    BorderBrush = Brushes.Transparent, Child = parts.Fill == null ? face : new Panel { Children = { parts.Fill, face } },
                    // wave 7: the ring carries the hover lift and grow (WPF RenderTransformOrigin 0.5,0.5)
                    RenderTransformOrigin = RelativePoint.Center,
                    RenderTransform = new TransformGroup { Children = { parts.PressScale, parts.HoverScale, parts.HoverLift } },
                };
                // wave 10: the drop band sits on the sheet under the face (it does not travel).
                parts.Drop = new Border
                {
                    VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false,
                    CornerRadius = new CornerRadius(4), Height = 0,
                };
                // A real named Button (UIA: invokable, AutomationId NavPill_<key>), so the click
                // always reaches it (WPF 56b707252).
                var pill = new Button
                {
                    Name = "NavPill_" + tab.Key, Content = new Panel { Children = { parts.Drop, ring } }, Padding = new Thickness(0),
                    Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                    Cursor = new Cursor(StandardCursorType.Hand), Focusable = true, Tag = tab.Key,
                    ClipToBounds = false, Template = PlainTemplate(),
                };
                ToolTip.SetTip(pill, PillToolTip(section, tab, labelText, locked));
                ToolTip.SetShowDelay(pill, 500);
                global::Avalonia.Automation.AutomationProperties.SetHelpText(pill, CrumbFor(section, labelText));
                global::Avalonia.Automation.AutomationProperties.SetName(pill, labelText);
                global::Avalonia.Automation.AutomationProperties.SetAutomationId(pill, "NavPill_" + tab.Key);
                pill.PointerEntered += (_, _) => FxHover(parts, true, animate: true);
                pill.PointerExited += (_, _) => FxHover(parts, false, animate: true);
                pill.AddHandler(PointerPressedEvent, (_, e) => { if (e.GetCurrentPoint(pill).Properties.IsLeftButtonPressed) DepthPress(parts, true); }, RoutingStrategies.Tunnel);
                pill.AddHandler(PointerReleasedEvent, (_, e) => { if (e.InitialPressMouseButton == MouseButton.Left) DepthPress(parts, false); }, RoutingStrategies.Tunnel);
                pill.PointerCaptureLost += (_, _) => DepthPress(parts, false);
                pill.GotFocus += (_, _) => ring.BorderBrush = FocusRing;
                pill.LostFocus += (_, _) => ring.BorderBrush = Brushes.Transparent;
                pill.Click += (_, e) => { e.Handled = true; PressSquish(parts, false); parts.Pressed = false; Choose(tab, focus: false); };
                // The pill rides in a host that anchors the "opens a window" card. Its help line
                // lives on the strip's one help button (declutter wave 1).
                var host = new Grid { VerticalAlignment = VerticalAlignment.Center, Children = { pill } };
                if (tab.Big)
                {
                    host.HorizontalAlignment = HorizontalAlignment.Left;
                    host.Margin = new Thickness(NavStripRules.BigGap, 0, 8, 0);
                    _bigHost.Children.Add(host);
                }
                else _pillRow.Children.Add(host);
                parts.Pill = pill;
                parts.Ring = ring;
                parts.Face = face;
                parts.Label = label;
                parts.RestPadding = face.Padding;
                _pills.Add(parts);
                DepthSettle(parts, animate: false);
                PillCreated?.Invoke(tab, pill);
            }
        }

        internal static string CrumbFor(string section, string label) =>
            $"{SafeLoc(NavSections.Find(section)?.LabelKey, section)} {SafeLoc("nav_crumb_sep", ">")} {label}";

        /// <summary>WPF PillToolTip: where it leads, what it does (HelpText), then the tier line for a locked page.</summary>
        internal static string PillToolTip(string section, NavTab tab, string label, bool locked)
        {
            var lines = new List<string>
            {
                CrumbFor(section, label),
                HelpText(tab),
            };
            if (locked && tab.Tier == 1) lines.Add(SafeLoc("nav_tag_premium_tip", string.Empty));
            else if (locked && tab.Tier >= 2) lines.Add(SafeLoc("nav_tag_lab_tip", string.Empty));
            return string.Join(Environment.NewLine, lines.Where(l => !string.IsNullOrEmpty(l)));
        }

        private bool IsActive(string key) => string.Equals(_activePill, key, StringComparison.OrdinalIgnoreCase);

        private void Choose(NavTab tab, bool focus)
        {
            // Launchers and windows open something else; the page on screen keeps its pill.
            if (tab.Kind is NavTabKind.Tab or NavTabKind.Zone) SetActive(tab.Key, animate: true);
            if (focus) PillFor(tab.Key)?.Focus();
            if (NavStripTable.AsksBeforeOpening(tab) && !PanelDoorLink.RefusedNow(tab.Key)) { AskBeforeOpening(tab); return; }
            TabRequested?.Invoke(tab);
        }

        private void SetActive(string? key, bool animate)
        {
            _activePill = key;
            bool drawn = key != null && Part(key) != null;
            foreach (var p in _pills)
            {
                bool on = IsActive(p.Tab.Key);
                // WPF SetActive :983: active = ink on the solid hue the fill slides under (the plate
                // steps aside) and a near-white gloss ring in the tint; rest = glyph + label on the
                // tray, no face (PaintFace, from DepthSettle). The heavier lit rim takes its half
                // pixel back from the padding, so nothing moves.
                p.Label.Foreground = on ? _activeText : p.RestText;
                if (p.Glyph != null) p.Glyph.Foreground = on ? p.ActiveGlyph : p.RestGlyph;
                double grow = on ? NavStripRules.ActiveFaceThickness - NavStripRules.RestFaceThickness : 0;
                p.Face.BorderThickness = new Thickness(on ? NavStripRules.ActiveFaceThickness : NavStripRules.RestFaceThickness);
                var pad = p.RestPadding;
                p.Face.Padding = new Thickness(Math.Max(0, pad.Left - grow), pad.Top, Math.Max(0, pad.Right - grow), pad.Bottom);
                // One Tab stop for the strip (ARIA tabs): the active pill, else the first. WPF :991.
                p.Pill.IsTabStop = on || (!drawn && p.Pill == _pills[0].Pill);
                global::Avalonia.Automation.AutomationProperties.SetItemStatus(p.Pill, on ? "selected" : string.Empty);
                DepthSettle(p, animate);
            }
            RefreshHelp();
            PositionFill(animate);
        }

        /// <summary>
        /// A pill's face for its state (declutter wave 1): the lit pill wears its gloss ring over
        /// the sliding fill; a resting pill has no plate and no outline; the pointer or a press
        /// brings the plate and the bevelled outline. Called from DepthSettle, the one place every
        /// state change already passes through.
        /// </summary>
        private void PaintFace(PillParts p)
        {
            bool on = IsActive(p.Tab.Key);
            bool face = NavStripRules.ShowsFace(on, p.Hovered || p.Pill.IsPointerOver, p.Pressed);
            if (p.Big)
            {
                // A button, not a pill on the tray: it keeps its plate at rest and lights in place. Rim, hover,
                // gloss and glow are the tray pills' own (ccp-bugs #2018).
                p.Face.BorderBrush = on ? p.ActiveRing : p.Outline;
                p.Face.Background = on ? Brushes.Transparent : face ? p.Hover : p.Plate;
                p.Fill!.IsVisible = on;
                p.Fill.Background = _accent;
                p.Fill.BoxShadow = on && Level != MotionLevel.Off ? ActiveGlow() : default;
                p.Gloss!.Background = _activePress.Background;
                p.Gloss.BorderBrush = _activePress.BorderBrush;
                return;
            }
            p.Face.BorderBrush = on ? p.ActiveRing : face ? p.Outline : Brushes.Transparent;
            p.Face.Background = on || !face ? Brushes.Transparent : p.Hover;
        }

        private static void PaintBadge(PillParts p)
        {
            if (p.CountPlate == null || p.Count == null) return;
            var text = NavStripRules.BadgeText(p.Tab.Key);
            p.Count.Text = text ?? string.Empty;
            p.CountPlate.IsVisible = text != null;
        }

        /// <summary>NavStripTable.BadgesChanged fires on the caller's thread (a page's count can move
        /// from a service or timer): hop to the UI thread before touching the pills.</summary>
        internal void OnBadgesChanged()
        {
            if (global::Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) RefreshBadges();
            else global::Avalonia.Threading.Dispatcher.UIThread.Post(RefreshBadges);
        }

        /// <summary>Ask the badge provider again for every pill (NavStripTable.NotifyBadgesChanged
        /// lands here on a mounted strip, through <see cref="OnBadgesChanged"/>), then put the fill
        /// back under its pill.</summary>
        internal void RefreshBadges()
        {
            foreach (var p in _pills) PaintBadge(p);
            // The row's LayoutUpdated re-places the fill once the new badge width lands.
            if (_pills.Count > 0) PositionFill(animate: false);
        }

        /// <summary>Test seam: the count badge a pill shows now, or null.</summary>
        internal string? PillBadge(string key) =>
            Part(key) is { CountPlate.IsVisible: true, Count: { } c } ? c.Text : null;

        internal double CrumbTitleSizeForTests => _crumbSectionText.FontSize;
        internal double CrumbPageSizeForTests => _crumbPage.FontSize;

        /// <summary>WPF SlideMs (:123): 180 ms, halved at Reduced, 0 at Off.</summary>
        internal static int SlideMs(MotionLevel level) => level switch
        {
            MotionLevel.Off => 0,
            MotionLevel.Reduced => 90,
            _ => 180,
        };

        private double _fillX = double.NaN, _fillW;

        /// <summary>WPF PositionFill/PlaceFill (:999, :1018): the solid hue slides (cubic ease-out)
        /// under the lit pill and glows softly in the hue (none at Motion Off). Before the first
        /// layout the pill has no bounds; LayoutUpdated places it once they land.</summary>
        private void PositionFill(bool animate, bool onlyIfMoved = false)
        {
            var p = _activePill == null ? null : Part(_activePill);
            if (p == null || p.Big) { _activeFill.IsVisible = false; _fillX = double.NaN; return; }
            // The pill sits in its help host (SectionTabStrip.Help.cs), so the row offset is the host's.
            var b = (p.Pill.Parent as Control ?? p.Pill).Bounds;
            if (b.Width <= 0) return;
            if (onlyIfMoved && b.X == _fillX && b.Width == _fillW && _activeFill.IsVisible) return;
            var level = Level;
            int ms = animate && _activeFill.IsVisible && _activeFill.Width > 0 ? SlideMs(level) : 0;
            if (ms > 0)
            {
                var d = TimeSpan.FromMilliseconds(ms);
                _activeFill.Transitions = new global::Avalonia.Animation.Transitions
                {
                    new global::Avalonia.Animation.DoubleTransition { Property = WidthProperty, Duration = d, Easing = new global::Avalonia.Animation.Easings.CubicEaseOut() },
                    new global::Avalonia.Animation.ThicknessTransition { Property = MarginProperty, Duration = d, Easing = new global::Avalonia.Animation.Easings.CubicEaseOut() },
                };
            }
            else _activeFill.Transitions = null;
            _fillX = b.X;
            _fillW = b.Width;
            _activeFill.IsVisible = true;
            _activeFill.Height = b.Height;
            _activeFill.Margin = new Thickness(b.X, 0, 0, 0);
            _activeFill.Width = b.Width;
            _activeFill.BoxShadow = level == MotionLevel.Off
                ? default
                : ActiveGlow();
        }

        private BoxShadows ActiveGlow() =>
            new(new BoxShadow { Blur = NavStripRules.ActiveGlowBlur, Color = NavStripRules.WithAlpha(_hue, NavStripRules.ActiveGlowOpacity) });

        /// <summary>WPF PillRow_PreviewKeyDown: Enter/Space choose, Left/Right wrap, Home/End jump.
        /// Pages activate as focus moves; launchers and windows only take focus.</summary>
        private void PillRow_KeyDown(object? sender, KeyEventArgs e)
        {
            if (_pills.Count == 0) return;
            int current = _pills.FindIndex(p => p.Pill.IsFocused);
            if (current < 0) current = _pills.FindIndex(p => IsActive(p.Tab.Key));
            if (e.Key is Key.Enter or Key.Space)
            {
                if (current >= 0) Choose(_pills[current].Tab, focus: true);
                e.Handled = true;
                return;
            }
            int next = NavStripTable.MoveIndex(current, _pills.Count, e.Key.ToString());
            if (next < 0) return;
            e.Handled = true;
            var target = _pills[next];
            if (target.Tab.Kind is NavTabKind.Tab or NavTabKind.Zone) Choose(target.Tab, focus: true);
            else target.Pill.Focus();
        }

        // A button that draws only its content (the face is the paint).
        private static FuncControlTemplate<Button> PlainTemplate() => new((b, _) => new ContentPresenter
        {
            Name = "PART_ContentPresenter",
            Background = Brushes.Transparent, ClipToBounds = false,   // the lit big door's glow reaches past it
            [!ContentPresenter.ContentProperty] = b[!ContentControl.ContentProperty],
            [!ContentPresenter.PaddingProperty] = b[!TemplatedControl.PaddingProperty],
        });

        private static string SafeLoc(string? key, string fallback)
        {
            if (string.IsNullOrEmpty(key)) return fallback;
            var s = Loc.Get(key);
            return string.IsNullOrEmpty(s) || s == key ? fallback : s;
        }
    }
}
