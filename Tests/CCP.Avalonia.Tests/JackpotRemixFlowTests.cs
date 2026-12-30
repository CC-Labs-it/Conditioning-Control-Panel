using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Remix;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Haptics.Core;
using Xunit;

namespace CCP.Avalonia.Tests;

public class JackpotRemixFlowTests
{
    [Fact]
    public Task OwnedToggleAndCachedRemixReachAnimatedFlashAndCleanUp() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var cache = new FlashLuminanceCacheIsolation();
        var s = CoreSettings.Current;
        var old = (s.JackpotRemixEnabled, s.MotionLevel, s.FlashClickable, s.CorruptionMode, s.HydraLimit, s.FlashStayUntilPopped, s.GlobalTargetMonitor);
        var own = PrizeOwnership.IsGranted;
        var present = FlashOverlay.Present;
        var multiply = FlashOverlay.Multiply;
        var xp = CoreProgression.AddXPProvider;
        var look = (s.FlashGlowEnabled, s.FlashMotionStyle, s.LighterEffects, s.PerformanceMode, s.AutoPerformanceMode);
        var hadLucky = s.UnlockedSkills.Contains("lucky_bimbo");
        var (rng, proc, chime) = (FlashOverlay.Rng, FlashOverlay.LuckyProc, FlashOverlay.LuckyChime);
        var (after, lead, audio, perks) = (FlashOverlay.After, FlashOverlay.VoiceLead, s.FlashAudioEnabled, s.PerkEffects);
        var dir = Directory.CreateTempSubdirectory("ccp-remix-flow-").FullName;
        var fixture = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Here())!, "..", "..", "Assets/web/dtrh/assets/bubbles/effects/spirals/sp6.gif"));
        var cached = Path.Combine(dir, "remix-fixture.gif");
        File.Copy(fixture, cached);
        var card = new FlashFeatureControl();
        var shell = new Window { Content = card };
        var announcements = 0;
        void Announced() => announcements++;
        FlashOverlay.AboutToDisplay += Announced;
        try
        {
            PrizeOwnership.IsGranted = _ => true;
            s.JackpotRemixEnabled = false;
            // The remix rides the ordinary show path: no wait for the lead, spawns at once, no voice here.
            FlashOverlay.After = (action, _) => action(); FlashOverlay.VoiceLead = () => Task.CompletedTask;
            s.FlashAudioEnabled = false; s.PerkEffects = PerkEffectsMode.Full;
            shell.Show();
            // Refresh after the ownership grant, as the purchase row does.
            shell.Close();
            card = new FlashFeatureControl(); shell = new Window { Content = card }; shell.Show();
            Assert.True(card.FindControl<Grid>("RowJackpotRemix")!.IsVisible);
            card.FindControl<CheckBox>("ChkJackpotRemix")!.IsChecked = true;
            Assert.True(s.JackpotRemixEnabled);
            s.MotionLevel = MotionLevel.Full; s.FlashClickable = true; s.CorruptionMode = true;
            s.HydraLimit = 2; s.FlashStayUntilPopped = false; s.GlobalTargetMonitor = ConditioningControlPanel.Services.UI.MonitorTarget.All;
            FlashOverlay.Present = (_, _, _) => { s.HydraLimit = 1; return true; };
            var children = 0; FlashOverlay.Multiply = (_, _, _, _) => children++;
            var payments = 0; CoreProgression.AddXPProvider = (_, _) => payments++;
            // WPF FlashService.cs:1868, 1903-1909, 2069: a remix keeps the lucky glow and the motion setting.
            (s.FlashGlowEnabled, s.FlashMotionStyle, s.LighterEffects, s.PerformanceMode, s.AutoPerformanceMode)
                = (true, FlashMotionStyle.DriftBounce, LighterEffectsMode.Off, false, false);
            if (!hadLucky) s.UnlockedSkills.Add("lucky_bimbo");
            FlashOverlay.Rng = new LuckyRandom();
            var procs = 0; FlashOverlay.LuckyProc = (_, _) => procs++; FlashOverlay.LuckyChime = _ => { };
            FlashOverlay._remix = new JackpotRemixDirector(() => new[] { cached }, () => false, () => false,
                () => s.JackpotRemixEnabled, dir, () => true, () => MotionLevel.Full, () => false,
                (_, _, _) => Task.FromResult<string?>(null), () => ulong.MaxValue, odds: 1);
            var screen = shell.Screens.All[0];
            Assert.False(await FlashOverlay.TryShowRemix(s, new[] { screen }, null, false, FlashOverlay.Generation)); Assert.True(File.Exists(cached));
            Assert.True(await FlashOverlay.TryShowRemix(s, new[] { screen, screen }, null, true, FlashOverlay.Generation));
            Assert.False(File.Exists(cached));
            Assert.Equal(1, announcements);
            var window = Assert.Single(FlashOverlay.Active).Window;
            Assert.True(window.IsRemix);
            Assert.Equal(1, payments);
            Assert.Equal(1, procs);
            Assert.True(window.GlowPadPx > 0);
            Assert.Equal(FlashMotionStyle.DriftBounce, window.MotionStyle);
            File.Copy(fixture, cached);
            FlashOverlay._remix!.Dispose();
            FlashOverlay._remix = new JackpotRemixDirector(() => new[] { cached }, () => false, () => false,
                () => s.JackpotRemixEnabled, dir, () => true, () => MotionLevel.Full, () => false,
                (_, _, _) => Task.FromResult<string?>(null), () => ulong.MaxValue, odds: 1);
            Assert.True(await FlashOverlay.TryShowRemix(s, new[] { screen, screen }, null, true, FlashOverlay.Generation));
            Assert.Single(FlashOverlay.Active); // a full cap consumes the roll without an ordinary fallback
            Assert.Equal(1, payments);
            var first = window.Picture;
            for (var i = 0; i < 30 && ReferenceEquals(first, window.Picture); i++) await Task.Delay(100);
            Assert.NotSame(first, window.Picture);
            FlashOverlay.Pop(window);
            Assert.Equal(0, children);
            FlashOverlay.CloseAll(false);
            Assert.Empty(FlashOverlay.Active);
        }
        finally
        {
            FlashOverlay.CloseAll(false); shell.Close();
            FlashOverlay.AboutToDisplay -= Announced;
            PrizeOwnership.IsGranted = own; FlashOverlay.Present = present; FlashOverlay.Multiply = multiply;
            CoreProgression.AddXPProvider = xp;
            (s.FlashGlowEnabled, s.FlashMotionStyle, s.LighterEffects, s.PerformanceMode, s.AutoPerformanceMode) = look;
            if (!hadLucky) s.UnlockedSkills.Remove("lucky_bimbo");
            (FlashOverlay.Rng, FlashOverlay.LuckyProc, FlashOverlay.LuckyChime) = (rng, proc, chime);
            (FlashOverlay.After, FlashOverlay.VoiceLead, s.FlashAudioEnabled, s.PerkEffects) = (after, lead, audio, perks);
            (s.JackpotRemixEnabled, s.MotionLevel, s.FlashClickable, s.CorruptionMode, s.HydraLimit, s.FlashStayUntilPopped, s.GlobalTargetMonitor) = old;
            Directory.Delete(dir, true);
        }
    });

    [Theory]
    [InlineData(false, true, false, 2)]
    [InlineData(false, true, true, 1)]
    [InlineData(true, true, false, 0)]
    [InlineData(false, false, false, 0)]
    public Task RemixLuminanceFollowsSuccessfulSpawns(bool suppress, bool enabled, bool refuseSecond, int expectedCount) =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            using var cache = new FlashLuminanceCacheIsolation();
            var s = CoreSettings.Current;
            var old = (s.GlobalTargetMonitor, s.FlashClickable, s.FlashStayUntilPopped, s.HydraLimit);
            var saved = (CoreHaptics.Service, FlashOverlay.SetLuminance, FlashOverlay.Present, CoreProgression.AddXPProvider);
            var flow = (FlashOverlay.After, FlashOverlay.VoiceLead, s.FlashAudioEnabled);
            var warning = typeof(FlashOverlay).GetField("_warnedUnavailable", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            var warned = (bool)warning.GetValue(null)!;
            var settings = new HapticSettings { LuminanceSyncEnabled = true, LuminanceSyncIntensity = 0.6 };
            using var haptics = new HapticService(settings);
            var calls = new List<(double Value, int Ms)>();
            var dir = Directory.CreateTempSubdirectory("ccp-remix-cues-").FullName;
            var fixture = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Here())!, "..", "..", "Assets/web/dtrh/assets/bubbles/effects/spirals/sp6.gif"));
            var path = Path.Combine(dir, "remix-fixture.gif");
            File.Copy(fixture, path);
            var host = new Window();
            try
            {
                CoreHaptics.Service = haptics;
                FlashOverlay.After = (action, _) => action(); FlashOverlay.VoiceLead = () => Task.CompletedTask;
                s.FlashAudioEnabled = false;
                FlashOverlay.SetLuminance = (value, ms) => calls.Add((value, ms));
                var (frames, _) = SpiralOverlay.Decode(path, maxFrames: 60);
                Assert.True(frames.Count > 1);
                FlashOverlay.ApplyLuminance(frames[0], "", TimeSpan.FromMilliseconds(3300));
                var expected = Assert.Single(calls).Value;
                foreach (var frame in frames) frame.Dispose();
                calls.Clear();
                settings.LuminanceSyncEnabled = enabled;
                var attempts = 0;
                FlashOverlay.Present = (_, _, _) => ++attempts != 2 || !refuseSecond;
                CoreProgression.AddXPProvider = (_, _) => { };
                (s.GlobalTargetMonitor, s.FlashClickable, s.FlashStayUntilPopped, s.HydraLimit) =
                    (ConditioningControlPanel.Services.UI.MonitorTarget.All, false, false, 20);
                FlashOverlay._remix = new JackpotRemixDirector(() => new[] { path }, () => false, () => false,
                    () => true, dir, () => true, () => MotionLevel.Full, () => false,
                    (_, _, _) => Task.FromResult<string?>(null), () => ulong.MaxValue, odds: 1);
                var screen = host.Screens.All[0];
                Assert.True(await FlashOverlay.TryShowRemix(s, new[] { screen, screen }, 2300, true, FlashOverlay.Generation, suppress));
                Assert.Equal(2, attempts);
                Assert.Equal(refuseSecond ? 1 : 2, FlashOverlay.Active.Count);
                Assert.Equal(expectedCount, calls.Count);
                Assert.All(calls, call => { Assert.Equal(expected, call.Value, 6); Assert.Equal(3300, call.Ms); });
            }
            finally
            {
                FlashOverlay.CloseAll(false);
                warning.SetValue(null, warned);
                host.Close();
                (CoreHaptics.Service, FlashOverlay.SetLuminance, FlashOverlay.Present, CoreProgression.AddXPProvider) = saved;
                (FlashOverlay.After, FlashOverlay.VoiceLead, s.FlashAudioEnabled) = flow;
                (s.GlobalTargetMonitor, s.FlashClickable, s.FlashStayUntilPopped, s.HydraLimit) = old;
                Directory.Delete(dir, true);
            }
        });

    [Fact]
    public async Task RefusedRemixSpawnRestoresUnavailableWarningState()
    {
        var field = typeof(FlashOverlay).GetField("_warnedUnavailable", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var previous = (bool)field.GetValue(null)!;
        try
        {
            field.SetValue(null, false);
            await RemixLuminanceFollowsSuccessfulSpawns(false, true, true, 1);
            Assert.False((bool)field.GetValue(null)!);
        }
        finally { field.SetValue(null, previous); }
    }

    private sealed class LuckyRandom : Random { public override double NextDouble() => 0; }

    /// <summary>WPF TryShowRemixAsync (FlashService.cs:1094-1116) hands the remix to ShowImages with GetNextSound's
    /// line, so it plays the voice, ducks, raises the tube's bubble, buzzes the decay haptic per copy (:2092) and pays
    /// the sound bonus once (8 XP, mirrors pay nothing, :2211); Perk effects Off drops the lucky gold (:1909-1914).</summary>
    [Theory]
    [InlineData(PerkEffectsMode.Full)]
    [InlineData(PerkEffectsMode.Off)]
    public Task RemixTakesTheOrdinaryShowPath(PerkEffectsMode perks) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var cache = new FlashLuminanceCacheIsolation();
        var s = CoreSettings.Current;
        var old = (s.GlobalTargetMonitor, s.FlashClickable, s.FlashStayUntilPopped, s.HydraLimit, s.FlashAudioEnabled, s.MasterVolume,
            s.AvatarMuted, s.CompanionVoiceLinesMuted, s.AudioDuckingEnabled, s.DuckingLevel, s.HydraLinkedTiming, s.PerkEffects);
        var look = (s.FlashGlowEnabled, s.FlashMotionStyle, s.LighterEffects, s.PerformanceMode, s.AutoPerformanceMode);
        var seams = (FlashOverlay.After, FlashOverlay.VoiceLead, FlashOverlay.AfterVoice, FlashOverlay.Present, FlashOverlay.FlashVoiceText,
            CoreProgression.AddXPProvider, CoreHaptics.Service, FlashOverlay.Rng, FlashOverlay.LuckyProc, FlashOverlay.LuckyChime);
        var audio = (CoreAudio.PlayStoppableProvider, CoreAudio.DuckProvider, CoreAudio.UnduckProvider, CoreAudio.DuckGenerationProvider);
        var mods = (CoreMods.ActiveModPackageProvider, CoreMods.ActiveModIdProvider);
        var hadLucky = s.UnlockedSkills.Contains("lucky_bimbo");
        var dir = Directory.CreateTempSubdirectory("ccp-remix-show-").FullName;
        var fixture = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Here())!, "..", "..", "Assets/web/dtrh/assets/bubbles/effects/spirals/sp6.gif"));
        var cached = Path.Combine(dir, "remix-fixture.gif");
        File.Copy(fixture, cached);
        var voices = Directory.CreateDirectory(Path.Combine(dir, "mod", "resources", "sounds", "flashes_audio")).FullName;
        var line = Path.Combine(voices, "good line.mp3");
        File.WriteAllText(line, "test");
        var settings = new HapticSettings { Enabled = true, FlashDisplayEnabled = true };
        settings.EnsureV2Migrated();
        settings.V2.Provider("lovense").Enabled = false;
        settings.V2.Provider("mock").Enabled = true;
        settings.V2.Rule(HapticEventKind.FlashDecay).Enabled = true;
        using var haptics = new HapticService(settings);
        var buzzes = new List<string>();
        haptics.HapticTriggered += (_, label) => buzzes.Add(label);
        var host = new Window();
        try
        {
            var played = new List<string>(); var ducks = new List<int>(); var said = new List<string>(); var xp = new List<double>();
            CoreAudio.PlayStoppableProvider = (path, _, tag, start, _) => { played.Add(tag + ":" + path); start!(TimeSpan.FromSeconds(4)); return () => { }; };
            CoreAudio.DuckProvider = n => ducks.Add(n); CoreAudio.UnduckProvider = _ => { }; CoreAudio.DuckGenerationProvider = () => 7;
            CoreMods.ActiveModIdProvider = () => "custom";
            CoreMods.ActiveModPackageProvider = () => new ModPackage(new ModManifest(), Path.Combine(dir, "mod"), false);
            FlashOverlay.After = (action, _) => action(); FlashOverlay.VoiceLead = () => Task.CompletedTask;
            FlashOverlay.AfterVoice = (_, _) => { }; FlashOverlay.Present = (_, _, _) => true;
            FlashOverlay.FlashVoiceText = said.Add;
            CoreProgression.AddXPProvider = (amount, _) => xp.Add(amount);
            CoreHaptics.Service = haptics;
            var procs = 0; FlashOverlay.LuckyProc = (_, _) => procs++; FlashOverlay.LuckyChime = _ => { };
            FlashOverlay.Rng = new LuckyRandom();
            if (!hadLucky) s.UnlockedSkills.Add("lucky_bimbo");
            (s.GlobalTargetMonitor, s.FlashClickable, s.FlashStayUntilPopped, s.HydraLimit, s.FlashAudioEnabled, s.MasterVolume,
                s.AvatarMuted, s.CompanionVoiceLinesMuted, s.AudioDuckingEnabled, s.DuckingLevel, s.HydraLinkedTiming, s.PerkEffects)
                = (ConditioningControlPanel.Services.UI.MonitorTarget.All, false, false, 20, true, 100, false, false, true, 64, true, perks);
            (s.FlashGlowEnabled, s.FlashMotionStyle, s.LighterEffects, s.PerformanceMode, s.AutoPerformanceMode)
                = (true, FlashMotionStyle.Still, LighterEffectsMode.Off, false, false);
            FlashOverlay._remix = new JackpotRemixDirector(() => new[] { cached }, () => false, () => false,
                () => true, dir, () => true, () => MotionLevel.Full, () => false,
                (_, _, _) => Task.FromResult<string?>(null), () => ulong.MaxValue, odds: 1);
            var screen = host.Screens.All[0];
            var burst = FlashOverlay.BeginBurst();
            Assert.True(await FlashOverlay.TryShowRemix(s, new[] { screen, screen }, 2000, true, burst));
            FlashOverlay.FinishBurst(burst);

            Assert.Equal(new[] { "flash-voice:" + line }, played);         // GetNextSound's line, once per remix
            Assert.Equal(new[] { 64 }, ducks);                               // ducked for the clip
            Assert.Equal(new[] { "good line" }, said);                       // the tube's speech bubble
            Assert.Equal(2, FlashOverlay.Active.Count);                      // one copy per targeted monitor
            Assert.All(FlashOverlay.Active, a => Assert.True(a.Window.IsRemix));
            Assert.Equal(2, buzzes.Count(label => label.StartsWith("Flash", StringComparison.Ordinal)));   // decay per copy
            Assert.Equal(new[] { 80.0 }, xp);                                // 8 (voice playing) x10 lucky, the mirror pays nothing
            Assert.Equal(1, procs);                                          // only the first copy rolls lucky
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();   // the clip length lands through the UI queue
            // The voice sets the lifetime: 4 s clip + 1 s (WPF :1573), not the 2 s override.
            Assert.All(FlashOverlay.Active, a => Assert.Equal(TimeSpan.FromSeconds(5), a.Window.Lifetime));
            // Perk effects Off: no lucky gold on the copy that rolled it (the 10x is paid either way).
            var lead = FlashOverlay.Active[0].Window;
            if (perks == PerkEffectsMode.Off) Assert.Equal(0, lead.GlowPadPx); else Assert.True(lead.GlowPadPx > 0);
            Assert.Equal(0, FlashOverlay.Active[1].Window.GlowPadPx);
            var shared = FlashOverlay.RemixOf((global::Avalonia.Media.Imaging.Bitmap)lead.Picture!);
            Assert.NotNull(shared);
            FlashOverlay.Active[1].Window.Close();
            Assert.False(shared!.Released);                                  // the lead still shows the shared decode
            FlashOverlay.CloseAll(false);
            Assert.True(shared.Released);
        }
        finally
        {
            FlashOverlay.CloseAll(false);
            host.Close();
            (FlashOverlay.After, FlashOverlay.VoiceLead, FlashOverlay.AfterVoice, FlashOverlay.Present, FlashOverlay.FlashVoiceText,
                CoreProgression.AddXPProvider, CoreHaptics.Service, FlashOverlay.Rng, FlashOverlay.LuckyProc, FlashOverlay.LuckyChime) = seams;
            (CoreAudio.PlayStoppableProvider, CoreAudio.DuckProvider, CoreAudio.UnduckProvider, CoreAudio.DuckGenerationProvider) = audio;
            (CoreMods.ActiveModPackageProvider, CoreMods.ActiveModIdProvider) = mods;
            if (!hadLucky) s.UnlockedSkills.Remove("lucky_bimbo");
            (s.GlobalTargetMonitor, s.FlashClickable, s.FlashStayUntilPopped, s.HydraLimit, s.FlashAudioEnabled, s.MasterVolume,
                s.AvatarMuted, s.CompanionVoiceLinesMuted, s.AudioDuckingEnabled, s.DuckingLevel, s.HydraLinkedTiming, s.PerkEffects) = old;
            (s.FlashGlowEnabled, s.FlashMotionStyle, s.LighterEffects, s.PerformanceMode, s.AutoPerformanceMode) = look;
            Directory.Delete(dir, true);
        }
    });

    [Fact]
    public void ProfileSnapshotAndRevocationRefreshTheToggle() => AvaloniaTestDispatcher.Run(() =>
    {
        var seam = PrizeOwnership.IsGranted;
        const string account = "remix-profile-test";
        var ownership = new ConditioningControlPanel.Services.Prizes.OwnershipService(() => account, null, action => action());
        var feed = new ConditioningControlPanel.Services.Prizes.PrizesFeed(() => ownership, () => account, action => action());
        ownership.OwnershipChanged += (_, _) => ConditioningControlPanel.Services.Prizes.PrizeGrants.RaiseGrantsChanged();
        var value = CoreSettings.Current.JackpotRemixEnabled;
        Window? shell = null;
        try
        {
            PrizeOwnership.IsGranted = ownership.IsGranted;
            var card = new FlashFeatureControl();
            shell = new Window { Content = card }; shell.Show();
            var row = card.FindControl<Grid>("RowJackpotRemix")!;
            var rows = (Panel)row.Parent!;
            Assert.True(rows.Children.IndexOf(card.FindControl<Grid>("RowShatter")!) < rows.Children.IndexOf(row));
            Assert.False(row.IsVisible);
            feed.Apply(account, account, new PrizesBlock { Revision = 1, Grants = new() { PrizeOwnership.JackpotRemix } }, "profile");
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.True(row.IsVisible);
            card.FindControl<CheckBox>("ChkJackpotRemix")!.IsChecked = true;
            Assert.True(CoreSettings.Current.JackpotRemixEnabled);
            feed.Apply(account, account, new PrizesBlock { Revision = 2, Grants = new() }, "profile");
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.False(row.IsVisible);
            Assert.True(CoreSettings.Current.JackpotRemixEnabled);
        }
        finally
        {
            shell?.Close();
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            PrizeOwnership.IsGranted = seam;
            CoreSettings.Current.JackpotRemixEnabled = value;
        }
    });

    [Fact]
    public void ProfileTestLeavesSharedOwnershipAndFeedIntact() => AvaloniaTestDispatcher.Run(() =>
    {
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var service = (ConditioningControlPanel.Services.Prizes.OwnershipService)typeof(PrizeOwnership)
            .GetField("Service", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        var feed = PrizeOwnership.Feed;
        var fields = new[] { "_grants", "_heldAccountId", "_revision" }.Select(name => service.GetType().GetField(name, flags)!).ToArray();
        var values = fields.Select(field => field.GetValue(service)).ToArray();
        var feedAccount = feed.GetType().GetField("_accountId", flags)!;
        var previousFeedAccount = feedAccount.GetValue(feed);
        var gate = service.GetType().GetField("_gate", flags)!.GetValue(service)!;
        var feedGate = feed.GetType().GetField("_gate", flags)!.GetValue(feed)!;
        var account = CoreAccount.UnifiedUserId;
        try
        {
            CoreAccount.UnifiedUserId = "sentinel";
            feed.NoteAccount("sentinel");
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            service.ApplySnapshot("sentinel", 71, new[] { PrizeOwnership.FlashPendulum });
            ProfileSnapshotAndRevocationRefreshTheToggle();
            Assert.Equal("sentinel", CoreAccount.UnifiedUserId);
            Assert.Equal(71, service.Revision);
            Assert.True(service.IsGranted(PrizeOwnership.FlashPendulum));
            Assert.Equal("sentinel", feedAccount.GetValue(feed));
        }
        finally
        {
            lock (gate) for (var j = 0; j < fields.Length; j++) fields[j].SetValue(service, values[j]);
            lock (feedGate) feedAccount.SetValue(feed, previousFeedAccount);
            CoreAccount.UnifiedUserId = account;
        }
    });

    [Fact]
    public void StartingAndStoppingScheduleStartsAndDisposesDirector() => AvaloniaTestDispatcher.Run(() =>
    {
        var wasRunning = CoreFlash.IsRunning;
        var (start, stop, show, ambient, busy) = (CoreFlash.StartProvider, CoreFlash.StopProvider, CoreFlash.ShowProvider, CoreFlash.AmbientShowProvider, CoreFlash.IsBusyProvider);
        try
        {
            CoreFlash.Stop();
            FlashOverlay.SeedCore(() => null, () => { });
            CoreFlash.Start();
            Assert.NotNull(FlashOverlay._remix);
            CoreFlash.Stop();
            Assert.Null(FlashOverlay._remix);
        }
        finally
        {
            CoreFlash.Stop();
            (CoreFlash.StartProvider, CoreFlash.StopProvider, CoreFlash.ShowProvider, CoreFlash.AmbientShowProvider, CoreFlash.IsBusyProvider) = (start, stop, show, ambient, busy);
            if (wasRunning) CoreFlash.Start();
        }
    });

    /// <summary>WPF TryShowRemixAsync -> LoadImageAsync (FlashService.cs:1084, :1201-1290): a remix decodes with the
    /// flash rules, not the spiral ones. A 121-frame 500 px loop of 20 and 40 ms frames keeps 31 frames inside the
    /// 30 MB budget (every 4th) and shares the whole loop's 4020 ms among them, so it plays at its own speed, where
    /// the spiral decode kept up to 60 and timed them off the first frame alone.</summary>
    [Fact]
    public Task ARemixDecodesWithTheFlashFrameRules() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var fixture = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Here())!, "..", "..", "Assets/web/dtrh/assets/bubbles/effects/spirals/sp1.gif"));
        var (frames, delay) = FlashOverlay.DecodeRemix(fixture, new AppSettings { ImageScale = 100 });
        try
        {
            Assert.Equal(31, frames.Count);
            Assert.Equal(500, frames[0].PixelSize.Width);
            Assert.Equal(4020.0 / 31, delay.TotalMilliseconds, 3);   // all 121 delays, skipped frames included
        }
        finally { foreach (var f in frames) f.Dispose(); }
        return Task.CompletedTask;
    });

    [Fact]
    public void RemixPoolAdmitsAnimatedWebpAndExcludesStaticWebp()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-remix-webp-").FullName;
        try
        {
            var gif = Path.Combine(dir, "a.gif");
            var animWebp = Path.Combine(dir, "anim.webp");
            var stillWebp = Path.Combine(dir, "still.webp");
            var png = Path.Combine(dir, "pic.png");
            File.WriteAllBytes(gif, new byte[] { 1 });
            File.WriteAllBytes(png, new byte[] { 1 });
            var head = new byte[21];
            "RIFF"u8.CopyTo(head); "WEBPVP8X"u8.CopyTo(head.AsSpan(8));
            File.WriteAllBytes(stillWebp, head);
            var animHead = (byte[])head.Clone();
            animHead[20] = 2;
            File.WriteAllBytes(animWebp, animHead);

            Assert.True(FlashOverlay.IsRemixLoopSource(gif));
            Assert.True(FlashOverlay.IsRemixLoopSource(animWebp));
            Assert.False(FlashOverlay.IsRemixLoopSource(stillWebp));
            Assert.False(FlashOverlay.IsRemixLoopSource(png));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public Task TryShowRemixRunsPoolScanOffUiThreadAndRetiresCleanly() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var dir = Directory.CreateTempSubdirectory("ccp-remix-offui-").FullName;
        var fixture = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Here())!, "..", "..", "Assets/web/dtrh/assets/bubbles/effects/spirals/sp6.gif"));
        var cached = Path.Combine(dir, "remix-fixture.gif");
        File.Copy(fixture, cached);
        var host = new Window();
        var s = CoreSettings.Current;
        var oldDirector = FlashOverlay._remix;
        try
        {
            int uiThread = Environment.CurrentManagedThreadId;
            int poolThread = -1;
            var screen = host.Screens.All[0];
            FlashOverlay._remix = new JackpotRemixDirector(
                () => { poolThread = Environment.CurrentManagedThreadId; return new[] { cached }; },
                () => false, () => false, () => true, dir, () => true, () => MotionLevel.Full, () => false,
                (_, _, _) => Task.FromResult<string?>(null), () => ulong.MaxValue, odds: 1);

            // Generation mismatch (cancelled/retired before landing) discards the popped remix without showing.
            var staleGeneration = FlashOverlay.BeginBurst();
            FlashOverlay.FinishBurst(staleGeneration);
            var nextGeneration = FlashOverlay.BeginBurst();
            Assert.True(await FlashOverlay.TryShowRemix(s, new[] { screen }, null, true, staleGeneration));
            FlashOverlay.FinishBurst(nextGeneration);

            Assert.NotEqual(-1, poolThread);
            Assert.NotEqual(uiThread, poolThread);
            Assert.Empty(FlashOverlay.Active);
            Assert.False(File.Exists(cached));
        }
        finally
        {
            FlashOverlay.CloseAll(false);
            FlashOverlay._remix = oldDirector;
            host.Close();
            Directory.Delete(dir, true);
        }
    });

    private static string Here([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;
}
