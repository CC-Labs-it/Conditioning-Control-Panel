using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Haptics.Core;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Haptics on this head through <see cref="CoreHaptics"/>, only against in-process fakes
/// (MockProviderV2, an Intiface address nobody listens on) - never a real toy.
/// Runs alone: keyboard focus is one per process, and every Dispatcher.UIThread.RunJobs() here also runs the
/// test bodies other classes have queued on the shared UI thread. One of them showing a window or focusing a
/// control in that gap blurred the nickname box mid-test, which committed " Desk" early (CI, Windows shard).</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class HapticsHeadTests
{
    [Fact]
    public void ConnectionFailureSurvivesRepaint() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApplication();
        WithHaptics(premium: true, mock: true, (h, _) =>
        {
            var tab = new HapticsTabView();
            tab._hapticConnectFailure = new("label_failed", "haptics_connect_failed_hint", null);
            tab.RefreshHapticConnectionUi();
            Assert.Equal(ConditioningControlPanel.Localization.Loc.Get("label_failed"), tab.TxtHapticStatus.Text);
            Assert.Equal(ConditioningControlPanel.Localization.Loc.Get("haptics_connect_failed_hint"), tab.TxtHapticDevices.Text);
            tab.RefreshHapticConnectionUi();
            Assert.Equal(ConditioningControlPanel.Localization.Loc.Get("label_failed"), tab.TxtHapticStatus.Text);
            tab._hapticConnectFailure = new("label_error", null, "device error");
            tab.RefreshHapticConnectionUi();
            Assert.Equal("device error", tab.TxtHapticDevices.Text);
            CoreSettings.Current.Haptics.V2.Provider("mock").Enabled = false;
            tab.BtnHapticConnect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Null(tab._hapticConnectFailure);
        });
    });

    /// <summary>Audit c29 item 2: WPF draws the section icons (plug, slider, teddy, gate padlock; HapticsTabView.xaml
    /// :638, :847, :938, :1575) and the routing rows' and groups' icons (:375, :460) as Twemoji IMAGES, never as font
    /// emoji. Under decision 2026-10-10 this head draws them as fx:IconGlyph; a font emoji is an empty box on a
    /// Linux desktop with no colour emoji font.</summary>
    [Fact]
    public void SectionAndRoutingIconsAreIconGlyphsNotFontEmoji() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApplication();
        WithHaptics(premium: true, mock: true, (_, _) =>
        {
            var tab = new HapticsTabView();
            var host = new Window { Content = tab, Width = 1200, Height = 900 };
            host.Show();
            try
            {
                tab.FindControl<Expander>("HapticCustomizeSection")!.IsExpanded = true;   // the routing matrix lives in it
                for (int i = 0; i < 3; i++) { Dispatcher.UIThread.RunJobs(); host.UpdateLayout(); }
                var routingIcons = ConditioningControlPanel.Views.Controls.HapticRoutingGroupVm
                    .BuildDefault(CoreSettings.Current.Haptics, new ConditioningControlPanel.Views.Controls.HapticRowExpansionScope(), null)
                    .SelectMany(g => g.Rows.Select(r => r.Icon).Prepend(g.Icon)).ToHashSet();
                var sectionIcons = new[] { "\U0001F50C", "\U0001F39A", "\U0001F9F8", "\U0001F512" };
                var emojiText = tab.GetVisualDescendants().OfType<TextBlock>()
                    .Where(t => t.Text is { } x && (sectionIcons.Contains(x) || routingIcons.Contains(x))).Select(t => t.Text).ToArray();
                Assert.Empty(emojiText);
                var glyphs = tab.GetVisualDescendants().OfType<ConditioningControlPanel.Avalonia.Controls.IconGlyph>().ToArray();
                foreach (var kind in new[] { "PlugDisconnected", "Options", "Teddy", "LockClosed" })
                    Assert.Contains(glyphs, g => g.Kind.ToString() == kind && g.Emoji == null);
                Assert.Contains(glyphs, g => g.Emoji != null && routingIcons.Contains(g.Emoji) && !g.IsFallback);
            }
            finally { host.Close(); }
        });
    });

    private static void EnsureApplication()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private static void WithHaptics(bool premium, bool mock, Action<HapticService, ConcurrentQueue<string>> body)
    {
        var s = CoreSettings.Current.Haptics;
        s.EnsureV2Migrated();   // before the flags below: migration fans the legacy enum (Mock) out over them
        var old = (CoreHaptics.Service, CoreEntitlement.HasPremiumProvider, MockProviderV2.Toast, s.Enabled, s.ButtplugUrl, s.V2.MasterCap,
            s.V2.Provider("mock").Enabled, s.V2.Provider("buttplug").Enabled, s.V2.Provider("lovense").Enabled);
        var toasts = new ConcurrentQueue<string>();
        MockProviderV2.Toast = toasts.Enqueue;
        CoreEntitlement.HasPremiumProvider = () => premium;
        (s.Enabled, s.ButtplugUrl) = (false, "ws://127.0.0.1:1");
        s.V2.Provider("mock").Enabled = mock;
        s.V2.Provider("buttplug").Enabled = !mock;
        s.V2.Provider("lovense").Enabled = false;
        var haptics = new HapticService(s);
        CoreHaptics.Service = haptics;
        try { body(haptics, toasts); }
        finally
        {
            haptics.PanicStop();
            haptics.Dispose();
            (CoreHaptics.Service, CoreEntitlement.HasPremiumProvider, MockProviderV2.Toast, s.Enabled, s.ButtplugUrl, s.V2.MasterCap) =
                (old.Service, old.HasPremiumProvider, old.Toast, old.Item4, old.ButtplugUrl, old.MasterCap);
            (s.V2.Provider("mock").Enabled, s.V2.Provider("buttplug").Enabled, s.V2.Provider("lovense").Enabled) = (old.Item7, old.Item8, old.Item9);
        }
    }

    [Fact]
    public void AllToyPatternPreviewsWorkWithMasterOffAndStopOnHide() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApplication();
        WithHaptics(premium: true, mock: true, (h, toasts) =>
        {
            Assert.True(h.ConnectAsync().Result);
            var tab = new HapticsTabView();
            var host = new Window { Content = tab };
            host.Show();
            try
            {
                tab.CmbPatternToy.SelectedIndex = 0;
                tab.BtnPatternPlay.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(Wait(() => toasts.Any(t => t.Contains('%'))));
                tab.IsVisible = false;
                Assert.True(tab.LastPreview.Wait(3000));
                Assert.False(tab.PreviewRunning);
            }
            finally { host.Close(); }
        });
    });

    private static bool Wait(Func<bool> done, int ms = 3000)
    {
        for (var t = 0; t < ms && !done(); t += 50) Thread.Sleep(50);
        return done();
    }

    /// <summary>WPF BubbleService.cs:1089 and SubliminalService TriggerSubliminalWithHapticPattern :579:
    /// a user pop and a silent subliminal each reach the (virtual) toy.</summary>
    [Fact]
    public void BubblePopAndSilentSubliminalDriveTheToy() => AvaloniaTestDispatcher.Run(() =>
    {
        foreach (var fire in new Action[]
        {
            () => BubbleOverlay.Pop(new AmbientBubble { Clickable = true }),
            () => SubliminalWhisperShow.HapticThenDraw("Relax"),
        })
        {
            WithHaptics(premium: true, mock: true, (h, toasts) =>
            {
                h.Settings.Enabled = true;
                Assert.True(h.ConnectAsync().Result);
                var draw = SubliminalWhisperShow.Draw;
                SubliminalWhisperShow.Draw = _ => { };
                try { fire(); } finally { SubliminalWhisperShow.Draw = draw; }
                Assert.True(Wait(() => toasts.Any(t => t.Contains('%'))), string.Join(" | ", toasts));
            });
        }
    });

    /// <summary>WPF PanicStopEverySurface (MainWindow.xaml.cs:1992): the panic key and the tray's
    /// Stop everything both send the (virtual) toy ALL STOP while it is vibrating.</summary>
    [Fact]
    public void PanicKeyAndTrayStopZeroTheToy() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApplication();
        var s = CoreSettings.Current;
        var (enabled, key) = (s.PanicKeyEnabled, s.PanicKey);
        (s.PanicKeyEnabled, s.PanicKey) = (true, "F8");
        var shell = new ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow();
        shell.Show();
        try
        {
            foreach (var stop in new Action[]
            {
                () => shell.HandlePanicKeyPress(new DateTime(2026, 1, 1)),
                ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow.StopEverything,
            })
            {
                WithHaptics(premium: true, mock: true, (h, toasts) =>
                {
                    h.Settings.Enabled = true;
                    Assert.True(h.ConnectAsync().Result);
                    h.SetLayer(ConditioningControlPanel.Services.Haptics.Core.HapticLayer.Manual, 0.8);
                    Assert.True(Wait(() => toasts.Any(t => t.Contains('%'))), string.Join(" | ", toasts));
                    toasts.Clear();
                    stop();
                    Assert.True(Wait(() => toasts.Any(t => t.Contains("ALL STOP")), 1000), string.Join(" | ", toasts));
                });
            }
        }
        finally { shell.Close(); (s.PanicKeyEnabled, s.PanicKey) = (enabled, key); }
    });

    /// <summary>WPF MainWindow.Haptics.cs InitializeHapticsTab/RefreshHapticToys/Phase F handlers: the page
    /// shows the real (virtual) toys, provider chips and routing rows, follows DevicesChanged, writes the
    /// dials through to settings, gates the sync card on the audio-sync row, and ticks its live status
    /// only while visible (P01).</summary>
    [Fact]
    public void TabShowsRealToysRowsAndWritesDialsThrough()
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            EnsureApplication();
            WithHaptics(premium: true, mock: true, (h, _) =>
            {
                var s = h.Settings;
                var a = s.AudioSync;
                var old = (s.V2.Temperament, s.DtrhDensity, a.Enabled, s.V2.Rule(HapticLayer.AudioSync).Enabled);
                var oldDsp = (a.Sensitivity, a.Smoothing, a.BassWeight, a.RmsWeight, a.OnsetWeight, a.MaxIntensity, a.LiveIntensity);
                var mirrored = 0;
                Action bump = () => mirrored++;
                ConditioningControlPanel.Avalonia.Views.Controls.AppSettings.AudioSettingsBinder.Changed += bump;
                s.Enabled = true;
                Assert.True(h.ConnectAsync().Result);
                var tab = new HapticsTabView();
                var host = new Window { Content = tab };
                host.Show();
                try
                {
                    // toys: one card per device, picker = All + each toy, mock chip lit
                    var cards = tab.ToyCardsList.ItemsSource!.Cast<ConditioningControlPanel.Views.Controls.HapticToyCardVm>().ToList();
                    Assert.Equal(h.DeviceManager.Devices.Select(d => d.DeviceKey), cards.Select(c => c.DeviceKey));
                    Assert.NotEmpty(cards);
                    Assert.False(tab.ToysEmptyState.IsVisible);
                    Assert.Equal(cards.Count + 1, tab.CmbPatternToy.Items.Count);
                    var chips = tab.ProviderChipsList.ItemsSource!.Cast<ConditioningControlPanel.Views.Controls.HapticProviderChipVm>().ToList();
                    Assert.True(chips.Single(c => c.Key == "mock").IsConnected);

                    // routing rows are the real four groups; the audio-sync row gates the tuning card
                    var groups = tab.RoutingGroupsList.ItemsSource!.Cast<ConditioningControlPanel.Views.Controls.HapticRoutingGroupVm>().ToList();
                    Assert.Equal(4, groups.Count);
                    var sync = groups[2].Rows[2];
                    sync.RowEnabled = false;
                    Assert.False(tab.VideoHapticSyncSliders.IsVisible);
                    sync.RowEnabled = true;
                    Assert.True(a.Enabled);
                    Assert.True(tab.VideoHapticSyncSliders.IsVisible);

                    // dials write through; reset restores the model's defaults
                    tab.SliderDspBass.Value = 33;
                    Assert.Equal(0.33, a.BassWeight, 3);
                    Assert.Equal("33%", tab.TxtDspBass.Text);
                    tab.BtnDspReset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Equal(new AudioSyncSettings().BassWeight, a.BassWeight, 3);
                    // sync power writes through and tells Settings · Audio's twin slider (WPF :958 mirror)
                    mirrored = 0;
                    tab.SliderVideoHapticPower.Value = 42;
                    Assert.Equal(0.42, a.LiveIntensity, 3);
                    Assert.True(mirrored > 0);
                    tab.RbTemperCruel.IsChecked = true;
                    Assert.Equal("cruel", s.V2.Temperament);
                    tab.CmbHapticDtrhDensity.SelectedIndex = 2;
                    Assert.Equal(2, s.DtrhDensity);

                    // live status ticks only while the tab is visible
                    Assert.NotNull(tab.LiveStatusTimer);
                    tab.IsVisible = false;
                    Assert.Null(tab.LiveStatusTimer);
                    tab.IsVisible = true;
                    Assert.NotNull(tab.LiveStatusTimer);

                    // a disconnect behind the page (DevicesChanged) empties the cards
                    h.DisconnectAsync().Wait();
                    Dispatcher.UIThread.RunJobs();
                    Assert.Empty(tab.ToyCardsList.ItemsSource!.Cast<object>());
                    Assert.True(tab.ToysEmptyState.IsVisible);
                }
                finally
                {
                    host.Close();
                    (s.V2.Temperament, s.DtrhDensity, a.Enabled, s.V2.Rule(HapticLayer.AudioSync).Enabled) = old;
                    (a.Sensitivity, a.Smoothing, a.BassWeight, a.RmsWeight, a.OnsetWeight, a.MaxIntensity, a.LiveIntensity) = oldDsp;
                    ConditioningControlPanel.Avalonia.Views.Controls.AppSettings.AudioSettingsBinder.Changed -= bump;
                }
            });
        });
    }

    [Fact]
    public void ToyNicknameIsSavedWhenFieldLosesFocus() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApplication();
        WithHaptics(premium: true, mock: true, (h, _) =>
        {
            Assert.True(h.ConnectAsync().Result);
            var tab = new HapticsTabView();
            var host = new Window { Content = tab };
            host.Show();
            HapticDeviceConfig? config = null;
            var original = "";
            try
            {
                host.UpdateLayout();
                var toy = tab.ToyCardsList.ItemsSource!
                    .Cast<ConditioningControlPanel.Views.Controls.HapticToyCardVm>().First();
                var editor = Assert.Single(tab.ToyCardsList.GetVisualDescendants().OfType<TextBox>(),
                    box => ReferenceEquals(box.DataContext, toy));
                config = h.Settings.V2.Device(toy.DeviceKey);
                original = config.Nickname;
                var nickname = original + " Desk toy";

                Assert.True(editor.Focus());
                editor.Text = original + " Desk";
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(original, config.Nickname);

                editor.Text = nickname;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(original, config.Nickname);

                Assert.True(tab.BtnHapticConnect.Focus());
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(nickname, config.Nickname);
            }
            finally
            {
                host.Close();
                if (config != null) config.Nickname = original;   // shared in-process settings
            }
        });
    });

    /// <summary>Preview bug 42: every toy card carries a Timing slider in tenths of a second, saved
    /// per toy, and says the setting in words.</summary>
    [Fact]
    public void ToyTimingSliderSavesTenthsAndSaysThemInWords() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApplication();
        WithHaptics(premium: true, mock: true, (h, _) =>
        {
            Assert.True(h.ConnectAsync().Result);
            var tab = new HapticsTabView();
            var host = new Window { Content = tab };
            host.Show();
            HapticDeviceConfig? config = null;
            try
            {
                host.UpdateLayout();
                var toy = tab.ToyCardsList.ItemsSource!
                    .Cast<ConditioningControlPanel.Views.Controls.HapticToyCardVm>().First();
                config = h.Settings.V2.Device(toy.DeviceKey);
                Assert.Equal(ConditioningControlPanel.Localization.Loc.Get("haptics_timing_on_time"), toy.TimingText);

                var slider = Assert.Single(tab.ToyCardsList.GetVisualDescendants().OfType<Slider>(),
                    s => ReferenceEquals(s.DataContext, toy) && s.Minimum < 0);
                Assert.Equal(HapticDeviceConfig.MinLeadMs / 100.0, slider.Minimum);
                Assert.Equal(HapticDeviceConfig.MaxLeadMs / 100.0, slider.Maximum);
                Assert.True(slider.IsSnapToTickEnabled);
                Assert.Equal(1, slider.TickFrequency);

                slider.Value = 15;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(1500, config.LeadMs);
                Assert.Equal(1500, h.DeviceManager.Find(toy.DeviceKey)!.LeadMs);
                Assert.Equal(ConditioningControlPanel.Localization.Loc.GetF("haptics_timing_earlier", "1.5"), toy.TimingText);

                slider.Value = -5;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(-500, config.LeadMs);
                Assert.Equal(ConditioningControlPanel.Localization.Loc.GetF("haptics_timing_later", "0.5"), toy.TimingText);
                Assert.DoesNotContain("haptics_", toy.TimingText);
            }
            finally
            {
                host.Close();
                if (config != null) config.LeadMs = 0;   // shared in-process settings
            }
        });
    });

    /// <summary>WPF HapticsTabView.xaml:901 + Features/AdaptiveSideArt.cs: the Tier-1 vibe.png plate sits
    /// beside the 780-capped settings column on a wide page, folds to zero (lifting the cap) below
    /// 1000px, and only comes back past the #1321 hysteresis margin.</summary>
    [Fact]
    public void Tier1SideArtShowsWideAndFoldsBelowTheThreshold()
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            EnsureApplication();
            WithHaptics(premium: true, mock: true, (_, _) =>
            {
                var tab = new HapticsTabView();
                var host = new Window { Content = tab, Width = 1400, Height = 900 };
                host.Show();
                void Layout() { for (var i = 0; i < 3; i++) { host.UpdateLayout(); Dispatcher.UIThread.RunJobs(); } }
                try
                {
                    // The page's outer StackPanel is centred (as on WPF), so the region is as wide as its
                    // content, not the window: size the Grid the rule watches directly.
                    var grid = tab.HapticsTier1Grid;
                    grid.Width = 1200;
                    Layout();
                    Assert.True(tab.HapticsSideArt.IsVisible);
                    Assert.True(tab.HapticsSideArt.Bounds.Width > 300, $"plate {tab.HapticsSideArt.Bounds.Width}");
                    Assert.IsType<global::Avalonia.Media.ImageBrush>(tab.HapticsSideArt.Tag);   // vibe.png parked (WPF 7.4.5: the card hosts the Live Preview)
                    Assert.Equal(780, grid.ColumnDefinitions[0].MaxWidth);

                    grid.Width = 900;
                    Layout();
                    Assert.False(tab.HapticsSideArt.IsVisible);
                    Assert.Equal(0, grid.ColumnDefinitions[1].Width.Value);
                    Assert.True(double.IsPositiveInfinity(grid.ColumnDefinitions[0].MaxWidth));   // settings retake the width
                    Assert.True(tab.HapticsConnectionBox.Bounds.Width > 860, $"settings {tab.HapticsConnectionBox.Bounds.Width}");

                    grid.Width = 1020;   // past the threshold but inside the #1321 margin: hold
                    Layout();
                    Assert.False(tab.HapticsSideArt.IsVisible);

                    grid.Width = 1200;
                    Layout();
                    Assert.True(tab.HapticsSideArt.IsVisible);
                    Assert.Equal(new GridLength(2, GridUnitType.Star), grid.ColumnDefinitions[1].Width);
                    Assert.Equal(780, grid.ColumnDefinitions[0].MaxWidth);
                }
                finally { host.Close(); }
            });
        });
    }

    /// <summary>A buzz the page starts (pattern Play on one toy) ends when the page hides, and a
    /// per-toy test, which drives the provider around the mixer, ends on the panic stop.</summary>
    [Fact]
    public void PagePreviewStopsOnHideAndToyTestStopsOnPanic()
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            EnsureApplication();
            WithHaptics(premium: true, mock: true, (h, _) =>
            {
                h.Settings.Enabled = true;
                Assert.True(h.ConnectAsync().Result);
                var tab = new HapticsTabView();
                var host = new Window { Content = tab };
                host.Show();
                try
                {
                    Assert.True(tab.CmbPatternToy.Items.Count > 1);
                    tab.CmbPatternToy.SelectedIndex = 1;   // one toy: the around-the-mixer path
                    Assert.False(tab.PreviewRunning);
                    tab.BtnPatternPlay.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.True(tab.PreviewRunning);
                    tab.IsVisible = false;
                    Assert.False(tab.PreviewRunning);
                    Assert.True(tab.LastPreview.Wait(3000));   // the cancelled Play really ended (P56)
                    Dispatcher.UIThread.RunJobs();
                    tab.IsVisible = true;

                    // Called synchronously: it has linked the panic token and is parked in its 8 s loop
                    // when it returns, so no wait is needed to know the test is in flight.
                    var key = h.DeviceManager.Devices[0].DeviceKey;
                    var test = h.TestDeviceAsync(key, VibrationMode.Constant, 0.6, 8000);
                    Assert.False(test.IsCompleted);
                    h.PanicStop();
                    Assert.True(test.Wait(3000));
                }
                finally { host.Close(); }
            });
        });
    }

    /// <summary>WPF StudioTabView.Haptics.cs:40-47 + MainWindow.TabNavigation.cs:393: leaving Studio collapses
    /// an ANCESTOR of the haptics page, and WPF's ancestor-aware IsVisible stops the 1 Hz poll and the
    /// toy pattern preview. Avalonia's IsVisible is the page's own, so both kept running.</summary>
    [Fact]
    public void LeavingStudioStopsLiveStatusTimerAndPatternPreview()
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            EnsureApplication();
            WithHaptics(premium: true, mock: true, (h, _) =>
            {
                h.Settings.Enabled = true;
                Assert.True(h.ConnectAsync().Result);
                var tab = new HapticsTabView();
                var studio = new Border { Child = tab };
                var host = new Window { Content = studio };
                host.Show();
                try
                {
                    Assert.NotNull(tab.LiveStatusTimer);
                    tab.CmbPatternToy.SelectedIndex = 1;
                    tab.BtnPatternPlay.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.True(tab.PreviewRunning);

                    studio.IsVisible = false;   // the shell hides StudioTab, not the page
                    Assert.Null(tab.LiveStatusTimer);
                    Assert.False(tab.PreviewRunning);
                    Assert.True(tab.LastPreview.Wait(3000));
                    Dispatcher.UIThread.RunJobs();

                    studio.IsVisible = true;
                    Assert.NotNull(tab.LiveStatusTimer);
                }
                finally { host.Close(); }
            });
        });
    }

    /// <summary>WPF HapticsSetupWindow.xaml.cs, from the Studio rack's "?" (MainWindow.Haptics.cs:668):
    /// pick Mock, Next commits the provider, Connect works without premium (toys are free since
    /// 2026-11-11, HapticsAccess.IsOpen) and connects, lists the (virtual) toys, swaps Connect for Done, Test buzz reaches
    /// the toy, and closing the wizard re-reads the page.</summary>
    [Fact]
    public void SetupWizardFromStudioPicksMockConnectsAndBuzzes() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApplication();
        WithHaptics(premium: false, mock: false, (h, toasts) =>
        {
            var s = h.Settings;
            var oldProvider = s.Provider;
            var shell = new ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow();
            shell.Show();
            ConditioningControlPanel.Avalonia.Views.Windows.HapticsSetupWindow? wiz = null;
            Func<bool> pump(Func<bool> f) => () => { Dispatcher.UIThread.RunJobs(); return f(); };
            void click(Button b) { b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs(); }
            try
            {
                shell.ShowTab("haptics");                                // re-routed to Studio's rack, as on WPF
                Dispatcher.UIThread.RunJobs();
                var page = shell.Named<StudioTabView>("StudioTab")!.HapticsPanel;
                Assert.True(page.IsEffectivelyVisible);
                click(page.BtnHapticsHelp);
                wiz = shell.OwnedWindows.OfType<ConditioningControlPanel.Avalonia.Views.Windows.HapticsSetupWindow>().Single();
                Assert.True(wiz.ProviderPage.IsVisible);
                Assert.False(wiz.BtnPrevious.IsVisible);

                click(wiz.BtnSelectMock);
                Assert.True(wiz.MockGuide.IsVisible && !wiz.LovenseGuide.IsVisible);
                click(wiz.BtnNext);                                    // commits the choice (WPF :67)
                Assert.True(s.V2.Provider("mock").Enabled);
                Assert.Equal(ConditioningControlPanel.Services.Haptics.HapticProviderType.Mock, s.Provider);
                Assert.True(wiz.ConnectPage.IsVisible && wiz.BtnConnect.IsVisible && !wiz.BtnDone.IsVisible);

                // Toys are free (owner 2026-11-11, HapticsAccess.IsOpen): a free account connects too.
                Assert.False(CoreEntitlement.HasPremium);
                click(wiz.BtnConnect);
                Assert.True(Wait(pump(() => wiz.BtnDone.IsVisible)), wiz.TxtConnectStatus.Text);
                Assert.True(h.IsConnected);
                Assert.Equal(ConditioningControlPanel.Localization.Loc.Get("wizard_connect_ok"), wiz.TxtConnectStatus.Text);
                Assert.Equal(h.ConnectedDevices, wiz.WizardDeviceList.ItemsSource!.Cast<string>());
                Assert.True(wiz.TxtConnectResultTitle.IsVisible && wiz.BtnWizardTestBuzz.IsVisible && !wiz.BtnConnect.IsVisible);

                toasts.Clear();
                click(wiz.BtnWizardTestBuzz);
                Assert.True(Wait(pump(() => toasts.Any(t => t.Contains('%')))), string.Join(" | ", toasts));
                Assert.True(Wait(pump(() => wiz.BtnWizardTestBuzz.IsEnabled), 10000));

                s.Enabled = true;                                      // changed behind the page; Done re-reads it
                click(wiz.BtnDone);
                Assert.True(Wait(pump(() => page.ChkHapticsEnabled.IsChecked == true)));
            }
            finally
            {
                wiz?.Close();
                shell.Close();
                s.Provider = oldProvider;
            }
        });
    });

    /// <summary>The page loads real settings, lets a free account Enable (HapticsAccess.IsOpen),
    /// and keeps the failure visible when Intiface is not running, with the button usable again.</summary>
    [Fact]
    public void TabLoadsSettingsAllowsFreeEnableAndFailsConnectGracefully()
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            EnsureApplication();
            WithHaptics(premium: false, mock: false, (h, _) =>
            {
                h.Settings.V2.MasterCap = 0.9;
                var tab = new HapticsTabView();
                var host = new Window { Content = tab };
                host.Show();
                try
                {
                    Assert.Equal(90, tab.SliderHapticMaxPower.Value);
                    Assert.True(tab.HapticMaxPowerWarning.IsVisible);
                    Assert.Equal("ws://127.0.0.1:1", tab.TxtHapticIntifaceUrl.Text);
                    Assert.False(tab.ChkHapticsEnabled.IsChecked);

                    tab.ChkHapticsEnabled.IsChecked = true;                 // no premium: toys are free (HapticsAccess.IsOpen)
                    Dispatcher.UIThread.RunJobs();
                    Assert.True(tab.ChkHapticsEnabled.IsChecked);
                    Assert.True(h.Settings.Enabled);

                    tab.BtnHapticConnect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var deadline = DateTime.UtcNow.AddSeconds(30);
                    do { Dispatcher.UIThread.RunJobs(); Thread.Sleep(50); }
                    while (!tab.BtnHapticConnect.IsEnabled && DateTime.UtcNow < deadline);
                    Dispatcher.UIThread.RunJobs();
                    Assert.True(tab.BtnHapticConnect.IsEnabled);
                    Assert.False(h.IsConnected, $"{h.ProviderName} {h.DeviceManager.Devices.Count} {string.Join(",", h.DeviceManager.Providers.Select(p => p.Key + p.IsConnected))}");
                    Assert.Equal(ConditioningControlPanel.Localization.Loc.Get("label_failed"), tab.TxtHapticStatus.Text);
                    Assert.Equal(ConditioningControlPanel.Localization.Loc.Get("haptics_connect_failed_hint"), tab.TxtHapticDevices.Text);
                    Assert.False(string.IsNullOrWhiteSpace(tab.TxtHapticActivity.Text));
                }
                finally
                {
                    foreach (var w in (Application.Current!.ApplicationLifetime as global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Windows.ToArray() ?? Array.Empty<Window>())
                        if (w != host) w.Close();
                    host.Close();
                }
            });
        });
    }

    [Fact]
    public void SetupWizardSurfacesProviderDiagnosticOnFailedConnect() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApplication();
        WithHaptics(premium: true, mock: false, (h, _) =>
        {
            var wiz = new ConditioningControlPanel.Avalonia.Views.Windows.HapticsSetupWindow();
            wiz.Show();
            Func<bool> pump(Func<bool> f) => () => { Dispatcher.UIThread.RunJobs(); return f(); };
            void click(Button b) { b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs(); }
            try
            {
                click(wiz.BtnSelectButtplug);
                click(wiz.BtnNext);
                click(wiz.BtnConnect);
                Assert.True(Wait(pump(() => wiz.ConnectResultBox.IsVisible && wiz.BtnConnect.IsEnabled), 15000));
                Assert.Equal(ConditioningControlPanel.Localization.Loc.Get("wizard_connect_failed"), wiz.TxtConnectStatus.Text);
                Assert.Contains(ConditioningControlPanel.Localization.Loc.Get("wizard_fail_hint_intiface"), wiz.TxtConnectHint.Text);
                Assert.Contains("Intiface connection failed", wiz.TxtConnectHint.Text);
            }
            finally { wiz.Close(); }
        });
    });
}
