using System;
using ConditioningControlPanel.Avalonia.Platform;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    /// <summary>WPF InstallWebcamLoadingSplash (MainWindow.LabTab.cs:600): the movable splash follows the
    /// tracker's startup progress, so every entry point that starts the camera gets it. Subscribed while
    /// the shell is open (the tracker is process-wide).</summary>
    public partial class MainShellWindow
    {
        private WebcamLoadingSplash? _webcamLoadingSplash;
        internal WebcamLoadingSplash? WebcamLoadingSplashForTests => _webcamLoadingSplash;

        private void InitializeWebcamLoadingSplash()
        {
            var tracker = WebcamTracker.Instance;
            Opened += (_, _) =>
            {
                // Opened fires on every Hide/Show; Closed only once.
                tracker.OnStartupProgress -= OnWebcamStartupProgress; tracker.StateChanged -= OnWebcamStartupState;
                tracker.OnStartupProgress += OnWebcamStartupProgress; tracker.StateChanged += OnWebcamStartupState;
            };
            Closed += (_, _) => { tracker.OnStartupProgress -= OnWebcamStartupProgress; tracker.StateChanged -= OnWebcamStartupState; };
        }

        private void OnWebcamStartupProgress(double progress, string status)
        {
            try
            {
                if (progress >= 1.0)
                {
                    // Engine is up: the bar full for a beat, then fade.
                    _webcamLoadingSplash?.SetProgress(1.0, status);
                    _webcamLoadingSplash?.CloseSplash();
                    return;
                }
                if (_webcamLoadingSplash == null)
                {
                    // No splash when the shell is not on screen (minimized to tray, background start).
                    if (!IsVisible) return;
                    var splash = new WebcamLoadingSplash();
                    splash.Closed += (_, _) => { if (ReferenceEquals(_webcamLoadingSplash, splash)) _webcamLoadingSplash = null; };
                    _webcamLoadingSplash = splash;
                    splash.Show(this);
                }
                _webcamLoadingSplash.SetProgress(progress, status);
            }
            catch (Exception ex) { Log.Warning(ex, "MainShellWindow: webcam loading splash update failed"); }
        }

        /// <summary>WPF MainWindow.LabTab.cs:637-656: a start that failed before 1.0 says why in one of three fixed lines
        /// (#300/#311), the same on Linux, where the tracker's failure kinds land on the same states; one a Stop overtook
        /// just closes. The tracker's own text goes to the log only (decision 2026-12-09).</summary>
        private void OnWebcamStartupState()
        {
            var tracker = WebcamTracker.Instance;
            if (_webcamLoadingSplash == null || tracker.IsRunning) return;
            var state = tracker.StartWasStopped ? ConditioningControlPanel.Services.WebcamTrackingState.Stopped : tracker.State;
            if (!WebcamSplashEnds(state, out var line)) return;
            if (line == null) _webcamLoadingSplash.CloseSplash();
            else _webcamLoadingSplash.ShowErrorAndClose(line);
        }

        /// <summary>WPF's switch, verbatim: true when <paramref name="state"/> ends the splash, with the line to show
        /// (null = close quietly); false for the states that leave it up.</summary>
        internal static bool WebcamSplashEnds(ConditioningControlPanel.Services.WebcamTrackingState state, out string? line)
        {
            line = state switch
            {
                ConditioningControlPanel.Services.WebcamTrackingState.CameraInUse =>
                    "Camera unavailable — it may be in use by another app, or blocked by antivirus / Windows camera privacy.",
                ConditioningControlPanel.Services.WebcamTrackingState.CameraDenied =>
                    "Camera access denied — enable it in Windows Settings ▸ Privacy ▸ Camera, then try again.",
                ConditioningControlPanel.Services.WebcamTrackingState.Error =>
                    "Eye-tracking engine failed to start. See the webcam debug log for details.",
                _ => null,
            };
            return line != null || state == ConditioningControlPanel.Services.WebcamTrackingState.Stopped;
        }
    }
}
