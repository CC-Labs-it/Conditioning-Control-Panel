using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Models;
using Serilog;

namespace ConditioningControlPanel.Services.LocalLlm;

/// <param name="NeededMib">What the build takes at the context it would run with.</param>
/// <param name="LeftMib">Free afterwards, on top of the reserve. Negative: too little. Null: this PC's VRAM is unknown.</param>
/// <param name="LeftEstimated">Free VRAM could not be read, so <paramref name="LeftMib"/> counts from the card's total.</param>
/// <param name="RamMib">What offload keeps in RAM, 0 without offload. As estimated as <paramref name="NeededMib"/>.</param>
/// <param name="LeftMeasured"><paramref name="LeftMib"/> is what the stress test left at its lowest, so no estimate is part of it.</param>
public sealed record LocalVramFigure(int NeededMib, bool NeededEstimated, long? LeftMib, bool LeftEstimated, int RamMib = 0, bool LeftMeasured = false);

/// <param name="BuildId">The <see cref="LocalBuildOption.Id"/> it was started for.</param>
/// <param name="Error">Why the last download stopped, a <see cref="DownloadException"/> when expected. Null after a cancel.</param>
/// <param name="IsEngine">The engine is being fetched, which comes before the model.</param>
public sealed record LocalDownloadState(string BuildId, DownloadProgress Progress, bool Active, Exception? Error = null, bool IsEngine = false);

/// <param name="Left">What an ended reset could not remove: full paths. Another reset tries them again.</param>
public sealed record LocalResetState(bool Active, IReadOnlyList<string> Left);

/// <summary>Everything the page shows, at one moment.</summary>
/// <param name="Hardware">Null until the first reading.</param>
/// <param name="Options">Every build, best first, with its verdict.</param>
/// <param name="Recommended">Null when nothing fits or this PC's VRAM is unknown.</param>
/// <param name="Selected">The user's choice, else the recommendation.</param>
/// <param name="Context">What the selected build runs with: the setting, cut to the build's own limit.</param>
/// <param name="Vram">For <paramref name="Selected"/>.</param>
/// <param name="InUseElsewhere">Another copy of CCP uses the local AI folder, so this one starts and downloads nothing.</param>
/// <param name="IsProvider">Chat is on and Local is the chosen provider: only then does the engine run.</param>
/// <param name="Panicked">A panic stopped everything, and the user has not turned local AI on since.</param>
/// <param name="FolderBlocked">The local AI folder cannot be written: read-only, or the disk is full. Nothing starts or downloads.</param>
/// <param name="Reset">Null when none ran, or the last one removed everything.</param>
/// <param name="Stress">Never null from the manager.</param>
/// <param name="FreeVramMib">Before the reserve, with what our own engine holds counted as free. Null: unknown.</param>
/// <param name="FreeRamMib">Counted the same way.</param>
public sealed record LocalAiSnapshot(HardwareReport? Hardware, IReadOnlyList<LocalBuildOption> Options, LocalBuildOption? Recommended,
    LocalBuildOption? Selected, bool SelectedInstalled, int Context, int ReserveMib, LocalVramFigure? Vram, EngineStatus Engine,
    LocalDownloadState? Download, double? TokensPerSecond, bool InUseElsewhere,
    bool IsProvider = false, bool Panicked = false, bool FolderBlocked = false, LocalResetState? Reset = null,
    LocalStressState? Stress = null, long? FreeVramMib = null, long? FreeRamMib = null)
{
    /// <summary>Cached build ids whose model files are complete on disk (avoids UI-thread disk stat calls).</summary>
    public IReadOnlySet<string>? InstalledBuilds { get; init; }
}

/// <summary>Local AI as one object: hardware, models, download and the running engine. The settings say what should run;
/// <see cref="SettingsChanged"/> makes it so. Methods return at once unless they return a task, from any thread.</summary>
/// <param name="root">CCP's user data folder.</param>
/// <param name="mayRun">False in a sandbox or a headless run: then nothing is started or downloaded.</param>
public sealed class LocalAiManager(IReadOnlyList<ILocalEngine> engines, IReadOnlyList<LocalModel> models, IHardwareProbe probe,
    EngineSupervisor supervisor, HttpClient http, Func<AppSettings> settings, Action save, string root, Func<bool> mayRun)
{
    public const int MinContext = 16384, MaxContext = 65536;

    private sealed record Wish(bool On, string? Build, int Context, int ReserveMib);
    private sealed record Running(string Build, int Context, int ReserveMib, LocalVramPoint Needs);
    private sealed record Reading(HardwareReport Pc, int HeldMib, int HeldRamMib);

    private readonly object _lock = new();
    private readonly SemaphoreSlim _gate = new(1, 1);   // one stop-and-start at a time
    private Wish? _wish;
    private bool _held, _closed, _inUse, _blocked, _hooked, _resetting;
    private CancellationTokenSource? _settling, _downloading, _polling, _testing;
    private Task _download = Task.CompletedTask, _started = Task.CompletedTask, _reset = Task.CompletedTask, _test = Task.CompletedTask;
    private int _watchers;
    private FileStream? _folderLock;
    private volatile Running? _running;
    private volatile Reading? _reading;
    private volatile LocalEndpoint? _endpoint;
    private volatile LocalDownloadState? _downloadState;
    private volatile IReadOnlySet<string>? _installedModels;
    private volatile LocalResetState? _resetState;
    private LocalEndpointSource? _source;

    /// <summary>Long enough to drag a slider without a restart at every step.</summary>
    internal TimeSpan SettleTime { get; init; } = TimeSpan.FromSeconds(1);
    internal TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(3);
    internal Func<string, long?> Free { get; init; } = FileSetDownloader.FreeBytes;
    internal LocalStressTest StressTest { get; } = new(Path.Combine(root, "local-ai-stress.json"), probe);

    /// <summary>Raised on any thread, several times a second during a download. Read <see cref="Snapshot"/> again.</summary>
    public event Action? Changed;

    /// <summary>For <see cref="LocalEndpointSource.Shared"/>.</summary>
    public LocalEndpointSource Source
    {
        get { lock (_lock) return _source ??= new(() => supervisor.Status.State == EngineState.Ready ? _endpoint : null,
            () => _ = Task.Run(async () =>
            {
                try { await supervisor.ReplyTimedOutAsync().ConfigureAwait(false); }
                catch (Exception ex) { Log.Warning(ex, "Local AI: reply timeout check failed"); }
            })); }
    }

    private CompanionPromptSettings Prompt => settings().CompanionPrompt;
    private bool IsProvider => settings().AiChatEnabled && Prompt.AiProvider == AiProviderType.Local;

    // ---- What the page shows ----

    /// <param name="preview">The <see cref="LocalBuildOption.Id"/> to show as the selected one, without choosing it.</param>
    public LocalAiSnapshot Snapshot(string? preview = null)
    {
        var (reading, prompt) = (_reading, Prompt);
        var (budget, estimated) = Budget(reading, prompt.LocalAiReserveMib);
        var chosenId = preview ?? prompt.LocalAiBuild;
        var baseBuildId = chosenId?.Split('@')[0];
        var chosenModel = baseBuildId == null ? null
            : models.FirstOrDefault(m => m.Builds.Any(b => b.Id == baseBuildId));
        var evalAt = chosenModel != null ? ContextFor(chosenModel, prompt.LocalAiContext)
            : models.Count > 0 ? Math.Min(ContextFor(null, prompt.LocalAiContext), models.Max(m => m.MaxContext))
            : ContextFor(null, prompt.LocalAiContext);
        long? freeRam = reading?.Pc.AvailableRamMib is { } avail
            ? Math.Min(avail + reading.HeldRamMib, reading.Pc.TotalRamMib ?? long.MaxValue) : null;
        var measured = reading == null ? null : StressTest.Measured(reading.Pc, LocalModelPicker.Choices(models, evalAt), evalAt);
        var pick = LocalModelPicker.Pick(models, reading == null ? [] : Allowed(reading.Pc),
            (int)Math.Clamp(budget ?? int.MaxValue, int.MinValue, int.MaxValue), evalAt, measured,
            // shortcut: this counts the room kept beside our own engine as its own, so while it runs other offload rows look up to 2.5 GB better; split the figure if that misleads
            freeRamMib: freeRam, canOffload: reading?.Pc.HasAvx2AndFma == true, totalRamMib: reading?.Pc.TotalRamMib);
        var recommended = budget == null ? null : pick.Recommended;
        var selected = pick.Options.FirstOrDefault(o => o.Id == chosenId) ?? recommended;
        var context = ContextFor(selected?.Model, prompt.LocalAiContext);
        var needed = selected?.VramAt(context);
        var installed = _installedModels;
        var vram = needed == null ? null : new LocalVramFigure(needed.Mib, !needed.Measured, budget - needed.Mib, estimated, needed.RamMib);
        var result = selected == null || reading == null ? null : StressTest.Find(reading.Pc, selected, context);
        // The lower of the two: the test ran beside the videos, but a game may be open now.
        if (result is { End: LocalStressEnd.Completed } && result.LowestFreeVramMib - prompt.LocalAiReserveMib is { } left
            && (vram!.LeftMib == null || vram.LeftEstimated || left <= vram.LeftMib))
            vram = vram with { LeftMib = left, LeftEstimated = false, LeftMeasured = true };
        var inUse = Volatile.Read(ref _inUse);
        var unfinished = inUse ? null : StressTest.Unfinished;   // the other copy may be testing right now
        var results = reading == null ? null : StressTest.Results(reading.Pc, pick.Options).Where(r => !inUse || r.End != LocalStressEnd.Unfinished).ToList();
        return new(reading?.Pc, pick.Options, recommended, selected,
            selected != null && reading != null && IsInstalled(selected.Build, reading.Pc), context, prompt.LocalAiReserveMib,
            vram,
            supervisor.Status, _downloadState, Source.TokensPerSecond, inUse,
            IsProvider, Volatile.Read(ref _held), Volatile.Read(ref _blocked), _resetState,
            new(!Volatile.Read(ref _test).IsCompleted, StressTest.Progress, StressTest.LastEnd, result, unfinished,
                unfinished == null || measured == null ? null : LocalStressTest.Lighter(unfinished, pick.Options, measured, prompt.LocalAiReserveMib), measured, results),
            estimated ? null : budget + prompt.LocalAiReserveMib, freeRam)
        { InstalledBuilds = installed };
    }

    /// <summary>True when the build's files are complete, whatever engine is there.</summary>
    public bool HasModel(LocalModelBuild build) => _installedModels is { } cached
        ? cached.Contains(build.Id) : CheckModelOnDisk(build);

    private bool CheckModelOnDisk(LocalModelBuild build) => build.Files.All(f =>
        new FileInfo(Path.Combine(ModelFolder(build), f.Path)) is { Exists: true } file && file.Length == f.Bytes);

    private void RefreshInstalledModels() =>
        _installedModels = models.SelectMany(m => m.Builds).Where(CheckModelOnDisk).Select(b => b.Id).ToHashSet(StringComparer.Ordinal);

    /// <summary>Bytes a download of this build still has to fetch, its engine included. Null before the first hardware reading.</summary>
    public long? DownloadBytes(LocalModelBuild build) => _reading is not { } reading ? null
        : FileSetDownloader.NeededBytes(ModelFiles(build), ModelFolder(build)) + EngineBytes(build, reading.Pc);

    /// <summary>Free bytes a download of this build needs at its fullest moment. Null before the first hardware reading.</summary>
    public long? SpaceNeeded(LocalModelBuild build)
    {
        if (_reading is not { Pc: var pc }) return null;
        var model = FileSetDownloader.NeededBytes(ModelFiles(build), ModelFolder(build));
        if (EngineFor(build, pc) is not { } engine || engine.IsInstalled(pc)) return model;
        // The unpacked engine lies next to the engine's whole download, and later, with that deleted, next to the model.
        var left = engine.LeftToDownload(pc);
        var there = engine.PackagesFor(pc)!.Sum(f => f.Size) - left;
        return engine.UnpackedBytes(pc) + Math.Max(left, model - there);
    }

    /// <summary>The terms a download of this build accepts for its engine. Empty when that is installed, or before the first hardware reading.</summary>
    public IReadOnlyList<string> EngineTerms(LocalModelBuild build) =>
        _reading is not { } reading || EngineFor(build, reading.Pc) is not { } engine || engine.IsInstalled(reading.Pc) ? []
        : engine.PackagesFor(reading.Pc)!.Select(f => f.Terms).OfType<string>().Distinct().ToList();

    /// <summary>Why this engine cannot use CUDA here, for the page to explain. Null: it can, or nobody can tell.</summary>
    public CudaProblem? CudaProblem(LocalEngineKind engine) =>
        _reading is { } reading ? engines.FirstOrDefault(e => e.Kind == engine)?.CudaProblem(reading.Pc) : null;

    /// <summary>Keeps the figures fresh until disposed: hold it only while the page is visible.</summary>
    public IDisposable Watch()
    {
        lock (_lock)
            if (_watchers++ == 0)
            {
                var stop = (_polling = new CancellationTokenSource()).Token;
                _ = Task.Run(() => PollAsync(stop));
            }
        return new Watcher(this);
    }

    // ---- What the page does ----

    /// <summary>Takes a <see cref="LocalBuildOption.Id"/>. Null goes back to the recommendation.</summary>
    public void Choose(string? buildId) => Write(p => p.LocalAiBuild = buildId);
    public void SetContext(int tokens)
    {
        var max = Snapshot().Selected?.Model.MaxContext ?? MaxContext;
        Write(p => p.LocalAiContext = Math.Clamp(tokens, Math.Min(MinContext, max), MaxContext));
    }
    public void SetReserve(int mib) => Write(p =>
    {
        var next = Math.Max(0, mib);
        var raised = next > p.LocalAiReserveMib;
        p.LocalAiReserveMib = next;
        if (raised && p.LocalAiBuild != null && Snapshot().Selected is { Verdict: LocalBuildVerdict.NotEnoughVram })
            p.LocalAiBuild = null;
    });

    /// <summary>Makes Local the provider and runs it. Also the retry after a fault or a panic.</summary>
    public void Start()
    {
        settings().AiChatEnabled = true;
        Prompt.AiProvider = AiProviderType.Local;
        Turn(on: true);
    }

    /// <summary>Stays off, also after a restart of the app, until <see cref="Start"/>.</summary>
    public void Stop() => Turn(on: false);

    /// <summary>Downloads the build and its engine, then chooses it. Continues an earlier download; a call during one returns
    /// that one. Never throws: the result is in <see cref="LocalAiSnapshot.Download"/>.</summary>
    public Task DownloadAsync(string buildId)
    {
        lock (_lock)
        {
            if (_closed || _resetting || !mayRun() || !_download.IsCompleted) return _download;
            var stop = _downloading = new CancellationTokenSource();
            return _download = Task.Run(() => RunDownloadAsync(buildId, stop.Token));
        }
    }

    /// <summary>Back to a fresh start: stops the engine and any download, restores local AI's own settings, and removes the engine
    /// and unfinished downloads. Never throws: what it could not remove is in <see cref="LocalAiSnapshot.Reset"/>.</summary>
    /// <param name="deleteModels">Also removes the downloaded models.</param>
    public Task ResetAsync(bool deleteModels)
    {
        lock (_lock)
        {
            if (_closed || _resetting || !mayRun()) return _reset;
            _resetting = true;
            _held = false;   // a panic from here on counts again
            CancelDownload();
            CancelStress();
            _endpoint = null;
            CancelSafely(_settling);
            _ = supervisor.StopAsync();
            _resetState = new(true, []);
            return _reset = Task.Run(() => RunResetAsync(deleteModels));
        }
    }

    /// <summary>A finished model is on the disk, so a reset has something to ask about.</summary>
    public bool HasModels
    {
        get
        {
            try { return ModelFolders().Any(f => !f.Unfinished); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }   // unreadable, so ask
        }
    }

    public void CancelDownload() { lock (_lock) CancelSafely(_downloading); }

    /// <summary>Tests the running model beside <paramref name="load"/>, step by step. Does nothing unless the engine is ready and no
    /// download runs; a call during a test returns that one. Never throws: see <see cref="LocalAiSnapshot.Stress"/>.</summary>
    public Task StressAsync(ILocalStressLoad load)
    {
        Task test;
        bool pin;
        lock (_lock)
        {
            if (_held || _closed || _resetting || !_test.IsCompleted || !_download.IsCompleted
                || _running is not { } model || Source.Current is not { } endpoint) return _test;
            // A result can change the recommendation, and without a choice of the user that would switch the model.
            if (pin = Prompt.LocalAiBuild == null)
            {
                Prompt.LocalAiBuild = model.Build;
                if (_wish != null) _wish = _wish with { Build = model.Build };   // the save itself then queues nothing
            }
            var stop = (_testing = new CancellationTokenSource()).Token;
            var option = LocalModelPicker.Choices(models, model.Context).First(o => o.Id == model.Build);
            _test = Task.Run(() => StressTest.RunAsync(load, option, model.Context, ct => LocalStressTest.AskAsync(Source, endpoint, ct), Raise, stop));
            _ = _test.ContinueWith(_ => Raise(), TaskScheduler.Default);   // after the end, so that a snapshot no longer says Active
            test = _test;
        }
        if (pin) save();
        return test;
    }

    public void CancelStress() { lock (_lock) CancelSafely(_testing); }

    /// <summary>The user has read about the unfinished test. Its model stays off the recommendation until a test completes.</summary>
    public void DismissUnfinishedStress() { StressTest.Dismiss(); Raise(); }

    // ---- What the app does ----

    /// <summary>Call it at startup and after every settings save: it does nothing unless local AI's own settings changed.</summary>
    public void SettingsChanged()
    {
        lock (_lock)   // from the reading to the queueing: a panic in between would be undone
        {
            var wish = ReadWish();
            if (wish == _wish) return;
            var turned = wish.On != _wish?.On;
            _wish = wish;
            if (_held && !turned) return;   // after a panic a slider or another model must not start it again
            Queue(SettleTime);
        }
    }

    /// <summary>Stops the engine, any stress test and any download now, without waiting. Both stay off until the user turns local AI on, downloads
    /// a model or restarts the app; what was downloaded stays.</summary>
    public void Panic()
    {
        lock (_lock)
        {
            _held = true;
            _wish = ReadWish();   // a save still on its way must not look like the user turning it on
            _running = null;
            CancelDownload();
            CancelStress();
            if (_downloadState is { Error: not null }) _downloadState = null;   // older than the panic, so it must not hide it
        }
        _endpoint = null;
        _ = supervisor.StopAsync();
        Raise();   // with no engine running nothing else would say so
    }

    /// <summary>For app exit: nothing starts after this. The task completes when the engine and any download are gone.</summary>
    public async Task CloseAsync()
    {
        lock (_lock) { _closed = true; CancelSafely(_polling); }
        Panic();
        await _test.ConfigureAwait(false);   // first: the app waits only briefly, and this saves that it was no crash
        await supervisor.StopAsync().ConfigureAwait(false);
        await _download.ConfigureAwait(false);
        await _reset.ConfigureAwait(false);
        lock (_lock) { _folderLock?.Dispose(); _folderLock = null; }
    }

    // ---- Engine ----

    private Wish ReadWish()
    {
        var prompt = Prompt;
        return new(IsProvider && prompt.LocalAiEnabled, prompt.LocalAiBuild, prompt.LocalAiContext, prompt.LocalAiReserveMib);
    }

    private void Write(Action<CompanionPromptSettings> change)
    {
        change(Prompt);
        save();
        SettingsChanged();
        Raise();
    }

    private void Turn(bool on)
    {
        Prompt.LocalAiEnabled = on;
        lock (_lock)
        {
            _wish = ReadWish();   // the save itself then queues nothing, so a panic during it holds
            Queue(TimeSpan.Zero);
        }
        save();
        Raise();
    }

    /// <param name="unless">Cancelled by a panic, which must win from a download that ends at the same moment.</param>
    private void Queue(TimeSpan delay, CancellationToken unless = default)
    {
        CancellationToken replaced;
        lock (_lock)
        {
            if (_closed || _resetting || unless.IsCancellationRequested) return;
            _held = false;
            CancelSafely(_settling);
            replaced = (_settling = new CancellationTokenSource()).Token;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delay, replaced).ConfigureAwait(false);
                await ApplyAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (replaced.IsCancellationRequested) { }
            catch (Exception ex) { Log.Warning(ex, "Local AI: the settings could not be applied"); }
        });
    }

    /// <summary>Makes the engine match the settings of this moment, so of overlapping calls the last one decides.</summary>
    private async Task ApplyAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!mayRun()) return;
            if (!_hooked) { _hooked = true; supervisor.Changed += _ => Raise(); }
            var wish = ReadWish();
            if (wish.On) RefreshInstalledModels();
            // Free VRAM only matters to a recommendation; the card itself does not change.
            if (wish.On && (_reading == null || wish.Build == null)) await RefreshAsync().ConfigureAwait(false);
            var now = wish.On ? Snapshot() : null;
            var next = now is { SelectedInstalled: true, Selected: { } s }
                ? new Running(s.Id, now.Context, wish.ReserveMib, s.VramAt(now.Context)) : null;
            // The supervisor still says Stopped for a moment after a start, so its start must have settled too.
            var ended = _started.IsCompleted && supervisor.Status.State is EngineState.Stopped or EngineState.Broken;
            if (next == _running && (next == null || !ended)) return;

            lock (_lock) { CancelStress(); _endpoint = null; }   // together, or a test would take this for an engine failure
            await supervisor.StopAsync().ConfigureAwait(false);
            _running = null;
            if (next == null || !TakeFolder()) return;

            var (pc, build, offload) = (now!.Hardware!, now.Selected!.Build, now.Selected.Offload);
            var engine = engines.First(e => e.Kind == build.Engine);
            lock (_lock)   // with Panic and CloseAsync: they come before this start, or they stop it
            {
                if (_held || _closed || _resetting) return;
                _running = next;
                Source.ForgetSpeed();   // it belongs to the model before this one
                _started = supervisor.StartAsync(port =>
                {
                    var start = engine.Describe(pc, build, ModelFolder(build), next.Context, port, next.ReserveMib, offload);
                    _endpoint = start.Endpoint;
                    return start.Launch;
                });
            }
        }
        finally
        {
            _gate.Release();
            Raise();
        }
    }

    /// <summary>One copy of the app per data folder, held until this one ends: the system frees it however that happens.</summary>
    private bool TakeFolder()
    {
        lock (_lock)
        {
            if (_closed) return false;
            try
            {
                Directory.CreateDirectory(root);
                _folderLock ??= new FileStream(Path.Combine(root, "local-ai.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                _inUse = _blocked = false;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A sharing or lock violation on Windows, EAGAIN on Linux.
                _inUse = ex.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021) or 11;
                _blocked = !_inUse;
                Log.Warning("Local AI: the folder is {Problem} ({Error})", _inUse ? "used by another copy of the app" : "not writable", ex.Message);
                return false;
            }
        }
    }

    // ---- Hardware ----

    /// <summary>Reads the hardware once.</summary>
    public async Task RefreshAsync()
    {
        RefreshInstalledModels();
        var held = Held();
        if (held == null && _reading != null) return;
        var pc = await probe.ReadAsync().ConfigureAwait(false);
        // A reading from before a start or a stop does not belong to what the engine holds now.
        if (_reading == null || (held != null && held == Held())) _reading = new(pc, held?.Mib ?? 0, held?.Ram ?? 0);
        Raise();
    }

    /// <summary>What our own engine takes, or null while it loads or stops and nobody can tell.</summary>
    private (int Mib, int Ram)? Held() => supervisor.Status.State switch
    {
        EngineState.Ready when _endpoint != null && _running is { Needs: var needs } => (needs.Mib, needs.FreeRamMib),
        EngineState.Stopped or EngineState.Broken => (0, 0),
        _ => null,
    };

    /// <summary>VRAM a model may take, or null when neither the free nor the total size is known.</summary>
    private static (long? Mib, bool Estimated) Budget(Reading? reading, int reserveMib) =>
        reading?.Pc.Gpus.FirstOrDefault() switch
        {
            { FreeVramMib: { } free } gpu => (Math.Min(free + reading.HeldMib, gpu.TotalVramMib ?? long.MaxValue) - reserveMib, false),
            { TotalVramMib: { } total } => (total - reserveMib, true),
            _ => (null, true),
        };

    /// <summary>The engines for the strongest card, preferred one first, that CCP can really run here.</summary>
    private IReadOnlyList<LocalEngineKind> Allowed(HardwareReport pc)
    {
        LocalEngineKind[] rule = pc.Gpus.FirstOrDefault() switch
        {
            { Vendor: GpuVendor.Nvidia, IsBlackwell: true } => [LocalEngineKind.Basalt, LocalEngineKind.ExLlamaV3, LocalEngineKind.LlamaCpp],
            { Vendor: GpuVendor.Nvidia } => [LocalEngineKind.ExLlamaV3, LocalEngineKind.LlamaCpp],
            { Vendor: GpuVendor.Amd } => [LocalEngineKind.ExLlamaV3, LocalEngineKind.LlamaCpp],
            _ => [],
        };
        return rule.Where(kind => engines.Any(e => e.Kind == kind && e.PackagesFor(pc) != null)).ToList();
    }

    private static int ContextFor(LocalModel? model, int setting)
    {
        var max = Math.Min(MaxContext, model?.MaxContext ?? MaxContext);
        return Math.Clamp(setting, Math.Min(MinContext, max), max);
    }

    private async Task PollAsync(CancellationToken stop)
    {
        try
        {
            while (true)
            {
                await RefreshAsync().ConfigureAwait(false);
                await Task.Delay(PollInterval, stop).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Warning(ex, "Local AI: live figures stopped"); }
    }

    // ---- Files ----

    // A finished file is known by its size only, so every pinned revision has its own folder.
    private string ModelFolder(LocalModelBuild build) => Path.Combine(root, "local-models", $"{build.Id}-{build.Revision}");

    private static List<DownloadFile> ModelFiles(LocalModelBuild build) => build.Files.Select(f => new DownloadFile(
        $"https://huggingface.co/{build.Repo}/resolve/{build.Revision}/{string.Join('/', f.Path.Split('/').Select(Uri.EscapeDataString))}",
        f.Path, f.Bytes, f.Sha256)).ToList();

    private ILocalEngine? EngineFor(LocalModelBuild build, HardwareReport pc) =>
        Allowed(pc).Contains(build.Engine) ? engines.First(e => e.Kind == build.Engine) : null;

    private bool IsInstalled(LocalModelBuild build, HardwareReport pc) => EngineFor(build, pc)?.IsInstalled(pc) == true && HasModel(build);

    private long EngineBytes(LocalModelBuild build, HardwareReport pc) => EngineFor(build, pc)?.LeftToDownload(pc) ?? 0;

    private async Task RunDownloadAsync(string buildId, CancellationToken stop)
    {
        void Report(DownloadProgress progress, bool active = true, Exception? error = null, bool engine = false)
        {
            lock (_lock) _downloadState = new(buildId, progress, active, stop.IsCancellationRequested ? null : error, engine);   // with Panic, which clears an error
            Raise();
        }

        Report(default);
        try
        {
            if (!TakeFolder()) { Report(default, active: false); return; }
            if (_reading == null) await RefreshAsync().ConfigureAwait(false);
            var pc = _reading!.Pc;
            var build = models.SelectMany(m => m.Builds).First(b => b.Id == buildId.Split('@')[0]);   // every offload choice has the same files
            var engine = EngineFor(build, pc) ?? throw new InvalidOperationException($"No engine for {buildId} on this PC.");

            // A killed app leaves them, and they would count as a full disk.
            foreach (var folder in engines.SelectMany(e => e.Folders).Where(f => f.EndsWith(ILocalEngine.UnpackingSuffix, StringComparison.Ordinal))) Remove(folder);

            // Before the first byte: otherwise the engine downloads and only then the model turns out not to fit.
            var needed = SpaceNeeded(build)!.Value;
            if (Free(root) is long free && free < needed)
                throw new DownloadException(DownloadFailure.DiskFull, $"{needed} bytes needed, {free} free");

            // All of it, not what is left: the progress counts what was there already.
            var (files, engineBytes) = (ModelFiles(build), engine.IsInstalled(pc) ? 0 : engine.PackagesFor(pc)!.Sum(f => f.Size));
            var total = engineBytes + build.DownloadBytes;
            await engine.InstallAsync(pc, new Relay(p => Report(new(Math.Min(p.Received, engineBytes), total, p.Unpacking), engine: true)), stop).ConfigureAwait(false);
            await new FileSetDownloader(http) { Free = Free }.DownloadAsync(files, ModelFolder(build),
                new Relay(p => Report(new(engineBytes + p.Received, total))), stop).ConfigureAwait(false);
            stop.ThrowIfCancellationRequested();
            RefreshInstalledModels();
            Report(new(total, total), active: false);
            Prompt.LocalAiBuild = buildId;
            lock (_lock) _wish = ReadWish();   // the save itself then queues nothing
            save();
            Queue(TimeSpan.Zero, stop);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            Report(_downloadState!.Progress, active: false);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Local AI: the download of {Build} stopped", buildId);
            Report(_downloadState!.Progress, active: false, ex);
        }
    }

    // ---- Reset ----

    private async Task RunResetAsync(bool deleteModels)
    {
        List<string> left = [];
        Raise();
        try
        {
            await _download.ConfigureAwait(false);   // it may still choose its model
            await _test.ConfigureAwait(false);
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                await supervisor.StopAsync().ConfigureAwait(false);
                _running = null;
                _downloadState = null;
                Source.ForgetSpeed();
                RestoreSettings(on: false);   // until all is gone, half an engine must not start with the app
                var ours = TakeFolder();
                if (ours) StressTest.Clear();
                foreach (var folder in engines.SelectMany(e => e.Folders)) left.AddRange(ours ? RemoveEngine(folder) : [folder]);
                foreach (var folder in ModelFolders().Where(f => deleteModels || f.Unfinished).Select(f => f.Path))
                    if (!ours || !Remove(folder)) left.Add(folder);
                RefreshInstalledModels();
                if (left.Count == 0) RestoreSettings(on: true);
            }
            finally { _gate.Release(); }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Local AI: the reset stopped");
            left.Add(root);
        }
        lock (_lock)
        {
            _resetState = left.Count == 0 ? null : new(false, left);
            _resetting = false;
        }
        Raise();
    }

    private void RestoreSettings(bool on)
    {
        var (prompt, fresh) = (Prompt, new CompanionPromptSettings());
        prompt.LocalAiEnabled = on;
        prompt.LocalAiBuild = fresh.LocalAiBuild;
        prompt.LocalAiContext = fresh.LocalAiContext;
        prompt.LocalAiReserveMib = fresh.LocalAiReserveMib;
        lock (_lock) _wish = ReadWish();   // the save itself then queues nothing
        save();
    }

    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>Also folders of a model or revision that this version no longer lists.</summary>
    private List<(string Path, bool Unfinished)> ModelFolders()
    {
        var folder = Path.Combine(root, "local-models");
        if (!Directory.Exists(folder)) return [];
        var known = models.SelectMany(m => m.Builds).ToDictionary(ModelFolder, PathComparer);
        return Directory.GetDirectories(folder).Select(path => (path, known.TryGetValue(path, out var build) ? !CheckModelOnDisk(build)
            : Directory.EnumerateFiles(path, "*.partial", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).Any())).ToList();
    }

    /// <summary>Renamed first: half an engine must not count as an installed one.</summary>
    /// <returns>What is still there.</returns>
    private IEnumerable<string> RemoveEngine(string folder)
    {
        const string Suffix = ".removing";
        if (folder.EndsWith(Suffix, StringComparison.Ordinal)) return Remove(folder) ? [] : [folder];
        var renamed = folder + Suffix;
        if (!Remove(renamed) || !Remove(folder, renamed)) return Directory.Exists(folder) ? [folder] : [renamed];
        return [];
    }

    /// <summary>True when <paramref name="folder"/> sits strictly beneath <paramref name="rootPath"/> with no symlink ancestors.</summary>
    internal static bool IsInsideRoot(string rootPath, string folder, StringComparison comparison)
    {
        var top = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
        for (var above = Directory.GetParent(Path.GetFullPath(folder));
             !string.Equals(above?.FullName, top, comparison);
             above = above.Parent)
            if (above == null || above.LinkTarget != null) return false;
        return true;
    }

    /// <summary>A link in the folder goes, never what is behind it. A folder that is only reached through a link stays.</summary>
    private bool Remove(string folder, string? renameTo = null)
    {
        try
        {
            if (!IsInsideRoot(root, folder, PathComparison)) return false;
            if (renameTo != null) Directory.Move(folder, folder = renameTo);
            Directory.Delete(folder, recursive: new DirectoryInfo(folder).LinkTarget == null);
            return true;
        }
        catch (DirectoryNotFoundException) { return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning("Local AI: {Folder} could not be removed: {Error}", folder, ex.Message);
            return false;
        }
    }

    private void Raise()
    {
        try { Changed?.Invoke(); }
        catch (Exception ex) { Log.Warning(ex, "Local AI: a listener failed"); }
    }

    // Not Progress<T>: that posts each report on its own, so an old one can arrive last.
    private sealed class Relay(Action<DownloadProgress> report) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => report(value);
    }

    private static void CancelSafely(CancellationTokenSource? cts)
    {
        if (cts == null) return;
        var task = cts.CancelAsync();
        if (task.IsCompletedSuccessfully) return;
        _ = task.ContinueWith(
            t => Log.Warning(t.Exception?.GetBaseException(), "Local AI: cancellation failed"),
            TaskContinuationOptions.OnlyOnFaulted);
    }

    private sealed class Watcher(LocalAiManager owner) : IDisposable
    {
        private int _done;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) != 0) return;
            lock (owner._lock)
                if (--owner._watchers == 0) CancelSafely(owner._polling);
        }
    }
}
