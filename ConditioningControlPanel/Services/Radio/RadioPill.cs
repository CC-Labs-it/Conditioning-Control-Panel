using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Season;

namespace ConditioningControlPanel.Services.Radio
{
    /// <summary>
    /// The radio pill in the panel title bar (owner-approved mockup, 2026-12-01): mute first and pink, play/pause, next,
    /// now-playing title + playlist tag + caret. The caret opens the list: playlist chips (the mod's one marked "your mod"),
    /// volume, track list. Code-only on purpose (no XAML namescope); every press marks the mouse event handled so the
    /// title bar never starts a window drag from it.
    /// </summary>
    public sealed class RadioPill : Border
    {
        private static readonly Brush Ink = Frozen("#F6EFFF"), Muted = Frozen("#B9A8D8"), Pink = Frozen("#FF5FAE"),
            PinkInk = Frozen("#2A0B1D"), Gold = Frozen("#FFD36B"), Mint = Frozen("#7FF0C8"), Ice = Frozen("#CFE6FF"),
            Knob = Frozen("#3A2860"), KnobHover = Frozen("#4C3580"), Edge = Frozen("#6A4A9C"), RowHover = Frozen("#2C1F48"),
            ListBg = Frozen("#F21B1230"), ChipEdge = Frozen("#4C3580"), IceInk = Frozen("#14213A");

        private readonly RadioService _radio = RadioService.Instance;
        private readonly Border _mute, _play, _next, _now;
        private readonly TextBlock _muteGlyph, _playGlyph, _title, _tag;
        private readonly Rectangle[] _eq = new Rectangle[3];
        private readonly Popup _popup;
        private readonly WrapPanel _chips = new() { Orientation = Orientation.Horizontal };
        private readonly StackPanel _tracks = new();
        private readonly TextBlock _autoNote;
        private readonly Slider _volume;
        private bool _wired;

        public RadioPill()
        {
            Background = new LinearGradientBrush(Rgb(0x2A, 0x1B, 0x44), Rgb(0x1E, 0x14, 0x33), 90);
            BorderBrush = Edge;
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(14);
            Height = 28;
            Padding = new Thickness(3, 0, 6, 0);
            VerticalAlignment = VerticalAlignment.Center;
            Margin = new Thickness(0, 0, 8, 0);

            _muteGlyph = Glyph("");
            _mute = Round(_muteGlyph, Pink, () => WinterAudio.Muted = !WinterAudio.Muted);
            _playGlyph = Glyph("");
            _play = Round(_playGlyph, Knob, () => _radio.TogglePlay());
            _next = Round(Glyph(""), Knob, () => _radio.Next());
            _next.ToolTip = Loc.Get("radio_next_tip");

            var eq = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0), Height = 12 };
            for (int i = 0; i < 3; i++)
            {
                _eq[i] = new Rectangle { Width = 3, Height = 4, Fill = Mint, RadiusX = 1, RadiusY = 1, Margin = new Thickness(0, 0, 1.5, 0), VerticalAlignment = VerticalAlignment.Bottom };
                eq.Children.Add(_eq[i]);
            }
            _title = new TextBlock { Foreground = Ink, FontSize = 12, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 150, VerticalAlignment = VerticalAlignment.Center };
            _tag = new TextBlock { Foreground = Gold, FontSize = 10, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
            var tagBox = new Border { Background = Knob, CornerRadius = new CornerRadius(8), Padding = new Thickness(7, 1, 7, 2), Margin = new Thickness(6, 0, 4, 0), Child = _tag, VerticalAlignment = VerticalAlignment.Center };
            var caret = Glyph(""); caret.FontSize = 9; caret.Foreground = Muted;
            var nowRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            nowRow.Children.Add(eq); nowRow.Children.Add(_title); nowRow.Children.Add(tagBox); nowRow.Children.Add(caret);
            _now = new Border { Background = Brushes.Transparent, Padding = new Thickness(4, 0, 0, 0), Child = nowRow, Cursor = Cursors.Hand, ToolTip = Loc.Get("radio_open_tip") };
            _now.MouseLeftButtonDown += (_, e) => { e.Handled = true; TogglePopup(); };

            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(_mute); row.Children.Add(_play); row.Children.Add(_next); row.Children.Add(_now);
            Child = row;

            // ---- the list ----
            var volIcon = Glyph(""); volIcon.Foreground = Muted; volIcon.Margin = new Thickness(0, 0, 8, 0);
            _volume = new Slider { Minimum = 0, Maximum = 100, Width = 130, VerticalAlignment = VerticalAlignment.Center, IsMoveToPointEnabled = true, ToolTip = Loc.Get("radio_volume") };
            if (Application.Current?.TryFindResource("PinkSlider") is Style ps) _volume.Style = ps;
            AutomationPropertiesName(_volume, Loc.Get("radio_volume"));
            _volume.ValueChanged += (_, e) => { if (_wired) _radio.SetVolume(e.NewValue / 100.0); };
            _volume.PreviewMouseLeftButtonUp += (_, _) => _radio.SaveVolume();
            _volume.LostKeyboardFocus += (_, _) => _radio.SaveVolume();
            _autoNote = new TextBlock { Foreground = Muted, FontSize = 11, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            var volRow = new DockPanel { Margin = new Thickness(0, 8, 0, 8) };
            volRow.Children.Add(volIcon); volRow.Children.Add(_volume); volRow.Children.Add(_autoNote);

            var scroll = new ScrollViewer { Content = _tracks, MaxHeight = 280, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            var listBody = new StackPanel();
            listBody.Children.Add(_chips); listBody.Children.Add(volRow); listBody.Children.Add(scroll);
            var listCard = new Border
            {
                Background = ListBg, BorderBrush = Edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
                Padding = new Thickness(10), Width = 360, Child = listBody, Margin = new Thickness(0, 4, 0, 0),
            };
            listCard.MouseLeftButtonDown += (_, e) => e.Handled = true;
            _popup = new Popup
            {
                // StaysOpen=true (house rule for popups): in the title bar a StaysOpen=false list lost capture to the
                // window chrome and closed itself right after opening (owner, 2026-12-01). We close it ourselves:
                // a second press on the caret, a press anywhere else in the window, or the window losing focus.
                Child = listCard, PlacementTarget = this, Placement = PlacementMode.Bottom, StaysOpen = true,
                AllowsTransparency = true, PopupAnimation = Services.MotionFx.AllowTransitions ? PopupAnimation.Fade : PopupAnimation.None,
            };
            _popup.Opened += (_, _) => { RenderList(); DropTopmost(); HookOutside(true); };
            _popup.Closed += (_, _) => HookOutside(false);

            MouseLeftButtonDown += (_, e) => e.Handled = true;   // never a title-bar drag from the pill
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        /// <summary>A Popup is born topmost; the radio list must not sit over the player's other apps.</summary>
        private void DropTopmost()
        {
            try
            {
                if (PresentationSource.FromVisual(_popup.Child) is System.Windows.Interop.HwndSource src)
                    SetWindowPos(src.Handle, new IntPtr(-2), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);   // NOSIZE|NOMOVE|NOACTIVATE
            }
            catch { }
        }

        private void OnLoaded(object? sender, RoutedEventArgs e)
        {
            if (_wired) return;
            _radio.EnsureStarted();
            _volume.Value = (App.Settings?.Current?.RadioVolume ?? 0.55) * 100;
            _radio.Changed += Repaint;
            WinterAudio.MutedChanged += Repaint;
            _wired = true;
            Repaint();
        }

        private void OnUnloaded(object? sender, RoutedEventArgs e)
        {
            if (!_wired) return;
            _radio.Changed -= Repaint;
            WinterAudio.MutedChanged -= Repaint;
            _wired = false;
        }

        private void Repaint()
        {
            if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(Repaint)); return; }
            bool muted = WinterAudio.Muted;
            _muteGlyph.Text = muted ? "" : "";
            _mute.Background = muted ? Knob : Pink;
            _muteGlyph.Foreground = muted ? Muted : PinkInk;
            _mute.Tag = muted ? Knob : Pink;
            _mute.ToolTip = Loc.Get(muted ? "radio_unmute_tip" : "radio_mute_tip");

            bool playing = _radio.IsPlaying || _radio.IsLoading;
            _playGlyph.Text = playing ? "" : "";
            _play.ToolTip = _radio.PausedForSession ? Loc.Get("radio_paused_session") : Loc.Get(playing ? "radio_pause_tip" : "radio_play_tip");

            double[] h = _radio.IsPlaying ? new[] { 7.0, 12, 9 } : new[] { 4.0, 4, 4 };
            for (int i = 0; i < 3; i++) { _eq[i].Height = h[i]; _eq[i].Opacity = _radio.IsPlaying ? 1 : 0.5; }

            _next.ToolTip = Loc.Get("radio_next_tip");
            _now.ToolTip = Loc.Get("radio_open_tip");
            _volume.ToolTip = Loc.Get("radio_volume");

            var cur = _radio.Current;
            _title.Text = _radio.IsLoading ? Loc.Get("radio_loading") : cur?.Title ?? Loc.Get("radio_idle_title");
            _tag.Text = PlaylistName(_radio.Playlist);
            if (_popup.IsOpen) RenderList();
        }


        private void TogglePopup() => _popup.IsOpen = !_popup.IsOpen;

        private Window? _hookedWindow;

        private void HookOutside(bool on)
        {
            if (_hookedWindow != null)
            {
                _hookedWindow.PreviewMouseDown -= OnWindowPress;
                _hookedWindow.Deactivated -= OnWindowDeactivated;
                _hookedWindow = null;
            }
            if (!on) return;
            _hookedWindow = Window.GetWindow(this);
            if (_hookedWindow == null) return;
            _hookedWindow.PreviewMouseDown += OnWindowPress;
            _hookedWindow.Deactivated += OnWindowDeactivated;
        }

        // A press inside the pill is the caret's own toggle; anything else in the window closes the list.
        // (Presses inside the list never reach the window: the popup is its own visual tree.)
        private void OnWindowPress(object? sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject d && IsInside(d)) return;
            _popup.IsOpen = false;
        }

        private void OnWindowDeactivated(object? sender, EventArgs e)
        {
            // Focus moving into the list itself is not "leaving"; only close when the mouse is not over it.
            if (!_popup.IsMouseOver && !(_popup.Child?.IsMouseOver ?? false)) _popup.IsOpen = false;
        }

        private bool IsInside(DependencyObject d)
        {
            for (var cur = d; cur != null; cur = cur is Visual || cur is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(cur) : LogicalTreeHelper.GetParent(cur))
                if (ReferenceEquals(cur, this)) return true;
            return false;
        }

        private void RenderList()
        {
            var current = _radio.Playlist;
            var mod = _radio.ModPlaylist;
            _chips.Children.Clear();
            foreach (var id in RadioCatalog.Order(WinterSeason.SeasonActive, current))
            {
                bool on = id == current, win = id == RadioCatalog.Winter;
                var text = new TextBlock { FontSize = 11.5, FontWeight = FontWeights.Bold, Foreground = on ? (win ? IceInk : PinkInk) : Ink };
                text.Inlines.Add(new System.Windows.Documents.Run(PlaylistName(id)));
                if (id == mod && id != RadioCatalog.Mix)
                    text.Inlines.Add(new System.Windows.Documents.Run("  " + Loc.Get("radio_your_mod")) { FontWeight = FontWeights.SemiBold, Foreground = on ? (win ? IceInk : PinkInk) : Muted });
                var chip = new Border
                {
                    Child = text, CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 3, 10, 4), Margin = new Thickness(0, 0, 5, 5),
                    BorderThickness = new Thickness(1.5), BorderBrush = on ? (win ? Ice : Pink) : (win ? Ice : ChipEdge),
                    Background = on ? (win ? Ice : Pink) : Brushes.Transparent, Cursor = Cursors.Hand,
                };
                var pick = id;
                chip.MouseLeftButtonDown += (_, e) => { e.Handled = true; _radio.SelectPlaylist(pick); };
                _chips.Children.Add(chip);
            }

            _autoNote.Text = _radio.AutoPicked && current != RadioCatalog.Mix ? Loc.Get("radio_auto_note") : "";

            _tracks.Children.Clear();
            var list = _radio.TracksOf(current);
            if (list.Count == 0)
            {
                _tracks.Children.Add(new TextBlock { Text = Loc.Get("radio_winter_empty"), Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6), LineHeight = 17 });
                return;
            }
            bool offline = App.Settings?.Current?.OfflineMode == true;
            foreach (var t in list)
            {
                bool isCur = t.Id == _radio.Current?.Id;
                bool reachable = t.LocalPath != null || !offline;
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var mark = new TextBlock { Text = isCur && _radio.IsPlaying ? "♪" : "", FontFamily = new FontFamily(GlyphFonts.Symbol), Foreground = Gold, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
                var name = new TextBlock { Foreground = isCur ? Gold : Ink, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                name.Inlines.Add(new System.Windows.Documents.Run(t.Title));
                if (current == RadioCatalog.Mix)
                    name.Inlines.Add(new System.Windows.Documents.Run("  " + PlaylistName(t.Playlist)) { Foreground = Muted, FontSize = 11 });
                var dur = new TextBlock { Text = RadioCatalog.FormatDuration(t.Duration), Foreground = Muted, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 2, 0) };
                Grid.SetColumn(name, 1); Grid.SetColumn(dur, 2);
                grid.Children.Add(mark); grid.Children.Add(name); grid.Children.Add(dur);
                var rowBorder = new Border
                {
                    Child = grid, CornerRadius = new CornerRadius(7), Padding = new Thickness(6, 5, 6, 5),
                    Background = isCur ? Knob : Brushes.Transparent, Opacity = reachable ? 1 : 0.42,
                    Cursor = reachable ? Cursors.Hand : Cursors.Arrow,
                };
                if (!reachable) rowBorder.ToolTip = Loc.Get("radio_unavailable");
                else
                {
                    var track = t;
                    rowBorder.MouseEnter += (_, _) => { if (!isCur) rowBorder.Background = RowHover; };
                    rowBorder.MouseLeave += (_, _) => { if (!isCur) rowBorder.Background = Brushes.Transparent; };
                    rowBorder.MouseLeftButtonDown += (_, e) => { e.Handled = true; _radio.Play(track); };
                }
                _tracks.Children.Add(rowBorder);
            }
        }

        /// <summary>Display name of a playlist. Station names are the T&amp;C lo-fi station names (proper nouns, not translated).</summary>
        public static string PlaylistName(string id) => id switch
        {
            RadioCatalog.Mix => Loc.Get("radio_pl_mix"),
            RadioCatalog.Winter => Loc.Get("radio_pl_winter"),
            _ => id.Length == 0 ? id : char.ToUpperInvariant(id[0]) + id.Substring(1),
        };

        // ---------------------------------------------------------------- bits

        private static TextBlock Glyph(string pua) => new()
        {
            Text = pua, FontFamily = new FontFamily(GlyphFonts.Icon), FontSize = 11, Foreground = Ink,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };

        private static Border Round(TextBlock glyph, Brush bg, Action click)
        {
            var b = new Border
            {
                Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = bg, Child = glyph,
                Margin = new Thickness(0, 0, 4, 0), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center, Tag = bg,
            };
            b.MouseEnter += (_, _) => { if (b.Tag == Knob) b.Background = KnobHover; };
            b.MouseLeave += (_, _) => { if (b.Tag is Brush t) b.Background = t; };
            b.MouseLeftButtonDown += (_, e) => { e.Handled = true; click(); };
            return b;
        }

        private static void AutomationPropertiesName(DependencyObject d, string name) =>
            System.Windows.Automation.AutomationProperties.SetName(d, name);

        private static Color Rgb(byte r, byte g, byte b) => System.Windows.Media.Color.FromRgb(r, g, b);

        private static Brush Frozen(string hex)
        {
            var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
            b.Freeze();
            return b;
        }
    }
}
