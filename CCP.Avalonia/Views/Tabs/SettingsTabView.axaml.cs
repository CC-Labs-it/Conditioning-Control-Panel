using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using ConditioningControlPanel.Avalonia.Controls;

namespace ConditioningControlPanel.Avalonia.Views.Tabs
{
    /// <summary>
    /// The Dashboard (tab key <c>settings</c>), PORTED from
    /// ConditioningControlPanel/Views/Tabs/SettingsTabView.xaml.cs.
    ///
    /// <para><b>This file is the host only.</b> On WPF all but three of its members are one-line
    /// shims that look up the hosting MainWindow and forward to a MainWindow partial of the same
    /// name - the premium rail, the mosaic wall, the browser card, the account strip and the
    /// quick-toggle pills every one of them. MainWindow is a WPF type, so on this head each shim
    /// is a stub wired to the same control with the same handler name, so the eventual wiring
    /// diffs cleanly.</para>
    ///
    /// <para><b>The three that are NOT shims are ported for real:</b> the marquee's edge-fade
    /// mask (it needs nothing but its own width), the advanced-audio disclosure (purely local -
    /// nothing below it owns state) and starting the one ambient canvas.</para>
    ///
    /// <para>The <c>IsVisibleChanged</c> hook that tells
    /// <c>MainShellWindow.OnDashboardTabVisibilityChanged</c> when the Dashboard comes and goes is
    /// ported (attach + IsVisible) in the constructor.</para>
    /// </summary>
    public partial class SettingsTabView : UserControl
    {
        /// <summary>Width of the marquee's edge fade, in the banner's own units.</summary>
        private const double MarqueeFadePx = 40;

        /// <summary>
        /// Ambient density behind the mosaic. Twin of <c>MainWindow.DashboardFx.cs</c>'s private
        /// <c>MosaicFxIntensity</c> / <c>MosaicFogPuffs</c>, kept to the digit so the wall looks
        /// the same as it does on the WPF head.
        /// </summary>
        private const double MosaicFxIntensity = 0.62;
        private const int MosaicFogPuffs = 3;

        private bool _fxComposed;

        public SettingsTabView()
        {
            InitializeComponent(); // generated: loads the XAML and fills the x:Name fields

            MarqueeFadeHost.SizeChanged += MarqueeFadeHost_SizeChanged;
            HomeBtnAudioAdvanced.IsCheckedChanged += HomeBtnAudioAdvanced_Changed;

            // Composed on first ATTACH rather than in the constructor: the canvas needs a live
            // visual tree to size its layers against. WPF hooked Loaded/IsVisibleChanged;
            // Avalonia's twin for "the tree is up" is AttachedToVisualTree. Views stay
            // instantiated for the app's life, so the _fxComposed guard keeps this to once.
            AttachedToVisualTree += OnDashboardAttached;

            // WPF IsVisibleChanged -> MainWindow.OnDashboardTabVisibilityChanged (the ? box and
            // One Account cards). Attach covers the launch: the app lands here with no IsVisible flip.
            AttachedToVisualTree += (_, _) => NotifyShellVisibility();
            PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) { NotifyShellVisibility(); SyncFoldArrowBreath(); } };

            // WPF SettingsTabView.xaml.cs:60-61,424-435: the Flashes and Bubble Pop tiles wear the v2 pill
            // while a v2 prize of their family is owned (same reads as the favourites rail).
            AttachedToVisualTree += (_, _) => { Platform.PrizeOwnership.Changed += RefreshV2Badges; RefreshV2Badges(); };
            DetachedFromVisualTree += (_, _) => Platform.PrizeOwnership.Changed -= RefreshV2Badges;
            WireStubs();
            InitializeClickChoice();
            InitFavoritesDrawer();
            InitProgramTodayCard();   // the Training Programs "Today" card (SettingsTabView.ProgramToday.cs)
            InitializeMarqueeStrip(); // SettingsTabView.Marquee.cs
            InitTileTitles();         // SettingsTabView.TileTitles.cs (WPF ApplyModFeatureNames)
        }

        // ------------------------------------------------------------------------------
        // The real ports.
        // ------------------------------------------------------------------------------

        internal void RefreshV2Badges() => global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            CardFlash.ShowV2Badge = Platform.PrizeOwnership.FlashV2Owned();
            CardBubblePop.ShowV2Badge = Platform.PrizeOwnership.BubbleV2Owned();
        });

        private void NotifyShellVisibility()
        {
            try { (TopLevel.GetTopLevel(this) as Windows.MainShellWindow)?.OnDashboardTabVisibilityChanged(IsVisible); }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Dashboard visibility hook failed"); }
        }

        private void OnDashboardAttached(object? sender, EventArgs e)
        {
            try
            {
                if (_fxComposed) return;
                _fxComposed = true;

                // The one ambient canvas on the whole Dashboard. Config copied verbatim from
                // MainWindow.DashboardFx.cs:165.
                MosaicFx.StartLayers(new AmbientFxConfig
                {
                    Layers = AmbientFxLayers.FogDrift | AmbientFxLayers.DustField,
                    Intensity = MosaicFxIntensity,
                    FogPuffs = MosaicFogPuffs,
                });

                // The shell registers this canvas as "settings" (MainShellWindow DashboardFx.cs) for park/resume.
            }
            catch (Exception)
            {
                // A missing ambient layer must never take the Dashboard down with it.
            }
        }

        /// <summary>
        /// Rebuilds the marquee's edge-fade mask whenever the banner is resized.
        ///
        /// Self-contained on purpose (no MainWindow hop): it needs nothing but its own width, and
        /// the banner resizes with every window resize. The brush uses ABSOLUTE relative units so
        /// its start/end points are this element's own coordinates rather than a bounding box -
        /// the shipped relative-mapped version was stretched across the marquee text's full
        /// (thousands of pixels wide) bounds, which put its 6% fade entirely off-screen and made
        /// the effect invisible. Absolute mapping also means the fade stays a constant ~40px
        /// instead of growing with the window.
        ///
        /// WPF's <c>BrushMappingMode.Absolute</c> is Avalonia's <c>RelativeUnit.Absolute</c> on
        /// the point itself; there is no Freeze() to call.
        /// </summary>
        private void MarqueeFadeHost_SizeChanged(object? sender, SizeChangedEventArgs e)
        {
            try
            {
                if (sender is not Visual host) return;
                double w = e.NewSize.Width;
                if (double.IsNaN(w) || w <= 16) { host.OpacityMask = null; return; }

                // Never eat more than a quarter of the banner from each side on a narrow window.
                double fade = Math.Min(MarqueeFadePx, w / 4.0);
                double stop = fade / w;

                var brush = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Absolute),
                    EndPoint = new RelativePoint(w, 0, RelativeUnit.Absolute),
                };
                brush.GradientStops.Add(new GradientStop(Colors.Transparent, 0.0));
                brush.GradientStops.Add(new GradientStop(Colors.Black, stop));
                brush.GradientStops.Add(new GradientStop(Colors.Black, 1.0 - stop));
                brush.GradientStops.Add(new GradientStop(Colors.Transparent, 1.0));
                host.OpacityMask = brush;
            }
            catch (Exception)
            {
                // Cosmetic. A mask that cannot be built leaves the banner un-faded, not broken.
            }
        }

        /// <summary>The advanced disclosure. Purely local - nothing below it owns state, so the
        /// shell has no reason to know whether the drawer is open.</summary>
        private void HomeBtnAudioAdvanced_Changed(object? sender, RoutedEventArgs e)
        {
            if (HomeAudioAdvanced == null || HomeBtnAudioAdvanced == null) return;
            HomeAudioAdvanced.IsVisible = HomeBtnAudioAdvanced.IsChecked == true;
        }

        // ------------------------------------------------------------------------------
        // The stubs. Every one of these forwards to a MainWindow partial on the WPF head; the
        // handler NAMES are kept verbatim, because they are the behaviour-parity contract and
        // the wiring is a rename away once those partials reach Core.
        //
        // ponytail: needs MainWindow (DashboardFx, Browser, Login,
        // TeaseCard, TabNavigation) and PremiumFeature - both WPF-head. TierGate is NOT
        // among them any more: CCP.Core/Services/TierGate.cs, over the CoreEntitlement seam.
        //
        // LinkPhoneDialog and LayeredAudioWindow are the only two handlers in the WPF file that
        // do not forward. LayeredAudioWindow is wired (HomeBtnAudioLayers_Click); LinkPhoneDialog
        // is wired too (BtnLinkPhone_Click below).
        // ------------------------------------------------------------------------------
        private void WireStubs()
        {
            // Velvet mosaic. Left-click opens the half's Studio module, right-click toggles it;
            // the three diagonal combo tiles forward per-half. A = the top-left half, B = the
            // bottom-right, as authored in XAML.
            CardFlash.Click += CardFlash_Click;
            CardFlash.ToggleRequested += CardFlash_Toggle;
            CardSubliminal.Click += CardSubliminal_Click;
            CardSubliminal.ToggleRequested += CardSubliminal_Toggle;
            CardBouncingText.Click += CardBouncingText_Click;
            CardBouncingText.ToggleRequested += CardBouncingText_Toggle;
            CardBubblePop.Click += CardBubblePop_Click;
            CardBubblePop.ToggleRequested += CardBubblePop_Toggle;
            CardLockCard.Click += CardLockCard_Click;
            CardLockCard.ToggleRequested += CardLockCard_Toggle;
            ComboVideoBubble.ClickA += ComboVideoBubble_ClickA;
            ComboVideoBubble.ClickB += ComboVideoBubble_ClickB;
            ComboVideoBubble.ToggleA += ComboVideoBubble_ToggleA;
            ComboVideoBubble.ToggleB += ComboVideoBubble_ToggleB;
            ComboSpiralPink.ClickA += ComboSpiralPink_ClickA;
            ComboSpiralPink.ClickB += ComboSpiralPink_ClickB;
            ComboSpiralPink.ToggleA += ComboSpiralPink_ToggleA;
            ComboSpiralPink.ToggleB += ComboSpiralPink_ToggleB;
            ComboMindDrain.ClickA += ComboMindDrain_ClickA;
            ComboMindDrain.ClickB += ComboMindDrain_ClickB;
            ComboMindDrain.ToggleA += ComboMindDrain_ToggleA;
            ComboMindDrain.ToggleB += ComboMindDrain_ToggleB;
            CardMystery.Click += CardMystery_Click;
            MysteryRevealFace.PointerReleased += MysteryRevealFace_Click;
            CardVault.Click += CardVault_Click;
            CardDeeperEditor.Click += CardDeeperEditor_Click;
            LogoBrandFrame.PointerPressed += ImgLogo_MouseLeftButtonDown;
            IntakePassFace.PointerPressed += IntakePassFace_MouseLeftButtonDown;

            // Browser card.
            BrowserLoadingText.PointerPressed += BrowserLoadingText_Click;
            RbBambiCloud.Click += BrowserSiteToggle_Click;
            RbHypnoTube.Click += BrowserSiteToggle_Click;
            BtnReloadBrowser.Click += BtnReloadBrowser_Click;
            BtnBrowserZoomOut.Click += (_, _) => AdjustBrowserZoom(-1);
            BtnBrowserZoomIn.Click += (_, _) => AdjustBrowserZoom(1);
            BrowserWebHost.NavigationCompleted += url => Shell?.OnBrowserNavigationCompleted(url);
            // WPF BrowserService.cs:337 always-on media reporter, and its messages (MainWindow.Browser.cs:1127).
            BrowserWebHost.NavigationFinished += (_, ok) => { if (ok) BrowserWebHost.InvokeScriptAsync(Windows.MainShellWindow.BrowserMediaReporterScript); };
            BrowserWebHost.WebMessage += body => Shell?.OnBrowserMediaMessage(body);
            InitializeDashboardDecoration();
            BtnWebcamTracking.Click += BtnWebcamTracking_Click;
            BtnMuteBrowser.Click += BtnMuteBrowser_Click;
            BtnPopOutBrowser.Click += BtnPopOutBrowser_Click;
            ToggleEnhanceIfPossible.IsCheckedChanged += ToggleEnhanceIfPossible_Changed;
            ChkForceShowBambiCloud.IsCheckedChanged += ChkForceShowBambiCloud_Changed;
            HookBrowserCard();   // SettingsTabView.BrowserCard.cs

            // Home audio card: the same binder as Settings · Audio, so both surfaces write through
            // one path and repaint each other (WPF MainWindow.HomeAudio.cs mirrors instead).
            _ = new Controls.AppSettings.AudioSettingsBinder(this, HomeSliderMaster, HomeTxtMaster, HomeSliderVideoVolume,
                HomeTxtVideoVolume, HomeChkAudioDuck, HomeSliderDuck, HomeTxtDuck, HomeChkExcludeBambiCloudDucking,
                HomeCmbAudioOutputDevice, HomeBtnAudioOutputRefresh, HomeBtnTestAudio);
            HomeBtnAudioLayers.Click += HomeBtnAudioLayers_Click;

            // Account strip (the companion strip went in WPF 210e0e262: the rail has Companion).
            BtnUnifiedLogin.Click += BtnUnifiedLogin_Click;
            BtnQuickLogout.Click += BtnQuickLogout_Click;
            BtnLinkPhone.Click += BtnLinkPhone_Click;
            BtnDiscord.Click += BtnDiscord_Click;
            SyncQuickRichPresence();
            ChkQuickDiscordRichPresence.IsCheckedChanged += ChkDiscordRichPresence_Changed;
            // The Profile privacy switch moved: repaint (WPF syncs both boxes, AccountShell.cs:300).
            AttachedToVisualTree += (_, _) => { App.RichPresenceChanged -= SyncQuickRichPresence; App.RichPresenceChanged += SyncQuickRichPresence; };
            DetachedFromVisualTree += (_, _) => App.RichPresenceChanged -= SyncQuickRichPresence;

            // Quick-toggles row.
            VelvetBtnWebcam.Click += VelvetBtnWebcam_Click;
            VelvetBtnSystem.Click += VelvetBtnSystem_Click;
            VelvetBtnAppInfo.Click += VelvetBtnAppInfo_Click;
            VelvetBtnSchedulerRamp.Click += VelvetBtnSchedulerRamp_Click;
            VelvetBtnCatalogue.Click += VelvetBtnCatalogue_Click;
        }

        /// <summary>WPF's <c>Window.GetWindow(this) is MainWindow mw</c>: the view forwards, the shell decides.</summary>
        private Windows.MainShellWindow? Shell => TopLevel.GetTopLevel(this) as Windows.MainShellWindow;
        // -- velvet mosaic (4x4 hybrid wall) --------------------------------------------
        private void CardFlash_Click(object? sender, RoutedEventArgs e) => Shell?.OpenStudioModule("flash");
        private void CardFlash_Toggle(object? sender, RoutedEventArgs e) => Shell?.ToggleWallFeature("flash");
        private void CardSubliminal_Click(object? sender, RoutedEventArgs e) => Shell?.OpenStudioModule("subliminal");
        private void CardSubliminal_Toggle(object? sender, RoutedEventArgs e) => Shell?.ToggleWallFeature("subliminal");
        private void CardBouncingText_Click(object? sender, RoutedEventArgs e) => Shell?.OpenStudioModule("bouncingtext");
        private void CardBouncingText_Toggle(object? sender, RoutedEventArgs e) => Shell?.ToggleWallFeature("bouncingtext");
        private void CardBubblePop_Click(object? sender, RoutedEventArgs e) => Shell?.OpenStudioModule("bubbles");
        private void CardBubblePop_Toggle(object? sender, RoutedEventArgs e) => Shell?.ToggleWallFeature("bubbles");
        private void CardLockCard_Click(object? sender, RoutedEventArgs e) => Shell?.OpenStudioModule("lockcard");
        private void CardLockCard_Toggle(object? sender, RoutedEventArgs e) => Shell?.ToggleWallFeature("lockcard");
        private void ComboVideoBubble_ClickA(object? sender, RoutedEventArgs e) => Shell?.OpenStudioModule("video");
        private void ComboVideoBubble_ClickB(object? sender, RoutedEventArgs e) => Shell?.OpenStudioModule("bubblecount");
        private void ComboVideoBubble_ToggleA(object? sender, RoutedEventArgs e) => Shell?.ToggleWallFeature("video");
        private void ComboVideoBubble_ToggleB(object? sender, RoutedEventArgs e) => Shell?.ToggleWallFeature("bubblecount");
        private void ComboSpiralPink_ClickA(object? sender, RoutedEventArgs e) => Shell?.OpenStudioModule("spiral");
        private void ComboSpiralPink_ClickB(object? sender, RoutedEventArgs e) => Shell?.OpenStudioModule("pinkfilter");
        private void ComboSpiralPink_ToggleA(object? sender, RoutedEventArgs e) => Shell?.ToggleWallFeature("spiral");
        private void ComboSpiralPink_ToggleB(object? sender, RoutedEventArgs e) => Shell?.ToggleWallFeature("pinkfilter");
        private void ComboMindDrain_ClickA(object? sender, RoutedEventArgs e) => Shell?.OpenStudioModule("mindwipe");
        private void ComboMindDrain_ClickB(object? sender, RoutedEventArgs e) => Shell?.OpenStudioModule("braindrain");
        private void ComboMindDrain_ToggleA(object? sender, RoutedEventArgs e) => Shell?.ToggleWallFeature("mindwipe");
        private void ComboMindDrain_ToggleB(object? sender, RoutedEventArgs e) => Shell?.ToggleWallFeature("braindrain");
        /// <summary>WPF CardMystery_Click (MainWindow.Presets.cs:1084): the ? box navigates to today's free
        /// feature. Navigate, never launch: the gate stays with the destination.</summary>
        internal void CardMystery_Click(object? sender, RoutedEventArgs e)
        {
            if (MysteryTabFor(TodayFreeKey()) is { } tab) Shell?.ShowTab(tab);
        }
        /// <summary>Clicking the revealed face is clicking the box - one navigation, two faces.</summary>
        private void MysteryRevealFace_Click(object? sender, PointerReleasedEventArgs e) => CardMystery_Click(sender, e);

        /// <summary>WPF MainWindow.Presets.cs:1086, :1171: the actual daily pick, not every open grant.</summary>
        internal static string? TodayFreeKey() => CoreEntitlement.DailyFreeKey;

        /// <summary>WPF's key -> tab table, verbatim; Drop days go to the Play door, where the game's card lives.</summary>
        internal static string? MysteryTabFor(string? key) => key switch
        {
            "takeover" => "bambitakeover",
            "awareness" => "awareness",
            "haptics" => "haptics",
            "voice" => "shelistening",
            "fyp" => "fyp",
            "remote" => "remotecontrol",
            "dtrh" => "play",
            _ => null,
        };
        /// <summary>WPF MainWindow.Presets.cs:1126: the Vault tile opens Settings, Account and Plans.</summary>
        private void CardVault_Click(object? sender, RoutedEventArgs e) => Shell?.OpenAppSettingsSection("account");
        /// <summary>WPF CardDeeperEditor_Click (MainWindow.Presets.cs:1121): opens the Deeper page, never the editor.</summary>
        private void CardDeeperEditor_Click(object? sender, RoutedEventArgs e) => Shell?.ShowTab("deeper");
        /// <summary>
        /// WPF ImgLogo_MouseLeftButtonDown (MainWindow.UiUpdates.cs:1189): the Neon Obsession /
        /// Needy Doll achievement track, the bark (rolling 60s click count behind the
        /// click-escalation eggs), the 100-clicks-in-60-seconds easter egg, then the click pulse.
        /// The counter lives on this view because this view owns the click.
        /// </summary>
        private void ImgLogo_MouseLeftButtonDown(object? sender, PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            App.Achievements?.TrackAvatarClick();
            CoreBark.NotifyAvatarClicked();

            if (!_easterEggTriggered)
            {
                var now = DateTime.Now;
                if (_easterEggFirstClick == DateTime.MinValue || (now - _easterEggFirstClick).TotalSeconds > 60)
                {
                    _easterEggFirstClick = now;
                    _easterEggClickCount = 1;
                }
                else if (++_easterEggClickCount >= 100)
                {
                    _easterEggTriggered = true;
                    _ = ShowEasterEgg();
                }
            }

            if (!AmbientFxCanvas.Env.AllowTransitions) return;
            PulseLogo();
        }

        private Helpers.BeatLoop? _logoPulse;
        // WPF MainWindow.UiUpdates.cs:1229-1248: replace the pulse, starting at 1 each click.
        private void PulseLogo()
        {
            _logoPulse?.Stop();
            ImgLogo.RenderTransformOrigin = RelativePoint.Center;
            var scale = new ScaleTransform(1, 1);
            ImgLogo.RenderTransform = scale;
            _logoPulse = new Helpers.BeatLoop(ImgLogo, t =>
            {
                var k = Math.Clamp(t / 0.08, 0, 2);
                scale.ScaleX = scale.ScaleY = 1 + 0.05 * (k <= 1 ? k : 2 - k);
                if (k >= 2) _logoPulse?.Stop();
            });
            _logoPulse.OnParked = () => { _logoPulse.Stop(); scale.ScaleX = scale.ScaleY = 1; };
            _logoPulse.Start();
        }

        /// <summary>WPF ShowEasterEgg (MainWindow.UiUpdates.cs:1951-1983): counts this reader
        /// (-1 on any failure, which hides the reader line), plays the once-ever companion note
        /// clip before opening the modal note, and latches NewYearNoteReactionSeen only when
        /// PlayNoteClip actually starts playback.</summary>
        internal async System.Threading.Tasks.Task ShowEasterEgg()
        {
            try
            {
                int readers = await EasterEggReaders();
                if (TopLevel.GetTopLevel(this) is not Window owner || !owner.IsVisible) return;
                TryPlayNewYearNoteClip();
                await new Views.Windows.EasterEggWindow(readers).ShowDialogSafe(owner);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Easter egg window failed to open");
            }
        }

        // WPF MainWindow.UiUpdates.cs:1972-1978: latch only when PlayNoteClip starts a real clip.
        internal void TryPlayNewYearNoteClip()
        {
            if (CoreSettings.Current.NewYearNoteReactionSeen) return;
            var tube = Shell?.Tube ?? Views.AvatarTube.AvatarTubeWindow.Live;
            if (tube?.PlayNoteClip(NoteClipPath()) == true)
                CoreSettings.Current.NewYearNoteReactionSeen = true;
        }

        /// <summary>Test seam for the reader count (WPF App.ProfileSync.RecordEasterEggReadAsync).</summary>
        internal static Func<System.Threading.Tasks.Task<int>> EasterEggReaders = () => new global::ConditioningControlPanel.Services.V2AuthService().RecordEasterEggReadAsync();

        /// <summary>Test seam for the New Year note clip path (WPF MainWindow.UiUpdates.cs:1974-1975).</summary>
        internal static Func<string> NoteClipPath = () => System.IO.Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "Resources", "sounds", "note_newyear.wav");

        private int _easterEggClickCount;
        private DateTime _easterEggFirstClick = DateTime.MinValue;
        private bool _easterEggTriggered;
        /// <summary>WPF IntakePassFace_MouseLeftButtonDown (MainWindow.UiUpdates.cs:1911): the pass face sits INSIDE
        /// LogoBrandFrame, so the click is marked handled (never a logo poke); a click on its "(?)" belongs to the
        /// help popover; anything else launches through the intake page's own handler, which owns every gate.</summary>
        private void IntakePassFace_MouseLeftButtonDown(object? sender, PointerPressedEventArgs e)
        {
            e.Handled = true;
            LaunchIntakeFromFace(e.Source);
        }

        internal void LaunchIntakeFromFace(object? source)
        {
            if (source is Visual src && (ReferenceEquals(src, BtnIntakePassHelp) || BtnIntakePassHelp.IsVisualAncestorOf(src))) return;
            try { Shell?.Named<GradedIntakeTabView>("GradedIntakeTab")?.BtnStartIntake_Click(this, new RoutedEventArgs()); }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Intake pass tile: launch from Dashboard card failed"); }
        }

        // -- browser card ---------------------------------------------------------------
        private void BrowserLoadingText_Click(object? sender, PointerPressedEventArgs e) => OnBrowserPromptClick();   // SettingsTabView.BrowserCard.cs
        private void BrowserSiteToggle_Click(object? sender, RoutedEventArgs e) => Shell?.BrowserSiteToggle_Click(sender, e);
        private void BtnReloadBrowser_Click(object? sender, RoutedEventArgs e) => Shell?.BtnReloadBrowser_Click(sender, e);

        // WPF MainWindow.Browser.cs AdjustBrowserZoom: only an available browser receives a step.
        private void AdjustBrowserZoom(int direction) => BrowserWebHost.StepBrowserZoom(direction);
        // Webcam, Mute, Pop out, Enhance and the BambiCloud override: SettingsTabView.BrowserCard.cs.

        // -- home audio card ------------------------------------------------------------
        /// <summary>Self-contained on the old dashboard too - it only opens a window.</summary>
        private void HomeBtnAudioLayers_Click(object? sender, RoutedEventArgs e)
            => Windows.LayeredAudioWindow.Open(this);

        // -- account strip ---------------------------------------------------------------
        private async void BtnUnifiedLogin_Click(object? sender, RoutedEventArgs e)
        {
            if (TopLevel.GetTopLevel(this) is Windows.MainShellWindow mw) await mw.OpenUnifiedLoginDialog();
        }
        private void BtnQuickLogout_Click(object? sender, RoutedEventArgs e) => (TopLevel.GetTopLevel(this) as Windows.MainShellWindow)?.Logout();
        /// <summary>WPF SettingsTabView.BtnLinkPhone_Click: the modal one-time phone-link code.</summary>
        private async void BtnLinkPhone_Click(object? sender, RoutedEventArgs e)
            => await new Dialogs.LinkPhoneDialog().ShowDialogSafe(TopLevel.GetTopLevel(this) as Window);
        private void BtnDiscord_Click(object? sender, RoutedEventArgs e) => (TopLevel.GetTopLevel(this) as Windows.MainShellWindow)?.BtnDiscord_Click(sender, e);

        private bool _syncingRichPresence;

        /// <summary>Seeds the quick checkbox from settings without running its handler.</summary>
        internal void SyncQuickRichPresence() => SyncQuickRichPresenceTo(CoreSettings.Current.DiscordRichPresenceEnabled);

        /// <summary>WPF ChkDiscordRichPresence_Changed (MainWindow.AccountShell.cs:279-316): refused, with
        /// the reason, unless a Discord is linked; otherwise the setting is written and the presence
        /// client armed or dropped (App.ApplyRichPresence), which repaints the Profile switch.</summary>
        internal void ChkDiscordRichPresence_Changed(object? sender, RoutedEventArgs e)
        {
            if (_syncingRichPresence) return;
            try
            {
                var s = CoreSettings.Current;
                bool on = ChkQuickDiscordRichPresence.IsChecked == true;
                if (on && !s.HasLinkedDiscord)
                {
                    SyncQuickRichPresenceTo(false);
                    if (TopLevel.GetTopLevel(this) is Window { IsVisible: true } owner && !SuppressDialogsForTest)
                        _ = Dialogs.MessageDialog.ShowAsync(owner, "Discord Not Linked",   // WPF's literal title
                            ConditioningControlPanel.Localization.Loc.Get("msg_discord_rich_presence_requires_a_linked_disco"));
                    return;
                }
                if (s.DiscordRichPresenceEnabled == on) return;
                s.DiscordRichPresenceEnabled = on;
                CoreSettings.Save();
                App.ApplyRichPresence();
                Serilog.Log.Information("Discord Rich Presence {Status}", on ? "enabled" : "disabled");
            }
            catch (Exception ex) { Serilog.Log.Warning(ex, "ChkDiscordRichPresence_Changed failed"); }
        }

        private void SyncQuickRichPresenceTo(bool value)
        {
            _syncingRichPresence = true;
            try { ChkQuickDiscordRichPresence.IsChecked = value; }
            finally { _syncingRichPresence = false; }
        }

        /// <summary>Test seam: a headless run answers no dialogs.</summary>
        internal static bool SuppressDialogsForTest;

        // -- quick-toggles row -----------------------------------------------------------
        /// <summary>WPF VelvetBtnWebcam_Click (MainWindow.Presets.cs:1475): the bark this pill always fired, then Settings > Devices.</summary>
        internal void VelvetBtnWebcam_Click(object? sender, RoutedEventArgs e)
        {
            try { CoreBark.NotifyFeatureOpened("Webcam"); } catch (Exception ex) { Serilog.Log.Debug("webcam bark: {E}", ex.Message); }
            Shell?.OpenDeviceSettings();
        }
        /// <summary>Quick-toggles row · "System". This pill is the ONLY route to
        /// <c>MainWindow.CardSystem_Click</c> since the mosaic tile was deleted; since the nav rework
        /// it opens Settings > Monitors with the bark it always fired (WPF MainWindow.Presets.cs:1450).</summary>
        internal void VelvetBtnSystem_Click(object? sender, RoutedEventArgs e)
        {
            try { CoreBark.NotifyFeatureOpened("System"); } catch (Exception ex) { Serilog.Log.Debug("system bark: {E}", ex.Message); }
            Shell?.OpenAppSettingsSection("monitors");
        }

        /// <summary>WPF VelvetBtnAppInfo_Click (MainWindow.Presets.cs:1482): About + support forms in the feature
        /// popup; a second click replaces the first.</summary>
        internal void VelvetBtnAppInfo_Click(object? sender, RoutedEventArgs e)
        {
            AppInfoPopup?.Close();
            var popup = new Features.FeaturePopupWindow(new Features.AppInfoFeatureControl(),
                ConditioningControlPanel.Localization.Loc.Get("label_app_info"), glyph: IconKind.Info);
            var shell = Shell;
            popup.Closed += (_, _) =>
            {
                if (ReferenceEquals(AppInfoPopup, popup)) AppInfoPopup = null;
                try
                {
                    if (shell?.WindowState == WindowState.Minimized) shell.WindowState = WindowState.Normal;
                    shell?.Activate();
                }
                catch { /* window may be shutting down */ }
            };
            AppInfoPopup = popup;
            if (TopLevel.GetTopLevel(this) is Window { IsVisible: true } owner) popup.Show(owner);
            else popup.Show();
        }

        internal Features.FeaturePopupWindow? AppInfoPopup { get; private set; }
        private void VelvetBtnSchedulerRamp_Click(object? sender, RoutedEventArgs e) => Shell?.OpenStudioModule("scheduler");
        private void VelvetBtnCatalogue_Click(object? sender, RoutedEventArgs e) => Shell?.BtnCatalogue_Click(sender, e);

        /// <summary>
        /// Opens the head's diagnostics window. A second window rather than a swap, so the shell
        /// keeps its state and the diagnostics window's own Back button is just a Close.
        /// Re-entrant: a second click focuses the window that is already open instead of stacking
        /// duplicates.
        /// </summary>
        private void BtnOpenDiagnostics_Click(object? sender, RoutedEventArgs e)
        {
            if (_diagnostics is { } open)
            {
                open.Activate();
                return;
            }

            var owner = TopLevel.GetTopLevel(this) as Window;
            _diagnostics = new MainWindow();
            _diagnostics.Closed += (_, _) => _diagnostics = null;

            if (owner is not null) _diagnostics.Show(owner);
            else _diagnostics.Show();
        }

        private MainWindow? _diagnostics;
    }
}
