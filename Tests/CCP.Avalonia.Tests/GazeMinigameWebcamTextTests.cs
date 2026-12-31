using Avalonia.Controls;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Lab.GazeMinigame;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit c31 items 12 and 13: the gaze minigame's webcam-fail banner and its mid-run Esc question, as WPF
/// Lab/GazeMinigame/GazeMinigameWindow.xaml.cs:723 and :1639-1643 write them.</summary>
public sealed class GazeMinigameWebcamTextTests
{
    [Fact]
    public void StartFailedBanner_NamesTheTrackerState() =>
        Assert.Equal("Couldn't start the webcam (state: CameraInUse). Check that no other app is using the camera.",
            GazeMinigameWindow.StartFailedBanner(WebcamTrackingState.CameraInUse));

    [Fact]
    public void EscQuestion_IsWpfsYesNoBox() => AvaloniaTestDispatcher.Run(() =>
    {
        LabWebcamStatusTests.Setup();
        Assert.Equal("Gaze minigame", GazeMinigameWindow.QuitTitle);
        Assert.Equal("Quit the current session? Your progress for this run will be lost.", GazeMinigameWindow.QuitText);
        var dialog = YesNoBox.Build(GazeMinigameWindow.QuitTitle, GazeMinigameWindow.QuitText);
        YesNoBoxTests.AssertYesNo(dialog);
        if (System.Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } dir)
        {
            dialog.Show();
            try
            {
                global::Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                System.IO.Directory.CreateDirectory(dir);
                using var frame = global::Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(dialog);
                frame!.Save(System.IO.Path.Combine(dir, "gaze-minigame-quit-yesno.png"));
            }
            finally { dialog.Close(); }
        }
    });
}

/// <summary>WPF MessageBoxButton.YesNo on this head: Yes left of No, Yes the default, the Cancel slot reads No.</summary>
public sealed class YesNoBoxTests
{
    internal static void AssertYesNo(MessageDialog dialog)
    {
        var yes = dialog.FindControl<Button>("BtnOk")!;
        var no = dialog.FindControl<Button>("BtnCancel")!;
        Assert.Equal("Yes", Assert.IsType<TextBlock>(yes.Content).Text);
        Assert.Equal("No", Assert.IsType<TextBlock>(no.Content).Text);
        Assert.True(no.IsVisible);
        Assert.False(dialog.FindControl<Button>("BtnNo")!.IsVisible);
        Assert.True(Grid.GetColumn(yes) < Grid.GetColumn(no));
        Assert.True(yes.IsDefault);
        Assert.False(no.IsDefault);
    }
}

/// <summary>Audit c31 item 14: the 16-point calibration's "inaccurate, try again?" is WPF's Yes/No box
/// (Windows/WebcamCalibrationWindow.xaml.cs:389-397), same title and text.</summary>
public sealed class CalibrationInaccuratePromptTests
{
    [Fact]
    public void InaccuratePrompt_IsWpfsYesNoBox() => AvaloniaTestDispatcher.Run(() =>
    {
        LabWebcamStatusTests.Setup();
        Assert.Equal("Calibration inaccurate", ConditioningControlPanel.Avalonia.Views.Windows.WebcamCalibrationWindow.InaccurateTitle);
        Assert.StartsWith("This calibration came out very inaccurate", ConditioningControlPanel.Avalonia.Views.Windows.WebcamCalibrationWindow.InaccurateText);
        Assert.EndsWith("\n\nTry the calibration again?", ConditioningControlPanel.Avalonia.Views.Windows.WebcamCalibrationWindow.InaccurateText);
        YesNoBoxTests.AssertYesNo(YesNoBox.Build(ConditioningControlPanel.Avalonia.Views.Windows.WebcamCalibrationWindow.InaccurateTitle,
            ConditioningControlPanel.Avalonia.Views.Windows.WebcamCalibrationWindow.InaccurateText));
    });
}
