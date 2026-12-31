// PORTED from ConditioningControlPanel/MainWindow/MainWindow.FavoritesRail.cs (495 lines).
//
// The dashboard's FAVORITES + RECENT column (SettingsTabView, col 0), which replaced the premium
// quick-toggle rail on WPF (owner call 2026-09-11). A chip IS a Ctrl+K palette row (Core
// SettingsPaletteIndex): same id, label and navigation; the list rules are Core FavoritesRailRule,
// the pictures Core FavoritesRailArt + ModArtFramingRegistry's railChip crop, the lists
// AppSettings.RailFavorites / RailRecent. Lock truth is IsNavEntryLocked (NavPremiumTags.cs), so the
// chip's padlock and the rail's gold star cannot disagree.
//
// WPF references below cover the ownership pill and author-supplied railChip framing.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Serilog;
using Avalonia.Threading;
using ConditioningControlPanel.Services.Prizes;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Features;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        private bool _favoritesRailHooked;
        internal global::ConditioningControlPanel.Avalonia.Views.Controls.PageFavoritesDrawer? PageFavorites =>
            Named<global::ConditioningControlPanel.Avalonia.Views.Controls.PageFavoritesDrawer>("PageDrawer");
        private int _railArtRevision;
        private sealed record RailChipState(string Label, string Context, string Tip, string Glyph,
                                             bool Locked, int ArtRevision);
        private readonly Dictionary<Panel, Dictionary<string, (RailChipState State, Button Chip)>> _railChips = new();
        internal int RailChipBuildCount { get; private set; }

        /// <summary>WPF FavoritePinMap (MainWindow.FavoritesRail.cs:63): rail/Play-wall x:Name -> palette id.</summary>
        private static readonly (string Element, string Id)[] FavoritePinMap =
        {
            ("DoorHome", "door.home"), ("DoorStudio", "door.studio"), ("DoorCompanion", "door.companion"),
            ("DoorPlay", "door.play"), ("DoorYou", "door.you"), ("DoorSocial", "door.social"), ("DoorLibrary", "door.library"),
            ("DoorSettings", "door.settings"),
            // Nav rework (2026-10-06): the door rows (BtnSettings ... BtnNavMediaLog, BtnNavJustDrop)
            // left the rail for the pages' pill strips, so their pin rows went with them (WPF :68).
            ("BtnPlayRemoteControl", "tab.remotecontrol"), ("BtnPlayBlinkTrainer", "tab.blinktrainer"),
            ("BtnPlayGradedIntake", "tab.gradedintake"), ("BtnPlayFyp", "tab.fyp"),
            ("BtnPlayLockdown", "tab.lockdown"),
            // WPF MainWindow/MainWindow.FavoritesRail.cs:78-79, including hostless cards.
            ("BtnPlayBackRoom", "game.backroom"), ("BtnPlayDtrh", "game.dtrh"),
            ("BtnPlayArcademy", "game.arcademy"), ("BtnPlayRacingThoughts", "game.race"),
            ("BtnPlayRacingThoughtsClassic", "game.raceclassic"),
        };

        /// <summary>WPF InitFavoritesRail (MainWindow.xaml.cs:3501): pin menus, first paint, and a
        /// rebuild on language change (the chips are built in code, P09). Tier changes arrive through
        /// RefreshNavPremiumTags (App.axaml.cs RepaintVeils), as on WPF.</summary>
        internal void InitFavoritesRail()
        {
            if (!_favoritesRailHooked)
            {
                _favoritesRailHooked = true;
                WireFavoritePinMenus();
                EventHandler onLanguage = (_, _) => RefreshFavoritesRail();
                LocalizationManager.Instance.LanguageChanged += onLanguage;
                // WPF MainWindow.FavoritesRail.cs:92-93: grants repaint existing chips.
                Action onGrants = () => Dispatcher.UIThread.Post(RefreshFavoritesRail);
                EventHandler onIdentity = (_, _) => Dispatcher.UIThread.Post(RefreshFavoritesRail);
                // This head's snapshots land in PrizeOwnership (its Core OwnershipService raises Changed);
                // PrizeGrants.GrantsChanged is kept for the Core facade's own raisers.
                EventHandler<Models.ModPackage> onMod = (_, _) => Dispatcher.UIThread.Post(RefreshFavoritesRail);
                CoreMods.ModChanged += onMod;
                PrizeGrants.GrantsChanged += onGrants;
                PrizeOwnership.Changed += onGrants;
                CoreAccount.UnifiedIdentityChanged += onIdentity;
                Closed += (_, _) =>
                {
                    LocalizationManager.Instance.LanguageChanged -= onLanguage;
                    CoreMods.ModChanged -= onMod;
                    PrizeGrants.GrantsChanged -= onGrants;
                    PrizeOwnership.Changed -= onGrants;
                    CoreAccount.UnifiedIdentityChanged -= onIdentity;
                };
            }
            RefreshFavoritesRail();
            SettingsPage?.ApplyFavoritesDrawerSetting();
        }

        /// <summary>WPF RefreshFavoritesRail (:121): rebuilds both chip stacks from settings. Every repaint
        /// source (mod, grants, identity, language, pins, direct calls) repaints the chips as before.</summary>
        internal void RefreshFavoritesRail() => RefreshFavoritesRail(reuseChips: false);

        /// <summary><paramref name="reuseChips"/>: tab arrival only (#3788). Chips whose label, tip, glyph and lock
        /// are unchanged keep their visuals; anything else still rebuilds.</summary>
        internal void RefreshFavoritesRail(bool reuseChips)
        {
            if (!reuseChips) _railArtRevision++;
            RefreshDashboardToggleHint();
            ApplyDashboardFxLoops();
            // WPF Presets.cs:1167-1170: an opportunistic same-day override check; the service gates it.
            _ = ConditioningControlPanel.Avalonia.App.DailyFree?.RefreshAsync();
            var dash = SettingsPage;
            var s = CoreSettings.Current;
            if (dash?.FavoritesList == null || dash.RecentList == null || s == null) return;
            try
            {
                dash.RefreshClickPreference(); // WPF RefreshDashboardRail also refreshes the gesture caption
                var byId = SettingsPaletteIndex.All
                    .Where(e => FavoritesRailRule.IsDestination(e.Id))
                    .ToDictionary(e => e.Id, e => e, StringComparer.Ordinal);
                bool Known(string id) => byId.TryGetValue(id, out var e) && e.Available;

                SyncRailChips(dash, dash.FavoritesList, s.RailFavorites.Where(Known).Select(id => byId[id]));
                dash.FavoritesEmpty.IsVisible = dash.FavoritesList.Children.Count == 0;

                SyncRailChips(dash, dash.RecentList,
                    FavoritesRailRule.RecentForDisplay(s.RailRecent, s.RailFavorites, Known).Select(id => byId[id]));
                dash.RecentEmpty.IsVisible = dash.RecentList.Children.Count == 0;
            }
            catch (Exception ex) { Log.Debug("RefreshFavoritesRail: {E}", ex.Message); }
            RefreshPageDrawer();
        }

        // WPF MainWindow.FavoritesRail.cs:151-191: independent chips, same rules and builder.
        private void RefreshPageDrawer()
        {
            if (PageFavorites is not { } drawer || SettingsPage is not { } dash) return;
            // WPF MainWindow.FavoritesRail.cs:156-184: a repaint failure stays local.
            try
            {
                var s = CoreSettings.Current;
                var entries = SettingsPaletteIndex.All.Where(e => FavoritesRailRule.IsDestination(e.Id))
                    .ToDictionary(e => e.Id, StringComparer.Ordinal);
                bool Known(string id) => entries.TryGetValue(id, out var e) && e.Available;
                var glow = App.Mods?.GetGlowColorRgb(); // WPF FxTheme.cs:19-29
                drawer.Paint(glow is { } c ? Color.FromRgb(c.R, c.G, c.B) : global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.GlowColor);
                drawer.FavoritesList.Children.Clear();
                foreach (var id in s.RailFavorites.Where(Known))
                    drawer.FavoritesList.Children.Add(BuildRailChip(dash, entries[id]));
                drawer.FavoritesEmpty.IsVisible = drawer.FavoritesList.Children.Count == 0;
                drawer.RecentList.Children.Clear();
                foreach (var id in FavoritesRailRule.RecentForDisplay(s.RailRecent, s.RailFavorites, Known))
                    drawer.RecentList.Children.Add(BuildRailChip(dash, entries[id]));
                drawer.RecentEmpty.IsVisible = drawer.RecentList.Children.Count == 0;
            }
            catch (Exception ex) { Log.Debug("RefreshPageDrawer: {E}", ex.Message); }
        }



        private void SyncRailChips(Tabs.SettingsTabView dash, Panel panel, IEnumerable<SettingsPaletteEntry> entries)
        {
            if (!_railChips.TryGetValue(panel, out var cache)) _railChips[panel] = cache = new();
            var wanted = new List<Button>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in entries)
            {
                ids.Add(entry.Id);
                var state = new RailChipState(entry.Label, entry.Context, Loc.Get("rail_chip_tip"),
                    entry.Glyph, IsNavEntryLocked(entry.TabKey), _railArtRevision);
                if (!cache.TryGetValue(entry.Id, out var old) || old.State != state)
                {
                    RailChipBuildCount++;   // dashboard stacks only; the page drawer rebuilds on its own
                    cache[entry.Id] = (state, BuildRailChip(dash, entry));
                }
                wanted.Add(cache[entry.Id].Chip);
            }
            foreach (var id in cache.Keys.Where(id => !ids.Contains(id)).ToArray()) cache.Remove(id);
            // Remove only retired/repainted chips; moves preserve the button and its handlers.
            foreach (var child in panel.Children.ToArray())
                if (child is not Button chip || !wanted.Contains(chip)) panel.Children.Remove(child);
            for (var i = 0; i < wanted.Count; i++)
            {
                var chip = wanted[i];
                if (i < panel.Children.Count && ReferenceEquals(panel.Children[i], chip)) continue;
                panel.Children.Remove(chip);
                panel.Children.Insert(i, chip);
            }
        }

        private Button BuildRailChip(Tabs.SettingsTabView dash, SettingsPaletteEntry entry)
        {
            bool locked = IsNavEntryLocked(entry.TabKey);
            var grid = new Grid();
            var face = BuildRailChipArt(dash, entry.Id, grid, out bool painted);
            if (!painted)
            {
                grid.Children.Add(RailChipScrim(dash));
                grid.Children.Add(new TextBlock
                {
                    Text = entry.Glyph, FontSize = 17,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 2, 0, 0),
                });
            }
            // WPF RailChipCaption style, inline.
            grid.Children.Add(new TextBlock
            {
                Text = entry.Label, FontSize = 8.5, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White,
                TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(2, 0, 2, 3),
            });
            if (locked)
            {
                grid.Children.Add(new TextBlock
                {
                    Text = "🔒", FontSize = 9,
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 2, 3, 0),
                });
            }

            // WPF MainWindow.FavoritesRail.cs:256-265: share the badge rule and keep the lock clear.
            if (V2Badges.ChipWearsV2Pill(entry.Id, PrizeOwnership.FlashV2Owned(), PrizeOwnership.BubbleV2Owned()))
            {
                var pill = FlashFeatureControl.NewV2Badge(
                    locked ? new Thickness(3, 2, 0, 0) : new Thickness(0, 2, 3, 0), compact: true);
                pill.HorizontalAlignment = locked ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                pill.VerticalAlignment = VerticalAlignment.Top;
                grid.Children.Add(pill);
            }

            var chip = new Button { Content = grid, Tag = entry.Id };
            if (dash.FavoritesRail.TryFindResource("RailChipStyle", out var theme) && theme is global::Avalonia.Styling.ControlTheme ct)
                chip.Theme = ct;
            ToolTip.SetTip(chip, string.IsNullOrEmpty(entry.Context)
                ? entry.Label + "\n" + Loc.Get("rail_chip_tip")
                : entry.Label + "  ·  " + entry.Context + "\n" + Loc.Get("rail_chip_tip"));
            if (face != null) chip.Background = face;
            if (locked && this.TryFindResource("Tier1GoldBorderBrush", out var gold) && gold is IBrush g) chip.BorderBrush = g;
            chip.Click += (_, _) => OpenDestination(entry);
            AttachPinMenu(chip, entry.Id);
            return chip;
        }

        /// <summary>WPF BuildRailChipArt (:253): Cover (scene art, railChip crop) or Plate (square icon).</summary>
        private static IBrush? BuildRailChipArt(Tabs.SettingsTabView dash, string paletteId, Grid grid, out bool painted)
        {
            painted = false;
            try
            {
                var art = FavoritesRailArt.For(paletteId);
                if (art == null) return null;
                var candidates = FavoritesRailArt.Candidates(art.ResourcePath, FavoritesRailArt.ThemeSuffix(CoreMods.ActiveModId));
                return art.Fit == RailArtFit.Plate
                    ? BuildPlateFace(dash, candidates, grid, out painted)
                    : BuildCoverFace(dash, art.ResourcePath, candidates, grid, out painted);
            }
            catch (Exception ex) { Log.Debug("BuildRailChipArt({Id}): {E}", paletteId, ex.Message); }
            return null;
        }

        private static IBrush? BuildCoverFace(Tabs.SettingsTabView dash, string basePath, IReadOnlyList<string> candidates,
                                              Grid grid, out bool painted)
        {
            painted = false;
            foreach (var path in candidates)
            {
                var probe = RailArt(path, FavoritesRailArt.BaseDecodeWidth);
                if (probe == null) continue;
                bool modArt = CoreModArt.HasOverride(path);
                double aspect = probe.Size.Height > 0 ? probe.Size.Width / probe.Size.Height : 0;
                var vb = ModArtFramingRegistry.ResolveViewbox(basePath, ModArtFramingRegistry.SurfaceRailChip, modArt, aspect, modArt ? ActiveModFraming(basePath) : null);
                var width = FavoritesRailArt.DecodeWidthFor(vb.Width);
                var bitmap = width > FavoritesRailArt.BaseDecodeWidth ? RailArt(path, width) ?? probe : probe;
                grid.Children.Add(RailChipScrim(dash));
                painted = true;
                return new ImageBrush(bitmap)
                {
                    Stretch = Stretch.UniformToFill,
                    SourceRect = new RelativeRect(vb.X, vb.Y, vb.Width, vb.Height, RelativeUnit.Relative),
                };
            }
            return null;
        }

        // WPF MainWindow.xaml.cs:3064-3082: path separators and case are author-independent.
        private static ModArtFraming? ActiveModFraming(string resourcePath)
        {
            var map = CoreMods.ActiveModPackage?.Manifest.ArtFraming;
            if (map == null) return null;
            foreach (var entry in map)
            {
                if (entry.Value == null || !string.Equals(entry.Key.Replace('\\', '/'), resourcePath,
                        StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var surface in entry.Value)
                    if (string.Equals(surface.Key, ModArtFramingRegistry.SurfaceRailChip, StringComparison.OrdinalIgnoreCase))
                        return surface.Value;
                return null;
            }
            return null;
        }

        private static IBrush? BuildPlateFace(Tabs.SettingsTabView dash, IReadOnlyList<string> candidates, Grid grid, out bool painted)
        {
            painted = false;
            foreach (var path in candidates)
            {
                var icon = RailArt(path, FavoritesRailArt.PlateIconDecodeWidth);
                if (icon == null) continue;
                var soft = RailArt(path, FavoritesRailArt.PlateBackdropDecodeWidth) ?? icon;
                grid.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(8), IsHitTestVisible = false,
                    Background = new SolidColorBrush(Color.FromArgb(0xA6, 0x0E, 0x0A, 0x1A)),
                });
                grid.Children.Add(RailChipScrim(dash));
                grid.Children.Add(new Border
                {
                    Width = FavoritesRailArt.PlateIconSize, Height = FavoritesRailArt.PlateIconSize,
                    CornerRadius = new CornerRadius(5), ClipToBounds = true,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 1, 0, 0), IsHitTestVisible = false,
                    Background = new ImageBrush(icon) { Stretch = Stretch.Uniform },
                });
                painted = true;
                return new ImageBrush(soft) { Stretch = Stretch.UniformToFill };
            }
            return null;
        }

        private static Border RailChipScrim(Tabs.SettingsTabView dash) => new()
        {
            CornerRadius = new CornerRadius(8), IsHitTestVisible = false,
            Background = dash.FavoritesRail.TryFindResource("RailChipScrim", out var b) ? b as IBrush : null,
        };

        // WPF ModResourceResolver.cs:149 keys decoded art by mod as well as path and width:
        // embedded nav twins can differ even when neither mod supplies an override file.
        private static readonly Dictionary<(string, string, int), Bitmap?> RailArtCache = new();
        private static Bitmap? RailArt(string path, int width)
        {
            var key = (CoreMods.ActiveModId, CoreModArt.OverridePath(path) ?? path, width);
            lock (RailArtCache)
            {
                if (!RailArtCache.TryGetValue(key, out var bmp))
                    RailArtCache[key] = bmp = ModArt.TryLoad(path, width);
                return bmp;
            }
        }

        /// <summary>WPF OpenDestination (:357): the palette's navigation verb; the four Library
        /// launchers press their button instead.</summary>
        internal void OpenDestination(SettingsPaletteEntry entry)
        {
            try
            {
                if (entry.Id.StartsWith("launch.", StringComparison.Ordinal)
                    && entry.ElementNames.Length > 0
                    && Named<Button>(entry.ElementNames[0]) is { } launcher)
                {
                    launcher.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    return;
                }
                SettingsPaletteWindow.Navigate(this, entry);
            }
            catch (Exception ex) { Log.Warning(ex, "Favorites rail: could not open {Id}", entry.Id); }
        }

        /// <summary>WPF NoteDestinationOpened (:378): RECENT's one input, called from ShowTab.</summary>
        internal void NoteDestinationOpened(string tabKey, bool deferRail = false)
        {
            try
            {
                var s = CoreSettings.Current;
                if (s == null) return;
                var id = FavoritesRailRule.DestinationIdForTab(tabKey, SettingsPaletteIndex.All);
                if (id == null) return;
                var entry = SettingsPaletteIndex.All.FirstOrDefault(e => e.Id == id);
                if (entry == null || !entry.Available) return;
                if (!FavoritesRailRule.NoteOpened(s.RailRecent, id)) return;
                // Home refreshes on arrival. Building its hidden chips here adds layout and
                // template work to every other page's first frame (including the click leaving Home).
                CoreSettings.Save();
                // The page drawer is on screen on every page (WPF RefreshDashboardRail repaints it too), so it
                // still follows a new RECENT entry when the hidden Home rail waits for arrival.
                if (!deferRail) RefreshFavoritesRail();
                else RefreshPageDrawer();
            }
            catch (Exception ex) { Log.Debug("NoteDestinationOpened({Tab}): {E}", tabKey, ex.Message); }
        }

        internal void TogglePinned(string id)
        {
            var s = CoreSettings.Current;
            if (s == null) return;
            bool wasPinned = FavoritesRailRule.IsPinned(s.RailFavorites, id);
            bool changed = wasPinned
                ? FavoritesRailRule.Unpin(s.RailFavorites, id)
                : FavoritesRailRule.TryPin(s.RailFavorites, id);
            if (!changed) return;
            CoreSettings.Save();
            RefreshFavoritesRail();
            // WPF TogglePinned (11552cadf): the column is a drawer, closed by default, so a new
            // favorite slides it out for a moment.
            if (!wasPinned)
            {
                if (PageFavorites?.IsVisible == true) PageFavorites.SetOpen(true, true);
                try { SettingsPage?.PeekFavoritesDrawer(id); }
                catch (Exception ex) { Log.Debug("PeekFavoritesDrawer({Id}): {E}", id, ex.Message); }
            }
        }

        /// <summary>WPF WireFavoritePinMenus (:411): a pin menu on every rail row, door header and
        /// Play card that has a palette row; uncreated PlayTab is wired when materialized.</summary>
        private void WireFavoritePinMenus()
        {
            foreach (var (element, id) in FavoritePinMap)
            {
                if (element.StartsWith("BtnPlay", StringComparison.Ordinal)) continue;
                var target = NamedIfCreated<Control>(element);
                if (target == null) { Log.Debug("Favorites rail: no element named {Name} to pin", element); continue; }
                AttachPinMenu(target, id);
            }
            if (NamedIfCreated<Control>("PlayTab") is { } play) WirePlayWallPinMenus(play);
        }

        private void WirePlayWallPinMenus(Control play)
        {
            foreach (var (element, id) in FavoritePinMap)
            {
                if (!element.StartsWith("BtnPlay", StringComparison.Ordinal)) continue;
                var target = play.FindControl<Control>(element);
                if (target == null) { Log.Debug("Favorites rail: no Play element named {Name} to pin", element); continue; }
                AttachPinMenu(target, id);
            }
        }

        /// <summary>WPF AttachPinMenu (:436): a Pin/Unpin menu rebuilt on each open. No rail hold:
        /// the section rail never overlays the page, so there is nothing to keep open.</summary>
        internal void AttachPinMenu(Control target, string id)
        {
            var menu = new ContextMenu();
            target.ContextMenu = menu;
            menu.Opening += (_, _) =>
            {
                menu.Items.Clear();
                var favs = CoreSettings.Current?.RailFavorites;
                bool pinned = FavoritesRailRule.IsPinned(favs, id);
                var item = new MenuItem
                {
                    Header = pinned ? Loc.Get("rail_unpin")
                           : FavoritesRailRule.IsFull(favs) ? Loc.Get("rail_favorites_full")
                           : Loc.Get("rail_pin"),
                    IsEnabled = pinned || !FavoritesRailRule.IsFull(favs),
                };
                item.Click += (_, _) => TogglePinned(id);
                menu.Items.Add(item);
            };
        }
    }
}
