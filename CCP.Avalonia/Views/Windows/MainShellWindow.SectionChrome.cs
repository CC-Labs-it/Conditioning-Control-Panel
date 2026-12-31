// PORTED from ConditioningControlPanel/MainWindow/MainWindow.SectionChrome.cs (nav rework
// 2026-10-06): the section page chrome ShowTab syncs on every navigation - the pill strip, the
// breadcrumb and the last-tab memory - plus the pill routing (OnSectionPillChosen,
// OpenLibraryLauncher).
//
// GlowNavTarget (the landing glow) and the window-title crumb (UpdateNavTitle) landed in
// sync6-nav-rail-c.
//
// The section wash and ink (PaintSectionWash, PaintSectionInk: 25a4d456b, 4f22d0478) are here
// (sync6-nav-polish-b).
//
// The section edge (PaintSectionEdge, WPF MainWindow.SectionEdge.cs, 8f4bb7814) is here too: the
// frame line, the 28 px glow band and the lift in the hue.
//
// The edge lift laps at Full and rests at Reduced; the edge fog (EdgeParticles, AmbientFxCanvas.EdgeFog)
// runs at Full and Reduced and thins the band under it. Still missing: the "Moved" redirects and their note.

using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Launcher;
using ConditioningControlPanel.Services.UI;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        private bool _sectionStripWired;

        internal SectionTabStrip? PageStrip => Named<SectionTabStrip>("SectionStrip");

        /// <summary>Old keys that land on a new home with a "Moved" note. WPF :39.</summary>
        internal static readonly string[] MovedRedirectKeys = { "together" };

        /// <summary>How many times the "Moved" note shows across the app's life, then never. WPF :47.</summary>
        internal const int NavMovedNoteLimit = 3;

        /// <summary>
        /// An old ShowTab key with a new home: navigate there and, the first three times, say so
        /// (and glow the new home). True when the key was a redirect and has been handled. WPF :68.
        /// </summary>
        private bool TryRedirectMovedTab(string tab)
        {
            if (Array.IndexOf(MovedRedirectKeys, tab) < 0) return false;
            if (!NavSections.Redirects.TryGetValue(tab, out var to)) return false;

            if (to.Section == NavSections.Settings) OpenAppSettingsSection(to.Tab);
            else ShowTab(to.Tab);

            try
            {
                var s = CoreSettings.Current;
                if (s.NavMovedToastHits < NavMovedNoteLimit)
                {
                    s.NavMovedToastHits++;
                    CoreSettings.Save();
                    var section = Loc.Get(NavSections.Find(to.Section)?.LabelKey ?? string.Empty);
                    var page = to.Section == NavSections.Settings
                        ? Loc.Get(SettingsSectionLabelKey(to.Tab) ?? string.Empty)
                        : Loc.Get(NavStripTable.PageLabelKey(to.Tab) ?? string.Empty);
                    PageStrip?.ShowMovedNote(string.Format(Loc.Get("nav_moved_toast"), section, page));

                    // The one-time "moved here" shimmer rides the same three hits as the note.
                    var glowKey = to.Tab;
                    global::Avalonia.Threading.Dispatcher.UIThread.Post(() => GlowNavTarget(glowKey));
                }
            }
            catch (Exception ex) { Serilog.Log.Debug("Moved note failed: {E}", ex.Message); }
            return true;
        }

        /// <summary>Set by the strip's pill click around its ShowTab: an explicit zone pill scrolls
        /// (declutter wave 2, WPF MainWindow.TabNavigation.cs _playZoneFromPill).</summary>
        private bool _playZoneFromPill;

        /// <summary>Set by the Play rail door when the remembered tab was the old Games pill.</summary>
        private bool _playCameForGames;

        /// <summary>Declutter wave 2: the Games pill left Play for the launcher's Games door. The
        /// strip's "Moved" note says so ("Moved: CC Labs › Games"), on the redirect note's
        /// three-hit budget so it never nags. Existing keys only.</summary>
        internal void ShowGamesMovedNote()
        {
            try
            {
                var s = CoreSettings.Current;
                if (s.NavMovedToastHits >= NavMovedNoteLimit) return;
                s.NavMovedToastHits++;
                CoreSettings.Save();
                PageStrip?.ShowMovedNote(string.Format(Loc.Get("nav_moved_toast"),
                    Loc.Get("launcher_window_title"), Loc.Get("nav_tab_games")));
            }
            catch (Exception ex) { Serilog.Log.Debug("Games moved note failed: {E}", ex.Message); }
        }

        /// <summary>Wire the launcher door, Lockdown check and title-bar fallback.
        /// WPF MainWindow.xaml.cs:225.</summary>
        private void WirePanelDoorLink()
        {
            PanelDoorLink.IsLockedDown = () => LockdownActive;
            // Static on purpose: a lambda that captured this shell rooted every closed shell in Core
            // (ShellMemoryTests). The live shell is the one the button belongs to.
            // A weak handle on the wiring shell stands in when Current is not set yet, without rooting it.
            var wired = new WeakReference<MainShellWindow>(this);
            MainShellWindow? Live() => Current ?? (wired.TryGetTarget(out var w) ? w : null);
            PanelDoorLink.Fallback = () => { if (Live() is { } shell) PressBackToCcLabs(shell); };
            PanelDoorLink.OpenLauncherDoor = key =>
            {
                if (Live() is { } shell && LauncherDoorRules.TryParse(key, out var door))
                    LauncherWindow.ShowDoor(shell, door);
            };
        }

        internal static void PressBackToCcLabs(MainShellWindow shell)
        {
            if (shell.Named<Button>("BtnBackToLauncher") is not { IsEnabled: true }) return;
            LauncherWindow.BackToLauncher(shell);
        }

        /// <summary>The tab a section returns to (its remembered tab, else its default). WPF :97.</summary>
        internal static string NavLastTabFor(string section) =>
            // The companion's doors stand on its own page, so its row always opens there.
            section == NavSections.Companion ? NavSections.DefaultTab(section)!
            : NavStripTable.LastTabFor(CoreSettings.Current.NavLastTabBySection, section)
            ?? NavSections.DefaultTab(section) ?? "settings";

        /// <summary>Sync the strip, breadcrumb and last-tab memory to the tab on screen. WPF :102.</summary>
        private void SyncSectionChrome(string tab)
        {
            try
            {
                WireSectionStrip();
                var section = NavSections.SectionForTab(tab);
                var pageLabel = section == NavSections.Settings ? CurrentSettingsSectionLabel() : null;
                PageStrip?.Show(section, tab, pageLabel);
                PageFavorites?.OnNavigated(section);
                UpdateNavTitle(section, tab, pageLabel);
                PaintSectionWash(section);

                // Last tab per section. Old keys are not remembered (their new home is).
                var memo = tab == "lab" ? "play" : tab;
                var s = CoreSettings.Current;
                if (section != null && !NavSections.Redirects.ContainsKey(memo))
                {
                    var json = NavStripTable.WithLastTab(s.NavLastTabBySection, section, memo);
                    if (!string.Equals(json, s.NavLastTabBySection, StringComparison.Ordinal))
                    {
                        s.NavLastTabBySection = json;
                        CoreSettings.Save();
                    }
                }
            }
            catch (Exception ex) { Serilog.Log.Debug("SyncSectionChrome({Tab}) failed: {E}", tab, ex.Message); }
        }

        /// <summary>
        /// A language switch with a page open: the crumb, the pills and the window title are written
        /// from code on navigation only, so write them again for the tab on screen (WPF 1d6b12dcdb).
        /// Nothing else of a navigation runs.
        /// </summary>
        private void RelabelSectionChrome()
        {
            try
            {
                if (_windowClosed || string.IsNullOrEmpty(CurrentTab)) return;
                var tab = CurrentTab;
                var section = NavSections.SectionForTab(tab);
                var pageLabel = section == NavSections.Settings ? CurrentSettingsSectionLabel() : null;
                if (PageStrip is { } strip && !global::Avalonia.VisualTree.VisualExtensions.IsAttachedToVisualTree(strip))
                {
                    strip.Relabel();
                    strip.Show(section, tab, pageLabel);
                }
                UpdateNavTitle(section, tab, pageLabel);
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug("RelabelSectionChrome failed: {E}", ex.Message);
            }
        }

        /// <summary>The page wash's top-left alpha (about 14%) and its hue line's (about 35%). WPF :138.</summary>
        internal const byte SectionWashAlpha = 0x24, SectionWashLineAlpha = 0x59;

        /// <summary>The wash's colour change, 250 ms (Reduced halves it, Off is instant). WPF :141.</summary>
        internal const int SectionWashMs = 250;

        private string? _washSection;

        /// <summary>WPF PaintSectionWash (:147): tints the page ground in the section hue. A tab no
        /// section owns keeps the current wash.</summary>
        private void PaintSectionWash(string? section)
        {
            try
            {
                if (section == null || section == _washSection) return;
                _washSection = section;
                var hue = NavStripRules.Accent(section);
                PaintSectionInk(section);
                PaintDepthRail(hue); // WPF MainWindow.SectionChrome.cs:166
                PaintBannerDepth(hue);
                PaintDepthHud(hue);
                Named<Tabs.SettingsTabView>("SettingsTab")?.PaintDepthHome(hue);
                NamedIfCreated<global::ConditioningControlPanel.Avalonia.Views.Tabs.QuestsTabView>("QuestsTab")?.PaintDepthQuests(hue);
                var level = CoreSettings.Current.MotionLevel;
                int ms = level switch { Models.MotionLevel.Off => 0, Models.MotionLevel.Reduced => SectionWashMs / 2, _ => SectionWashMs };
                var washEdge = NavStripRules.WithAlpha(hue, SectionWashAlpha / 255.0);
                PaintGradient(Named<Border>("SectionWashFill"),
                    new global::Avalonia.RelativePoint(0, 0, global::Avalonia.RelativeUnit.Relative),
                    new global::Avalonia.RelativePoint(1, 1, global::Avalonia.RelativeUnit.Relative),
                    new[]
                    {
                        new global::Avalonia.Media.GradientStop(washEdge, 0),
                        new global::Avalonia.Media.GradientStop(global::Avalonia.Media.Color.FromArgb(0, washEdge.R, washEdge.G, washEdge.B), 0.66),
                    }, ms);
                PaintFill(Named<Border>("SectionWashLine"), NavStripRules.WithAlpha(hue, SectionWashLineAlpha / 255.0), ms);
                PaintSectionEdge(hue, level, ms);
            }
            catch (Exception ex) { Serilog.Log.Debug("PaintSectionWash failed: {E}", ex.Message); }
        }

        /// <summary>
        /// The chrome half of WPF CmbMotionLevel_SelectionChanged (MainWindow.UiUpdates.cs:2529): the
        /// window edge, the strip's sheen clock, the favourites handle glow and the fold arrow's breath
        /// re-read the level now, not at the next section change or tab visit. The other loops it
        /// names listen to the gate themselves.
        /// A static event: subscribed while open, never rooting a closed shell (P41).
        /// </summary>
        private void InitializeMotionChrome()
        {
            Activated += (_, _) => UpdateSectionEdgeMotion();
            Deactivated += (_, _) => UpdateSectionEdgeMotion();
            PropertyChanged += (_, e) =>
            {
                // Avalonia raises Activated before IsActive becomes true. Resume after that change.
                if (e.Property == IsActiveProperty || e.Property == WindowStateProperty || e.Property == IsVisibleProperty)
                    UpdateSectionEdgeMotion();
            };
            Opened += (_, _) =>
            {
                // WPF InitializeSectionEdge (SectionEdge.cs :94): the first paint mounts the fog strips.
                PaintSectionEdge(NavStripRules.Accent(_washSection ?? NavSections.Home), CoreSettings.Current.MotionLevel, 0);
                AmbientFxCanvas.Env.MotionGateChanged -= OnMotionChrome;
                AmbientFxCanvas.Env.MotionGateChanged += OnMotionChrome;
            };
            Closed += (_, _) =>
            {
                AmbientFxCanvas.Env.MotionGateChanged -= OnMotionChrome;
                StopLockdownPulse();
            };
        }

        internal void OnMotionChrome()
        {
            try
            {
                // Before the first navigation the frame wears Home's hue (the XAML default; WPF _edgeHue).
                PaintSectionEdge(NavStripRules.Accent(_washSection ?? NavSections.Home), CoreSettings.Current.MotionLevel, 0);
                PageStrip?.UpdateSheenClock();
                // WPF RefreshAmbientMotion (UiUpdates.cs:2575-2582): every registered canvas parks,
                // the current tab's too, and only the next tab visit resumes it.
                if (!AmbientFxCanvas.Env.AllowAmbientLoops) { StopLockdownPulse(); SwitchTabFx(string.Empty); }
                if (Named<Tabs.SettingsTabView>("SettingsTab") is { } dash)
                {
                    // WPF PaintFavoritesDrawer (UiUpdates.cs:2568): the handle glow only; the parked drawer canvas waits for the next tab visit.
                    dash.ApplyFavoritesDrawerGlow();
                    dash.PaintFoldArrow(BrowserFolded);
                }
            }
            catch (Exception ex) { Serilog.Log.Debug("Motion chrome refresh failed: {E}", ex.Message); }
        }

        /// <summary>WPF PaintSectionEdge (SectionEdge.cs :105): the fog strips (Mount re-checks the gate), the 3 px
        /// line at 0xE6, each band's edge alpha balanced for brightness (SectionEdgeRules.GlowAlpha), 16 px at 70%
        /// while the fog runs (FogBand/FogBandShare), the lift the hue toward white, hidden at Motion Off.</summary>
        private void PaintSectionEdge(global::Avalonia.Media.Color hue, Models.MotionLevel level, int ms)
        {
            var fog = Named<EdgeParticles>("SectionEdgeParticles");
            fog?.Mount(hue, ms);
            bool fogLive = fog?.FogLive == true;
            byte glowAlpha = (byte)Math.Round(NavStripRules.EdgeGlowAlpha(hue) * (fogLive ? SectionEdgeFogBandShare : 1));
            if (Named<Border>("GlassWindowEdge") is { } line)
            {
                Fade(line, Border.BorderBrushProperty, ms);
                line.BorderBrush = new global::Avalonia.Media.SolidColorBrush(NavStripRules.WithAlpha(hue, SectionEdgeLineAlpha / 255.0));
            }
            if (Named<Panel>("SectionEdgeGlow") is { } glow)
            {
                var edge = NavStripRules.WithAlpha(hue, glowAlpha / 255.0);
                var mid = global::Avalonia.Media.Color.FromArgb((byte)Math.Round(edge.A * (0x6B / 255.0)), edge.R, edge.G, edge.B);
                var clear = global::Avalonia.Media.Color.FromArgb(0, edge.R, edge.G, edge.B);
                foreach (var band in glow.Children.OfType<Border>())
                {
                    double depth = fogLive ? SectionEdgeFogBand : SectionEdgeGlowBand;
                    global::Avalonia.RelativePoint start, end;
                    if (band.VerticalAlignment == global::Avalonia.Layout.VerticalAlignment.Top)
                    {
                        band.Height = depth;
                        start = new(0, 0, global::Avalonia.RelativeUnit.Relative);
                        end = new(0, 1, global::Avalonia.RelativeUnit.Relative);
                    }
                    else if (band.VerticalAlignment == global::Avalonia.Layout.VerticalAlignment.Bottom)
                    {
                        band.Height = depth;
                        start = new(0, 1, global::Avalonia.RelativeUnit.Relative);
                        end = new(0, 0, global::Avalonia.RelativeUnit.Relative);
                    }
                    else if (band.HorizontalAlignment == global::Avalonia.Layout.HorizontalAlignment.Left)
                    {
                        band.Width = depth;
                        start = new(0, 0, global::Avalonia.RelativeUnit.Relative);
                        end = new(1, 0, global::Avalonia.RelativeUnit.Relative);
                    }
                    else
                    {
                        band.Width = depth;
                        start = new(1, 0, global::Avalonia.RelativeUnit.Relative);
                        end = new(0, 0, global::Avalonia.RelativeUnit.Relative);
                    }
                    PaintGradient(band, start, end, new[]
                    {
                        new global::Avalonia.Media.GradientStop(edge, 0),
                        new global::Avalonia.Media.GradientStop(mid, 0.45),
                        new global::Avalonia.Media.GradientStop(clear, 1),
                    }, ms);
                }
            }
            if (Named<SectionEdgeLift>("SectionEdgeLift") is { } lift)
            {
                lift.Paint(NavStripRules.Mix(hue, global::Avalonia.Media.Colors.White, SectionEdgeLiftWhite), ms);
                UpdateSectionEdgeMotion();
            }
        }

        // WPF MainWindow.SectionEdge.cs:165: pause the lap while the window cannot show it.
        private void UpdateSectionEdgeMotion() => Named<SectionEdgeLift>("SectionEdgeLift")?.Apply(
            AmbientFxCanvas.Env.Level, AmbientFxCanvas.Env.AllowAmbientLoops,
            IsActive && IsVisible && WindowState != WindowState.Minimized);

        /// <summary>A solid background, crossfaded over <paramref name="ms"/> (0 = at once, WPF's
        /// QuadraticEase out).</summary>
        private static void PaintFill(Border? b, global::Avalonia.Media.Color to, int ms)
        {
            if (b == null) return;
            Fade(b, Border.BackgroundProperty, ms);
            b.Background = new global::Avalonia.Media.SolidColorBrush(to);
        }

        private static void PaintGradient(Border? b, global::Avalonia.RelativePoint start, global::Avalonia.RelativePoint end,
            global::Avalonia.Media.GradientStop[] stops, int ms)
        {
            if (b == null) return;
            Fade(b, Border.BackgroundProperty, ms);
            var brush = new global::Avalonia.Media.LinearGradientBrush { StartPoint = start, EndPoint = end };
            foreach (var stop in stops) brush.GradientStops.Add(stop);
            b.Background = brush;
        }

        private static void Fade(Border b, global::Avalonia.AvaloniaProperty property, int ms) =>
            b.Transitions = ms <= 0 ? null : new global::Avalonia.Animation.Transitions
            {
                new global::Avalonia.Animation.BrushTransition
                {
                    Property = property, Duration = TimeSpan.FromMilliseconds(ms),
                    Easing = new global::Avalonia.Animation.Easings.QuadraticEaseOut(),
                },
            };

        /// <summary>WPF SectionEdgeRules: the line's alpha (about 90%) and the lift's pull to white.</summary>
        internal const byte SectionEdgeLineAlpha = 0xE6;
        internal const double SectionEdgeLiftWhite = 0.35;
        /// <summary>WPF SectionEdgeRules :28/:61/:63: the band's depth, and under the fog its depth and alpha share.</summary>
        internal const double SectionEdgeGlowBand = 28, SectionEdgeFogBand = 16, SectionEdgeFogBandShare = 0.7;

        /// <summary>WPF PaintSectionInk (:194): publish the four section colors and brushes together.
        /// Avalonia resource notifications have no key filter: eight individual writes re-resolved
        /// every DynamicResource in every tab eight times, including hidden pages.</summary>
        internal static void PaintSectionInk(string? section)
        {
            var res = global::Avalonia.Application.Current?.Resources;
            if (res == null) return;
            var ink = res.MergedDictionaries.OfType<SectionInkResources>().FirstOrDefault();
            if (ink == null)
            {
                ink = new SectionInkResources();
                res.MergedDictionaries.Add(ink); // empty: no resource notification yet
            }
            ink.Show(section);
        }

        /// <summary>A single resource notification after all eight values are ready. The palette
        /// is owned by the application's resources, so there is no static application/window root.</summary>
        internal sealed class SectionInkResources : ResourceProvider
        {
            private ResourceDictionary _palette = new();
            private string? _section;
            public override bool HasResources => _palette.Count != 0;
            public override bool TryGetResource(object key, global::Avalonia.Styling.ThemeVariant? theme, out object? value)
                => _palette.TryGetResource(key, theme, out value);

            public void Show(string? section)
            {
                if (HasResources && string.Equals(section, _section, StringComparison.Ordinal)) return;
                var next = new ResourceDictionary();
                Set("SectionInk", NavStripRules.Ink(section));
                Set("SectionTint", NavStripRules.Tint(section));
                Set("SectionRule", NavStripRules.Rule(section));
                Set("SectionOutline", NavStripRules.Outline(section));
                _section = section;
                _palette = next;
                RaiseResourcesChanged();

                void Set(string key, global::Avalonia.Media.Color c)
                {
                    next[key] = c;
                    next[key + "Brush"] = new global::Avalonia.Media.Immutable.ImmutableSolidColorBrush(c);
                }
            }
        }

        private void WireSectionStrip()
        {
            if (_sectionStripWired || PageStrip is not { } strip) return;
            _sectionStripWired = true;
            if (!_windowClosed)
            {
                void OnLanguage(object? sender, EventArgs e) =>
                    global::Avalonia.Threading.Dispatcher.UIThread.Post(RelabelSectionChrome);
                LocalizationManager.Instance.LanguageChanged += OnLanguage;
                Closed += (_, _) => LocalizationManager.Instance.LanguageChanged -= OnLanguage;
            }
            // WPF NavStripRules.PillLocked: a paying account sees no tier sign on pages it owns.
            strip.PillLocked = tier => tier > 0 && (tier == 1 ? !CoreAccount.HasPremiumAccess : !CoreAccount.HasLabAccess);
            strip.CanOpen = CanOpenNavTab;
            strip.SettingsPageLabel = CurrentSettingsSectionLabel;
            strip.TabRequested += OnSectionPillChosen;
            // WPF :221 (ea2d4cfca): right-click on a pill pins or unpins it to the Home Favourites
            // column, as the rail rows did. Only pills with a Ctrl+K row are pinnable.
            strip.PillCreated += (tab, pill) =>
            {
                if (PinIdForPill(tab) is { } id) AttachPinMenu(pill, id);
            };
            strip.SectionRequested += section =>
                ShowTab(section == NavSections.Settings ? "appsettings" : NavLastTabFor(section));
            // Settings keeps its own left pill column; the breadcrumb follows it (WPF :233).
            // A plain event, not IsCheckedChangedEvent: that routed event never reached the page,
            // so the crumb stayed "General" after the System bubble lit Monitors.
            if (AppSettingsPageIfCreated is { } page) WireAppSettingsBreadcrumb(page);
        }

        private void WireAppSettingsBreadcrumb(Tabs.AppSettingsTabView page)
        {
            var strip = PageStrip;
            if (strip is null) return;
            page.SectionChecked += () =>
            {
                if (CurrentTab != "appsettings") return;
                var label = CurrentSettingsSectionLabel();
                strip.Show(NavSections.Settings, "appsettings", label);
                UpdateNavTitle(NavSections.Settings, "appsettings", label);
            };
        }

        /// <summary>Pills with a real route on this head, including the existing Just Drop window.
        /// Unknown page keys remain hidden.</summary>
        private static bool CanOpenNavTab(NavTab tab) =>
            // Owner, 2026-12-24: eight chips over the companion were too many. Its page has a door for each of
            // them, so the strip keeps only Chat, the way back.
            (tab.Key == "companion" || NavSections.SectionForTab(tab.Key) != NavSections.Companion) && HasRoute(tab);

        private static bool HasRoute(NavTab tab) => tab.Kind == NavTabKind.Launcher
            ? tab.Key is "mods" or "phrases" or "medialog"
            : tab.Kind == NavTabKind.Window
                ? NavSections.LauncherDoorFor(tab.Key) != null
                    || (tab.Key == "justdrop" && Services.JustDrop.JustDropService.DoorAvailable)
                : TabPanels.ContainsKey(tab.Key);

        /// <summary>WPF OnSectionPillChosen (:246): launchers through their old handlers, pages and
        /// zones through ShowTab.</summary>
        private void OnSectionPillChosen(NavTab tab)
        {
            if (tab.Kind == NavTabKind.Launcher) { OpenLibraryLauncher(tab.Key); return; }
            // Pages, zones and the Just Drop window all go through ShowTab. A zone pill click
            // scrolls to its zone (Eyes included, though it is Play's landing). WPF :258.
            _playZoneFromPill = true;
            try { ShowTab(tab.Key); }
            finally { _playZoneFromPill = false; }
        }

        /// <summary>WPF OpenLibraryLauncher (:274): the handlers the Library's rail rows call. The Catalogue is a page now;
        /// its Ctrl+K row and the favourites pinned from it still come in here.</summary>
        internal bool OpenLibraryLauncher(string key)
        {
            var e = new RoutedEventArgs();
            switch (key)
            {
                case "mods": BtnManageMods_Click(this, e); return true;
                case "catalogue": OpenCataloguePage(); return true;
                case "phrases": BtnManagePhrases_Click(this, e); return true;
                case "medialog": BtnNavMediaLog_Click(this, e); return true;
                default: return false;
            }
        }

        /// <summary>WPF PinIdForPill (:290): the Favourites destination a strip pill pins as, or null
        /// when it has no Ctrl+K row.</summary>
        internal static string? PinIdForPill(NavTab tab)
        {
            var id = tab.Kind == NavTabKind.Launcher || tab.Key == "catalogue" ? "launch." + tab.Key
                   : tab.Key == "justdrop" ? "door.justdrop"
                   : "tab." + tab.Key;
            return PinIdFor(id);
        }

        /// <summary>The same rule for a button that opens a page but is no pill (the Companion page's doors).</summary>
        internal static string? PinIdFor(string id) =>
            FavoritesRailRule.IsDestination(id) && SettingsPaletteIndex.ById(id) != null ? id : null;

        /// <summary>
        /// Ctrl+K from every page (WPF EnsurePaletteShortcut, d858d6108). WPF reads the raw
        /// keystroke before routing so no focused control can swallow it; the window's Tunnel pass
        /// is that point here, and handledEventsToo keeps it whatever a child marks. Ctrl alone
        /// (Ctrl+Alt+K is the camera). A held chord toggles once, as WPF's lParam bit-30 check
        /// does (SettingsPaletteWindow.FirstChordPress).
        /// </summary>
        private void InitializePaletteShortcut()
        {
            AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Key != global::Avalonia.Input.Key.K || e.KeyModifiers != global::Avalonia.Input.KeyModifiers.Control) return;
                // WPF MainWindow.TabNavigation.cs:1115: leave a rebound camera chord to its handler.
                if (CameraChord() == (ConditioningControlPanel.Services.EmiDesk.ChordMods.Ctrl, "K")) return;
                e.Handled = true;
                if (SettingsPaletteWindow.FirstChordPress()) SettingsPaletteWindow.Toggle(this);
            }, RoutingStrategies.Tunnel, handledEventsToo: true);
            AddHandler(KeyUpEvent, (_, e) =>
            {
                if (e.Key == global::Avalonia.Input.Key.K) SettingsPaletteWindow.ChordReleased();
            }, RoutingStrategies.Tunnel, handledEventsToo: true);
        }

        /// <summary>
        /// WPF GlowNavTarget (SectionChrome.cs:315, 213aff12e): glow the place something moved to. A
        /// Settings section key ("account", "monitors") lights that section's pill; a tab key lights its
        /// strip pill and its rail row. Off = nothing. Called by What moved's Show me and the palette.
        /// </summary>
        partial void GlowNavTarget(string key)
        {
            try
            {
                var level = AmbientFxCanvas.Env.Level;
                if (string.IsNullOrEmpty(key)) { Serilog.Log.Debug("GlowNavTarget: empty key"); return; }
                if (level == MotionLevel.Off) { Serilog.Log.Debug("GlowNavTarget({Key}): motion off", key); return; }

                if (key != "appsettings" && SettingsSectionLabelKey(key) != null)
                {
                    var pillName = "SectionPill" + char.ToUpperInvariant(key[0]) + key.Substring(1);
                    if (AppSettingsPageIfCreated?.FindControl<Control>(pillName) is { } settingsPill)
                        NavGlow.Once(settingsPill, NavStripRules.Accent(NavSections.Settings), level, "settings." + key);
                    else Serilog.Log.Debug("GlowNavTarget({Key}): no Settings pill {Name}", key, pillName);
                    return;
                }

                var section = NavSections.SectionForTab(key);
                var accent = NavStripRules.Accent(section);
                bool any = false;
                if (PageStrip?.PillFor(NavStripTable.ActivePill(key) ?? key) is { } pill)
                    any |= NavGlow.Once(pill, accent, level, "pill." + key);
                if (NavAnchorForTab(key) is { } row) any |= NavGlow.Once(row, accent, level, "rail." + key);
                if (!any) Serilog.Log.Debug("GlowNavTarget({Key}): nothing to glow (no pill, no rail row)", key);
            }
            catch (Exception ex) { Serilog.Log.Debug("GlowNavTarget({Key}) failed: {E}", key, ex.Message); }
        }

        /// <summary>The rail row that owns a tab (WPF NavAnchorForTab).</summary>
        internal Button? NavAnchorForTab(string? tabKey)
        {
            var section = NavSections.SectionForTab(tabKey == "lab" ? "play" : tabKey);
            foreach (var row in _navSectionRows)
                if (row.Section == section) return row.Button;
            return null;
        }

        private static string? SettingsSectionLabelKey(string sectionKey)
        {
            foreach (var t in NavSections.Find(NavSections.Settings)?.Tabs ?? Array.Empty<NavTab>())
                if (string.Equals(t.Key, sectionKey, StringComparison.OrdinalIgnoreCase)) return t.LabelKey;
            return null;
        }

        private string? _navBaseTitle;
        private (string? Section, string Tab, string? Page) _navTitleParts = (null, "settings", null);
        private bool _syncIssueTitle;

        internal void OnSyncHealthChanged(object? sender, int failures)
        {
            void Apply()
            {
                if (_windowClosed) return;
                if (failures >= 3) _syncIssueTitle = true;
                else if (failures == 0) _syncIssueTitle = false;
                else return;
                UpdateNavTitle(_navTitleParts.Section, _navTitleParts.Tab, _navTitleParts.Page);
            }
            if (global::Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) Apply();
            else global::Avalonia.Threading.Dispatcher.UIThread.Post(Apply);
        }


        /// <summary>WPF UpdateNavTitle (:364): "Conditioning Control Panel - Play › Lobby", the fourth
        /// "you are here" cue. Home's dashboard names only the section.</summary>
        internal void UpdateNavTitle(string? section, string tab, string? pageLabel)
        {
            _navBaseTitle ??= Title;
            _navTitleParts = (section, tab, pageLabel);
            var sectionLabel = section == null ? null : Loc.Get(NavSections.Find(section)?.LabelKey ?? string.Empty);
            var page = pageLabel ?? (section == NavSections.Home && (string.IsNullOrEmpty(tab) || tab == "settings")
                ? null : Loc.Get(NavStripTable.PageLabelKey(tab) ?? string.Empty));
            var title = string.IsNullOrEmpty(sectionLabel) ? _navBaseTitle
                : string.IsNullOrEmpty(page)
                    ? $"{_navBaseTitle} - {sectionLabel}"
                    : $"{_navBaseTitle} - {sectionLabel} {Loc.Get("nav_crumb_sep")} {page}";
            Title = _syncIssueTitle ? $"{title} - {Loc.Get("cloud_sync_issue")}" : title;
        }

        /// <summary>The label of the Settings section whose pill is checked (null if none). WPF :340.</summary>
        private string? CurrentSettingsSectionLabel()
        {
            var key = AppSettingsPageIfCreated?.CheckedSectionKey;
            if (key is null) return null;
            foreach (var t in NavSections.Find(NavSections.Settings)?.Tabs ?? Array.Empty<NavTab>())
                if (t.Key == key) return Loc.Get(t.LabelKey);
            return null;
        }
    }
}
