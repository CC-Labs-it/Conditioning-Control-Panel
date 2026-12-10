namespace ConditioningControlPanel.Avalonia.Views.Overlays;

/// <summary>What the session recap waits out before it opens (WPF MainWindow/MainWindow.Presets.cs:1767-1776,
/// ShowSessionSummaryWhenClear), read off this video host on the UI thread.</summary>
internal sealed partial class MandatoryVideoOverlay
{
    /// <summary>WPF VideoService.IsCleaningUp (VideoService.cs:733): a teardown is running.</summary>
    internal bool RecapCleaning => _closing;

    /// <summary>WPF VideoService.IsBrowserSessionActive (VideoService.Browser.cs:72): the clip plays in the
    /// browser engine, or a floating instance is up (those are browser audio too).</summary>
    internal bool RecapBrowserSessionActive => _browser != null || _floaters.Count > 0;

    /// <summary>WPF VideoService.HasOpenWindows (VideoService.cs:725): a video window of this run is open.</summary>
    internal bool RecapHasOpenWindows => _surfaces.Count > 0;
}
