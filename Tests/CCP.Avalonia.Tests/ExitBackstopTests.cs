using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Tests;
using Serilog.Core;
using Serilog.Events;
using Xunit;
using App = ConditioningControlPanel.Avalonia.App;
using Program = ConditioningControlPanel.Avalonia.Program;

namespace CCP.Avalonia.Tests;

/// <summary>ccp-bugs #1704: a teardown step that hangs on exit froze the app for good, and every SIGTERM
/// was swallowed, so only kill -9 ended it. WPF ends OnExit with TerminateProcess (App.xaml.cs:6740-6751).</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class ExitBackstopTests
{
    [Fact]
    public void HangingExitStep_IsKilledByTheBackstop_AndTheLogNamesTheStep()
    {
        var oldLogger = Serilog.Log.Logger;
        var sink = new Capture();
        Serilog.Log.Logger = new Serilog.LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        using var terminated = new ManualResetEventSlim();
        try
        {
            App.ExitStep("libvlc teardown");
            App.ArmExitBackstop(terminate: _ => terminated.Set(), graceMs: 100);
            // The UI thread stays stuck in that step; nothing else ends the process.
            Assert.True(terminated.Wait(TimeSpan.FromSeconds(5)), "a hung exit was never terminated");
            Assert.Contains("libvlc teardown", sink.Message);
        }
        finally
        {
            App.ExitStep("start");
            Serilog.Log.Logger = oldLogger;
        }
    }

    [Fact]
    public void SecondSigterm_IsNotCancelled()
    {
        try
        {
            var first = new PosixSignalContext(PosixSignal.SIGTERM);
            Program.OnSigterm(first);
            Assert.True(first.Cancel, "the first SIGTERM shuts down through the lifetime so settings flush");
            var second = new PosixSignalContext(PosixSignal.SIGTERM);
            Program.OnSigterm(second);
            Assert.False(second.Cancel, "a second SIGTERM was swallowed: terminate never ends a stuck exit");
        }
        finally { Program.ResetSigterm(); }
    }

    // Preview bug 6: a second SIGTERM (the first one's exit is stuck) ends the process by the runtime's default,
    // which skips every restore of the exit; other apps then stayed ducked until the audio server was reset.
    [Fact]
    public void SecondSigterm_HandsOtherAppsTheirVolumeBackFirst()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-sigterm-duck-").FullName;
        var journal = Path.Combine(dir, DuckRecovery.PulseFileName);
        var oldInstance = LibVlcAudio.Instance;
        var oldMaster = CoreSettings.Current.MasterVolume;
        var spotifyPid = Environment.ProcessId == 4242 ? 4243 : 4242;
        var sets = new List<string>();
        var listing = $"{{\"index\":7,\"volume\":{{\"front-left\":{{\"value\":65536}}}},\"properties\":{{\"application.process.id\":\"{spotifyPid}\",\"application.process.binary\":\"spotify\"}}}}";
        var audio = new LibVlcAudio(args =>
        {
            if (args.StartsWith("-f json")) return "[" + listing + "]";
            lock (sets) sets.Add(args);
            return "";
        }, journal);
        try
        {
            CoreSettings.Current.MasterVolume = 100;
            LibVlcAudio.Instance = audio;
            audio.Duck(80);
            audio.Drain();
            lock (sets) sets.Clear();

            Program.OnSigterm(new PosixSignalContext(PosixSignal.SIGTERM));
            var second = new PosixSignalContext(PosixSignal.SIGTERM);
            Program.OnSigterm(second);
            Assert.False(second.Cancel);
            lock (sets) Assert.Equal(new[] { "set-sink-input-volume 7 65536" }, sets);
            Assert.False(File.Exists(journal));
        }
        finally
        {
            Program.ResetSigterm();
            LibVlcAudio.Instance = oldInstance;
            CoreSettings.Current.MasterVolume = oldMaster;
            audio.Shutdown();
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Theory]
    [InlineData(PosixSignal.SIGINT)]
    [InlineData(PosixSignal.SIGHUP)]
    public void SigintAndSighup_SecondSignalFlushesSettingsBeforeRestoringDucks(PosixSignal signal)
    {
        if (signal == PosixSignal.SIGHUP && OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("ccp-signal-flush-").FullName;
        var settingsPath = Path.Combine(dir, "settings.json");
        var journal = Path.Combine(dir, DuckRecovery.PulseFileName);
        var oldInstance = LibVlcAudio.Instance;
        var oldSettingsProvider = CoreSettings.ServiceProvider;
        var oldMaster = CoreSettings.Current.MasterVolume;
        var spotifyPid = Environment.ProcessId == 4242 ? 4243 : 4242;
        var events = new List<string>();
        var settings = new ConditioningControlPanel.Services.SettingsService(settingsPath);
        settings.Current.MasterVolume = 77;
        settings.BeforeAtomicPublishForTest = () => { lock (events) events.Add("save"); };
        var listing = $"{{\"index\":7,\"volume\":{{\"front-left\":{{\"value\":65536}}}},\"properties\":{{\"application.process.id\":\"{spotifyPid}\",\"application.process.binary\":\"spotify\"}}}}";
        var audio = new LibVlcAudio(args =>
        {
            if (args.StartsWith("-f json")) return "[" + listing + "]";
            lock (events) events.Add(args);
            return "";
        }, journal);
        try
        {
            CoreSettings.Current.MasterVolume = 100;
            CoreSettings.ServiceProvider = () => settings;
            LibVlcAudio.Instance = audio;
            audio.Duck(80);
            audio.Drain();
            lock (events) events.Clear();

            var first = new PosixSignalContext(signal);
            Program.OnSigterm(first);
            Assert.True(first.Cancel);
            Assert.False(File.Exists(settingsPath));

            var second = new PosixSignalContext(signal);
            Program.OnSigterm(second);
            Assert.False(second.Cancel);
            Assert.True(File.Exists(settingsPath));
            Assert.Contains("\"MasterVolume\": 77", File.ReadAllText(settingsPath));
            lock (events) Assert.Equal(new[] { "save", "set-sink-input-volume 7 65536" }, events);
            Assert.False(File.Exists(journal));
        }
        finally
        {
            Program.ResetSigterm();
            CoreSettings.ServiceProvider = oldSettingsProvider;
            LibVlcAudio.Instance = oldInstance;
            CoreSettings.Current.MasterVolume = oldMaster;
            ConditioningControlPanel.Services.SettingsService.DisarmAllPendingSaves();
            audio.Shutdown();
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void RegisterExitSignals_SucceedsOnCurrentPlatform_AndProgramUsesItEverywhere()
    {
        using var reg = Program.RegisterExitSignals(Program.OnSigterm);
        Assert.NotNull(reg);

        var src = File.ReadAllText(Path.Combine(Root(), "CCP.Avalonia", "Program.cs"));
        Assert.Contains("RegisterExitSignals(OnSigterm)", src);
        Assert.Contains("RegisterExitSignals(ctx =>", src);
        Assert.Contains("!OperatingSystem.IsWindows()", src);
    }

    [Fact]
    public void OnDesktopExit_SavesAndArmsTheBackstopBeforeTheTeardownThatCanHang()
    {
        var src = File.ReadAllText(Path.Combine(Root(), "CCP.Avalonia", "App.axaml.cs"));
        var exit = src[src.IndexOf("private void OnDesktopExit", StringComparison.Ordinal)..];
        int stop = exit.IndexOf("StopHapticsForExit()", StringComparison.Ordinal);   // #5174 moved CoreHaptics ShutdownStop() into this helper
        int save = exit.IndexOf("SaveSettingsOnExit(", StringComparison.Ordinal);
        int achievements = exit.IndexOf("SaveAchievementsOnExit(", StringComparison.Ordinal);
        int arm = exit.IndexOf("ArmExitBackstop()", StringComparison.Ordinal);
        int unduck = exit.IndexOf("Platform.LibVlcAudio.Instance?.RestoreDucksOnExit()", StringComparison.Ordinal);
        int wallpaper = exit.IndexOf("WallpaperHead.Service?.ShutdownAsync()", StringComparison.Ordinal);
        int libvlc = exit.IndexOf("CoreEngine.Video?.Dispose()", StringComparison.Ordinal);
        int playlist = exit.IndexOf("(AudioPlaylist as IDisposable)?.Dispose()", StringComparison.Ordinal);
        Assert.True(stop > 0 && stop < save && save < libvlc && achievements < libvlc, "save after toys stop, before libvlc teardown");
        Assert.True(stop < arm && arm < libvlc, "toys stop before the backstop can kill; it is armed before the teardown");
        Assert.True(arm < unduck && unduck < wallpaper && unduck < libvlc && unduck < playlist,
            "ccp-bugs #1879: restore other apps' ducked audio first after arming backstop, before wallpaper/video/playlist disposal");
    }

    /// <summary>What that call does to a running test is in LocalAiManagerTests (WhateverStopsATest...): cancelled, saved, no crash.</summary>
    [Fact]
    public void OnDesktopExit_EndsAStressTestBeforeTheBackstopAndTheSlowSteps()
    {
        var src = File.ReadAllText(Path.Combine(Root(), "CCP.Avalonia", "App.axaml.cs"));
        var exit = src[src.IndexOf("private void OnDesktopExit", StringComparison.Ordinal)..];
        int stop = exit.IndexOf("LocalAiHead.Manager.Panic(); Platform.LocalStressLoad.StopCurrent();", StringComparison.Ordinal);
        Assert.True(stop > 0 && stop < exit.IndexOf("FinishPackMoveOnExit()", StringComparison.Ordinal)
            && stop < exit.IndexOf("ArmExitBackstop()", StringComparison.Ordinal));
    }

    [Fact]
    public void ArmExitBackstop_RestoresDuckedAudioBeforeTerminating()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-backstop-duck-").FullName;
        var journal = Path.Combine(dir, DuckRecovery.PulseFileName);
        var oldInstance = LibVlcAudio.Instance;
        var oldMaster = CoreSettings.Current.MasterVolume;
        var spotifyPid = Environment.ProcessId == 4242 ? 4243 : 4242;
        var events = new List<string>();
        var listing = $"{{\"index\":7,\"volume\":{{\"front-left\":{{\"value\":65536}}}},\"properties\":{{\"application.process.id\":\"{spotifyPid}\",\"application.process.binary\":\"spotify\"}}}}";
        var audio = new LibVlcAudio(args =>
        {
            if (args.StartsWith("-f json")) return "[" + listing + "]";
            lock (events) events.Add(args);
            return "";
        }, journal);
        using var terminated = new ManualResetEventSlim();
        try
        {
            CoreSettings.Current.MasterVolume = 100;
            LibVlcAudio.Instance = audio;
            audio.Duck(80);
            audio.Drain();
            events.Clear();

            App.ArmExitBackstop(terminate: _ =>
            {
                lock (events) events.Add("terminate");
                terminated.Set();
            }, graceMs: 80);
            Assert.True(terminated.Wait(TimeSpan.FromSeconds(5)), "backstop did not terminate");
            Assert.Equal(new[] { "set-sink-input-volume 7 65536", "terminate" }, events);
            Assert.False(File.Exists(journal));
        }
        finally
        {
            LibVlcAudio.Instance = oldInstance;
            CoreSettings.Current.MasterVolume = oldMaster;
            audio.Shutdown();
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void OnDesktopExit_RestoresWallpaperBeforeMediaTeardown()
    {
        var source = File.ReadAllText(Path.Combine(SourceRoots.RepoRoot, "CCP.Avalonia", "App.axaml.cs"));
        var exit = source[source.IndexOf("private void OnDesktopExit", StringComparison.Ordinal)..];
        int restore = exit.IndexOf("WallpaperHead.Service?.ShutdownAsync()", StringComparison.Ordinal);
        int media = exit.IndexOf("WaitForRoundCleanupOnExit(", StringComparison.Ordinal);
        Assert.True(restore >= 0 && restore < media, "restore the desktop before media teardown can stall exit");
    }

    private static string Root()
    {
        var dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "CCP.Avalonia", "App.axaml.cs"))) dir = Path.GetDirectoryName(dir)!;
        return dir;
    }

    private sealed class Capture : ILogEventSink
    {
        public string Message = "";
        public void Emit(LogEvent logEvent) { lock (this) Message += logEvent.RenderMessage(); }
    }
}
