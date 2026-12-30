using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Models.AiEnrichment;
using Serilog;

namespace ConditioningControlPanel.Services.LocalLlm;

/// <summary>What the stress test puts on the screen beside the model.</summary>
public interface ILocalStressLoad
{
    /// <summary>A fixed name for each step, from light to heavy. It is saved, so the page can name the step after a crash.</summary>
    IReadOnlyList<string> Steps { get; }

    LocalStressParts Parts { get; }

    /// <summary>Completes when the step's whole load is up, and ends early on <paramref name="stop"/>, then without waiting for the UI thread.
    /// <see cref="Stop"/> comes between two steps.</summary>
    Task StartAsync(string step, CancellationToken stop);

    /// <summary>Of whatever drops the largest share, so that a smooth screen does not hide a stuttering video. Counted since the last
    /// <see cref="StartAsync"/> completed. Read before <see cref="Stop"/>.</summary>
    LocalStressFrames Frames { get; }

    /// <summary>Takes everything down at once. Called from any thread, also during a start, more than once, or with nothing up.
    /// It must not wait for the UI thread, which itself waits for the test when the app closes.</summary>
    void Stop();
}

public sealed record LocalStressFrames(int Drawn, int Dropped)
{
    [JsonIgnore] public double DroppedShare => Dropped / Math.Max(1.0, (double)Drawn + Dropped);
}

/// <summary>What this PC and library had for the load, so that a result does not claim more than was tested.</summary>
/// <param name="Videos">The most at once.</param>
public sealed record LocalStressParts(int Videos, bool Pictures, bool Reading);

/// <summary>How a test ended. Only the first four are saved: the others say nothing about the model.</summary>
public enum LocalStressEnd
{
    /// <summary>Saved while a step runs, so finding it after a start means that the PC or the app went down.</summary>
    Unfinished,
    Completed,
    /// <summary>Free RAM fell under <see cref="LocalStressTest.MinFreeRamMib"/>.</summary>
    LowRam,
    /// <summary>The engine crashed, or gave no reply.</summary>
    EngineFailed,
    /// <summary>By the user, a panic, or a change that restarts the engine.</summary>
    Cancelled,
    LoadFailed,
    /// <summary>Without the record on the disk a crash would leave no trace, so nothing was started.</summary>
    CouldNotSave,
}

/// <param name="Frames">Null when the step did not finish.</param>
/// <param name="TokensPerSecond">The average reply. Null when the engine did not say.</param>
public sealed record LocalStressStep(string Name, LocalStressFrames? Frames, double? TokensPerSecond, long? LowestFreeVramMib, long? LowestFreeRamMib);

/// <summary>One test as it is saved: for one PC, one <see cref="LocalBuildOption.Id"/> and one context size.</summary>
/// <param name="Revision">With <paramref name="CpuExperts"/>: an app update can change the files or the split under the same id, and then this says nothing any more.</param>
/// <param name="Driver">The first number of an NVIDIA driver version, else null.</param>
/// <param name="At">The last step that was started.</param>
/// <param name="Steps">The steps that ended.</param>
/// <param name="Seen">The user closed the message about this unfinished test.</param>
public sealed record LocalStressRun(string Card, int? Driver, long? RamMib, string Build, string Revision, int CpuExperts, int Context, string At,
    IReadOnlyList<LocalStressStep> Steps, LocalStressEnd End, bool Seen = false, LocalStressParts? Parts = null)
{
    /// <summary>A few late frames when a video starts are normal.</summary>
    public const double MaxDroppedShare = 0.05;

    [JsonIgnore] public bool DropsFrames => Steps.Any(s => s.Frames?.DroppedShare > MaxDroppedShare);

    /// <summary>Of the slowest step.</summary>
    [JsonIgnore] public double? TokensPerSecond => Steps.Min(s => s.TokensPerSecond);
    [JsonIgnore] public long? LowestFreeVramMib => Steps.Min(s => s.LowestFreeVramMib);
    [JsonIgnore] public long? LowestFreeRamMib => Steps.Min(s => s.LowestFreeRamMib);

    // The speed of a test that went wrong must not make an offloaded build recommended.
    internal LocalBuildMeasurement Measured => End == LocalStressEnd.Completed ? new(TokensPerSecond, DropsFrames) : new(null, DropsFrames, Unsafe: true);

    internal static LocalStressRun New(HardwareReport pc, LocalBuildOption option, int context) => new(
        pc.Gpus.FirstOrDefault() is { } gpu ? $"{gpu.Name} ({gpu.DeviceId:x4})" : "", pc.Gpus.FirstOrDefault()?.DriverMajor,
        pc.TotalRamMib, option.Id, option.Build.Revision, option.VramAt(context).CpuExperts, context, "", [], LocalStressEnd.Unfinished);

    // Linux reports a slightly different total after a kernel update.
    internal bool SamePc(LocalStressRun other) => (Card, Driver) == (other.Card, other.Driver)
        && (RamMib == other.RamMib || Math.Abs(RamMib - other.RamMib ?? long.MaxValue) <= 512);

    internal bool Replaces(LocalStressRun other) => SamePc(other) && (Build, Revision, CpuExperts, Context) == (other.Build, other.Revision, other.CpuExperts, other.Context);
}

/// <param name="Index">From 0.</param>
public sealed record LocalStressProgress(string Step, int Index, int Count);

/// <summary>What to try after a crash. Exactly one is set.</summary>
/// <param name="BuildId">A smaller model, for <see cref="LocalAiManager.Choose"/>.</param>
public sealed record LocalStressAdvice(string? BuildId = null, int? Context = null, int? ReserveMib = null);

/// <param name="Progress">Null when no test runs, and until its first step.</param>
/// <param name="LastEnd">How the last test since the start of the app ended.</param>
/// <param name="Result">Saved for the selected build at its context on this PC.</param>
/// <param name="Unfinished">An earlier test that took the PC or the app down. Null once dismissed or tested again.</param>
/// <param name="Lighter">With <paramref name="Unfinished"/>. Null until the first hardware reading.</param>
/// <param name="Measured">What the tests on this PC found, by <see cref="LocalBuildOption.Id"/>.</param>
/// <param name="Results">Every saved test on this PC of a choice that still exists, at any context, the shortest first.</param>
public sealed record LocalStressState(bool Active, LocalStressProgress? Progress, LocalStressEnd? LastEnd, LocalStressRun? Result,
    LocalStressRun? Unfinished, LocalStressAdvice? Lighter, IReadOnlyDictionary<string, LocalBuildMeasurement>? Measured = null,
    IReadOnlyList<LocalStressRun>? Results = null);

/// <summary>Runs the steps and keeps the results. <see cref="LocalAiManager"/> decides when it may run.</summary>
internal sealed class LocalStressTest(string path, IHardwareProbe probe)
{
    /// <summary>Under this the system starts to swap or to kill programs.</summary>
    public const int MinFreeRamMib = 1024;
    private const int Version = 1, ReplyTokens = 200;

    private sealed record Saved(int Version, List<LocalStressRun> Runs);

    private static readonly JsonSerializerOptions Json = new()
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
    };

    private const string HistorySentence = "The rain fell on the old harbour while the boats waited for the morning. ";

    /// <summary>Head-supplied parent-directory fsync for Linux rename durability.</summary>
    internal static Action<string>? DefaultSyncDirectory { get; set; }
    internal Action<string>? SyncDirectory { get; set; }

    private readonly object _lock = new();
    private readonly Lazy<IReadOnlyList<LocalStressRun>> _loaded = new(() => Load(path));
    private volatile IReadOnlyList<LocalStressRun>? _changed;
    private LocalStressRun? _open;   // the running test: on the disk only, so that until it ends the older result counts

    internal TimeSpan StepTime { get; set; } = TimeSpan.FromSeconds(45);
    internal TimeSpan SampleInterval { get; set; } = TimeSpan.FromSeconds(1);
    internal TimeProvider Time { get; set; } = TimeProvider.System;

    public volatile LocalStressProgress? Progress;
    private volatile object? _lastEnd;
    public LocalStressEnd? LastEnd => (LocalStressEnd?)_lastEnd;

    private IReadOnlyList<LocalStressRun> Runs => _changed ?? _loaded.Value;
    public LocalStressRun? Unfinished => Runs.LastOrDefault(r => r is { End: LocalStressEnd.Unfinished, Seen: false });

    public LocalStressRun? Find(HardwareReport pc, LocalBuildOption option, int context)
    {
        var wanted = LocalStressRun.New(pc, option, context);
        return Runs.FirstOrDefault(wanted.Replaces);
    }

    /// <summary>For the picker, by <see cref="LocalBuildOption.Id"/>.</summary>
    public IReadOnlyDictionary<string, LocalBuildMeasurement> Measured(HardwareReport pc, IEnumerable<LocalBuildOption> options, int context) =>
        options.Select(o => (o.Id, Run: Find(pc, o, context))).Where(o => o.Run != null).ToDictionary(o => o.Id, o => o.Run!.Measured);

    /// <summary>For the page: at every context, not only the chosen one.</summary>
    public IReadOnlyList<LocalStressRun> Results(HardwareReport pc, IEnumerable<LocalBuildOption> options) =>
        options.SelectMany(o => Runs.Where(r => LocalStressRun.New(pc, o, r.Context).Replaces(r))).OrderBy(r => r.Context).ToList();

    public void Dismiss()
    {
        lock (_lock)
        {
            _changed = Runs.Select(r => r.End == LocalStressEnd.Unfinished ? r with { Seen = true } : r).ToList();
            Save();
        }
    }

    /// <summary>Deletes saved stress results and clears in-memory state (used by Reset).</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _open = null;
            _changed = [];
            _lastEnd = null;
            Progress = null;
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warning("Local AI stress test: saved results could not be removed ({Error})", ex.Message);
            }
            try { if (File.Exists(path + ".tmp")) File.Delete(path + ".tmp"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Never throws. The load is down when it completes.</summary>
    /// <param name="ask">One reply of the model: false when it failed, and its speed when known.</param>
    public async Task RunAsync(ILocalStressLoad load, LocalBuildOption option, int context, Func<CancellationToken, Task<(bool Answered, double? Speed)>> ask,
        Action changed, CancellationToken stop)
    {
        LocalStressRun? run = null;
        LocalStressEnd end;
        try
        {
            run = LocalStressRun.New(await probe.ReadAsync().WaitAsync(stop).ConfigureAwait(false), option, context) with { Parts = load.Parts };
            end = LocalStressEnd.Completed;
            for (var i = 0; i < load.Steps.Count && end == LocalStressEnd.Completed; i++)
            {
                run = run with { At = load.Steps[i] };
                lock (_lock)
                {
                    _open = run;
                    if (!Save()) { end = LocalStressEnd.CouldNotSave; break; }
                }
                Progress = new(run.At, i, load.Steps.Count);
                changed();
                (end, var step) = await StepAsync(load, run.At, ask, stop).ConfigureAwait(false);
                run = run with { Steps = [.. run.Steps, step] };
                Log.Information("Local AI stress test: {Step} of {Build} at {Context}: {End}, {Frames}, {Speed} tok/s, lowest free {Vram} MiB VRAM and {Ram} MiB RAM",
                    step.Name, option.Id, context, end, step.Frames, step.TokensPerSecond, step.LowestFreeVramMib, step.LowestFreeRamMib);
            }
            stop.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { end = LocalStressEnd.Cancelled; }
        catch (Exception ex)
        {
            Log.Warning(ex, "Local AI stress test: stopped by an error");
            end = LocalStressEnd.LoadFailed;
        }
        lock (_lock)
        {
            if (end is LocalStressEnd.Completed or LocalStressEnd.LowRam or LocalStressEnd.EngineFailed)
                _changed = [.. Runs.Where(r => !run!.Replaces(r)), run! with { End = end }];
            if (_open != null) { _open = null; Save(); }
        }
        (Progress, _lastEnd) = (null, end);
    }

    private async Task<(LocalStressEnd End, LocalStressStep Step)> StepAsync(ILocalStressLoad load, string name,
        Func<CancellationToken, Task<(bool Answered, double? Speed)>> ask, CancellationToken stop)
    {
        using var ending = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var token = ending.Token;
        long? vram = null, ram = null;
        var low = false;
        async Task SampleAsync()
        {
            var pc = await probe.ReadAsync().WaitAsync(token).ConfigureAwait(false);
            vram = new[] { vram, pc.Gpus.FirstOrDefault()?.FreeVramMib }.Min();
            ram = new[] { ram, pc.AvailableRamMib }.Min();
            if (ram < MinFreeRamMib) { low = true; await ending.CancelAsync().ConfigureAwait(false); }
            token.ThrowIfCancellationRequested();
        }
        async Task WatchAsync()
        {
            while (true)
            {
                await Task.Delay(SampleInterval, Time, token).ConfigureAwait(false);
                await SampleAsync().ConfigureAwait(false);
            }
        }

        var end = LocalStressEnd.Completed;
        LocalStressFrames? frames = null;
        List<double> speeds = [];
        Task starting = Task.CompletedTask, watching = Task.CompletedTask;
        try
        {
            await SampleAsync().ConfigureAwait(false);
            watching = WatchAsync();
            starting = load.StartAsync(name, token);
            await starting.WaitAsync(token).ConfigureAwait(false);
            var began = Time.GetTimestamp();
            do
            {
                var (answered, speed) = await ask(token).WaitAsync(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();   // a cancelled reply is not a failed one
                if (!answered) end = LocalStressEnd.EngineFailed;
                else if (speed is { } s && double.IsFinite(s)) speeds.Add(s);
            }
            while (end == LocalStressEnd.Completed && Time.GetElapsedTime(began) < StepTime);
            if (end == LocalStressEnd.Completed) frames = load.Frames;
        }
        catch (OperationCanceledException) when (low && !stop.IsCancellationRequested) { }
        finally
        {
            try { load.Stop(); }   // first: nothing may hold up a panic
            finally
            {
                await ending.CancelAsync().ConfigureAwait(false);
                if (!starting.IsCompleted)
                {
                    await starting.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    load.Stop();   // what that start still put up
                }
                try { await watching.ConfigureAwait(false); }
                catch (OperationCanceledException) { }
            }
        }
        return (low ? LocalStressEnd.LowRam : end, new(name, frames, speeds.Count > 0 ? speeds.Average() : null, vram, ram));
    }

    /// <summary>Scales stress prompt length with context so 64k tests exercise real KV cache allocation and prefill.</summary>
    internal static string PromptFor(int context)
    {
        // Each sentence is ~15 BPE tokens (~18-20 worst-case); /24 fills ~60% of context safely under ReplyTokens.
        var repeats = Math.Clamp((context - ReplyTokens - 1024) / 24, 50, 3000);
        return string.Concat(Enumerable.Repeat(HistorySentence, repeats));
    }

    /// <summary>One real reply. It fails when another engine, or none, runs than <paramref name="endpoint"/>.</summary>
    internal static async Task<(bool Answered, double? Speed)> AskAsync(LocalEndpointSource source, LocalEndpoint endpoint, CancellationToken stop)
    {
        using var turn = await source.EnterAsync(wait: true, stop).ConfigureAwait(false);
        if (turn == null || source.Current != endpoint) return default;
        source.ForgetSpeed();   // an engine that reports none would leave the speed of an older reply
        // The new start keeps the engine from reusing what it read for the last reply.
        var reply = await source.CompleteAsync([new("user", $"{Guid.NewGuid():N}. {PromptFor(endpoint.ContextTokens)}\nContinue this story in 300 words.")],
            ReplyTokens, null, rejectTruncated: false, stop).ConfigureAwait(false);
        return (reply != null, source.TokensPerSecond);
    }

    /// <summary>A smaller model when one fits, else a shorter context, else more VRAM kept free.</summary>
    internal static LocalStressAdvice Lighter(LocalStressRun crashed, IReadOnlyList<LocalBuildOption> options,
        IReadOnlyDictionary<string, LocalBuildMeasurement> measured, int reserveMib)
    {
        var was = options.FirstOrDefault(o => o.Id == crashed.Build)?.VramAt(crashed.Context);
        // Both at the context of the crash: at a shorter one the same model would look smaller than itself.
        var smaller = was == null ? null : options.FirstOrDefault(o => o.Verdict == LocalBuildVerdict.Fits
            && o.VramAt(crashed.Context) is var need && need.Mib < was.Mib && need.RamMib <= was.RamMib && measured.GetValueOrDefault(o.Id)?.Unsafe != true);
        return smaller != null ? new(BuildId: smaller.Id)
            : crashed.Context > LocalAiManager.MinContext ? new(Context: Math.Max(LocalAiManager.MinContext, crashed.Context / 2))
            : new(ReserveMib: reserveMib + 1024);
    }

    // ---- File ----

    private static IReadOnlyList<LocalStressRun> Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return [];
            var saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(path), Json);
            if (saved is { Version: Version } && saved.Runs.All(r => r is not null && r.Steps.All(s => s is not null))) return saved.Runs;
            Log.Warning("Local AI stress test: the saved results are of another version or damaged, and are ignored");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Warning("Local AI stress test: the saved results cannot be read ({Error})", ex.GetType().Name);
        }
        return [];
    }

    /// <summary>On the disk itself when it returns true. The caller holds the lock.</summary>
    private bool Save()
    {
        var runs = _open is { } open ? Runs.Where(r => !open.Replaces(r)).Append(open) : Runs;
        try
        {
            var temp = path + ".tmp";
            using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, new Saved(Version, runs.ToList()), Json);
                file.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
            // Linux rename durability requires fsync on the parent directory (wired by the head); fsync the file as fallback.
            if ((SyncDirectory ?? DefaultSyncDirectory) is { } syncDir && Path.GetDirectoryName(path) is { Length: > 0 } dir)
                syncDir(dir);
            else
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read);
                file.Flush(flushToDisk: true);
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning("Local AI stress test: the results cannot be saved ({Error})", ex.GetType().Name);
            return false;
        }
    }
}
