using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Radio;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class RadioPillTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ccp-radio-pill-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { } }

    private sealed class FakePlayer : RadioService.IRadioPlayer
    {
        public float LastGain { get; private set; } = -1f; public bool IsPlaying { get; private set; } public bool IsPaused { get; private set; }
        public float Gain { set => LastGain = value; } public event Action? Ended { add { } remove { } } public event Action? Failed { add { } remove { } }
        public bool Open(string path, float gain) { LastGain = gain; IsPlaying = true; IsPaused = false; return true; }
        public void Pause() { if (IsPlaying) { IsPlaying = false; IsPaused = true; } } public void Resume() { if (IsPaused) { IsPaused = false; IsPlaying = true; } }
        public void Mute() => LastGain = 0f; public void Stop(bool releaseNow = false) { IsPlaying = IsPaused = false; } public void Dispose() => Stop(true);
    }
    private RadioService MakeService(FakePlayer player, AppSettings settings, Action? save = null, Func<bool>? session = null, string? manifest = null, params (string Id, string Title, string Station)[] tracks)
    {
        var baseDir = Path.Combine(_root, "app"); var userData = Path.Combine(_root, "user");
        var lofi = Path.Combine(baseDir, "Resources", "web", "fuzz", "assets", "lofi"); var audio = Path.Combine(lofi, "audio");
        Directory.CreateDirectory(audio); Directory.CreateDirectory(Path.Combine(userData, "radio"));
        File.WriteAllText(Path.Combine(lofi, "tracks.js"), "window.FUZZ_TRACKS=[" + string.Join(",", tracks.Select(t => $"{{\"id\":\"{t.Id}\",\"title\":\"{t.Title}\",\"station\":\"{t.Station}\",\"duration\":125}}")) + "];");
        foreach (var t in tracks) File.WriteAllBytes(Path.Combine(audio, t.Id + ".mp3"), Encoding.UTF8.GetBytes("mp3-" + t.Id));
        if (manifest != null) File.WriteAllText(Path.Combine(userData, "radio", "radio.json"), manifest);
        return new RadioService(player, () => settings, save ?? (() => { }), session ?? (() => false), () => userData, baseDir,
            _ => Task.FromResult<string?>(null), (_, _) => Task.FromResult(false), postUi: a => a(), randomNext: _ => 0, useTimer: false);
    }
    private static void Press(Control c, Window w) => c.RaiseEvent(new PointerPressedEventArgs(c, new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true), w, default, 0, new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None));

    [Fact]
    public void MainShellWindow_hosts_RadioPill_and_WinterTopBarSlot_left_of_OnlineMeterPill() => AvaloniaTestDispatcher.Run(() =>
    {
        var svc = MakeService(new FakePlayer(), new AppSettings { OfflineMode = true }, tracks: ("b1", "Bambi One", "bimbo"));
        using var _ = RadioService.UseInstanceForTests(svc);
        var shell = new MainShellWindow();
        try
        {
            shell.Show(); Dispatcher.UIThread.RunJobs();
            var pill = shell.Named<RadioPill>("RadioPill"); var slot = shell.Named<StackPanel>("WinterTopBarSlot"); var online = shell.Named<Border>("OnlineMeterPill");
            Assert.NotNull(pill); Assert.NotNull(slot); Assert.NotNull(online);
            var bar = Assert.IsType<StackPanel>(online!.Parent);
            Assert.True(bar.Children.IndexOf(pill!) < bar.Children.IndexOf(slot!) && bar.Children.IndexOf(slot!) < bar.Children.IndexOf(online));
            Assert.IsType<WinterGiftButton>(Assert.Single(slot!.Children));   // the gift present mounts in the slot (WPF WinterGiftButton.Mount)
            Assert.Equal("Bambi One", pill!._title.Text);
        }
        finally { shell.Close(); svc.Shutdown(); }
    });

    [Fact]
    public void A_right_click_switches_the_radio_off_and_never_on() => AvaloniaTestDispatcher.Run(() =>
    {
        var player = new FakePlayer(); var settings = new AppSettings { OfflineMode = true };
        bool session = false;
        var svc = MakeService(player, settings, session: () => session, tracks: ("b1", "Bambi One", "bimbo"));
        var pill = new RadioPill(svc, () => settings, () => { }, () => true);
        var w = new Window { Content = pill, Width = 500, Height = 80 };
        try
        {
            w.Show(); Dispatcher.UIThread.RunJobs();
            void RightClick() => pill.RaiseEvent(new PointerPressedEventArgs(pill, new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true), w, default, 0,
                new PointerPointProperties(RawInputModifiers.RightMouseButton, PointerUpdateKind.RightButtonPressed), KeyModifiers.None));
            RightClick();
            Assert.False(svc.IsPlaying);
            svc.TogglePlay();
            Assert.True(svc.IsPlaying);
            RightClick();
            Assert.False(svc.IsPlaying);

            svc.TogglePlay(); session = true; svc.CheckSession();
            Assert.True(svc.PausedForSession);
            RightClick();
            session = false; svc.CheckSession();
            Assert.False(svc.IsPlaying);
        }
        finally { w.Close(); svc.Shutdown(); }
    });

    [Fact]
    public void Play_pause_next_mute_popup_winter_language_and_detach_match_wpf_spec() => AvaloniaTestDispatcher.Run(() =>
    {
        bool session = false; int saves = 0; var player = new FakePlayer();
        var settings = new AppSettings { ActiveModId = BuiltInMods.DronificationId, OfflineMode = true, RadioVolume = 0.5 };
        var manifest = "{\"tracks\":[{\"id\":\"remote-1\",\"title\":\"Remote Track\",\"playlist\":\"drone\",\"duration\":90,\"url\":\"" + ConditioningControlPanel.Services.Content.MediaHost.RadioSongs + "remote-1.mp3\",\"sha256\":\"" + new string('a', 64) + "\"}]}";
        var svc = MakeService(player, settings, () => saves++, () => session, manifest, ("d1", "Drone One", "drone"), ("d2", "Drone Two", "drone"), ("b1", "Bambi One", "bimbo"));
        var pill = new RadioPill(svc, () => settings, () => saves++, () => true);
        var outside = new Border { Width = 80, Height = 80 };
        var host = new Window { Content = new StackPanel { Children = { pill, outside } }, Width = 600, Height = 500 };
        var prevLang = LocalizationManager.Instance.CurrentLanguage;
        try
        {
            host.Show(); Dispatcher.UIThread.RunJobs();
            Assert.Equal("Drone One", pill._title.Text); Assert.Equal("Drone", pill._tag.Text); Assert.Equal(50, pill._volume.Value, 3);
            Assert.True(global::Avalonia.Application.Current!.TryFindResource("PinkSlider", out var pinkSlider)); Assert.Same(pinkSlider, pill._volume.Theme);
            Assert.False(pill._popup.IsLightDismissEnabled); Assert.False(pill._popup.Topmost);
            Press(pill._play, host); Assert.True(svc.IsPlaying && pill._playGlyph.Kind.ToString() == "Pause" && pill._eq[1].Height == 12);
            Press(pill._next, host); Assert.Equal("Drone Two", pill._title.Text);
            Press(pill._mute, host); Assert.True(settings.WinterSoundsMuted && saves >= 1 && player.LastGain == 0f && pill._muteGlyph.Kind.ToString() == "SpeakerMute");
            Press(pill._mute, host); Assert.False(settings.WinterSoundsMuted); Assert.Equal(0.25f, player.LastGain, 3); Assert.Equal("Speaker2", pill._muteGlyph.Kind.ToString());
            session = true; svc.CheckSession(); Assert.Equal(Loc.Get("radio_paused_session"), ToolTip.GetTip(pill._play));
            session = false; svc.CheckSession(); Press(pill._play, host); Assert.False(svc.IsPlaying); Assert.Equal("Play", pill._playGlyph.Kind.ToString());
            Press(pill._now, host); Dispatcher.UIThread.RunJobs(); Assert.True(pill._popup.IsOpen);
            Assert.Equal(Loc.Get("radio_auto_note"), pill._autoNote.Text);
            Assert.Equal(RadioCatalog.Winter, pill._chips.Children.OfType<Border>().First().Tag);
            Assert.Contains(Loc.Get("radio_your_mod"), string.Concat(((TextBlock)pill._chips.Children.OfType<Border>().Single(c => (string?)c.Tag == "drone").Child!).Inlines!.OfType<global::Avalonia.Controls.Documents.Run>().Select(r => r.Text)));
            Assert.Equal(Loc.Get("radio_unavailable"), ToolTip.GetTip(pill._tracks.Children.OfType<Border>().Single(r => (string?)r.Tag == "remote-1")));
            Press(pill._tracks.Children.OfType<Border>().Single(r => (string?)r.Tag == "d1"), host); Assert.True(svc.IsPlaying && pill._popup.IsOpen);
            Press(pill._chips.Children.OfType<Border>().Single(c => (string?)c.Tag == RadioCatalog.Winter), host);
            Assert.Equal(Loc.Get("radio_winter_empty"), Assert.IsType<TextBlock>(Assert.Single(pill._tracks.Children)).Text);
            int beforeSaves = saves; pill._volume.Value = 80; Assert.Equal(0.8, settings.RadioVolume, 3);
            pill._volume.RaiseEvent(new PointerReleasedEventArgs(pill._volume, new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true), host, default, 0, default, KeyModifiers.None, MouseButton.Left)); Assert.True(saves > beforeSaves);
            LocalizationManager.Instance.SetLanguage("de"); Dispatcher.UIThread.RunJobs();
            Assert.Equal(Loc.Get("radio_next_tip"), ToolTip.GetTip(pill._next));
            Assert.Equal(Loc.Get("radio_volume"), global::Avalonia.Automation.AutomationProperties.GetName(pill._volume));
            Assert.Equal(Loc.Get("radio_winter_empty"), Assert.IsType<TextBlock>(Assert.Single(pill._tracks.Children)).Text);
            // FadePopup.IsUp is WPF's IsOpen: a list on its way out (the 150 ms fade) already reads closed.
            Press(pill._now, host); Assert.False(FadePopup.IsUp(pill._popup));
            Press(pill._now, host); Assert.True(FadePopup.IsUp(pill._popup));
            Press(outside, host); Assert.False(FadePopup.IsUp(pill._popup));
            Press(pill._now, host); Assert.True(pill._popup.IsOpen);
            ((StackPanel)host.Content!).Children.Remove(pill); Dispatcher.UIThread.RunJobs(); Assert.False(pill._popup.IsOpen);
            var tipAtDetach = ToolTip.GetTip(pill._next);
            LocalizationManager.Instance.SetLanguage("en"); Dispatcher.UIThread.RunJobs();
            Assert.Equal(tipAtDetach, ToolTip.GetTip(pill._next));
        }
        finally { LocalizationManager.Instance.SetLanguage(prevLang); host.Close(); svc.Shutdown(); }
    });
    /// <summary>WPF RadioPill.cs:50: a pill on the live settings flips the ONE shared mute (WinterAudio.Muted), whose
    /// setter saves once and raises MutedChanged once, so winter shots, the launcher speaker and the Winter card follow.</summary>
    [Fact]
    public void Mute_on_the_live_settings_goes_through_the_one_shared_mute() => AvaloniaTestDispatcher.Run(() =>
    {
        var live = ConditioningControlPanel.CoreSettings.Current;
        var oldMuted = live.WinterSoundsMuted;
        var oldSave = ConditioningControlPanel.Services.Season.WinterAudio.SaveAction;
        int raised = 0, saves = 0, pillSaves = 0;
        void OnMuted() => raised++;
        var svc = MakeService(new FakePlayer(), new AppSettings { OfflineMode = true }, tracks: ("b1", "Bambi One", "bimbo"));
        var pill = new RadioPill(svc, () => ConditioningControlPanel.CoreSettings.Current, () => pillSaves++);
        var host = new Window { Content = pill, Width = 600, Height = 500 };
        try
        {
            live.WinterSoundsMuted = false;
            ConditioningControlPanel.Services.Season.WinterAudio.SaveAction = () => saves++;
            ConditioningControlPanel.Services.Season.WinterAudio.MutedChanged += OnMuted;
            host.Show(); Dispatcher.UIThread.RunJobs();

            Press(pill._mute, host);
            Assert.True(ConditioningControlPanel.Services.Season.WinterAudio.Muted);
            Assert.Equal(1, raised); Assert.Equal(1, saves);
            Assert.Equal(0, pillSaves);   // the shared setter saved, not the pill's own save

            Press(pill._mute, host);
            Assert.False(ConditioningControlPanel.Services.Season.WinterAudio.Muted);
            Assert.Equal(2, raised); Assert.Equal(2, saves);
        }
        finally
        {
            ConditioningControlPanel.Services.Season.WinterAudio.MutedChanged -= OnMuted;
            ConditioningControlPanel.Services.Season.WinterAudio.SaveAction = oldSave;
            live.WinterSoundsMuted = oldMuted;
            host.Close(); svc.Shutdown();
        }
    });

    /// <summary>WPF RadioPill.cs:218 orders the chips with <c>RadioCatalog.Order(WinterSeason.SeasonActive, ...)</c>: the
    /// one season gate (server switch and window, CCP.Core WinterSeason.cs:54), never a window of the pill's own.</summary>
    [Theory]
    [InlineData(false, 12, 20, false)]
    [InlineData(true, 12, 20, true)]
    [InlineData(true, 2, 1, false)]
    public void Winter_chip_leads_only_while_the_season_gate_runs_and_right_press_and_deactivation_follow_wpf(bool serverOn, int month, int day, bool winterFirst) => AvaloniaTestDispatcher.Run(() =>
    {
        var settings = new AppSettings { OfflineMode = true };
        var svc = MakeService(new FakePlayer(), settings, tracks: ("b1", "Bambi One", "bimbo"));
        var pill = new RadioPill(svc, () => settings, () => { });
        var host = new Window { Content = pill, Width = 600, Height = 500 };
        var clock = ConditioningControlPanel.Services.Season.WinterSeason.Clock;
        try
        {
            ConditioningControlPanel.Services.Season.WinterSeason.Clock = () => new DateTime(2026, month, day, 12, 0, 0);
            ConditioningControlPanel.Services.Season.WinterSeason.SetServer(serverOn);
            host.Show(); Dispatcher.UIThread.RunJobs();
            pill._now.RaiseEvent(new PointerPressedEventArgs(pill._now, new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true), host, default, 0, new PointerPointProperties(RawInputModifiers.RightMouseButton, PointerUpdateKind.RightButtonPressed), KeyModifiers.None));
            Assert.False(pill._popup.IsOpen);
            Press(pill._now, host); Dispatcher.UIThread.RunJobs();
            if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } evidence)
            {
                // past the 150 ms fade, then the open list as the title bar shows it
                var until = DateTime.UtcNow.AddMilliseconds(400);
                while (DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); System.Threading.Thread.Sleep(20); }
                Directory.CreateDirectory(evidence);
                using var frame = host.CaptureRenderedFrame();
                frame?.Save(Path.Combine(evidence, $"radio-list-server-{(serverOn ? "on" : "off")}-{month:00}{day:00}.png"));
                // The list is its own popup window now (WPF RadioPill.cs:96), so its frame is a second still.
                if (TopLevel.GetTopLevel(pill._popup.Child) is { } listRoot && !ReferenceEquals(listRoot, host))
                {
                    using var list = listRoot.CaptureRenderedFrame();
                    list?.Save(Path.Combine(evidence, $"radio-list-popup-server-{(serverOn ? "on" : "off")}-{month:00}{day:00}.png"));
                }
            }
            Assert.True(pill._popup.IsOpen);
            Assert.Equal(winterFirst, (string?)pill._chips.Children.OfType<Border>().First().Tag == RadioCatalog.Winter);
            typeof(WindowBase).GetMethod("HandleDeactivated", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(host, null); Dispatcher.UIThread.RunJobs(); Assert.False(FadePopup.IsUp(pill._popup));
        }
        finally
        {
            ConditioningControlPanel.Services.Season.WinterSeason.Clock = clock;
            ConditioningControlPanel.Services.Season.WinterSeason.SetServer(true);
            host.Close(); svc.Shutdown();
        }
    });

    /// <summary>WPF RadioPill.cs:102: the list fades in (and out) as a Popup with <c>PopupAnimation.Fade</c> when
    /// MotionFx.AllowTransitions holds at build time, and opens at rest otherwise.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_list_fades_when_transitions_are_allowed(bool allowed) => AvaloniaTestDispatcher.Run(() =>
    {
        var settings = new AppSettings { OfflineMode = true };
        var svc = MakeService(new FakePlayer(), settings, tracks: ("b1", "Bambi One", "bimbo"));
        var live = ConditioningControlPanel.CoreSettings.Current;
        var (oldLevel, oldGentle, oldProbe) = (live.MotionLevel, live.GentleVisuals, UiMotionPreference.OsProbe);
        try
        {
            (UiMotionPreference.OsProbe, UiMotionPreference.CacheStamp, live.GentleVisuals) = (() => true, long.MinValue, false);
            live.MotionLevel = allowed ? ConditioningControlPanel.Models.MotionLevel.Full : ConditioningControlPanel.Models.MotionLevel.Off;
            AmbientFxCanvas.Env.RaiseMotionGateChanged();
            Assert.Equal(allowed, AmbientFxCanvas.Env.AllowTransitions);
            var pill = new RadioPill(svc, () => settings, () => { });
            Assert.IsType<FadePopup>(pill._popup);
            Assert.False(pill._popup.ShouldUseOverlayLayer);   // its own window, as WPF: a short shell cannot clip it
            Assert.Equal(allowed ? PopupOpenFx.Motion.Fade : PopupOpenFx.Motion.None, PopupOpenFx.GetAnimation(pill._popup));
        }
        finally
        {
            (live.MotionLevel, live.GentleVisuals) = (oldLevel, oldGentle);
            (UiMotionPreference.OsProbe, UiMotionPreference.CacheStamp) = (oldProbe, long.MinValue);
            AmbientFxCanvas.Env.RaiseMotionGateChanged();
            svc.Shutdown();
        }
    });

    /// <summary>WPF Services/Radio/RadioService.cs:82 forwards <c>WinterSeason.Changed</c> to the radio's Changed, so an open
    /// list re-orders the moment the season switches, with no manifest and no reopen.</summary>
    [Fact]
    public void An_open_list_follows_the_season_switching() => AvaloniaTestDispatcher.Run(() =>
    {
        var settings = new AppSettings { OfflineMode = true };
        var svc = MakeService(new FakePlayer(), settings, tracks: ("b1", "Bambi One", "bimbo"));
        var clock = ConditioningControlPanel.Services.Season.WinterSeason.Clock;
        ConditioningControlPanel.Services.Season.WinterSeason.Clock = () => new DateTime(2026, 12, 20, 12, 0, 0);
        ConditioningControlPanel.Services.Season.WinterSeason.SetServer(false);
        var pill = new RadioPill(svc, () => settings, () => { });
        var host = new Window { Content = pill, Width = 600, Height = 500 };
        try
        {
            host.Show(); Dispatcher.UIThread.RunJobs();
            Press(pill._now, host); Dispatcher.UIThread.RunJobs();
            string? First() => (string?)pill._chips.Children.OfType<Border>().First().Tag;
            Assert.NotEqual(RadioCatalog.Winter, First());
            ConditioningControlPanel.Services.Season.WinterSeason.SetServer(true); Dispatcher.UIThread.RunJobs();
            Assert.Equal(RadioCatalog.Winter, First());
            ConditioningControlPanel.Services.Season.WinterSeason.SetServer(false); Dispatcher.UIThread.RunJobs();
            Assert.NotEqual(RadioCatalog.Winter, First());
        }
        finally
        {
            ConditioningControlPanel.Services.Season.WinterSeason.Clock = clock;
            ConditioningControlPanel.Services.Season.WinterSeason.SetServer(true);
            host.Close(); svc.Shutdown();
        }
    });

    /// <summary>WPF RadioPill.cs:76 sets <c>IsMoveToPointEnabled = true</c> on the volume slider: a left press on the track
    /// puts the thumb under the pointer (Track.ValueFromPoint, the thumb's half width off each end), not one page step.</summary>
    [Fact]
    public void A_press_on_the_volume_track_jumps_the_thumb_there() => AvaloniaTestDispatcher.Run(() =>
    {
        var settings = new AppSettings { OfflineMode = true, RadioVolume = 0.2 };
        var svc = MakeService(new FakePlayer(), settings, tracks: ("b1", "Bambi One", "bimbo"));
        var pill = new RadioPill(svc, () => settings, () => { });
        var host = new Window { Content = pill, Width = 600, Height = 500 };
        try
        {
            host.Show(); Dispatcher.UIThread.RunJobs();
            Press(pill._now, host);
            var until = DateTime.UtcNow.AddMilliseconds(400);
            while (DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); System.Threading.Thread.Sleep(20); }
            var slider = pill._volume;
            Assert.Equal(20, slider.Value, 0);
            var w = slider.Bounds.Width;
            Assert.True(w > 50, $"slider width {w}");
            // 80 % of the way along the thumb's travel (14 px thumb, 7 px in from each end)
            var x = 7 + (w - 14) * 0.8;
            var at = global::Avalonia.VisualExtensions.TranslatePoint(slider, new global::Avalonia.Point(x, slider.Bounds.Height / 2), host)!.Value;
            host.MouseDown(at, MouseButton.Left); host.MouseUp(at, MouseButton.Left); Dispatcher.UIThread.RunJobs();
            Assert.InRange(slider.Value, 78, 82);
            Assert.InRange(settings.RadioVolume, 0.78, 0.82);
        }
        finally { host.Close(); svc.Shutdown(); }
    });

    [Fact]
    public void The_shared_brushes_are_immutable_as_WPF_freezes_them()
    {
        // WPF RadioPill.cs Frozen(); a mutable static brush first touched off the UI thread stops every window drawing.
        var fields = typeof(RadioPill).GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
            .Where(f => typeof(global::Avalonia.Media.IBrush).IsAssignableFrom(f.FieldType)).ToList();
        Assert.True(fields.Count >= 14, "expected the pill's palette, found " + fields.Count);
        foreach (var f in fields)
            Assert.IsAssignableFrom<global::Avalonia.Media.IImmutableBrush>(f.GetValue(null));
    }

    /// <summary>Desk run 1210 item 3 (lane zdesk1, still 03-radio-open.png): WPF Placement=Bottom (RadioPill.cs:98) puts the
    /// list's left edge under the pill's left edge, where Avalonia's Bottom centred it about 55 DIP further left; at a
    /// screen edge WPF slides it on screen and puts it above the pill, never flips it sideways or shrinks it.</summary>
    [Fact]
    public void The_list_opens_left_aligned_under_the_pill_as_WPF_Bottom() => AvaloniaTestDispatcher.Run(() =>
    {
        var svc = MakeService(new FakePlayer(), new AppSettings { OfflineMode = true }, tracks: ("b1", "Bambi One", "bimbo"));
        var settings = new AppSettings { OfflineMode = true };
        var pill = new RadioPill(svc, () => settings, () => { }, () => false) { HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left, Margin = new global::Avalonia.Thickness(300, 10, 0, 0) };
        var host = new Window { Content = new StackPanel { Children = { pill } }, Width = 900, Height = 600, Position = new global::Avalonia.PixelPoint(100, 100),
            Background = new global::Avalonia.Media.Immutable.ImmutableSolidColorBrush(global::Avalonia.Media.Color.FromRgb(20, 18, 28)) };
        try
        {
            host.Show(); Dispatcher.UIThread.RunJobs();
            Assert.Equal(PlacementMode.BottomEdgeAlignedLeft, pill._popup.Placement);
            var adjust = global::Avalonia.Controls.Primitives.PopupPositioning.PopupPositionerConstraintAdjustment.SlideX
                | global::Avalonia.Controls.Primitives.PopupPositioning.PopupPositionerConstraintAdjustment.SlideY
                | global::Avalonia.Controls.Primitives.PopupPositioning.PopupPositionerConstraintAdjustment.FlipY;
            Assert.Equal(adjust, pill._popup.PlacementConstraintAdjustment);

            Press(pill._now, host); Dispatcher.UIThread.RunJobs();
            Assert.True(pill._popup.IsOpen);
            var card = (Border)pill._popup.Child!;
            for (int i = 0; i < 3; i++) { (TopLevel.GetTopLevel(card) ?? host).UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
            var pillAt = pill.PointToScreen(new global::Avalonia.Point(0, 0));
            var pillBottom = pill.PointToScreen(new global::Avalonia.Point(0, pill.Bounds.Height));
            var cardAt = card.PointToScreen(new global::Avalonia.Point(0, 0));
            Assert.Equal(pillAt.X, cardAt.X);                    // left edges line up (Avalonia's Bottom centred the list under the pill)
            Assert.InRange(cardAt.Y, pillBottom.Y, pillBottom.Y + 4);   // under the pill (headless draws the list in the overlay layer)
            card.Transitions = null; card.Opacity = 1;   // a still is one frame: settle the 150 ms fade-in
            SaveStill(host, TopLevel.GetTopLevel(card) as TopLevel, "C:/Projects/ccp-p9-proof/zdesk1/03-radio-open-left-aligned.png");
        }
        finally { pill._popup.IsOpen = false; host.Close(); svc.Shutdown(); }
    });

    private static void SaveStill(TopLevel main, TopLevel? popup, string path)
    {
        if (!Directory.Exists("C:/Projects")) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var parts = new System.Collections.Generic.List<(SkiaSharp.SKBitmap Bmp, global::Avalonia.PixelPoint At)>();
        try
        {
            void Add(TopLevel t)
            {
                if (t.Bounds.Width < 1) return;
                double k = t.RenderScaling > 0 ? t.RenderScaling : 1;
                using var rtb = new global::Avalonia.Media.Imaging.RenderTargetBitmap(new global::Avalonia.PixelSize((int)Math.Ceiling(t.Bounds.Width * k), (int)Math.Ceiling(t.Bounds.Height * k)), new global::Avalonia.Vector(96 * k, 96 * k));
                rtb.Render(t);
                using var ms = new MemoryStream();
                rtb.Save(ms);
                parts.Add((SkiaSharp.SKBitmap.Decode(ms.ToArray()), t.PointToScreen(new global::Avalonia.Point(0, 0))));
            }
            Add(main);
            if (popup != null) Add(popup);
            int x0 = parts.Min(p => p.At.X), y0 = parts.Min(p => p.At.Y);
            int x1 = parts.Max(p => p.At.X + p.Bmp.Width), y1 = parts.Max(p => p.At.Y + p.Bmp.Height);
            using var bg = new SkiaSharp.SKBitmap(x1 - x0, y1 - y0, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul);
            using (var canvas = new SkiaSharp.SKCanvas(bg))
            {
                canvas.Clear(new SkiaSharp.SKColor(20, 18, 28));
                foreach (var (bmp, at) in parts) canvas.DrawBitmap(bmp, at.X - x0, at.Y - y0);
            }
            using var png = bg.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(path, png.ToArray());
        }
        finally { foreach (var (bmp, _) in parts) bmp.Dispose(); }
    }
}
