namespace ConditioningControlPanel.Avalonia.Views.Windows;

// WPF Services/Browser/RemoteBrowserStopRule.cs.
internal static class RemoteBrowserStopRule
{
    // A native web view paints above the remote card unless its host is hidden.
    internal static bool HideBrowser(bool overlayVisible, bool remoteVideoActive)
        => overlayVisible && !remoteVideoActive;

    // A fullscreen enter under the remote card is refused when it is a late event from a page
    // that was stopped. A takeover the app just started (e.g. Autonomy picked a web video) is
    // not that: its script is armed, and a stop or panic clears the arm.
    internal static bool RefuseFullscreen(bool overlayVisible, bool remoteVideoActive, bool takeoverArmed)
        => HideBrowser(overlayVisible, remoteVideoActive) && !takeoverArmed;
}
