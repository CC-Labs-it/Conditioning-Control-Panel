using System;
using System.IO;
using System.Linq;
using System.Text;

namespace ConditioningControlPanel.Services.Launcher;

/// <summary>
/// Desktop shortcuts for the launcher's tiles. A game shortcut carries <c>--game &lt;id&gt;</c>
/// so the boot decision lands in the game; the panel shortcut carries <c>--panel</c>. This is the
/// pure half, shared by both heads; each head writes the file (WPF <c>LauncherShortcutWriter</c>
/// through <c>StartupManager</c>'s COM writer, the Avalonia head a .lnk on Windows and a
/// desktop entry on Linux).
/// </summary>
public static class LauncherShortcuts
{
    /// <summary>The id the panel answers to (WPF <c>LauncherCatalogue.PanelId</c>).</summary>
    public const string PanelId = "panel";

    /// <summary>Canonical Linux desktop application ID shared with packaging/linux and WM_CLASS.</summary>
    public const string LinuxAppId = "io.github.CodeBambi.ConditioningControlPanel";
    public const string LinuxPanelDesktopFileName = LinuxAppId + ".desktop";
    public const string LegacyLinuxPanelDesktopFileName = "cclabs-panel.desktop";

    public const string PanelFileName = "Conditioning Control Panel.lnk";
    private const string GamePrefix = "CC Labs - ";

    /// <summary>Windows' <c>Path.GetInvalidFileNameChars</c>, fixed: on Linux that list is two
    /// characters long, and a shortcut's name must not depend on the machine that wrote it.</summary>
    private static bool IsUnsafe(char c) => c < 32 || "<>:\"/\\|?*".IndexOf(c) >= 0;

    private static bool IsPanel(string? gameId) =>
        string.IsNullOrWhiteSpace(gameId) ||
        string.Equals(gameId.Trim(), PanelId, StringComparison.OrdinalIgnoreCase);

    /// <summary>The pure half: file name and arguments for a tile. Null or "panel" means the panel.
    /// A title that is blank or unsafe on disk falls back to the id; characters a file name
    /// cannot carry are dropped rather than replaced, so the name stays readable.</summary>
    public static (string FileName, string Arguments) Describe(string? gameId, string? title)
    {
        if (IsPanel(gameId)) return (PanelFileName, "--panel");
        var id = gameId!.Trim();
        return (GamePrefix + SafeTitle(id, title) + ".lnk", "--game " + id);
    }

    private static string SafeTitle(string id, string? title)
    {
        var safe = new string((title ?? "").Where(c => !IsUnsafe(c)).ToArray()).Trim();
        return safe.Length == 0 ? id : safe;
    }

    /// <summary>Folder under the install directory that holds one <c>&lt;game id&gt;.ico</c> per tile.
    /// A shortcut cannot read an embedded resource, so the icons ship as plain files.</summary>
    public static readonly string IconFolder = Path.Combine("Resources", "launcher-icons");

    /// <summary>The pure half of the icon choice: the file name a game's shortcut wears, or null for the
    /// panel (it keeps the exe's own icon) and for an id that cannot name a file.</summary>
    public static string? IconFileName(string? gameId)
    {
        if (IsPanel(gameId)) return null;
        var id = gameId!.Trim();
        return id.Any(IsUnsafe) ? null : id + ".ico";
    }

    /// <summary>The icon beside the executable, or null when it did not ship.</summary>
    public static string? ResolveIcon(string? gameId, string exeDirectory)
    {
        var name = IconFileName(gameId);
        if (name == null) return null;
        var path = Path.Combine(exeDirectory, IconFolder, name);
        return File.Exists(path) ? path : null;
    }

    /// <summary>The Linux twin of <see cref="Describe"/>: a freedesktop desktop entry. The panel uses
    /// the canonical app ID (<see cref="LinuxPanelDesktopFileName"/>) so it never duplicates the
    /// installer's menu or desktop entry, and always carries an <c>Icon=</c> (falling back to
    /// <see cref="LinuxAppId"/> because ELF binaries carry no embedded icon). Game tiles keep
    /// <c>cclabs-&lt;id&gt;.desktop</c>.</summary>
    public static (string FileName, string Content) DescribeDesktopEntry(string? gameId, string? title,
        string execLine, string? iconPath)
    {
        bool isPanel = IsPanel(gameId);
        var (lnk, arguments) = Describe(gameId, title);
        var (id, name) = (isPanel ? PanelId : gameId!.Trim(), Path.GetFileNameWithoutExtension(lnk));
        var fileId = new string(id.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').ToArray());
        if (fileId.Length == 0) fileId = PanelId;

        var effectiveIcon = !string.IsNullOrEmpty(iconPath) ? iconPath : (isPanel ? LinuxAppId : null);
        var sb = new StringBuilder("[Desktop Entry]\nType=Application\n");
        sb.Append("Name=").Append(OneLine(name)).Append('\n');
        sb.Append("Exec=").Append(execLine).Append(' ').Append(arguments).Append('\n');
        if (!string.IsNullOrEmpty(effectiveIcon)) sb.Append("Icon=").Append(OneLine(effectiveIcon)).Append('\n');
        sb.Append("Terminal=false\n");
        sb.Append("Categories=").Append(isPanel ? "Utility;" : "Game;").Append('\n');
        sb.Append("StartupWMClass=").Append(LinuxAppId).Append('\n');
        var fileName = isPanel ? LinuxPanelDesktopFileName : "cclabs-" + fileId.ToLowerInvariant() + ".desktop";
        return (fileName, sb.ToString());
    }

    /// <summary>True when <paramref name="content"/> is a Conditioning Control Panel desktop entry
    /// for the main app or panel (never a game tile, Open With handler, or unrelated desktop file).</summary>
    public static bool IsCcpPanelDesktopEntryContent(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return false;
        bool inDesktopEntry = false, sawHeader = false, nameMatches = false, execMatches = false;
        foreach (var rawLine in content.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                inDesktopEntry = string.Equals(line, "[Desktop Entry]", StringComparison.Ordinal);
                if (inDesktopEntry) sawHeader = true;
                continue;
            }
            if (!inDesktopEntry) continue;
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line.Substring(0, eq).Trim();
            var value = line.Substring(eq + 1).Trim();
            if (string.Equals(key, "Name", StringComparison.Ordinal))
            {
                nameMatches = string.Equals(value, "Conditioning Control Panel", StringComparison.OrdinalIgnoreCase);
            }
            else if (string.Equals(key, "Exec", StringComparison.Ordinal))
            {
                bool refsCcp = value.Contains("conditioning-control-panel", StringComparison.OrdinalIgnoreCase)
                    || value.Contains("CCP.Avalonia", StringComparison.OrdinalIgnoreCase);
                bool isSpecialHandler = ContainsFlag(value, "--game")
                    || ContainsFlag(value, "--play")
                    || ContainsFlag(value, "--edit");
                execMatches = refsCcp && !isSpecialHandler;
            }
        }
        return sawHeader && nameMatches && execMatches;
    }

    private static bool ContainsFlag(string exec, string flag)
    {
        int idx = 0;
        while ((idx = exec.IndexOf(flag, idx, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            bool startOk = idx == 0 || char.IsWhiteSpace(exec[idx - 1]);
            int after = idx + flag.Length;
            bool endOk = after == exec.Length || char.IsWhiteSpace(exec[after]) || exec[after] == '=';
            if (startOk && endOk) return true;
            idx = after;
        }
        return false;
    }

    private static string OneLine(string s) => s.Replace("\r", " ").Replace("\n", " ");
}
