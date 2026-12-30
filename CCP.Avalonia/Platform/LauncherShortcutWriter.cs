using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Versioning;
using System.Text;
using System.Threading.Tasks;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Launcher;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform
{
    /// <summary>
    /// WPF 7.1.5 Services/Launcher/LauncherShortcuts.cs:69 TryCreateDesktopShortcut, this head's half:
    /// a .lnk on the desktop on Windows (StartupManager.cs:134 COM writer), a freedesktop desktop entry
    /// on Linux, in the app menu (<c>$XDG_DATA_HOME/applications</c>) and on the desktop folder when the
    /// session has one. Names and arguments are Core's <see cref="LauncherShortcuts"/>.
    /// </summary>
    internal static class LauncherShortcutWriter
    {
        /// <summary>Tests: the desktop and the Linux applications folder. Null = the OS answer.</summary>
        internal static string? DesktopOverride { get; set; }
        internal static string? ApplicationsOverride { get; set; }
        /// <summary>Tests: app base directory, user home, exec line, and desktop-trust hook. Null = runtime defaults.</summary>
        internal static string? BaseDirectoryOverride { get; set; }
        internal static string? HomeOverride { get; set; }
        internal static string? ExecLineOverride { get; set; }
        internal static Action<string>? TrustDesktopFileOverride { get; set; }

        /// <summary>True when the shortcut exists afterwards, including when it was already there;
        /// false (logged, never thrown) on an unknown id or any writer failure.</summary>
        internal static bool TryCreateDesktopShortcut(string? gameId)
        {
            try
            {
                string? title = null;
                bool isPanel = string.IsNullOrWhiteSpace(gameId)
                    || string.Equals(gameId.Trim(), LauncherShortcuts.PanelId, StringComparison.OrdinalIgnoreCase);
                if (!isPanel)
                {
                    var card = LauncherCards.Find(gameId);
                    if (card == null) { Log.Warning("[Launcher] no shortcut for unknown game {Id}", gameId); return false; }
                    gameId = card.Id;
                    title = Loc.Get(card.TitleKey);
                }

                // A test host is not the app: its shortcut would be a dead icon on a real desktop. Run as
                // `dotnet testhost.dll` the process is dotnet, so the entry assembly decides.
                var host = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name ?? "";
                if (DesktopOverride == null && ApplicationsOverride == null &&
                    (host.StartsWith("testhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase)))
                    return false;
                // The icons ship beside the app (csproj launcher-icons), whatever process hosts it.
                var exe = Environment.ProcessPath ?? "";
                var dir = BaseDirectoryOverride ?? AppContext.BaseDirectory;
                if (OperatingSystem.IsWindows())
                {
                    var icon = LauncherShortcuts.ResolveIcon(gameId, dir);
                    return WriteLnk(gameId, title, exe, dir, icon);
                }
                var linuxIcon = ResolveLinuxIcon(gameId, dir);
                return WriteDesktopEntry(gameId, title, isPanel, dir, linuxIcon);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[Launcher] shortcut for {Id} failed", gameId);
                return false;
            }
        }

        /// <summary>A sandboxed run (CCP_USERDATA_DIR) keeps its shortcuts inside the sandbox. Row C76: only a value the
        /// profile resolver takes as a sandbox (rooted); a blank or relative one is the real profile.</summary>
        private static string? Sandbox(string leaf) =>
            Environment.GetEnvironmentVariable("CCP_USERDATA_DIR") is { Length: > 0 } root && CorePaths.UserDataFor(root) == root
                ? Path.Combine(root, "shortcuts", leaf) : null;

        private static string DesktopFolder() => DesktopOverride ?? Sandbox("Desktop")
            ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

        private static string ResolveHome(string? home = null) =>
            home ?? HomeOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        /// <summary>Resolves the icon for a Linux desktop entry. Unlike Windows .lnk files, ELF binaries
        /// carry no embedded icon, so the panel resolves its shipped PNG icon first and falls back to the
        /// freedesktop app ID so the entry never renders as a blank document icon.</summary>
        internal static string ResolveLinuxIcon(string? gameId, string baseDir, string? dataHome = null, string? home = null)
        {
            bool isPanel = string.IsNullOrWhiteSpace(gameId)
                || string.Equals(gameId.Trim(), LauncherShortcuts.PanelId, StringComparison.OrdinalIgnoreCase);
            if (!isPanel && LauncherShortcuts.ResolveIcon(gameId, baseDir) is { } gameIcon)
                return gameIcon;

            home = ResolveHome(home);
            dataHome ??= Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } envData
                ? envData
                : (!string.IsNullOrEmpty(home) ? Path.Combine(home, ".local", "share") : "");

            var iconFile = Program.AppId + ".png";
            var candidates = new List<string>();
            if (!string.IsNullOrEmpty(baseDir))
            {
                candidates.Add(Path.Combine(baseDir, "share", "icons", "hicolor", "256x256", "apps", iconFile));
                candidates.Add(Path.Combine(baseDir, "share", "icons", "hicolor", "128x128", "apps", iconFile));
            }
            if (!string.IsNullOrEmpty(dataHome))
            {
                candidates.Add(Path.Combine(dataHome, "icons", "hicolor", "256x256", "apps", iconFile));
                candidates.Add(Path.Combine(dataHome, "icons", "hicolor", "128x128", "apps", iconFile));
            }
            if (!string.IsNullOrEmpty(home))
                candidates.Add(Path.Combine(home, ".local", "share", "icons", "hicolor", "256x256", "apps", iconFile));
            candidates.Add(Path.Combine("/usr/local/share/icons/hicolor/256x256/apps", iconFile));
            candidates.Add(Path.Combine("/usr/share/icons/hicolor/256x256/apps", iconFile));

            foreach (var candidate in candidates)
            {
                try { if (File.Exists(candidate)) return Path.GetFullPath(candidate); }
                catch { }
            }
            return Program.AppId;
        }

        /// <summary>Prefers the installed wrapper script or bundled conditioning-control-panel.sh so the
        /// shortcut keeps OpenSSL 3 hints, NVIDIA WebKit shm, and glibc arena caps.</summary>
        internal static string ResolveLinuxExecLine(string baseDir, string? home = null)
        {
            try
            {
                if (!string.IsNullOrEmpty(baseDir))
                {
                    var normalizedBase = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar);
                    var bundledWrapper = Path.Combine(normalizedBase, "conditioning-control-panel.sh");
                    if (File.Exists(bundledWrapper))
                    {
                        home = ResolveHome(home);
                        if (!string.IsNullOrEmpty(home))
                        {
                            var userOpt = Path.GetFullPath(Path.Combine(home, ".local", "opt", "conditioning-control-panel")).TrimEnd(Path.DirectorySeparatorChar);
                            var userLauncher = Path.Combine(home, ".local", "bin", "conditioning-control-panel");
                            if (string.Equals(normalizedBase, userOpt, StringComparison.Ordinal) && File.Exists(userLauncher))
                                return XdgAutostart.Quote(userLauncher);
                        }
                        if (string.Equals(normalizedBase, "/opt/conditioning-control-panel", StringComparison.Ordinal))
                        {
                            if (File.Exists("/usr/local/bin/conditioning-control-panel"))
                                return XdgAutostart.Quote("/usr/local/bin/conditioning-control-panel");
                            if (File.Exists("/usr/bin/conditioning-control-panel"))
                                return XdgAutostart.Quote("/usr/bin/conditioning-control-panel");
                        }
                        return XdgAutostart.Quote(bundledWrapper);
                    }
                }
            }
            catch (Exception ex) { Log.Debug(ex, "[Launcher] wrapper exec resolution failed; falling back to ProcessPath"); }
            return XdgAutostart.ExecLine();
        }

        private static bool WriteDesktopEntry(string? gameId, string? title, bool isPanel, string baseDir, string icon)
        {
            var execLine = ExecLineOverride ?? ResolveLinuxExecLine(baseDir);
            var (fileName, content) = LauncherShortcuts.DescribeDesktopEntry(gameId, title, execLine, icon);
            var apps = ApplicationsOverride ?? Sandbox("applications") ?? Path.Combine(
                Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } data ? data
                    : Path.Combine(ResolveHome(), ".local", "share"), "applications");
            var desktop = DesktopFolder();

            bool any = false;
            try
            {
                Directory.CreateDirectory(apps);
                var appPath = Path.Combine(apps, fileName);
                if (isPanel)
                {
                    RemoveDuplicatePanelEntries(apps, fileName);
                    // Preserve an already-installed canonical menu entry that has an Icon= line so clicking
                    // "Add a desktop shortcut" on the panel card does not overwrite or duplicate the menu entry.
                    if (HasHealthyCanonicalPanelEntry(appPath))
                    {
                        any = true;
                    }
                    else
                    {
                        WriteDesktopFile(appPath, content, trustForDesktop: false);
                        any = true;
                    }
                }
                else
                {
                    WriteDesktopFile(appPath, content, trustForDesktop: false);
                    any = true;
                }
            }
            catch (Exception ex) { Log.Warning(ex, "[Launcher] desktop entry in {Folder} failed", apps); }

            // A session with no desktop folder (a tiling window manager) still gets the menu entry above.
            if (!string.IsNullOrEmpty(desktop) && Directory.Exists(desktop))
            {
                try
                {
                    var desktopPath = Path.Combine(desktop, fileName);
                    WriteDesktopFile(desktopPath, content, trustForDesktop: true);
                    if (isPanel) RemoveDuplicatePanelEntries(desktop, fileName);
                    any = true;
                }
                catch (Exception ex) { Log.Warning(ex, "[Launcher] desktop entry in {Folder} failed", desktop); }
            }
            return any;
        }

        internal static bool HasHealthyCanonicalPanelEntry(string path, string? home = null)
        {
            if (!File.Exists(path)) return false;
            try
            {
                var text = File.ReadAllText(path);
                if (!LauncherShortcuts.IsCcpPanelDesktopEntryContent(text)) return false;

                bool inDesktopEntry = false;
                string? icon = null, exec = null;
                foreach (var rawLine in text.Split('\n'))
                {
                    var line = rawLine.Trim();
                    if (line.Length == 0 || line.StartsWith('#')) continue;
                    if (line.StartsWith('[') && line.EndsWith(']'))
                    {
                        inDesktopEntry = string.Equals(line, "[Desktop Entry]", StringComparison.Ordinal);
                        continue;
                    }
                    if (!inDesktopEntry) continue;
                    var eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    var key = line.Substring(0, eq).Trim();
                    var value = line.Substring(eq + 1).Trim();
                    if (string.Equals(key, "Icon", StringComparison.Ordinal)) icon = value;
                    else if (string.Equals(key, "Exec", StringComparison.Ordinal)) exec = value;
                }

                if (string.IsNullOrWhiteSpace(icon) || string.IsNullOrWhiteSpace(exec)) return false;
                if (!TryExtractExecExecutable(exec, out var executable)) return false;
                return IsInstalledLauncherExecutable(executable, ResolveHome(home));
            }
            catch { return false; }
        }

        private static bool TryExtractExecExecutable(string execValue, out string executable)
        {
            executable = "";
            var s = execValue.TrimStart();
            if (s.Length == 0) return false;

            var sb = new StringBuilder();
            if (s[0] == '"')
            {
                int i = 1;
                bool closed = false;
                while (i < s.Length)
                {
                    var c = s[i++];
                    if (c == '"')
                    {
                        closed = i == s.Length || char.IsWhiteSpace(s[i]);
                        break;
                    }
                    if (c == '\\')
                    {
                        if (i >= s.Length) return false;
                        sb.Append(s[i++]);
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                if (!closed) return false;
            }
            else
            {
                int i = 0;
                while (i < s.Length && !char.IsWhiteSpace(s[i]))
                {
                    var c = s[i++];
                    if (c == '\\')
                    {
                        if (i >= s.Length) return false;
                        sb.Append(s[i++]);
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
            }

            executable = sb.ToString().Replace("%%", "%", StringComparison.Ordinal);
            return executable.Length > 0;
        }

        private static bool IsInstalledLauncherExecutable(string executable, string? home)
        {
            if (!Path.IsPathFullyQualified(executable)) return false;
            string normalized;
            try { normalized = Path.GetFullPath(executable); }
            catch { return false; }

            if (string.Equals(normalized, "/usr/local/bin/conditioning-control-panel", StringComparison.Ordinal) ||
                string.Equals(normalized, "/usr/bin/conditioning-control-panel", StringComparison.Ordinal))
                return true;

            if (!string.IsNullOrWhiteSpace(home))
            {
                try
                {
                    var userLauncher = Path.GetFullPath(Path.Combine(home, ".local", "bin", "conditioning-control-panel"));
                    if (string.Equals(normalized, userLauncher, StringComparison.Ordinal))
                        return true;
                }
                catch { }
            }
            return false;
        }

        private static void WriteDesktopFile(string path, string content, bool trustForDesktop)
        {
            // Rewritten, not skipped, as WPF: an old entry picks up a new icon or exe path.
            File.WriteAllText(path, content);
            // A desktop entry on the desktop must be executable or the shell will not launch it.
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.UserExecute);
            if (trustForDesktop)
            {
                if (TrustDesktopFileOverride is { } trustOverride) trustOverride(path);
                else _ = Task.Run(() => ExternalOpener.TrustDesktopFile(path));
            }
            Log.Information("[Launcher] desktop entry written: {Path}", path);
        }

        /// <summary>Removes stale duplicate CCP panel .desktop entries (such as legacy cclabs-panel.desktop)
        /// in <paramref name="folder"/> while leaving unrelated files and game shortcuts untouched.</summary>
        private static void RemoveDuplicatePanelEntries(string folder, string canonicalFileName)
        {
            try
            {
                foreach (var path in Directory.EnumerateFiles(folder, "*.desktop", SearchOption.TopDirectoryOnly))
                {
                    var name = Path.GetFileName(path);
                    if (string.Equals(name, canonicalFileName, StringComparison.Ordinal)) continue;
                    try
                    {
                        var text = File.ReadAllText(path);
                        if (!LauncherShortcuts.IsCcpPanelDesktopEntryContent(text)) continue;
                        File.Delete(path);
                        Log.Information("[Launcher] removed duplicate desktop entry: {Path}", path);
                    }
                    catch (Exception ex) { Log.Debug(ex, "[Launcher] could not inspect or remove {Path}", path); }
                }
            }
            catch (Exception ex) { Log.Debug(ex, "[Launcher] duplicate desktop entry scan failed in {Folder}", folder); }
        }

        [SupportedOSPlatform("windows")]
        private static bool WriteLnk(string? gameId, string? title, string exe, string dir, string? icon)
        {
            var (fileName, arguments) = LauncherShortcuts.Describe(gameId, title);
            if (PreviewProfile.IsActive && fileName == LauncherShortcuts.PanelFileName)
                fileName = "Conditioning Control Panel Preview.lnk";
            var desktop = DesktopFolder();
            if (string.IsNullOrEmpty(desktop)) { Log.Warning("[Launcher] no desktop folder"); return false; }
            var path = Path.Combine(desktop, fileName);
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
            {
                Log.Warning("[Launcher] executable path not found for the shortcut");
                return File.Exists(path);
            }

            // WPF StartupManager.CreateShortcut, line for line (Platform/ShellLinkFile).
            ShellLinkFile.Save(path, exe, dir, Path.GetFileNameWithoutExtension(fileName), arguments, icon);
            Log.Information("[Launcher] shortcut written: {Path} {Args}", path, arguments);
            return true;
        }
    }
}
