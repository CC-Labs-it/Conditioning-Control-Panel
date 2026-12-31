using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Controls
{
    /// <summary>
    /// Rich, interactive help for an existing "?" button. The card is built from the shared Core
    /// <see cref="HelpContent"/> rather than keeping a second catalogue in the head.
    ///
    /// <para>As in WPF, a drawn help loop wins; a topic with only a clip shows a muted looping
    /// <see cref="Views.Controls.InlineLoopVideo"/> poster instead.</para>
    ///
    /// <para>Hover opens after a short delay and keeps the card alive while the pointer crosses the
    /// gap into it. A click pins it; clicking again, pressing Escape, clicking away, deactivation,
    /// and detach all close it. Only one attached card may be open at a time.</para>
    /// </summary>
    public sealed class HelpPopover
    {
        private const int OpenDelayMs = 100;
        private const int CloseGraceMs = 250;
        private const double CardMaxWidth = 380;
        private const double BodyMaxWidth = 360;
        private const double CardMaxHeight = 560;

        private static HelpPopover? _active;

        private static readonly AttachedProperty<HelpPopover?> InstanceProperty =
            AvaloniaProperty.RegisterAttached<Button, HelpPopover?>(
                "Instance", typeof(HelpPopover));

        private readonly Button _button;
        private readonly HelpContent _content;
        private readonly IconEntry? _headerIcon;
        private readonly Popup _popup;
        private readonly DispatcherTimer _openTimer;
        private readonly DispatcherTimer _closeTimer;
        private Control? _popupRoot;
        private Window? _hostWindow;
        private bool _pinned;
        private bool _detached;
        // WPF HelpPopover.cs:66-69, :103: the feature's V2 (its Super effect), when it has one. The title row
        // gets a gold "See V2" pill that swaps the card to the V2's own loop and words, and back.
        private readonly Services.Super.SuperEffect? _v2;
        private bool _showV2;
        private static readonly IconEntry V2Star = new(IconKind.Star, IconVariant.Filled, IconBrushes.Gold);
        private static readonly IBrush V2Gold = new global::Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.FromRgb(0xFF, 0xCF, 0x6B));
        private static readonly IBrush V2PillRest = new global::Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xCF, 0x6B));
        private static readonly IBrush V2PillHot = new global::Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.FromArgb(0x4D, 0xFF, 0xCF, 0x6B));

        private HelpPopover(Button button, HelpContent content, IconEntry? headerIcon)
        {
            _button = button;
            _content = content;
            _headerIcon = headerIcon;
            _v2 = Super.SuperDoor.ForHelp(content.SectionId);
            _popup = new FadePopup   // WPF PopupAnimation Fade runs both ways: the close fades too
            {
                PlacementTarget = button,
                // WPF PlacementMode.Right (+10): right of the "?", flipped to its left when the right has
                // no room, and the card never covers its own button (WPF's popup window may run past the
                // panel; this card lives in the window's overlay layer, whose default positioner SLID it
                // over the button when neither side fit). PlaceBesideButton keeps the side rule and
                // narrows the card instead of sliding it.
                Placement = PlacementMode.Custom,
                CustomPopupPlacementCallback = PlaceBesideButton,
                IsLightDismissEnabled = false,
                Focusable = false,
                ShouldUseOverlayLayer = true,
            };
            PopupOpenFx.SetAnimation(_popup, PopupOpenFx.Motion.Fade);   // WPF PopupAnimation.Fade (HelpPopover.cs:111)
            _popup.Closed += OnPopupClosed;
            ((ISetLogicalParent)_popup).SetParent(_button);

            _openTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(OpenDelayMs),
            };
            _openTimer.Tick += OnOpenTimerTick;
            _closeTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(CloseGraceMs),
            };
            _closeTimer.Tick += OnCloseTimerTick;

            _button.PointerEntered += OnButtonPointerEntered;
            _button.PointerExited += OnButtonPointerExited;
            _button.Click += OnButtonClick;
            _button.Unloaded += OnButtonUnloaded;

            // The styled button draws the glyph, while automation gets the real topic and body.
            AutomationProperties.SetName(_button, content.Title ?? "Help");
            AutomationProperties.SetHelpText(_button, content.WhatItDoes ?? string.Empty);
        }

        /// <summary>Attaches a popover to <paramref name="button"/>, replacing any old attachment.</summary>
        public static void Attach(Button button, HelpContent content, IconEntry? headerIcon = null)
        {
            if (button is null || content is null) return;
            Clear(button);
            button.SetValue(InstanceProperty, new HelpPopover(button, content, headerIcon));
        }

        /// <summary>Detaches the popover and all of its input/timer handlers.</summary>
        public static void Clear(Button button)
        {
            if (button?.GetValue(InstanceProperty) is not HelpPopover existing) return;
            existing.Detach();
            button.ClearValue(InstanceProperty);
        }

        /// <summary>Closes the one currently open card, if any.</summary>
        public static void CloseActive() => _active?.Close();

        /// <summary>Gap between the "?" and the card (WPF HorizontalOffset = 10).</summary>
        internal const double CardGap = 10;

        /// <summary>
        /// The side the card takes: WPF's PlacementMode.Right puts it right of the button, top edges
        /// aligned, and flips it to the left when the right has no room. When neither side holds the
        /// whole card it takes the roomier side and is narrowed to fit there (<c>narrow</c>); it is never
        /// slid across the button.
        /// </summary>
        internal static (bool left, bool narrow) ChooseSide(double roomRight, double roomLeft, double cardWidth)
        {
            if (cardWidth <= roomRight) return (false, false);
            if (cardWidth <= roomLeft) return (true, false);
            return (roomLeft > roomRight, true);
        }

        /// <summary>Room right and left of <paramref name="target"/> inside its window, less the gap.</summary>
        private static (double right, double left) RoomBeside(Visual target)
        {
            if (TopLevel.GetTopLevel(target) is { } top && target.TranslatePoint(new Point(0, 0), top) is { } origin)
                return (top.ClientSize.Width - (origin.X + target.Bounds.Width) - CardGap, origin.X - CardGap);
            return (double.PositiveInfinity, 0);
        }

        private static void PlaceBesideButton(CustomPopupPlacement p)
        {
            var (roomRight, roomLeft) = RoomBeside(p.Target);
            var (left, _) = ChooseSide(roomRight, roomLeft, p.PopupSize.Width);
            p.Anchor = left ? PopupAnchor.TopLeft : PopupAnchor.TopRight;
            p.Gravity = left ? PopupGravity.BottomLeft : PopupGravity.BottomRight;
            p.Offset = new Point(left ? -CardGap : CardGap, 0);
            // Vertically it may move to stay on screen (WPF keeps a popup on screen too); horizontally
            // it never moves (the overlay layer would slide it over the "?"): FitToRoom narrowed it first.
            p.ConstraintAdjustment = PopupPositionerConstraintAdjustment.SlideY | PopupPositionerConstraintAdjustment.ResizeY;
        }

        /// <summary>Before opening: when neither side holds the whole card, cap its width to the roomier
        /// side, so the side rule above places it there without crossing the button.</summary>
        private void FitToRoom()
        {
            if (_popupRoot is null) return;
            var (roomRight, roomLeft) = RoomBeside(_button);
            var full = CardMaxWidth + 24;   // the card plus the root's 12 px hover ring on each side
            var (_, narrow) = ChooseSide(roomRight, roomLeft, full);
            // One pixel under the room: layout rounding may measure the capped card a pixel wider.
            _popupRoot.MaxWidth = narrow ? Math.Max(0, Math.Floor(Math.Max(roomRight, roomLeft)) - 1) : double.PositiveInfinity;
        }

        internal static bool IsAttached(Button button) => button?.GetValue(InstanceProperty) is HelpPopover;

        internal static string? SectionOf(Button button) =>
            button?.GetValue(InstanceProperty) is HelpPopover popover ? popover._content.SectionId : null;

        internal static bool IsOpen(Button button) =>
            button?.GetValue(InstanceProperty) is HelpPopover popover && FadePopup.IsUp(popover._popup);

        internal static bool IsPinned(Button button) =>
            button?.GetValue(InstanceProperty) is HelpPopover popover && popover._pinned;

        internal static Control? PopupContent(Button button) =>
            button?.GetValue(InstanceProperty) is HelpPopover popover ? popover._popupRoot : null;

        /// <summary>True while the card shows the feature's V2 help instead of its own (tests).</summary>
        internal static bool ShowsV2(Button button) =>
            button?.GetValue(InstanceProperty) is HelpPopover popover && popover._showV2;

        private void OnButtonPointerEntered(object? sender, PointerEventArgs e)
        {
            _closeTimer.Stop();
            if (_pinned || FadePopup.IsUp(_popup) || _detached) return;
            _openTimer.Start();
        }

        private void OnButtonPointerExited(object? sender, PointerEventArgs e)
        {
            _openTimer.Stop();
            if (!_pinned && FadePopup.IsUp(_popup)) _closeTimer.Start();
        }

        private void OnPopupPointerEntered(object? sender, PointerEventArgs e)
        {
            _openTimer.Stop();
            _closeTimer.Stop();
        }

        private void OnPopupPointerExited(object? sender, PointerEventArgs e)
        {
            if (!_pinned) _closeTimer.Start();
        }

        private void OnOpenTimerTick(object? sender, EventArgs e)
        {
            _openTimer.Stop();
            if (!_detached && _button.IsPointerOver) Open();
        }

        private void OnCloseTimerTick(object? sender, EventArgs e)
        {
            _closeTimer.Stop();
            if (!_pinned) Close();
        }

        private void OnButtonClick(object? sender, RoutedEventArgs e)
        {
            if (_pinned)
            {
                Close();
                return;
            }

            _openTimer.Stop();
            _closeTimer.Stop();
            _pinned = true;
            Open();
        }

        private void Open()
        {
            if (_detached || TopLevel.GetTopLevel(_button) is null) return;

            if (_active is not null && !ReferenceEquals(_active, this))
                _active.Close();
            _active = this;

            EnsureContent();
            SubscribeHostWatchers();
            if (FadePopup.IsUp(_popup)) return;
            FitToRoom();

            try
            {
                _popup.IsOpen = true;
            }
            catch (Exception ex)
            {
                Log.Debug("HelpPopover open failed: {Error}", ex.Message);
                Close();
            }
        }

        private void Close()
        {
            _openTimer.Stop();
            _closeTimer.Stop();
            _pinned = false;

            try
            {
                if (FadePopup.IsUp(_popup)) _popup.IsOpen = false;
            }
            catch (Exception ex)
            {
                Log.Debug("HelpPopover close failed: {Error}", ex.Message);
            }
            finally
            {
                UnsubscribeHostWatchers();
                if (ReferenceEquals(_active, this)) _active = null;
            }
        }

        private void OnPopupClosed(object? sender, EventArgs e)
        {
            // The open timer is left running: Closed also fires when a close fade ends, and a hover that came back
            // during the fade has just started it (the tick re-checks the hover). Close() stops it for a real close.
            _closeTimer.Stop();
            _pinned = false;
            UnsubscribeHostWatchers();
            if (ReferenceEquals(_active, this)) _active = null;
        }

        private void SubscribeHostWatchers()
        {
            if (_hostWindow is not null) return;
            _hostWindow = TopLevel.GetTopLevel(_button) as Window;
            if (_hostWindow is null) return;

            _hostWindow.Deactivated += OnHostDeactivated;
            _hostWindow.PropertyChanged += OnHostPropertyChanged;
            _hostWindow.AddHandler(InputElement.PointerPressedEvent,
                OnHostPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
            _hostWindow.AddHandler(InputElement.KeyDownEvent,
                OnHostKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        }

        private void UnsubscribeHostWatchers()
        {
            if (_hostWindow is null) return;

            _hostWindow.Deactivated -= OnHostDeactivated;
            _hostWindow.PropertyChanged -= OnHostPropertyChanged;
            _hostWindow.RemoveHandler(InputElement.PointerPressedEvent, OnHostPointerPressed);
            _hostWindow.RemoveHandler(InputElement.KeyDownEvent, OnHostKeyDown);
            _hostWindow = null;
        }

        private void OnHostDeactivated(object? sender, EventArgs e) => Close();

        private void OnHostPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Window.WindowStateProperty &&
                _hostWindow?.WindowState != WindowState.Normal)
                Close();
        }

        private void OnHostKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) Close();
        }

        private void OnHostPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (e.Source is not Visual source) { Close(); return; }
            if (ReferenceEquals(source, _button) || _button.IsVisualAncestorOf(source) ||
                (_popupRoot is Visual root && (ReferenceEquals(root, source) || root.IsVisualAncestorOf(source))))
                return;
            Close();
        }

        private void OnButtonUnloaded(object? sender, RoutedEventArgs e) => Close();

        private void EnsureContent()
        {
            if (_popupRoot is not null) return;

            // The transparent ring gives the pointer room to cross the placement gap and keeps
            // the close timer from racing a normal hand movement into the card.
            var root = new Border
            {
                Background = Brushes.Transparent,
                Padding = new Thickness(12),
                Child = BuildCard(),
            };
            root.PointerEntered += OnPopupPointerEntered;
            root.PointerExited += OnPopupPointerExited;

            _popupRoot = root;
            _popup.Child = root;
        }

        /// <summary>The card itself (the loop or clip, the title row, the words) for the topic shown now. The pill
        /// swaps only this, inside the same popup root, so an open card changes in place.</summary>
        private Border BuildCard()
        {
            var pink = Brush("PinkBrush", Color.FromRgb(0xFF, 0x69, 0xB4));
            var body = new StackPanel { MaxWidth = BodyMaxWidth };
            // WPF :143: the V2's own card (loop, name, what it does) while the pill has swapped to it.
            var shown = _showV2 && _v2 is { } fx ? Super.SuperDoor.Help(fx) : _content;
            var shownIcon = _showV2 && _v2 is not null ? V2Star : _headerIcon;
            if (HelpLoops.HelpLoopRegistry.TryGet(shown.SectionId, out var scene))
                body.Children.Add(BuildLoop(scene, pink));
            else if (shown.HasClip)
                body.Children.Add(BuildVideoPoster(shown, pink));

            var header = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x32)),   // WPF HelpTooltipBuilder.cs:82 literal
                Padding = new Thickness(12, 10),
                CornerRadius = new CornerRadius(8, 8, 0, 0),
            };
            var headerRow = new StackPanel { Orientation = Orientation.Horizontal };
            Control headerIcon = shownIcon is { } icon
                ? IconGlyph.Of(icon, null, 18)
                : new TextBlock
            {
                Text = shown.Icon ?? "?",
                FontSize = 18,
                VerticalAlignment = VerticalAlignment.Center,
            };
            headerIcon.Margin = new Thickness(0, 0, 10, 0);
            headerRow.Children.Add(headerIcon);
            headerRow.Children.Add(new TextBlock
            {
                Text = shown.Title ?? string.Empty,
                Foreground = pink,
                FontSize = 14,
                FontWeight = FontWeight.Bold,
                VerticalAlignment = VerticalAlignment.Center,
            });
            // WPF HelpTooltipBuilder.BuildPanel: the pill docks at the right of the title row.
            if (BuildV2Switch() is { } pill)
            {
                DockPanel.SetDock(pill, Dock.Right);
                header.Child = new DockPanel { LastChildFill = true, Children = { pill, headerRow } };
            }
            else header.Child = headerRow;
            body.Children.Add(header);

            var what = new StackPanel { Margin = new Thickness(12, 12, 12, 8) };
            what.Children.Add(Heading("help_heading_what_it_does", pink));
            what.Children.Add(Marked(shown.WhatItDoes, pink, new TextBlock
            {
                Foreground = new SolidColorBrush(Color.FromRgb(0xD0, 0xD0, 0xD0)),   // WPF :128
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 18,
            }));
            body.Children.Add(what);

            if (shown.HasTips)
            {
                var tips = new StackPanel { Margin = new Thickness(12, 0, 12, 8) };
                var tipsGold = new SolidColorBrush(Color.FromRgb(0xFF, 0xD7, 0x00));
                var tipsHeading = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                };
                tipsHeading.Children.Add(new IconGlyph
                {
                    Kind = IconKind.Lightbulb,
                    Foreground = tipsGold,
                    Size = 11,
                    Margin = new Thickness(0, 0, 4, 4),
                });
                tipsHeading.Children.Add(Heading("help_heading_tips", tipsGold));
                tips.Children.Add(tipsHeading);
                foreach (var tip in shown.Tips ?? new())
                {
                    // A DockPanel, not a horizontal StackPanel: a card narrowed by FitToRoom still wraps its tips.
                    var row = new DockPanel
                    {
                        Margin = new Thickness(0, 2, 0, 0),
                    };
                    row.Children.Add(new TextBlock
                    {
                        Text = "•",
                        Foreground = new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x90)),   // WPF :153
                        FontSize = 12,
                        Margin = new Thickness(0, 0, 6, 0),
                    });
                    row.Children.Add(Marked(tip, pink, new TextBlock
                    {
                        Foreground = new SolidColorBrush(Color.FromRgb(0xB0, 0xB0, 0xB0)),   // WPF :159
                        FontSize = 11,
                        TextWrapping = TextWrapping.Wrap,
                        MaxWidth = 310,
                        HorizontalAlignment = HorizontalAlignment.Left,
                    }));
                    tips.Children.Add(row);
                }
                body.Children.Add(tips);
            }

            if (shown.HasHowItWorks)
            {
                // WPF :185-199: the heading #909090 at 10, its body #888888.
                var howForeground = new SolidColorBrush(Color.FromRgb(0x90, 0x90, 0x90));
                var how = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(0x15, 0xFF, 0xFF, 0xFF)),
                    Margin = new Thickness(12, 4, 12, 12),
                    Padding = new Thickness(10),
                    CornerRadius = new CornerRadius(6),
                };
                var howBody = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                };
                howBody.Children.Add(new IconGlyph
                {
                    Kind = IconKind.Settings,
                    Foreground = howForeground,
                    Size = 10,
                    Margin = new Thickness(0, 0, 4, 4),
                });
                howBody.Children.Add(Heading("help_heading_how_it_works", howForeground, 10));
                var howContent = new StackPanel();
                howContent.Children.Add(howBody);
                howContent.Children.Add(Marked(shown.HowItWorks, pink, new TextBlock
                {
                    Foreground = new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0x88)),
                    FontSize = 10,
                    TextWrapping = TextWrapping.Wrap,
                    LineHeight = 14,
                    FontStyle = FontStyle.Italic,
                }));
                how.Child = howContent;
                body.Children.Add(how);
            }

            return new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xF0, 0x25, 0x25, 0x42)),
                BorderBrush = pink,
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(10),
                MaxWidth = CardMaxWidth,
                Effect = new DropShadowEffect
                {
                    Color = Color.FromRgb(0xFF, 0x69, 0xB4),
                    BlurRadius = 10,
                    OffsetX = 0,
                    OffsetY = 0,
                    Opacity = 0.15,
                },
                Child = new ScrollViewer
                {
                    Content = body,
                    Focusable = false,
                    MaxHeight = CardMaxHeight,
                    // Disabled, not Hidden: a card narrowed by FitToRoom wraps its text instead of cutting it off.
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                },
            };
        }

        /// <summary>
        /// WPF HelpPopover.BuildV2Switch (:188-230, owner 2026-11-15): the gold pill at the right of the title row,
        /// "See V2" (or "Back to classic" while the V2 shows), with the supporters line under it for an account the
        /// V2 is locked to. Pressing it swaps the card and pins it. Null when the topic has no V2. The star is the
        /// head's own vector (no symbol font needed on Linux).
        /// </summary>
        private Control? BuildV2Switch()
        {
            if (_v2 is not { } effect) return null;
            var line = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            line.Children.Add(new IconGlyph
            {
                Kind = IconKind.Star, Variant = IconVariant.Filled, Size = 11, Foreground = V2Gold,
                Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center,
            });
            line.Children.Add(new TextBlock
            {
                Text = Loc.Get(_showV2 ? "help_see_classic" : "help_see_v2"), Foreground = V2Gold, FontSize = 11.5,
                FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            });
            var stack = new StackPanel { Children = { line } };
            bool unlocked;
            try { unlocked = Services.Super.SuperAccess.IsUnlocked(effect); } catch { unlocked = true; }
            if (!_showV2 && !unlocked)
                stack.Children.Add(new TextBlock
                {
                    Text = Loc.Get("super_for_supporters"), Foreground = V2Gold, Opacity = 0.75, FontSize = 9.5,
                    HorizontalAlignment = HorizontalAlignment.Center,
                });
            var pill = new Border
            {
                Name = "HelpV2Pill",
                Child = stack, Cursor = new Cursor(StandardCursorType.Hand), CornerRadius = new CornerRadius(8),
                Padding = new Thickness(9, 3, 9, 4), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                BorderBrush = V2Gold, BorderThickness = new Thickness(1), Background = V2PillRest,
            };
            pill.PointerEntered += (_, _) => pill.Background = V2PillHot;
            pill.PointerExited += (_, _) => pill.Background = V2PillRest;
            pill.PointerReleased += (_, e) =>
            {
                e.Handled = true;
                SwapV2();
            };
            return pill;
        }

        /// <summary>The pill was pressed: show the other card, pinned, so a card being read stays up until it is
        /// clicked away (WPF :219-228).</summary>
        internal void SwapV2()
        {
            if (_v2 is null || _detached) return;
            _showV2 = !_showV2;
            _pinned = true;
            _closeTimer.Stop();
            if (_popupRoot is Border root) root.Child = BuildCard();
            else EnsureContent();
        }

        /// <summary>Presses the "See V2" pill of the card attached to <paramref name="button"/> (tests).</summary>
        internal static void PressV2(Button button)
        {
            if (button?.GetValue(InstanceProperty) is HelpPopover popover) popover.SwapV2();
        }

        /// <summary>WPF HelpPopover.BuildLoop: the drawn loop in a pink-rimmed frame, its step chips
        /// under it. It plays only while the card is open (closing detaches it from the tree).</summary>
        private static Control BuildLoop(HelpLoops.HelpLoopScene scene, IBrush pink)
        {
            var view = new HelpLoops.HelpLoopView(scene) { Name = "HelpLoop" };
            var panel = new StackPanel();
            panel.Children.Add(new Border
            {
                Margin = new Thickness(12, 12, 12, 0),
                CornerRadius = new CornerRadius(8),
                BorderBrush = pink,
                BorderThickness = new Thickness(1),
                Background = new SolidColorBrush(Color.FromRgb(0x0b, 0x09, 0x14)),
                Child = view,
            });
            panel.Children.Add(new HelpLoops.HelpLoopSteps(view, pink));
            return panel;
        }

        /// <summary>WPF HelpPopover.BuildVideoPoster (:201): the muted looping clip in a rounded
        /// pink-rimmed poster with its localized caption. The surface plays while the card is open
        /// and frees its player when closing detaches it.</summary>
        private Control BuildVideoPoster(HelpContent shown, IBrush pink)
        {
            var clip = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                "Resources", "tutorial_videos", shown.ClipFile!);
            var overlay = new Grid();
            overlay.Children.Add(new Views.Controls.InlineLoopVideo(clip) { Name = "HelpInlineVideo" });
            if (!string.IsNullOrWhiteSpace(shown.CaptionKey))
            {
                var caption = new TextBlock
                {
                    Foreground = Brush("TextLightBrush", Colors.White),
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                };
                caption.Bind(TextBlock.TextProperty, new Binding($"[{shown.CaptionKey}]")
                {
                    Source = LocalizationManager.Instance,
                    Mode = BindingMode.OneWay,
                });
                overlay.Children.Add(new Border
                {
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Padding = new Thickness(10, 6),
                    Background = new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)),
                    Child = caption,
                });
            }
            return new Border
            {
                Height = 184,
                Margin = new Thickness(12, 12, 12, 0),
                CornerRadius = new CornerRadius(8),
                BorderBrush = pink,
                BorderThickness = new Thickness(1),
                Background = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x20)),
                ClipToBounds = true,
                Child = overlay,
            };
        }

        /// <summary>WPF HelpTooltipBuilder.Marked (:44): <c>**word**</c> becomes a SemiBold run in the
        /// accent; the rest stays plain body copy. The split is Core's <see cref="Services.UI.HelpMarkup"/>.</summary>
        private static TextBlock Marked(string? text, IBrush accent, TextBlock block)
        {
            block.Inlines ??= new InlineCollection();
            foreach (var (piece, emphasis) in Services.UI.HelpMarkup.Split(text))
            {
                var run = new Run(piece);
                if (emphasis)
                {
                    run.FontWeight = FontWeight.SemiBold;
                    run.Foreground = accent;
                }
                block.Inlines.Add(run);
            }
            return block;
        }

        private static TextBlock Heading(string key, IBrush foreground, double size = 11)
        {
            var heading = new TextBlock
            {
                Foreground = foreground,
                FontSize = size,
                FontWeight = FontWeight.Bold,
                Margin = new Thickness(0, 0, 0, 4),
            };
            heading.Bind(TextBlock.TextProperty, new Binding($"[{key}]")
            {
                Source = LocalizationManager.Instance,
                Mode = BindingMode.OneWay,
            });
            return heading;
        }

        private IBrush Brush(string key, Color fallback)
        {
            if (_button.TryFindResource(key, out var value) && value is IBrush brush)
                return brush;
            if (Application.Current?.TryFindResource(key, out value) == true && value is IBrush appBrush)
                return appBrush;
            return new SolidColorBrush(fallback);
        }

        private void Detach()
        {
            if (_detached) return;
            _detached = true;
            Close();

            _popup.Closed -= OnPopupClosed;
            _openTimer.Tick -= OnOpenTimerTick;
            _closeTimer.Tick -= OnCloseTimerTick;
            _button.PointerEntered -= OnButtonPointerEntered;
            _button.PointerExited -= OnButtonPointerExited;
            _button.Click -= OnButtonClick;
            _button.Unloaded -= OnButtonUnloaded;

            if (_popupRoot is not null)
            {
                _popupRoot.PointerEntered -= OnPopupPointerEntered;
                _popupRoot.PointerExited -= OnPopupPointerExited;
            }
            _popup.Child = null;
            _popup.PlacementTarget = null;
            ((ISetLogicalParent)_popup).SetParent(null);
            _popupRoot = null;
        }
    }
}
