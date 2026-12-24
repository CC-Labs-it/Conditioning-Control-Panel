using System;
using System.IO;
using ConditioningControlPanel;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Webcam;
using Newtonsoft.Json;
using Xunit;

namespace CCP.Core.Tests;

// Preview bug 12 (ccp-bugs #1868): a tester had to calibrate again in the Windows preview. This pins that the first-start
// copy brings everything the webcam features read from a WPF 7.4.7 profile, and that the Avalonia head reads it as WPF wrote
// it. Blink detection itself reads nothing from the profile (Core BlinkDetector keeps a rolling EAR baseline in memory), so
// what has to carry is the consent record, the calibrated flag, the 6-blink switch and the gaze calibration file.
public class PreviewProfileWebcamCarryTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "ccp-preview-webcam-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    // What WPF 7.4.7 WebcamCalibrationData.Save writes (Newtonsoft, Formatting.Indented, property order of the class) to
    // App.UserDataPath\webcam-calibration.json, i.e. %LOCALAPPDATA%\ConditioningControlPanel, never the roaming folder.
    const string WpfCalibrationJson = """
{
  "Mode": "SixteenPoint",
  "Timestamp": "2026-11-30T21:14:05.1234567+01:00",
  "MonitorBounds": {
    "Width": 2560,
    "Height": 1440,
    "DpiScale": 1.25,
    "DeviceName": "\\\\.\\DISPLAY1",
    "X": 0,
    "Y": 0
  },
  "PrimaryDeviceId": "0",
  "LeftRefVec": [
    -0.21,
    0.01
  ],
  "RightRefVec": [
    0.19,
    0.02
  ],
  "TopRefVec": null,
  "BottomRefVec": null,
  "Homography": null,
  "Polynomial": {
    "X": [ 1280.0, 4100.5, -12.25, 3.0, 55.5, -7.75, 0.5 ],
    "Y": [ 720.0, 9.5, 3900.25, -2.0, 4.5, 60.0, -0.25 ]
  },
  "BaselineHeadPose": null,
  "HeadPoseComp": null,
  "RuntimeOffset": {
    "Dx": 12.0,
    "Dy": -8.5,
    "CapturedAt": "2026-12-01T10:00:00Z"
  },
  "IrisRange": {
    "MinX": -0.31,
    "MaxX": 0.29,
    "MinY": -0.12,
    "MaxY": 0.14
  },
  "AxisCorrection": null,
  "LightSource": null,
  "GazeTrim": {
    "X0": -40.0,
    "X1": 0.05,
    "Y0": 22.0,
    "Y1": -0.03,
    "CenterX": 1280.0,
    "CenterY": 720.0,
    "CapturedAt": "2026-12-01T10:05:00Z"
  }
}
""";

    // The webcam keys of a WPF 7.4.7 settings.json (AppSettings property names; the rest of the file is irrelevant here).
    const string WpfSettingsJson = """
{
  "WebcamConsentGiven": true,
  "WebcamConsentVersion": "1.0",
  "WebcamConsentDate": "2026-11-30T21:10:00",
  "WebcamCalibrated": true,
  "WebcamCalibrationMode": "SixteenPoint",
  "BlinkRecalibrateShortcutEnabled": true,
  "WebcamDeviceIndex": 1,
  "WebcamDeviceName": "Logi C920",
  "WebcamCalibrationScreen": "\\\\.\\DISPLAY1",
  "CameraHeldOff": false,
  "FocusGazeEnabled": true
}
""";

    string Write(string relative, string text)
    {
        var path = Path.Combine(_root, relative.Replace('\\', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void A_wpf_calibration_and_the_webcam_settings_reach_the_preview_and_read_as_wpf_wrote_them()
    {
        var local = Path.Combine(_root, "wpf-local");
        var roaming = Path.Combine(_root, "wpf-roaming");
        var preview = Path.Combine(_root, "preview");
        var wpfCal = Write(Path.Combine("wpf-local", WebcamCalibrationData.FileName), WpfCalibrationJson);
        Write(@"wpf-local\settings.json", WpfSettingsJson);
        Write(@"wpf-local\gaze-minigame-settings.json", "{}");
        Write(@"wpf-local\webcam-gaze-0123456789ab.bin", "eyes");
        Write(@"wpf-roaming\achievements.json", "{}");

        Assert.True(PreviewProfile.Seed(local, roaming, preview));

        // Same file name at the same place relative to the profile root (Core WebcamCalibrationData.FilePath =
        // CorePaths.UserData + FileName, WPF = App.UserDataPath + FileName), byte for byte.
        var seededCal = Path.Combine(preview, WebcamCalibrationData.FileName);
        Assert.True(File.Exists(seededCal));
        Assert.Equal(File.ReadAllBytes(wpfCal), File.ReadAllBytes(seededCal));
        Assert.True(File.Exists(Path.Combine(preview, "gaze-minigame-settings.json")));
        // What the webcam remembers about the eyes is never copied: taking the consent back deletes the only one there is.
        Assert.Empty(Directory.GetFiles(preview, "webcam-gaze-*", SearchOption.AllDirectories));

        // Read exactly as Core WebcamCalibrationData.Load reads it: every field WPF wrote survives.
        var cal = JsonConvert.DeserializeObject<WebcamCalibrationData>(File.ReadAllText(seededCal));
        Assert.NotNull(cal);
        Assert.Equal("SixteenPoint", cal!.Mode);
        Assert.Equal(@"\\.\DISPLAY1", cal.MonitorBounds!.DeviceName);
        Assert.Equal(1.25, cal.MonitorBounds.DpiScale);
        Assert.Equal(7, cal.Polynomial!.X.Length);
        Assert.Equal(4100.5, cal.Polynomial.X[1]);
        Assert.Equal(-8.5, cal.RuntimeOffset!.Dy);
        Assert.Equal(0.29, cal.IrisRange!.MaxX);
        Assert.Equal(-40.0, cal.GazeTrim!.X0);
        Assert.Equal(0.19, cal.RightRefVec[0]);

        // The settings the webcam features gate on read back through the Core settings service the Avalonia head uses.
        var s = new SettingsService(Path.Combine(preview, "settings.json")).Current;
        // The old answer arrives as it was given. It was given before CCP kept anything of the eyes, so it is asked again.
        Assert.True(s.WebcamConsentGiven);
        Assert.Equal("1.0", s.WebcamConsentVersion);
        Assert.False(WebcamConsent.IsCurrent(s));
        Assert.True(s.WebcamCalibrated);
        Assert.Equal("SixteenPoint", s.WebcamCalibrationMode);
        Assert.True(s.BlinkRecalibrateShortcutEnabled);
        Assert.False(s.CameraHeldOff);
        Assert.Equal(@"\\.\DISPLAY1", s.WebcamCalibrationScreen);
    }

    [Fact]
    public void A_calibration_made_in_wpf_after_the_preview_first_start_does_not_reach_the_preview()
    {
        // The copy runs once: a later WPF calibration stays in WPF's folder (the reading BUGS.md gives for #1868).
        var local = Path.Combine(_root, "wpf-local");
        var roaming = Path.Combine(_root, "wpf-roaming");
        var preview = Path.Combine(_root, "preview");
        Write(@"wpf-local\settings.json", WpfSettingsJson);
        Assert.True(PreviewProfile.Seed(local, roaming, preview));
        Write(Path.Combine("wpf-local", WebcamCalibrationData.FileName), WpfCalibrationJson);

        Assert.False(PreviewProfile.Seed(local, roaming, preview));
        Assert.False(File.Exists(Path.Combine(preview, WebcamCalibrationData.FileName)));
    }
}
