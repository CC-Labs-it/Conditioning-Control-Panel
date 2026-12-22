using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Platform;

Serilog.Log.Logger = new Serilog.LoggerConfiguration().WriteTo.Sink(new ProbeLog()).CreateLogger();

// Isolated apphost running the production gate. No UI, real process selection and Kill().
if (args[0] is "marker" or "unknown")
{
    using var marker = args[0] == "marker" ? SingleInstance.RegisterProfileMarker(SingleInstance.SandboxSuffix()) : null;
    Console.WriteLine("READY");
    Console.ReadLine();
    return;
}
// An app that owns an engine server; the test kills this process and looks whether the server went with it.
if (args[0] == "engine")
{
    var server = new LocalEngineProcessHost(args[1]).Start(new(args[2], args[3..], new System.Collections.Generic.Dictionary<string, string>(),
        Path.GetTempPath(), new Uri("http://127.0.0.1/")));
    while (server.OutputTail.Count == 0) await Task.Delay(20);
    Console.WriteLine(server.OutputTail[0]);
    Console.ReadLine();
    return;
}
SingleInstance.ShowAckTimeoutMs = 500;
SingleInstance.OlderExitWait = TimeSpan.FromSeconds(1);
// Every copy of the probe is the same file, so a test writes the build number beside it.
SingleInstance.BuildOf = exe => Path.Combine(Path.GetDirectoryName(exe)!, "build.txt") is var f && File.Exists(f)
    ? Version.Parse(File.ReadAllText(f)) : null;
// A frozen app: the UI thread that would act on the first SIGTERM never runs, nor does the second one end it.
using var deaf = args[0] == "frozen" && !OperatingSystem.IsWindows()
    ? PosixSignalRegistration.Create(PosixSignal.SIGTERM, c => c.Cancel = true) : null;
// "racing" (Windows): a takeover waits up to 3 s for a second takeover of the same profile before the real kill,
// so a relaunch that could reach the hung copy beside it always does. The kill itself is never replaced.
System.Threading.EventWaitHandle? entered = null;
if (args[0] == "racing" && OperatingSystem.IsWindows())
{
    var name = "CCP_ProbeTakeover" + SingleInstance.SandboxSuffix();
    var second = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.ManualReset, name);
    var kill = SingleInstance.KillStale;
    SingleInstance.KillStale = () =>
    {
        // The first takeover to get here creates the marker (kept open for the life of the process) and waits.
        entered = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.ManualReset, name + "_in", out bool first);
        if (first) second.WaitOne(TimeSpan.FromSeconds(3));
        else second.Set();
        return kill();
    };
}
var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
// Row C89: a healthy copy prints SHOWN for every request it shows, so a test can tell which copy a relaunch reached.
using var instance = SingleInstance.Claim(SingleInstance.SandboxSuffix(),
    _ => args[0] is "wedged" or "frozen" ? never.Task : Shown());
Task Shown()
{
    if (args[0] == "healthy") Console.WriteLine("SHOWN");
    return Task.CompletedTask;
}
if (instance == null) { Console.WriteLine("ACKED"); return; }
instance.EndStartupPhase();
Console.WriteLine("READY");
Console.ReadLine();
GC.KeepAlive(entered);

sealed class ProbeLog : Serilog.Core.ILogEventSink
{
    public void Emit(Serilog.Events.LogEvent message) => Console.Error.WriteLine(message.RenderMessage());
}
