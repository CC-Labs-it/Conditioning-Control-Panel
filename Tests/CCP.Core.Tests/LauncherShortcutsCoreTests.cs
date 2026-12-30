using ConditioningControlPanel.Services.Launcher;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>The shortcut rules as they run on Linux (the WPF suite covers them on Windows only):
/// one name whichever OS wrote it, and the desktop entry that stands in for the .lnk.</summary>
public class LauncherShortcutsCoreTests
{
    [Fact]
    public void Names_drop_windows_unsafe_characters_on_every_os_and_the_desktop_entry_matches_the_lnk()
    {
        Assert.Equal(("CC Labs - Back Room.lnk", "--game backroom"), LauncherShortcuts.Describe(" backroom ", "Back: Room?"));
        Assert.Equal(("Conditioning Control Panel.lnk", "--panel"), LauncherShortcuts.Describe("PANEL", "x"));
        Assert.Null(LauncherShortcuts.IconFileName("a:b"));
        Assert.Equal("dtrh.ico", LauncherShortcuts.IconFileName("dtrh"));

        // The desktop entry carries the same arguments as the .lnk, plus StartupWMClass.
        var (file, text) = LauncherShortcuts.DescribeDesktopEntry("BackRoom", "The Back\nRoom", "\"/opt/ccp\"", "/opt/r/backroom.ico");
        Assert.Equal("cclabs-backroom.desktop", file);
        Assert.Equal("[Desktop Entry]\nType=Application\nName=CC Labs - The BackRoom\n" +
                     "Exec=\"/opt/ccp\" --game BackRoom\nIcon=/opt/r/backroom.ico\nTerminal=false\n" +
                     "Categories=Game;\nStartupWMClass=io.github.CodeBambi.ConditioningControlPanel\n", text);

        // The panel entry uses the canonical app id and always carries an Icon= (ELF binaries carry no embedded icon).
        var (panelFile, panel) = LauncherShortcuts.DescribeDesktopEntry(null, null, "ccp", null);
        Assert.Equal(LauncherShortcuts.LinuxPanelDesktopFileName, panelFile);
        Assert.Contains("Name=Conditioning Control Panel\nExec=ccp --panel\nIcon=io.github.CodeBambi.ConditioningControlPanel\nTerminal=false\nCategories=Utility;\nStartupWMClass=io.github.CodeBambi.ConditioningControlPanel\n", panel);

        var (panelWithPngFile, panelWithPng) = LauncherShortcuts.DescribeDesktopEntry("panel", null, "\"/opt/ccp\"", "/opt/ccp/icon.png");
        Assert.Equal(LauncherShortcuts.LinuxPanelDesktopFileName, panelWithPngFile);
        Assert.Contains("Icon=/opt/ccp/icon.png\n", panelWithPng);
    }

    [Fact]
    public void Panel_desktop_entry_matcher_identifies_only_ccp_panel_entries()
    {
        var legacyPanel = "[Desktop Entry]\r\nType=Application\r\nName=Conditioning Control Panel\r\nExec=\"/home/u/.local/opt/conditioning-control-panel/CCP.Avalonia\" --panel\r\nTerminal=false\r\n";
        var installedPanel = "[Desktop Entry]\nType=Application\nName=Conditioning Control Panel\nExec=\"/home/u/.local/bin/conditioning-control-panel\"\nIcon=io.github.CodeBambi.ConditioningControlPanel\n";
        var gameTile = "[Desktop Entry]\nType=Application\nName=CC Labs - Down the Rabbit Hole\nExec=\"/home/u/.local/bin/conditioning-control-panel\" --game dtrh\n";
        var playerHandler = "[Desktop Entry]\nType=Application\nName=Conditioning Control Panel\nExec=\"/home/u/.local/bin/conditioning-control-panel\" --play %f\n";
        var editorHandler = "[Desktop Entry]\nType=Application\nName=Conditioning Control Panel\nExec=\"/home/u/.local/bin/conditioning-control-panel\" --edit %f\n";
        var unrelated = "[Desktop Entry]\nType=Application\nName=Firefox\nExec=firefox %u\n";

        Assert.True(LauncherShortcuts.IsCcpPanelDesktopEntryContent(legacyPanel));
        Assert.True(LauncherShortcuts.IsCcpPanelDesktopEntryContent(installedPanel));
        Assert.False(LauncherShortcuts.IsCcpPanelDesktopEntryContent(gameTile));
        Assert.False(LauncherShortcuts.IsCcpPanelDesktopEntryContent(playerHandler));
        Assert.False(LauncherShortcuts.IsCcpPanelDesktopEntryContent(editorHandler));
        Assert.False(LauncherShortcuts.IsCcpPanelDesktopEntryContent(unrelated));
        Assert.False(LauncherShortcuts.IsCcpPanelDesktopEntryContent("not a desktop file"));
    }
}
