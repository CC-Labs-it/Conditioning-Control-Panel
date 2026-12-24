using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Avalonia;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Webcam;
using OpenCvSharp;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// The gaze dot that remembers its person (Core <see cref="RememberedGaze"/>), beside the calibrated way. While it is
/// <see cref="RememberedGaze.Trusted"/> it is what everybody gets through OnGazeMove; until then, and whenever it proves
/// worse than the calibrated way, the calibrated way carries on exactly as before. Gaze side, blinks and what the
/// calibration samples stay with the calibrated way.
/// </summary>
internal sealed partial class WebcamTracker
{
    /// <summary>The calibrated way is often a hand's width off and gets pulled in from 3.5 radii; this one only needs
    /// to be held still on what it is on, so that it stays where the eyes are.</summary>
    private const double RememberedReach = 1.5;

    internal RememberedGaze Remembered { get; } = new();

    /// <summary>The dot everybody gets comes from the remembered eyes now, not from the calibrated way (see EmitGaze).</summary>
    internal bool Remembers => Remembered.Trusted && _run is not { RememberedFailed: true };
    internal void FailRememberedForTest() => _run!.RememberedFailed = true;

    /// <summary>The clock frames are stamped with, in seconds; places of known looks are given in it.</summary>
    internal static double Seconds => Clock();
    internal static Func<double> Clock = () => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;   // tests step their own

    /// <summary>The camera a start opens, by name: its number changes when another one is plugged in. Tests swap it.</summary>
    internal static Func<string> CameraName = () =>
    {
        int index = OpenCvFrameSource.WantedIndex();
        return V4l2Cameras.Enumerate().FirstOrDefault(c => c.Index == index).Name ?? $"camera {index}";
    };
    private volatile string? _cameraName;

    static WebcamTracker()
    {
        if (!OperatingSystem.IsWindows()) return;   // elsewhere the file is readable by its owner only
        var entropy = "ConditioningControlPanel_WebcamGaze_v1"u8.ToArray();
#pragma warning disable CA1416 // guarded above
        GazeMemoryFile.Lock = bytes => ProtectedData.Protect(bytes, entropy, DataProtectionScope.CurrentUser);
        GazeMemoryFile.Unlock = bytes => ProtectedData.Unprotect(bytes, entropy, DataProtectionScope.CurrentUser);
#pragma warning restore CA1416
    }

    /// <summary>A start: each camera sees the eyes from its own place, so each has its own memory.</summary>
    private void RememberThisCamera()
    {
        try { _cameraName = CameraName(); }
        catch (Exception ex) { _cameraName = "camera"; Log.Debug(ex, "[Webcam] camera name unknown"); }
        RememberOn(Calibration?.MonitorBounds);
    }

    /// <summary>From now on known places are on this monitor, and what is remembered for it and the camera is used.</summary>
    internal void RememberOn(MonitorBoundsRecord? monitor)
    {
        if (_cameraName is not { } camera || monitor is not { Width: > 0, Height: > 0 }) return;
        double scale = monitor.DpiScale is > .25 and < 8 ? monitor.DpiScale : 1;
        var pixels = new PixelRect(monitor.X, monitor.Y, (int)Math.Round(monitor.Width * scale), (int)Math.Round(monitor.Height * scale));
        var (w, h) = MonitorCentimetres.Of(pixels, scale);
        Remembered.UseScreen(new GazeScreen($"{camera}|{pixels.X},{pixels.Y}|{pixels.Width}x{pixels.Height}|{w:F0}x{h:F0}", w, h, monitor.Width, monitor.Height));
    }

    /// <summary>The eyes rested on a known place between two moments (<see cref="Seconds"/>).</summary>
    /// <param name="place">Where it was at a given moment, in DIPs of the calibrated monitor.</param>
    /// <param name="asked">The person was asked to look there.</param>
    /// <returns>False when the webcam gave too few frames of it.</returns>
    internal bool RememberLook(double from, double to, Func<double, (double X, double Y)> place, bool asked)
    {
        if (Remembered.Take(from, to, place) is not { } look) return false;
        Remembered.LookedAt(look, asked);
        return true;
    }

    /// <summary>App start, and right before a new consent: what could not be deleted when the consent was taken back (a
    /// virus scanner had it open) goes now.</summary>
    internal static void DeleteLeftovers()
    {
        if (CoreSettings.Current.WebcamConsentGiven) return;
        WebcamCalibrationData.DeleteIfExists();
        GazeMemoryFile.DeleteAll();
        Instance.Calibration = null;
    }

    /// <summary>The consent window was closed without a yes. Consent given to an older text does not cover the eyes, so
    /// what is remembered of them goes; the camera stays shut as before.</summary>
    internal static void ConsentRefused()
    {
        if (!WebcamConsent.IsCurrent(CoreSettings.Current)) Instance.Remembered.Forget();
    }

    /// <summary>One frame for the remembering dot. A failure hands the rest of this camera session to the calibrated way.</summary>
    private (double X, double Y)? SeeRemembered(Run run, Mat bgr, float[][] lm, double open, double at, (double X, double Y)? calibrated)
    {
        if (run.RememberedFailed) return null;
        try
        {
            var pixels = MemoryMarshal.AsBytes(bgr.AsSpan<Vec3b>());   // camera frames lie in one piece
            if (pixels.Length < bgr.Width * bgr.Height * 3) return null;
            return Remembered.See(pixels, bgr.Width, bgr.Height, bgr.Width * 3, lm, run.Depth, open, at, calibrated);
        }
        catch (Exception ex)
        {
            run.RememberedFailed = true;
            Log.Warning(ex, "[Webcam] the remembering gaze dot failed; the calibrated one takes over");
            return null;
        }
    }

    /// <summary>The remembering dot is calmed already, so it goes out without the follower's delay.</summary>
    internal void EmitRememberedGaze(double x, double y, DateTime now)
    {
        _lastPreLockGaze = new GazeSnapshot(x, y);
        var p = _gazeLock.Apply(x, y, RememberedReach);
        PublishGaze(p.X, p.Y, now);
    }
}
