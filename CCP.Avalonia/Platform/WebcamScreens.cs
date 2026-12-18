using System;
using System.Collections.Generic;
using System.Linq;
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

    internal static bool Matches(Screen screen, string? saved, Func<Screen, string?>? deviceName = null)
        => string.Equals(Name(screen), saved, StringComparison.OrdinalIgnoreCase)
            || (saved?.StartsWith(@"\\.\DISPLAY", StringComparison.OrdinalIgnoreCase) == true
                && string.Equals((deviceName ?? DeviceName)(screen), saved, StringComparison.OrdinalIgnoreCase));

    internal static Screen? Resolve(IReadOnlyList<Screen> screens, string? saved, Func<Screen, string?>? deviceName = null)
    {
        var names = screens.Select(s => Matches(s, saved, deviceName) ? saved! : Name(s)).ToArray();
        var primary = -1;
        for (int i = 0; i < screens.Count; i++) if (screens[i].IsPrimary) { primary = i; break; }
        var choice = WebcamMonitorRule.Select(saved, names, primary);
        return choice.Index >= 0 ? screens[choice.Index] : null;
    }

    internal static void Place(Window window)
    {
        if (Resolve(window.Screens.All, CoreSettings.Current.WebcamCalibrationScreen) is not { } screen) return;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Position = screen.Bounds.Position;
    }
}
