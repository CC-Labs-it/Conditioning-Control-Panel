using System.IO;
using Serilog;

namespace ConditioningControlPanel
{
    /// <summary>
    /// The two filesystem roots Core code needs, without reaching into the WPF <c>App</c>.
    ///
    /// <para><see cref="UserData"/> resolves itself — it is immutable for the process lifetime and
    /// already platform-neutral (LocalApplicationData maps to ~/.local/share on Linux), so nothing
    /// has to seed it and there is no initialization-order hazard.</para>
    ///
    /// <para><see cref="EffectiveAssets"/> is NOT immutable: it changes when the user picks a custom
    /// assets folder in Settings, so it must stay a live delegate, never a snapshot. The WPF head
    /// seeds <see cref="EffectiveAssetsProvider"/> in <c>App</c>'s static constructor; a future
    /// Avalonia/VR head seeds the same hook with its own resolution.</para>
    /// </summary>
    public static class CorePaths
    {
        /// <summary>
        /// User data folder in LocalAppData - persists across updates.
        /// CCP_USERDATA_DIR redirects the whole tree (settings, logs, content, mods) so test
        /// harnesses can run against a sandbox instead of the real profile; same env-hook
        /// pattern as the CCP_STRESS_* knobs.
        /// </summary>
        public static string UserData { get; } = ResolveUserData();

        /// <summary>WPF's roaming data location; sandbox runs and the Windows preview (<see cref="PreviewProfile"/>)
        /// stay under their own root.</summary>
        public static string RoamingData => UserData == WpfUserData
            ? WpfRoamingData
            : Path.Combine(UserData, "roaming", "ConditioningControlPanel");

        /// <summary>The WPF app's own folders, whatever this process uses. The preview only reads them (first-start copy).</summary>
        public static string WpfUserData => OperatingSystem.IsMacOS()
            ? MacProfilePaths.Default(Environment.SpecialFolder.LocalApplicationData, PreviewProfile.WpfFolderName)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), PreviewProfile.WpfFolderName);
        public static string WpfRoamingData => OperatingSystem.IsMacOS()
            ? MacProfilePaths.Default(Environment.SpecialFolder.ApplicationData, PreviewProfile.WpfFolderName)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), PreviewProfile.WpfFolderName);

        /// <summary>The roaming folder the older services name by hand (custom presets, custom sessions, moderation counter):
        /// follows the active profile, including test sandboxes.</summary>
        public static string LegacyRoamingData => RoamingData;

        private static string ResolveUserData()
        {
            string? overrideDir = null;
            try { overrideDir = Environment.GetEnvironmentVariable("CCP_USERDATA_DIR"); }
            catch { }
            var root = UserDataFor(overrideDir);
            if (root == overrideDir)
            {
                // A sandbox never reaches a real server. Outside any catch on purpose: a guard that
                // failed must fail loudly, never fall back quietly to the real profile.
                Services.SandboxNet.Install();
            }
            else if (PreviewProfile.IsActive)
            {
                // First start of the Windows preview: copy the WPF profile once. A failed copy leaves an empty preview
                // profile, never a crash and never a write into WPF's folders.
                try { PreviewProfile.Seed(WpfUserData, WpfRoamingData, root); }
                catch (Exception ex) { Log.Warning(ex, "[PREVIEW] Could not copy the WPF profile into {Root}", root); }
            }
            return root;
        }

        /// <summary>Never silently turn an invalid sandbox into a real profile.</summary>
        public static string UserDataFor(string? overrideDir)
        {
            if (OperatingSystem.IsMacOS() && overrideDir is { Length: 0 })
                throw new ArgumentException("CCP_USERDATA_DIR is empty.", nameof(overrideDir));
            if (string.IsNullOrEmpty(overrideDir))
            {
                var folder = PreviewProfile.IsActive ? PreviewProfile.FolderName : PreviewProfile.WpfFolderName;
                return OperatingSystem.IsMacOS()
                    ? MacProfilePaths.Default(Environment.SpecialFolder.LocalApplicationData, folder)
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), folder);
            }
            if (!Path.IsPathFullyQualified(overrideDir) || Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(overrideDir))) == null)
                throw new ArgumentException("CCP_USERDATA_DIR must be an absolute directory below a filesystem root.", nameof(overrideDir));
            return overrideDir;
        }

        /// <summary>
        /// Supplied by the host head. Invoked on every <see cref="EffectiveAssets"/> read on purpose:
        /// the answer changes at runtime, so caching it here would serve a stale folder the moment
        /// the user repoints Settings.CustomAssetsPath. volatile because the host seeds it on the
        /// startup thread and background readers never touch the host's type initializer.
        /// </summary>
        public static volatile Func<string>? EffectiveAssetsProvider;

        /// <summary>
        /// Effective assets folder - the user's custom folder when one is configured and present,
        /// otherwise the default under <see cref="UserData"/>. Use this for all asset loading.
        /// The fallback is exactly what the host returns before it has settings loaded.
        /// Not free: the host's getter stats the custom folder on every read, so hoist it into a
        /// local inside a loop rather than re-reading it per item.
        /// </summary>
        public static string EffectiveAssets =>
            EffectiveAssetsProvider?.Invoke() ?? Path.Combine(UserData, "assets");

        /// <summary>
        /// Returns a temp directory for media files (decrypted packs, video downloads, etc.)
        /// located inside the effective assets path so it lives on the same drive as assets.
        /// Falls back to system temp if the assets path isn't available yet.
        /// </summary>
        public static string MediaTemp()
        {
            try
            {
                var assetsPath = EffectiveAssets;
                if (!string.IsNullOrEmpty(assetsPath))
                {
                    var tempDir = Path.Combine(assetsPath, ".temp");
                    Directory.CreateDirectory(tempDir);
                    return tempDir;
                }
            }
            catch (Exception ex)
            {
                Log.Debug("GetMediaTempPath: Could not use assets temp dir, falling back to system temp: {Error}", ex.Message);
            }
            return Path.GetTempPath();
        }

        /// <summary>
        /// Ensures a configured custom assets folder and its standard subfolders
        /// (images/videos/audio/wallpapers) exist. The default UserAssetsPath subdirs are
        /// created unconditionally at startup, but a custom path is only known after
        /// settings load — and if its folder is missing, EffectiveAssetsPath silently
        /// falls back to the default location, sending imports/extractions to the wrong
        /// place even though settings show the custom path (#391).
        /// </summary>
        public static void EnsureCustomAssetsDirectories(string? customPath)
        {
            if (string.IsNullOrWhiteSpace(customPath)) return;

            try
            {
                // CreateDirectory creates the parent customPath too if absent.
                Directory.CreateDirectory(Path.Combine(customPath, "images"));
                Directory.CreateDirectory(Path.Combine(customPath, "videos"));
                // Same reason as the default scaffold: AI audio effects read assets/audio (#1120).
                Directory.CreateDirectory(Path.Combine(customPath, "audio"));
                Directory.CreateDirectory(Path.Combine(customPath, "wallpapers"));
                Log.Information("Ensured custom assets directories at {Path}", customPath);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not create custom assets directories at {Path} — EffectiveAssetsPath will fall back to the default location", customPath);
            }
        }
    }
}
