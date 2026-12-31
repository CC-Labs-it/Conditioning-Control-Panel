using System.IO;
using Serilog;

namespace ConditioningControlPanel
{
    /// <summary>
    /// The Windows preview of the Avalonia head installs BESIDE the WPF app (owner, 2026-11-26): its own install
    /// folder, its own user data folder and its own single-instance names, with the WPF data copied over once on
    /// its first start. The preview installer (installer-preview.iss) drops <see cref="MarkerFile"/> beside the
    /// exe; nothing else ever does, so the WPF head, CI, tests and the Linux tarball keep today's paths.
    /// </summary>
    public static class PreviewProfile
    {
        public const string MarkerFile = "ccp-preview.ini";
        public const string FolderName = "ConditioningControlPanelPreview";
        public const string WpfFolderName = "ConditioningControlPanel";
        public const string SeedReportFile = "preview-seeded.txt";

        /// <summary>True only for an exe installed by the preview installer.</summary>
        public static bool IsActive { get; } = Detect(AppContext.BaseDirectory, Environment.ProcessPath);

        /// <summary>The marker beside the exe, and never the WPF exe: a preview installed by hand into the WPF folder
        /// must not move the WPF app onto the preview's data.</summary>
        public static bool Detect(string? baseDirectory, string? processPath)
        {
            try
            {
                if (string.IsNullOrEmpty(baseDirectory) || !File.Exists(Path.Combine(baseDirectory, MarkerFile))) return false;
                var exe = Path.GetFileName(processPath ?? "");
                return !string.Equals(exe, WpfFolderName + ".exe", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(exe, WpfFolderName, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>First start of the preview: copy the WPF profile (local data plus its roaming folder, which lands
        /// in the preview's own roaming subfolder, see <see cref="CorePaths.RoamingData"/>). Reads WPF's folders and
        /// never writes them. Copies into a temp sibling and renames it into place, so a second instance starting at
        /// the same moment cannot see a half copy. Returns false when the preview folder already exists or there is
        /// no WPF profile to copy.</summary>
        public static bool Seed(string wpfLocal, string wpfRoaming, string previewRoot)
        {
            if (Directory.Exists(previewRoot)) return false;
            bool hasLocal = Directory.Exists(wpfLocal), hasRoaming = Directory.Exists(wpfRoaming);
            if (!hasLocal && !hasRoaming) return false;

            var temp = previewRoot + ".seeding-" + Environment.ProcessId;
            int copied = 0, failed = 0;
            long bytes = 0;
            if (hasLocal) CopyTree(wpfLocal, temp, top: true, ref copied, ref failed, ref bytes);
            if (hasRoaming) CopyTree(wpfRoaming, Path.Combine(temp, "roaming", WpfFolderName), top: false, ref copied, ref failed, ref bytes);
            Directory.CreateDirectory(temp);
            File.WriteAllText(Path.Combine(temp, SeedReportFile),
                $"Copied from {wpfLocal} and {wpfRoaming} at {DateTime.UtcNow:O}: {copied} files, {bytes} bytes, {failed} skipped (in use or unreadable).\n");
            try
            {
                Directory.Move(temp, previewRoot);
            }
            catch (IOException) when (Directory.Exists(previewRoot))
            {
                // Another first start won the race: keep its copy.
                try { Directory.Delete(temp, recursive: true); } catch { }
                return false;
            }
            Log.Information("[PREVIEW] Seeded {Root} from the WPF profile: {Files} files, {Bytes} bytes, {Failed} skipped", previewRoot, copied, bytes, failed);
            return true;
        }

        /// <summary>Preview bug 36, the owner's option A (survey, 13 December): the seed copies WPF's settings, and a
        /// custom assets path naming WPF's own default folder (<c>&lt;WPF user data&gt;/assets</c>) made the preview read,
        /// write and sweep the WPF app's media. On the preview profile that one path is dropped, so the preview uses the
        /// copy it made of that folder; a library kept anywhere else stays shared. Runs at every start, so a profile that
        /// already carries the path is healed once; it changes the setting only and never moves or deletes a file.
        /// Returns true when it changed the setting (the caller saves).</summary>
        public static bool HealCopiedAssetsPath(ConditioningControlPanel.Models.AppSettings? settings, bool previewActive, string wpfUserData)
        {
            if (!previewActive || settings == null || string.IsNullOrWhiteSpace(settings.CustomAssetsPath)) return false;
            if (!SamePath(settings.CustomAssetsPath, Path.Combine(wpfUserData, "assets"))) return false;
            Log.Information("[PREVIEW] Copied assets path {Path} is the WPF app's own folder: the preview uses its own copy", settings.CustomAssetsPath);
            settings.CustomAssetsPath = "";
            return true;
        }

        /// <summary>The same folder, ignoring a trailing separator (and letter case on Windows).</summary>
        internal static bool SamePath(string a, string b)
        {
            try
            {
                static string N(string p) => Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return string.Equals(N(a), N(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            }
            catch { return false; }
        }

        /// <summary>True when <paramref name="path"/> is <paramref name="folder"/> or lies inside it.</summary>
        internal static bool IsInside(string path, string folder)
        {
            try
            {
                if (SamePath(path, folder)) return true;
                var f = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                return Path.GetFullPath(path).StartsWith(f, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            }
            catch { return false; }
        }

        /// <summary>Skipped at the top of the local profile: WebView2 profiles (locked while WPF runs, and the Avalonia
        /// head keeps its own browser_data_avalonia), logs and scratch media. Lock files are skipped everywhere.</summary>
        internal static bool SkipTopLevelDirectory(string name) =>
            name.StartsWith("browser_data", StringComparison.OrdinalIgnoreCase)
            || name.Equals("logs", StringComparison.OrdinalIgnoreCase)
            || name.Equals("EBWebView", StringComparison.OrdinalIgnoreCase);

        static void CopyTree(string from, string to, bool top, ref int copied, ref int failed, ref long bytes)
        {
            Directory.CreateDirectory(to);
            string[] files, dirs;
            try { files = Directory.GetFiles(from); dirs = Directory.GetDirectories(from); }
            catch (Exception ex) { failed++; Log.Warning("[PREVIEW] Seed could not list {Dir}: {Error}", from, ex.Message); return; }
            foreach (var file in files)
            {
                if (file.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)) continue;
                // What the webcam remembers about the eyes stays the one copy: taking the consent back has to delete it.
                if (Path.GetFileName(file).StartsWith(Services.Webcam.GazeMemoryFile.Prefix, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var target = Path.Combine(to, Path.GetFileName(file));
                    File.Copy(file, target, overwrite: false);
                    copied++;
                    bytes += new FileInfo(target).Length;
                }
                catch (Exception ex) { failed++; Log.Warning("[PREVIEW] Seed skipped {File}: {Error}", file, ex.Message); }
            }
            foreach (var dir in dirs)
            {
                var name = Path.GetFileName(dir);
                if (top && SkipTopLevelDirectory(name)) continue;
                if (name.Equals(".temp", StringComparison.OrdinalIgnoreCase)) continue;
                try { if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) continue; }   // never follow a junction
                catch { continue; }
                CopyTree(dir, Path.Combine(to, name), top: false, ref copied, ref failed, ref bytes);
            }
        }
    }
}
