using System;
using System.IO;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform
{
    /// <summary>
    /// WPF App.xaml.cs MigrateAssetsToUserFolder + MigrateAssetsFromPath (:6277-6429), started off the UI thread
    /// right after the install date is recorded (:2718-2725). Once per profile (<c>HasMigratedAssetsToUserFolder</c>),
    /// never with a custom assets folder (#227): the pictures and videos an old build kept in the install folder
    /// (<c>assets\images</c>, <c>assets\startle_videos</c> -&gt; videos, <c>assets\videos</c>) and its <c>Spirals</c>
    /// are copied into the user's folders, never over a file already there. WPF's second pass, the Velopack
    /// <c>app-*</c> folders, is kept as WPF writes it: <c>Path.GetDirectoryName</c> of a base directory that ends in a
    /// separator is that directory itself, so the scan looks for <c>app-*</c> inside the install folder.
    /// Windows only: no older build ever installed anywhere else, so Linux sets nothing and copies nothing.
    /// </summary>
    internal static class LegacyAssetMigration
    {
        internal static void Run(SettingsService? settings, string baseDir, string userAssets, string userData)
        {
            try
            {
                var current = settings?.Current;
                if (current?.HasMigratedAssetsToUserFolder == true)
                {
                    Log.Information("Asset migration skipped - already completed once.");
                    return;
                }
                var customPath = current?.CustomAssetsPath;
                if (!string.IsNullOrWhiteSpace(customPath) && Directory.Exists(customPath))
                {
                    Log.Debug("Asset migration skipped - user has a custom assets path: {Path}", customPath);
                    return;
                }

                var migrated = FromPath(baseDir, userAssets, userData);
                try
                {
                    var appRoot = Path.GetDirectoryName(baseDir);
                    if (!string.IsNullOrEmpty(appRoot))
                    {
                        foreach (var dir in Directory.GetDirectories(appRoot, "app-*"))
                        {
                            if (dir.Equals(baseDir, StringComparison.OrdinalIgnoreCase)) continue;
                            migrated += FromPath(dir, userAssets, userData);
                        }
                    }
                }
                catch (Exception ex) { Log.Debug("Could not check old version folders: {Error}", ex.Message); }

                if (migrated > 0) Log.Information("Migrated {Count} asset files to user data folder", migrated);
                if (current != null)
                {
                    current.HasMigratedAssetsToUserFolder = true;
                    settings!.Save();
                    Log.Information("Asset migration complete ({Count} files copied) - flag set, will not run again.", migrated);
                }
            }
            catch (Exception ex) { Log.Warning(ex, "Asset migration failed"); }
        }

        internal static int FromPath(string basePath, string userAssets, string userData)
        {
            var migrated = 0;
            try
            {
                var oldAssets = Path.Combine(basePath, "assets");
                var folders = new[] { ("images", "images"), ("startle_videos", "videos"), ("videos", "videos") };
                if (Directory.Exists(oldAssets))
                {
                    foreach (var (oldName, newName) in folders)
                    {
                        var oldFolder = Path.Combine(oldAssets, oldName);
                        if (!Directory.Exists(oldFolder)) continue;
                        var newFolder = Path.Combine(userAssets, newName);
                        Directory.CreateDirectory(newFolder);
                        migrated += CopyMissing(oldFolder, newFolder, basePath);
                    }
                }
                var oldSpirals = Path.Combine(basePath, "Spirals");
                if (Directory.Exists(oldSpirals))
                {
                    var newSpirals = Path.Combine(userData, "Spirals");
                    Directory.CreateDirectory(newSpirals);
                    migrated += CopyMissing(oldSpirals, newSpirals, basePath);
                }
            }
            catch (Exception ex) { Log.Debug("Could not migrate from {Path}: {Error}", basePath, ex.Message); }
            return migrated;
        }

        private static int CopyMissing(string from, string to, string source)
        {
            var copied = 0;
            foreach (var file in Directory.GetFiles(from))
            {
                var dest = Path.Combine(to, Path.GetFileName(file));
                if (File.Exists(dest)) continue;
                try
                {
                    File.Copy(file, dest);
                    copied++;
                    Log.Debug("Migrated asset: {File} from {Source}", Path.GetFileName(file), source);
                }
                catch (Exception ex) { Log.Warning("Failed to migrate {File}: {Error}", Path.GetFileName(file), ex.Message); }
            }
            return copied;
        }
    }
}
