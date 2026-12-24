using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        private static readonly Thickness TabDefaultMargin = new(10, 5, 10, 10);

        private static readonly Dictionary<string, (Func<Control> Create, Thickness Margin)> LazyTabFactories =
            new(StringComparer.Ordinal)
            {
                ["PresetsTab"] = (() => new Tabs.PresetsTabView(), TabDefaultMargin),
                ["AchievementsTab"] = (() => new Tabs.AchievementsTabView(), TabDefaultMargin),
                ["CompanionTab"] = (() => new Tabs.CompanionTabView(), TabDefaultMargin),
                ["CompanionPersonalityTab"] = (() => new Controls.Companion.Pages.PersonalityPage(), TabDefaultMargin),
                ["CompanionPermissionsTab"] = (() => new Controls.Companion.Pages.PermissionsPage(), TabDefaultMargin),
                ["CompanionLinksTab"] = (() => new Controls.Companion.Pages.LinksPage(), TabDefaultMargin),
                ["CompanionAiTab"] = (() => new Controls.Companion.Pages.AiPage(), TabDefaultMargin),
                ["DiscordTab"] = (() => new Tabs.DiscordTabView(), TabDefaultMargin),
                ["SpiralTab"] = (() => new Tabs.SpiralTabView(), TabDefaultMargin),
                ["PlayTab"] = (() => new Tabs.PlayTabView(), TabDefaultMargin),
                ["LeaderboardTab"] = (() => new Tabs.LeaderboardTabView(), TabDefaultMargin),
                ["FriendsTab"] = (() => new Tabs.FriendsTabView(), default),
                ["LeashTab"] = (() => new Tabs.LeashTabView(), default),
                ["AssetsTab"] = (() => new Tabs.AssetsTabView(), TabDefaultMargin),
                ["CatalogueTab"] = (() => new Tabs.CatalogueTabView(), TabDefaultMargin),
                ["EnhancementsTab"] = (() => new Tabs.EnhancementsTabView(), TabDefaultMargin),
                ["DeeperTab"] = (() => new Tabs.DeeperTabView(), TabDefaultMargin),
                ["AwarenessTab"] = (() => new Tabs.AwarenessTabView(), TabDefaultMargin),
                ["RemoteControlTab"] = (() => new Tabs.RemoteControlTabView(), TabDefaultMargin),
                ["VrTab"] = (() => new Tabs.VrTabView(), TabDefaultMargin),
                ["AvailableSubjectsTab"] = (() => new Tabs.AvailableSubjectsTabView(), TabDefaultMargin),
                ["BambiTakeoverTab"] = (() => new Tabs.BambiTakeoverTabView(), TabDefaultMargin),
                ["LockdownTab"] = (() => new Tabs.LockdownTabView(), TabDefaultMargin),
                ["BlinkTrainerTab"] = (() => new Tabs.BlinkTrainerTabView(), TabDefaultMargin),
                ["SheListeningTab"] = (() => new Tabs.SheListeningTabView(), TabDefaultMargin),
                ["GradedIntakeTab"] = (() => new Tabs.GradedIntakeTabView(), TabDefaultMargin),
                ["ProgramsTab"] = (() => new Tabs.ProgramsTabView(), TabDefaultMargin),
                ["ExclusivesTab"] = (() => new Tabs.ExclusivesTabView(), TabDefaultMargin),
                ["ChasterTab"] = (() => new Tabs.ChasterTabView(), TabDefaultMargin),
                ["AppSettingsTab"] = (() => new Tabs.AppSettingsTabView(), TabDefaultMargin),
                ["StudioTab"] = (() => new Tabs.StudioTabView(), TabDefaultMargin),
            };

        private readonly Dictionary<string, Control> _lazyTabs = new(StringComparer.Ordinal);
        private SessionManager? _sessions;

        /// <summary>
        /// Shadows <see cref="ControlExtensions.FindControl{T}"/> on <see cref="MainShellWindow"/> so
        /// any cold-tab lookup materializes that tab on first access without implementing Avalonia's
        /// <c>[NotClientImplementable]</c> <see cref="INameScope"/>.
        /// </summary>
        public T? FindControl<T>(string name) where T : Control
        {
            var existing = global::Avalonia.Controls.ControlExtensions.FindControl<T>(this, name);
            if (existing != null) return existing;
            if (_lazyTabs.TryGetValue(name, out var cached)) return cached as T;
            return MaterializeLazyTab(name) as T;
        }

        /// <summary>Looks up a named control without triggering lazy tab instantiation.</summary>
        internal T? NamedIfCreated<T>(string name) where T : Control
        {
            var existing = global::Avalonia.Controls.ControlExtensions.FindControl<T>(this, name);
            if (existing != null) return existing;
            return _lazyTabs.TryGetValue(name, out var cached) ? cached as T : null;
        }

        /// <summary>Cold tabs materialized so far during this shell's lifetime (test seam).</summary>
        internal IReadOnlyCollection<string> MaterializedLazyTabs => _lazyTabs.Keys;

        private Tabs.AppSettingsTabView? AppSettingsPageIfCreated => NamedIfCreated<Tabs.AppSettingsTabView>("AppSettingsTab");
        private Tabs.StudioTabView? StudioRackIfCreated => NamedIfCreated<Tabs.StudioTabView>("StudioTab");
        private Tabs.DiscordTabView? ProfilePageIfCreated => NamedIfCreated<Tabs.DiscordTabView>("DiscordTab");

        private Controls.Companion.CompanionRoomView? RoomViewIfCreated() =>
            NamedIfCreated<Tabs.CompanionTabView>("CompanionTab")?.FindControl<Controls.Companion.CompanionRoomView>("Room");

        private Control? MaterializeLazyTab(string name)
        {
            // A closed shell never builds a tab: its attach-time static subscriptions would never be detached.
            if (_windowClosed || !LazyTabFactories.TryGetValue(name, out var entry)) return null;

            var tab = entry.Create();
            tab.Name = name;
            tab.Margin = entry.Margin;
            tab.IsVisible = false;

            // Register before attaching or syncing so any re-entrant lookup finds this instance.
            _lazyTabs[name] = tab;
            NamedIfCreated<Grid>("TabContentGrid")?.Children.Add(tab);
            OnTabMaterialized(name, tab);
            return tab;
        }

        /// <summary>Builds the Studio page, hidden, in the first short pause of the mouse, such as reading one tile. Built on demand it
        /// held up the first tutorial stop, and the first click on Studio, for about half a second.</summary>
        /// <remarks>Only while the panel itself is on screen and none of our other windows is in front: in the tray, the
        /// launcher or a game nobody waits for Studio, and building it would be a hitch in what they are doing.</remarks>
        internal void BuildStudioWhenResting() => BuildStudioWhenResting(2500, 350);

        internal void BuildStudioWhenResting(int settleMs, int restMs)
        {
            long opened = Environment.TickCount64, touched = opened;
            void Touched(object? s, global::Avalonia.Interactivity.RoutedEventArgs e) => touched = Environment.TickCount64;
            // Scrolling, clicking and typing with a still mouse is not rest.
            global::Avalonia.Interactivity.RoutedEvent[] signs = [PointerMovedEvent, PointerWheelChangedEvent, PointerPressedEvent, KeyDownEvent];
            EventHandler<global::Avalonia.Interactivity.RoutedEventArgs> watch = Touched;
            foreach (var sign in signs) AddHandler(sign, watch, global::Avalonia.Interactivity.RoutingStrategies.Tunnel | global::Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
            var wait = new global::Avalonia.Threading.DispatcherTimer(global::Avalonia.Threading.DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
            wait.Tick += (_, _) =>
            {
                long now = Environment.TickCount64;
                bool done = _windowClosed || StudioRackIfCreated != null;
                if (!done && (!IsVisible || WindowState == WindowState.Minimized || OtherWindowInFront()
                    || CoreSession.IsEngineRunning || global::ConditioningControlPanel.Avalonia.Controls.Fx.TopLevelFrameSource.ExternalGamePaused)) { opened = now; return; }
                if (!done && (now - opened < settleMs || now - touched < restMs)) return;
                wait.Stop();
                foreach (var sign in signs) RemoveHandler(sign, watch);
                if (done) return;
                try
                {
                    MaterializeLazyTab("StudioTab");
                    Log.Information("[Studio] built ahead in {Ms} ms, {After} ms after the panel came up", Environment.TickCount64 - now, now - opened);
                }
                catch (Exception ex) { Log.Warning(ex, "Could not build Studio ahead"); }
            };
            wait.Start();
        }

        private bool OtherWindowInFront() =>
            (global::Avalonia.Application.Current?.ApplicationLifetime as global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?
                .Windows.Any(w => w != this && w.IsActive) == true;

        private void OnTabMaterialized(string name, Control tab)
        {
            try
            {
                switch (name)
                {
                    case "PresetsTab":
                        if (_sessions != null && tab is Tabs.PresetsTabView presets)
                            presets.UseSessionManager(_sessions);
                        break;

                    case "PlayTab":
                        WirePlayWallPinMenus(tab);
                        if (tab is Tabs.PlayTabView play)
                        {
                            try { play.RefreshPlayCards(); }
                            catch (Exception ex) { Log.Debug("Lazy PlayTab RefreshPlayCards: {E}", ex.Message); }
                        }
                        break;

                    case "DiscordTab":
                        if (tab is Tabs.DiscordTabView discord)
                        {
                            WireProfileFx(discord);
                            AttachProfileVat(discord);
                            RefreshProfileSpiralPlate();
                            RefreshProfileShareButton();
                            discord.RefreshPrivacyActions();
                            if (_profileViewingSelf && (_ownWardrobeApplied || Platform.AccountSeed.Sync?.Loaded == true))
                                ApplyOwnProfileWardrobe();
                            if (CoreSettings.Current.OfflineMode)
                            {
                                foreach (var btn in discord.GetLogicalDescendants().OfType<Button>().Where(b => b.Name == "BtnDiscordTabLogin"))
                                    SetOfflineDisabled(btn, true);
                            }
                        }
                        break;

                    case "BambiTakeoverTab":
                        RefreshPremiumGate(tab, "BambiTakeoverGate", "takeover");
                        RefreshTierDependentViews();
                        UpdateAutonomyButtonState(Autonomy.IsEnabled);
                        SetTakeoverActiveUi(Autonomy.IsEnabled);
                        if (tab is Tabs.BambiTakeoverTabView takeover) takeover.SyncFromSettings();
                        break;

                    case "LockdownTab":
                        RefreshLockdownGate();
                        if (LockdownActive) HookPossessionReadout();
                        break;

                    case "RemoteControlTab":
                        RefreshPremiumGate(tab, "RemoteControlGate", "remote");
                        break;

                    case "AwarenessTab":
                        RefreshPremiumGate(tab, "AwarenessGate", "awareness");
                        if (_pr4aFxInitialized) HookPr4aTab(tab);
                        ApplySessionLockToSingleTab(tab);
                        break;

                    case "SheListeningTab":
                        RefreshPremiumGate(tab, "SheListeningGate", "voice");
                        if (_pr4aFxInitialized) HookPr4aTab(tab);
                        break;

                    case "BlinkTrainerTab":
                        if (tab is Tabs.BlinkTrainerTabView blink) blink.RepaintEntitlement();
                        if (_pr4aFxInitialized) HookPr4aTab(tab);
                        break;

                    case "GradedIntakeTab":
                        ApplySessionLockToSingleTab(tab);
                        break;

                    case "StudioTab":
                        if (tab is Tabs.StudioTabView studio)
                        {
                            ApplyHapticsEntitlement(studio);
                            if (_pr4aFxInitialized)
                            {
                                HookPr4aTab(studio);
                                HookPr4aTab(studio.HapticsPanel);
                            }
                            if (IsSessionFeatureLockActive) ApplySessionLockToStudioRack();
                        }
                        break;

                    case "EnhancementsTab":
                        SetVisible(tab.FindControl<Border>("EnhancementsLoginOverlay"), !CoreAccount.IsLoggedIn);
                        break;

                    case "AppSettingsTab":
                        if (tab is Tabs.AppSettingsTabView appSettings)
                        {
                            WireAppSettingsBreadcrumb(appSettings);
                            if (appSettings.SectionAccount.PlansView.FindControl<Controls.Invites.InvitePanel>("InvitesCard") is { } inviteCard)
                                WireInviteTicketCard(inviteCard);
                            SyncGeneralLanguageSelector(appSettings, CoreSettings.Current.Language);
                            appSettings.SectionAccount.RefreshTierBadge();
                            if (CoreSettings.Current.OfflineMode)
                            {
                                SetOfflineDisabled(appSettings.SectionAccount.FindControl<Button>("BtnPatreonLogin"), true);
                                SetOfflineDisabled(appSettings.SectionAccount.FindControl<Button>("BtnDiscordLogin"), true);
                            }
                        }
                        break;

                    case "CompanionTab":
                        if (tab.FindControl<Controls.Companion.CompanionRoomView>("Room") is { } room)
                        {
                            if (room.FindControl<Controls.Companion.AiPermissionsGrid>("PermissionsZone") is { } permissions)
                            {
                                permissions.SyncFromSettings();
                                permissions.ApplyTierGate();
                            }
                            room.SyncBrain();
                        }
                        break;

                    case "AvailableSubjectsTab":
                        if (tab is Tabs.AvailableSubjectsTabView subjects) subjects.Repaint();
                        break;
                }
            }
            catch (Exception ex)
            {
                Log.Debug("OnTabMaterialized({Name}): {E}", name, ex.Message);
            }
        }
    }
}
