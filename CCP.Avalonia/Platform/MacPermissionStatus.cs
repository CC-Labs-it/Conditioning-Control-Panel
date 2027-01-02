using System;
using System.Runtime.InteropServices;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Platform;

internal enum MacAccess { InputMonitoring, ScreenCapture, Microphone, Camera, Bluetooth, LocalNetwork }
internal enum MacGrant { Unknown, NotDetermined, Denied, Restricted, Granted, Companion }

internal static class MacPermissionStatus
{
    internal static MacGrant Read(MacAccess access) => Read(access, Available, Native.Status);

    // Call only from the user's Settings action. An accepted launch says nothing
    // about a grant. Read the status again when the app regains focus.
    internal static bool OpenSettings(MacAccess access) => OpenSettings(access, Available, ExternalOpener.Open);

    private static bool Available() => Allowed(OperatingSystem.IsMacOSVersionAtLeast(15) &&
        RuntimeInformation.ProcessArchitecture == Architecture.Arm64, SandboxNet.Active, Environment.GetEnvironmentVariable);

    internal static bool Allowed(bool supported, bool sandboxed, Func<string, string?> env) =>
        supported && !sandboxed && env("CCP_USERDATA_DIR") is null &&
        env("CI") is null && env("GITHUB_ACTIONS") is null;

    internal static MacGrant Read(MacAccess access, Func<bool> available, Func<MacAccess, long> status)
    {
        // Bluetooth is handled by the companion. The hosted relay needs no
        // LAN discovery and there is no passive local network status check here.
        if (access == MacAccess.Bluetooth) return MacGrant.Companion;
        if (access is not (MacAccess.InputMonitoring or MacAccess.ScreenCapture or MacAccess.Camera or MacAccess.Microphone))
            return MacGrant.Unknown;
        try
        {
            if (!available()) return MacGrant.Unknown;
            var value = status(access);
            // A negative preflight cannot distinguish denial from a first launch.
            if (access is MacAccess.InputMonitoring or MacAccess.ScreenCapture)
                return value == 1 ? MacGrant.Granted : MacGrant.Unknown;
            return value switch // AVAuthorizationStatus
            {
                0 => MacGrant.NotDetermined,
                1 => MacGrant.Restricted,
                2 => MacGrant.Denied,
                3 => MacGrant.Granted,
                _ => MacGrant.Unknown
            };
        }
        catch (Exception) { return MacGrant.Unknown; }
    }

    internal static bool OpenSettings(MacAccess access, Func<bool> available, Func<string, bool> open)
    {
        const string privacy = "x-apple.systempreferences:com.apple.preference.security?Privacy_";
        var target = access switch
        {
            MacAccess.InputMonitoring => privacy + "ListenEvent",
            MacAccess.ScreenCapture => privacy + "ScreenCapture",
            MacAccess.Microphone => privacy + "Microphone",
            MacAccess.Camera => privacy + "Camera",
            MacAccess.LocalNetwork => privacy + "LocalNetwork",
            _ => null
        };
        try { return target != null && available() && open(target); }
        catch (Exception) { return false; }
    }

    private static class Native
    {
        private const string Graphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
        private const string ObjC = "/usr/lib/libobjc.A.dylib";
        private static readonly Lazy<IntPtr> AvFoundation = new(() =>
            NativeLibrary.Load("/System/Library/Frameworks/AVFoundation.framework/AVFoundation"));

        internal static long Status(MacAccess access) => access switch
        {
            MacAccess.InputMonitoring => CGPreflightListenEventAccess(),
            MacAccess.ScreenCapture => CGPreflightScreenCaptureAccess(),
            MacAccess.Microphone => Authorization("AVMediaTypeAudio"),
            MacAccess.Camera => Authorization("AVMediaTypeVideo"),
            _ => -1
        };

        // A class query only. No device, session or permission prompt.
        private static long Authorization(string symbol)
        {
            if (!NativeLibrary.TryGetExport(AvFoundation.Value, symbol, out var address) || address == IntPtr.Zero)
                return -1;
            var media = Marshal.ReadIntPtr(address);
            var device = objc_getClass("AVCaptureDevice");
            var selector = sel_registerName("authorizationStatusForMediaType:");
            if (media == IntPtr.Zero || device == IntPtr.Zero || selector == IntPtr.Zero ||
                Responds(device, sel_registerName("respondsToSelector:"), selector) == 0) return -1;
            return AuthorizationStatus(device, selector, media);
        }

        [DllImport(Graphics)] private static extern byte CGPreflightListenEventAccess();
        [DllImport(Graphics)] private static extern byte CGPreflightScreenCaptureAccess();
        [DllImport(ObjC)] private static extern IntPtr objc_getClass(string name);
        [DllImport(ObjC)] private static extern IntPtr sel_registerName(string name);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern byte Responds(IntPtr obj, IntPtr selector, IntPtr method);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint AuthorizationStatus(IntPtr obj, IntPtr selector, IntPtr media);
    }
}
