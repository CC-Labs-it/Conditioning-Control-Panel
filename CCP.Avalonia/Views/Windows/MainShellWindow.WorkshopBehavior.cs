using System.Linq;
using System.Threading.Tasks;
using Avalonia.LogicalTree;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion.Runtime;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

public partial class MainShellWindow
{
    // The behavior cell is in a different tab from the Home browser, just as on WPF.
    internal Task<bool> SetBrowserPausedFromWorkshopAsync(bool paused, bool preserveSavedMute = true) =>
        BrowserView is { } browser ? browser.SetPausedAsync(paused, preserveSavedMute) : Task.FromResult(false);

    /// <summary>WPF SyncQuickControlsUI(pauseBrowser:) (MainWindow.Patreon.cs): the tube's Pause
    /// browser item repaints the Workshop switch without re-sending the pause.</summary>
    internal void SyncPauseBrowserUI(bool paused)
    {
        foreach (var cell in this.GetLogicalDescendants().OfType<WorkshopBehaviorCell>())
            cell.SetPauseBrowserChecked(paused);
    }

    /// <summary>WPF SyncWhispersUI (MainWindow.Patreon.cs:2230-2250): the tube's Mute whispers item
    /// repaints the Workshop's mute box from SubAudioMuted, which the caller has already saved. The
    /// whispers ENABLE needs no push: its editor re-reads the setting itself.</summary>
    internal void SyncWhispersUI()
    {
        var muted = CoreSettings.Current.SubAudioMuted;
        // WPF writes the room's one shelf cell (CompanionTab.ChkMuteWhispersCompanion), seated or not.
        var cells = this.GetLogicalDescendants().OfType<WorkshopBehaviorCell>().ToList();
        if (RoomViewIfCreated()?.WorkshopParts?.Behavior is { } shelf && !cells.Contains(shelf)) cells.Add(shelf);
        foreach (var cell in cells) cell.SetMuteWhispersChecked(muted);
    }
}
