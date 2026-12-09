using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Chaos;
using ConditioningControlPanel.Services.Prizes;
using ConditioningControlPanel.Services.Race;
using ConditioningControlPanel.Services.Safety;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class GameWindowTests
{
    private static bool HasStaticHandlerFor(Type owner, string eventName, object target)
    {
        var field = owner.GetField(eventName, BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(field);
        var del = (Delegate?)field!.GetValue(null);
        return del != null && del.GetInvocationList().Any(d => ReferenceEquals(d.Target, target));
    }

    /// <summary>WPF CaucusHostService.cs:285 (DtrhModContent.BuildInitPayload): Classic race init carries
    /// non-null modContent with /__mod__/ URLs when a creator mod ships resources/dtrh content, null without
    /// one or on a built-in mod, and degrades safely to null if the provider throws.</summary>
    [Fact]
    public void ClassicRace_ModContent_ReachesInitAndServerAndNullWithoutCreatorMod() => RunRace("rt.original.03", (_, _, _) =>
    {
        var mod = Directory.CreateTempSubdirectory("race-modcontent-").FullName;
        var dtrh = Path.Combine(mod, "resources", "dtrh");
        Directory.CreateDirectory(Path.Combine(dtrh, "audio"));
        Directory.CreateDirectory(Path.Combine(dtrh, "barks"));
        Directory.CreateDirectory(Path.Combine(dtrh, "portrait"));
        Directory.CreateDirectory(Path.Combine(dtrh, "images"));
        File.WriteAllText(Path.Combine(dtrh, "dtrh.json"),
            "{\"tintA\":\"#FF8000\",\"tintB\":\"#102030\",\"driftMode\":\"mix\",\"drone\":\"audio/drone.mp3\"}");
        File.WriteAllBytes(Path.Combine(dtrh, "audio", "drone.mp3"), new byte[] { 1, 2 });
        File.WriteAllBytes(Path.Combine(dtrh, "barks", "fall_drift_001.mp3"), new byte[] { 1, 2 });
        File.WriteAllBytes(Path.Combine(dtrh, "portrait", "default.png"), new byte[] { 1, 2 });
        File.WriteAllBytes(Path.Combine(dtrh, "portrait", "happy.png"), new byte[] { 1, 2 });
        File.WriteAllBytes(Path.Combine(dtrh, "images", "pic.png"), new byte[] { 1, 2 });
        File.WriteAllText(Path.Combine(mod, "secret.json"), "{}");

        using var snapshot = new CoreModsSnapshot();
        GameWindow? w = null;
        try
        {
            // No active creator mod -> null modContent.
            CoreMods.ActiveModPackageProvider = () => null;
            w = GameWindow.Launch("raceclassic")!;
            Assert.Equal(JTokenType.Null, JObject.FromObject(w.RaceInitMessage())["modContent"]!.Type);

            // Built-in mod (no InstalledPath) -> null modContent.
            CoreMods.ActiveModPackageProvider = () => new ModPackage(
                new ModManifest { Id = "builtin-sissyhypno", Name = "Default" }, "", isBuiltIn: true);
            Assert.Equal(JTokenType.Null, JObject.FromObject(w.RaceInitMessage())["modContent"]!.Type);

            // Throwing provider -> degrades safely to null.
            CoreMods.ActiveModPackageProvider = () => throw new InvalidOperationException("provider failure");
            Assert.Equal(JTokenType.Null, JObject.FromObject(w.RaceInitMessage())["modContent"]!.Type);

            // Active creator mod -> non-null modContent matching WPF DtrhModContent.BuildInitPayload.
            var package = new ModPackage(new ModManifest
            {
                Id = "creator-race",
                Name = "Circe",
                Identity = new ModIdentity { CompanionName = "Circe" },
            }, mod, isBuiltIn: false);
            CoreMods.ActiveModPackageProvider = () => package;

            var sent = new List<JObject>();
            w.Posted += json => sent.Add(JObject.Parse(json));
            w.HandleMessage("{\"type\":\"ready\"}");

            var init = sent.Single(o => (string?)o["type"] == "init");
            var mc = Assert.IsType<JObject>(init["modContent"]);
            Assert.Equal("creator-race", (string?)mc["id"]);
            Assert.Equal("CIRCE", (string?)mc["companion"]);
            Assert.Equal("255,128,0", (string?)mc["tint"]!["a"]);
            Assert.Equal("16,32,48", (string?)mc["tint"]!["b"]);
            Assert.Equal("/__mod__/audio/drone.mp3", (string?)mc["droneUrl"]);
            Assert.Equal("mix", (string?)mc["drift"]!["mode"]);
            var clip = (string)mc["drift"]!["pools"]!["drift"]![0]!["url"]!;
            Assert.Equal("/__mod__/barks/fall_drift_001.mp3", clip);
            var portraitDefault = (string)mc["portrait"]!["defaultUrl"]!;
            var portraitHappy = (string)mc["portrait"]!["emotes"]!["happy"]!;
            Assert.Equal("/__mod__/portrait/default.png", portraitDefault);
            Assert.Equal("/__mod__/portrait/happy.png", portraitHappy);

            var server = GameWindow.Server();
            Assert.Equal(Path.Combine(dtrh, "audio", "drone.mp3"), server.ResolveFile((string)mc["droneUrl"]!));
            Assert.Equal(Path.Combine(dtrh, "barks", "fall_drift_001.mp3"), server.ResolveFile(clip));
            Assert.Equal(Path.Combine(dtrh, "portrait", "default.png"), server.ResolveFile(portraitDefault));
            Assert.Equal(Path.Combine(dtrh, "portrait", "happy.png"), server.ResolveFile(portraitHappy));
            Assert.Null(server.ResolveFile("/__mod__/../../secret.json"));

            w.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.False(w.RaceWatchRunning);
            Assert.False(w.RaceExitWatchdogArmed);
            Assert.False(HasStaticHandlerFor(typeof(PrizeGrants), nameof(PrizeGrants.GrantsChanged), w));
            Assert.False(HasStaticHandlerFor(typeof(DtrhLoomStore), nameof(DtrhLoomStore.Changed), w));
        }
        finally
        {
            w?.Close();
            Directory.Delete(mod, true);
        }
    });

    /// <summary>WPF CaucusHostService.cs:112 (PostKeptEscape) + PanicPolicy.GameClaimsEscapeAsPause:
    /// first Escape posts kept-escape and returns focus to the page; second Escape within 2 s triggers
    /// panic cleanly, stops track audio immediately, settles via exit/exit-done, and tears down all timers
    /// and static event handlers with no leaks.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ClassicRace_KeptEscapeLadder_FirstPausesSecondPanicsCleanly(bool overrideAll) => Run((shell, launcher) =>
    {
        var settings = CoreSettings.Current;
        var (oldKey, oldEnabled, oldOverride) = (settings.PanicKey, settings.PanicKeyEnabled, settings.PanicOverridesAll);
        var (oldOwns, oldAssets) = (RacingAccess.IsGrantedProvider, CorePaths.EffectiveAssetsProvider);
        var lib = Directory.CreateTempSubdirectory("race-escape-lib-").FullName;
        GameWindow? w = null;
        try
        {
            (settings.PanicKey, settings.PanicKeyEnabled, settings.PanicOverridesAll) = ("Escape", true, overrideAll);
            RacingAccess.IsGrantedProvider = id => id == "rt.original.03";
            CorePaths.EffectiveAssetsProvider = () => lib;
            launcher.Hide();
            var shellClosed = false;
            shell.Closed += (_, _) => shellClosed = true;

            WithTrackFiles((_, _) => Tone(1), files =>
            {
                var player = new FakeTrackPlayer();
                w = GameWindow.Launch("raceclassic")!;
                w.Web.Focusable = true;
                w.RaceNewPlayer = () => player;
                w.RacePickFile = () => Task.FromResult<string?>(files[0]);
                w.Activate();
                Dispatcher.UIThread.RunJobs();
                Assert.True(w.IsActive);

                w.HandleMessage("{\"type\":\"ready\"}");
                Assert.True(w.KeptEscapeReady);
                Assert.True(w.RaceWatchRunning);
                Assert.True(HasStaticHandlerFor(typeof(PrizeGrants), nameof(PrizeGrants.GrantsChanged), w));
                Assert.True(HasStaticHandlerFor(typeof(DtrhLoomStore), nameof(DtrhLoomStore.Changed), w));

                // Start a local track so we can verify panic stops it immediately.
                w.HandleMessage("{\"type\":\"track-pick\"}");
                Settle(w);
                w.HandleMessage("{\"type\":\"track-play\"}");
                w.HandleMessage("{\"type\":\"run-started\"}");
                Assert.True(player.IsPlaying);
                Assert.True(w.RaceTrackClockRunning);

                // Move focus off Web so we verify PostKeptEscape returns focus to the page.
                MoveFocusOffWeb(w, w.Web);
                Assert.False(w.Web.IsFocused);

                var sent = new List<JObject>();
                w.Posted += json => sent.Add(JObject.Parse(json));
                long panicBefore = PanicAftermath.PanicCount;
                var t0 = DateTime.Now;

                // First Escape: kept as pause, no panic, focus returned to page, track still controlled by page.
                shell.HandlePanicKeyPress(t0);
                Assert.True(w.IsVisible);
                Assert.True(w.KeptEscapeReady);
                Assert.Equal(panicBefore, PanicAftermath.PanicCount);
                Assert.Equal("kept-escape", (string?)Assert.Single(sent)["type"]);
                Assert.True(w.Web.IsFocused);
                Assert.True(player.IsPlaying);

                // Second Escape inside 2 s: full panic, track stopped immediately, exit-request posted, app stays up.
                sent.Clear();
                shell.HandlePanicKeyPress(t0.AddSeconds(1));
                Assert.True(PanicAftermath.PanicCount > panicBefore);
                Assert.False(player.IsPlaying);
                Assert.False(w.RaceTrackClockRunning);
                Assert.False(w.KeptEscapeReady);
                Assert.True(w.RaceExitWatchdogArmed);
                Assert.Equal("exit-request", (string?)Assert.Single(sent)["type"]);
                Assert.Equal(0, shell.PanicPressCountForTest);
                Assert.False(shellClosed);

                // Page replies exit then exit-done: closes cleanly with no lingering timers or handlers.
                sent.Clear();
                w.HandleMessage("{\"type\":\"exit\"}");
                Assert.True(w.RaceExitWatchdogArmed);
                w.HandleMessage("{\"type\":\"exit-done\"}");
                Dispatcher.UIThread.RunJobs();

                Assert.False(w.IsVisible);
                Assert.False(GameWindow.IsAnyOpen());
                Assert.False(w.RaceWatchRunning);
                Assert.False(w.RaceExitWatchdogArmed);
                Assert.False(w.RaceTrackClockRunning);
                Assert.True(player.Disposed);
                Assert.False(HasStaticHandlerFor(typeof(PrizeGrants), nameof(PrizeGrants.GrantsChanged), w));
                Assert.False(HasStaticHandlerFor(typeof(DtrhLoomStore), nameof(DtrhLoomStore.Changed), w));

                // Raising grants change after close does nothing.
                PrizeGrants.RaiseGrantsChanged();
                Dispatcher.UIThread.RunJobs();
                Assert.Empty(sent);
            });
        }
        finally
        {
            w?.Close();
            (RacingAccess.IsGrantedProvider, CorePaths.EffectiveAssetsProvider) = (oldOwns, oldAssets);
            (settings.PanicKey, settings.PanicKeyEnabled, settings.PanicOverridesAll) = (oldKey, oldEnabled, oldOverride);
            Directory.Delete(lib, true);
        }
    });

    /// <summary>Safety non-bypass guarantees on Classic race: booting page, hung settling page on third Escape,
    /// non-Escape panic key, running engine, and open lock card all panic/dismiss without hanging or keeping Escape.</summary>
    [Fact]
    public void ClassicRace_EscapeLadder_NeverBypassesPanicGuarantees() => Run((shell, launcher) =>
    {
        var settings = CoreSettings.Current;
        var (oldKey, oldEnabled, oldOverride) = (settings.PanicKey, settings.PanicKeyEnabled, settings.PanicOverridesAll);
        var (oldOwns, oldAssets) = (RacingAccess.IsGrantedProvider, CorePaths.EffectiveAssetsProvider);
        var lib = Directory.CreateTempSubdirectory("race-escape-safety-").FullName;
        try
        {
            RacingAccess.IsGrantedProvider = id => id == "rt.original.03";
            CorePaths.EffectiveAssetsProvider = () => lib;
            launcher.Hide();
            var shellClosed = false;
            shell.Closed += (_, _) => shellClosed = true;
            var t = DateTime.Now;

            // 1. Booting page (not ready): first Escape closes immediately, never posts kept-escape or exit-request.
            (settings.PanicKey, settings.PanicKeyEnabled, settings.PanicOverridesAll) = ("Escape", true, true);
            var booting = GameWindow.Launch("raceclassic")!;
            booting.Activate();
            Dispatcher.UIThread.RunJobs();
            var sent = new List<JObject>();
            booting.Posted += json => sent.Add(JObject.Parse(json));
            Assert.False(booting.KeptEscapeReady);
            shell.HandlePanicKeyPress(t);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(sent);
            Assert.False(booting.IsVisible);
            Assert.False(GameWindow.IsAnyOpen());
            Assert.False(booting.RaceWatchRunning);
            Assert.False(booting.RaceExitWatchdogArmed);
            Assert.False(HasStaticHandlerFor(typeof(PrizeGrants), nameof(PrizeGrants.GrantsChanged), booting));

            // 2. Hung page after second Escape: third Escape forces immediate close without waiting 1200 ms.
            t = t.AddSeconds(5);
            var hung = GameWindow.Launch("raceclassic")!;
            hung.Activate();
            Dispatcher.UIThread.RunJobs();
            hung.HandleMessage("{\"type\":\"ready\"}");
            sent.Clear();
            hung.Posted += json => sent.Add(JObject.Parse(json));
            shell.HandlePanicKeyPress(t);
            Assert.Equal("kept-escape", (string?)Assert.Single(sent)["type"]);
            shell.HandlePanicKeyPress(t.AddSeconds(0.5));
            Assert.Equal("exit-request", (string?)sent.Last()["type"]);
            Assert.True(hung.IsVisible);
            Assert.True(hung.RaceExitWatchdogArmed);
            shell.HandlePanicKeyPress(t.AddSeconds(1.0));
            Dispatcher.UIThread.RunJobs();
            Assert.False(hung.IsVisible);
            Assert.False(GameWindow.IsAnyOpen());
            Assert.False(hung.RaceWatchRunning);
            Assert.False(hung.RaceExitWatchdogArmed);
            Assert.False(HasStaticHandlerFor(typeof(PrizeGrants), nameof(PrizeGrants.GrantsChanged), hung));
            Assert.False(HasStaticHandlerFor(typeof(DtrhLoomStore), nameof(DtrhLoomStore.Changed), hung));
            Assert.False(shellClosed);

            // 3. Rebound panic key (F8): first press panics immediately (never kept-escape).
            t = t.AddSeconds(5);
            settings.PanicKey = "F8";
            var rebound = GameWindow.Launch("raceclassic")!;
            rebound.Activate();
            Dispatcher.UIThread.RunJobs();
            rebound.HandleMessage("{\"type\":\"ready\"}");
            sent.Clear();
            rebound.Posted += json => sent.Add(JObject.Parse(json));
            shell.HandlePanicKeyPress(t);
            Assert.Equal("exit-request", (string?)Assert.Single(sent)["type"]);
            rebound.HandleMessage("{\"type\":\"exit-done\"}");
            Assert.False(rebound.IsVisible);

            // 4. Open lock card over Classic race: first Escape dismisses the lock card, never posts kept-escape.
            t = t.AddSeconds(5);
            settings.PanicKey = "Escape";
            var withCard = GameWindow.Launch("raceclassic")!;
            withCard.Activate();
            Dispatcher.UIThread.RunJobs();
            withCard.HandleMessage("{\"type\":\"ready\"}");
            sent.Clear();
            withCard.Posted += json => sent.Add(JObject.Parse(json));
            LockCardWindow.ShowOnAllMonitors("good girl", 1, strictMode: true);
            Assert.True(LockCardWindow.IsAnyOpen());
            shell.HandlePanicKeyPress(t);
            Assert.False(LockCardWindow.IsAnyOpen());
            Assert.Empty(sent);
            Assert.True(withCard.IsVisible);
            withCard.Close();

            // 5. Running engine: first Escape panics immediately, stops engine and requests exit.
            t = t.AddSeconds(5);
            var withEngine = GameWindow.Launch("raceclassic")!;
            withEngine.Activate();
            Dispatcher.UIThread.RunJobs();
            withEngine.HandleMessage("{\"type\":\"ready\"}");
            sent.Clear();
            withEngine.Posted += json => sent.Add(JObject.Parse(json));
            shell.StartEngine();
            Assert.True(CoreEngine.IsRunning);
            shell.HandlePanicKeyPress(t);
            Assert.False(CoreEngine.IsRunning);
            Assert.Equal("exit-request", (string?)Assert.Single(sent)["type"]);
            withEngine.HandleMessage("{\"type\":\"exit-done\"}");
            Assert.False(withEngine.IsVisible);
            Assert.False(withEngine.RaceExitWatchdogArmed);
            Assert.False(withEngine.RaceWatchRunning);
        }
        finally
        {
            LockCardWindow.ForceCloseAll();
            CoreEngine.Stop();
            GameWindow.CloseAllForPanic();
            (RacingAccess.IsGrantedProvider, CorePaths.EffectiveAssetsProvider) = (oldOwns, oldAssets);
            (settings.PanicKey, settings.PanicKeyEnabled, settings.PanicOverridesAll) = (oldKey, oldEnabled, oldOverride);
            Directory.Delete(lib, true);
        }
    });
}
