using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.LocalLlm;
using Xunit;

namespace CCP.Core.Tests.LocalLlm;

/// <summary>The steps and the saved file, with a fake load, clock, PC and model.</summary>
public sealed class LocalStressTestTests : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);
    private readonly string _root = Directory.CreateTempSubdirectory("ccp-stress-").FullName;
    private readonly FakePc _pc = new();
    private readonly FakeLoad _load = new();
    private readonly Clock _clock = new();
    private readonly CancellationTokenSource _stop = new();
    private Func<CancellationToken, Task<(bool, double?)>> _ask;

    public LocalStressTestTests() => _ask = _ => { _clock.Seconds += 20; return Task.FromResult((true, (double?)20)); };
    public void Dispose() => Directory.Delete(_root, true);

    private static LocalBuildOption Option(string id, string revision = "r", int? card = null, int experts = 90)
    {
        LocalOffload? offload = card is { } gb ? new(gb, [new(16384, 1, false, 1, 1, experts), new(65536, 2, false, 2, 2, experts)]) : null;
        LocalModelBuild build = new(id, LocalEngineKind.LlamaCpp, "me/m", revision, [new(16384, 1, true), new(65536, 2, true)], [], offload == null ? null : [offload]);
        return new(new(id, id, 65536, [build]), build, LocalBuildVerdict.Fits, build.VramAt(32768), offload);
    }
    private static readonly LocalBuildOption B = Option("b");

    private string Saved => Path.Combine(_root, "stress.json");
    private LocalStressTest Test() => new(Saved, _pc) { Time = _clock, SampleInterval = TimeSpan.FromMilliseconds(5) };
    private Task Run(LocalStressTest test, LocalBuildOption? build = null, int context = 32768) =>
        test.RunAsync(_load, build ?? B, context, ct => _ask(ct), () => { }, _stop.Token).WaitAsync(Patience);

    [Fact]
    public async Task EveryStepRunsInOrderAndTheFiguresComeBackAfterARestart()
    {
        var speeds = new Queue<double?>([30, null, 20, 10, 20, 30]);   // three replies of 20 s fill a step of 45 s
        _ask = _ =>
        {
            _clock.Seconds += 20;
            if (speeds.Count == 2) _pc.Set(vram: 700, ram: 5000);
            return Task.FromResult((true, speeds.Dequeue()));
        };
        await Run(Test());
        Assert.Equal(["start light", "stop", "start heavy", "stop"], _load.Calls);

        var test = Test();
        var run = test.Find(_pc.Report, B, 32768)!;
        Assert.Equal((LocalStressEnd.Completed, 20d, false), (run.End, run.TokensPerSecond, run.DropsFrames));
        Assert.Equal([25d, 20d], run.Steps.Select(s => s.TokensPerSecond!.Value));
        Assert.Equal(new LocalStressFrames(100, 1), run.Steps[0].Frames);
        Assert.Equal(_load.Parts, run.Parts);
        Assert.Equal(4000, run.Steps[0].LowestFreeVramMib);
        Assert.Null(test.Unfinished);
        Assert.Equal(new LocalBuildMeasurement(20, false), test.Measured(_pc.Report, [B], 32768)["b"]);
        Assert.DoesNotContain("harbour", File.ReadAllText(Saved));
    }

    [Fact]
    public async Task TheLowestFreeMemoryOfAStepIsKept()
    {
        _load.Steps = ["only"];
        _ask = async _ =>
        {
            _pc.Set(vram: 700, ram: 5000);
            await _pc.NextReads(2);
            _pc.Set(vram: 4000, ram: 9000);
            _clock.Seconds += 100;
            return (true, 20);
        };
        var test = Test();
        await Run(test);
        var run = test.Find(_pc.Report, B, 32768)!;
        Assert.Equal((700L, 5000L), (run.LowestFreeVramMib, run.LowestFreeRamMib));
    }

    [Theory, InlineData(5, false), InlineData(6, true)]
    public async Task MoreThanAFewDroppedFramesCount(int dropped, bool drops)
    {
        _load.Frames = new(100 - dropped, dropped);
        var test = Test();
        await Run(test);
        Assert.Equal(drops, test.Measured(_pc.Report, [B], 32768)["b"].DropsFrames);
    }

    [Fact]
    public async Task ACrashInAStepIsFoundAtTheNextStart()
    {
        await Run(Test());   // an older good result of the same build
        LocalStressTest? next = null;
        _load.OnStart = step => { if (step == "heavy") next = Reopened(); };   // what a start after a crash right now would find
        await Run(Test());
        Assert.Equal(("heavy", "b", 32768), (next!.Unfinished!.At, next.Unfinished.Build, next.Unfinished.Context));
        Assert.Equal("light", Assert.Single(next.Unfinished.Steps).Name);
        Assert.True(next.Measured(_pc.Report, [B], 32768)["b"].Unsafe);

        next.Dismiss();
        var later = new LocalStressTest(Saved + ".crash", _pc);
        Assert.Null(later.Unfinished);
        Assert.True(later.Measured(_pc.Report, [B], 32768)["b"].Unsafe);   // read, but still what happened
    }

    private LocalStressTest Reopened()
    {
        File.Copy(Saved, Saved + ".crash", true);
        return new(Saved + ".crash", _pc);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task ACancelStopsTheLoadAtOnceIsNoCrashAndKeepsTheOlderResult(bool duringStart)
    {
        await Run(Test());
        _load.Calls.Clear();
        if (duringStart) _load.OnStart = _ => _stop.Cancel();
        else _ask = ct => { _stop.Cancel(); return new TaskCompletionSource<(bool, double?)>().Task; };   // a reply that ignores the cancel
        var test = Test();
        await Run(test);
        Assert.Equal(LocalStressEnd.Cancelled, test.LastEnd);
        Assert.Equal(["start light", "stop"], _load.Calls.Distinct());
        Assert.Equal("stop", _load.Calls[^1]);
        Assert.Null(Test().Unfinished);
        Assert.Equal(LocalStressEnd.Completed, Test().Find(_pc.Report, B, 32768)!.End);
    }

    [Fact]
    public async Task ALoadStillStartingIsStoppedAgainWhenThatStartEnds()
    {
        _load.Hold = new();
        _load.OnStart = _ => _stop.Cancel();
        var running = Run(Test());
        await Until(() => _load.Calls.Contains("stop"));   // before the start is done
        Assert.False(running.IsCompleted);
        _load.Hold.SetResult();
        await running;
        Assert.Equal(["start light", "stop", "stop"], _load.Calls);
    }

    [Fact]
    public async Task AStepThatThrowsStopsTheLoadAndIsNoCrash()
    {
        _load.OnStart = _ => throw new InvalidOperationException("no video");
        var test = Test();
        await Run(test);
        Assert.Equal((LocalStressEnd.LoadFailed, "stop"), (test.LastEnd, _load.Calls[^1]));
        Assert.Null(Test().Find(_pc.Report, B, 32768));
    }

    [Theory, InlineData(1024L, false), InlineData(1023L, true)]
    public async Task LowRamStopsTheTestAndTheBuildIsNotSafe(long ram, bool stops)
    {
        _load.OnStart = step => { if (step == "light") _pc.Set(vram: 4000, ram); };
        if (stops) _ask = _ => new TaskCompletionSource<(bool, double?)>().Task;   // the watch ends it, not the reply
        var test = Test();
        await Run(test);
        Assert.Equal(stops ? LocalStressEnd.LowRam : LocalStressEnd.Completed, test.LastEnd);
        Assert.Equal(stops, test.Measured(_pc.Report, [B], 32768)["b"].Unsafe);
        Assert.Equal(stops ? 1 : 2, _load.Calls.Count(c => c.StartsWith("start")));
        Assert.Equal(ram, Test().Find(_pc.Report, B, 32768)!.LowestFreeRamMib);
    }

    [Fact]
    public async Task AFailedReplyEndsTheTestWithoutASpeedForThePicker()
    {
        var replies = 0;
        _ask = _ => Task.FromResult((++replies == 1, (double?)50));
        var test = Test();
        await Run(test);
        Assert.Equal(LocalStressEnd.EngineFailed, test.LastEnd);
        Assert.Equal(new LocalBuildMeasurement(null, false, Unsafe: true), test.Measured(_pc.Report, [B], 32768)["b"]);
    }

    [Fact]
    public async Task NothingStartsWhenTheStepCannotBeSaved()
    {
        Directory.CreateDirectory(Saved);   // a folder in its place fails on every system
        var test = Test();
        await Run(test);
        Assert.Equal(LocalStressEnd.CouldNotSave, test.LastEnd);
        Assert.Empty(_load.Calls);
    }

    [Fact]
    public async Task AResultCountsOnlyForItsOwnPcBuildAndContext()
    {
        await Run(Test());
        var (test, pc, card) = (Test(), _pc.Report, _pc.Report.Gpus[0]);
        Assert.NotNull(test.Find(pc with { TotalRamMib = 31800 }, B, 32768));   // a kernel update
        Assert.Null(test.Find(pc with { TotalRamMib = 16000 }, B, 32768));
        Assert.Null(test.Find(pc with { Gpus = [card with { Name = "other" }] }, B, 32768));
        Assert.Null(test.Find(pc with { Gpus = [card with { DriverMajor = 581 }] }, B, 32768));
        Assert.Null(test.Find(pc, Option("b", card: 8), 32768));
        Assert.Null(test.Find(pc, B, 16384));
        Assert.Empty(test.Measured(pc, [B], 16384));
        Assert.Empty(test.Measured(pc with { Gpus = [] }, [B], 32768));
    }

    [Fact]
    public async Task ThePageGetsTheResultsAtEveryContextOfTheChoicesThatStillExist()
    {
        await Run(Test(), context: 65536);
        await Run(Test(), context: 16384);
        await Run(Test(), Option("gone"));
        var test = Test();
        Assert.Equal([("b", 16384), ("b", 65536)], test.Results(_pc.Report, [B, Option("other")]).Select(r => (r.Build, r.Context)));
        Assert.Empty(test.Results(_pc.Report, [Option("b", "newer")]));
        Assert.Empty(test.Results(_pc.Report with { TotalRamMib = 16000 }, [B]));
    }

    [Fact]
    public async Task AResultDoesNotCarryOverToAChangedModelOrSplit()
    {
        var tested = Option("b", card: 8);
        await Run(Test(), tested);
        var test = Test();
        Assert.True(test.Measured(_pc.Report, [tested], 32768).ContainsKey("b@8"));
        foreach (var changed in new[] { Option("b", "newer", 8), Option("b", card: 8, experts: 100) })
        {
            Assert.Null(test.Find(_pc.Report, changed, 32768));
            Assert.Empty(test.Measured(_pc.Report, [changed], 32768));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{\"Version\":1,\"Ru")]
    [InlineData("{\"Version\":1}")]
    [InlineData("{\"Version\":1,\"Runs\":[null]}")]
    [InlineData("{\"Version\":1,\"Runs\":[{\"Build\":\"b\"}]}")]
    [InlineData("newer")]
    public async Task ADamagedOrNewerFileIsNoResultAndIsReplacedByTheNextTest(string content)
    {
        await Run(Test());
        File.WriteAllText(Saved, content == "newer" ? File.ReadAllText(Saved).Replace("\"Version\":1", "\"Version\":2") : content);
        var test = Test();
        Assert.Null(test.Unfinished);
        Assert.Empty(test.Measured(_pc.Report, [B], 32768));
        await Run(test);
        Assert.NotNull(Test().Find(_pc.Report, B, 32768));
    }

    [Theory]
    [InlineData("big", 32768, "small", null, null)]
    [InlineData("small", 65536, null, 32768, null)]
    [InlineData("small", 20000, null, 16384, null)]
    [InlineData("small", 16384, null, null, 2048)]
    [InlineData("gone", 16384, null, null, 2048)]
    public void AfterACrashSomethingLighterIsSuggested(string build, int context, string? smaller, int? shorter, int? reserve)
    {
        LocalModel Model(string id, int mib) => new(id, id, 65536, [new(id, LocalEngineKind.LlamaCpp, "r", "", [new(16384, mib, true), new(65536, mib + 1000, true)], [])]);
        var options = LocalModelPicker.Pick([Model("big", 9000), Model("bad", 5000), Model("small", 4000)], [LocalEngineKind.LlamaCpp], 12000, 16384).Options;
        var crashed = LocalStressRun.New(_pc.Report, Option(build), context);
        Assert.Equal(new LocalStressAdvice(smaller, shorter, reserve), LocalStressTest.Lighter(crashed, options,
            new Dictionary<string, LocalBuildMeasurement> { ["bad"] = new(Unsafe: true) }, 1024));
    }

    [Fact]
    public void StressPromptScalesWithContextSize()
    {
        var at16k = LocalStressTest.PromptFor(16384);
        var at64k = LocalStressTest.PromptFor(65536);
        var at4k = LocalStressTest.PromptFor(4096);
        Assert.True(at64k.Length > at16k.Length * 3, $"64k prompt ({at64k.Length}) should scale with context beyond 16k ({at16k.Length})");
        Assert.True(at4k.Length < at16k.Length);
    }

    [Fact]
    public async Task SaveCallsSyncDirectoryAndClearRemovesFileAndMemory()
    {
        var synced = new List<string>();
        var test = Test();
        test.SyncDirectory = dir => synced.Add(dir);
        await Run(test);
        Assert.Contains(_root, synced);
        Assert.True(File.Exists(Saved));

        test.Clear();
        Assert.False(File.Exists(Saved));
        Assert.Null(test.Find(_pc.Report, B, 32768));
        Assert.Null(test.Unfinished);
        Assert.Null(test.LastEnd);
    }

    private static async Task Until(Func<bool> done)
    {
        using var limit = new CancellationTokenSource(Patience);
        while (!done()) await Task.Delay(5, limit.Token);
    }

    private sealed class Clock : TimeProvider
    {
        public long Seconds;
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
    }

    private sealed class FakePc : IHardwareProbe
    {
        private volatile int _reads;
        public volatile HardwareReport Report = new(HostOs.Linux, [new(GpuVendor.Nvidia, "card", 12000, 4000, false, false) { DriverMajor = 580 }], 32000, 9000);
        public void Set(long vram, long ram) => Report = Report with { AvailableRamMib = ram, Gpus = [Report.Gpus[0] with { FreeVramMib = vram }] };
        public Task NextReads(int count) { var until = _reads + count; return Until(() => _reads >= until); }
        public Task<HardwareReport> ReadAsync() { var report = Report; Interlocked.Increment(ref _reads); return Task.FromResult(report); }
    }

    private sealed class FakeLoad : ILocalStressLoad
    {
        public readonly List<string> Calls = [];
        public Action<string> OnStart = _ => { };
        public TaskCompletionSource? Hold;
        public IReadOnlyList<string> Steps { get; set; } = ["light", "heavy"];
        public LocalStressFrames Frames { get; set; } = new(100, 1);
        public LocalStressParts Parts => new(2, true, false);
        public async Task StartAsync(string step, CancellationToken stop)
        {
            lock (Calls) Calls.Add("start " + step);
            OnStart(step);
            if (Hold != null) await Hold.Task;
        }
        public void Stop() { lock (Calls) Calls.Add("stop"); }
    }
}
