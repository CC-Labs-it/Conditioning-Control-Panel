using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia;
using ConditioningControlPanel.Avalonia.Platform.Deeper;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel.Services.Deeper;
using ConditioningControlPanel.Services.Speech;
using Xunit;

namespace CCP.Avalonia.Tests;

public class SpeakPromptRuntimeTests
{
    private sealed class Source : IPlaybackTimeSource
    {
        public event Action<double>? PlaybackTimeChanged { add { } remove { } }
        public double GetCurrentTimeSeconds() => 0;
        public double GetDurationSeconds() => 0;
        public bool IsPlaying => true;
        public void Seek(double seconds) { }
        public void Pause() { }
        public void Play() { }
        public PlaybackRect GetVideoRect() => PlaybackRect.Empty;
    }

    private sealed class Fixture
    {
        public bool Consented, Answer, Armed, Listening;
        public int Asks, Listens, Stops, Restores, Shows, Hides, StopListening, ListeningChecks;
        public TimeSpan Timeout;
        public readonly List<string> Events = new();
        public readonly TaskCompletionSource<bool> Restored = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<bool> Hidden = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<bool> Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<PhraseResult> Heard = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public SpeakPromptRuntime Runtime() => new(() => true, () => Consented,
            () => { Asks++; Consented = Answer; return Task.FromResult(Answer); },
            () => Armed, () => { Events.Add("stop"); Stops++; Armed = false; },
            () => { Events.Add("restore"); Restores++; Armed = true; Restored.TrySetResult(true); }, () => { ListeningChecks++; return Listening; },
            async (_, options, ct) => { Timeout = options.Timeout; Events.Add("listen"); Listens++; Started.TrySetResult(true); return await Heard.Task.WaitAsync(ct); },
            () => StopListening++, _ => Shows++, () => { Hides++; Hidden.TrySetResult(true); });
        public static TriggerEffectAction Effect(EffectPhase phase = EffectPhase.Start) => new()
        {
            EffectType = EffectTypes.Speak, EffectId = "test", Phase = phase,
            SpeakTarget = "yes", SpeakCueMode = SpeakCueMode.Persistent, SpeakHoldMode = SpeakHoldMode.KeepPlaying
        };
    }

    [Fact]
    public async Task DeclineIsAskedOnceAndNeverCaptures()
    {
        var f = new Fixture { Armed = true };
        var runtime = f.Runtime();
        await runtime.CreateSession(Fixture.Effect(), null).RunAsync();
        await runtime.CreateSession(Fixture.Effect(), null).RunAsync();
        Assert.Equal(1, f.Asks);
        Assert.Equal(0, f.Stops);
        Assert.Equal(0, f.Listens);
        Assert.Equal(0, f.Shows);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ArmedVoiceIsRestoredAfterCompletionOrStop(bool stop)
    {
        var f = new Fixture { Consented = true, Armed = true };
        var session = f.Runtime().CreateSession(Fixture.Effect(), null);
        var run = session.RunAsync();
        await f.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new[] { "stop", "listen" }, f.Events);
        Assert.False(f.Armed);
        if (stop) session.Stop(); else f.Heard.SetResult(new PhraseResult { Matched = true });
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, f.Hides);
        Assert.Equal(1, f.Restores);
        Assert.True(f.Armed);
        Assert.Equal(stop ? 1 : 0, f.StopListening);
    }

    [Fact]
    public async Task WaitsForEvictedCaptureToRelease()
    {
        var f = new Fixture { Consented = true, Armed = true, Listening = true };
        var session = f.Runtime().CreateSession(Fixture.Effect(), null);
        var run = session.RunAsync();
        Assert.Equal(1, f.Stops);
        Assert.Equal(0, f.Listens);
        f.Listening = false;
        await f.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        session.Stop();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, f.Restores);
    }

    [Fact]
    public async Task ListenUsesTenSecondTimeout()
    {
        var f = new Fixture { Consented = true };
        var session = f.Runtime().CreateSession(Fixture.Effect(), null);
        var run = session.RunAsync();
        await f.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(TimeSpan.FromSeconds(10), f.Timeout);
        session.Stop();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task BusyCaptureWaitIsBounded()
    {
        var f = new Fixture { Consented = true, Armed = true, Listening = true };
        var session = f.Runtime().CreateSession(Fixture.Effect(), null);
        var run = session.RunAsync();
        await f.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(24, f.ListeningChecks);
        session.Stop();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task RevokedConsentEndsTheLoopBeforeTheNextListen()
    {
        var f = new Fixture { Consented = true };
        var run = f.Runtime().CreateSession(Fixture.Effect(), null).RunAsync();
        await f.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        f.Consented = false;
        f.Heard.SetResult(PhraseResult.NotAvailable);   // a retry: the loop would listen again
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, f.Listens);
        Assert.Equal(1, f.Hides);
    }

    [Fact]
    public async Task StopAllEndsLiveSessionsOfEveryRuntime()
    {
        var a = new Fixture { Consented = true, Armed = true };
        var b = new Fixture { Consented = true };
        var runA = a.Runtime().CreateSession(Fixture.Effect(), null).RunAsync();
        var runB = b.Runtime().CreateSession(Fixture.Effect(), null).RunAsync();
        await Task.WhenAll(a.Started.Task, b.Started.Task).WaitAsync(TimeSpan.FromSeconds(5));
        SpeakPromptRuntime.StopAll();
        await Task.WhenAll(runA, runB).WaitAsync(TimeSpan.FromSeconds(5));
        // One process-wide borrow: the last session out restores voice once.
        Assert.Equal((1, 1, 1), (a.Hides, b.Hides, a.Restores + b.Restores));
    }

    [Fact]
    public async Task OverlappingSessionsRestoreVoiceOnlyAfterTheLast()
    {
        var f = new Fixture { Consented = true, Armed = true };
        var runtime = f.Runtime();
        var first = runtime.CreateSession(Fixture.Effect(), null);
        var second = runtime.CreateSession(Fixture.Effect(), null);
        var runFirst = first.RunAsync();
        var runSecond = second.RunAsync();
        for (int i = 0; i < 100 && f.Listens < 2; i++) await Task.Delay(20);
        Assert.Equal((2, 1), (f.Listens, f.Stops));
        first.Stop();
        await runFirst.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, f.Restores);
        Assert.False(f.Armed);
        second.Stop();
        await runSecond.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, f.Restores);
        Assert.True(f.Armed);
    }

    [Fact]
    public Task RevokingMicConsentStopsALiveSpeakSession() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var s = CoreSettings.Current;
        var saved = (s.MicConsentGiven, s.SpokenMantrasEnabled, s.AutonomyCanTriggerVoiceCommand, s.LockCardVoiceMode);
        var shell = new MainShellWindow();
        try
        {
            var f = new Fixture { Consented = true };
            var run = f.Runtime().CreateSession(Fixture.Effect(), null).RunAsync();
            await f.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            shell.RevokeMicConsent();
            await run.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal((1, 1), (f.Listens, f.Hides));
        }
        finally
        {
            shell.Close();
            (s.MicConsentGiven, s.SpokenMantrasEnabled, s.AutonomyCanTriggerVoiceCommand, s.LockCardVoiceMode) = saved;
        }
    });
}
