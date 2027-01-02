using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Platform;

// https://developer.apple.com/documentation/servicemanagement/smappservice/mainapp
// The operating system manages the bundle registration, including the user's approval.
internal static class MacLoginItem
{
    internal enum State : long { Unavailable = -1, Off, Enabled, RequiresApproval, NotFound }

    // Indeterminate means registered but waiting for the user's decision in System Settings.
    internal static bool? Checked(State state) =>
        state == State.RequiresApproval ? null : state == State.Enabled;

    internal static bool Requested(State state, bool? afterClick) =>
        state != State.RequiresApproval && afterClick == true;

    internal static bool WarnForHiddenStartup(State status, bool? displayed) =>
        displayed != false || status is State.Enabled or State.RequiresApproval;

    // The shared toggle normally paints an indeterminate value as off.
    // Scope the middle position and colour to this login item alone.
    internal static void ShowPendingPosition(CheckBox option)
    {
        option.Styles.Add(new Style(s => s.OfType<CheckBox>().Class(":indeterminate")
            .Template().OfType<Border>().Name("thumb"))
        {
            Setters =
            {
                new Setter(Border.MarginProperty, new Thickness(14, 0, 0, 0)),
                new Setter(Border.BackgroundProperty, Brushes.Gold)
            }
        });
    }

    internal static bool Installed(string? process, string home)
    {
        if (string.IsNullOrEmpty(process) || !process.StartsWith("/", StringComparison.Ordinal) ||
            process.Contains("//", StringComparison.Ordinal) || process.Contains('\\') ||
            Array.Exists(process.Split('/'), p => p is "." or "..")) return false;
        const string suffix = ".app/Contents/MacOS/CCP.Avalonia";
        if (!process.EndsWith(suffix, StringComparison.Ordinal)) return false;
        string stem = process[..^suffix.Length];
        int separator = stem.LastIndexOf('/');
        if (separator <= 0 || separator == stem.Length - 1) return false;
        var applications = stem[..separator];
        return applications == "/Applications" ||
            (home.StartsWith("/", StringComparison.Ordinal) && applications == home.TrimEnd('/') + "/Applications");
    }

    private static bool Available => OperatingSystem.IsMacOSVersionAtLeast(15) &&
        RuntimeInformation.ProcessArchitecture == Architecture.Arm64 &&
        !SandboxNet.Active && Environment.GetEnvironmentVariable("CCP_USERDATA_DIR") == null &&
        Environment.GetEnvironmentVariable("CI") == null &&
        Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == null &&
        Installed(Environment.ProcessPath, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    internal static State Status
    {
        get
        {
            try { return Available ? Read(MainService()) : State.Unavailable; }
            catch (Exception ex) { Serilog.Log.Debug("Login item status unavailable ({Type})", ex.GetType().Name); return State.Unavailable; }
        }
    }

    internal static bool Set(bool enabled)
    {
        try
        {
            if (!Available) return false;
            var service = MainService();
            return Change(enabled, () => Read(service), on =>
                Submit(service, Selector(on ? "registerAndReturnError:" : "unregisterAndReturnError:"), out _) != 0);
        }
        catch (Exception ex) { Serilog.Log.Debug("Login item change unavailable ({Type})", ex.GetType().Name); return false; }
    }

    internal static bool Change(bool enabled, Func<State> read, Func<bool, bool> submit)
    {
        var before = read();
        if (before is not (State.Off or State.Enabled or State.RequiresApproval)) return false;
        var goal = enabled ? State.Enabled : State.Off;
        if (before == goal) return true;
        if (enabled && before == State.RequiresApproval) return false;
        return submit(enabled) && read() == goal;
    }

    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private const string ServiceManagement = "/System/Library/Frameworks/ServiceManagement.framework/ServiceManagement";
    private static readonly Lazy<nint> Framework = new(() => NativeLibrary.Load(ServiceManagement));

    private static nint MainService()
    {
        _ = Framework.Value;
        var type = Class("SMAppService");
        return type == 0 ? 0 : Send(type, Selector("mainAppService"));
    }

    private static State Read(nint service) =>
        service == 0 ? State.Unavailable : (State)(long)Send(service, Selector("status"));

    [DllImport(ObjC, EntryPoint = "objc_getClass")]
    private static extern nint Class(string name);
    [DllImport(ObjC, EntryPoint = "sel_registerName")]
    private static extern nint Selector(string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern byte Submit(nint receiver, nint selector, out nint error);
}
