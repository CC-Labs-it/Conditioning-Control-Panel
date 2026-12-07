using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Haptics;
using ConditioningControlPanel.Services.JustDrop;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Parity port of WPF commits 58c5f96b0b, 580f972720, 4c84e8e3c4 (row s19-justdrop-host-a, Safety):
/// Just Drop host answers caps-request and haptic envelopes only from https://app.cclabs.app in the
/// v1 justdrop envelope, requires the master haptics switch for caps.haptics, pushes haptics-changed
/// on toy connect/disconnect, and stops haptics on session-exit, session-complete, toy disconnect,
/// browser process failure, window close, and panic.
/// </summary>
public sealed class JustDropHostBridgeTests
{
    private static readonly Uri LiveShopUrl = new("https://app.cclabs.app/express/play?order=X");

    private static void RunWithJustDropWindow(Action<GameWindow, List<JObject>, HapticService> body, bool hapticsEnabled = true, bool remoteConsent = false, string mediaSource = "local", bool completeNavigation = true)
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();

            var settingsService = new SettingsService();
            var oldSettings = CoreSettings.ServiceProvider;
            var oldHaptics = CoreHaptics.Service;
            var oldAccount = CoreAccount.IsLoggedInProvider;
            var oldHook = JustDropHapticDirector.OnHapticOverrideForTests;

            CoreSettings.ServiceProvider = () => settingsService;
            var s = CoreSettings.Current;
            (s.Welcomed, s.HasAcceptedAgeVerification, s.WhatMovedCardShown) = (true, true, 1);
            s.Haptics.Enabled = hapticsEnabled;
            s.MediaSource = mediaSource;
            s.RemoteMediaConsented = remoteConsent;
            CoreAccount.IsLoggedInProvider = () => false;

            var haptics = new HapticService(s.Haptics);
            CoreHaptics.Service = haptics;

            var shell = new MainShellWindow();
            var posted = new List<JObject>();
            try
            {
                shell.Show();
                Dispatcher.UIThread.RunJobs();
                JustDropService.SetServerEnabledForTests(true);
                shell.ShowTab("justdrop");
                Dispatcher.UIThread.RunJobs();

                var win = GameWindow.OpenForTests(GameWindow.JustDropId);
                Assert.NotNull(win);
                win!.Posted += json => posted.Add(JObject.Parse(json));
                // Simulate completed navigation to the live site.
                if (completeNavigation) win.Web.OnNavigationCompleted(LiveShopUrl);

                body(win, posted, haptics);
            }
            finally
            {
                JustDropHapticDirector.OnHapticOverrideForTests = oldHook;
                GameWindow.CloseAllForPanic();
                shell.Close();
                Dispatcher.UIThread.RunJobs();
                JustDropService.SetServerEnabledForTests(false);
                CoreHaptics.Service = oldHaptics;
                CoreSettings.ServiceProvider = oldSettings;
                CoreAccount.IsLoggedInProvider = oldAccount;
                haptics.Dispose();
            }
        });
    }

    // caps counts the assets off the UI thread (WPF JustDropHostService.cs:313), so the answer lands a few jobs later.
    // Negative asserts pump the full window too, so a wrongly answered request has time to show up.
    private static void PumpUntilCaps(List<JObject> posted)
    {
        for (var i = 0; i < 300 && !posted.Exists(m => (string?)m["type"] == "caps"); i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Dispatcher.UIThread.RunJobs();
    }

    private static void RaiseConnectionChanged(HapticService haptics, bool connected)
    {
        var field = typeof(HapticService).GetField("ConnectionChanged", BindingFlags.Instance | BindingFlags.NonPublic);
        var handler = field?.GetValue(haptics) as EventHandler<bool>;
        handler?.Invoke(haptics, connected);
    }

    [Theory]
    [InlineData("https://app.cclabs.app/express/play?order=X", true)]
    [InlineData("http://app.cclabs.app/express/play", false)]
    [InlineData("https://app.cclabs.app:8443/express/play", false)]
    [InlineData("https://evil.app.cclabs.app.example/express/play", false)]
    [InlineData("https://user@app.cclabs.app/express/play", false)]
    [InlineData(null, false)]
    public void Bridge_OnlyLiveSiteMayAsk(string? source, bool expected)
        => Assert.Equal(expected, JustDropBridge.IsSiteSource(source));

    [Fact]
    public void Bridge_ClampsHapticAndMapsDirectorModesAndDuration()
    {
        var high = JustDropBridge.ParseHaptic(JObject.Parse("{item:'i_haptic',kind:'pulse',intensity:7,durationMs:99999}"))!.Value;
        Assert.Equal(1.0, high.Intensity);
        Assert.Equal(JustDropBridge.MaxHapticMs, high.DurationMs);
        Assert.Equal(VibrationMode.Constant, JustDropHapticDirector.ModeFor(high.Kind));

        var low = JustDropBridge.ParseHaptic(JObject.Parse("{item:'a_heart',kind:'wave',intensity:-1,durationMs:1}"))!.Value;
        Assert.Equal(0.0, low.Intensity);
        Assert.Equal(JustDropBridge.MinHapticMs, low.DurationMs);
        Assert.Equal(VibrationMode.Wave, JustDropHapticDirector.ModeFor(low.Kind));
        Assert.Equal(JustDropBridge.MaxHapticMs, JustDropHapticDirector.DurationFor(9000, buttplug: true));
    }

    [Fact]
    public void CapsRequest_AnswersInCcpHostEnvelope_AndRequiresMasterHapticsSwitch() => RunWithJustDropWindow((win, posted, _) =>
    {
        win.Web.OnWebMessage("{\"source\":\"justdrop\",\"v\":1,\"type\":\"caps-request\"}");
        PumpUntilCaps(posted);

        var caps = Assert.Single(posted, m => (string?)m["type"] == "caps");
        Assert.Equal(JustDropBridge.HostSource, (string?)caps["source"]);
        Assert.Equal(JustDropBridge.Version, (int)caps["v"]!);
        // No toy connected and master switch off => haptics false; unconsented "mixed" collapses to "local".
        Assert.False((bool)caps["payload"]!["haptics"]!);
        Assert.Equal("local", (string?)caps["payload"]!["mediaSource"]);
    }, hapticsEnabled: false, remoteConsent: false, mediaSource: "mixed");

    /// <summary>WPF JustDropHostService.cs:313-323 + JustDropBridge.cs:84-88: caps carries the player's real local
    /// image and video counts (JustDropAssetMap.Count), not 0/0.</summary>
    [Fact]
    public void CapsRequest_CarriesTheLocalAssetCounts()
    {
        var root = System.IO.Directory.CreateTempSubdirectory("jd-caps-").FullName;
        var oldAssets = CorePaths.EffectiveAssetsProvider;
        var oldPacks = ContentPackStore.Current;
        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.Combine(root, "images", "sub"));
            System.IO.Directory.CreateDirectory(System.IO.Path.Combine(root, "videos"));
            foreach (var f in new[] { "images/a.png", "images/b.jpg", "images/sub/c.webp", "images/notes.txt", "videos/d.mp4", "videos/e.webm" })
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(root, f.Replace('/', System.IO.Path.DirectorySeparatorChar)), new byte[] { 1 });
            CorePaths.EffectiveAssetsProvider = () => root;
            ContentPackStore.Current = null;
            RunWithJustDropWindow((win, posted, _) =>
            {
                win.Web.OnWebMessage("{\"source\":\"justdrop\",\"v\":1,\"type\":\"caps-request\"}");
                PumpUntilCaps(posted);
                var assets = Assert.Single(posted, m => (string?)m["type"] == "caps")["payload"]!["assets"]!;
                Assert.Equal((3, 2), ((int)assets["images"]!, (int)assets["videos"]!));
            });
        }
        finally
        {
            CorePaths.EffectiveAssetsProvider = oldAssets;
            ContentPackStore.Current = oldPacks;
            System.IO.Directory.Delete(root, true);
        }
    }

    [Fact]
    public void CapsRequest_SentDuringFirstNavigation_IsAnsweredOnceItCompletes() => RunWithJustDropWindow((win, posted, _) =>
    {
        Assert.Null(win.Web.CurrentUrl);
        win.Web.RecordAllowedNavigation(LiveShopUrl);
        win.Web.OnWebMessage("{\"source\":\"justdrop\",\"v\":2,\"type\":\"caps-request\"}");
        PumpUntilCaps(posted);
        Assert.DoesNotContain(posted, m => (string?)m["type"] == "caps");

        win.Web.OnWebMessage("{\"source\":\"justdrop\",\"v\":1,\"type\":\"caps-request\"}");
        PumpUntilCaps(posted);
        Assert.DoesNotContain(posted, m => (string?)m["type"] == "caps");

        win.Web.OnNavigationCompleted(LiveShopUrl);
        PumpUntilCaps(posted);
        Assert.Single(posted, m => (string?)m["type"] == "caps");
    }, completeNavigation: false);

    [Fact]
    public void CapsRequest_RefusesBadEnvelopeAndNonSiteOrigin() => RunWithJustDropWindow((win, posted, _) =>
    {
        // Bad version/source envelope is dropped even on live origin.
        win.Web.OnWebMessage("{\"source\":\"justdrop\",\"v\":2,\"type\":\"caps-request\"}");
        win.Web.OnWebMessage("{\"source\":\"other\",\"v\":1,\"type\":\"caps-request\"}");
        PumpUntilCaps(posted);
        Assert.Empty(posted);

        // Non-default port fails IsSiteSource even though host matches.
        win.Web.OnNavigationCompleted(new Uri("https://app.cclabs.app:8443/express/play"));
        win.Web.OnWebMessage("{\"source\":\"justdrop\",\"v\":1,\"type\":\"caps-request\"}");
        PumpUntilCaps(posted);
        Assert.Empty(posted);
    });

    [Fact]
    public void HapticFrame_DispatchesClampedRequestOnlyFromValidSiteEnvelope() => RunWithJustDropWindow((win, _, _) =>
    {
        var received = new List<JustDropBridge.HapticRequest>();
        JustDropHapticDirector.OnHapticOverrideForTests = received.Add;

        // Invalid envelope ignored.
        win.Web.OnWebMessage("{\"source\":\"other\",\"v\":1,\"type\":\"haptic\",\"payload\":{\"item\":\"i_haptic\",\"kind\":\"pulse\",\"intensity\":0.5,\"durationMs\":200}}");
        Assert.Empty(received);

        // Valid envelope clamped and forwarded.
        win.Web.OnWebMessage("{\"source\":\"justdrop\",\"v\":1,\"type\":\"haptic\",\"payload\":{\"item\":\"i_haptic\",\"kind\":\"wave\",\"intensity\":2.5,\"durationMs\":99999}}");
        var h = Assert.Single(received);
        Assert.Equal("i_haptic", h.Item);
        Assert.Equal(JustDropBridge.HapticKind.Wave, h.Kind);
        Assert.Equal(1.0, h.Intensity);
        Assert.Equal(JustDropBridge.MaxHapticMs, h.DurationMs);
    });

    [Fact]
    public void SafetyStops_FireOnSessionExitCompleteDisconnectProcessFailCloseAndPanic() => RunWithJustDropWindow((win, posted, haptics) =>
    {
        int before = JustDropHapticDirector.StopCountForTests;
        win.Web.OnWebMessage("{\"source\":\"justdrop\",\"v\":1,\"type\":\"session-exit\"}");
        Assert.True(JustDropHapticDirector.StopCountForTests > before, "session-exit must stop haptics");

        before = JustDropHapticDirector.StopCountForTests;
        win.Web.OnWebMessage("{\"source\":\"justdrop\",\"v\":1,\"type\":\"session-complete\"}");
        Assert.True(JustDropHapticDirector.StopCountForTests > before, "session-complete must stop haptics");

        before = JustDropHapticDirector.StopCountForTests;
        RaiseConnectionChanged(haptics, false);
        Dispatcher.UIThread.RunJobs();
        Assert.True(JustDropHapticDirector.StopCountForTests > before, "toy disconnect must stop haptics");
        var changed = Assert.Single(posted, m => (string?)m["type"] == "haptics-changed");
        Assert.False((bool)changed["payload"]!["haptics"]!);

        before = JustDropHapticDirector.StopCountForTests;
        win.Web.OnBrowserProcessFailed();
        Dispatcher.UIThread.RunJobs();
        Assert.True(JustDropHapticDirector.StopCountForTests > before, "browser process failure must stop haptics immediately");
    });

    [Fact]
    public void Panic_StopsJustDropHapticsImmediately() => RunWithJustDropWindow((_, _, _) =>
    {
        int before = JustDropHapticDirector.StopCountForTests;
        GameWindow.CloseAllForPanic();
        Assert.True(JustDropHapticDirector.StopCountForTests > before, "panic must stop Just Drop haptics immediately");
    });
}
