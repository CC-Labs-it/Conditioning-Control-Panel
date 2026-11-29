using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Awareness;
using Xunit;

namespace CCP.Core.Tests.Awareness;

[Collection("AwarenessObserverCore")]
public class ReactionArbiterCoreTests
{
    private sealed class Speaker : IAwarenessSpeaker
    {
        public int Deliveries;
        public int Barks;
        public int Lines;
        public string? CurrentAppId => null;
        public bool TrySpeakBark(ContextFrame frame) { Deliveries++; Barks++; return true; }
        public bool TrySpeakLine(string line, RarityTier tier) { Deliveries++; Lines++; return true; }
    }

    private sealed class FakeLineSource : IAwarenessLineSource
    {
        public bool IsAvailable { get; set; } = true;
        public Func<ContextFrame, CancellationToken, Task<AwarenessReply>> Behavior { get; set; } = static (_, _) => Task.FromResult(AwarenessReply.Empty);
        public Task<AwarenessReply> RequestAsync(ContextFrame frame, CancellationToken cancellationToken) => Behavior(frame, cancellationToken);
    }

    private sealed class Foreground : IForegroundProbe { public ForegroundSample? Read() => new(new IntPtr(1), "Spotify Premium", "spotify", false); }
    private sealed class Input : IInputProbe { public int IdleSeconds => 0; public bool IsTypingBurst => false; public void Start() { } public void Stop() { } public void Dispose() { } }
    private sealed class Microphone : IMicrophoneProbe { public bool IsInUse(DateTime at) => false; }
    private sealed class AppState : IAppStateProbe { public AppStateSample Read(DateTime at) => AppStateSample.Empty; }

    [Fact]
    public async Task CooldownAllowsOneDeliveryAndOneScorerRegistration()
    {
        var now = new DateTime(2026, 8, 7, 9, 0, 0, DateTimeKind.Local);
        var scorer = new WorthinessScorer(() => AwarenessIntensity.Chatty);
        var speaker = new Speaker();
        var arbiter = new ReactionArbiter(new ReactionCooldownLedger(() => AwarenessIntensity.Chatty),
            scorer, () => now, speaker);
        var frame = new ContextFrame { AppId = "example", Tier = RarityTier.Common };
        var before = scorer.CurrentThreshold(now);

        var first = await arbiter.SubmitAsync(frame);
        var second = await arbiter.SubmitAsync(frame);

        Assert.Equal(AwarenessVerdict.Bark, first.Verdict);
        Assert.Equal(AwarenessVerdict.Silence, second.Verdict);
        Assert.Equal(1, speaker.Deliveries);
        Assert.Equal(before + WorthinessScorer.ThresholdBump, scorer.CurrentThreshold(now), 8);
        Assert.Equal(1, arbiter.Cooldowns.LinesLastHour(now));
    }

    [Fact]
    public async Task CancelledRequestNeverFallsBackToABarkOrEmitsSpeech()
    {
        var now = new DateTime(2026, 8, 7, 9, 0, 0, DateTimeKind.Local);
        var speaker = new Speaker();
        var lineSource = new FakeLineSource();
        var arbiter = new ReactionArbiter(new ReactionCooldownLedger(() => AwarenessIntensity.Unhinged),
            new WorthinessScorer(() => AwarenessIntensity.Unhinged), () => now, speaker, lineSource, llmTimeout: TimeSpan.FromSeconds(5)) { SilentOnCancel = true };
        var uncommon = new ContextFrame { AppId = "spotify", Tier = RarityTier.Uncommon };
        var common = new ContextFrame { AppId = "spotify", Tier = RarityTier.Common };

        // 1. Pre-cancelled token on both Common (bark) and Uncommon (LLM) tiers.
        using (var pre = new CancellationTokenSource())
        {
            pre.Cancel();
            Assert.Equal(AwarenessVerdict.Silence, (await arbiter.SubmitAsync(common, pre.Token)).Verdict);
            Assert.Equal(AwarenessVerdict.Silence, (await arbiter.SubmitAsync(uncommon, pre.Token)).Verdict);
        }

        // 2. Cancelled mid-flight while Task.Delay races the provider call.
        using (var mid = new CancellationTokenSource())
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var never = new TaskCompletionSource<AwarenessReply>(TaskCreationOptions.RunContinuationsAsynchronously);
            lineSource.Behavior = (_, _) => { entered.TrySetResult(); return never.Task; };
            var task = arbiter.SubmitAsync(uncommon, mid.Token);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            mid.Cancel();
            var decision = await task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(AwarenessVerdict.Silence, decision.Verdict);
            Assert.Equal("cancelled", decision.Reason);
        }

        // 3. Provider throws OperationCanceledException on cancellation.
        using (var oce = new CancellationTokenSource())
        {
            lineSource.Behavior = async (_, ct) => { await Task.Delay(TimeSpan.FromSeconds(10), ct); return new AwarenessReply("late", null, false); };
            var task = arbiter.SubmitAsync(uncommon, oce.Token);
            oce.Cancel();
            var decision = await task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(AwarenessVerdict.Silence, decision.Verdict);
            Assert.Equal("cancelled", decision.Reason);
        }

        // 4. Provider swallows OperationCanceledException and returns Empty (as AwarenessReactionService).
        using (var swallowed = new CancellationTokenSource())
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lineSource.Behavior = async (_, ct) =>
            {
                entered.TrySetResult();
                try { await Task.Delay(TimeSpan.FromSeconds(10), ct); } catch (OperationCanceledException) { return AwarenessReply.Empty; }
                return new AwarenessReply("late", null, false);
            };
            var task = arbiter.SubmitAsync(uncommon, swallowed.Token);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            swallowed.Cancel();
            var decision = await task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(AwarenessVerdict.Silence, decision.Verdict);
            Assert.Equal("cancelled", decision.Reason);
        }

        Assert.Equal(0, speaker.Deliveries);
        Assert.Equal(0, speaker.Barks);
        Assert.Equal(0, speaker.Lines);
        Assert.Equal(0, arbiter.Cooldowns.LinesLastHour(now));
    }

    [Fact]
    public async Task WpfDefaultStillBarksWhenTheLineRequestIsCancelled()
    {
        var now = new DateTime(2026, 8, 7, 9, 0, 0, DateTimeKind.Local);
        var speaker = new Speaker();
        var lineSource = new FakeLineSource { Behavior = static (_, _) => Task.FromException<AwarenessReply>(new OperationCanceledException()) };
        var arbiter = new ReactionArbiter(new ReactionCooldownLedger(() => AwarenessIntensity.Unhinged),
            new WorthinessScorer(() => AwarenessIntensity.Unhinged), () => now, speaker, lineSource, llmTimeout: TimeSpan.FromSeconds(5));

        // WPF ReactionArbiter.cs:161-163 falls back to a bark on cancel; only the Avalonia head opts out.
        await arbiter.SubmitAsync(new ContextFrame { AppId = "spotify", Tier = RarityTier.Uncommon });

        Assert.Equal(1, speaker.Barks);
        Assert.Equal(0, speaker.Lines);
    }

    [Fact]
    public async Task ObserverStopMidLlmRequestNeverFallsBackToABark()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ccp-arbiter-stop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var (oldSettings, oldEntitlement, oldPost) = (CoreSettings.ServiceProvider, AwarenessObserver.EntitlementProvider, AwarenessObserver.PostToUi);
        var now = new DateTime(2026, 8, 7, 9, 0, 0, DateTimeKind.Local);
        var speaker = new Speaker();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lineSource = new FakeLineSource
        {
            Behavior = async (_, ct) => { entered.TrySetResult(); await Task.Delay(TimeSpan.FromSeconds(10), ct); return new AwarenessReply("should not speak", null, false); }
        };
        var settings = new SettingsService();
        (settings.Current.UseAwarenessV2, settings.Current.AwarenessModeEnabled, settings.Current.AwarenessConsentGiven, settings.Current.AwarenessConsentShownV2) = (true, true, true, true);
        settings.Current.AwarenessIntensity = AwarenessIntensity.Unhinged;
        CoreSettings.ServiceProvider = () => settings;
        AwarenessObserver.EntitlementProvider = () => true;
        AwarenessObserver.PostToUi = null;

        using var ledger = new ActivityLedger(Path.Combine(dir, "ledger.json"), () => now, () => 30);
        var scorer = new WorthinessScorer(() => AwarenessIntensity.Unhinged);
        var arbiter = new ReactionArbiter(new ReactionCooldownLedger(() => AwarenessIntensity.Unhinged), scorer, () => now, speaker, lineSource, llmTimeout: TimeSpan.FromSeconds(5)) { SilentOnCancel = true };
        var policy = new AwarenessPolicySettings(Array.Empty<string>(), Array.Empty<string>(), true, true);
        using var observer = new AwarenessObserver(ledger, scorer, arbiter, new StubCompanionMemory(), () => now,
            new Foreground(), new Input(), new Microphone(), null, new AppState(), () => policy);
        try
        {
            observer.Start();
            await observer.TickAsync(now);
            now = now.AddSeconds(AwarenessObserver.DwellGateSeconds + 1);
            await observer.TickAsync(now);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            observer.Stop();
            await Task.Delay(100);
            Assert.Equal(0, speaker.Deliveries);
            Assert.Equal(0, speaker.Barks);
            Assert.Equal(0, speaker.Lines);
        }
        finally
        {
            (CoreSettings.ServiceProvider, AwarenessObserver.EntitlementProvider, AwarenessObserver.PostToUi) = (oldSettings, oldEntitlement, oldPost);
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}

