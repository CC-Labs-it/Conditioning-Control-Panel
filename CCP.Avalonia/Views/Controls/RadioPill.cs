using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Radio;
using AppSettingsModel = ConditioningControlPanel.Models.AppSettings;

namespace ConditioningControlPanel.Avalonia.Views.Controls;

/// <summary>Title-bar CC Labs Radio pill (WPF ConditioningControlPanel/Services/Radio/RadioPill.cs:20).</summary>
public sealed class RadioPill : Border
{
    private static readonly IBrush Ink = Hex("#F6EFFF"), Muted = Hex("#B9A8D8"), Pink = Hex("#FF5FAE"),
        PinkInk = Hex("#2A0B1D"), Gold = Hex("#FFD36B"), Mint = Hex("#7FF0C8"), Ice = Hex("#CFE6FF"),
        Knob = Hex("#3A2860"), KnobHover = Hex("#4C3580"), Edge = Hex("#6A4A9C"), RowHover = Hex("#2C1F48"),
        ListBg = Hex("#F21B1230"), ChipEdge = Hex("#4C3580"), IceInk = Hex("#14213A");
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);
    /// <summary>WPF PlacementMode.Bottom: top-left of the list at the bottom-left of the pill.</summary>
    internal const PlacementMode WpfBottomPlacement = PlacementMode.BottomEdgeAlignedLeft;
    /// <summary>WPF Bottom at a screen edge: slide on screen on either axis, flip above when the bottom is hidden; no
    /// horizontal flip and no resize (Avalonia's default adds both).</summary>
    internal const global::Avalonia.Controls.Primitives.PopupPositioning.PopupPositionerConstraintAdjustment WpfBottomAdjust =
        global::Avalonia.Controls.Primitives.PopupPositioning.PopupPositionerConstraintAdjustment.SlideX
        | global::Avalonia.Controls.Primitives.PopupPositioning.PopupPositionerConstraintAdjustment.SlideY
        | global::Avalonia.Controls.Primitives.PopupPositioning.PopupPositionerConstraintAdjustment.FlipY;
    private RadioService? _radio; private readonly Func<AppSettingsModel?> _settings; private readonly Action _saveSettings; private readonly Func<bool>? _winterActive;
    internal readonly Border _mute, _play, _next, _now; internal readonly IconGlyph _muteGlyph, _playGlyph; internal readonly TextBlock _title, _tag, _autoNote;
    internal readonly global::Avalonia.Controls.Shapes.Rectangle[] _eq = new global::Avalonia.Controls.Shapes.Rectangle[3];
    internal readonly Popup _popup; internal readonly WrapPanel _chips = new() { Orientation = Orientation.Horizontal }; internal readonly StackPanel _tracks = new(); internal readonly Slider _volume;
    private Window? _hookedWindow; private AppSettingsModel? _hookedSettings; private bool _wired, _syncingVol;
    private RadioService Radio => _radio ??= RadioService.Instance;

    public RadioPill() : this(null) { }
    internal RadioPill(RadioService? radio, Func<AppSettingsModel?>? settings = null, Action? saveSettings = null, Func<bool>? winterActive = null)
    {
        _radio = radio; _settings = settings ?? (() => CoreSettings.Service?.Current); _saveSettings = saveSettings ?? (() => CoreSettings.Save()); _winterActive = winterActive;
        Background = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative), GradientStops = { new GradientStop(Color.FromRgb(0x2A, 0x1B, 0x44), 0), new GradientStop(Color.FromRgb(0x1E, 0x14, 0x33), 1) } };
        BorderBrush = Edge; BorderThickness = new Thickness(1); CornerRadius = new CornerRadius(14);
        Height = 28; Padding = new Thickness(3, 0, 6, 0); VerticalAlignment = VerticalAlignment.Center; Margin = new Thickness(0, 0, 8, 0);
        _muteGlyph = Glyph(IconKind.Speaker2, IconVariant.Regular, 11, PinkInk); _mute = Round(_muteGlyph, Pink, ToggleMute);
        _playGlyph = Glyph(IconKind.Play, IconVariant.Filled, 11, Ink); _play = Round(_playGlyph, Knob, () => Radio.TogglePlay());
        _next = Round(Glyph(IconKind.Next, IconVariant.Filled, 11, Ink), Knob, () => Radio.Next());
        var eq = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0), Height = 12 };
        for (int i = 0; i < 3; i++) eq.Children.Add(_eq[i] = new global::Avalonia.Controls.Shapes.Rectangle { Width = 3, Height = 4, Fill = Mint, RadiusX = 1, RadiusY = 1, Margin = new Thickness(0, 0, 1.5, 0), VerticalAlignment = VerticalAlignment.Bottom });
        _title = new TextBlock { Foreground = Ink, FontSize = 12, FontWeight = FontWeight.Bold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 150, VerticalAlignment = VerticalAlignment.Center };
        _tag = new TextBlock { Foreground = Gold, FontSize = 10, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center };
        var tagBox = new Border { Background = Knob, CornerRadius = new CornerRadius(8), Padding = new Thickness(7, 1, 7, 2), Margin = new Thickness(6, 0, 4, 0), Child = _tag, VerticalAlignment = VerticalAlignment.Center };
        _now = new Border { Background = Brushes.Transparent, Padding = new Thickness(4, 0, 0, 0), Cursor = HandCursor, Child = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { eq, _title, tagBox, Glyph(IconKind.ChevronDown, IconVariant.Regular, 9, Muted) } } };
        var volIcon = Glyph(IconKind.Speaker1, IconVariant.Regular, 12, Muted); volIcon.Margin = new Thickness(0, 0, 8, 0);
        _volume = new Slider { Minimum = 0, Maximum = 100, Width = 130, VerticalAlignment = VerticalAlignment.Center };
        // WPF RadioPill.cs applies PinkSlider; resolve from the app because the popup lookup does not reach App.axaml.
        if (Application.Current?.TryFindResource("PinkSlider", out var pinkSlider) == true && pinkSlider is global::Avalonia.Styling.ControlTheme pinkTheme) _volume.Theme = pinkTheme;
        _volume.ValueChanged += (_, e) => { if (_wired && !_syncingVol) Radio.SetVolume(e.NewValue / 100.0); };
        // WPF RadioPill.cs:76 IsMoveToPointEnabled: a left press on the track puts the thumb under the pointer, not one page step.
        _volume.AddHandler(PointerPressedEvent, (_, e) => MoveVolumeToPoint(e), global::Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _volume.AddHandler(PointerReleasedEvent, (_, _) => Radio.SaveVolume(), handledEventsToo: true);
        _volume.LostFocus += (_, _) => Radio.SaveVolume();
        _autoNote = new TextBlock { Foreground = Muted, FontSize = 11, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var volRow = new DockPanel { Margin = new Thickness(0, 8, 0, 8), Children = { volIcon, _volume, _autoNote } };
        var scroll = new ScrollViewer { Content = _tracks, MaxHeight = 280, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var listCard = new Border { Background = ListBg, BorderBrush = Edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(10), Width = 360, Margin = new Thickness(0, 4, 0, 0), Child = new StackPanel { Children = { _chips, volRow, scroll } } };
        listCard.PointerPressed += (_, e) => e.Handled = true;
        // Non-light-dismiss stays open in the title bar; caret toggle, outside press or window deactivation closes it.
        // Its own popup window, as WPF (RadioPill.cs:96): WorkAreaFit can make the shell shorter than the ~400 DIP list.
        // WPF Placement=Bottom (RadioPill.cs:98): the list's left edge under the pill's left edge (Avalonia's Bottom
        // centres it); at a screen edge WPF slides it back on screen sideways and puts it above the pill when there is
        // no room below, and never shrinks it.
        _popup = new FadePopup { Child = listCard, PlacementTarget = this, Placement = WpfBottomPlacement, PlacementConstraintAdjustment = WpfBottomAdjust, IsLightDismissEnabled = false, Topmost = false, ShouldUseOverlayLayer = false };
        // WPF RadioPill.cs:102: PopupAnimation Fade when MotionFx.AllowTransitions holds as the pill is built (150 ms in and out).
        if (AmbientFxCanvas.Env.AllowTransitions) PopupOpenFx.SetAnimation(_popup, PopupOpenFx.Motion.Fade);
        // A list on its way out reads closed, as WPF's IsOpen does during its fade: a second press reopens it.
        _now.PointerPressed += (_, e) => { if (!IsLeft(_now, e)) return; e.Handled = true; _popup.IsOpen = !FadePopup.IsUp(_popup); };
        _popup.Opened += (_, _) => { RenderList(); if (TopLevel.GetTopLevel(_popup.Child) is WindowBase wb && !ReferenceEquals(wb, TopLevel.GetTopLevel(this))) wb.Topmost = false; HookOutside(true); };
        _popup.Closed += (_, _) => HookOutside(false);
        Child = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { _mute, _play, _next, _now, _popup } };
        PointerPressed += (_, e) =>
        {
            e.Handled = true;
            // A right click switches the radio off, like the other title-bar pills (ccp-bugs #2014). One a session
            // paused is off for good too, instead of coming back afterwards.
            if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed && (Radio.IsPlaying || Radio.IsLoading || Radio.PausedForSession)) Radio.Pause();
        };
        AttachedToVisualTree += OnAttached; DetachedFromVisualTree += OnDetached;
    }

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (_wired) return;
        Radio.EnsureStarted();
        _syncingVol = true; _volume.Value = (_settings()?.RadioVolume ?? 0.55) * 100; _syncingVol = false;
        Radio.Changed += Repaint;
        if (_settings() is { } s) { _hookedSettings = s; s.PropertyChanged += OnSettingsChanged; }
        LocalizationManager.Instance.LanguageChanged += OnLanguageChanged;
        _wired = true; Repaint();
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (!_wired) return;
        _popup.IsOpen = false; HookOutside(false); Radio.Changed -= Repaint;
        if (_hookedSettings != null) { _hookedSettings.PropertyChanged -= OnSettingsChanged; _hookedSettings = null; }
        LocalizationManager.Instance.LanguageChanged -= OnLanguageChanged; _wired = false;
    }

    private void OnSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName == nameof(AppSettingsModel.WinterSoundsMuted)) Repaint(); }
    private void OnLanguageChanged(object? sender, EventArgs e) => Repaint();
    // WPF RadioPill.cs:50 flips the one shared mute, whose setter saves and raises MutedChanged: winter shots in
    // flight stop, an unmute plays its tink, and the launcher speaker and the Winter settings card follow at once.
    private void ToggleMute()
    {
        if (_settings() is not { } s) return;
        if (ReferenceEquals(s, global::ConditioningControlPanel.CoreSettings.Current))
        {
            global::ConditioningControlPanel.Services.Season.WinterAudio.Muted = !global::ConditioningControlPanel.Services.Season.WinterAudio.Muted;
            return;
        }
        s.WinterSoundsMuted = !s.WinterSoundsMuted; _saveSettings();   // a pill handed its own settings object (tests)
    }

    private void Repaint()
    {
        if (!global::Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) { global::Avalonia.Threading.Dispatcher.UIThread.Post(Repaint); return; }
        bool muted = _settings()?.WinterSoundsMuted == true, playing = Radio.IsPlaying || Radio.IsLoading;
        _muteGlyph.Kind = muted ? IconKind.SpeakerMute : IconKind.Speaker2; _muteGlyph.Foreground = muted ? Muted : PinkInk;
        _mute.Background = muted ? Knob : Pink; _mute.Tag = muted ? Knob : Pink;
        var muteTip = Loc.Get(muted ? "radio_unmute_tip" : "radio_mute_tip"); ToolTip.SetTip(_mute, muteTip); global::Avalonia.Automation.AutomationProperties.SetName(_mute, muteTip);
        _playGlyph.Kind = playing ? IconKind.Pause : IconKind.Play;
        var playTip = Radio.PausedForSession ? Loc.Get("radio_paused_session") : Loc.Get(playing ? "radio_pause_tip" : "radio_play_tip"); ToolTip.SetTip(_play, playTip); global::Avalonia.Automation.AutomationProperties.SetName(_play, playTip);
        double[] h = Radio.IsPlaying ? [7, 12, 9] : [4, 4, 4];
        for (int i = 0; i < 3; i++) { _eq[i].Height = h[i]; _eq[i].Opacity = Radio.IsPlaying ? 1 : 0.5; }
        var nextTip = Loc.Get("radio_next_tip"); ToolTip.SetTip(_next, nextTip); global::Avalonia.Automation.AutomationProperties.SetName(_next, nextTip); ToolTip.SetTip(_now, Loc.Get("radio_open_tip"));
        var volTip = Loc.Get("radio_volume"); ToolTip.SetTip(_volume, volTip); global::Avalonia.Automation.AutomationProperties.SetName(_volume, volTip);
        _title.Text = Radio.IsLoading ? Loc.Get("radio_loading") : Radio.Current?.Title ?? Loc.Get("radio_idle_title");
        _tag.Text = PlaylistName(Radio.Playlist);
        if (_popup.IsOpen) RenderList();
    }

    private void HookOutside(bool on)
    {
        if (_hookedWindow != null) { _hookedWindow.RemoveHandler(PointerPressedEvent, OnWindowPress); _hookedWindow.Deactivated -= OnWindowDeactivated; _hookedWindow = null; }
        if (!on || TopLevel.GetTopLevel(this) is not Window w) return;
        _hookedWindow = w; w.AddHandler(PointerPressedEvent, OnWindowPress, global::Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true); w.Deactivated += OnWindowDeactivated;
    }
    private void OnWindowPress(object? sender, PointerPressedEventArgs e) { if (!IsInside(e.Source)) _popup.IsOpen = false; }
    private void OnWindowDeactivated(object? sender, EventArgs e) { if (!_popup.IsPointerOver && _popup.Child?.IsPointerOver != true) _popup.IsOpen = false; }
    private bool IsInside(object? src) { for (var v = src as Visual; v != null; v = v.GetVisualParent()) if (ReferenceEquals(v, this) || ReferenceEquals(v, _popup.Child)) return true; return false; }

    // WPF Track.ValueFromPoint: the thumb's centre travels from half a thumb in at each end, so that span maps onto the range.
    // A press on the thumb itself is left to the thumb (it drags).
    private void MoveVolumeToPoint(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(_volume).Properties.IsLeftButtonPressed) return;
        if (e.Source is Visual source && (source is Thumb || source.FindAncestorOfType<Thumb>() != null)) return;
        if (_volume.FindDescendantOfType<Track>() is not { } track || track.Bounds.Width <= 0) return;
        var thumb = track.Thumb?.Bounds.Width ?? 0;
        var span = track.Bounds.Width - thumb;
        if (span <= 0) return;
        var t = Math.Clamp((e.GetPosition(track).X - thumb / 2) / span, 0, 1);
        _volume.Value = _volume.Minimum + t * (_volume.Maximum - _volume.Minimum);
        e.Handled = true;
    }

    private void RenderList()
    {
        var current = Radio.Playlist; var mod = Radio.ModPlaylist;
        _chips.Children.Clear();
        // WPF RadioPill.cs:218: the one season gate (server switch, window and the debug force), never the pill's own.
        foreach (var id in RadioCatalog.Order(_winterActive?.Invoke() ?? global::ConditioningControlPanel.Services.Season.WinterSeason.SeasonActive, current))
        {
            bool on = id == current, win = id == RadioCatalog.Winter;
            var text = new TextBlock { FontSize = 11.5, FontWeight = FontWeight.Bold, Foreground = on ? (win ? IceInk : PinkInk) : Ink };
            text.Inlines!.Add(new global::Avalonia.Controls.Documents.Run(PlaylistName(id)));
            if (id == mod && id != RadioCatalog.Mix) text.Inlines.Add(new global::Avalonia.Controls.Documents.Run("  " + Loc.Get("radio_your_mod")) { FontWeight = FontWeight.SemiBold, Foreground = on ? (win ? IceInk : PinkInk) : Muted });
            var chip = new Border { Child = text, CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 3, 10, 4), Margin = new Thickness(0, 0, 5, 5), BorderThickness = new Thickness(1.5), BorderBrush = on ? (win ? Ice : Pink) : (win ? Ice : ChipEdge), Background = on ? (win ? Ice : Pink) : Brushes.Transparent, Cursor = HandCursor, Tag = id };
            var pick = id; chip.PointerPressed += (_, e) => { if (!IsLeft(chip, e)) return; e.Handled = true; Radio.SelectPlaylist(pick); };
            _chips.Children.Add(chip);
        }
        _autoNote.Text = Radio.AutoPicked && current != RadioCatalog.Mix ? Loc.Get("radio_auto_note") : "";
        _tracks.Children.Clear();
        var list = Radio.TracksOf(current);
        if (list.Count == 0) { _tracks.Children.Add(new TextBlock { Text = Loc.Get("radio_winter_empty"), Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6), LineHeight = 17 }); return; }
        bool offline = _settings()?.OfflineMode == true;
        foreach (var t in list)
        {
            bool isCur = t.Id == Radio.Current?.Id, reachable = t.LocalPath != null || !offline;
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("20,*,Auto") };
            var mark = Glyph(IconKind.MusicNote2, IconVariant.Regular, 12, Gold); mark.IsVisible = isCur && Radio.IsPlaying;
            var name = new TextBlock { Foreground = isCur ? Gold : Ink, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            name.Inlines!.Add(new global::Avalonia.Controls.Documents.Run(t.Title));
            if (current == RadioCatalog.Mix) name.Inlines.Add(new global::Avalonia.Controls.Documents.Run("  " + PlaylistName(t.Playlist)) { Foreground = Muted, FontSize = 11 });
            var dur = new TextBlock { Text = RadioCatalog.FormatDuration(t.Duration), Foreground = Muted, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 2, 0) };
            Grid.SetColumn(name, 1); Grid.SetColumn(dur, 2); grid.Children.AddRange([mark, name, dur]);
            var row = new Border { Child = grid, CornerRadius = new CornerRadius(7), Padding = new Thickness(6, 5), Tag = t.Id, Background = isCur ? Knob : Brushes.Transparent, Opacity = reachable ? 1 : 0.42, Cursor = reachable ? HandCursor : Cursor.Default };
            if (!reachable) ToolTip.SetTip(row, Loc.Get("radio_unavailable"));
            else { var track = t; row.PointerEntered += (_, _) => { if (!isCur) row.Background = RowHover; }; row.PointerExited += (_, _) => { if (!isCur) row.Background = Brushes.Transparent; }; row.PointerPressed += (_, e) => { if (!IsLeft(row, e)) return; e.Handled = true; Radio.Play(track); }; }
            _tracks.Children.Add(row);
        }
    }

    public static string PlaylistName(string id) => id switch { RadioCatalog.Mix => Loc.Get("radio_pl_mix"), RadioCatalog.Winter => Loc.Get("radio_pl_winter"), _ => id.Length == 0 ? id : char.ToUpperInvariant(id[0]) + id[1..] };
    private static IconGlyph Glyph(IconKind k, IconVariant v, double sz, IBrush fg) => new() { Kind = k, Variant = v, Size = sz, Foreground = fg, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private static Border Round(Control child, IBrush bg, Action click)
    {
        var b = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = bg, Child = child, Margin = new Thickness(0, 0, 4, 0), Cursor = HandCursor, VerticalAlignment = VerticalAlignment.Center, Tag = bg };
        b.PointerEntered += (_, _) => { if (ReferenceEquals(b.Tag, Knob)) b.Background = KnobHover; };
        b.PointerExited += (_, _) => { if (b.Tag is IBrush t) b.Background = t; };
        b.PointerPressed += (_, e) => { if (!IsLeft(b, e)) return; e.Handled = true; click(); };
        return b;
    }
    private static bool IsLeft(Control c, PointerPressedEventArgs e) => e.GetCurrentPoint(c).Properties.IsLeftButtonPressed;
    // WPF RadioPill.cs Frozen(): shared static brushes are immutable here, or a first touch off the UI thread
    // (the static PlaylistName runs the type initialiser) leaves brushes no window can render (AGENTS.md 1209 trap).
    private static IBrush Hex(string hex) => new SolidColorBrush(Color.Parse(hex)).ToImmutable();
}
