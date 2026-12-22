using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.LocalLlm;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>Runs an engine server that cannot outlive the app: a kill-on-close job on Windows, a watchdog in the server's own
/// process group on Linux. Also compiled into Tests/CCP.SingleInstance.Probe, so it uses nothing but EngineProcess.cs and
/// WindowsHelperJob.cs.</summary>
internal sealed class LocalEngineProcessHost(string recordPath) : IEngineProcessHost
{
    // setsid execs without forking and the shell execs the server, so our child's pid is the server's pid and its group.
    // The background reader holds the app's pipe: it ends when the app is gone, however the app died, and takes the group along.
    private const string GuardScript =
        "exec 3<&0; { read -r _ <&3; kill -9 -$$; } </dev/null >/dev/null 2>&1 & exec 3<&-; exec \"$@\" </dev/null";

    private static readonly TimeSpan KillWait = TimeSpan.FromSeconds(10);

    internal sealed record Identity(int Pid, long Started, string Executable);
    internal sealed record Record(Identity Server, Identity? App);

    public IEngineProcess Start(EngineLaunch launch)
    {
        if (!File.Exists(launch.Executable)) throw new FileNotFoundException("The engine is not installed.", launch.Executable);
        KillLeftover();
        return new Running(launch, recordPath);
    }

    /// <summary>Ends the server of an earlier run, only when pid, start time and executable all match what that run recorded
    /// and the app that started it is gone: a second copy of the app may be using it.</summary>
    internal bool KillLeftover()
    {
        Record? record;
        try { record = JsonSerializer.Deserialize<Record>(File.ReadAllText(recordPath)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return false; }
        if (record?.App is { } app && app.Pid != Environment.ProcessId && Identify(app.Pid) == app) return false;
        var known = record?.Server;
        if (known is not { Pid: > 1 } || Identify(known.Pid) != known) { File.Delete(recordPath); return false; }
        Process leftover;
        try { leftover = Process.GetProcessById(known.Pid); }
        catch (ArgumentException) { File.Delete(recordPath); return false; }   // it ended since the line above
        using var process = leftover;
        if (OperatingSystem.IsWindows()) process.Kill(entireProcessTree: true);
        else { SendSignal(known.Pid, SigKill); SendSignal(-known.Pid, SigKill); }
        if (!process.WaitForExit(KillWait)) throw new TimeoutException("The engine of an earlier run does not stop.");
        File.Delete(recordPath);
        return true;
    }

    /// <summary>Null when the process is gone or not ours to read.</summary>
    internal static Identity? Identify(int pid)
    {
        try
        {
            if (OperatingSystem.IsLinux())
            {
                // The kernel's start tick: Process.StartTime is an estimate that differs between two readers.
                var stat = File.ReadAllText($"/proc/{pid}/stat");
                var started = long.Parse(stat[(stat.LastIndexOf(')') + 2)..].Split(' ')[19]);
                return new FileInfo($"/proc/{pid}/exe").LinkTarget is { } exe ? new(pid, started, exe) : null;
            }
            using var process = Process.GetProcessById(pid);
            return process.MainModule?.FileName is { } path ? new(pid, process.StartTime.ToUniversalTime().Ticks, path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or InvalidOperationException or Win32Exception) { return null; }
    }

    private const int SigKill = 9, SigTerm = 15;
    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int SendSignal(int pid, int signal);

    private sealed class Running : IEngineProcess
    {
        private const int TailLines = 40, MaxLineChars = 512;
        private readonly Queue<string> _tail = new();
        private readonly Process _process;
        private readonly IDisposable? _job;
        private readonly string _recordPath;
        private readonly int _pid;
        private readonly TaskCompletionSource<int> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Running(EngineLaunch launch, string recordPath)
        {
            _recordPath = recordPath;
            var windows = OperatingSystem.IsWindows();
            var setsid = File.Exists("/usr/bin/setsid") ? "/usr/bin/setsid" : "setsid";
            var start = new ProcessStartInfo(windows ? launch.Executable : setsid)
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = launch.WorkingDirectory,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            if (!windows) foreach (var arg in new[] { "/bin/sh", "-c", GuardScript, "sh", launch.Executable }) start.ArgumentList.Add(arg);
            foreach (var arg in launch.Arguments) start.ArgumentList.Add(arg);
            foreach (var (key, value) in launch.Environment) start.Environment[key] = value;

            _process = new Process { StartInfo = start };
            _process.OutputDataReceived += Keep;
            _process.ErrorDataReceived += Keep;
            _process.Exited += (_, _) => _ = Task.Run(CleanUpAsync);
            try
            {
                _process.Start();
                _pid = _process.Id;
                _job = WindowsHelperJob.Attach(_process);
                // An undrained pipe fills up and freezes the server (#1079).
                _process.BeginOutputReadLine();
                _process.BeginErrorReadLine();
                _process.EnableRaisingEvents = true;   // last: a server that is already gone raises Exited here
            }
            catch
            {
                if (_pid != 0)
                {
                    if (!OperatingSystem.IsWindows()) SendSignal(_pid, SigKill);   // right after start there may be no group yet
                    KillTree();
                }
                _process.Dispose();
                throw;
            }
        }

        public Task<int> Exited => _exited.Task;
        public IReadOnlyList<string> OutputTail { get { lock (_tail) return _tail.ToArray(); } }

        public void MarkReady()
        {
            // Not earlier: until the shell has exec'd the server, the pid still shows the shell's path.
            try
            {
                if (Identify(_pid) is not { } identity) return;
                Directory.CreateDirectory(Path.GetDirectoryName(_recordPath)!);
                File.WriteAllText(_recordPath, JsonSerializer.Serialize(new Record(identity, Identify(Environment.ProcessId))));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { Serilog.Log.Warning(ex, "Local AI engine: could not record the server's identity"); }
        }

        public async Task StopAsync(TimeSpan grace)
        {
            // Windows has no polite stop for a process without a window.
            if (!OperatingSystem.IsWindows() && grace > TimeSpan.Zero && !_exited.Task.IsCompleted)
            {
                SendSignal(_pid, SigTerm);
                await Task.WhenAny(_exited.Task, Task.Delay(grace)).ConfigureAwait(false);
            }
            if (!_exited.Task.IsCompleted)
            {
                if (!OperatingSystem.IsWindows()) SendSignal(_pid, SigKill);   // right after the start there is no group yet
                KillTree();
            }
            await _exited.Task.WaitAsync(KillWait).ConfigureAwait(false);
        }

        private void KillTree()
        {
            if (OperatingSystem.IsWindows()) _job?.Dispose();
            else SendSignal(-_pid, SigKill);
        }

        private async Task CleanUpAsync()
        {
            int code = -1;
            try
            {
                code = _process.ExitCode;
                KillTree();   // the watchdog and any worker the server left behind
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _process.WaitForExitAsync(limit.Token).ConfigureAwait(false);   // the last output lines
            }
            catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException) { }
            try { File.Delete(_recordPath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            _process.Dispose();
            _exited.TrySetResult(code);
        }

        private void Keep(object sender, DataReceivedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            lock (_tail)
            {
                _tail.Enqueue(e.Data.Length > MaxLineChars ? e.Data[..MaxLineChars] : e.Data);
                if (_tail.Count > TailLines) _tail.Dequeue();
            }
        }
    }
}
