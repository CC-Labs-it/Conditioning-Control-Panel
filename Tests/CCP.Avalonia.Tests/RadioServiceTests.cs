using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Radio;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class RadioServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ccp-radio-test-" + Guid.NewGuid().ToString("N"));
    private readonly string _baseDir, _audioDir;
    private readonly List<RadioService> _created = new();

    public RadioServiceTests()
    {
        _baseDir = Path.Combine(_root, "app");
        _audioDir = Path.Combine(_baseDir, "Resources", "web", "fuzz", "assets", "lofi", "audio");
        Directory.CreateDirectory(_audioDir);
    }

    public void Dispose()
    {
        foreach (var svc in _created) svc.Shutdown();
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch { }
    }

    private sealed class FakePlayer : RadioService.IRadioPlayer
    {
        public string? OpenedPath { get; private set; }
        public float LastGain { get; private set; } = -1f;
        public bool IsPlaying { get; private set; }
        public bool IsPaused { get; private set; }
        public bool Muted { get; private set; }
        public bool Disposed { get; private set; }
        public int StopCount { get; private set; }
        public bool ReleaseNowCalled { get; private set; }
        public float Gain { set { LastGain = value; Muted = value <= 0f; } }
        public event Action? Ended;
        public event Action? Failed;

        public bool Open(string path, float gain) { OpenedPath = path; LastGain = gain; Muted = gain <= 0f; IsPlaying = true; IsPaused = false; return true; }
        public void Pause() { if (!IsPlaying) return; IsPlaying = false; IsPaused = true; }
        public void Resume() { if (!IsPaused) return; IsPaused = false; IsPlaying = true; }
        public void Mute() => Muted = true;
        public void Stop(bool releaseNow = false) { StopCount++; if (releaseNow) ReleaseNowCalled = true; IsPlaying = IsPaused = false; OpenedPath = null; }
        public void RaiseEnded() => Ended?.Invoke();
        public void RaiseFailed() => Failed?.Invoke();
        public void Dispose() { Disposed = true; Stop(releaseNow: true); }
    }

    private void WriteShipped(params (string Id, string Title, string Station)[] tracks)
    {
        var lofi = Path.Combine(_baseDir, "Resources", "web", "fuzz", "assets", "lofi");
        var rows = string.Join(",", tracks.Select(t => $"{{\"id\":\"{t.Id}\",\"title\":\"{t.Title}\",\"station\":\"{t.Station}\",\"duration\":120}}"));
        File.WriteAllText(Path.Combine(lofi, "tracks.js"), $"window.FUZZ_TRACKS = [{rows}];");
        foreach (var t in tracks) File.WriteAllBytes(Path.Combine(_audioDir, t.Id + ".mp3"), Encoding.UTF8.GetBytes("shipped-" + t.Id));
    }

    private RadioService CreateService(FakePlayer player, AppSettings settings, Func<bool>? session = null, Action? save = null)
    {
        var svc = new RadioService(player, () => settings, save ?? (() => { }), session ?? (() => false), _baseDir,
            postUi: a => a(), randomNext: _ => 0, useTimer: false);
        _created.Add(svc);
        return svc;
    }

    [Fact]
    public void Station_selection_Mix_and_never_auto_starts_by_itself()
    {
        WriteShipped(("bambi-1", "Bambi One", "bimbo"), ("drone-1", "Drone One", "drone"));
        var settings = new AppSettings { ActiveModId = BuiltInMods.DronificationId, RadioAutoStart = false };
        var saves = 0;
        var svc = CreateService(new FakePlayer(), settings, save: () => saves++);

        svc.EnsureStarted();

        Assert.False(svc.IsPlaying);
        Assert.True(svc.AutoPicked);
        Assert.Equal("drone", svc.ModPlaylist);
        Assert.Equal("drone", svc.Playlist);

        settings.ActiveModId = BuiltInMods.BambiSleepId;
        CoreMods.RaiseModChanged(null, new ModPackage(BuiltInMods.BambiSleep, null, isBuiltIn: true));
        Assert.Equal("bimbo", svc.Playlist);
        Assert.Equal("bambi-1", svc.Current?.Id);

        svc.SelectPlaylist(RadioCatalog.Mix);
        Assert.False(svc.AutoPicked);
        Assert.Equal(RadioCatalog.Mix, settings.RadioPlaylist);
        Assert.True(saves >= 1);
        Assert.Equal(new[] { "bambi-1", "drone-1" }, svc.TracksOf(RadioCatalog.Mix).Select(t => t.Id));

        var autoSession = CreateService(new FakePlayer(), new AppSettings { RadioAutoStart = true }, session: () => true);
        autoSession.EnsureStarted();
        Assert.False(autoSession.IsPlaying);

        var autoFree = CreateService(new FakePlayer(), new AppSettings { RadioAutoStart = true }, session: () => false);
        autoFree.EnsureStarted();
        Assert.True(autoFree.IsPlaying);
    }

    [Fact]
    public void Session_pauses_radio_and_resumes_when_session_ends()
    {
        WriteShipped(("s-1", "S1", "drone"));
        bool session = false;
        var player = new FakePlayer();
        var svc = CreateService(player, new AppSettings { RadioPlaylist = "drone" }, session: () => session);

        svc.Play();
        Assert.True(svc.IsPlaying);

        session = true; svc.CheckSession();
        Assert.False(svc.IsPlaying);
        Assert.True(player.IsPaused && svc.PausedForSession);

        session = false; svc.CheckSession();
        Assert.True(svc.IsPlaying);
        Assert.False(svc.PausedForSession);
    }

    [Fact]
    public void Volume_mute_track_end_and_playback_errors_behave_as_specified()
    {
        WriteShipped(("t-1", "T1", "goon"), ("t-2", "T2", "goon"));
        var player = new FakePlayer();
        var settings = new AppSettings { RadioPlaylist = "goon" };
        int saves = 0;
        var svc = CreateService(player, settings, save: () => saves++);

        svc.Play();
        svc.SetVolume(0.5);
        Assert.Equal(0.5, settings.RadioVolume, 3);
        Assert.Equal(0.25f, player.LastGain, 3);
        svc.SaveVolume();
        Assert.Equal(1, saves);

        settings.WinterSoundsMuted = true; Assert.Equal(0f, player.LastGain, 3);
        settings.WinterSoundsMuted = false; Assert.Equal(0.25f, player.LastGain, 3);

        player.RaiseEnded();
        Assert.Equal("t-2", svc.Current?.Id);
        Assert.True(svc.IsPlaying);

        player.RaiseFailed();
        Assert.False(svc.IsPlaying);

        File.Delete(Path.Combine(_audioDir, "t-1.mp3"));
        svc.Play(svc.All.Single(t => t.Id == "t-1"));
        Assert.False(svc.IsPlaying);
        Assert.Equal("t-1", svc.Current?.Id);
    }

    [Fact]
    public void Panic_stops_radio_through_PanicSurfaces_and_never_resumes_after_session()
    {
        WriteShipped(("p-1", "P1", "drone"));
        bool session = false;
        var player = new FakePlayer();
        var svc = CreateService(player, new AppSettings { RadioPlaylist = "drone" }, session: () => session);
        using var _ = RadioService.UseInstanceForTests(svc);

        svc.Play();
        PanicSurfaces.StopAll("radio panic test", aftermathArmed: true);
        Assert.False(svc.IsPlaying);
        Assert.True(player.Muted && player.StopCount > 0);

        svc.Play();
        session = true; svc.CheckSession();
        Assert.True(svc.PausedForSession);
        PanicSurfaces.StopAll("radio panic while paused", aftermathArmed: true);
        Assert.False(svc.PausedForSession);
        session = false; svc.CheckSession();
        Assert.False(svc.IsPlaying);
    }

    [Fact]
    public void App_exit_stops_and_disposes_radio_before_libvlc_shutdown()
    {
        WriteShipped(("e-1", "E1", "drone"));
        var player = new FakePlayer();
        var svc = CreateService(player, new AppSettings { RadioPlaylist = "drone" });
        using var _ = RadioService.UseInstanceForTests(svc);

        svc.Play();
        App.StopRadioOnExit();
        Assert.False(svc.IsPlaying);
        Assert.True(player.Disposed && player.ReleaseNowCalled);

        var appSrc = File.ReadAllText(Path.Combine(ConditioningControlPanel.Tests.SourceRoots.RepoRoot, "CCP.Avalonia", "App.axaml.cs"));
        var exitBody = appSrc[appSrc.IndexOf("private void OnDesktopExit", StringComparison.Ordinal)..];
        var radioIdx = exitBody.IndexOf("StopRadioOnExit()", StringComparison.Ordinal);
        var vlcIdx = exitBody.IndexOf("Platform.LibVlcAudio.Instance?.Shutdown()", StringComparison.Ordinal);
        Assert.True(radioIdx > 0 && radioIdx < vlcIdx, "OnDesktopExit must call StopRadioOnExit() before LibVlcAudio shutdown");
    }
}
