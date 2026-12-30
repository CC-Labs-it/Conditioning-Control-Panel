// PORTED from ConditioningControlPanel/MainWindow/MainWindow.TabNavigation.cs (1,174 lines),
// the part of it that is navigation.
//
// What is REAL here: ShowTab (hide every tab panel, show one, light the rail row that owns it -
// MainShellWindow.NavRail.cs is the section rail). SwitchTabFx
// is real too, and runs inside ShowTab (MainShellWindow.AmbientFx.cs).
//
// What is NOT, on purpose, each named so it is not lost silently:
//   - Transition choreography lives in MainShellWindow.TabTransitions.cs. Season shimmer,
//     skill-tree air and vault motion park with IsVisible. RefreshEntitlementVeils owns the
//     tab half of UpdatePatreonUI, AccountSettingsSection owns its account half.
//   - AvailableSubjects StopPolling/LeaveLobbyTab (WPF :391-392): the lobby lease WPF takes in
//     EnterLobbyTab and drops in LeaveLobbyTab (MainWindow.Lobby.cs:83-96) is taken and dropped by
//     AvailableSubjectsTabView.SyncWatch on the page's own visibility (LobbyPageTests). StopPolling is a
//     WPF dead path: nothing in WPF calls AvailableSubjectsService.StartPolling, so it never polls.
//     (WPF BtnPresets_Click's RefreshPresetsList is dead: no XAML names the handler.)
//     The FIVE that do not are restored in OnTabShown below:
//       * StudioTab.OnTabShown() for "studio" and StudioTab.FocusRackEntry("haptics") for the
//         haptics alias - ported view state on StudioTabView. Without the second, ShowTab("haptics")
//         landed on the rack's last selection instead of the Haptics module, and OpenStudioModule
//         routes haptics through it.
//       * RefreshSessionFeatureLock() on "settings", "studio" and "haptics" - the same three cases
//         WPF calls it from (MainWindow.TabNavigation.cs:260/476/501). It is real and idempotent on
//         this head (MainShellWindow.SessionFeatureLock.cs) and is re-derived, never latched, so
//         arriving at a tab cannot find a stale lock.
//       * UpdateProfileSharingSummary() on "discord" - see the case itself for why it lands here
//         and not in the FX partial WPF reaches it through.
//       * HasSeenProgramsTab and ProgramsIntroPopup.ShowIfFirstTime on "programs".
//   - The Bark and EmiDesk open-counter hooks run in ShowTab, as on WPF.
//   - The keys that are WINDOWS, not tabs, and the one launcher door: "patreon" (Settings · Account,
//     as WPF ShowAppInfoPopup - wired), "fyp" (OpenFypFeed), "justdrop" (the shop host).
//     fyp opens the feed (GameWindow.Fyp.cs); justdrop opens its GameWindow (MainShellWindow.JustDrop.cs). The "webapp" door is
//     wired through the Play Games card (OpenPlayWebApp).
//
// Every panel and door is resolved by x:Name through FindControl, never by generated field, so
// a panel this head does not carry is skipped rather than a compile error.
//
// THAT IS NOT OPTIONAL ON THIS WINDOW. MainShellWindow.axaml.cs:87 loads with
// AvaloniaXamlLoader.Load(this), which - unlike the generated InitializeComponent - never assigns
// the x:Name fields. So `AppSettingsTab`, `StudioTab`, `SettingsTab` and `MainTutorialOverlay`
// COMPILE and are always null at runtime: a `?.` on one is a silent no-op, not a safe guard.
// Named<T>() below is the only way to reach a control of this window from any of its partials.
//
// AND THE HAZARD IS NOT CONFINED TO THIS WINDOW. An earlier revision of this header claimed "the
// tab views themselves do call InitializeComponent, so THEIR fields are real once found". That was
// never true of all of them: DiscordTabView, PlayTabView, QuestsTabView and PresetsTabView loaded
// the same way, so their named fields were null too and anything reaching in through a field of
// theirs was the same silent no-op one level down. DiscordTabView is fixed at the source (its ctor
// now calls InitializeComponent). The other three are NOT this layer's to touch and are still on
// AvaloniaXamlLoader.Load - reach into them with FindControl, never with a field, until they are.
// The general rule for any file: grep the view's ctor before you trust one of its x:Name fields.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.UI;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        /// <summary>The one way to reach a control of this window - see the header. Cheap: a
        /// namescope dictionary lookup, no tree walk.</summary>
        internal T? Named<T>(string name) where T : Control => this.FindControl<T>(name);

        /// <summary>The Settings door, and the effects rack. Resolved on every read for the same
        /// reason: the generated fields of this window are never assigned.</summary>
        internal Tabs.AppSettingsTabView? AppSettingsPage => Named<Tabs.AppSettingsTabView>("AppSettingsTab");
        internal Tabs.StudioTabView? StudioRack => Named<Tabs.StudioTabView>("StudioTab");

        /// <summary>The Companion tab's collapsed room, which owns the zones until a page adopts them.</summary>
        internal Controls.Companion.CompanionRoomView? RoomView() =>
            Named<Tabs.CompanionTabView>("CompanionTab")?.FindControl<Controls.Companion.CompanionRoomView>("Room");

        /// <summary>The tab key currently shown, lower-case. "settings" until the first switch,
        /// which is the panel the XAML leaves visible.</summary>
        internal string CurrentTab { get; private set; } = "settings";

        /// <summary>The tab shown before the current one (the Play zone scroll reads it).</summary>
        private string _tabBefore = "settings";

        /// <summary>Tab key -> the x:Name of the panel it shows. Aliases point at one panel:
        /// "lab" is the old name for the Play card wall, "haptics" is a module inside Studio,
        /// "progression" is a section of Settings. Same table as the WPF switch.</summary>
        private static readonly Dictionary<string, string> TabPanels = new(StringComparer.Ordinal)
        {
            ["settings"] = "SettingsTab",        ["progression"] = "SettingsTab",
            ["presets"] = "PresetsTab",          ["quests"] = "QuestsTab",
            ["programs"] = "ProgramsTab",        ["enhancements"] = "EnhancementsTab",
            ["deeper"] = "DeeperTab",            ["achievements"] = "AchievementsTab",
            ["companion"] = "CompanionTab",      ["companionai"] = "CompanionAiTab", ["play"] = "PlayTab",  ["lab"] = "PlayTab",
            ["leaderboard"] = "LeaderboardTab",  ["assets"] = "AssetsTab",
            ["discord"] = "DiscordTab",          ["awareness"] = "AwarenessTab",
            ["remotecontrol"] = "RemoteControlTab", ["availablesubjects"] = "AvailableSubjectsTab",
            ["bambitakeover"] = "BambiTakeoverTab", ["studio"] = "StudioTab", ["haptics"] = "StudioTab",
            ["lockdown"] = "LockdownTab",        ["blinktrainer"] = "BlinkTrainerTab",
            ["shelistening"] = "SheListeningTab", ["gradedintake"] = "GradedIntakeTab",
            ["appsettings"] = "AppSettingsTab",  ["spiral"] = "SpiralTab",
            ["premium"] = "ExclusivesTab", ["chaster"] = "ChasterTab",
            ["friends"] = "FriendsTab",          ["leash"] = "LeashTab",
            // WPF 7.4.7 MainWindow.Vr.cs RegisterVrTab: the VR page, a hidden Play-section tab (Core NavSections, tier 2).
            ["vr"] = "VrTab",
            ["catalogue"] = "CatalogueTab",
            // Nav rework zone pills (WPF MainWindow.TabNavigation.cs:521/572/666): places inside a page.
            ["playeyes"] = "PlayTab", ["playsessions"] = "PlayTab", ["folders"] = "AssetsTab", ["ramp"] = "StudioTab",
            // WPF 5681c132a: v2 collapses the room, so these three are pages of their own (MainWindow.CompanionTabs.cs).
            ["personality"] = "CompanionPersonalityTab", ["permissions"] = "CompanionPermissionsTab", ["companionlinks"] = "CompanionLinksTab",
        };

        /// <summary>Companion > AI, scrolled to the Local AI section: every "set up local AI" ends here.</summary>
        internal void ShowLocalAi()
        {
            ShowTab("companionai");
            global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (Named<Controls.Companion.Pages.AiPage>("CompanionAiTab") is not { } page) return;
                page.UpdateLayout();   // a first visit has no positions to scroll to yet
                page.FindControl<Control>("LocalAi")?.BringIntoView();
            });
        }

        internal Control? TabRoot(string tab) => TabPanels.TryGetValue(tab, out var name) ? Named<Control>(name) : null;

        /// <summary>Keys that open a window or a service rather than a tab. ShowTab leaves the
        /// current tab alone for them, as WPF does; the launch itself is not on this head yet.</summary>
        private static readonly HashSet<string> WindowKeys = new(StringComparer.Ordinal)
            { "patreon", "fyp", "justdrop", "webapp" };

        /// <summary>
        /// A live tab key mapped onto the BARK key it must keep announcing itself with. Copied from
        /// WPF's <c>BarkTabAliases</c> (MainWindow.TabNavigation.cs:83) and it is head-side by
        /// nature: Phase 6 retired the Lab page into the Play door, every built-in mod has a
        /// `nav_lab` rule keyed `tab_eq: "lab"`, and every third-party .ccpmod on disk carries its
        /// own copy we can never edit. Deriving the bark key from the live key would fire nothing.
        /// <para>ShowTab("lab") still works as a permanent alias and fires "lab" directly, so it is
        /// deliberately NOT an entry here.</para>
        /// </summary>
        private static readonly Dictionary<string, string> BarkTabAliases =
            new(StringComparer.OrdinalIgnoreCase)
            {
                ["play"] = "lab",
                // WPF MainWindow.TabNavigation.cs:93 (declutter wave 2): Play lands on Eyes and "lab"
                // rewrites to "playeyes" (:280), so both keep announcing as "lab".
                ["playeyes"] = "lab",
                // WPF MainWindow.TabNavigation.cs:96 (polish 12): a rule keyed `tab_eq: "exclusives"` still hears the vault opening.
                ["premium"] = "exclusives",
            };

        /// <summary>Old keys that land on their new home without a word (WPF MainWindow.SectionChrome.cs
        /// SilentRedirectKeys): "exclusives" is the Premium page again, Home > Premium (Core NavSections.Redirects).</summary>
        internal static readonly string[] SilentRedirectKeys = { "exclusives" };

        /// <summary>
        /// Shows one tab and hides the rest, and lights the rail row that owns it. Case-insensitive
        /// at the door for the same reason WPF is: a deep link or a mod that says "Settings" must
        /// not land on a blank page. An unknown key is a no-op that keeps the current tab, never a
        /// page with nothing on it.
        /// </summary>
        internal void ShowTab(string? tab)
        {
            tab = (tab ?? string.Empty).ToLowerInvariant();
            using var timing = TabSwitchTiming.Start(tab, TabSwitchMeasured);
            // WPF :228 TryRedirectSilentTab, at the door before anything counts the old key.
            if (Array.IndexOf(SilentRedirectKeys, tab) >= 0
                && Services.UI.NavSections.Redirects.TryGetValue(tab, out var moved)) { ShowTab(moved.Tab); return; }
            if (TryRedirectMovedTab(tab)) return;   // WPF :229, "together" -> Social > Lobby with the note
            // Declutter wave 2 (WPF TabNavigation.cs:257): a key whose page moved to the launcher
            // ("play", the old Games pill) opens that launcher door through the one seam and
            // leaves the tab on screen alone, like the window keys below.
            if (Services.UI.NavSections.LauncherDoorFor(tab) is { } launcherDoor)
            {
                // A refused door keeps the panel and shows the launcher veil line on every click.
                if (!Services.UI.PanelDoorLink.Open(launcherDoor))
                {
                    try { PageStrip?.ShowMovedNote(Loc.Get(PanelDoorLink.LockdownLineKey)); }
                    catch (Exception ex) { Serilog.Log.Debug("Door locked note failed: {E}", ex.Message); }
                }
                return;
            }
            // "lab" (bark rules, tutorial steps, deep links) was the Lab page: gaze, blink,
            // lockdown. Those live on Play > Eyes and Sessions, so it lands on Play's first pill.
            if (tab == "lab") tab = "playeyes";
            // The dashboard's RECENT rail, at the door before the intercepts (WPF :121), so a
            // window key counts as an open like any tab (MainShellWindow.FavoritesRail.cs).
            NoteDestinationOpened(tab, deferRail: TabPanels.ContainsKey(tab));
            timing?.Mark("recent");
            // WPF ShowTab("patreon") -> ShowAppInfoPopup -> ShowAccountSettings (MainWindow.TabNavigation.cs:126,
            // MainWindow.AccountShell.cs:73): Settings, scrolled to Account. Before the bark, as there.
            if (tab == "patreon") { OpenAppSettingsSection("account"); return; }
            // WPF :248 "fyp" is a window: OpenFypFeed (MainWindow.Lab.cs:234) demands premium, then the feed
            // opens; here the gate is the Game spec's (GameWindow.Fyp.cs) and the feed is a GameWindow.
            if (tab == "fyp") { Games.GameWindow.OpenFypFeed(); return; }
            // WPF :264-272: the door's own refusal, then the shop window. Before the bark, as there.
            if (tab == "justdrop") { OpenJustDrop(); return; }
            if (WindowKeys.Contains(tab)) return;                 // a window, not a tab - see header

            // WPF refuses an unknown key before the bark hook (TabNavigation.cs:274-295).
            // The head's panel table owns which destinations actually exist here.
            if (!TabPanels.TryGetValue(tab, out var target))
            {
                Serilog.Log.Warning("ShowTab({Tab}) ignored: no such tab", tab);
                return;
            }

            // Window launchers have already returned. Real tabs keep their legacy bark aliases.
            CoreBark.NotifyTabNavigated(BarkTabAliases.TryGetValue(tab, out var barkTab) ? barkTab : tab);

            EmiDesk.EmiTargets.NoteTabOpened(tab); // WPF counts after the bark hook (TabNavigation.cs:298).
            timing?.Mark("bark-and-routing");

            FadeLeavingTab(target);
            foreach (var name in new HashSet<string>(TabPanels.Values))
            {
                var panel = name == target ? this.FindControl<Control>(name) : NamedIfCreated<Control>(name);
                if (panel is not null) panel.IsVisible = name == target;
            }
            timing?.Mark("visibility");
            // WPF AnimateTabIn on every arm of the switch (MainShellWindow.TabTransitions.cs).
            AnimateTabIn(this.FindControl<Control>(target), tab);
            StartLeavingTabFade();
            timing?.Mark("tab-transition");
            NoteTabHistory(tab); // back/forward (MainShellWindow.TabHistory.cs); unknown keys never reach it
            _tabBefore = CurrentTab;
            CurrentTab = tab;
            DiscoveryPageChanged();
            AssetsNudgePageChanged(tab);
            NeonNudgePageChanged(tab);
            timing?.Mark("history");
            RefreshSectionRail(tab); // the lit rail row (MainShellWindow.NavRail.cs)
            timing?.Mark("nav-rail");
            SwitchTabFx(tab);
            timing?.Mark("ambient-fx");
            SyncSectionChrome(tab); // the pill strip + breadcrumb (MainShellWindow.SectionChrome.cs)
            timing?.Mark("section-chrome");
            // A tooltip opened by a stationary pointer outlives the tab it belongs to, because
            // nothing ever moved the pointer off its owner. Same call, same place, as WPF's
            // MainWindow.TabNavigation.cs:186 (MainShellWindow.ToolTipHygiene.cs).
            CloseStaleToolTip();
            timing?.Mark("tooltip");
            OnTabShown(tab, timing);
            timing?.Mark("tab-hooks");
            // Declutter wave 1: the header banner is Home's alone (Core HeaderBannerRule.ShowsOnTab).
            ApplyHeaderBannerForTab(tab);
        }

        /// <summary>
        /// The per-tab side effects that resolve on this head. Guarded as a whole: an entry-time
        /// repaint must never cost the navigation that asked for it.
        /// </summary>
        private void OnTabShown(string tab, TabSwitchTiming? timing)
        {
            try
            {
                RefreshEntitlementVeils();
                timing?.Mark("entitlements");
                switch (tab)
                {
                    // WPF re-derives the session feature lock on the way into each of these
                    // three (MainWindow.TabNavigation.cs:260/476/501): the Dashboard and the rack
                    // both host real dose dials, so a lock that was latched rather than re-derived
                    // could survive a crash, an abort or an out-of-order session event.
                    case "settings":
                        RefreshFavoritesRail(reuseChips: true);
                        timing?.Mark("settings-favorites");
                        // Re-derive on entry, but do not sweep the off-screen rack and tabs
                        // again when the last complete paint was already unlocked. Active
                        // locks still repaint so their reason/dose changes remain visible.
                        RefreshSessionFeatureLock(force: IsSessionFeatureLockActive);
                        timing?.Mark("settings-session-lock");
                        RefreshIntakePassTile();
                        timing?.Mark("settings-intake");
                        // No "Today's Free Feature" card on the way in (owner, 2026-12-11): the Dashboard box says it.
                        break;
                    case "progression": RefreshFavoritesRail(reuseChips: true); break; // WPF TabNavigation.cs:308 (RefreshDashboardRail)
                    case "studio": StudioRack?.OnTabShown(); RefreshSessionFeatureLock(); MaybeShowFeatureIntro("studio-rack", "studio"); break;
                    case "haptics": StudioRack?.FocusRackEntry("haptics"); RefreshSessionFeatureLock(); MaybeShowFeatureIntro("haptics"); break;
                    // WPF :666, the "Scheduler & Ramp" zone pill: the rack's scheduler module.
                    case "ramp": StudioRack?.FocusRackEntry("scheduler"); RefreshSessionFeatureLock(); break;
                    // WPF ShowTab -> SyncCompanionTabUI (CompanionTab.cs:67,79) re-reads the hero and the engine,
                    // even on a re-selection where the room sees no visibility edge (#3971, #4010).
                    case "companion":
                        if (RoomView() is { } room)
                        {
                            room.HeroZone.ApplyAvatarArt();
                            if (room.EngineZone.DataContext is Controls.Companion.EngineRoomVm engine) engine.Sync();
                        }
                        break;
                    // WPF MainWindow.CompanionTabs.cs NavTabHost(..., OnShown): each page adopts the collapsed room's live zones.
                    case "personality": Named<Controls.Companion.Pages.PersonalityPage>("CompanionPersonalityTab")?.OnShown(RoomView()); break;
                    case "permissions": Named<Controls.Companion.Pages.PermissionsPage>("CompanionPermissionsTab")?.OnShown(RoomView()); break;
                    case "companionlinks": Named<Controls.Companion.Pages.LinksPage>("CompanionLinksTab")?.OnShown(RoomView()); break;

                    // WPF MainWindow.TabNavigation.cs:420/457/527/534 - the door tour cards (studio-rack: :505, case "studio").
                    case "play": case "lab": case "playeyes": case "playsessions":
                        MaybeShowFeatureIntro("play-wall", "play");
                        // Declutter wave 2 (WPF :589): Eyes is the landing, so only its pill scrolls
                        // to it; a rail door or default landing shows the page from the top.
                        var zone = Services.UI.NavSections.PlayLandingScroll(tab, _playZoneFromPill);
                        if (zone == "top") Named<Tabs.PlayTabView>("PlayTab")?.ScrollToTop();
                        else if (zone != null) Named<Tabs.PlayTabView>("PlayTab")?.ScrollToZone(zone);
                        // Someone who came for the games (Play's remembered tab was the old Games
                        // pill) is told where it went, on the shared three-hit budget.
                        if (_playCameForGames) global::Avalonia.Threading.Dispatcher.UIThread.Post(ShowGamesMovedNote);
                        break;
                    // WPF AwarenessTabView.Companion.cs HostCompanionPrivacy: the collapsed room's privacy card.
                    case "awareness": Named<Tabs.AwarenessTabView>("AwarenessTab")?.HostCompanionPrivacy(RoomView()); MaybeShowFeatureIntro("awareness"); break;
                    // WPF MainWindow.CompanionTabs.cs NavTabHost("companionai", OnShown): borrow the room's live zones.
                    case "companionai":
                        Named<Controls.Companion.Pages.AiPage>("CompanionAiTab")?.OnShown(RoomView());
                        break;
                    // WPF MainWindow.TabNavigation.cs:698-702 refreshes both on every visit.
                    case "gradedintake":
                        if (Named<Tabs.GradedIntakeTabView>("GradedIntakeTab") is { } intake)
                        {
                            intake.RefreshGradedIntakeGate();
                            intake.RefreshPastQuizzes();
                        }
                        break;
                    case "lockdown": MaybeShowFeatureIntro("lockdown"); break;
                    case "blinktrainer":
                        // WPF refreshes on every ShowTab. Coming from another tab the view's own
                        // IsVisible hook already did; only a re-visit of the visible page needs it.
                        if (_tabBefore == "blinktrainer") Named<Tabs.BlinkTrainerTabView>("BlinkTrainerTab")?.Refresh();
                        MaybeShowFeatureIntro("blinktrainer");
                        break;
                    // WPF :581 - only once the room shows the map (its IsVisible hook re-read the gates).
                    case "spiral":
                        // WPF MainWindow.TabNavigation.cs:725: also refresh on same-tab navigation.
                        Named<Tabs.SpiralTabView>("SpiralTab")?.OnTabShown();
                        if (Named<Tabs.SpiralTabView>("SpiralTab")?.IsShowingSpiral == true)
                            MaybeShowFeatureIntro("descent-spiral", "spiral");
                        break;

                    // WPF DiscordTabView IsVisibleChanged -> MainWindow.ProfileFx.cs:OnProfileTabVisibilityChanged
                    // (incoming tab): sharing footer, share-button gate, me-first, OG loop + card stagger.
                    // Its vat poll half runs from the page's IsVisible hook (MainShellWindow.ProfileVat.cs).
                    // WPF TabNavigation.cs:641 UpdateDiscordTabUI on every show: your own name in the search box and your
                    // own card with fresh stats. Me-first runs after it, so (as on WPF) it never finds the card empty.
                    case "discord": UpdateProfileSharingSummary(); RefreshProfileShareButton(); ProfilePage?.UpdateDiscordTabUI(); ProfilePage?.EnsureProfileMeFirst(); OnProfileTabShownFx(); MaybeShowFeatureIntro("profile-hub", "discord"); break;

                    // WPF MainWindow.TabNavigation.cs:292/367: throttled share-status polls on tab open.
                    case "presets":
                        // Arrival refresh runs in the view before its stagger. A visible-tab revisit has no visibility event.
                        if (_tabBefore == "presets") RefreshTakeawayShelf();
                        _ = CheckCatalogueSubmissionStatusesAsync(CatalogueKindPresets);
                        _ = CheckCatalogueSubmissionStatusesAsync(CatalogueKindSessions);
                        break;
                    // WPF TabNavigation.cs:531-534: every door rescans the library, then selects
                    // play-only view unless ShowDeeperEditorLayout requested the full layout.
                    case "deeper":
                        InitializeDeeperHub();
                        ApplyDeeperLayoutForVisit();
                        _ = CheckDeeperSubmissionStatusesAsync();
                        break;

                    // WPF MainWindow.TabNavigation.cs:429: every show re-fetches the board (read-only).
                    // No Season Recap re-view: seasons are retired and WPF 7.4.5 never shows the button.
                    case "leaderboard": _ = Named<Tabs.LeaderboardTabView>("LeaderboardTab")?.RefreshLeaderboardAsync(); break;
                    // WPF MainWindow.SocialTabs.cs: subscribe and ask for a fresh list (the page folds itself on hide).
                    case "friends": Named<Tabs.FriendsTabView>("FriendsTab")?.OnShown(); break;
                    case "leash": Named<Tabs.LeashTabView>("LeashTab")?.OnShown(); break;
                    // WPF MainWindow.Vr.cs NavTabHost("vr", OnShown: OnVrPageShown): paint, release a panic hold, poll the headset.
                    case "vr": OnVrPageShown(); break;

                    // WPF MainWindow.Exclusives.cs RefreshExclusivesTab "on tab show": gates can move between visits.
                    case "premium": RefreshExclusivesTab(); Named<Tabs.ExclusivesTabView>("ExclusivesTab")?.PlayVaultEntrance(); break;
                    // WPF MainWindow.TabNavigation.cs:588-593 (AnimateTabIn is the header's ponytail).
                    case "chaster": Named<Tabs.ChasterTabView>("ChasterTab")?.OnTabShown(); break;
                    // WPF MainWindow.TabNavigation.cs:433-438: rescan the library, re-sync presets, AssetsFx entrance.
                    case "assets":
                        Named<Tabs.AssetsTabView>("AssetsTab")?.SetZoneFocus(null);
                        Named<Tabs.AssetsTabView>("AssetsTab")?.OnTabShown();
                        break;
                    // WPF :572-581: "folders" is a zone of the same page; scroll + focus + glow the chip. It has no pill
                    // since 2026-12-24, so the Assets pill is lit.
                    case "folders":
                        Named<Tabs.AssetsTabView>("AssetsTab")?.OnTabShown();
                        Named<Tabs.AssetsTabView>("AssetsTab")?.ScrollToZone("folders");
                        break;
                    case "catalogue": Named<Tabs.CatalogueTabView>("CatalogueTab")?.OnTabShown(); break;
                    // WPF AccountSettingsSection IsVisibleChanged: a login behind another door is never shown stale.
                    case "appsettings": AppSettingsPage?.RefreshSections(); break;
                    // WPF MainWindow.SheListening.cs RefreshSheListeningTab "called on tab show".
                    case "shelistening": RefreshSheListeningTab(); MaybeShowFeatureIntro("shelistening"); break;

                    // WPF MainWindow.TabNavigation.cs:324-337: spend the tab's seen-flag on any
                    // route in, then the one-time explainer on top of the tab just shown.
                    case "programs":
                        if (!CoreSettings.Current.HasSeenProgramsTab)
                        {
                            CoreSettings.Current.HasSeenProgramsTab = true;
                            StopNavDoorHeaderPulse("programs"); // WPF :453 StopProgramsTabPulse
                            CoreSettings.Save();
                        }
                        ProgramsIntroPopup.ShowIfFirstTime(this);
                        break;
                }
            }
            catch { /* a navigation must never throw */ }
        }

        /// <summary>WPF MaybeShowFeatureIntro (MainWindow.TabNavigation.cs:1094): through the
        /// startup ladder, so a quiet window turns the card into an Inbox row; never over the welcome show (:948).</summary>
        internal void MaybeShowFeatureIntro(string key, string? doorTab = null)
        {
            if (WelcomeShow.FirstShowService.IsActive || HoldsIntroForEmi(key)) return;
            try { FeatureIntroPopup.ShowWhenStartupSettles(key, this, NavDoorForTab(doorTab ?? key)); }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Feature intro hook failed for {Key}", key); }
        }

        /// <summary>EMI's "Show me" points at one thing on the page. An introduction would open on top of it, so it stays
        /// unseen and comes with the next ordinary visit. "remotemedia" explains Scrolller at the moment somebody picks
        /// it, and is never held.</summary>
        internal bool HoldsIntroForEmi(string key) => key != Platform.RemoteMediaOffer.IntroKey && _exploreStep?.IsVisible == true;

        /// <summary>WPF OnDashboardTabVisibilityChanged (MainWindow.TabNavigation.cs:1131): the fold's backstop. Called
        /// by SettingsTabView. A DELIBERATE DIFFERENCE from WPF (owner survey, 2026-12-11): WPF queues two launch cards
        /// here, "Today's Free Feature" (daily-free) and "One Account" (the web app and the one shared account); this
        /// head queues neither, so no card, and no Inbox row standing in for one, at launch. The daily free feature
        /// keeps working and keeps its Dashboard box.</summary>
        internal void OnDashboardTabVisibilityChanged(bool visible)
        {
            if (visible) ResettleBrowserFold();   // WPF :1135, the fold's backstop
        }

        /// <summary>The rail section that owns a tab (WPF NavDoorForTab, now the NavSections table):
        /// the per-door budget key of the feature-intro cards.</summary>
        private static string? NavDoorForTab(string tab) =>
            NavSections.SectionForTab(tab == "lab" ? "play" : tab) is { } s ? (s == NavSections.Settings ? "appsettings" : s) : null;

        // WPF MainWindow.PlayTab.cs:79-86: open the web app, retire the banner beat.
        // No browser -> show the URL, as WPF's BrowserLauncher.OpenUrlOrPrompt does.
        internal async void OpenPlayWebApp()
        {
            const string url = "https://app.cclabs.app";
            try
            {
                if (!await OpenWebAppLink(this, url))
                    await Dialogs.MessageDialog.ShowLinkCopiedAsync(this, url, "open the CC Labs web app");
                RetireWebBannerBeat();
            }
            catch (Exception ex) { Serilog.Log.Warning(ex, "OpenPlayWebApp failed"); }
        }

        internal static System.Func<global::Avalonia.Controls.TopLevel, string, System.Threading.Tasks.Task<bool>> OpenWebAppLink =
            (top, url) => Platform.ExternalOpener.OpenAsync(top, url);

        // WPF MainWindow.TabNavigation.cs:1066: the Media Log is a window, deliberately no ShowTab.
        private void BtnNavMediaLog_Click(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e)
        {
            Named<Tabs.AssetsTabView>("AssetsTab")?.OpenMediaLog();
        }
    }
}
