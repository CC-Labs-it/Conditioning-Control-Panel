using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using ConditioningControlPanel;
using ConditioningControlPanel.Services.Webcam;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class DevicesDiagnosticsTests : IDisposable
{
    // The webcam bar keeps its buttons as the camera's availability paints them (WPF never disables Start while it
    // starts), so these runs say a camera stack is present, as a desk with the model files would.
    private readonly Func<bool>? _available = CoreWebcam.IsAvailableProvider;
    public DevicesDiagnosticsTests() => CoreWebcam.IsAvailableProvider = () => true;
    public void Dispose() => CoreWebcam.IsAvailableProvider = _available;

    [Fact]
    public async Task MouthCountsResetAndSubscriptionsEndWithTheSection()
    {
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var section = new DevicesSettingsSection();
            var window = new Window { Content = section };
            window.Show();
            var tracker = WebcamTracker.Instance;
            var log = section.FindControl<TextBlock>("TxtWebcamDebugLog")!;
            tracker.RaiseMouthForTest();
            tracker.RaiseMouthForTest();
            Assert.Contains("Mouth-open #2", log.Text);
            tracker.RaiseBlinkForTest();
            var oldFactory = WebcamTracker.SourceFactory;
            var settings = CoreSettings.Current;
            var oldConsent = (settings.WebcamConsentGiven, settings.WebcamConsentVersion);
            try
            {
                settings.WebcamConsentGiven = true;
                settings.WebcamConsentVersion = WebcamConsent.ConsentVersion;
                WebcamTracker.SourceFactory = () => throw new System.InvalidOperationException("test camera unavailable");
                var button = section.FindControl<Button>("BtnWebcamDebugStart")!;
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Assert.IsAssignableFrom<Task>(section.WebcamDebugStartTask).WaitAsync(TimeSpan.FromSeconds(60));
                Assert.False(tracker.IsStarting);
                Assert.True(button.IsEnabled);
                // WPF MainWindow.LabTab.cs:550-567 then :539: a start that throws logs the throw, counts as false, and the
                // false start names the tracker's State (never the tracker's LastError line).
                Assert.Contains("Start() threw: test camera unavailable", log.Text);
                Assert.Contains($"Start() returned false. State={tracker.State}. See logs/app.log.", log.Text);
                Assert.True(log.Text!.IndexOf("Start() threw", StringComparison.Ordinal) < log.Text.IndexOf("Start() returned false", StringComparison.Ordinal));
            }
            finally
            {
                try
                {
                    // Never restore the real camera factory while a timed-out start can still reach it.
                    if (section.WebcamDebugStartTask is { IsCompleted: false } pending)
                    {
                        tracker.Stop();
                        await pending;
                    }
                }
                finally
                {
                    WebcamTracker.SourceFactory = oldFactory;
                    (settings.WebcamConsentGiven, settings.WebcamConsentVersion) = oldConsent;
                }
            }
            Assert.Equal("Face: — | Blinks: 0 | Gaze: —", section.FindControl<TextBlock>("TxtWebcamDebugCounters")!.Text);
            tracker.RaiseMouthForTest();
            Assert.EndsWith("Mouth-open #1", log.Text!.TrimEnd());
            var before = log.Text;
            window.Close();
            tracker.RaiseMouthForTest();
            Assert.Equal(before, log.Text);

        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartButtonWaitsForCompletionAndRecoversOnFailure(bool throws)
    {
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            var tracker = WebcamTracker.Instance;
            tracker.Stop();
            var settings = CoreSettings.Current;
            var oldConsent = (settings.WebcamConsentGiven, settings.WebcamConsentVersion);
            try
            {
                settings.WebcamConsentGiven = true;
                settings.WebcamConsentVersion = WebcamConsent.ConsentVersion;
                var section = new DevicesSettingsSection();
                var window = new Window { Content = section };
                var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                section.StartWebcamDebug = () => completion.Task;
                try
                {
                    window.Show();
                    var button = section.FindControl<Button>("BtnWebcamDebugStart")!;
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var task = Assert.IsAssignableFrom<Task>(section.WebcamDebugStartTask);
                    Assert.False(task.IsCompleted);
                    // WPF MainWindow.LabTab.cs:552-553: the status line reads Starting at once and the button stays clickable.
                    Assert.True(button.IsEnabled);
                    Assert.Equal(ConditioningControlPanel.Localization.Loc.Get(
                            ConditioningControlPanel.Services.WebcamStatus.TextKey(ConditioningControlPanel.Services.WebcamTrackingState.Starting)),
                        section.FindControl<TextBlock>("TxtWebcamDebugStatus")!.Text);
                    if (throws) completion.SetException(new InvalidOperationException("test start failed"));
                    else completion.SetResult(false);
                    await task.WaitAsync(TimeSpan.FromSeconds(10));
                    Assert.True(button.IsEnabled);
                    // WPF :539: the failure names the tracker state, never the error text.
                    if (!throws)
                        Assert.Contains($"Start() returned false. State={WebcamTracker.Instance.State}. See logs/app.log.",
                            section.FindControl<TextBlock>("TxtWebcamDebugLog")!.Text);
                }
                finally
                {
                    completion.TrySetResult(false);
                    if (section.WebcamDebugStartTask is { } task) await task;
                    window.Close();
                }
            }
            finally
            {
                (settings.WebcamConsentGiven, settings.WebcamConsentVersion) = oldConsent;
            }
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ManualStartClearsHoldOnlyOnSuccess(bool started)
    {
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            var settings = CoreSettings.Current;
            var old = (settings.WebcamConsentGiven, settings.WebcamConsentVersion, settings.CameraHeldOff);
            var section = new DevicesSettingsSection();
            var window = new Window { Content = section };
            try
            {
                WebcamTracker.Instance.Stop();
                (settings.WebcamConsentGiven, settings.WebcamConsentVersion, settings.CameraHeldOff) = (true, WebcamConsent.ConsentVersion, true);
                section.StartWebcamDebug = () => Task.FromResult(started);
                window.Show();
                section.FindControl<Button>("BtnWebcamDebugStart")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Assert.IsAssignableFrom<Task>(section.WebcamDebugStartTask);
                Assert.Equal(!started, settings.CameraHeldOff);
            }
            finally
            {
                window.Close();
                (settings.WebcamConsentGiven, settings.WebcamConsentVersion, settings.CameraHeldOff) = old;
                CoreSettings.Save();
            }
        });
    }

    /// <summary>WPF _onDebugStateChanged (MainWindow.LabTab.cs:669-678): one "State → X" line for every state event
    /// the tracker raises (not only when a refresh sees a new value), and the Start label back on a stop or failure.</summary>
    [Fact]
    public void EveryTrackingStateEventLogsALine_AndAStopPutsTheStartLabelBack() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var section = new DevicesSettingsSection();
        var window = new Window { Content = section };
        window.Show();
        try
        {
            var tracker = WebcamTracker.Instance;
            var log = section.FindControl<TextBlock>("TxtWebcamDebugLog")!;
            var before = CountOf(log.Text, $"State → {tracker.State}");
            tracker.RaiseStateForTest();
            tracker.RaiseStateForTest();
            Assert.Equal(before + 2, CountOf(log.Text, $"State → {tracker.State}"));

            var button = section.FindControl<Button>("BtnWebcamDebugStart")!;
            foreach (var state in new[] { ConditioningControlPanel.Services.WebcamTrackingState.Error,
                         ConditioningControlPanel.Services.WebcamTrackingState.CameraInUse,
                         ConditioningControlPanel.Services.WebcamTrackingState.CameraDenied,
                         ConditioningControlPanel.Services.WebcamTrackingState.Stopped })
            {
                button.Content = "Stop tracking";
                section.DebugState(state);
                Assert.Equal("Start tracking", button.Content);
                Assert.EndsWith($"State → {state}", log.Text!.TrimEnd());
            }
            button.Content = "Stop tracking";
            section.DebugState(ConditioningControlPanel.Services.WebcamTrackingState.Tracking);
            Assert.Equal("Stop tracking", button.Content);
        }
        finally { window.Close(); }

        static int CountOf(string? text, string line)
        {
            int n = 0;
            for (int i = (text ?? "").IndexOf(line, StringComparison.Ordinal); i >= 0; i = text!.IndexOf(line, i + 1, StringComparison.Ordinal)) n++;
            return n;
        }
    });

    [Fact]
    public Task MouthDiagnosticsRestoresConsent() =>
        AssertConsentRestored(MouthCountsResetAndSubscriptionsEndWithTheSection, false, "prior-denied");

    [Theory]
    [InlineData(false, "prior-denied", false)]
    [InlineData(true, "prior-granted", true)]
    public Task StartDiagnosticsRestoresConsent(bool given, string version, bool throws) =>
        AssertConsentRestored(() => StartButtonWaitsForCompletionAndRecoversOnFailure(throws), given, version);

    private static Task AssertConsentRestored(Func<Task> exercise, bool given, string version) =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            var settings = CoreSettings.Current;
            var previous = (settings.WebcamConsentGiven, settings.WebcamConsentVersion);
            try
            {
                settings.WebcamConsentGiven = given;
                settings.WebcamConsentVersion = version;
                await exercise();
                Assert.Multiple(
                    () => Assert.Equal(given, settings.WebcamConsentGiven),
                    () => Assert.Equal(version, settings.WebcamConsentVersion));
            }
            finally
            {
                (settings.WebcamConsentGiven, settings.WebcamConsentVersion) = previous;
            }
        });
}
