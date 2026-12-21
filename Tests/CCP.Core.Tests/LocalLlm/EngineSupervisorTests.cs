using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.LocalLlm;
using Xunit;

namespace CCP.Core.Tests.LocalLlm;

public class EngineSupervisorTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);
    private static readonly EngineLaunch Launch = new(Path.GetFullPath("engine"), Array.Empty<string>(),
        new Dictionary<string, string>(), Path.GetTempPath(), new Uri("http://127.0.0.1:9/health"));

    private readonly FakeHost _host = new();
    private readonly FakeHealth _health = new();
    private readonly FakeClock _clock = new();
    private readonly BlockingCollection<EngineStatus> _seen = new();

    private EngineSupervisor Create(int startTimeoutMs = 60_000)
    {
        var supervisor = new EngineSupervisor(_host, new HttpClient(_health), new EngineTimings
        {
            StartTimeout = TimeSpan.FromMilliseconds(startTimeoutMs), HealthTimeout = TimeSpan.FromMilliseconds(100),
            PollInterval = TimeSpan.FromMilliseconds(5)
        }, _clock);
        supervisor.Changed += _seen.Add;
        return supervisor;
    }

    private EngineStatus Next(EngineState state)
    {
        Assert.True(_seen.TryTake(out var status, Patience), "no status change");
        Assert.Equal(state, status!.State);
        return status;
    }

    [Theory]
    [InlineData("http://example.com:9/health")]
    [InlineData("http://loopback:9/health")]
    public async Task RejectsNonLoopbackLiteralHealthUrls(string url)
    {
        var supervisor = Create();
        var bad = Launch with { HealthUrl = new Uri(url) };
        await Assert.ThrowsAsync<ArgumentException>(() => supervisor.StartAsync(bad));
    }

    [Fact]
    public async Task IsReadyOnlyOnceTheHealthUrlAnswers()
    {
        _health.Answer = HttpStatusCode.ServiceUnavailable;
        var supervisor = Create();
        var started = supervisor.StartAsync(Launch);
        Next(EngineState.Starting);
        await _health.Asked(3);
        Assert.False(started.IsCompleted);
        Assert.False(_host.Last.Remembered);

        _health.Answer = HttpStatusCode.OK;
        Assert.Equal(EngineState.Ready, (await started.WaitAsync(Patience)).State);
        Next(EngineState.Ready);
        Assert.True(_host.Last.Remembered);
    }

    [Fact]
    public async Task AnEarlyExitIsBrokenWithTheLastOutput()
    {
        _health.Answer = null;
        var started = Create().StartAsync(Launch);
        (await _host.Started(1)).End(127);
        var status = await started.WaitAsync(Patience);
        Assert.Equal((EngineState.Broken, EngineFault.ExitedEarly, 127), (status.State, status.Fault, status.ExitCode));
        Assert.Equal(new[] { "last words" }, status.Output);
        Assert.Single(_host.All);
    }

    [Fact]
    public async Task AStartTimeoutIsBrokenWithTheLastOutputAndKillsTheServer()
    {
        _health.Answer = null;
        var started = Create(startTimeoutMs: 1000).StartAsync(Launch);
        await _health.Asked(2);
        _clock.Advance(TimeSpan.FromSeconds(2));
        var status = await started.WaitAsync(Patience);
        Assert.Equal((EngineState.Broken, EngineFault.StartTimeout), (status.State, status.Fault));
        Assert.Equal(new[] { "last words" }, status.Output);
        Assert.Equal(TimeSpan.Zero, _host.Last.StoppedWith);
    }

    [Fact]
    public async Task AFailedLaunchIsBrokenWithTheReasonAndCanBeRetried()
    {
        _host.Refuse = true;
        var supervisor = Create();
        var status = await supervisor.StartAsync(Launch).WaitAsync(Patience);
        Assert.Equal((EngineState.Broken, EngineFault.CouldNotStart), (status.State, status.Fault));
        Assert.Equal(new[] { "refused" }, status.Output);

        _host.Refuse = false;
        Assert.Equal(EngineState.Ready, (await supervisor.StartAsync(Launch).WaitAsync(Patience)).State);
    }

    [Fact]
    public async Task ASlowReplyLeavesAHealthyServerAlone()
    {
        var supervisor = Create();
        Assert.False(await supervisor.ReplyTimedOutAsync());
        await supervisor.StartAsync(Launch).WaitAsync(Patience);
        Assert.False(await supervisor.ReplyTimedOutAsync());
        Assert.Null(_host.Last.StoppedWith);
        Assert.Equal(EngineState.Ready, supervisor.Status.State);
    }

    [Fact]
    public async Task AStuckServerIsKilledWithoutGraceAndReplaced()
    {
        var supervisor = Create();
        await supervisor.StartAsync(Launch).WaitAsync(Patience);
        Next(EngineState.Starting); Next(EngineState.Ready);

        _health.Hang = true;
        Assert.True(await supervisor.ReplyTimedOutAsync().WaitAsync(Patience));
        Assert.Equal(EngineFault.Stuck, Next(EngineState.Restarting).Fault);
        await _host.Started(2);
        Assert.Equal(TimeSpan.Zero, _host.All[0].StoppedWith);

        _health.Hang = false;
        Next(EngineState.Ready);
    }

    [Fact]
    public async Task TheFourthCrashInTenMinutesIsBroken()
    {
        await Create().StartAsync(Launch).WaitAsync(Patience);
        Next(EngineState.Starting); Next(EngineState.Ready);
        for (int i = 0; i < 3; i++)
        {
            _host.Last.End(1);
            Assert.Equal(EngineFault.Crashed, Next(EngineState.Restarting).Fault);
            Next(EngineState.Ready);
        }
        _clock.Advance(TimeSpan.FromMinutes(9));
        _host.Last.End(1);
        Assert.Equal(EngineFault.Crashed, Next(EngineState.Broken).Fault);
        Assert.Equal(4, _host.All.Count);
    }

    [Fact]
    public async Task CrashesOlderThanTenMinutesAreForgiven()
    {
        await Create().StartAsync(Launch).WaitAsync(Patience);
        Next(EngineState.Starting); Next(EngineState.Ready);
        for (int i = 0; i < 5; i++)
        {
            _host.Last.End(1);
            Next(EngineState.Restarting); Next(EngineState.Ready);
            _clock.Advance(TimeSpan.FromMinutes(4));
        }
    }

    [Fact]
    public async Task StopDuringStartEndsTheServerAndTheWait()
    {
        _health.Hang = true;
        var supervisor = Create();
        var started = supervisor.StartAsync(Launch);
        await _host.Started(1);
        await supervisor.StopAsync().WaitAsync(Patience);
        Assert.Equal(EngineState.Stopped, (await started.WaitAsync(Patience)).State);
        Assert.Equal(new EngineTimings().StopGrace, _host.Last.StoppedWith);
        Assert.Single(_host.All);
    }

    [Fact]
    public async Task AServerThatWillNotDieIsBrokenNotDoubled()
    {
        var supervisor = Create();
        await supervisor.StartAsync(Launch).WaitAsync(Patience);
        _host.Last.Unkillable = true;
        await supervisor.StopAsync().WaitAsync(Patience);
        Assert.Equal((EngineState.Broken, EngineFault.CouldNotStop), (supervisor.Status.State, supervisor.Status.Fault));
        Assert.Single(_host.All);
    }

    [Fact]
    public async Task AFailingListenerDoesNotLoseTheServer()
    {
        var supervisor = Create();
        supervisor.Changed += _ => throw new InvalidOperationException();
        await supervisor.StartAsync(Launch).WaitAsync(Patience);
        await supervisor.StopAsync().WaitAsync(Patience);
        Assert.NotNull(_host.Last.StoppedWith);
    }

    private sealed class FakeHost : IEngineProcessHost
    {
        private readonly List<FakeProcess> _all = new();
        public bool Refuse;
        public List<FakeProcess> All { get { lock (_all) return _all.ToList(); } }
        public FakeProcess Last => All[^1];

        public IEngineProcess Start(EngineLaunch launch)
        {
            if (Refuse) throw new IOException("refused");
            var process = new FakeProcess();
            lock (_all) _all.Add(process);
            return process;
        }

        public async Task<FakeProcess> Started(int count)
        {
            await Until(() => All.Count >= count);
            return Last;
        }
    }

    private sealed class FakeProcess : IEngineProcess
    {
        private readonly TaskCompletionSource<int> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public volatile bool Remembered, Unkillable;
        public TimeSpan? StoppedWith;
        public Task<int> Exited => _exited.Task;
        public IReadOnlyList<string> OutputTail { get; } = new[] { "last words" };
        public void MarkReady() => Remembered = true;
        public void End(int code) => _exited.TrySetResult(code);
        public Task StopAsync(TimeSpan grace)
        {
            StoppedWith = grace;
            if (Unkillable) throw new TimeoutException();
            End(137);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeHealth : HttpMessageHandler
    {
        private int _asked;
        public HttpStatusCode? Answer = HttpStatusCode.OK;   // null: nothing listens
        public volatile bool Hang;

        public Task Asked(int count) => Until(() => Volatile.Read(ref _asked) >= count);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref _asked);
            if (Hang) await Task.Delay(Timeout.Infinite, ct);
            return Answer is { } code ? new HttpResponseMessage(code) : throw new HttpRequestException("refused");
        }
    }

    private sealed class FakeClock : TimeProvider
    {
        private long _ticks;
        public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref _ticks);
    }

    private static async Task Until(Func<bool> done)
    {
        using var limit = new CancellationTokenSource(Patience);
        while (!done()) await Task.Delay(5, limit.Token);
    }
}
