using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace ConditioningControlPanel.Services.LocalLlm;

public enum EngineState { Stopped, Starting, Ready, Restarting, Broken }

public enum EngineFault { None, CouldNotStart, ExitedEarly, StartTimeout, Crashed, Stuck, CouldNotStop }

/// <summary><paramref name="Output"/> holds the server's last lines at the moment of the fault: for the screen, never for the log.</summary>
public sealed record EngineStatus(EngineState State, EngineFault Fault = EngineFault.None, int? ExitCode = null,
    IReadOnlyList<string>? Output = null);

public sealed record EngineTimings
{
    /// <summary>Generous: a model that runs partly from RAM took 3 minutes on a fast disk.</summary>
    public TimeSpan StartTimeout { get; init; } = TimeSpan.FromMinutes(10);
    public TimeSpan HealthTimeout { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(500);
    public TimeSpan StopGrace { get; init; } = TimeSpan.FromSeconds(2);
    /// <summary>Time between two health checks of a ready server, and how long each one waits for an answer.</summary>
    public TimeSpan CheckInterval { get; init; } = TimeSpan.FromSeconds(10);
    /// <summary>With <see cref="CheckInterval"/>: 30 s without any answer. A server under full load answers late, not never.</summary>
    public int MissesUntilStuck { get; init; } = 3;
}

/// <summary>Keeps one engine server running: ready only once it answers, restarted when it crashes or hangs, broken when that
/// does not help. A server that never became ready is retried only when another program took its port: a missing library or too
/// little VRAM fails the same way again.</summary>
public sealed class EngineSupervisor(IEngineProcessHost host, HttpClient http, EngineTimings? timings = null, TimeProvider? time = null)
{
    public const int MaxRestarts = 3;
    public static readonly TimeSpan RestartWindow = TimeSpan.FromMinutes(10);

    private readonly EngineTimings _timings = timings ?? new();
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly object _lock = new();
    private CancellationTokenSource? _stop;   // non-null while a run is active
    private Task _run = Task.CompletedTask;
    private TaskCompletionSource<EngineStatus> _settled = NewSignal<EngineStatus>();
    private (Uri Health, TaskCompletionSource<bool> Stuck, CancellationToken Stop)? _ready;   // the server that is ready now

    public EngineStatus Status { get; private set; } = new(EngineState.Stopped);

    /// <summary>May be raised on any thread.</summary>
    public event Action<EngineStatus>? Changed;

    /// <summary>Starts the server and returns the first Ready, Broken or Stopped status. Stop a running one first.</summary>
    public Task<EngineStatus> StartAsync(EngineLaunch launch)
    {
        Check(launch);
        return StartAsync(_ => launch, choosePort: false);
    }

    /// <summary>The same on a free port, with a new port for every restart. A port that another program takes before the
    /// server has it counts as a restart too.</summary>
    /// <param name="launchOn">Describes the server on the given port. Called for every launch, on any thread.</param>
    public Task<EngineStatus> StartAsync(Func<int, EngineLaunch> launchOn) => StartAsync(launchOn, choosePort: true);

    private Task<EngineStatus> StartAsync(Func<int, EngineLaunch> launchOn, bool choosePort)
    {
        lock (_lock)
        {
            if (_stop != null) throw new InvalidOperationException("The engine is already running.");
            var stop = (_stop = new CancellationTokenSource()).Token;
            _settled = NewSignal<EngineStatus>();
            _run = Task.Run(() => RunAsync(launchOn, choosePort, stop));
            return _settled.Task;
        }
    }

    /// <summary>Completes when the server is gone. Works in every state, also during a start.</summary>
    public async Task StopAsync()
    {
        CancellationTokenSource? stop;
        Task run;
        lock (_lock) { stop = _stop; run = _run; }
        if (stop != null)
            try { await stop.CancelAsync().ConfigureAwait(false); }
            catch (Exception ex) { Log.Warning(ex, "Local AI engine: stop cancellation failed"); }
        await run.ConfigureAwait(false);
        var stopped = new EngineStatus(EngineState.Stopped);
        lock (_lock)
        {
            if (_stop != null || Status is not { State: EngineState.Broken, Fault: not EngineFault.CouldNotStop }) return;
            Store(stopped);
        }
        Announce(stopped);
    }

    /// <summary>A caller waited too long for a reply. True when the server was stuck and is being replaced; false when it
    /// still answers its health check (so the reply is only slow) or was not ready.</summary>
    public async Task<bool> ReplyTimedOutAsync()
    {
        (Uri Health, TaskCompletionSource<bool> Stuck, CancellationToken Stop)? asked;
        lock (_lock) asked = _ready;
        if (asked is not { } server) return false;
        try
        {
            for (int miss = 0; miss < _timings.MissesUntilStuck; miss++)
            {
                if (server.Stop.IsCancellationRequested) return false;
                // Any HTTP response (including 503) means the server process is alive, not frozen.
                if (await AskAsync(server.Health, _timings.HealthTimeout, server.Stop).ConfigureAwait(false) != null) return false;
                if (miss + 1 < _timings.MissesUntilStuck)
                    await Task.Delay(_timings.CheckInterval, _time, server.Stop).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { return false; }
        server.Stuck.TrySetResult(true);
        return true;
    }

    private async Task RunAsync(Func<int, EngineLaunch> launchOn, bool choosePort, CancellationToken stop)
    {
        var restarts = new Queue<long>();
        bool wasReady = false;
        EngineStatus end;
        Set(new(EngineState.Starting));
        while (true)
        {
            IEngineProcess? process = null;
            EngineStatus failure;
            int port = 0;
            try
            {
                stop.ThrowIfCancellationRequested();
                if (choosePort) port = FreePort();
                var launch = launchOn(port);
                Check(launch);
                process = host.Start(launch);
                failure = await WatchAsync(process, launch.HealthUrl, () => wasReady = true, stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { failure = new(EngineState.Stopped); }
            catch (Exception ex)
            {
                Log.Warning(ex, "Local AI engine: could not start or watch the server");
                failure = new(EngineState.Broken, EngineFault.CouldNotStart, Output: new[] { ex.Message });
            }
            finally { lock (_lock) _ready = null; }

            while (restarts.TryPeek(out var oldest) && _time.GetElapsedTime(oldest) >= RestartWindow) restarts.Dequeue();
            bool canRecover = wasReady || (choosePort && failure.Fault == EngineFault.ExitedEarly && IsTaken(port));
            bool restart = failure.State != EngineState.Stopped && canRecover && restarts.Count < MaxRestarts;
            if (restart)
            {
                restarts.Enqueue(_time.GetTimestamp());
                Set(failure with { State = EngineState.Restarting });
            }
            try
            {
                if (process != null)
                    await process.StopAsync(failure.State == EngineState.Stopped ? _timings.StopGrace : TimeSpan.Zero).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // A second server beside one that will not die would take the VRAM twice.
                Log.Warning(ex, "Local AI engine: the server could not be stopped");
                end = new(EngineState.Broken, EngineFault.CouldNotStop, Output: process!.OutputTail);
                break;
            }
            if (restart) continue;
            end = stop.IsCancellationRequested ? new(EngineState.Stopped) : failure;
            break;
        }
        // One step, so a new start never gets this status; before the event, so that a handler can start again at once.
        lock (_lock) { _stop = null; Store(end); }
        Announce(end);
    }

    private async Task<EngineStatus> WatchAsync(IEngineProcess process, Uri health, Action onReady, CancellationToken stop)
    {
        EngineStatus Failed(EngineFault fault) => new(EngineState.Broken, fault,
            process.Exited.IsCompleted ? process.Exited.Result : null, process.OutputTail);

        var started = _time.GetTimestamp();
        while (true)
        {
            bool healthy = await AskAsync(health, _timings.HealthTimeout, stop).ConfigureAwait(false) == true;
            if (process.Exited.IsCompleted) return Failed(EngineFault.ExitedEarly);
            if (healthy) break;
            if (_time.GetElapsedTime(started) >= _timings.StartTimeout) return Failed(EngineFault.StartTimeout);
            await Task.WhenAny(process.Exited, Task.Delay(_timings.PollInterval, stop)).ConfigureAwait(false);
            stop.ThrowIfCancellationRequested();
        }

        var stuck = NewSignal<bool>();
        process.MarkReady();
        onReady();
        using var watching = CancellationTokenSource.CreateLinkedTokenSource(stop);
        lock (_lock) _ready = (health, stuck, watching.Token);
        Set(new(EngineState.Ready));
        var frozen = UntilFrozenAsync(health, watching.Token);
        try { await Task.WhenAny(process.Exited, stuck.Task, frozen).WaitAsync(stop).ConfigureAwait(false); }
        finally
        {
            lock (_lock) _ready = null;
            await watching.CancelAsync().ConfigureAwait(false);
            await frozen.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        stop.ThrowIfCancellationRequested();   // a stop ends the checks too, and must not look like a frozen server
        return Failed(process.Exited.IsCompleted ? EngineFault.Crashed : EngineFault.Stuck);
    }

    /// <summary>Completes when a ready server gave no answer several times in a row.</summary>
    private async Task UntilFrozenAsync(Uri health, CancellationToken stop)
    {
        var last = _time.GetUtcNow();
        for (int misses = 0; misses < _timings.MissesUntilStuck;)
        {
            var pause = Task.Delay(_timings.CheckInterval, _time, stop);
            // An error is an answer too: tabbyAPI keeps saying 503 after one failed reply, and still works.
            bool answered = await AskAsync(health, _timings.CheckInterval, stop).ConfigureAwait(false) != null;
            // Two results are at most two intervals apart, unless the PC slept. Wall clock: the monotonic one stops in sleep on Linux.
            var now = _time.GetUtcNow();
            bool slept = now - last > _timings.CheckInterval * 2.5;
            last = now;
            misses = answered || slept ? 0 : misses + 1;
            if (misses > 0) Log.Debug("Local AI engine: no answer to health check, {Misses} in a row", misses);
            await pause.ConfigureAwait(false);
        }
    }

    /// <summary>True: healthy. False: it answered with an error. Null: no answer within the limit.</summary>
    private async Task<bool?> AskAsync(Uri url, TimeSpan within, CancellationToken stop)
    {
        using var late = new CancellationTokenSource(within, _time);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop, late.Token);
        try
        {
            using var answer = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            return answer.IsSuccessStatusCode;   // llama.cpp answers 503 while the model loads
        }
        catch (HttpRequestException) { return null; }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { return null; }
    }

    private static void Check(EngineLaunch launch)
    {
        if (!Path.IsPathFullyQualified(launch.Executable)) throw new ArgumentException("The engine path must be absolute.", nameof(launch));
        if (!SandboxNet.IsLoopbackLiteral(launch.HealthUrl)) throw new ArgumentException("The engine must listen on this PC only.", nameof(launch));
    }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    private static bool IsTaken(int port)
    {
        try
        {
            // Exclusive: Windows otherwise allows this beside a program that listens on every address.
            using var probe = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
            probe.Start();
            return false;
        }
        catch (SocketException) { return true; }   // Windows says "access denied" for some taken ports
    }

    private void Set(EngineStatus status)
    {
        lock (_lock) Store(status);
        Announce(status);
    }

    /// <summary>The caller holds the lock.</summary>
    private void Store(EngineStatus status)
    {
        Status = status;
        if (status.State is not (EngineState.Starting or EngineState.Restarting)) _settled.TrySetResult(status);
    }

    private void Announce(EngineStatus status)
    {
        Log.Information("Local AI engine: {State} {Fault} {ExitCode}", status.State, status.Fault, status.ExitCode);
        try { Changed?.Invoke(status); }
        catch (Exception ex) { Log.Warning(ex, "Local AI engine: a status listener failed"); }
    }

    private static TaskCompletionSource<T> NewSignal<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
