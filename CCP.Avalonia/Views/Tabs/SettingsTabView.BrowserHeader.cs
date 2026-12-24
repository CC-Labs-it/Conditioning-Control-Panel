using Avalonia.Controls;

namespace ConditioningControlPanel.Avalonia.Views.Tabs;

/// <summary>
/// What the browser strip shows (owner, 2026-12-24: hide its buttons until the browser is shown). Folded, only the
/// label, its "?" and the "Show browser" pill stay, plus whatever is needed to stop or find something still going:
/// mute while the page is heard, the webcam while it tracks, and Focus while the browser is in its own window.
/// Controls with a rule of their own (the BambiCloud site, the status and the Deeper badge) are hidden through
/// their container, so that rule is untouched.
/// </summary>
public partial class SettingsTabView
{
    private bool _browserFolded, _browserAudible, _browserMuteHeld;

    /// <summary>MainShellWindow.DashboardFold.cs says which state the card is in.</summary>
    internal void FoldBrowserHeader(bool folded)
    {
        if (_browserFolded != folded) _browserMuteHeld = false;
        _browserFolded = folded;
        SyncBrowserHeader();
    }

    /// <summary>The page's own report, twice a second.</summary>
    private void NoteBrowserAudible(bool audible)
    {
        if (_browserAudible == audible) return;
        _browserAudible = audible;
        SyncBrowserHeader();
    }

    private void SyncBrowserHeader()
    {
        bool open = !_browserFolded;
        BrowserSites.IsVisible = BrowserPageTools.IsVisible = BrowserStatusSlot.IsVisible = open;
        BtnPopOutBrowser.IsVisible = open || Shell?.IsBrowserPoppedOut == true;
        BtnWebcamTracking.IsVisible = open || Platform.WebcamTracker.Instance.IsRunning;
        BtnMuteBrowser.IsVisible = open || _browserMuteHeld || (_browserAudible && !CoreSettings.Current.BrowserVideoMuted);
        // The pill sits in the middle of what is left, so the empty status column gives its half back.
        BrowserHeader.ColumnDefinitions[7].Width = open ? GridLength.Star : GridLength.Auto;
    }
}
