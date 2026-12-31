using System;
using System.Collections.Generic;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Input;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Lane y39 (Y22-R a): the Settings capture of the panic and pause keys takes the next key through the global
/// listener in any app, as WPF's WH_KEYBOARD_LL hook (MainWindow.xaml.cs:928-964). Losing the window no longer
/// cancels while a global listener is up; the page closing always does. The panic key is written and saved with
/// the next settings save (WPF :932-934 never saves), the pause key is saved at once (:952-955). Lockdown refuses
/// the capture, which keeps waiting; the captured press is never a panic, and once the page closes the panic key's
/// press panics again; a preset loaded mid-Lockdown leaves the captured key alone.
/// </summary>
public sealed class PanicKeyGlobalCaptureTests
{
    private static readonly DateTime T0 = new(2026, 12, 10, 1, 0, 0, DateTimeKind.Utc);

    private sealed class Rig : IDisposable
    {
        private readonly Func<SettingsService?>? _oldProvider = CoreSettings.ServiceProvider;
        private readonly Func<bool> _oldLive = KeyCapture.GlobalListenerLive;
        private readonly LockdownService? _oldLockdown = LockdownService.Current;
        private readonly IReadOnlyList<PanicSurfaces.Surface> _oldSurfaces = PanicSurfaces.All;
        private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("ccp-global-capture-");
        private readonly Action<int, string?> _hook;
        internal readonly SettingsService Service;
        internal readonly List<string> Stops = new();
        internal MainShellWindow? Shell;
        private DateTime _clock = T0;

        internal Rig(bool globalListener)
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            Service = new SettingsService(Path.Combine(_dir.FullName, "settings.json"));
            CoreSettings.ServiceProvider = () => Service;
            KeyCapture.ResetForTest();
            KeyCapture.GlobalListenerLive = () => globalListener;
            PanicSurfaces.All = new[] { new PanicSurfaces.Surface("probe", _ => Stops.Add("stop")) };
            var s = CoreSettings.Current;
            (s.PanicKeyEnabled, s.PanicKey, s.PauseKey, s.LockdownForceStrictLock, s.LockdownDisablePanicKey) = (true, "F8", "", false, false);
            _hook = (vk, name) => Win32Input.OnHookKeyDown(vk, name, () => false);
            Win32PanicKey.KeyDown += _hook;
            // The hook's own panic route, exactly as Win32Input.Start binds it, against the shell under test.
            Win32PanicKey.Bind(() => CoreSettings.Current.PanicKey,
                () => Win32Input.OnPanicPress(() => Shell?.HandlePanicKeyPress(_clock)));
        }

        /// <summary>One key pressed and released in another app: what the hook sees, then the UI thread drains.</summary>
        internal void HookPress(string key)
        {
            var vk = VirtualKeys.Of(key);
            _clock = _clock.AddSeconds(10);   // never two counted panic presses inside the exit ladder's 2 s
            Win32PanicKey.OnDown(vk, _clock);
            Win32PanicKey.OnUp(vk);
            Win32Input.ResetEscapeForTest();
            Dispatcher.UIThread.RunJobs();
        }

        internal LockdownService StartLockdown()
        {
            var ld = LockdownService.Current = new LockdownService();
            ld.Activate(TimeSpan.FromMinutes(30));
            return ld;
        }

        public void Dispose()
        {
            Win32PanicKey.KeyDown -= _hook;
            Win32PanicKey.Bind(() => null, () => { });
            if (LockdownService.Current is { IsActive: true } ld) ld.Deactivate();
            LockdownService.Current = _oldLockdown;
            Shell?.Close();
            Dispatcher.UIThread.RunJobs();
            KeyCapture.ResetForTest();
            KeyCapture.GlobalListenerLive = _oldLive;
            PanicSurfaces.All = _oldSurfaces;
            MainShellWindow.CapturingPanicKey = false;
            DevicesSettingsSection.CapturingPauseKey = false;
            Win32Input.ResetPauseKeyForTest();
            Service.SealForReset();
            CoreSettings.ServiceProvider = _oldProvider;
            try { _dir.Delete(true); } catch (IOException) { }
        }
    }

    private static void Deactivate(Window window) =>
        typeof(WindowBase).GetMethod("HandleDeactivated", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(window, null);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [Fact]
    public void TheHookTakesTheNextKeyInAnyAppAndSavesBothBindings() => AvaloniaTestDispatcher.Run(() =>
    {
        using var rig = new Rig(globalListener: true);
        var section = new DevicesSettingsSection();
        var window = new Window { Content = section };
        window.Show();
        try
        {
            var s = CoreSettings.Current;
            var panic = section.FindControl<Button>("BtnPanicKey")!;
            Click(panic);
            Deactivate(window);                                   // the player clicks into another app
            Assert.True(MainShellWindow.CapturingPanicKey);       // WPF's hook still waits for the next key
            Assert.True(KeyCapture.IsArmed(KeyCapture.Kind.Panic));

            rig.HookPress("F9");
            Assert.Equal("F9", s.PanicKey);
            Assert.True(rig.Service.HasPendingSave);              // Save panic immediately, as we do for pause.
            Assert.Equal("F9", Assert.IsType<global::ConditioningControlPanel.Avalonia.Controls.IconLabel>(panic.Content).Label.Text);
            // CapturingPanicKey holds for one 300 ms beat so this press is never also a panic; that is pinned on the
            // shell below (TheCapturedPressIsNeverAPanic...), not by reading the wall-clock beat here.

            // The window's own copy of that press is the capture's, never a second rebind.
            var copy = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F9 };
            window.RaiseEvent(copy);
            Assert.True(copy.Handled);
            Assert.Equal("F9", s.PanicKey);

            var pause = section.FindControl<Button>("BtnPauseKey")!;
            Click(pause);
            Deactivate(window);
            Assert.True(DevicesSettingsSection.CapturingPauseKey);
            rig.HookPress("P");
            Assert.Equal("P", s.PauseKey);
            Assert.True(rig.Service.HasPendingSave);              // WPF :955 saves the pause key at once
        }
        finally { window.Close(); }
    });

    [Fact]
    public void WithNoGlobalListenerLosingTheWindowStillCancels() => AvaloniaTestDispatcher.Run(() =>
    {
        using var rig = new Rig(globalListener: false);
        var section = new DevicesSettingsSection();
        var window = new Window { Content = section };
        window.Show();
        try
        {
            Click(section.FindControl<Button>("BtnPanicKey")!);
            Deactivate(window);
            Assert.False(MainShellWindow.CapturingPanicKey);
            Assert.False(KeyCapture.IsArmed(KeyCapture.Kind.Panic));
            rig.HookPress("F9");
            Assert.Equal("F8", CoreSettings.Current.PanicKey);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void TheCapturedPressIsNeverAPanicAndClosingThePageGivesThePanicKeyBack() => AvaloniaTestDispatcher.Run(() =>
    {
        using var rig = new Rig(globalListener: true);
        var shell = rig.Shell = new MainShellWindow();
        shell.Show();
        shell.OpenDeviceSettings();
        Dispatcher.UIThread.RunJobs();
        var devices = shell.AppSettingsPage!.FindControl<DevicesSettingsSection>("SectionDevices")!;
        var panic = devices.FindControl<Button>("BtnPanicKey")!;
        var s = CoreSettings.Current;

        // The panic key's own press, taken by the capture: bound, not a panic (WPF :929-945 returns first).
        Click(panic);
        rig.HookPress("F8");
        Assert.Equal("F8", s.PanicKey);
        Assert.Empty(rig.Stops);
        MainShellWindow.CapturingPanicKey = false;                // the beat ends

        // A capture whose page closes (the player leaves Settings) lets go of the hook at once.
        Click(panic);
        Assert.True(KeyCapture.IsArmed(KeyCapture.Kind.Panic));
        shell.ShowTab("settings");
        Dispatcher.UIThread.RunJobs();
        Assert.False(devices.IsEffectivelyVisible);
        Assert.False(KeyCapture.IsArmed(KeyCapture.Kind.Panic));
        Assert.False(MainShellWindow.CapturingPanicKey);
        rig.HookPress("F8");
        Assert.Equal("F8", s.PanicKey);
        Assert.Single(rig.Stops);                                 // a panic, never swallowed by a capture

        // And a capture whose window hides (to the tray) lets go too.
        shell.OpenDeviceSettings();
        Dispatcher.UIThread.RunJobs();
        Click(panic);
        Assert.True(KeyCapture.IsArmed(KeyCapture.Kind.Panic));
        shell.Hide();
        Dispatcher.UIThread.RunJobs();
        Assert.False(KeyCapture.IsArmed(KeyCapture.Kind.Panic));
        Assert.False(MainShellWindow.CapturingPanicKey);
    });

    [Fact]
    public void LockdownRefusesTheHookCaptureAndAPresetLeavesTheCapturedKey() => AvaloniaTestDispatcher.Run(() =>
    {
        using var rig = new Rig(globalListener: true);
        var shell = rig.Shell = new MainShellWindow();
        shell.Show();
        shell.OpenDeviceSettings();
        Dispatcher.UIThread.RunJobs();
        var devices = shell.AppSettingsPage!.FindControl<DevicesSettingsSection>("SectionDevices")!;
        var s = CoreSettings.Current;

        Click(devices.FindControl<Button>("BtnPanicKey")!);
        rig.HookPress("F9");
        Assert.Equal("F9", s.PanicKey);
        MainShellWindow.CapturingPanicKey = false;

        // A preset loaded mid-Lockdown never changes the panic key (unsaved capture included).
        var ld = rig.StartLockdown();
        Assert.True(new PresetsTabView().LoadPreset(Preset.GetDefaultPresets()[0]));
        Assert.Equal("F9", s.PanicKey);
        Assert.True(s.PanicKeyEnabled);

        // Under Lockdown the hook refuses the capture, which keeps waiting (WPF :932-937 returns first).
        Click(devices.FindControl<Button>("BtnPauseKey")!);
        rig.HookPress("F10");
        Assert.Equal("", s.PauseKey);
        Assert.True(KeyCapture.IsArmed(KeyCapture.Kind.Pause));
        Assert.True(DevicesSettingsSection.CapturingPauseKey);
        ld.Deactivate();
        rig.HookPress("F11");
        Assert.Equal("F11", s.PauseKey);
        Assert.Empty(rig.Stops);
    });

    [Fact]
    public void OnePressFeedsOneCaptureWhicheverRouteReportsItFirst() => AvaloniaTestDispatcher.Run(() =>
    {
        using var rig = new Rig(globalListener: true);
        var got = new List<string>();
        Action<string> panic = n => got.Add("panic " + n), pause = n => got.Add("pause " + n);
        KeyCapture.Arm(KeyCapture.Kind.Pause, pause);
        KeyCapture.Arm(KeyCapture.Kind.Panic, panic);
        Assert.True(KeyCapture.Offer("F9", KeyCapture.Route.Listener));       // the panic capture first, as WPF
        Dispatcher.UIThread.RunJobs();                                         // the listener's take is posted
        Assert.True(KeyCapture.Offer("F9", KeyCapture.Route.Window));         // the window's copy: the capture's, dropped
        Assert.True(KeyCapture.IsArmed(KeyCapture.Kind.Pause));
        Assert.True(KeyCapture.Offer("Return", KeyCapture.Route.Window));     // the next key feeds the pause capture
        Assert.True(KeyCapture.Offer("Enter", KeyCapture.Route.Listener));    // the hook's copy, by another name: dropped
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new[] { "panic F9", "pause Return" }, got);
        Assert.False(KeyCapture.Offer("F12", KeyCapture.Route.Listener));     // nothing waiting
        Assert.False(KeyCapture.Offer("F12", KeyCapture.Route.Window));       // nor the same route twice
    });

    [Fact]
    public void TheX11CaptureNamesARawKeyAsWindowsDoes()
    {
        var map = new Dictionary<string, int>
        {
            ["Escape"] = 9, ["F9"] = 75, ["Print"] = 107, ["Snapshot"] = 107, ["D1"] = 10,
            ["OemTilde"] = 49, ["Oem8"] = 49, ["LeftShift"] = 50, ["NumPad1"] = 87,
        };
        int Of(string name) => map.TryGetValue(name, out var c) ? c : 0;
        Assert.Equal("Escape", X11PanicKey.CaptureNameOf(9, Of));
        Assert.Equal("F9", X11PanicKey.CaptureNameOf(75, Of));
        Assert.Equal("Snapshot", X11PanicKey.CaptureNameOf(107, Of));   // X's Print keysym is the Print Screen key
        Assert.Equal("D1", X11PanicKey.CaptureNameOf(10, Of));
        Assert.Equal("OemTilde", X11PanicKey.CaptureNameOf(49, Of));
        Assert.Equal("LeftShift", X11PanicKey.CaptureNameOf(50, Of));
        Assert.Equal("NumPad1", X11PanicKey.CaptureNameOf(87, Of));
        Assert.Null(X11PanicKey.CaptureNameOf(200, Of));
        Assert.Null(X11PanicKey.CaptureNameOf(0, Of));
    }
}
