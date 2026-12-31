using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.EmiDesk;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF EmiDeskSettingsSection hotkey capture (:173-:240) and EmiDeskService.ApplyHotkey
/// (:1633): Settings -> Emi Desk -> click the chord button, press a chord; the Core rules refuse,
/// the service arms it, and the armed chord toggles her. The X grab is a seam.</summary>
public sealed class EmiDeskChordTests
{
    private sealed record Grab(ChordMods Mods, string Key, Action OnPress);

    private static Task Run(Func<EmiDeskService, List<Grab>, Func<bool>, Action<bool>, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var oldSettings = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var svc = EmiDeskService.Instance;
        var (oldReg, oldUnreg, oldAsk) = (svc.RegisterChord, svc.UnregisterChord, svc.AskMute);
        var oldWindows = svc.IsWindows;
        var oldPortalRoute = svc.UsesPortal;
        svc.IsWindows = () => false;
        svc.UsesPortal = () => false;
        var grabs = new List<Grab>();
        int unregs = 0;
        bool accept = true;
        try
        {
            var s = CoreSettings.Current;
            s.EmiDeskEnabled = true;
            s.EmiDeskMuteAvatar = false;
            s.EmiDeskHotkey = EmiDeskChord.DefaultHotkey;
            s.PanicKeyEnabled = true;
            s.PanicKey = "Escape";
            svc.RegisterChord = (m, k, a) => { grabs.Add(new Grab(m, k, a)); return accept; };
            svc.UnregisterChord = () => unregs++;
            svc.AskMute = () => Task.FromResult(EmiMuteChoice.Keep);
            await body(svc, grabs, () => unregs > 0, v => accept = v);
        }
        finally
        {
            if (svc.IsOut) svc.Dismiss();
            (svc.RegisterChord, svc.UnregisterChord, svc.AskMute) = (oldReg, oldUnreg, oldAsk);
            svc.IsWindows = oldWindows;
            svc.UsesPortal = oldPortalRoute;
            CoreSettings.ServiceProvider = oldSettings;
        }
    });

    /// <summary>The X grab only fires while an XWayland window has focus, so a Wayland session binds
    /// the chord through the GlobalShortcuts portal, as chat and camera do (WPF GlobalHotkeyService.cs:44,86
    /// is system-wide). Rebind, panic clash and switch-off release the portal session.</summary>
    [Fact]
    public Task WaylandChordBindsThroughThePortal() => Run((svc, grabs, _, _) =>
    {
        var oldPortal = svc.RegisterPortalChord;
        var calls = new List<Grab>();
        int releases = 0;
        try
        {
            svc.UsesPortal = () => true;
            svc.RegisterPortalChord = (mods, key, press, bound) =>
            {
                calls.Add(new Grab(mods, key, press));
                bound(true);
                return new Release(() => releases++);
            };
            svc.ApplyHotkey();
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(grabs);
            Assert.Equal((ChordMods.Ctrl | ChordMods.Alt, "E"), (calls[0].Mods, calls[0].Key));
            Assert.True(svc.HotkeyArmed);
            calls[0].OnPress();
            Dispatcher.UIThread.RunJobs();
            Assert.True(svc.IsOut);

            CoreSettings.Current.EmiDeskHotkey = "Ctrl+Shift+K";
            svc.ApplyHotkey();
            Assert.Equal(2, calls.Count);
            Assert.Equal(1, releases);

            CoreSettings.Current.PanicKey = "K";
            svc.ApplyHotkey();
            Assert.Equal(2, releases);
            Assert.False(svc.HotkeyArmed);

            CoreSettings.Current.PanicKey = "Escape";
            svc.ApplyHotkey();
            CoreSettings.Current.EmiDeskEnabled = false;
            svc.ApplyHotkey();
            Assert.Equal(3, calls.Count);
            Assert.Equal(3, releases);
            Assert.False(svc.HotkeyArmed);
            Assert.Empty(grabs);
        }
        finally { svc.RegisterPortalChord = oldPortal; }
        return Task.CompletedTask;
    });

    /// <summary>A missing or refusing portal (wlroots, older GNOME) must not leave the chord reported
    /// as armed with nothing bound: it falls back to the X grab (WPF EmiDeskService.cs:1704).</summary>
    [Fact]
    public Task WaylandPortalRefusalFallsBackToTheXGrab() => Run((svc, grabs, _, accept) =>
    {
        var oldPortal = svc.RegisterPortalChord;
        Action<bool>? report = null;
        int releases = 0;
        try
        {
            svc.UsesPortal = () => true;
            svc.RegisterPortalChord = (_, _, _, bound) => { report = bound; return new Release(() => releases++); };
            svc.ApplyHotkey();
            Assert.Empty(grabs);
            report!(false);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, releases);
            Assert.Single(grabs);
            Assert.True(svc.HotkeyArmed);
            grabs[0].OnPress();
            Dispatcher.UIThread.RunJobs();
            Assert.True(svc.IsOut);
            svc.Dismiss();

            accept(false);
            svc.ApplyHotkey();
            report!(false);
            Dispatcher.UIThread.RunJobs();
            Assert.False(svc.HotkeyArmed);

            // A late answer for a session already replaced is ignored.
            var stale = report;
            svc.ApplyHotkey();
            stale!(false);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, grabs.Count);
            Assert.True(svc.HotkeyPending);
        }
        finally { svc.RegisterPortalChord = oldPortal; }
        return Task.CompletedTask;
    });

    [Fact]
    public Task CapturedChordIsValidatedPersistedAndArmed() => Run((svc, grabs, _, accept) =>
    {
        var section = new EmiDeskSettingsSection();
        var host = new Window { Width = 700, Height = 700, Content = section };
        host.Show();
        section.SyncFromSettings();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var btn = section.FindControl<Button>("BtnHotkey")!;
            var hint = section.FindControl<TextBlock>("TxtHotkeyHint")!;

            btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(Loc.Get("emi_desk_hotkey_capturing"), btn.Content);

            // A bare key is refused and capture stays open (WPF: "Stay in capture").
            host.KeyPress(Key.K, RawInputModifiers.None, PhysicalKey.K, "k");
            Assert.Equal(Loc.Get("emi_desk_hotkey_err_bare"), hint.Text);
            // Ctrl+Alt+G is Quick Recal.
            host.KeyPress(Key.G, RawInputModifiers.Control | RawInputModifiers.Alt, PhysicalKey.G, "");
            Assert.Equal(Loc.Get("emi_desk_hotkey_err_quickrecal"), hint.Text);
            Assert.Equal(EmiDeskChord.DefaultHotkey, CoreSettings.Current.EmiDeskHotkey);
            Assert.Empty(grabs);

            host.KeyPress(Key.K, RawInputModifiers.Control | RawInputModifiers.Alt, PhysicalKey.K, "");
            Assert.Equal("Ctrl+Alt+K", CoreSettings.Current.EmiDeskHotkey);
            Assert.Equal("Ctrl+Alt+K", btn.Content);
            Assert.Equal(Loc.Get("set2_emi_desk_hotkey_hint"), hint.Text);
            var g = Assert.Single(grabs);
            Assert.Equal((ChordMods.Ctrl | ChordMods.Alt, "K"), (g.Mods, g.Key));
            Assert.True(svc.HotkeyArmed);

            // The armed chord's press (listener thread in the app) toggles her out.
            g.OnPress();
            Dispatcher.UIThread.RunJobs();
            Assert.True(svc.IsOut);

            // A combo another client holds: saved, but the hint says it is taken.
            accept(false);
            btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            host.KeyPress(Key.J, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.J, "");
            Assert.False(svc.HotkeyArmed);
            Assert.Equal(Loc.GetF("emi_desk_hotkey_err_taken", "Ctrl+Shift+J"), hint.Text);
        }
        finally { host.Close(); }
        return Task.CompletedTask;
    });

    /// <summary>Audit c22 #7: WPF (EmiDeskSettingsSection.xaml.cs:56-91, 232-236) never re-derives the hint on
    /// open or on a state change; "taken" shows only right after a failed rebind. A chord another client holds
    /// at startup leaves the normal line on open, and a later re-arm does not paint the error either.</summary>
    [Fact]
    public Task AnUnarmedChordShowsTheNormalHintOnOpenOffThePortal() => Run((svc, grabs, _, accept) =>
    {
        accept(false);
        svc.ApplyHotkey();                     // startup: another client holds the default chord
        Assert.False(svc.HotkeyArmed);
        var section = new EmiDeskSettingsSection();
        var host = new Window { Width = 700, Height = 700, Content = section };
        host.Show();
        section.SyncFromSettings();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var hint = section.FindControl<TextBlock>("TxtHotkeyHint")!;
            Assert.Equal(Loc.Get("set2_emi_desk_hotkey_hint"), hint.Text);
            ProofStill.SaveControl(section, "y22/06-emi-desk-hotkey-hint-unarmed.png");
            svc.ApplyHotkey();                 // a state change (re-arm still refused)
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Loc.Get("set2_emi_desk_hotkey_hint"), hint.Text);
        }
        finally { host.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task ApplyHotkeyRefusesOffAndPanicClash() => Run((svc, grabs, unregistered, _) =>
    {
        // A chord on the panic key's base key would summon her and stop everything at once.
        CoreSettings.Current.PanicKey = "E";
        svc.ApplyHotkey();
        Assert.Empty(grabs);
        Assert.False(svc.HotkeyArmed);
        Assert.True(unregistered());

        CoreSettings.Current.PanicKey = "Escape";
        svc.ApplyHotkey();
        Assert.Single(grabs);
        Assert.True(svc.HotkeyArmed);

        // Switched off: freed, never grabbed again.
        CoreSettings.Current.EmiDeskEnabled = false;
        svc.ApplyHotkey();
        Assert.Single(grabs);
        Assert.False(svc.HotkeyArmed);
        return Task.CompletedTask;
    });
    private sealed class Release(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    [Fact]
    public Task WindowsChordRebindsAndDisarms() => Run((svc, grabs, _, _) =>
    {
        var oldWindows = svc.IsWindows;
        var oldRegister = svc.RegisterWindowsChord;
        var calls = new List<Grab>();
        int releases = 0;
        try
        {
            svc.IsWindows = () => true;
            svc.RegisterWindowsChord = (mods, key, press) =>
            {
                calls.Add(new Grab(mods, key, press));
                return new Release(() => releases++);
            };
            svc.ApplyHotkey();
            Assert.Empty(grabs);
            Assert.Equal((ChordMods.Ctrl | ChordMods.Alt, "E"), (calls[0].Mods, calls[0].Key));
            Assert.True(svc.HotkeyArmed);
            calls[0].OnPress();
            Dispatcher.UIThread.RunJobs();
            Assert.True(svc.IsOut);
            CoreSettings.Current.EmiDeskHotkey = "Ctrl+Shift+K";
            svc.ApplyHotkey();
            Assert.Equal(2, calls.Count);
            Assert.Equal(1, releases);
            CoreSettings.Current.EmiDeskEnabled = false;
            svc.ApplyHotkey();
            Assert.Equal(2, releases);
            Assert.False(svc.HotkeyArmed);
        }
        finally
        {
            svc.IsWindows = oldWindows;
            svc.RegisterWindowsChord = oldRegister;
        }
        return Task.CompletedTask;
    });

    /// <summary>The default route: a Wayland session sends the chord through the portal, even under the
    /// X11 backend, since the X grab there only fires while a CCP window has focus.</summary>
    [Fact]
    public void WaylandSessionPicksThePortalRoute() => AvaloniaTestDispatcher.Run(() =>
    {
        if (!OperatingSystem.IsLinux()) return;
        var oldWayland = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY");
        var desk = new EmiDeskService();
        try
        {
            Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", "wayland-test");
            Assert.True(desk.UsesPortal());
            Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", null);
            Assert.False(desk.UsesPortal());
        }
        finally { Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", oldWayland); }
    });
}
