using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform
{
    /// <summary>
    /// Launch-time disk hygiene in the system temp folder, ported from WPF:
    /// <list type="bullet">
    /// <item><see cref="SweepUpdateDownloads"/>: App.xaml.cs CleanupStaleTempFiles (:1083-1093) deletes the
    /// updater's download folder, where the last installer (about 1.2 GB) stays after an update. This head's
    /// <see cref="AppUpdater.DownloadDir"/> is the same folder and is only wiped before the next download.</item>
    /// <item><see cref="CleanupOldPackages"/>: UpdateService.CleanupOldPackages (Services/Update/UpdateService.cs:813-1100),
    /// run in the background at launch (App.xaml.cs:2645-2655): the legacy <c>%TEMP%\Velopack</c> folder, the
    /// extraction folders older single-file builds left under <c>%TEMP%\.net\&lt;exe name&gt;</c> (the Windows publish
    /// here is single-file with self-extracting natives too, one folder per build), parked folders a previous run
    /// could not finish, and the old <c>CCPUpdateHelper</c> cache. WPF's two hard rules stand: the live folder is
    /// named by this process's own module list, never by a clock, and nothing is pruned while another instance of
    /// the exe runs; any doubt deletes nothing. WPF hard-codes the base name <c>ConditioningControlPanel</c>; the host
    /// names the folder after the running exe, which is that name on an installed copy and <c>CCP.Avalonia</c> on the
    /// preview, so this head reads it from the exe.</item>
    /// </list>
    /// A CCP_USERDATA_DIR sandbox calls neither: the system temp is shared with the owner's own copy.
    /// </summary>
    internal static class StaleCaches
    {
        private const string ParkedFolderSuffix = ".stale-";

        internal static bool SweepUpdateDownloads(string dir)
        {
            try
            {
                if (!Directory.Exists(dir)) return false;
                Directory.Delete(dir, true);
                Log.Information("Cleaned up the previous update download at {Path}", dir);
                return true;
            }
            catch (Exception ex)
            {
                Log.Debug("Cleanup: could not remove the update download folder: {Error}", ex.Message);
                return false;
            }
        }

        /// <summary>The seams the tests replace: this process's mapped module files and "another instance runs".</summary>
        internal static Func<IEnumerable<string>> ModuleFiles = CurrentModuleFiles;
        internal static Func<bool> OtherInstancesRunning = AnotherInstanceRuns;

        internal static void CleanupOldPackages(string tempRoot, string? exeName)
        {
            try
            {
                var deleted = 0;
                long freed = 0;
                var velopack = Path.Combine(tempRoot, "Velopack");
                if (Directory.Exists(velopack))
                {
                    try
                    {
                        freed += SizeOf(velopack);
                        Directory.Delete(velopack, true);
                        deleted++;
                        Log.Debug("Cleanup: Deleted legacy Velopack temp at {Path}", velopack);
                    }
                    catch (Exception ex) { Log.Debug("Cleanup: Could not delete legacy Velopack temp: {Error}", ex.Message); }
                }
                if (!string.IsNullOrWhiteSpace(exeName))
                    CleanupDotNetTempCache(Path.Combine(tempRoot, ".net", exeName), ref deleted, ref freed);
                CleanupHelperCache(Path.Combine(tempRoot, ".net", "CCPUpdateHelper"), ref deleted, ref freed);
                if (deleted > 0)
                    Log.Information("Cleaned up {Count} stale cache item(s), freed {Size:F1} MB", deleted, freed / (1024.0 * 1024.0));
            }
            catch (Exception ex) { Log.Warning(ex, "Failed to cleanup stale caches"); }
        }

        private static void CleanupDotNetTempCache(string baseDir, ref int deleted, ref long freed)
        {
            try
            {
                if (!Directory.Exists(baseDir)) return;
                SweepParkedFolders(baseDir, ref deleted, ref freed);
                var live = ResolveLiveExtractionFolder(baseDir);
                if (live == null)
                {
                    Log.Debug("Cleanup: could not identify the live extraction folder - skipping .NET cache prune");
                    return;
                }
                if (OtherInstancesRunning())
                {
                    Log.Debug("Cleanup: another instance is running - skipping .NET cache prune");
                    return;
                }
                var stale = 0;
                foreach (var dir in Directory.GetDirectories(baseDir))
                {
                    if (string.Equals(dir, live, StringComparison.OrdinalIgnoreCase) || IsParked(dir)) continue;
                    if (TryRemoveStaleFolder(dir, out var size)) { freed += size; deleted++; stale++; }
                }
                if (stale > 0)
                    Log.Information("Cleanup: Deleted {Count} stale .NET cache folder(s) from {Path} (kept live folder {Live})",
                        stale, baseDir, Path.GetFileName(live));
            }
            catch (Exception ex) { Log.Debug("Cleanup: Error cleaning .NET temp cache: {Error}", ex.Message); }
        }

        /// <summary>WPF: the helper has exited by the time the app runs, so every folder in its cache may go.</summary>
        private static void CleanupHelperCache(string helperBase, ref int deleted, ref long freed)
        {
            try
            {
                if (!Directory.Exists(helperBase)) return;
                var count = 0;
                foreach (var dir in Directory.GetDirectories(helperBase))
                {
                    try
                    {
                        var size = SizeOf(dir);
                        Directory.Delete(dir, true);
                        freed += size; deleted++; count++;
                    }
                    catch { /* may be locked if the update helper still runs */ }
                }
                if (count > 0) Log.Information("Cleanup: Deleted {Count} stale CCPUpdateHelper cache folder(s)", count);
            }
            catch (Exception ex) { Log.Debug("Cleanup: Error cleaning the update helper cache: {Error}", ex.Message); }
        }

        /// <summary>The &lt;base&gt;\&lt;hash&gt; folder a mapped module of THIS process sits in, or null (do not delete anything).</summary>
        internal static string? ResolveLiveExtractionFolder(string baseDir)
        {
            try
            {
                var prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDir)) + Path.DirectorySeparatorChar;
                foreach (var file in ModuleFiles())
                {
                    if (string.IsNullOrEmpty(file) || file.Length <= prefix.Length
                        || !file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    var rest = file.Substring(prefix.Length);
                    var sep = rest.IndexOfAny(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar });
                    var hash = sep < 0 ? rest : rest.Substring(0, sep);
                    if (hash.Length == 0) continue;
                    return Path.Combine(Path.TrimEndingDirectorySeparator(prefix), hash);
                }
            }
            catch (Exception ex) { Log.Debug("Cleanup: could not read the module list: {Error}", ex.Message); }
            return null;
        }

        private static IEnumerable<string> CurrentModuleFiles()
        {
            var files = new List<string>();
            using var me = Process.GetCurrentProcess();
            foreach (ProcessModule module in me.Modules)
            {
                try { files.Add(module.FileName ?? string.Empty); } catch { }
            }
            return files;
        }

        /// <summary>Fails closed: if we cannot tell, another instance runs.</summary>
        private static bool AnotherInstanceRuns()
        {
            try
            {
                using var me = Process.GetCurrentProcess();
                foreach (var other in Process.GetProcessesByName(me.ProcessName))
                    using (other) { if (other.Id != me.Id) return true; }
                return false;
            }
            catch { return true; }
        }

        private static bool IsParked(string dir) => Path.GetFileName(dir).Contains(ParkedFolderSuffix, StringComparison.Ordinal);

        /// <summary>Park (rename) then delete: the rename fails outright while anything inside is still mapped.</summary>
        private static bool TryRemoveStaleFolder(string dir, out long size)
        {
            size = 0;
            try
            {
                size = SizeOf(dir);
                var parked = Path.Combine(Path.GetDirectoryName(dir)!, Path.GetFileName(dir) + ParkedFolderSuffix + Environment.ProcessId);
                Directory.Move(dir, parked);
                Directory.Delete(parked, true);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warning("Cleanup: could not remove stale .NET cache folder {Path}: {Error}", dir, ex.Message);
                size = 0;
                return false;
            }
        }

        private static void SweepParkedFolders(string baseDir, ref int deleted, ref long freed)
        {
            foreach (var dir in Directory.GetDirectories(baseDir))
            {
                if (!IsParked(dir)) continue;
                try
                {
                    var size = SizeOf(dir);
                    Directory.Delete(dir, true);
                    freed += size; deleted++;
                }
                catch (Exception ex) { Log.Debug("Cleanup: parked folder {Path} still not removable: {Error}", dir, ex.Message); }
            }
        }

        private static long SizeOf(string dir)
        {
            try { return new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length); }
            catch { return 0; }
        }
    }
}
