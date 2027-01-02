using System;
using System.IO;
using System.Runtime.Versioning;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform
{
    /// <summary>
    /// Run on startup, per OS: the Windows Startup-folder shortcut (<see cref="WindowsStartupShortcut"/>,
    /// WPF StartupManager) on Windows, the Login Items service on Mac and the freedesktop autostart entry on Linux.
    /// Windows never reads ~/.config/autostart, so routing both OSes through XdgAutostart did nothing there.
    /// </summary>
    internal static class SessionAutostart
    {
        // A directory override explicitly selects the isolated desktop-file fixture.
        internal static bool UsesLoginItems => OperatingSystem.IsMacOS() && XdgAutostart.DirectoryOverride is null;

        internal static bool IsRegistered() =>
            UsesLoginItems ? MacLoginItem.Status == MacLoginItem.State.Enabled :
            OperatingSystem.IsWindows() ? WindowsStartupShortcut.IsRegistered() : XdgAutostart.IsRegistered();

        /// <summary>WPF StartupManager.SetStartupState: true when the OS now matches <paramref name="enabled"/>.</summary>
        // Only a click in General can ask macOS to change Login Items.
        internal static bool SetFromPreferences(bool enabled) =>
            UsesLoginItems ? MacLoginItem.Set(enabled) : SetStartupState(enabled);

        internal static bool SetStartupState(bool enabled) =>
            UsesLoginItems ? IsRegistered() == enabled :
            OperatingSystem.IsWindows() ? WindowsStartupShortcut.SetStartupState(enabled) : XdgAutostart.SetStartupState(enabled);

        internal static void RepairMissingTarget()
        {
            if (UsesLoginItems) return;
            try
            {
                string? target = null;
                if (OperatingSystem.IsWindows()) target = ShellLinkFile.Read(EntryPath).Target;
                else
                {
                    foreach (var line in File.ReadLines(EntryPath))
                    {
                        if (!line.StartsWith("Exec=\"", StringComparison.Ordinal) ||
                            !line.EndsWith("\" --startup", StringComparison.Ordinal) || line.Length < 18) continue;
                        var raw = line[6..^11];
                        if (raw.Contains('\\') || raw.Contains('"')) return;
                        target = raw.Replace("%%", "%");
                        if (line != $"Exec={XdgAutostart.Quote(target)} --startup") return;
                        break;
                    }
                }
                if (string.IsNullOrEmpty(target) || !Path.IsPathFullyQualified(target) ||
                    string.Equals(target, Environment.ProcessPath, OperatingSystem.IsWindows()
                        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return;
                try { File.GetAttributes(target); }
                catch (FileNotFoundException) { SetStartupState(true); return; }
                catch (DirectoryNotFoundException) { SetStartupState(true); return; }
                Log.Warning("Startup points at another installed copy. Leaving the registration unchanged");
            }
            catch (Exception ex) { Log.Warning("Startup target could not be checked: {Error}", ex.GetType().Name); }
        }

        /// <summary>The file that stands for the registration on this OS.</summary>
        internal static string EntryPath =>
            UsesLoginItems ? string.Empty :
            OperatingSystem.IsWindows() ? WindowsStartupShortcut.ShortcutPath : XdgAutostart.EntryPath;
    }

    /// <summary>
    /// WPF StartupManager (ConditioningControlPanel/Services/StartupManager.cs) for this head: a
    /// shortcut in the user's Startup folder (AV-friendly, no Run key), launching the exe with
    /// "--startup". Same file name as WPF, so an entry WPF wrote is the one this head finds, adopts
    /// and removes. The installed exe keeps WPF's name and folder, so a WPF shortcut still targets it.
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal static class WindowsStartupShortcut
    {
        internal static string ShortcutName => PreviewProfile.IsActive
            ? "ConditioningControlPanelPreview.lnk" : "ConditioningControlPanel.lnk";

        /// <summary>Test seam: the Startup folder. Null = a CCP_USERDATA_DIR sandbox's own folder,
        /// else the user's real Startup folder.</summary>
        internal static string? DirectoryOverride { get; set; }

        /// <summary>A sandboxed run (kc, tests, desk runs) never touches the real Startup folder,
        /// as LauncherShortcutWriter keeps its shortcuts in the sandbox. Row C80: only a value the profile resolver takes
        /// as a sandbox (rooted), as in C76; a blank or relative one is the real profile, so the real Startup folder.</summary>
        internal static string StartupFolder =>
            DirectoryOverride
            ?? (Environment.GetEnvironmentVariable("CCP_USERDATA_DIR") is { Length: > 0 } root && CorePaths.UserDataFor(root) == root
                ? Path.Combine(root, "shortcuts", "Startup")
                : Environment.GetFolderPath(Environment.SpecialFolder.Startup));

        internal static string ShortcutPath => Path.Combine(StartupFolder, ShortcutName);

        internal static bool IsRegistered()
        {
            try { return File.Exists(ShortcutPath); }
            catch (Exception ex)
            {
                Log.Warning("Could not check startup registration: {Error}", ex.Message);
                return false;
            }
        }

        internal static bool SetStartupState(bool enabled)
        {
            var path = ShortcutPath;
            try
            {
                if (!enabled)
                {
                    if (File.Exists(path)) File.Delete(path);
                    Log.Information("Unregistered from Windows startup");
                    return true;
                }

                var exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
                {
                    Log.Warning("Could not find executable path for startup registration");
                    return false;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                ShellLinkFile.Save(path, exe, Path.GetDirectoryName(exe) ?? "", "Conditioning Control Panel", "--startup");
                Log.Information("Registered for Windows startup: {Path}", path);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to update Windows startup");
                return false;
            }
        }
    }
}
