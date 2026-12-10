using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Webcam;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit c31 items 9 and 10: what the Blink Trainer page says when the camera will not start.
/// WPF MainWindow.BlinkTrainer.cs:350-353 (the tracker toggle raises no dialog of its own; the loading
/// splash says why) and :1416-1421 (Quick Recal's start failure names the tracker STATE).</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class BlinkTrainerTrackerFailureTests
{
    [Fact]
    public Task TrackerToggle_FailedStart_RaisesNoDialog() => WithFailingCamera(async (tab, host, tracker) =>
    {
        tab.BtnBlinkTrainerStartStopTracker_Click(null, new RoutedEventArgs());
        await Settle(tracker);
        Assert.False(tracker.IsRunning);
        Assert.DoesNotContain(host.OwnedWindows, w => w is MessageDialog);
    });

    [Fact]
    public Task QuickRecal_FailedStart_NamesTheTrackerState() => WithFailingCamera(async (tab, host, tracker) =>
    {
        tracker.SetCalibrationLive(new WebcamCalibrationData { Mode = "New" });
        try
        {
            tab.BtnBlinkTrainerQuickRecal_Click(null, new RoutedEventArgs());
            await Settle(tracker);
            for (int i = 0; i < 200 && !host.OwnedWindows.OfType<MessageDialog>().Any(); i++)
            { Dispatcher.UIThread.RunJobs(); await Task.Delay(25); }   // the dialog follows the start's continuation
            var dialog = Assert.Single(host.OwnedWindows.OfType<MessageDialog>());
            try
            {
                Assert.Equal(Loc.GetF("blink_trainer_quick_recal_start_failed_body", tracker.State),
                    dialog.FindControl<TextBlock>("TxtMessage")!.Text);
            }
            finally { dialog.Close(); Dispatcher.UIThread.RunJobs(); }
        }
        finally { tracker.SetCalibrationLive(null); }
    });

    private static async Task Settle(WebcamTracker tracker)
    {
        for (int i = 0; i < 200; i++)
        {
            Dispatcher.UIThread.RunJobs();
            if (i > 2 && !tracker.IsStarting) break;
            await Task.Delay(25);
        }
        for (int i = 0; i < 5; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
    }

    private static Task WithFailingCamera(Func<BlinkTrainerTabView, Window, WebcamTracker, Task> body) =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            LabWebcamStatusTests.Setup();
            var s = CoreSettings.Current;
            var old = (s.WebcamConsentGiven, s.WebcamConsentVersion, s.CameraHeldOff);
            var oldFactory = WebcamTracker.SourceFactory;
            var tracker = WebcamTracker.Instance;
            tracker.Stop();
            Window? host = null;
            try
            {
                s.WebcamConsentGiven = true;
                s.WebcamConsentVersion = WebcamConsent.ConsentVersion;
                WebcamTracker.SourceFactory = () => new ClosedSource();
                var tab = new BlinkTrainerTabView();
                host = new Window { Width = 1200, Height = 900, Content = tab };
                host.Show();
                await body(tab, host, tracker);
            }
            finally
            {
                foreach (var w in host?.OwnedWindows.ToArray() ?? Array.Empty<Window>()) w.Close();
                host?.Close();
                tracker.Stop();
                WebcamTracker.SourceFactory = oldFactory;
                (s.WebcamConsentGiven, s.WebcamConsentVersion, s.CameraHeldOff) = old;
            }
        });
    /// <summary>A camera that will not open (held by another app): Start returns false with the state set.</summary>
    private sealed class ClosedSource : IFrameSource
    {
        public bool Open() => false;
        public bool Read(OpenCvSharp.Mat bgr) => false;
        public void Dispose() { }
    }
}
