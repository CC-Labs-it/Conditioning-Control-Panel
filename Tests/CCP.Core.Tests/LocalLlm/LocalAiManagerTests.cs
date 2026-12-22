using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Content;
using ConditioningControlPanel.Services.LocalLlm;
using Xunit;

namespace CCP.Core.Tests.LocalLlm;

/// <summary>Driven as the page drives it: a fake GPU, engine, process and network, and the real supervisor.</summary>
public sealed class LocalAiManagerTests : IAsyncLifetime
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);
    private static readonly string ModelSha = Convert.ToHexString(SHA256.HashData(new byte[1000])).ToLowerInvariant();
    private static readonly LocalModel[] Models =
    [
        Model("small", LocalEngineKind.LlamaCpp, 4000, 40), Model("big", LocalEngineKind.LlamaCpp, 9000, 60),
        Model("exl3", LocalEngineKind.ExLlamaV3, 4000, 90),
    ];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ccp-local-ai-" + Guid.NewGuid().ToString("N"));
    private readonly AppSettings _settings = new() { AiChatEnabled = true };
    private readonly FakePc _pc = new();
    private readonly FakeEngine _engine = new();
    private readonly FakeHost _host = new();
    private readonly FakeNet _net = new();
    private readonly List<LocalAiManager> _all = [];
    private Func<AppSettings> _read;
    private Action _save = () => { };

    private static LocalModel Model(string id, LocalEngineKind engine, int mib, double score, int maxContext = 40000) => new(id, id, maxContext,
        [new(id, engine, "me/" + id, new string('a', 40), [new(16384, mib, true), new(65536, mib + 1000, true)], [new("m.gguf", 1000, ModelSha)])], score);

    private LocalAiManager Create(bool mayRun = true, Func<long>? free = null, LocalModel[]? models = null)
    {
        var manager = new LocalAiManager([_engine], models ?? Models, _pc, new EngineSupervisor(_host, new HttpClient(_net),
                new EngineTimings { PollInterval = TimeSpan.FromMilliseconds(5), HealthTimeout = TimeSpan.FromMilliseconds(20), CheckInterval = TimeSpan.FromMilliseconds(50) }),
            new HttpClient(_net), () => _read(), () => _save(), _root, () => mayRun)
            { SettleTime = TimeSpan.FromMilliseconds(150), PollInterval = TimeSpan.FromMilliseconds(10), Free = _ => free?.Invoke() ?? long.MaxValue };
        _all.Add(manager);
        return manager;
    }

    public LocalAiManagerTests()
    {
        _read = () => _settings;
        _settings.CompanionPrompt.AiProvider = AiProviderType.Local;
        _settings.CompanionPrompt.LocalAiReserveMib = 1000;
    }

    public ValueTask InitializeAsync() => default;
    public async ValueTask DisposeAsync()
    {
        _net.Hold = null;
        foreach (var manager in _all) await manager.CloseAsync().WaitAsync(Patience);
        foreach (var server in _engine.Servers) server.Close();
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private void Install(string id)
    {
        var folder = Path.Combine(_root, "local-models", $"{id}-{new string('a', 40)}");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "m.gguf"), new byte[1000]);
        _engine.Installed = true;
    }

    private static Task Ready(LocalAiManager manager) => Until(() => manager.Source.Current != null);
    private static async Task Until(Func<bool> done)
    {
        using var limit = new CancellationTokenSource(Patience);
        while (!done()) await Task.Delay(5, limit.Token);
    }

    [Theory]
    [InlineData(8000L, 12000L, 7000L, false, "small")]   // free minus the reserve
    [InlineData(null, 12000L, 11000L, true, "big")]      // no free size: the card's total
    [InlineData(null, null, null, true, null)]           // nothing known: no recommendation
    public async Task TheBudgetFollowsWhatIsKnown(long? free, long? total, long? budget, bool estimated, string? recommended)
    {
        _pc.Card = _pc.Card with { FreeVramMib = free, TotalVramMib = total };
        var manager = Create();
        await manager.RefreshAsync();
        Assert.Equal(recommended, manager.Snapshot().Recommended?.Build.Id);

        manager.Choose("small");
        var now = manager.Snapshot();
        Assert.Equal("small", now.Selected!.Build.Id);
        Assert.Equal(new LocalVramFigure(4000, false, budget - 4000, estimated), now.Vram);
        // It scores best and would fit, but nothing here can run it.
        Assert.Equal(LocalBuildVerdict.EngineNotAllowed, now.Options.Single(o => o.Build.Id == "exl3").Verdict);
    }

    [Fact]
    public async Task OurOwnEngineDoesNotCountAsUsedVram()
    {
        Install("big");
        var manager = Create();
        manager.SettingsChanged();
        await Ready(manager);
        _pc.Card = _pc.Card with { FreeVramMib = 3000 };   // 12000 minus the 9000 it holds
        await manager.RefreshAsync();
        Assert.Equal("big", manager.Snapshot().Recommended!.Build.Id);
        Assert.Equal(2000, manager.Snapshot().Vram!.LeftMib);
    }

    [Fact]
    public async Task RunsOnlyWhileLocalIsChosenAndAModelIsInstalled()
    {
        var manager = Create();
        manager.SettingsChanged();
        await Until(() => _pc.Reads > 0);
        await Task.Delay(100);
        Assert.Empty(_host.All);

        Install("big");
        manager.Start();
        await Ready(manager);
        Assert.Equal(("big", 16384), (manager.Source.Current!.Model, manager.Source.Current.ContextTokens));

        _settings.CompanionPrompt.AiProvider = AiProviderType.Cloud;
        manager.SettingsChanged();
        await Until(() => _host.Alive == 0);
        Assert.Null(manager.Source.Current);
        Assert.False(manager.Snapshot().IsProvider);

        manager.Start();   // the user asks for local AI, so it becomes the provider again
        await Ready(manager);
        Assert.True(manager.Snapshot().IsProvider);
    }

    [Fact]
    public async Task APreviewShowsAnotherBuildAndChangesNothing()
    {
        Install("big");
        var manager = Create();
        manager.Choose("big");
        await Ready(manager);
        var preview = manager.Snapshot("small");
        Assert.Equal(("small", false, 4000), (preview.Selected!.Build.Id, preview.SelectedInstalled, preview.Vram!.NeededMib));
        Assert.Equal("big", manager.Snapshot().Selected!.Build.Id);
        Assert.Equal("big", _settings.CompanionPrompt.LocalAiBuild);
    }

    [Fact]
    public async Task AnOffloadChoiceIsChosenPreviewedAndDownloadedByItsOwnId()
    {
        var split = Models[0] with { Builds = [Models[0].Builds[0] with { Offload = [new(8, [new(16384, 2000, false, 3000, 5000), new(65536, 2100, false, 3500, 5500)])] }] };
        var manager = Create(models: [split]);
        await manager.RefreshAsync();
        Assert.Equal(new LocalVramFigure(2000, true, 9000, false, 3000), manager.Snapshot("small@8").Vram);
        await manager.DownloadAsync("small@8").WaitAsync(Patience);
        Assert.Equal(("small@8", "small@8"), (_settings.CompanionPrompt.LocalAiBuild, manager.Snapshot().Selected!.Id));
        await Ready(manager);
        manager.Choose("small");   // another split is another start
        await Until(() => _host.All.Count == 2);
        Assert.Equal([split.Builds[0].Offload![0], null], _engine.Offloads);
    }

    [Fact]
    public async Task OffloadFollowsTheFreeRamTheCpuAndWhatOurOwnEngineHolds()
    {
        var manager = Create(models: [Models[0] with { Builds = [Models[0].Builds[0] with { Offload = [new(8, [new(16384, 2000, false, 3000, 5000), new(65536, 2100, false, 3500, 5500)])] }] }]);
        LocalBuildVerdict Verdict() => manager.Snapshot().Options.Single(o => o.Id == "small@8").Verdict;
        _pc.Ram = 4999;
        await manager.RefreshAsync();
        Assert.Equal(LocalBuildVerdict.NotEnoughRam, Verdict());
        _pc.Avx2 = false;
        await manager.RefreshAsync();
        Assert.Equal(LocalBuildVerdict.EngineNotAllowed, Verdict());

        (_pc.Ram, _pc.Avx2) = (5000, true);
        await manager.RefreshAsync();
        Install("small");
        manager.Choose("small@8");
        await Ready(manager);
        _pc.Ram = 1000;   // the experts are in it now
        await manager.RefreshAsync();
        Assert.Equal(LocalBuildVerdict.Fits, Verdict());

        // Unknown AvailableRamMib stays distinct from TotalRamMib (only rules out when TotalRamMib itself is too small).
        _pc.TotalRam = 4000;
        _pc.Ram = null;
        await manager.RefreshAsync();
        Assert.Equal(LocalBuildVerdict.NotEnoughRam, Verdict());
    }

    [Fact]
    public async Task ASliderDragRestartsOnceWithTheLastValue()
    {
        Install("big");
        var manager = Create();
        manager.Choose("big");
        await Ready(manager);
        for (var context = 17000; context <= 60000; context += 1000)
        {
            manager.SetContext(context);
            await Task.Delay(5);   // a drag lasts longer than the settle time
        }
        manager.SetReserve(500);
        Assert.Equal(40000, manager.Snapshot().Context);   // the model's own limit
        await Until(() => _host.All.Count == 2 && manager.Source.Current != null);
        await Task.Delay(300);
        Assert.Equal((2, 1, 40000, 500), (_host.All.Count, _host.Alive, manager.Source.Current!.ContextTokens, _engine.LastReserveMib));
    }

    [Fact]
    public async Task RaisingReservePastFitUnpinsAndStopsOversizedModel()
    {
        Install("big");
        var manager = Create();
        manager.Choose("big");
        await Ready(manager);
        Assert.Equal(1000, _engine.LastReserveMib);

        // Card has 12000 MiB, "big" needs 9000 MiB: raising reserve to 4000 leaves 8000 < 9000.
        manager.SetReserve(4000);
        Assert.Null(_settings.CompanionPrompt.LocalAiBuild);
        await Until(() => _host.Alive == 0);
        Assert.Null(manager.Source.Current);
        Assert.Single(_host.All);

        // Lowering reserve while an oversized build is explicitly chosen keeps the choice pinned.
        manager.Choose("big");
        manager.SetReserve(3500);
        Assert.Equal("big", _settings.CompanionPrompt.LocalAiBuild);
    }

    [Fact]
    public async Task ModelsWithSmallerMaxContextStayUsableAndClamped()
    {
        var shortModel = Model("short8k", LocalEngineKind.LlamaCpp, 4000, 50, maxContext: 8192);
        var manager = Create(models: [shortModel]);
        await manager.RefreshAsync();
        var now = manager.Snapshot();
        Assert.Equal(8192, now.Context);
        Assert.Equal(LocalBuildVerdict.Fits, now.Selected!.Verdict);
        manager.SetContext(8192);
        Assert.Equal(8192, _settings.CompanionPrompt.LocalAiContext);
    }

    [Fact]
    public async Task OverlappingStartsAndStopsNeverRunTwoAndEndInTheLastOne()
    {
        Install("big");
        Install("small");
        var manager = Create();
        for (var i = 0; i < 40; i++)
        {
            manager.Choose(i % 2 == 0 ? "big" : "small");
            if (i % 3 == 0) manager.Stop(); else manager.Start();
            await Task.Delay(i % 4);
        }
        manager.Choose("small");
        manager.Start();
        await Until(() => manager.Source.Current?.Model == "small");
        await Task.Delay(300);
        Assert.Equal((1, 1, "small"), (_host.Alive, _host.MostAlive, manager.Source.Current?.Model));
    }

    [Fact]
    public async Task ASecondCopyOfTheAppStartsAndDownloadsNothing()
    {
        Install("big");
        var first = Create();
        first.SettingsChanged();
        await Ready(first);
        var second = Create();
        second.SettingsChanged();
        await Until(() => second.Snapshot().InUseElsewhere);
        await second.DownloadAsync("small");
        Assert.Equal((1, 0), (_host.All.Count, _net.Downloads));

        await first.CloseAsync();
        second.Start();
        await Ready(second);
    }

    [Fact]
    public async Task ADownloadInstallsBothPartsAndStartsTheModel()
    {
        var manager = Create();
        await manager.RefreshAsync();
        Assert.Equal(1500, manager.DownloadBytes(Models[0].Builds[0]));
        await manager.DownloadAsync("small").WaitAsync(Patience);
        Assert.Equal(new LocalDownloadState("small", new(1500, 1500), false), manager.Snapshot().Download);
        await Ready(manager);
        Assert.Equal("small", manager.Source.Current!.Model);
    }

    [Fact]
    public async Task ThePageSeesTheUnpackingAndWhyCudaIsOut()
    {
        var manager = Create();
        Assert.Null(manager.CudaProblem(LocalEngineKind.LlamaCpp));   // no reading yet
        await manager.RefreshAsync();
        Assert.Equal(new CudaProblem(CudaProblemKind.DriverTooOld, 580), manager.CudaProblem(LocalEngineKind.LlamaCpp));
        Assert.Null(manager.CudaProblem(LocalEngineKind.Basalt));

        var unpacking = false;
        manager.Changed += () => unpacking |= manager.Snapshot().Download is { IsEngine: true, Progress: { Received: 500, Total: 1500, Unpacking: true } };
        await manager.DownloadAsync("small").WaitAsync(Patience);
        Assert.True(unpacking);
        Assert.False(manager.Snapshot().Download!.Progress.Unpacking);
    }

    // The unpacked engine takes 300. It lies next to the engine's download of 500, and later next to the model of 1000.
    [Theory]
    [InlineData(500, false, 1300)]   // the model is the larger one
    [InlineData(500, true, 800)]     // the model is there: the engine's own download
    [InlineData(200, false, 1000)]   // 300 of the engine's download is there, and goes before the model comes
    public async Task AFullDiskIsToldBeforeTheFirstByteAndJustEnoughIsEnough(long engineLeft, bool hasModel, long needed)
    {
        if (hasModel) Install("small");
        (_engine.Installed, _engine.Left) = (false, engineLeft);
        var free = needed - 1;
        var manager = Create(free: () => free);
        await manager.DownloadAsync("small").WaitAsync(Patience);
        Assert.Equal(DownloadFailure.DiskFull, Assert.IsType<DownloadException>(manager.Snapshot().Download!.Error).Reason);
        Assert.Equal((false, 0), (_engine.Installed, _net.Downloads));
        Assert.Equal(needed, manager.SpaceNeeded(Models[0].Builds[0]));

        free = needed;
        await manager.DownloadAsync("small").WaitAsync(Patience);
        Assert.Null(manager.Snapshot().Download!.Error);
        Assert.True(_engine.Installed);
    }

    [Fact]
    public async Task WhatAKilledUnpackingLeftGoesBeforeTheDiskCheckAndThePartialDownloadStays()
    {
        var (unpacking, download) = (Engine("engine-1.unpacking"), Engine("engine-1.download"));
        _engine.Has = [unpacking, download];
        var manager = Create(free: () => Directory.Exists(unpacking) ? 0 : 5000);
        await manager.DownloadAsync("small").WaitAsync(Patience);
        Assert.Null(manager.Snapshot().Download!.Error);
        Assert.Equal((false, true), (Directory.Exists(unpacking), Directory.Exists(download)));
    }

    [Fact]
    public async Task APanicClearsAnOlderDownloadErrorButNotALaterOne()
    {
        var manager = Create(free: () => 0);
        await manager.DownloadAsync("small").WaitAsync(Patience);
        Assert.NotNull(manager.Snapshot().Download!.Error);
        manager.Panic();
        Assert.Equal((true, null), (manager.Snapshot().Panicked, manager.Snapshot().Download));

        await manager.DownloadAsync("small").WaitAsync(Patience);
        Assert.NotNull(manager.Snapshot().Download!.Error);
    }

    [Fact]
    public async Task ADownloadThatFailsAfterThePanicStoppedItLeavesNoError()
    {
        _engine.Hold = new();
        var manager = Create();
        var download = manager.DownloadAsync("small");
        await Until(() => manager.Snapshot().Download is { Progress.Unpacking: true });
        manager.Panic();
        _engine.Hold.SetException(new IOException("disk full"));
        await download.WaitAsync(Patience);
        Assert.Equal((false, null), (manager.Snapshot().Download!.Active, manager.Snapshot().Download!.Error));
    }

    [Fact]
    public async Task PanicStopsADownloadAndTheEngineUntilTheUserActs()
    {
        Install("big");
        _net.Hold = new();
        var manager = Create();
        manager.SettingsChanged();
        await Ready(manager);
        var download = manager.DownloadAsync("small");
        await Until(() => _net.Downloads == 1);

        manager.Panic();
        Assert.Null(manager.Source.Current);
        await download.WaitAsync(Patience);
        Assert.Equal((false, null), (manager.Snapshot().Download!.Active, manager.Snapshot().Download!.Error));
        await Until(() => _host.Alive == 0);
        manager.SettingsChanged();   // the panic's own settings save
        manager.SetContext(32768);   // tuning is not turning it on
        manager.Choose("big");
        await Task.Delay(300);
        Assert.Single(_host.All);
        Assert.True(manager.Snapshot().Panicked);

        manager.Start();
        await Ready(manager);
        Assert.False(manager.Snapshot().Panicked);
    }

    [Fact]
    public async Task APanicBeforeTheDelayedSaveOfTheProviderStillWins()
    {
        Install("big");
        _settings.CompanionPrompt.AiProvider = AiProviderType.Cloud;
        var manager = Create();
        manager.SettingsChanged();
        _settings.CompanionPrompt.AiProvider = AiProviderType.Local;   // its save comes later
        manager.Panic();
        manager.SettingsChanged();
        await Task.Delay(500);
        Assert.Empty(_host.All);
        Assert.True(manager.Snapshot().Panicked);
    }

    [Fact]
    public async Task APanicWhileStartSavesWins()
    {
        Install("big");
        _settings.CompanionPrompt.LocalAiEnabled = false;
        var manager = Create();
        manager.SettingsChanged();
        await Task.Delay(300);
        _save = manager.Panic;
        manager.Start();
        await Task.Delay(400);
        Assert.Equal(0, _host.Alive);
        Assert.True(manager.Snapshot().Panicked);
    }

    [Fact]
    public async Task APanicWhileASaveIsReadWins()
    {
        Install("big");
        var before = new AppSettings { AiChatEnabled = true };
        before.CompanionPrompt.AiProvider = AiProviderType.Cloud;
        var manager = Create();
        _read = () => before;
        manager.SettingsChanged();
        await Task.Delay(300);

        // The save still sees the old provider, and the panic, which sees the new one, comes in between.
        var (saving, panic) = (Environment.CurrentManagedThreadId, (Task?)null);
        _read = () =>
        {
            if (Environment.CurrentManagedThreadId != saving) return _settings;
            (panic ??= Task.Run(manager.Panic)).Wait(TimeSpan.FromMilliseconds(200));
            return before;
        };
        manager.SettingsChanged();
        _read = () => _settings;
        await panic!.WaitAsync(Patience);
        await Task.Delay(400);
        Assert.Empty(_host.All);
        Assert.True(manager.Snapshot().Panicked);
    }

    [Fact]
    public async Task AnEngineInstallThatEndsAfterThePanicStartsNothing()
    {
        _engine.Hold = new();
        var manager = Create();
        var download = manager.DownloadAsync("small");
        await Until(() => manager.Snapshot().Download is { Progress.Unpacking: true });
        manager.Panic();
        _engine.Hold.SetResult();
        await download.WaitAsync(Patience);
        await Task.Delay(300);
        Assert.True(_engine.Installed);
        Assert.Equal((0, 0), (_host.All.Count, _net.Downloads));
        Assert.Equal((false, null), (manager.Snapshot().Download!.Active, manager.Snapshot().Download!.Error));
        Assert.True(manager.Snapshot().Panicked);
    }

    [Fact]
    public async Task AFolderThatCannotBeWrittenIsNotAnotherCopyOfTheApp()
    {
        File.WriteAllText(_root, "");   // a file where the folder should be fails on every system, also for root
        try
        {
            var manager = Create();
            await manager.DownloadAsync("small").WaitAsync(Patience);
            Assert.Equal((true, false), (manager.Snapshot().FolderBlocked, manager.Snapshot().InUseElsewhere));
            Assert.Equal(0, _net.Downloads);

            File.Delete(_root);
            await manager.DownloadAsync("small").WaitAsync(Patience);
            Assert.False(manager.Snapshot().FolderBlocked);
        }
        finally { if (File.Exists(_root)) File.Delete(_root); }
    }

    [Fact]
    public async Task APartlyDownloadedEngineCountsOnlyWhatIsLeftButTheBarCountsItAll()
    {
        _engine.Left = 200;
        var manager = Create();
        await manager.RefreshAsync();
        Assert.Equal(1200, manager.DownloadBytes(Models[0].Builds[0]));
        await manager.DownloadAsync("small").WaitAsync(Patience);
        Assert.Equal(new DownloadProgress(1500, 1500), manager.Snapshot().Download!.Progress);
    }

    [Fact]
    public async Task TheTermsOfAnEngineShowUntilItIsInstalled()
    {
        var manager = Create();
        Assert.Empty(manager.EngineTerms(Models[0].Builds[0]));   // no reading yet
        await manager.RefreshAsync();
        Assert.Equal(["https://terms.invalid/"], manager.EngineTerms(Models[0].Builds[0]));
        Assert.Empty(manager.EngineTerms(Models[2].Builds[0]));   // nothing here runs it
        _engine.Installed = true;
        Assert.Empty(manager.EngineTerms(Models[0].Builds[0]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PanicAndExitWinFromAStartInProgress(bool exit)
    {
        Install("big");
        for (var wait = 0; wait < 30; wait++)
        {
            var manager = Create();
            manager.Start();
            await Task.Delay(wait % 10);
            if (exit) await manager.CloseAsync().WaitAsync(Patience); else manager.Panic();
            await Task.Delay(20);
            await Until(() => _host.Alive == 0);
            Assert.Null(manager.Source.Current);
            await manager.CloseAsync().WaitAsync(Patience);
        }
    }

    [Fact]
    public async Task ASandboxStartsAndDownloadsNothing()
    {
        Install("big");
        var manager = Create(mayRun: false);
        manager.Start();
        await manager.DownloadAsync("small");
        await Task.Delay(200);
        Assert.Equal((0, 0), (_host.All.Count, _net.Downloads));
        Assert.False(File.Exists(Path.Combine(_root, "local-ai.lock")));
    }

    [Fact]
    public async Task ReadsTheHardwareOnlyWhileSomeoneWatches()
    {
        var manager = Create();
        using (manager.Watch())
        using (manager.Watch())
            await Until(() => _pc.Reads >= 3);
        await Task.Delay(100);
        var reads = _pc.Reads;
        await Task.Delay(100);
        Assert.Equal(reads, _pc.Reads);
    }

    [Fact]
    public async Task AStuckServerIsReplacedAfterAReplyTimedOut()
    {
        Install("big");
        var manager = Create();
        manager.SettingsChanged();
        await Ready(manager);
        _net.Healthy = false;
        manager.Source.ReportTimeout();
        await Until(() => _host.All.Count == 2);
        _net.Healthy = true;
        await Ready(manager);
        Assert.Equal(1, _host.Alive);
    }

    private string Engine(string name = "engine-1")
    {
        var folder = Path.Combine(_root, "engines", name);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "server"), "");
        return folder;
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task AResetStopsTheEngineRestoresTheSettingsAndDeletesModelsOnlyWhenTold(bool deleteModels)
    {
        Install("big");
        Install("small");
        File.Delete(Path.Combine(_root, "local-models", $"small-{new string('a', 40)}", "m.gguf"));   // unfinished
        var old = Directory.CreateDirectory(Path.Combine(_root, "local-models", "old-revision")).FullName;   // no longer listed
        var (engine, race) = (Engine(), Engine("electron-1"));
        _engine.Has = [engine];
        var manager = Create();
        manager.SetContext(32768);
        manager.SetReserve(2000);
        manager.Choose("big");
        await Ready(manager);
        Assert.True(manager.HasModels);

        await manager.ResetAsync(deleteModels).WaitAsync(Patience);
        await Task.Delay(300);
        var (now, prompt) = (manager.Snapshot(), _settings.CompanionPrompt);
        Assert.Equal((0, 1, EngineState.Stopped, null), (_host.Alive, _host.All.Count, now.Engine.State, now.Reset));
        Assert.Equal((true, null, 16384, 1024), (prompt.LocalAiEnabled, prompt.LocalAiBuild, prompt.LocalAiContext, prompt.LocalAiReserveMib));
        Assert.Equal((false, true), (Directory.Exists(engine), Directory.Exists(race)));
        Assert.Equal(deleteModels ? [] : [$"big-{new string('a', 40)}", "old-revision"],
            Directory.GetDirectories(Path.Combine(_root, "local-models")).Select(Path.GetFileName).Order());
        Assert.Equal(!deleteModels, manager.HasModels);
        Assert.Equal(!deleteModels, manager.HasModel(Models[1].Builds[0]));

        _engine.Installed = false;   // its files are gone
        await manager.DownloadAsync("small").WaitAsync(Patience);
        await Ready(manager);
    }

    [Fact]
    public void IsInsideRootMatchesCasingDifferencesUnderOrdinalIgnoreCase()
    {
        var sub = Directory.CreateDirectory(Path.Combine(_root, "engines", "engine-1")).FullName;
        var altCaseRoot = _root.ToUpperInvariant();
        if (altCaseRoot == _root) altCaseRoot = _root.ToLowerInvariant();
        Assert.True(LocalAiManager.IsInsideRoot(altCaseRoot, sub, StringComparison.OrdinalIgnoreCase));
        Assert.False(LocalAiManager.IsInsideRoot(altCaseRoot, sub, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AResetWorksOnABrokenEngineAndAfterAPanic()
    {
        Install("big");
        _engine.Has = [Engine()];
        _host.Fails = true;
        var manager = Create();
        manager.Start();
        await Until(() => manager.Snapshot().Engine.State == EngineState.Broken);
        manager.Panic();
        await manager.ResetAsync(false).WaitAsync(Patience);
        Assert.Equal((EngineState.Stopped, false, null), (manager.Snapshot().Engine.State, manager.Snapshot().Panicked, manager.Snapshot().Reset));
        Assert.False(Directory.Exists(_engine.Has[0]));
    }

    [Fact]
    public async Task AResetEndsARunningDownloadAndRemovesIt()
    {
        _net.Hold = new();
        var manager = Create();
        var download = manager.DownloadAsync("small");
        await Until(() => _net.Downloads == 1);
        await manager.ResetAsync(false).WaitAsync(Patience);
        Assert.True(download.IsCompleted);
        Assert.Null(manager.Snapshot().Download);
        Assert.Null(_settings.CompanionPrompt.LocalAiBuild);
        Assert.False(manager.HasModels);
        Assert.Empty(Directory.GetDirectories(Path.Combine(_root, "local-models")));
    }

    [Fact]
    public async Task AResetNeverFollowsALink()
    {
        var outside = Directory.CreateTempSubdirectory("ccp-outside-").FullName;
        try
        {
            string Precious(string name)
            {
                var folder = Directory.CreateDirectory(Path.Combine(outside, name)).FullName;
                File.WriteAllText(Path.Combine(folder, "precious"), "");
                return folder;
            }
            var (engine, models) = (Engine(), Directory.CreateDirectory(Path.Combine(_root, "local-models")).FullName);
            Directory.CreateSymbolicLink(Path.Combine(engine, "inner"), Precious("inner"));
            Directory.CreateSymbolicLink(Path.Combine(_root, "engines", "engine-2"), Precious("whole"));
            Directory.CreateSymbolicLink(Path.Combine(models, "linked"), Precious("model"));
            _engine.Has = [engine, Path.Combine(_root, "engines", "engine-2")];
            var manager = Create();
            await manager.ResetAsync(true).WaitAsync(Patience);
            Assert.Null(manager.Snapshot().Reset);
            Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(_root, "engines")));
            Assert.Empty(Directory.GetFileSystemEntries(models));

            // The engines folder itself is a link: what is in there is not in CCP's folder.
            Directory.Delete(Path.Combine(_root, "engines"));
            Directory.CreateSymbolicLink(Path.Combine(_root, "engines"), outside);
            _engine.Has = [Path.Combine(_root, "engines", "inner")];
            await manager.ResetAsync(true).WaitAsync(Patience);
            Assert.Equal(_engine.Has, manager.Snapshot().Reset!.Left);
            _engine.Has = [Path.Combine(outside, "whole")];   // not in it at all
            await manager.ResetAsync(true).WaitAsync(Patience);
            Assert.Equal(_engine.Has, manager.Snapshot().Reset!.Left);
            Assert.Equal(3, Directory.GetFiles(outside, "precious", SearchOption.AllDirectories).Length);
        }
        finally { Directory.Delete(outside, true); }
    }

    [Fact]
    public async Task AHalfFailedResetSaysWhatIsLeftStaysOffAndCanRunAgain()
    {
        Install("big");
        _engine.Has = [Engine(), Engine("engine-2")];
        var stuck = Path.Combine(_engine.Has[0], "server");
        using (var open = OperatingSystem.IsWindows() ? new FileStream(stuck, FileMode.Open, FileAccess.Read, FileShare.None) : null)
        {
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(_engine.Has[0], UnixFileMode.UserRead | UnixFileMode.UserExecute);
            var manager = Create();
            manager.Start();
            await Ready(manager);
            await manager.ResetAsync(false).WaitAsync(Patience);
            // Renamed where the system allows it, so what is left does not count as an engine.
            var left = Assert.Single(manager.Snapshot().Reset!.Left);
            Assert.Equal(OperatingSystem.IsWindows() ? _engine.Has[0] : _engine.Has[0] + ".removing", left);
            Assert.False(manager.Snapshot().Reset!.Active);
            _engine.Has = [left, _engine.Has[1]];
            Assert.Equal((false, false), (Directory.Exists(_engine.Has[1]), _settings.CompanionPrompt.LocalAiEnabled));
            manager.SettingsChanged();
            await Task.Delay(300);
            Assert.Equal((0, 1), (_host.Alive, _host.All.Count));

            open?.Dispose();
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(left, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            await manager.ResetAsync(false).WaitAsync(Patience);
            Assert.Null(manager.Snapshot().Reset);
            Assert.True(_settings.CompanionPrompt.LocalAiEnabled);
        }
    }

    [Fact]
    public async Task APanicDuringAResetHoldsAndNothingStartsMeanwhile()
    {
        Install("big");
        _engine.Has = [];   // the engine stays installed, so only the hold keeps it off
        var manager = Create();
        manager.Start();
        await Ready(manager);
        _save = () => { _save = () => { }; manager.Start(); _ = manager.DownloadAsync("small"); manager.Panic(); };   // in the middle of the reset
        await manager.ResetAsync(false).WaitAsync(Patience);
        manager.SettingsChanged();
        await Task.Delay(400);
        Assert.Equal((0, 1, 0), (_host.Alive, _host.All.Count, _net.Downloads));
        Assert.True(manager.Snapshot().Panicked);
        Assert.Null(manager.Source.Current);
    }

    [Fact]
    public async Task AResetLeavesTheFilesOfAnotherCopyOfTheAppAlone()
    {
        Install("big");
        _engine.Has = [Engine()];
        var first = Create();
        first.Start();
        await Ready(first);
        var second = Create();
        await second.ResetAsync(true).WaitAsync(Patience);
        Assert.True(second.Snapshot().InUseElsewhere);
        Assert.Equal(2, second.Snapshot().Reset!.Left.Count);
        Assert.True(Directory.Exists(_engine.Has[0]) && first.HasModels);
    }

    // ---- Stress test ----

    private static readonly LocalModel[] Split =
        [Models[0] with { Builds = [Models[0].Builds[0] with { Offload = [new(8, [new(16384, 2000, false, 3000, 5000), new(65536, 2100, false, 3500, 5500)])] }] }];

    private async Task<LocalAiManager> Testing(TimeSpan step, LocalModel[]? models = null, string build = "small")
    {
        Install(build.Split('@')[0]);
        var manager = Create(models: models);
        (manager.StressTest.StepTime, manager.StressTest.SampleInterval) = (step, TimeSpan.FromMilliseconds(5));
        manager.Choose(build);
        await Ready(manager);
        return manager;
    }

    [Theory, InlineData(15, 0, "small@8"), InlineData(14, 0, null), InlineData(15, 50, null)]
    public async Task ATestedOffloadBuildIsRecommendedWhenFastAndSmooth(int speed, int dropped, string? recommended)
    {
        _engine.Reply = "{\"choices\":[{\"message\":{\"content\":\"secret reply\"}}],\"timings\":{\"predicted_per_second\":" + speed + "}}";
        _pc.Card = _pc.Card with { FreeVramMib = 2500 };   // with the 2000 it holds, minus the reserve: too little for the whole model
        var manager = await Testing(TimeSpan.Zero, Split, "small@8");
        await manager.RefreshAsync();
        Assert.Null(manager.Snapshot().Recommended);
        var before = System.Text.Json.JsonSerializer.Serialize(_settings.CompanionPrompt);
        _save = () => Assert.Fail("a test never saves the settings");

        _pc.Card = _pc.Card with { FreeVramMib = 1300 };
        await manager.StressAsync(new Load { Frames = new(100 - dropped, dropped) }).WaitAsync(Patience);
        _pc.Card = _pc.Card with { FreeVramMib = 2500 };
        await manager.RefreshAsync();
        var now = manager.Snapshot();
        Assert.Equal((false, null, LocalStressEnd.Completed), (now.Stress!.Active, now.Stress.Progress, now.Stress.LastEnd));
        Assert.Equal((double)speed, now.Stress.Result!.TokensPerSecond);
        Assert.Equal((300L, false, true), (now.Vram!.LeftMib!.Value, now.Vram.LeftEstimated, now.Vram.LeftMeasured));   // 1300 minus the reserve
        Assert.Equal(recommended, now.Recommended?.Id);
        Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(_settings.CompanionPrompt));
        Assert.DoesNotContain("secret", File.ReadAllText(Path.Combine(_root, "local-ai-stress.json")));
    }

    [Fact]
    public async Task ABadResultDoesNotSwitchTheModelOfSomeoneWhoNeverChose()
    {
        Install("big");
        Install("small");
        var manager = Create();
        (manager.StressTest.StepTime, manager.StressTest.SampleInterval) = (TimeSpan.Zero, TimeSpan.FromMilliseconds(5));
        manager.Start();
        await Ready(manager);
        Assert.Null(_settings.CompanionPrompt.LocalAiBuild);
        await manager.StressAsync(new Load { Frames = new(50, 50) }).WaitAsync(Patience);
        await manager.RefreshAsync();
        manager.SettingsChanged();
        await Task.Delay(300);
        var now = manager.Snapshot();
        Assert.Equal(("small", "big", "big"), (now.Recommended!.Id, now.Selected!.Id, _settings.CompanionPrompt.LocalAiBuild));
        Assert.Equal(1, _host.All.Count);   // no restart either
        Assert.Equal(("big", true), (Assert.Single(now.Stress!.Results!).Build, now.Stress.Results![0].DropsFrames));
        Assert.Equal(now.Hardware!.AvailableRamMib, now.FreeRamMib);
        Assert.Equal(12000, now.FreeVramMib);   // the 9000 it holds counts as free
    }

    [Theory, InlineData("panic"), InlineData("cancel"), InlineData("model"), InlineData("exit")]
    public async Task WhateverStopsATestTakesTheLoadDownAndIsNoCrash(string how)
    {
        var manager = await Testing(TimeSpan.FromMinutes(1));
        var load = new Load();
        var test = manager.StressAsync(load);
        await Until(() => load.Up);
        Assert.Equal((true, new LocalStressProgress("light", 0, 2)), (manager.Snapshot().Stress!.Active, manager.Snapshot().Stress!.Progress));
        Assert.Same(test, manager.StressAsync(new Load()));
        switch (how)
        {
            case "panic": manager.Panic(); break;
            case "cancel": manager.CancelStress(); break;
            case "model": manager.SetContext(32768); break;   // the engine restarts for it
            default: await manager.CloseAsync().WaitAsync(Patience); Assert.True(test.IsCompleted); break;
        }
        await test.WaitAsync(Patience);
        Assert.False(load.Up);
        Assert.Equal(LocalStressEnd.Cancelled, manager.Snapshot().Stress!.LastEnd);
        Assert.Null(Create().Snapshot().Stress!.Unfinished);

        if (how != "panic") return;
        await manager.StressAsync(load).WaitAsync(Patience);
        Assert.Equal((1, true), (load.Starts, manager.Snapshot().Panicked));
    }

    [Fact]
    public async Task AResetClearsSavedStressResultsAndWaitsForAnActiveTest()
    {
        var manager = await Testing(TimeSpan.Zero);
        await manager.StressAsync(new Load()).WaitAsync(Patience);
        Assert.True(File.Exists(Path.Combine(_root, "local-ai-stress.json")));
        Assert.NotNull(manager.Snapshot().Stress!.Result);

        await manager.ResetAsync(false).WaitAsync(Patience);
        Assert.False(File.Exists(Path.Combine(_root, "local-ai-stress.json")));
        Assert.Null(manager.Snapshot().Stress!.Result);
        Assert.Null(manager.Snapshot().Stress!.LastEnd);
        Assert.Null(Create().Snapshot().Stress!.Unfinished);
    }

    [Fact]
    public async Task AfterACrashTheNextStartNamesTheStepAndSomethingLighterUntilDismissed()
    {
        var manager = await Testing(TimeSpan.FromMinutes(1));
        await manager.RefreshAsync();
        var (load, file) = (new Load(), Path.Combine(_root, "local-ai-stress.json"));
        var test = manager.StressAsync(load);
        await Until(() => load.Up);
        var crashed = File.ReadAllText(file);
        manager.CancelStress();
        await test.WaitAsync(Patience);
        await manager.CloseAsync().WaitAsync(Patience);
        File.WriteAllText(file, crashed);

        var next = Create();
        Assert.Equal(("light", null), (next.Snapshot().Stress!.Unfinished!.At, next.Snapshot().Stress!.Lighter));
        await next.RefreshAsync();
        Assert.Equal(new LocalStressAdvice(ReserveMib: 2024), next.Snapshot().Stress!.Lighter);   // the smallest model at the shortest context
        Assert.Equal("big", next.Snapshot().Recommended!.Id);
        next.DismissUnfinishedStress();
        Assert.Equal((null, null), (next.Snapshot().Stress!.Unfinished, next.Snapshot().Stress!.Lighter));
    }

    [Fact]
    public async Task WithoutARunningEngineNoTestStarts()
    {
        var (manager, load) = (Create(), new Load());
        await manager.StressAsync(load).WaitAsync(Patience);
        Assert.Equal((0, null), (load.Starts, manager.Snapshot().Stress!.LastEnd));
    }

    private sealed class Load : ILocalStressLoad
    {
        public volatile bool Up;
        public volatile int Starts;
        public IReadOnlyList<string> Steps => ["light", "heavy"];
        public LocalStressFrames Frames { get; init; } = new(100, 0);
        public LocalStressParts Parts => new(3, true, true);
        public Task StartAsync(string step, CancellationToken stop) { Starts++; Up = true; return Task.CompletedTask; }
        public void Stop() => Up = false;
    }

    [Fact]
    public void ACloneKeepsTheChoices()
    {
        var copy = new CompanionPromptSettings { LocalAiEnabled = false, LocalAiBuild = "x", LocalAiContext = 32768, LocalAiReserveMib = 7 }.Clone();
        Assert.Equal((false, "x", 32768, 7), (copy.LocalAiEnabled, copy.LocalAiBuild, copy.LocalAiContext, copy.LocalAiReserveMib));
    }

    [Theory]
    [InlineData("2.38", null, "fast")]
    [InlineData("2.37", CudaProblemKind.SystemTooOld, "slow")]
    public async Task An_rtx_50_card_gets_the_next_engine_when_basalt_does_not_run(string glibc, CudaProblemKind? why, string recommended)
    {
        _pc.Card = new(GpuVendor.Nvidia, "card", 32000, 32000, true, false) { DeviceId = 0x2b85, DriverMajor = 580 };
        _pc.Glibc = Version.Parse(glibc);
        LocalModel model = new("m", "m", 40000, [.. Model("fast", LocalEngineKind.Basalt, 4000, 0).Builds, .. Model("slow", LocalEngineKind.LlamaCpp, 4000, 0).Builds], 50);
        var http = new HttpClient(_net);
        var manager = new LocalAiManager([new BasaltEngine(http, Path.Combine(_root, "engines")), _engine], [model], _pc,
            new EngineSupervisor(_host, http), http, () => _read(), () => _save(), _root, () => true);
        _all.Add(manager);
        await manager.RefreshAsync();
        Assert.Equal(recommended, manager.Snapshot().Recommended!.Build.Id);
        Assert.Equal(why, manager.CudaProblem(LocalEngineKind.Basalt)?.Kind);
    }

    [Theory]
    [InlineData(HostOs.Linux, "gfx1100", "exl3")]
    [InlineData(HostOs.Linux, "gfx90a", "big")]
    [InlineData(HostOs.Linux, null, "big")]
    [InlineData(HostOs.Windows, "gfx1100", "big")]
    public async Task An_amd_card_gets_exllamav3_only_on_supported_linux_rdna(HostOs os, string? gfx, string recommended)
    {
        _pc.Os = os;
        _pc.Card = new(GpuVendor.Amd, "AMD Radeon RX 7900 XTX", 24560, 23000, false, false, 0) { GfxTarget = gfx };
        var http = new HttpClient(_net);
        var manager = new LocalAiManager([new ExLlamaV3Engine(http, Path.Combine(_root, "engines")), _engine], Models, _pc,
            new EngineSupervisor(_host, http), http, () => _read(), () => _save(), _root, () => true);
        _all.Add(manager);
        await manager.RefreshAsync();
        Assert.Equal(recommended, manager.Snapshot().Recommended!.Build.Id);
        Assert.Equal(recommended == "exl3" ? LocalBuildVerdict.Fits : LocalBuildVerdict.EngineNotAllowed,
            manager.Snapshot().Options.Single(o => o.Build.Id == "exl3").Verdict);
    }

    [Theory]
    [InlineData(HostOs.Windows, GpuVendor.Amd, 10760, "starry-ocean-12b-gguf")]
    [InlineData(HostOs.Windows, GpuVendor.Amd, 14848, "meromero-26b-gguf")]
    [InlineData(HostOs.Windows, GpuVendor.Amd, 23048, "dark-thoughts-v2-31b-gguf")]
    [InlineData(HostOs.Linux, GpuVendor.Nvidia, 23048, "dark-thoughts-v2-31b-exl3")]
    public async Task Shipped_catalog_picks_gguf_tiers_for_amd_windows_and_exllamav3_for_modern_nvidia(HostOs os, GpuVendor vendor, int freeVram, string expected)
    {
        _pc.Os = os;
        _pc.Card = new(vendor, "card", freeVram + 1000, freeVram, false, false, 0) { DeviceId = vendor == GpuVendor.Nvidia ? 0x2684u : 0x744cu, DriverMajor = 580 };
        var http = new HttpClient(_net);
        var enginesRoot = Path.Combine(_root, "engines");
        var manager = new LocalAiManager([new ExLlamaV3Engine(http, enginesRoot), new LlamaCppEngine(http, enginesRoot)], LocalModelCatalog.Models, _pc,
            new EngineSupervisor(_host, http), http, () => _read(), () => _save(), _root, () => true);
        _all.Add(manager);
        await manager.RefreshAsync();
        Assert.Equal(expected, manager.Snapshot().Recommended!.Build.Id);
    }

    [Theory]
    [InlineData(8, 7707, 24000, LocalBuildVerdict.Fits)]
    [InlineData(8, 7707, 12000, LocalBuildVerdict.NotEnoughRam)]
    [InlineData(12, 10760, 24000, LocalBuildVerdict.Fits)]
    [InlineData(16, 14848, 24000, LocalBuildVerdict.Fits)]
    public async Task Rtx_50_offers_basalt_offload_tiers_when_ram_fits(int cardGb, int freeVram, long freeRam, LocalBuildVerdict expected)
    {
        _pc.Card = new(GpuVendor.Nvidia, "RTX 50", cardGb * 1024, freeVram, true, false, 0) { DeviceId = 0x2d58, DriverMajor = 590, DriverVersion = new(590, 0, 0) };
        _pc.Glibc = new(2, 38);
        _pc.Ram = freeRam;
        var http = new HttpClient(_net);
        var enginesRoot = Path.Combine(_root, "engines");
        var manager = new LocalAiManager([new BasaltEngine(http, enginesRoot), new ExLlamaV3Engine(http, enginesRoot), new LlamaCppEngine(http, enginesRoot)],
            LocalModelCatalog.Models, _pc, new EngineSupervisor(_host, http), http, () => _read(), () => _save(), _root, () => true);
        _all.Add(manager);
        await manager.RefreshAsync();
        Assert.Equal(expected, manager.Snapshot().Options.Single(o => o.Id == $"qwen4-35b-unbound-basalt@{cardGb}").Verdict);
    }

    private sealed class FakePc : IHardwareProbe
    {
        public volatile int Reads;
        public HostOs Os = HostOs.Linux;
        public GpuInfo Card = new(GpuVendor.Nvidia, "card", 12000, 12000, false, false);
        public long? Ram = 16000;
        public long? TotalRam = 32000;
        public bool Avx2 = true;
        public Version? Glibc;
        public Task<HardwareReport> ReadAsync()
        {
            Interlocked.Increment(ref Reads);
            return Task.FromResult(new HardwareReport(Os, [Card], TotalRam, Ram) { HasAvx2AndFma = Avx2, Glibc = Glibc });
        }
    }

    private sealed class FakeEngine : ILocalEngine
    {
        public readonly System.Collections.Concurrent.ConcurrentQueue<LocalOffload?> Offloads = new();
        public readonly System.Collections.Concurrent.ConcurrentBag<HttpListener> Servers = [];
        public volatile bool Installed;
        public volatile int LastReserveMib;
        public string Reply = "{\"choices\":[{\"message\":{\"content\":\"x\"}}]}";
        public long Left = 500;
        public IReadOnlyList<string> Has = [];
        public IReadOnlyList<string> Folders => Has.Where(Directory.Exists).ToList();
        public TaskCompletionSource? Hold;   // unpacking that does not notice a cancel
        public LocalEngineKind Kind => LocalEngineKind.LlamaCpp;
        public IReadOnlyList<DownloadFile> PackagesFor(HardwareReport pc) =>
            [new("https://engine.invalid/e.zip", "e.zip", 400) { Terms = "https://terms.invalid/" }, new("https://engine.invalid/f.zip", "f.zip", 100) { Terms = "https://terms.invalid/" }];
        public long LeftToDownload(HardwareReport pc) => Installed ? 0 : Left;
        public CudaProblem? CudaProblem(HardwareReport pc) => new(CudaProblemKind.DriverTooOld, 580);
        public long UnpackedBytes(HardwareReport pc) => 300;
        public bool IsInstalled(HardwareReport pc) => Installed;
        public async Task InstallAsync(HardwareReport pc, IProgress<DownloadProgress>? progress, CancellationToken ct)
        {
            progress?.Report(new(500, 500, Unpacking: true));
            if (Hold != null) await Hold.Task;
            Installed = true;
        }
        public LocalEngineStart Describe(HardwareReport pc, LocalModelBuild build, string modelFolder, int context, int port, int reserveMib = 0, LocalOffload? offload = null)
        {
            LastReserveMib = reserveMib;
            Offloads.Enqueue(offload);
            _ = ChatAsync(port);
            return new(new EngineLaunch(Path.GetFullPath("engine"), [], new Dictionary<string, string>(), modelFolder, new Uri($"http://127.0.0.1:{port}/health")),
                new LocalEndpoint(new Uri($"http://127.0.0.1:{port}/v1"), "key", build.Id, context));
        }

        private async Task ChatAsync(int port)
        {
            var server = new HttpListener();
            Servers.Add(server);
            server.Prefixes.Add($"http://127.0.0.1:{port}/");
            try
            {
                server.Start();
                while (true)
                {
                    var call = await server.GetContextAsync();
                    await Task.Delay(5);
                    await call.Response.OutputStream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(Reply));
                    call.Response.Close();
                }
            }
            catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException) { }
        }
    }

    private sealed class FakeHost : IEngineProcessHost
    {
        private readonly List<FakeProcess> _all = [];
        public int MostAlive;
        public bool Fails;
        public IReadOnlyList<FakeProcess> All { get { lock (_all) return _all.ToList(); } }
        public int Alive => All.Count(p => !p.Exited.IsCompleted);
        public IEngineProcess Start(EngineLaunch launch)
        {
            if (Fails) throw new IOException("no server");
            var process = new FakeProcess();
            lock (_all) { _all.Add(process); MostAlive = Math.Max(MostAlive, Alive); }
            return process;
        }
    }

    private sealed class FakeProcess : IEngineProcess
    {
        private readonly TaskCompletionSource<int> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<int> Exited => _exited.Task;
        public IReadOnlyList<string> OutputTail => [];
        public void MarkReady() { }
        public async Task StopAsync(TimeSpan grace) { await Task.Delay(5); _exited.TrySetResult(0); }
    }

    /// <summary>The server's health check, and Hugging Face.</summary>
    private sealed class FakeNet : HttpMessageHandler
    {
        public volatile bool Healthy = true;
        public volatile TaskCompletionSource? Hold;
        public volatile int Downloads;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.IsLoopback)
                return Healthy ? new(HttpStatusCode.OK) : throw new HttpRequestException("frozen");
            Interlocked.Increment(ref Downloads);
            if (Hold is { } hold) await hold.Task.WaitAsync(ct);
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[1000]) };
        }
    }
}
