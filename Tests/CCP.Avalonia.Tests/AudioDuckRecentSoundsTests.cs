using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.Audio;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>N18 (shell-audio-playback-devices): WPF AudioService.cs:976,1013 and QuizWindow.xaml.cs:1211
/// recent-sounds diagnostics for Linux and Windows audio ducks and quiz drone.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class AudioDuckRecentSoundsTests
{
    private static void CallDuckFromHelper(int strength = 80) => CoreAudio.Duck(strength);

    [Fact]
    public void LibVlcAudio_Duck_RecordsCallerAndEngineStateAndSkipsNestedOrMuted()
    {
        var saved = (CoreAudio.DuckProvider, CoreAudio.UnduckProvider, CoreSettings.Current.MasterVolume,
            CoreSession.IsSessionRunningProvider);
        var audio = new LibVlcAudio(_ => "[]");
        RecentSounds.Shared.Clear();
        try
        {
            CoreSettings.Current.MasterVolume = 80;
            CoreSession.IsSessionRunningProvider = () => false;
            CoreAudio.DuckProvider = audio.Duck;
            CoreAudio.UnduckProvider = audio.Unduck;

            // First duck records caller and engine-off state.
            CallDuckFromHelper(80);
            var entries = RecentSounds.Shared.Snapshot();
            var entry = Assert.Single(entries);
            Assert.Equal("duck", entry.Player);
            Assert.Equal("AudioDuckRecentSoundsTests.CallDuckFromHelper", entry.File);
            Assert.False(entry.EngineRunning);
            Assert.False(entry.Asked);
            Assert.Equal(1, entry.Count);

            // Nested duck only bumps ref count: no second diagnostic entry.
            CoreAudio.Duck(80);
            entries = RecentSounds.Shared.Snapshot();
            Assert.Single(entries);
            Assert.Equal(1, entries[0].Count);

            audio.ForceUnduck();
            audio.Drain();

            // MasterVolume == 0 skips ducking and records nothing.
            RecentSounds.Shared.Clear();
            CoreSettings.Current.MasterVolume = 0;
            CallDuckFromHelper(80);
            Assert.Empty(RecentSounds.Shared.Snapshot());

            // Engine/session running records engine-on state.
            CoreSettings.Current.MasterVolume = 60;
            CoreSession.IsSessionRunningProvider = () => true;
            CallDuckFromHelper(75);
            var running = Assert.Single(RecentSounds.Shared.Snapshot());
            Assert.Equal("duck", running.Player);
            Assert.Equal("AudioDuckRecentSoundsTests.CallDuckFromHelper", running.File);
            Assert.True(running.EngineRunning);
        }
        finally
        {
            audio.Shutdown();
            RecentSounds.Shared.Clear();
            (CoreAudio.DuckProvider, CoreAudio.UnduckProvider, CoreSettings.Current.MasterVolume,
                CoreSession.IsSessionRunningProvider) = saved;
        }
    }

    [Fact]
    public void WindowsDucker_Duck_RecordsCallerAndSkipsNestedOrMuted()
    {
        var saved = (CoreAudio.DuckProvider, CoreAudio.UnduckProvider, CoreSettings.Current.MasterVolume,
            CoreSession.IsSessionRunningProvider);
        var ducker = new WindowsDucker(body => body(Array.Empty<DuckSession>()), _ => "other", null, () => true, ownPid: 1);
        RecentSounds.Shared.Clear();
        try
        {
            CoreSettings.Current.MasterVolume = 80;
            CoreSession.IsSessionRunningProvider = () => true;
            CoreAudio.DuckProvider = ducker.Duck;
            CoreAudio.UnduckProvider = ducker.Unduck;

            CallDuckFromHelper(80);
            var entry = Assert.Single(RecentSounds.Shared.Snapshot());
            Assert.Equal("duck", entry.Player);
            Assert.Equal("AudioDuckRecentSoundsTests.CallDuckFromHelper", entry.File);
            Assert.True(entry.EngineRunning);
            Assert.False(entry.Asked);

            // Already ducked -> no duplicate entry.
            CoreAudio.Duck(80);
            Assert.Equal(1, Assert.Single(RecentSounds.Shared.Snapshot()).Count);

            ducker.ForceUnduck();
            ducker.Drain();

            // MasterVolume == 0 -> nothing recorded.
            RecentSounds.Shared.Clear();
            CoreSettings.Current.MasterVolume = 0;
            CallDuckFromHelper(80);
            Assert.Empty(RecentSounds.Shared.Snapshot());
        }
        finally
        {
            ducker.Shutdown();
            RecentSounds.Shared.Clear();
            (CoreAudio.DuckProvider, CoreAudio.UnduckProvider, CoreSettings.Current.MasterVolume,
                CoreSession.IsSessionRunningProvider) = saved;
        }
    }

    [Fact]
    public async Task DuckDiagnostics_ThreadSafeAndRespectsRingCap()
    {
        var saved = (CoreAudio.DuckProvider, CoreSettings.Current.MasterVolume, CoreSession.IsSessionRunningProvider);
        var audio = new LibVlcAudio(_ => "[]");
        RecentSounds.Shared.Clear();
        try
        {
            CoreSettings.Current.MasterVolume = 80;
            CoreSession.IsSessionRunningProvider = () => false;
            CoreAudio.DuckProvider = audio.Duck;

            // 1. Concurrent same-player ducks must never throw and fold within FoldGap.
            var foldWorkers = Enumerable.Range(0, 8).Select(i => Task.Run(() =>
            {
                for (int n = 0; n < 20; n++)
                {
                    CoreAudio.Duck(80, $"/src/Caller{i}.cs", $"Call{n}");
                    _ = RecentSounds.Shared.Snapshot();
                    audio.ForceUnduck();
                }
            })).ToArray();
            await Task.WhenAll(foldWorkers);
            audio.Drain();

            var folded = RecentSounds.Shared.Snapshot();
            Assert.NotEmpty(folded);
            Assert.True(folded.Count <= RecentSounds.Capacity);
            Assert.All(folded, e => Assert.Equal("duck", e.Player));
            Assert.True(folded.Sum(e => e.Count) >= 1);

            // 2. Concurrent distinct players interleaved with ducks genuinely overflow and enforce the 30-entry ring cap.
            RecentSounds.Shared.Clear();
            var capWorkers = Enumerable.Range(0, 8).Select(i => Task.Run(() =>
            {
                for (int n = 0; n < 20; n++)
                {
                    CoreAudio.Duck(80, $"/src/Caller{i}.cs", $"Call{n}");
                    RecentSounds.Shared.Note($"worker-{i}-{n}", $"clip-{i}-{n}.mp3", false, false, DateTime.Now);
                    _ = RecentSounds.Shared.Snapshot();
                    audio.ForceUnduck();
                }
            })).ToArray();
            await Task.WhenAll(capWorkers);
            audio.Drain();

            var snap = RecentSounds.Shared.Snapshot();
            Assert.Equal(RecentSounds.Capacity, snap.Count);
        }
        finally
        {
            audio.Shutdown();
            RecentSounds.Shared.Clear();
            (CoreAudio.DuckProvider, CoreSettings.Current.MasterVolume, CoreSession.IsSessionRunningProvider) = saved;
        }
    }

    private sealed class DummyVoice : MindWipePlayer.IVoice
    {
        public double Volume { set { } }
        public void Dispose() { }
    }

    [Fact]
    public Task QuizWindow_StartDrone_RecordsQuizDroneInRecentSounds() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var root = Path.Combine(Path.GetTempPath(), "ccp-n18-drone-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var saved = (QuizWindow.PlayDrone, QuizWindow.ResolveDrone, CoreSettings.Current.MasterVolume, CoreAi.IsAvailableProvider);
        Window? host = null;
        QuizWindow? window = null;
        IDisposable? sub = null;
        try
        {
            var dronePath = Path.Combine(root, "quiz_drone.mp3");
            File.WriteAllBytes(dronePath, new byte[] { 0 });
            RecentSounds.Shared.Clear();
            QuizWindow.PlayDrone = (_, _, _, _) => new DummyVoice();
            QuizWindow.ResolveDrone = n => Path.Combine(root, n);
            CoreSettings.Current.MasterVolume = 60;
            CoreAi.IsAvailableProvider = () => true;
            var tab = new GradedIntakeTabView();
            host = new Window { Content = tab };
            host.Show();
            sub = Window.WindowOpenedEvent.AddClassHandler(typeof(QuizWindow), (s, _) => window = (QuizWindow?)s);
            tab.ChkQuizDrone.IsChecked = true;
            tab.BtnStartQuiz_Click(null, new RoutedEventArgs());
            Assert.NotNull(window);
            Dispatcher.UIThread.RunJobs();

            var noted = RecentSounds.Shared.Snapshot().LastOrDefault(e => e.Player == "quiz-drone");
            Assert.NotNull(noted);
            Assert.Equal("quiz_drone.mp3", noted!.File);
            Assert.False(noted.Asked);
        }
        finally
        {
            sub?.Dispose();
            window?.Close();
            host?.Close();
            RecentSounds.Shared.Clear();
            (QuizWindow.PlayDrone, QuizWindow.ResolveDrone, CoreSettings.Current.MasterVolume, CoreAi.IsAvailableProvider) = saved;
            try { Directory.Delete(root, recursive: true); } catch { }
        }
        return Task.CompletedTask;
    });
}
