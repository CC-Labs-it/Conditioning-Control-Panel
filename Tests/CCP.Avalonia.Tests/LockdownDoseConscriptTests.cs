using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Bark;
using ConditioningControlPanel.Services.Haptics;
using ConditioningControlPanel.Services.Possession;
using ConditioningControlPanel.Services.Safety;
using Xunit;
using AvApp = global::ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>The Dose keeper's feature half (WPF LockdownDoseKeeper.cs:217-515): an empty lockdown picks
/// features, names them, and gives every borrowed one back, also after a kill, a failed save or a session.</summary>
public class LockdownDoseConscriptTests
{
    private sealed class Rig : IDisposable
    {
        private readonly Func<SettingsService?>? _oldProvider = CoreSettings.ServiceProvider;
        private readonly Func<string>? _oldAssets = CorePaths.EffectiveAssetsProvider;
        private readonly (LockdownService?, SessionRunner?, BarkEngine?) _old = (LockdownService.Current, AvApp.Sessions, BarkHead.Engine);
        private readonly string _dir = Directory.CreateTempSubdirectory("ccp-dose-").FullName;
        public readonly SettingsService Service;
        public readonly LockdownService Lockdown = new();
        public readonly SessionRunner Sessions;
        public readonly MainShellWindow Shell;
        public readonly List<string> Barks = new();
        public int Starved;

        public AppSettings S => Service.Current;
        public string SettingsPath => Path.Combine(_dir, "settings.json");
        public static string Record => Path.Combine(CorePaths.UserData, LockdownDoseRecovery.FileName);
        public List<string> On => LockdownDoseRules.KeysOn(S);

        public List<string> OnDisk()
        {
            var probe = new SettingsService(SettingsPath);
            probe.SealForReset();
            return LockdownDoseRules.KeysOn(probe.Current);
        }

        public Rig(params string[] on)
        {
            File.Delete(Record);
            Service = new SettingsService(SettingsPath) { SaveDebounceDueTimeMilliseconds = 600_000 };
            CoreSettings.ServiceProvider = () => Service;
            CorePaths.EffectiveAssetsProvider = () => _dir;
            S.LockdownDoseKeeperEnabled = S.LockdownTripwiresEnabled = S.AvatarEnabled = true;
            S.AudioOnlySession = S.PopQuizEnabled = S.AutonomyModeEnabled = S.LockdownPossessionEnabled = false;
            S.BarkChatSuppressionMs = 0;
            S.CornerGifOverlays.Clear();
            Sessions = AvApp.Sessions = new SessionRunner(new SessionLogService());
            LockdownService.Current = Lockdown;
            Lockdown.EscapeAttempted += a => { if (a.Kind == EscapeKinds.Starve) Starved++; };
            var bark = new BarkEngine(() => new BarkRuleSet(new[] { new BarkRule { Id = "dose_test", CooldownMs = 0, Repeatable = true,
                Trigger = PossessionBarkTriggers.Conscript, VariantPool = new() { new BarkVariant("{features}|{round}|{engine}") } } }))
                { Speak = line => Barks.Add(line.Text) };
            Shell = new MainShellWindow();
            Shell.Show();
            BarkHead.Engine = bark;
            bark.Start();
            SetAll(on);
        }

        public void SetAll(params string[] on)
        {
            foreach (var f in LockdownDoseRules.Catalog) Shell.SetWallFeature(f.Key, on.Contains(f.Key));
        }

        /// <summary>Only the test steps the keeper: no kickoff and no countdown second of its own.</summary>
        public void Activate()
        {
            Lockdown.Activate(TimeSpan.FromMinutes(20));
            const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            (typeof(MainShellWindow).GetField("_doseEngineKickoff", F)!.GetValue(Shell) as DispatcherTimer)?.Stop();
            (typeof(LockdownService).GetField("_countdownTimer", F)!.GetValue(Lockdown) as System.Threading.Timer)?.Dispose();
        }

        public void Tick(int times = 1)
        {
            for (var i = 0; i < times; i++) Shell.EnforceLockdownDoseEngine(atActivation: false);
            Dispatcher.UIThread.RunJobs();
        }

        public void Dispose()
        {
            try
            {
                Service.UnsealAfterFailedReset();
                Sessions.Stop();
                Lockdown.Deactivate();
                Lockdown.Dispose();
                MainShellWindow.StopEngine();
                PanicAftermath.EndQuiet();
                Shell.RequestExit();
                Dispatcher.UIThread.RunJobs();
            }
            finally
            {
                (LockdownService.Current, AvApp.Sessions, BarkHead.Engine) = _old;
                Service.SealForReset();
                CoreSettings.ServiceProvider = _oldProvider;
                CorePaths.EffectiveAssetsProvider = _oldAssets;
                if (Directory.Exists(Record)) Directory.Delete(Record);
                File.Delete(Record);
                Directory.Delete(_dir, recursive: true);
            }
        }
    }

    private static Task Run(Action body) => AvaloniaTestDispatcher.RunAsync(() => { body(); return Task.CompletedTask; });

    [Fact]
    public Task AnEmptyLockdownPicksTwoNamesThemStartsTheEngineAndGivesItAllBack() => Run(() =>
    {
        using var rig = new Rig();
        rig.Activate();
        rig.Shell.EnforceLockdownDoseEngine(atActivation: true);
        Assert.True(CoreEngine.IsRunning);
        var on = rig.On;
        Assert.Equal(2, on.Count);
        Assert.All(on, k => Assert.Equal(0, LockdownDoseRules.Catalog.Single(f => f.Key == k).Tier));
        Assert.True(File.Exists(Rig.Record));
        var bark = Assert.Single(rig.Barks);
        Assert.EndsWith("|1|1", bark);
        Assert.Contains(" and ", bark);
        Assert.All(on, k => Assert.Contains(LockdownDoseRules.Catalog.Single(f => f.Key == k).Name, bark));
        Assert.Equal(0, rig.Starved);   // it was empty from the start: no escape attempt

        rig.Lockdown.Deactivate();
        Assert.False(CoreEngine.IsRunning);
        Assert.Empty(rig.On);
        Assert.False(File.Exists(Rig.Record));
        Assert.Empty(LockdownDoseRules.KeysOn(new SettingsService(rig.SettingsPath).Current));   // on disk too, before any debounce
    });

    [Fact]
    public Task StarvingALockdownTripsOnceAndRefillsSoonerWithMoreTheUsersOwnFirst() => Run(() =>
    {
        using var rig = new Rig("bubbles");
        rig.Shell.StartEngine();
        rig.Activate();
        rig.Tick();
        for (var round = 1; round <= 3; round++)
        {
            rig.SetAll();
            rig.Tick(LockdownDoseRules.DoseGraceFor(round - 1) - 1);
            Assert.Empty(rig.On);
            Assert.Equal(round, rig.Starved);
            rig.Tick();
            Assert.Equal(round + 1, rig.On.Count);
            Assert.Contains("bubbles", rig.On);
            Assert.EndsWith($"|{round}|0", rig.Barks[^1]);
            rig.Tick();   // the keeper sees the dose before it goes empty again
        }
        rig.Lockdown.Deactivate();
        Assert.Equal(new[] { "bubbles" }, rig.On);
        Assert.True(CoreEngine.IsRunning);   // it ran before the lockdown
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task APanicHoldsThePicksUntilTheUsersOwnStart(bool engineRunning) => Run(() =>
    {
        using var rig = new Rig("flash");
        rig.Activate();
        rig.Shell.EnforceLockdownDoseEngine(atActivation: true);
        Assert.True(CoreEngine.IsRunning);
        rig.Barks.Clear();
        if (!engineRunning) MainShellWindow.StopEngine();
        PanicAftermath.ArmQuiet();
        rig.SetAll();
        rig.Shell.EnforceLockdownDoseEngine(atActivation: true);
        rig.Tick(10);
        Assert.Empty(rig.On);
        Assert.Empty(rig.Barks);
        Assert.Equal(0, rig.Starved);
        Assert.Equal(engineRunning, CoreEngine.IsRunning);
        Assert.False(File.Exists(Rig.Record));

        PanicAftermath.EndQuiet();
        rig.Tick(LockdownDoseRules.DoseGraceFor(0));
        Assert.Equal(2, rig.On.Count);
        Assert.Equal(0, rig.Starved);   // switched off under the panic: never an escape attempt
    });

    [Fact]
    public Task AKilledLockdownGivesOnlyTheBorrowedFeaturesBackAtTheNextLaunch() => Run(() =>
    {
        using var rig = new Rig("bubbles");
        rig.Activate();
        rig.SetAll();
        rig.Shell.EnforceLockdownDoseEngine(atActivation: true);
        Assert.Equal(2, rig.On.Count);
        rig.Service.SaveImmediate(suppressCloudBackup: true);   // the borrowed flags are on disk when the process dies

        var next = new SettingsService(rig.SettingsPath);
        Assert.Equal(2, LockdownDoseRules.KeysOn(next.Current).Count);
        CoreSettings.ServiceProvider = () => next;
        LockdownDoseRecovery.RecoverIfNeeded();
        Assert.Equal(new[] { "bubbles" }, LockdownDoseRules.KeysOn(next.Current));   // the user's own stays
        Assert.False(File.Exists(Rig.Record));
        next.SealForReset();
        CoreSettings.ServiceProvider = () => rig.Service;
    });

    [Fact]
    public Task NothingIsBorrowedWhenTheRecordCannotBeWritten() => Run(() =>
    {
        using var rig = new Rig();
        rig.Activate();
        Directory.CreateDirectory(Rig.Record);   // a folder in the way: the rename fails
        rig.Shell.EnforceLockdownDoseEngine(atActivation: true);
        Assert.Empty(rig.On);
        Assert.False(CoreEngine.IsRunning);
        Assert.Empty(rig.Barks);
        Assert.False(File.Exists(Rig.Record + ".tmp"));
        Directory.Delete(Rig.Record);
        rig.Tick(LockdownDoseRules.EngineGraceSeconds);
        Assert.Equal(2, rig.On.Count);
    });

    [Fact]
    public Task AFailedSaveKeepsTheRecordAndTheNextLockdownBorrowsNothingOverIt() => Run(() =>
    {
        using var rig = new Rig();
        rig.Activate();
        rig.Shell.EnforceLockdownDoseEngine(atActivation: true);
        rig.Service.SaveImmediate(suppressCloudBackup: true);
        var record = File.ReadAllText(Rig.Record);
        rig.Service.SealForReset();   // every save fails from here
        rig.Lockdown.Deactivate();
        Assert.Empty(rig.On);
        Assert.Equal(record, File.ReadAllText(Rig.Record));

        rig.Activate();
        rig.Shell.EnforceLockdownDoseEngine(atActivation: true);
        Assert.Empty(rig.On);
        Assert.Equal(record, File.ReadAllText(Rig.Record));
        rig.Lockdown.Deactivate();

        rig.Service.UnsealAfterFailedReset();
        rig.Activate();
        Assert.False(File.Exists(Rig.Record));
        rig.Shell.EnforceLockdownDoseEngine(atActivation: true);
        Assert.Equal(2, rig.On.Count);
    });

    [Fact]
    public Task ALockdownThatEndsInsideASessionGivesBackAfterTheSessionsOwnRestore() => Run(() =>
    {
        using var rig = new Rig();
        rig.Activate();
        rig.Shell.EnforceLockdownDoseEngine(atActivation: true);
        rig.Sessions.Start(new Session { Id = "dose", DurationMinutes = 30 });   // its snapshot holds the borrowed features
        rig.Lockdown.Deactivate();
        Assert.True(File.Exists(Rig.Record));   // still owed
        rig.Sessions.Stop();
        Assert.Empty(rig.On);
        Assert.False(File.Exists(Rig.Record));
    });

    [Fact]
    public Task ALockdownBegunInsideASessionOwesTheUsersFeaturesNotTheSessions() => Run(() =>
    {
        using var rig = new Rig();
        var session = new Session { Id = "dose", DurationMinutes = 30 };
        session.Settings.FlashEnabled = session.Settings.SubliminalEnabled = session.Settings.BubblesEnabled = true;
        rig.Sessions.Start(session);
        Assert.NotEmpty(rig.On);
        rig.Activate();
        rig.Tick(10);
        Assert.Empty(rig.Barks);   // the session owns the dose
        rig.Sessions.Stop();
        Assert.Empty(rig.On);
        rig.Tick(LockdownDoseRules.EngineGraceSeconds);
        Assert.Equal(1, rig.Starved);
        Assert.Equal(2, rig.On.Count);
        rig.Lockdown.Deactivate();
        Assert.Empty(rig.On);
    });

    [Theory]
    [InlineData("clip.mp4", true)]
    [InlineData("clip.ccpenh.json", false)]
    public Task MandatoryVideosComeBackOnlyWithSomethingToPlay(string file, bool picked) => Run(() =>
    {
        using var rig = new Rig("video");
        var videos = Directory.CreateDirectory(Path.Combine(CorePaths.EffectiveAssets, "videos", "category")).FullName;
        File.WriteAllText(Path.Combine(videos, file), "");
        rig.Shell.StartEngine();
        rig.Activate();
        rig.SetAll();
        rig.Shell.EnforceLockdownDoseEngine(atActivation: true);
        Assert.Equal(2, rig.On.Count);
        Assert.Equal(picked, rig.On.Contains("video"));
    });

    [Fact]
    public Task AnUnrecoveredLaunchJournalIsRecoveredNotSettledOnActivate() => Run(() =>
    {
        using var rig = new Rig("flash", "bubbles");
        rig.Service.SaveImmediate(suppressCloudBackup: true);
        File.WriteAllText(Rig.Record, "{\"Flipped\":[\"flash\"]}");

        // While saves fail, Activate must keep the unrecovered journal and refuse to arm.
        rig.Service.SealForReset();
        rig.Activate();
        rig.Shell.EnforceLockdownDoseEngine(atActivation: true);
        Assert.True(File.Exists(Rig.Record));
        Assert.False(CoreEngine.IsRunning);
        Assert.Contains("flash", rig.OnDisk());
        rig.Lockdown.Deactivate();

        // Once saves work, Activate runs RecoverIfNeeded so the borrowed feature is turned off,
        // saved, and NOT snapshotted as the user's own.
        rig.Service.UnsealAfterFailedReset();
        rig.SetAll("flash", "bubbles");
        rig.Service.SaveImmediate(suppressCloudBackup: true);
        rig.Activate();
        Assert.False(File.Exists(Rig.Record));
        Assert.Equal(new[] { "bubbles" }, rig.On);
        Assert.Equal(new[] { "bubbles" }, rig.OnDisk());

        rig.Shell.StartEngine();
        rig.SetAll();
        rig.Tick(LockdownDoseRules.DoseGraceFor(0));
        Assert.Equal(2, rig.On.Count);
        Assert.Contains("bubbles", rig.On);
        rig.Lockdown.Deactivate();
        Assert.Equal(new[] { "bubbles" }, rig.On);
    });

    [Fact]
    public Task ACorruptLaunchJournalIsKeptNeverSettledAndRefusesToArm() => Run(() =>
    {
        using var rig = new Rig();
        rig.Service.SaveImmediate(suppressCloudBackup: true);
        // Flip in memory without saving to disk: if Activate wrongly called Settle(), flash would land on disk.
        rig.S.FlashEnabled = true;
        File.WriteAllText(Rig.Record, "not-valid-json");

        rig.Activate();
        rig.Shell.EnforceLockdownDoseEngine(atActivation: true);
        Assert.False(CoreEngine.IsRunning);
        Assert.True(File.Exists(Rig.Record));
        Assert.Equal("not-valid-json", File.ReadAllText(Rig.Record));
        Assert.Empty(rig.OnDisk());
        Assert.True(rig.S.FlashEnabled);
    });

    [Fact]
    public Task ActivatingDuringASessionWithAnUnsettledRecordNeverSavesSessionOverridesAndSettlesAfter() => Run(() =>
    {
        using var rig = new Rig();
        rig.Service.SaveImmediate(suppressCloudBackup: true);
        rig.Activate();
        rig.Shell.EnforceLockdownDoseEngine(atActivation: true);
        var record = File.ReadAllText(Rig.Record);
        rig.Service.SealForReset();
        rig.Lockdown.Deactivate();
        Assert.Empty(rig.On);
        Assert.Equal(record, File.ReadAllText(Rig.Record));

        // Unseal so any mistaken TrySaveImmediate during the session would persist session overrides.
        rig.Service.UnsealAfterFailedReset();
        var session = new Session { Id = "dose-settle", DurationMinutes = 30 };
        session.Settings.FlashEnabled = session.Settings.SubliminalEnabled = session.Settings.BubblesEnabled = true;
        rig.Sessions.Start(session);
        Assert.Equal(3, rig.On.Count);
        Assert.Empty(rig.OnDisk());

        rig.Activate();
        rig.Shell.EnforceLockdownDoseEngine(atActivation: true);
        Assert.Equal(record, File.ReadAllText(Rig.Record));
        Assert.Empty(rig.OnDisk());

        // Ending the session restores the user's flags and settles the deferred record cleanly.
        rig.Sessions.Stop();
        Assert.Empty(rig.On);
        Assert.False(File.Exists(Rig.Record));
        Assert.Empty(rig.OnDisk());
        // Lockdown #2 refused to arm and stays disarmed; a subsequent Lockdown #3 arms normally.
        rig.Tick(LockdownDoseRules.EngineGraceSeconds);
        Assert.Empty(rig.On);
        rig.Lockdown.Deactivate();

        rig.Activate();
        rig.Shell.EnforceLockdownDoseEngine(atActivation: true);
        Assert.Equal(2, rig.On.Count);
    });

    [Fact]
    public Task ActivatingDuringASessionWithAnUnrecoveredLaunchJournalNeverRecoversOrSavesSessionOverrides() => Run(() =>
    {
        using var rig = new Rig();
        rig.Service.SaveImmediate(suppressCloudBackup: true);
        File.WriteAllText(Rig.Record, "{\"Flipped\":[\"flash\"]}");

        var session = new Session { Id = "dose-launch", DurationMinutes = 30 };
        session.Settings.FlashEnabled = session.Settings.BubblesEnabled = true;
        rig.Sessions.Start(session);
        Assert.Equal(2, rig.On.Count);

        rig.Activate();
        rig.Shell.EnforceLockdownDoseEngine(atActivation: true);
        Assert.True(File.Exists(Rig.Record));
        Assert.Equal(2, rig.On.Count);
        Assert.Empty(rig.OnDisk());

        rig.Sessions.Stop();
        Assert.True(File.Exists(Rig.Record));
        Assert.Empty(rig.On);
        Assert.Empty(rig.OnDisk());
    });
}
