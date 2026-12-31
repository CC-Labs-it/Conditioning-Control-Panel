using System.Collections.Generic;
using Avalonia.Media;

namespace ConditioningControlPanel.Avalonia.Platform
{
    /// <summary>
    /// The head's font setup (distro-check F1/F4; type faces decision 2026-12-09 in docs/avalonia-decisions.html,
    /// which supersedes the 2026-10-10 Inter default).
    /// - Default family = the face WPF 7.4.5 draws unstyled text in: the system Segoe UI on Windows (WPF's
    ///   MainWindow sets FontFamily="Segoe UI" and every other window inherits SystemFonts.MessageFontFamily, also
    ///   Segoe UI), and the bundled CCP Sans (Selawik, metric-compatible) elsewhere. Never empty, so a system with no
    ///   fonts at all starts instead of aborting with "Default font family name can't be null or empty".
    /// - "Fredoka" resolves to static Light..Bold instances of WPF's variable Fredoka.ttf (/Fonts/#Fredoka), so
    ///   every "Fredoka, Segoe UI" site draws the WPF display face instead of the fontconfig default.
    /// - Content emoji: the system emoji font first (keeps colour emoji on desktops that have one), then
    ///   the bundled monochrome Noto Emoji, so a minimal install shows glyphs instead of tofu.
    /// </summary>
    internal static class AppFonts
    {
        public const string Inter = "fonts:Inter#Inter";
        /// <summary>The system face WPF names for all ordinary text (Windows only).</summary>
        public const string SegoeUi = "Segoe UI";
        public const string Fredoka = "avares://CCP.Avalonia/Resources/fonts/fredoka#Fredoka";
        public const string PromoRound = "avares://CCP.Avalonia/Resources/fonts/promo#Fredoka";
        public const string PromoMono = "avares://CCP.Avalonia/Resources/fonts/promo#Courier Prime";
        public const string NotoEmoji = "avares://CCP.Avalonia/Resources/fonts#Noto Emoji";
        public const string Mono = "avares://CCP.Avalonia/Resources/emi/fonts#Noto Sans Mono";
        // Off-Windows stand-ins for the Windows faces WPF names (2026-11-06, owner: "bundle free look-alikes").
        // Segoe UI: Selawik with Segoe UI line height (OFL-CCPSans.txt), answered by UiSansFontCollection so each asked
        // weight draws the face WPF draws from Segoe UI (Medium -> Semibold).
        public const string UiSans = "fonts:CCPSans#" + UiSansFontCollection.Family;
        public const string UiSansBlack = "fonts:CCPSans#" + UiSansFontCollection.BlackFamily;
        public const string Anton = "avares://CCP.Avalonia/Resources/fonts/display#Anton";          // Impact
        public const string ComicNeue = "avares://CCP.Avalonia/Resources/fonts/display#Comic Neue"; // Comic Sans MS

        /// <summary>The never-empty default face, per system (decision 2026-12-09): WPF's Segoe UI on Windows,
        /// the bundled metric-compatible CCP Sans elsewhere.</summary>
        public static string Default => DefaultFor(System.OperatingSystem.IsWindows());

        internal static string DefaultFor(bool windows) => windows ? SegoeUi : UiSans;

        // Emoji blocks only, so text symbols the UI face lacks (arrows, CJK, ...) still go to the system.
        private static readonly UnicodeRange EmojiRange = UnicodeRange.Parse("2300-23FF, 2600-27BF, 2B00-2BFF, 1F000-1FAFF");
        // Selawik is Latin-only; Segoe UI (what WPF draws) covers Greek and Cyrillic, so does the bundled Inter,
        // instead of whatever fontconfig picks (the ru.json UI).
        private static readonly UnicodeRange GreekCyrillicRange = UnicodeRange.Parse("0370-03FF, 0400-052F, 1C80-1C8F, 1F00-1FFF");

        private static FontManager? _uiSansRegisteredOn;

        /// <summary>Registers the system emoji collection the default <see cref="Options"/> falls back to, and the
        /// bundled Segoe UI stand-in.</summary>
        public static void Register(FontManager fonts)
        {
            fonts.AddFontCollection(new SystemEmojiFontCollection(SystemEmojiFontCollection.OpenSystemEmoji()));
            EnsureUiSans(fonts);
        }

        /// <summary>Adds the CCP Sans collection once per font manager. App.Initialize calls it too, so an app built
        /// without <see cref="Register"/> (test hosts) still resolves <see cref="UiSans"/>.</summary>
        public static void EnsureUiSans(FontManager fonts)
        {
            if (ReferenceEquals(_uiSansRegisteredOn, fonts)) return;
            fonts.AddFontCollection(new UiSansFontCollection());
            _uiSansRegisteredOn = fonts;
        }

        /// <param name="systemEmoji">false pins the bundled emoji ahead of the system (render locks).</param>
        public static FontManagerOptions Options(bool systemEmoji = true) => Options(systemEmoji, System.OperatingSystem.IsWindows());

        /// <param name="windows">The system the map is for (tests read the Linux map on a Windows host).</param>
        internal static FontManagerOptions Options(bool systemEmoji, bool windows)
        {
            var fallbacks = new List<FontFallback>();
            // Not the bare system "emoji" family: bold/italic emoji there go through Avalonia's synthetic-typeface
            // copy that can SIGSEGV under GC (SystemEmojiFontCollection). Same font, loaded by our own collection.
            if (systemEmoji && SystemEmojiFontCollection.SystemFamilyName() is { } emoji)
                fallbacks.Add(new FontFallback { FontFamily = new FontFamily(SystemEmojiFontCollection.CollectionKey + "#" + emoji), UnicodeRange = EmojiRange });
            fallbacks.Add(new FontFallback { FontFamily = new FontFamily(NotoEmoji), UnicodeRange = EmojiRange });
            var mappings = new Dictionary<string, FontFamily> { ["Fredoka"] = new FontFamily(Fredoka) };
            // Every link in WPF's Font.Mono chain (App.xaml) needs a portable mapping. Avalonia
            // cannot resolve generic "monospace" inside a composite family (the returned family's
            // name must contain the requested one). Bundled Noto Sans Mono serves both cases.
            // On Windows nothing else is mapped: Segoe UI, Consolas, Impact and Comic Sans MS are the system's own,
            // and Skia's DirectWrite matching picks the same face per weight as WPF (lane-q6.log).
            if (!windows)
            {
                mappings["Cascadia Mono"] = mappings["Consolas"] = mappings["Courier New"] =
                    mappings["monospace"] = new FontFamily(Mono);
                // WPF's display faces, none of which Linux has: without these "Impact, Arial Black, Segoe UI"
                // (marquee, bubble count, video overlay) and every "Segoe UI" site drew a fontconfig pick.
                mappings["Segoe UI"] = new FontFamily(UiSans);
                mappings["Segoe UI Semibold"] = new FontFamily("fonts:CCPSans#CCP Sans Semibold");
                mappings["Segoe UI Light"] = new FontFamily("fonts:CCPSans#CCP Sans Light");
                // Segoe UI Black is one of Segoe UI's own faces in WPF (ExtraBold and Black draw it): the same stand-in.
                mappings["Segoe UI Black"] = new FontFamily(UiSansBlack);
                mappings["Impact"] = new FontFamily(Anton);
                mappings["Comic Sans MS"] = mappings["Comic Sans"] = new FontFamily(ComicNeue);
                // A heavy grotesque that is not Segoe UI: the bundled Inter.
                mappings["Arial Black"] = new FontFamily(Inter);
                fallbacks.Add(new FontFallback { FontFamily = new FontFamily(Inter), UnicodeRange = GreekCyrillicRange });
            }
            return new FontManagerOptions
            {
                // WPF draws unstyled text in Segoe UI; off Windows that is the bundled CCP Sans. Both always resolve,
                // so a font-less system still starts (distro-check F1).
                DefaultFamilyName = DefaultFor(windows),
                FontFamilyMappings = mappings,
                FontFallbacks = fallbacks,
            };
        }
    }
}
