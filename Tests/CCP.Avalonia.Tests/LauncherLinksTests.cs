using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The launcher's Media pill and dialog, the shortcut link, the tile shortcut button and
/// (WPF LauncherWindow.xaml :466/:553, Tiles.cs :163, LauncherMediaDialog).</summary>
[Collection("ExternalOpener")]
public sealed class LauncherLinksTests
{
    private static void Run(Action body)
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var service = new SettingsService();
            CoreSettings.ServiceProvider = () => service;
            CoreSettings.Current.MotionLevel = MotionLevel.Off;
            CoreSettings.Current.LauncherSoundEnabled = false;
            try { body(); }
            finally { CoreSettings.ServiceProvider = null; }
        });
    }

    private static (string Id, Button Btn)[] TileButtons(LauncherWindow w) =>
        w.FindControl<Panel>("GamesGrid")!.Children.OfType<Border>()
            .Select(t => ((string)t.Tag!, t.GetLogicalDescendants().OfType<Button>().Single(b => Equals(b.Tag, "tile-shortcut")))).ToArray();

    [Fact]
    public void ShortcutLink_WritesThePanelShortcut_SaysHowItWent_ThenAsksAgain() => Run(() =>
    {
        var w = new LauncherWindow();
        try
        {
            Assert.Equal("launcher_add_shortcut", w.ShortcutLinkKey);
            string? asked = "unset";
            w.ShortcutWriter = id => { asked = id; return true; };
            w.FindControl<Button>("ShortcutLink")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Null(asked);   // null = the panel
            Assert.Equal("launcher_shortcut_added", w.ShortcutLinkKey);
            Assert.Equal(Loc.Get("launcher_shortcut_added"), w.FindControl<TextBlock>("ShortcutLinkText")!.Text);

            w.ShortcutWriter = _ => throw new IOException("disk");
            w.WriteShortcut("backroom");
            Assert.Equal("launcher_shortcut_failed", w.ShortcutLinkKey);
            w.ResetShortcutLink();   // the 3 s timer's tick
            Assert.Equal("launcher_add_shortcut", w.ShortcutLinkKey);
        }
        finally { w.Close(); }
    });

    [Fact]
    public void EveryTile_CarriesAHiddenShortcutButton_ForItsOwnGame_ThatLockdownRefuses() => Run(() =>
    {
        var w = new LauncherWindow();
        var oldLd = LockdownService.Current;
        try
        {
            string? asked = null;
            w.ShortcutWriter = id => { asked = id; return true; };
            // Declutter 2026-11-15: the tiles live behind the Games door (tools carry no shortcut).
            w.SeatDoorPage(global::ConditioningControlPanel.Services.Launcher.LauncherDoor.Games);
            var buttons = TileButtons(w);
            Assert.NotEmpty(buttons);
            foreach (var (id, btn) in buttons)
            {
                Assert.Equal(0, btn.Opacity);   // unseen until the pointer is on the tile
                btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(id, asked);
            }

            var ld = LockdownService.Current = new LockdownService();
            ld.Activate(TimeSpan.FromMinutes(5));
            asked = null;
            buttons[0].Btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Null(asked);
            ld.Deactivate(); ld.Dispose();
        }
        finally { LockdownService.Current = oldLd; w.Close(); }
    });

    [Fact]
    public void MediaPill_OpensTheDialogOverTheLauncher() => Run(() =>
    {
        var w = new LauncherWindow();
        try
        {
            w.Show();
            w.FindControl<Button>("BtnGear")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Single(w.OwnedWindows.OfType<LauncherMediaDialog>()).Close();
        }
        finally { w.Close(); }
    });

    [Fact]
    public void MediaDialog_PresetGoesThroughThePanel_SoTheAssetsPageRepaints() => Run(() =>
    {
        var s = CoreSettings.Current;
        (s.Welcomed, s.HasAcceptedAgeVerification, s.MediaSource, s.RemoteMediaConsented) = (true, true, "local", true);
        var (preset, shell) = (new AssetPreset { Name = "P", MediaSource = "online" }, new MainShellWindow());
        s.AssetPresets.Add(preset);
        try
        {
            shell.Show(); shell.ShowTab("assets");
            Dispatcher.UIThread.RunJobs();
            var chip = shell.Named<ConditioningControlPanel.Avalonia.Views.Tabs.AssetsTabView>("AssetsTab")!
                .GetLogicalDescendants().OfType<global::Avalonia.Controls.Primitives.ToggleButton>().Single(b => b.Name == "ChipSource_online");
            Assert.False(chip.IsChecked);
            var dlg = new LauncherMediaDialog { Panel = shell };
            dlg.GetLogicalDescendants().OfType<ComboBox>().Single().SelectedItem = s.AssetPresets.Single(p => p.Id == preset.Id);
            Assert.True(s.MediaSource == "online" && s.CurrentAssetPresetId == preset.Id);
            Assert.True(chip.IsChecked);   // the panel's page repainted: it applied the preset, not the dialog alone
        }
        finally { shell.Close(); }
    });

    [Fact]
    public void DesktopEntryExec_EscapesTwice_PerTheSpec() =>
        Assert.Equal("\"/o p/a\\\\\\\\b\\\\\"c\\\\$d\\\\`e%%\"", XdgAutostart.Quote("/o p/a\\b\"c$d`e%"));

    [Fact]
    public void LinuxEntry_LandsInTheApplicationsFolder_AndOnTheDesktop()
    {
        if (OperatingSystem.IsWindows()) return;   // the Windows branch writes a .lnk through COM
        var root = Path.Combine(Path.GetTempPath(), "ccp-shortcut-" + Guid.NewGuid().ToString("N"));
        var (apps, desktop) = (Path.Combine(root, "apps"), Directory.CreateDirectory(Path.Combine(root, "desk")).FullName);
        var fakeBase = Directory.CreateDirectory(Path.Combine(root, "appdir")).FullName;
        var fakeHome = Directory.CreateDirectory(Path.Combine(root, "home")).FullName;
        var pngDir = Directory.CreateDirectory(Path.Combine(fakeBase, "share", "icons", "hicolor", "256x256", "apps")).FullName;
        var shippedPng = Path.Combine(pngDir, "io.github.CodeBambi.ConditioningControlPanel.png");
        File.WriteAllBytes(shippedPng, new byte[] { 0x89, 0x50, 0x4E, 0x47 });
        var bundledWrapper = Path.Combine(fakeBase, "conditioning-control-panel.sh");
        File.WriteAllText(bundledWrapper, "#!/bin/sh\nexit 0\n");
        var trusted = new System.Collections.Generic.List<string>();
        try
        {
            (LauncherShortcutWriter.ApplicationsOverride, LauncherShortcutWriter.DesktopOverride) = (apps, desktop);
            LauncherShortcutWriter.BaseDirectoryOverride = fakeBase;
            LauncherShortcutWriter.HomeOverride = fakeHome;
            LauncherShortcutWriter.TrustDesktopFileOverride = trusted.Add;

            Assert.True(LauncherShortcutWriter.TryCreateDesktopShortcut("dtrh"));
            foreach (var folder in new[] { apps, desktop })
            {
                var path = Path.Combine(folder, "cclabs-dtrh.desktop");
                var text = File.ReadAllText(path);
                Assert.Contains(" --game dtrh\n", text);
                Assert.Contains($"Exec=\"{bundledWrapper}\" --game dtrh\n", text);
                Assert.Contains("Icon=", text);
                Assert.Contains("StartupWMClass=io.github.CodeBambi.ConditioningControlPanel\n", text);
                Assert.True(File.GetUnixFileMode(path).HasFlag(UnixFileMode.UserExecute));
            }
            Assert.Single(trusted, Path.Combine(desktop, "cclabs-dtrh.desktop"));

            // Seed stale duplicate panel entries and an unrelated desktop entry before creating the panel shortcut.
            var staleDesk = Path.Combine(desktop, "cclabs-panel.desktop");
            var staleApps = Path.Combine(apps, "cclabs-panel.desktop");
            var staleContent = "[Desktop Entry]\nType=Application\nName=Conditioning Control Panel\nExec=\"/old/CCP.Avalonia\" --panel\nTerminal=false\n";
            File.WriteAllText(staleDesk, staleContent);
            File.WriteAllText(staleApps, staleContent);
            var unrelated = Path.Combine(desktop, "notes.desktop");
            File.WriteAllText(unrelated, "[Desktop Entry]\nType=Application\nName=Notes\nExec=kate\n");

            Assert.True(LauncherShortcutWriter.TryCreateDesktopShortcut(null));
            var canonicalName = ConditioningControlPanel.Services.Launcher.LauncherShortcuts.LinuxPanelDesktopFileName;
            var deskPanelPath = Path.Combine(desktop, canonicalName);
            var appsPanelPath = Path.Combine(apps, canonicalName);
            Assert.True(File.Exists(deskPanelPath));
            Assert.True(File.Exists(appsPanelPath));
            var deskPanelText = File.ReadAllText(deskPanelPath);
            Assert.Contains($"Exec=\"{bundledWrapper}\" --panel\n", deskPanelText);
            Assert.Contains($"Icon={shippedPng}\n", deskPanelText);
            Assert.Contains("Categories=Utility;\n", deskPanelText);
            Assert.Contains("StartupWMClass=io.github.CodeBambi.ConditioningControlPanel\n", deskPanelText);
            Assert.False(File.Exists(staleDesk));
            Assert.False(File.Exists(staleApps));
            Assert.True(File.Exists(unrelated));
            Assert.True(File.Exists(Path.Combine(desktop, "cclabs-dtrh.desktop")));
            Assert.Contains(deskPanelPath, trusted);

            // An existing healthy canonical menu entry (e.g. from install.sh without --panel) is preserved.
            var installedExec = Path.Combine(fakeHome, ".local", "bin", "conditioning-control-panel");
            var installedMenu = $"[Desktop Entry]\nType=Application\nName=Conditioning Control Panel\nExec=\"{installedExec}\"\nIcon=io.github.CodeBambi.ConditioningControlPanel\nTerminal=false\nCategories=Utility;\n";
            File.WriteAllText(appsPanelPath, installedMenu);
            Assert.True(LauncherShortcutWriter.TryCreateDesktopShortcut(null));
            Assert.Equal(installedMenu, File.ReadAllText(appsPanelPath));

            // A stale local build path or broken relative Exec= in the canonical menu entry is NOT preserved.
            var staleBuildMenu = "[Desktop Entry]\nType=Application\nName=Conditioning Control Panel\nExec=\"/tmp/old-build/CCP.Avalonia\" --panel\nIcon=io.github.CodeBambi.ConditioningControlPanel\nTerminal=false\n";
            File.WriteAllText(appsPanelPath, staleBuildMenu);
            Assert.True(LauncherShortcutWriter.TryCreateDesktopShortcut(null));
            Assert.Contains($"Exec=\"{bundledWrapper}\" --panel\n", File.ReadAllText(appsPanelPath));

            Assert.False(LauncherShortcutWriter.TryCreateDesktopShortcut("no-such-game"));

            // Without a folder named by the test, a test host writes nothing anywhere.
            (LauncherShortcutWriter.ApplicationsOverride, LauncherShortcutWriter.DesktopOverride) = (null, null);
            Assert.False(LauncherShortcutWriter.TryCreateDesktopShortcut(null));
        }
        finally
        {
            (LauncherShortcutWriter.ApplicationsOverride, LauncherShortcutWriter.DesktopOverride) = (null, null);
            LauncherShortcutWriter.BaseDirectoryOverride = null;
            LauncherShortcutWriter.HomeOverride = null;
            LauncherShortcutWriter.ExecLineOverride = null;
            LauncherShortcutWriter.TrustDesktopFileOverride = null;
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public void HasHealthyCanonicalPanelEntry_AcceptsOnlyInstalledLaunchersWithIcon()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), "ccp-healthy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var home = Path.Combine(root, "home with spaces");
            var path = Path.Combine(root, "entry.desktop");

            void Check(string execLine, string iconLine, bool expected)
            {
                var content = "[Desktop Entry]\nType=Application\nName=Conditioning Control Panel\n"
                    + $"Exec={execLine}\n"
                    + (iconLine.Length > 0 ? iconLine + "\n" : "")
                    + "Terminal=false\n";
                File.WriteAllText(path, content);
                Assert.Equal(expected, LauncherShortcutWriter.HasHealthyCanonicalPanelEntry(path, home));
            }

            // Installed launchers in ~/.local/bin, /usr/local/bin, and /usr/bin are preserved.
            Check($"\"{Path.Combine(home, ".local", "bin", "conditioning-control-panel")}\"", "Icon=io.github.CodeBambi.ConditioningControlPanel", true);
            Check($"\"{Path.Combine(home, ".local", "bin", "conditioning-control-panel")}\" --panel", "Icon=/tmp/icon.png", true);
            Check("\"/usr/local/bin/conditioning-control-panel\"", "Icon=io.github.CodeBambi.ConditioningControlPanel", true);
            Check("/usr/local/bin/conditioning-control-panel --panel", "Icon=io.github.CodeBambi.ConditioningControlPanel", true);
            Check("\"/usr/bin/conditioning-control-panel\" --panel", "Icon=io.github.CodeBambi.ConditioningControlPanel", true);
            Check("/usr/bin/conditioning-control-panel", "Icon=io.github.CodeBambi.ConditioningControlPanel", true);

            // Relative Exec, stale/local build paths, other users' homes, and missing/empty Icon are rejected.
            Check("conditioning-control-panel", "Icon=io.github.CodeBambi.ConditioningControlPanel", false);
            Check("CCP.Avalonia --panel", "Icon=io.github.CodeBambi.ConditioningControlPanel", false);
            Check("\"/home/u/src/CCP.Avalonia/bin/Release/net8.0/CCP.Avalonia\" --panel", "Icon=io.github.CodeBambi.ConditioningControlPanel", false);
            Check($"\"{Path.Combine(home, ".local", "opt", "conditioning-control-panel", "CCP.Avalonia")}\" --panel", "Icon=io.github.CodeBambi.ConditioningControlPanel", false);
            Check($"\"{Path.Combine(home, ".local", "opt", "conditioning-control-panel", "conditioning-control-panel.sh")}\" --panel", "Icon=io.github.CodeBambi.ConditioningControlPanel", false);
            Check("\"/home/other/.local/bin/conditioning-control-panel\"", "Icon=io.github.CodeBambi.ConditioningControlPanel", false);
            Check("\"/usr/bin/env\" conditioning-control-panel", "Icon=io.github.CodeBambi.ConditioningControlPanel", false);
            Check("\"/usr/bin/conditioning-control-panel\"", "", false);
            Check("\"/usr/bin/conditioning-control-panel\"", "Icon=", false);

            // Icon= inside another section must not satisfy [Desktop Entry].
            File.WriteAllText(path, "[Desktop Entry]\nType=Application\nName=Conditioning Control Panel\nExec=/usr/bin/conditioning-control-panel\n\n[Desktop Action Extra]\nIcon=io.github.CodeBambi.ConditioningControlPanel\n");
            Assert.False(LauncherShortcutWriter.HasHealthyCanonicalPanelEntry(path, home));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public void TryCreateDesktopShortcut_DispatchesDesktopTrustOffCallingThread()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), "ccp-trust-async-" + Guid.NewGuid().ToString("N"));
        var (apps, desktop) = (Path.Combine(root, "apps"), Directory.CreateDirectory(Path.Combine(root, "desk")).FullName);
        var prevDbus = Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS");
        var prevTrust = ExternalOpener.StartTrustProcess;
        using var started = new System.Threading.ManualResetEventSlim(false);
        using var release = new System.Threading.ManualResetEventSlim(false);
        int callerThread = Environment.CurrentManagedThreadId;
        int trustThread = -1;
        string? trustedPath = null;
        try
        {
            (LauncherShortcutWriter.ApplicationsOverride, LauncherShortcutWriter.DesktopOverride) = (apps, desktop);
            LauncherShortcutWriter.TrustDesktopFileOverride = null;
            Environment.SetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS", "unix:path=/tmp/fake-dbus");
            ExternalOpener.StartTrustProcess = info =>
            {
                trustThread = Environment.CurrentManagedThreadId;
                trustedPath = info.ArgumentList[1];
                started.Set();
                release.Wait(TimeSpan.FromSeconds(5));
                return true;
            };

            // Must return immediately without waiting for the slow D-Bus/gio process.
            Assert.True(LauncherShortcutWriter.TryCreateDesktopShortcut("dtrh"));
            Assert.True(started.Wait(TimeSpan.FromSeconds(5)));
            Assert.NotEqual(callerThread, trustThread);
            Assert.Equal(Path.Combine(desktop, "cclabs-dtrh.desktop"), trustedPath);
        }
        finally
        {
            release.Set();
            (LauncherShortcutWriter.ApplicationsOverride, LauncherShortcutWriter.DesktopOverride) = (null, null);
            LauncherShortcutWriter.TrustDesktopFileOverride = null;
            ExternalOpener.StartTrustProcess = prevTrust;
            Environment.SetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS", prevDbus);
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public void LinuxExecLine_PrefersInstalledUserWrapperWhenPresent()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), "ccp-exec-" + Guid.NewGuid().ToString("N"));
        try
        {
            var home = Path.Combine(root, "home");
            var appDir = Directory.CreateDirectory(Path.Combine(home, ".local", "opt", "conditioning-control-panel")).FullName;
            var binDir = Directory.CreateDirectory(Path.Combine(home, ".local", "bin")).FullName;
            File.WriteAllText(Path.Combine(appDir, "conditioning-control-panel.sh"), "#!/bin/sh\n");
            var userWrapper = Path.Combine(binDir, "conditioning-control-panel");
            File.WriteAllText(userWrapper, "#!/bin/sh\n");

            Assert.Equal(XdgAutostart.Quote(userWrapper), LauncherShortcutWriter.ResolveLinuxExecLine(appDir, home));
            File.Delete(userWrapper);
            Assert.Equal(XdgAutostart.Quote(Path.Combine(appDir, "conditioning-control-panel.sh")),
                LauncherShortcutWriter.ResolveLinuxExecLine(appDir, home));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public void MediaDialog_AsksBeforeGoingOnline_KeepsASource_AndTheLastNiche() => Run(() =>
    {
        var s = CoreSettings.Current;
        (s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented, s.BackRoomMediaSource) = ("local", false, false, "bundled");
        var dlg = new LauncherMediaDialog();
        var (online, local) = (dlg.SourceChips.First(c => Equals(c.Tag, "online")), dlg.SourceChips.First(c => Equals(c.Tag, "local")));
        Assert.True(local.IsChecked == true && !dlg.RatioRowVisible);
        Assert.False(dlg.CreditLine.IsVisible);   // WPF LauncherMediaDialog.xaml.cs:139: no Scrolller credit on local media

        dlg.ConsentOverride = (_, _) => Task.FromResult(false);   // "No" writes nothing
        online.IsChecked = true;
        dlg.LastChange.GetAwaiter().GetResult();
        Assert.True(s.MediaSource == "local" && !s.HasRemoteMediaConsent && local.IsChecked == true && online.IsChecked == false);

        dlg.ConsentOverride = (_, _) => Task.FromResult(true);    // "Yes" is remembered; the room follows
        online.IsChecked = true;
        dlg.LastChange.GetAwaiter().GetResult();
        Assert.True(s.MediaSource == "online" && s.HasRemoteMediaConsent && s.BackRoomMediaSource == "auto");
        Assert.True(dlg.CreditLine.IsVisible);    // "Media from Scrolller" while online is in play

        online.IsChecked = false;                                  // never no source at all
        dlg.LastChange.GetAwaiter().GetResult();
        Assert.True(s.MediaSource == "online" && online.IsChecked == true);

        foreach (var chip in dlg.NicheChips) chip.IsChecked = false;
        Assert.True(dlg.NicheChips.Count(c => c.IsChecked == true) == 1 && s.FypOnlineNiches.Count == 1);

        dlg.SourceChips.First(c => Equals(c.Tag, "mixed")).IsChecked = true;
        dlg.LastChange.GetAwaiter().GetResult();
        Assert.True(dlg.RatioRowVisible);
        dlg.MasterSlider.Value = 40;
        Assert.Equal(40, s.MasterVolume);
    });
}
