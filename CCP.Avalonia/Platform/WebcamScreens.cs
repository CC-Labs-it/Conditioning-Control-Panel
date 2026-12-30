using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Platform;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>WPF App.GetWebcamCalibrationScreen/ApplyCalibrationScreenPlacement: the saved choice,
/// then primary, then the first display. DisplayName is Avalonia's device identity.</summary>
internal static class WebcamScreens
{
    internal static Func<IReadOnlyList<Screen>> Enumerate = () =>
        (global::Avalonia.Application.Current?.ApplicationLifetime as global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow?.Screens.All
        ?? Array.Empty<Screen>();

    // WPF WebcamCalibrationWindow.xaml.cs:427 saves a monitor identity. Some Avalonia backends
    // return an empty display name, so use the existing position fallback for that case too.
    internal static string Name(Screen screen) => string.IsNullOrEmpty(screen.DisplayName)
        ? $"{screen.Bounds.X},{screen.Bounds.Y}" : screen.DisplayName;

    // WinForms OCR uses MONITORINFOEX.szDevice; Avalonia's DisplayName may be a friendly name.
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool GetMonitorInfoW(IntPtr monitor, IntPtr info);
    internal static string? DeviceName(Screen screen)
    {
        if (!OperatingSystem.IsWindows() || screen.TryGetPlatformHandle() is not { } handle) return screen.DisplayName;
        var info = Marshal.AllocHGlobal(104); // MONITORINFOEXW: 40-byte header, 32 UTF-16 chars.
        try { Marshal.WriteInt32(info, 104); return GetMonitorInfoW(handle.Handle, info) ? Marshal.PtrToStringUni(info + 40) : screen.DisplayName; }
        finally { Marshal.FreeHGlobal(info); }
    }

    /// <summary>Allocation-free equivalent of string.Equals(Name(screen), candidate, OrdinalIgnoreCase)
    /// for per-sample gaze hot paths.</summary>
    internal static bool MatchesName(Screen screen, string? candidate)
    {
        if (string.IsNullOrEmpty(candidate)) return false;
        var displayName = screen.DisplayName;
        if (!string.IsNullOrEmpty(displayName))
            return string.Equals(displayName, candidate, StringComparison.OrdinalIgnoreCase);
        var span = candidate.AsSpan();
        int comma = span.IndexOf(',');
        return comma > 0 && comma + 1 < span.Length
            && int.TryParse(span.Slice(0, comma), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int x)
            && int.TryParse(span.Slice(comma + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int y)
            && x == screen.Bounds.X && y == screen.Bounds.Y;
    }

    internal static bool Matches(Screen screen, string? saved, Func<Screen, string?>? deviceName = null)
        => MatchesName(screen, saved)
            || (saved?.StartsWith(@"\\.\DISPLAY", StringComparison.OrdinalIgnoreCase) == true
                && string.Equals((deviceName ?? DeviceName)(screen), saved, StringComparison.OrdinalIgnoreCase));

    internal static Screen? Resolve(IReadOnlyList<Screen> screens, string? saved, Func<Screen, string?>? deviceName = null)
    {
        int count = screens.Count;
        if (count == 0) return null;
        bool named = !string.IsNullOrEmpty(saved) && !string.Equals(saved, "Primary", StringComparison.OrdinalIgnoreCase);
        Screen? primary = null;
        for (int i = 0; i < count; i++)
        {
            var s = screens[i];
            if (named && Matches(s, saved, deviceName)) return s;
            if (primary == null && s.IsPrimary) primary = s;
        }
        return primary ?? screens[0];
    }

    internal static void Place(Window window)
    {
        if (Resolve(window.Screens.All, CoreSettings.Current.WebcamCalibrationScreen) is not { } screen) return;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Position = screen.Bounds.Position;
    }
}
