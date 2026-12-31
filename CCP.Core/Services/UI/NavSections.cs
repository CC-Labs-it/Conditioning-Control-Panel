using System;
using System.Collections.Generic;
using System.Linq;

namespace ConditioningControlPanel.Services.UI
{
    /// <summary>What a pill on a section page does when clicked.</summary>
    public enum NavTabKind
    {
        /// <summary>A ShowTab key with its own view.</summary>
        Tab,
        /// <summary>A place inside another view (a scroll target, a rack entry, a Settings section).</summary>
        Zone,
        /// <summary>Opens its own window (Just Drop).</summary>
        Window,
        /// <summary>Opens a dialog or a window from the Library (mods, phrases, media log).</summary>
        Launcher,
    }

    /// <summary>One pill on a section page. <paramref name="Tier"/> 0 = free, 1 = Basic, 2 = Prime.
    /// <paramref name="Hidden"/> = owned by the section (SectionForTab answers it) but drawn as no pill.
    /// <paramref name="Big"/> = the section's second door: a large button beside the pills (Avalonia).</summary>
    public sealed record NavTab(string Key, string LabelKey, NavTabKind Kind, int Tier = 0, bool Hidden = false, bool Big = false);

    /// <summary>One labelled row on the rail and the pills its page carries.</summary>
    public sealed record NavSection(string Key, string LabelKey, string DefaultTab, NavTab[] Tabs);

    /// <summary>
    /// The navigation table, 2026-10-06 rework: seven sections and the Settings gear. Pure on
    /// purpose (no WPF), so the rail, the tab strip, the palette and the tests read one truth.
    ///
    /// <para>Tab keys are ShowTab keys except where <see cref="NavTabKind"/> says otherwise. The
    /// Settings gear's pills are AppSettingsTabView section keys (Zone), and its page key is
    /// "appsettings": the tab key "settings" is the DASHBOARD, owned by Home.</para>
    ///
    /// <para>Order and labels freeze for six months once the rework ships (NavSectionsTests).</para>
    /// </summary>
    public static class NavSections
    {
        public const string Home = "home";
        public const string Studio = "studio";
        public const string Companion = "companion";
        public const string Play = "play";
        public const string Social = "social";
        public const string You = "you";
        public const string Library = "library";
        public const string Settings = "settings";

        private static NavTab T(string key, string label, int tier = 0, bool hidden = false) =>
            new(key, label, NavTabKind.Tab, tier, hidden);
        private static NavTab Z(string key, string label, int tier = 0, bool hidden = false) =>
            new(key, label, NavTabKind.Zone, tier, hidden);
        private static NavTab W(string key, string label, int tier = 0) => new(key, label, NavTabKind.Window, tier);
        private static NavTab L(string key, string label) => new(key, label, NavTabKind.Launcher);

        /// <summary>Rail order, top to bottom, gear last. Frozen by NavSectionsTests.</summary>
        public static readonly IReadOnlyList<NavSection> Order = new[]
        {
            new NavSection(Home, "nav_door_home", "settings", new[]
            {
                T("settings", "tab_dashboard"),
                // Polish 12 (owner, 2026-10-07): the full vault is back as its own page. Hidden
                // (round 2, owner): Home draws no pills, the rail's Home row is the way back.
                T("premium", "nav_tab_premium", hidden: true),
            }),
            new NavSection(Studio, "nav_door_studio", "studio", new[]
            {
                T("studio", "st4_nav_studio"),
                // The page's own title ("Presets and sessions"); tab_presets stays the short word elsewhere.
                new NavTab("presets", "sd_page_title", NavTabKind.Tab, Big: true),
                // Owner, 2026-12-24: Haptics and Scheduler & Ramp are rows of the rack, so their pills
                // only repeated it. Still owned here: ShowTab lands on the row and Effects Rack lights.
                // Toys are free (owner 2026-11-11): the pill asks the same rule as every haptics door.
                Z("haptics", "tab_haptics", tier: Services.Haptics.HapticsAccess.IsOpen ? 0 : 1, hidden: true), // StudioTab.FocusRackEntry("haptics")
                Z("ramp", "nav_tab_ramp", hidden: true),     // StudioTab.FocusRackEntry("scheduler")
                // Declutter wave 2 (2026-11-15): Just Drop left the strip for the launcher's Tools
                // door. Still owned here and ShowTab("justdrop") still opens its window; no pill.
                new NavTab("justdrop", "jd_door_title", NavTabKind.Window, Hidden: true),
            }),
            new NavSection(Companion, "nav_door_companion", "companion", new[]
            {
                T("companion", "nav_tab_chat"),
                T("personality", "nav_tab_personality"),
                T("permissions", "nav_tab_permissions"),
                T("companionlinks", "nav_tab_companionlinks"),
                T("companionai", "label_ai_badge"),             // Connection + Memory (7.1.2)
                T("bambitakeover", "tab_takeover", tier: 1),
                T("shelistening", "tab_shelistening", tier: 1),
                T("awareness", "tab_awareness", tier: 1),
            }),
            // Declutter wave 2 (2026-11-15): the games left the Play page for the launcher's Games
            // door (LauncherDoors below). Play is Eyes and Deeper and lands on Eyes.
            // ccp-bugs #1633 (7.3.0 testers could not find the games): a Games pill is back, last,
            // as a window pill. It asks first, then ShowTab("play") opens the launcher straight on
            // its Games page (PanelDoorLink); it never lights and is never remembered.
            new NavSection(Play, "nav_door_play", "playeyes", new[]
            {
                Z("playeyes", "nav_tab_eyes"),               // PlayTab scrolled to EYES (page order wins)
                // No Sessions pill (owner, 2026-12-31): it read as the session list, which lives in Studio.
                Z("playsessions", "nav_tab_sessions", hidden: true),   // PlayTab scrolled to SESSIONS, for search and links
                T("deeper", "tab_deeper"),
                W("play", "nav_tab_games"),                  // the launcher's Games door
                // Pages of their own that live inside Play's zones: owned here, no pill.
                T("gradedintake", "tab_gradedintake", hidden: true),
                T("lockdown", "tab_lockdown_mode", tier: 1, hidden: true),
                T("blinktrainer", "tab_blink_trainer", tier: 1, hidden: true),
                // The VR page (2026-12-10): Prime, reached from the Play wall's VR card, the Premium shelf,
                // the launcher tile, Ctrl+K and the catalogue toast. Owned here, no pill.
                T("vr", "vr_title", tier: 2, hidden: true),
            }),
            new NavSection(Social, "nav_section_social", "availablesubjects", new[]
            {
                T("availablesubjects", "nav_tab_lobby"),
                T("friends", "nav_tab_friends"),
                T("leaderboard", "tab_leaderboard"),
                T("remotecontrol", "tab_remote_control", tier: 1),
                T("leash", "nav_tab_leash"),
            }),
            new NavSection(You, "nav_door_you", "discord", new[]
            {
                T("discord", "tab_profile"),
                T("quests", "tab_quests"),
                T("achievements", "tab_achievements"),
                T("enhancements", "tab_enhancements"),
                T("programs", "tab_programs"),
                T("chaster", "chaster_title"),
                // Collapsed unless this account is in the fog era (MainWindow.SpiralRoom.cs).
                T("spiral", "tab_spiral", hidden: true),
            }),
            new NavSection(Library, "nav_door_library", "assets", new[]
            {
                T("assets", "tab_assets"),
                // Owner, 2026-12-24: the Folders pill only opened this same page, so it is gone. The key still lands on
                // Assets with the folder picker glowing (Ctrl+K, old favourites, tips, tours, EMI's discovery).
                T("folders", "nav_tab_folders", hidden: true),
                L("mods", "yl7_nav_mods"),
                // A page of the app since 7.5.2 (CatalogueTabView). WPF has no such page: its ShowTab opens the website.
                T("catalogue", "yl7_nav_catalogue"),
                L("phrases", "yl7_nav_phrases"),
                L("medialog", "yl7_nav_medialog"),
            }),
            new NavSection(Settings, "nav_door_settings", "appsettings", new[]
            {
                Z("general", "set2_section_general"),
                Z("account", "settings_section_plans"),
                Z("audio", "set2_section_audio"),
                Z("devices", "set2_section_devices"),
                Z("monitors", "settings_section_monitors"),
                Z("emidesk", "set2_section_emidesk"),
                Z("notifications", "set2_section_notifications"),
                Z("performance", "set2_section_performance"),
                Z("data", "set2_section_data"),
                Z("updates", "set2_section_updates"),
            }),
        };

        /// <summary>Old ShowTab keys that no longer have a home of their own: key -> (section, tab).
        /// Never dead: ShowTab lands them on the new home (and the first few hits toast "Moved").</summary>
        public static readonly IReadOnlyDictionary<string, (string Section, string Tab)> Redirects =
            new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase)
            {
                ["exclusives"] = (Home, "premium"),
                // "lab" was the old Lab page (gaze, blink, lockdown): it lands on Play > Eyes.
                // "play" was the Games pill: the chrome files it under Play > Eyes (rail memory,
                // search), but ShowTab asks LauncherDoors first and opens the launcher instead.
                ["lab"] = (Play, "playeyes"),
                ["play"] = (Play, "playeyes"),
                ["progression"] = (Home, "settings"),
                ["patreon"] = (Settings, "account"),
                ["together"] = (Social, "availablesubjects"),
            };

        /// <summary>ShowTab keys whose page left the panel for the launcher: key -> door
        /// ("games" | "tools", see PanelDoorLink). ShowTab opens that door and leaves the tab on
        /// screen alone. Never dead: with the launcher side unwired the door is the launcher itself.</summary>
        public static readonly IReadOnlyDictionary<string, string> LauncherDoors =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["play"] = PanelDoorLink.Games,
            };

        /// <summary>The launcher door a tab key opens ("games" | "tools"), or null for a panel key.</summary>
        public static string? LauncherDoorFor(string? tabKey) =>
            !string.IsNullOrEmpty(tabKey) && LauncherDoors.TryGetValue(tabKey!, out var door) ? door : null;

        /// <summary>Scroll target when the Play page shows a zone key: "sessions" or "eyes" scroll
        /// to that zone, "top" shows the page from its title, null leaves the scroll alone.
        /// Eyes is the landing, so only a click on its pill scrolls there; a rail door or a
        /// default landing on it shows the top (subtitle and the Together zone).</summary>
        public static string? PlayLandingScroll(string? tab, bool fromPill) =>
            (tab ?? "").ToLowerInvariant() switch
            {
                "playsessions" => "sessions",
                "playeyes" => fromPill ? "eyes" : "top",
                _ => null,
            };

        /// <summary>True when a remembered tab is a key whose page left for the launcher's Games
        /// door (the old Games pill): that arrival came for the games and earns the "Moved" note.</summary>
        public static bool CameForGames(string? rememberedTab) =>
            LauncherDoorFor(rememberedTab) == PanelDoorLink.Games;

        /// <summary>Old and alternate names per destination, for search ("(was X)" hints).
        /// Keyed by tab key; the Settings account section is "account", the full vault "premium".</summary>
        public static readonly IReadOnlyDictionary<string, string[]> Aliases =
            new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                ["premium"] = new[] { "Exclusives", "Premium", "Velvet Vault", "The Vault" },
                ["account"] = new[] { "Plans" },
                ["play"] = new[] { "Lab" },
                ["studio"] = new[] { "Effects Rack" },
                ["availablesubjects"] = new[] { "Available Subjects", "Together" },
            };

        /// <summary>The section by key (null when unknown).</summary>
        public static NavSection? Find(string? sectionKey)
        {
            if (string.IsNullOrEmpty(sectionKey)) return null;
            foreach (var s in Order)
                if (string.Equals(s.Key, sectionKey, StringComparison.OrdinalIgnoreCase)) return s;
            return null;
        }

        /// <summary>The tab a section opens on (its first pill unless the table says otherwise).</summary>
        public static string? DefaultTab(string? sectionKey) => Find(sectionKey)?.DefaultTab;

        /// <summary>
        /// Which section owns a tab key. Redirected old keys answer with their new section;
        /// "appsettings" answers Settings. Null for an unknown key.
        /// </summary>
        public static string? SectionForTab(string? tabKey)
        {
            if (string.IsNullOrEmpty(tabKey)) return null;
            if (Redirects.TryGetValue(tabKey!, out var r)) return r.Section;
            foreach (var s in Order)
            {
                if (string.Equals(s.DefaultTab, tabKey, StringComparison.OrdinalIgnoreCase)) return s.Key;
                foreach (var t in s.Tabs)
                    if (string.Equals(t.Key, tabKey, StringComparison.OrdinalIgnoreCase)) return s.Key;
            }
            return null;
        }

        /// <summary>Every tab key in the table, section order.</summary>
        public static IEnumerable<NavTab> AllTabs => Order.SelectMany(s => s.Tabs);
    }
}
