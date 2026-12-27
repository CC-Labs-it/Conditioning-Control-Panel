// PORTED from ConditioningControlPanel/MainWindow/MainWindow.LabTab.cs (WPF 7.1.5): WireWebcamActivePill
// (:134-153) and WebcamActivePill_Click (:477-492). The header "Camera active" pill is the camera's
// privacy stop. The mic pill twin lives in MainShellWindow.SheListening.cs.
// The click stops Focus Gaze and the Blink Trainer at once, then the tracker (every consumer of
// WebcamTracker releases with it). Not Lockdown-gated, as WPF.

using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        private void InitializeWebcamActivePill()
        {
            var tracker = WebcamTracker.Instance;
            Action onState = () => Dispatcher.UIThread.Post(UpdateWebcamPill);
            // Opened fires on every Hide/Show; Closed only once.
            Opened += (_, _) => { tracker.StateChanged -= onState; tracker.StateChanged += onState; UpdateWebcamPill(); };
            Closed += (_, _) => tracker.StateChanged -= onState;
            if (Named<Border>("WebcamActivePill") is { } pill)
                pill.KeyDown += (_, e) =>   // P17: the privacy stop is keyboard-reachable
                {
                    if (e.Key is not (Key.Enter or Key.Space)) return;
                    e.Handled = true;
                    _ = StopWebcamFromPillAsync();
                };
        }

        /// <summary>WPF WireWebcamActivePill: lit while the tracker runs (Tracking / FaceLost).</summary>
        internal void UpdateWebcamPill()
        {
            if (Named<Border>("WebcamActivePill") is { } pill) pill.IsVisible = WebcamTracker.Instance.IsRunning;
        }

        /// <summary>A right click on a title-bar pill switches its feature off (ccp-bugs #2014). The camera and the
        /// microphone stop on the left button too, as WPF. Handled, so the title bar neither drags nor opens its menu.</summary>
        private static bool PillSwitchesOff(object? sender, PointerPressedEventArgs e, bool left)
        {
            if (sender is not global::Avalonia.Visual v) return false;
            var p = e.GetCurrentPoint(v).Properties;
            if (p.IsRightButtonPressed) { e.Handled = true; return true; }
            return left && p.IsLeftButtonPressed;
        }

        /// <summary>The Takeover tab's own Stop, with its rules: Lockdown refuses it and says so.</summary>
        private void TakeoverActivePill_Pressed(object? sender, PointerPressedEventArgs e)
        {
            if (!PillSwitchesOff(sender, e, left: false)) return;
            try
            {
                SetAutonomyEnabled(false);
                NamedIfCreated<Tabs.BambiTakeoverTabView>("BambiTakeoverTab")?.SyncFromSettings();
            }
            catch (Exception ex) { Log.Warning(ex, "Takeover pill: stop failed"); }
        }

        private void WebcamActivePill_Click(object? sender, PointerPressedEventArgs e)
        {
            if (!PillSwitchesOff(sender, e, left: true)) return;
            _ = StopWebcamFromPillAsync();
        }

        /// <summary>WPF :477-484: Focus Gaze and Blink Trainer, then the camera. Awaited, never inline: the
        /// teardown joins the capture thread (up to 5 s) on a wedged driver.</summary>
        internal async System.Threading.Tasks.Task StopWebcamFromPillAsync()
        {
            try { GazeFocus.Instance.Stop(); } catch (Exception ex) { Log.Debug(ex, "Webcam pill: focus gaze stop failed"); }
            try { Overlays.BlinkTrainerSession.Stop(); } catch (Exception ex) { Log.Debug(ex, "Webcam pill: blink trainer stop failed"); }
            try { await WebcamTracker.Instance.StopAsync(); }
            catch (Exception ex) { Log.Debug(ex, "Webcam pill: stop failed"); }
            WebcamTracker.HoldCameraOff(true);
            UpdateWebcamPill();
        }
    }
}
