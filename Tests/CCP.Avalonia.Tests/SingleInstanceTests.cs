using System;
using System.Linq;
using System.IO.Pipes;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests
{
    /// <summary>WPF App.xaml.cs:1819-1899: a second launch asks the primary to show, waits for the ack, exits.</summary>
    public class SingleInstanceTests
    {
        /// <summary>The Windows preview runs beside WPF (owner, 2026-11-26): its own mutex and pipe, so neither app
        /// wakes, blocks or kills the other. A sandbox still wins, and a plain build keeps WPF's exact names.</summary>
        [Fact]
        public void ThePreviewHoldsItsOwnNames()
        {
            Assert.Equal("", SingleInstance.SuffixFor(null, preview: false));
            Assert.Equal("", SingleInstance.SuffixFor("", preview: false));
            Assert.Equal("_Preview", SingleInstance.SuffixFor(null, preview: true));
            Assert.Equal(SingleInstance.PreviewSuffix, SingleInstance.SuffixFor("", preview: true));
            var sandbox = SingleInstance.SuffixFor(@"C:\sandbox", preview: false);
            Assert.Equal(13, sandbox.Length);
            Assert.Equal(sandbox, SingleInstance.SuffixFor(@"C:\sandbox", preview: true));
            Assert.Equal("ConditioningControlPanel_SingleInstance_Mutex_Preview", SingleInstance.MutexName + SingleInstance.PreviewSuffix);
        }

        [Fact]
        public void SecondLaunchRaisesThePrimaryAndExits()
        {
            var suffix = "_test_" + Guid.NewGuid().ToString("N")[..8];
            int shown = 0;
            using var primary = SingleInstance.Claim(suffix, _ => { Interlocked.Increment(ref shown); return Task.CompletedTask; });
            Assert.NotNull(primary);
            primary!.EndStartupPhase();

            // A mutex is thread-owned, so the second launch claims from another thread, as another process would.
            SingleInstance? second = null;
            var t = new Thread(() => second = SingleInstance.Claim(suffix, _ => Task.CompletedTask));
            t.Start();
            Assert.True(t.Join(TimeSpan.FromSeconds(20)));

            Assert.Null(second);
            Assert.Equal(1, Volatile.Read(ref shown));
        }

        /// <summary>WPF App.xaml.cs:2138-2154: a primary that takes the request but never acks is wedged; the
        /// second launch kills it (KillStaleInstances) and runs. A healthy primary is never killed.</summary>
        [Fact]
        public void AWedgedPrimaryIsKilledAndAHealthyOneIsNot()
        {
            var savedKill = SingleInstance.KillStale;
            var savedAck = SingleInstance.ShowAckTimeoutMs;
            var savedWait = SingleInstance.StaleTakeoverWait;
            var (savedKillUnowned, savedClose) = (SingleInstance.KillUnowned, SingleInstance.CloseOlder);
            int kills = 0;
            SingleInstance.KillStale = () => { Interlocked.Increment(ref kills); return 1; };
            SingleInstance.ShowAckTimeoutMs = 500;
            SingleInstance.StaleTakeoverWait = TimeSpan.FromMilliseconds(100);
            using var wedge = new ManualResetEventSlim();
            try
            {
                SingleInstance.KillUnowned = () => 0;   // row C89: stand-ins, nothing real is ended
                SingleInstance.CloseOlder = () => 0;
                // Healthy: acked, no kill.
                var suffix = "_test_" + Guid.NewGuid().ToString("N")[..8];
                using (var healthy = SingleInstance.Claim(suffix, _ => Task.CompletedTask))
                {
                    healthy!.EndStartupPhase();
                    var h = new Thread(() => SingleInstance.Claim(suffix, _ => Task.CompletedTask));
                    h.Start();
                    Assert.True(h.Join(TimeSpan.FromSeconds(20)));
                }
                Assert.Equal(0, Volatile.Read(ref kills));

                // Wedged: the show never returns, so no ack; the second launch kills and runs (unowned).
                suffix = "_test_" + Guid.NewGuid().ToString("N")[..8];
                using var primary = SingleInstance.Claim(suffix, _ => Task.Run(() => wedge.Wait()));
                primary!.EndStartupPhase();
                SingleInstance? second = null;
                var t = new Thread(() => second = SingleInstance.Claim(suffix, _ => Task.CompletedTask));
                t.Start();
                Assert.True(t.Join(TimeSpan.FromSeconds(20)));
                Assert.Equal(1, Volatile.Read(ref kills));
                Assert.NotNull(second);
                second!.Dispose();

                // A throwing kill still lets the launch run (WPF falls through on any takeover failure).
                // A fresh wedged primary: the first one's listener is still stuck in its show.
                SingleInstance.KillStale = () => { Interlocked.Increment(ref kills); throw new InvalidOperationException("denied"); };
                suffix = "_test_" + Guid.NewGuid().ToString("N")[..8];
                using var primary2 = SingleInstance.Claim(suffix, _ => Task.Run(() => wedge.Wait()));
                primary2!.EndStartupPhase();
                t = new Thread(() => second = SingleInstance.Claim(suffix, _ => Task.CompletedTask));
                t.Start();
                Assert.True(t.Join(TimeSpan.FromSeconds(20)));
                Assert.Equal(2, Volatile.Read(ref kills));
                Assert.NotNull(second);
                second!.Dispose();


            }
            finally
            {
                wedge.Set();
                SingleInstance.KillStale = savedKill;
                SingleInstance.ShowAckTimeoutMs = savedAck;
                SingleInstance.StaleTakeoverWait = savedWait;
                (SingleInstance.KillUnowned, SingleInstance.CloseOlder) = (savedKillUnowned, savedClose);
            }
        }

        /// <summary>Row C83 b (rows C73 and C83): the send gate is held across the takeover; a kill that throws while the
        /// gate is held still releases it, so a launch queued behind it gets the gate while the claiming launch runs on.
        /// The claiming thread stays alive, so an unreleased gate is held, not abandoned.</summary>
        [Fact]
        public void AThrowingKillOnTheGatePathStillReleasesTheSendGate()
        {
            var savedKill = SingleInstance.KillStale;
            var savedAck = SingleInstance.ShowAckTimeoutMs;
            var savedWait = SingleInstance.StaleTakeoverWait;
            using var wedge = new ManualResetEventSlim();
            using var claimed = new ManualResetEventSlim();
            using var leave = new ManualResetEventSlim();
            SingleInstance? second = null;
            Thread? launch = null;
            int kills = 0;
            var (savedKillUnowned, savedClose) = (SingleInstance.KillUnowned, SingleInstance.CloseOlder);
            try
            {
                SingleInstance.KillUnowned = () => 0;   // row C89: stand-ins, nothing real is ended
                SingleInstance.CloseOlder = () => 0;
                SingleInstance.KillStale = () => { Interlocked.Increment(ref kills); throw new InvalidOperationException("denied"); };
                SingleInstance.ShowAckTimeoutMs = 500;
                SingleInstance.StaleTakeoverWait = TimeSpan.FromMilliseconds(100);
                var suffix = "_test_" + Guid.NewGuid().ToString("N")[..8];
                var pipe = FixturePipe(suffix);
                using var primary = SingleInstance.Claim(suffix, _ => Task.Run(() => wedge.Wait()));
                primary!.EndStartupPhase();
                // A queued launch's handle, open before the takeover: the gate outlives the claiming launch's own handle.
                using var gate = SingleInstance.UnixMutexOptions() is { } options
                    ? new Mutex(false, pipe + "_send", options) : new Mutex(false, pipe + "_send");
                launch = new Thread(() => { second = SingleInstance.Claim(suffix, _ => Task.CompletedTask); claimed.Set(); leave.Wait(); })
                    { IsBackground = true };
                launch.Start();
                Assert.True(claimed.Wait(TimeSpan.FromSeconds(20)));
                Assert.Equal(1, Volatile.Read(ref kills));
                Assert.NotNull(second);
                bool taken;
                try { taken = gate.WaitOne(TimeSpan.FromSeconds(10)); }
                catch (AbandonedMutexException) { taken = false; }   // held by a launch that never let go
                Assert.True(taken);
                gate.ReleaseMutex();
            }
            finally
            {
                leave.Set();
                launch?.Join(TimeSpan.FromSeconds(10));
                second?.Dispose();
                wedge.Set();
                SingleInstance.KillStale = savedKill;
                SingleInstance.ShowAckTimeoutMs = savedAck;
                SingleInstance.StaleTakeoverWait = savedWait;
                (SingleInstance.KillUnowned, SingleInstance.CloseOlder) = (savedKillUnowned, savedClose);
            }
        }

        /// <summary>Row C90 a: the test above pins the release on the normal return (its throwing kill is caught inside
        /// the takeover). Here a throw leaves Claim while the send gate is held: the wait for the mutex after the
        /// takeover is handed a timeout it refuses (the existing <see cref="SingleInstance.StaleTakeoverWait"/> seam),
        /// so only the finally can let the gate go. The claiming thread stays alive, so an unreleased gate is held, not
        /// abandoned. No process is closed or killed: both seams are stand-ins.</summary>
        [Fact]
        public void AThrowOutOfTheTakeoverStillReleasesTheSendGate()
        {
            var (savedKill, savedClose, savedAck, savedWait) = (SingleInstance.KillStale, SingleInstance.CloseOlder,
                SingleInstance.ShowAckTimeoutMs, SingleInstance.StaleTakeoverWait);
            using var wedge = new ManualResetEventSlim();
            using var claimed = new ManualResetEventSlim();
            using var leave = new ManualResetEventSlim();
            Exception? thrown = null;
            Thread? launch = null;
            int kills = 0;
            try
            {
                SingleInstance.KillStale = () => { Interlocked.Increment(ref kills); return 0; };
                SingleInstance.CloseOlder = () => 0;
                SingleInstance.ShowAckTimeoutMs = 500;
                var suffix = "_test_" + Guid.NewGuid().ToString("N")[..8];
                var pipe = FixturePipe(suffix);
                using var primary = SingleInstance.Claim(suffix, _ => Task.Run(() => wedge.Wait()));
                primary!.EndStartupPhase();
                // A queued launch's handle, open before the takeover: the gate outlives the claiming launch's own handle.
                using var gate = SingleInstance.UnixMutexOptions() is { } options
                    ? new Mutex(false, pipe + "_send", options) : new Mutex(false, pipe + "_send");
                SingleInstance.StaleTakeoverWait = TimeSpan.FromMilliseconds(-2);   // WaitOne refuses it and throws
                launch = new Thread(() =>
                {
                    try { SingleInstance.Claim(suffix, _ => Task.CompletedTask)?.Dispose(); }
                    catch (Exception ex) { thrown = ex; }
                    claimed.Set();
                    leave.Wait();
                }) { IsBackground = true };
                launch.Start();
                Assert.True(claimed.Wait(TimeSpan.FromSeconds(20)));
                Assert.Equal(1, Volatile.Read(ref kills));                  // the takeover ran with the gate held
                Assert.IsType<ArgumentOutOfRangeException>(thrown);          // and the throw left Claim
                bool taken;
                try { taken = gate.WaitOne(TimeSpan.FromSeconds(10)); }
                catch (AbandonedMutexException) { taken = false; }   // held by a launch that never let go
                Assert.True(taken);
                gate.ReleaseMutex();
            }
            finally
            {
                leave.Set();
                launch?.Join(TimeSpan.FromSeconds(10));
                wedge.Set();
                (SingleInstance.KillStale, SingleInstance.CloseOlder, SingleInstance.ShowAckTimeoutMs, SingleInstance.StaleTakeoverWait)
                    = (savedKill, savedClose, savedAck, savedWait);
            }
        }

        /// <summary>WPF App.xaml.cs:2177-2185: a cold start acks before its UI can show the request.</summary>
        [Fact]
        public void ColdStartupAcksBeforeShowingWithoutKillingThePrimary()
        {
            var savedKill = SingleInstance.KillStale;
            var savedAck = SingleInstance.ShowAckTimeoutMs;
            var savedWait = SingleInstance.StaleTakeoverWait;
            var show = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int kills = 0;
            try
            {
                SingleInstance.KillStale = () => { Interlocked.Increment(ref kills); return 0; };
                SingleInstance.ShowAckTimeoutMs = 500;
                SingleInstance.StaleTakeoverWait = TimeSpan.FromMilliseconds(100);
                var suffix = "_test_" + Guid.NewGuid().ToString("N")[..8];
                using var primary = SingleInstance.Claim(suffix, _ => show.Task);
                SingleInstance? second = null;
                var launch = new Thread(() => second = SingleInstance.Claim(suffix, _ => Task.CompletedTask)) { IsBackground = true };
                launch.Start();
                Assert.True(launch.Join(TimeSpan.FromSeconds(10)));
                Assert.Null(second);
                Assert.Equal(0, Volatile.Read(ref kills));
                Assert.False(show.Task.IsCompleted);
            }
            finally
            {
                show.TrySetResult();
                SingleInstance.KillStale = savedKill;
                SingleInstance.ShowAckTimeoutMs = savedAck;
                SingleInstance.StaleTakeoverWait = savedWait;
            }
        }

        /// <summary>WPF App.xaml.cs:2147-2154: after termination, the new primary owns the mutex and answers relaunches.</summary>
        [Fact]
        public void TakeoverAcquiresTheReleasedMutexAndAnswersRelaunches()
        {
            var savedKill = SingleInstance.KillStale;
            var savedAck = SingleInstance.ShowAckTimeoutMs;
            var suffix = "_test_" + Guid.NewGuid().ToString("N")[..8];
            using var ready = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var show = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var owner = new Thread(() =>
            {
                using var primary = SingleInstance.Claim(suffix, _ => show.Task);
                primary!.EndStartupPhase();
                ready.Set();
                release.Wait(); // Dispose releases the mutex on its owning thread.
            }) { IsBackground = true };
            try
            {
                SingleInstance.ShowAckTimeoutMs = 500;
                SingleInstance.KillStale = () => { show.TrySetResult(); release.Set(); return 1; };
                owner.Start();
                Assert.True(ready.Wait(TimeSpan.FromSeconds(10)));
                using var takeover = SingleInstance.Claim(suffix, _ => Task.CompletedTask);
                Assert.NotNull(takeover);
                takeover!.EndStartupPhase();
                SingleInstance? next = null;
                var launch = new Thread(() => next = SingleInstance.Claim(suffix, _ => Task.CompletedTask)) { IsBackground = true };
                launch.Start();
                Assert.True(launch.Join(TimeSpan.FromSeconds(10)));
                Assert.Null(next); // Fails if takeover runs without owning/listening on the mutex.
            }
            finally
            {
                release.Set();
                show.TrySetResult();
                owner.Join(TimeSpan.FromSeconds(10));
                SingleInstance.KillStale = savedKill;
                SingleInstance.ShowAckTimeoutMs = savedAck;
            }
        }

        /// <summary>Profile proof is absent before registration and after disposal; a sandbox never proves
        /// the default profile or another sandbox, even within the same process.</summary>
        [Fact]
        public void TheStaleKillNeverCrossesAProfile()
        {
            using var me = System.Diagnostics.Process.GetCurrentProcess();
            var suffix = "_marker_test_" + Guid.NewGuid().ToString("N");
            Assert.False(SingleInstance.HasProfileMarker(me, suffix));
            using (SingleInstance.RegisterProfileMarker(suffix))
            {
                Assert.True(SingleInstance.HasProfileMarker(me, suffix));
                Assert.False(SingleInstance.HasProfileMarker(me, suffix + "_other"));
                Assert.False(SingleInstance.HasProfileMarker(me, ""));
                using (SingleInstance.RegisterProfileMarker(""))
                    Assert.True(SingleInstance.HasProfileMarker(me, ""));
                Assert.False(SingleInstance.HasProfileMarker(me, ""));
            }
            Assert.False(SingleInstance.HasProfileMarker(me, suffix));
        }

        /// <summary>WPF's kill fails closed (App.xaml.cs:4141-4155): only our exact, readable executable path is a
        /// target, and a host shared by unrelated processes (dotnet, testhost) never kills anything.</summary>
        [Fact]
        public void OnlyALowerOrReplacedBuildMakesRoom()
        {
            var keep = SingleInstance.BuildOf;
            SingleInstance.BuildOf = p => p.Contains("1215") ? new Version(7, 4, 8, 0) : p.Contains("1217") ? new Version(7, 4, 8, 1217) : null;
            try
            {
                Assert.True(SingleInstance.IsOlderBuild("/a/1217/CCP.Avalonia", "/a/1215/CCP.Avalonia"));
                Assert.False(SingleInstance.IsOlderBuild("/a/1215/CCP.Avalonia", "/a/1217/CCP.Avalonia"));
                Assert.False(SingleInstance.IsOlderBuild("/a/1217/CCP.Avalonia", "/b/1217/CCP.Avalonia"));
                Assert.False(SingleInstance.IsOlderBuild("/a/1217/CCP.Avalonia", "/a/other/CCP.Avalonia"));
                Assert.False(SingleInstance.IsOlderBuild("/a/1217/CCP.Avalonia", null));
                // A new build unpacked over the folder of a running one.
                Assert.True(SingleInstance.IsOlderBuild("/a/1217/CCP.Avalonia", "/a/1217/CCP.Avalonia (deleted)"));
            }
            finally { SingleInstance.BuildOf = keep; }
        }

        [Fact]
        public void ThisBuildCarriesItsNumber()
        {
            var build = SingleInstance.ReadBuild(System.IO.Path.Combine(AppContext.BaseDirectory, "CCP.Avalonia"));
            Assert.NotNull(build);
            Assert.True(build!.Revision >= 1217, build.ToString());
        }

        [Fact]
        public void TheStaleKillOnlyTargetsThisExactBuild()
        {
            Assert.True(SingleInstance.IsAppExecutable("/opt/ccp/CCP.Avalonia"));
            Assert.True(SingleInstance.IsAppExecutable("/opt/ccp/CCP.Avalonia.exe"));
            Assert.False(SingleInstance.IsAppExecutable("/usr/share/dotnet/dotnet"));
            Assert.False(SingleInstance.IsAppExecutable("/x/testhost"));
            Assert.False(SingleInstance.IsAppExecutable(null));
            Assert.False(SingleInstance.IsAppExecutable(Environment.ProcessPath));   // this testhost

            Assert.True(SingleInstance.IsSameBuild("/opt/ccp/CCP.Avalonia", "/opt/ccp/./CCP.Avalonia"));
            Assert.False(SingleInstance.IsSameBuild("/opt/ccp/CCP.Avalonia", "/home/u/wt2/CCP.Avalonia"));
            Assert.False(SingleInstance.IsSameBuild("/opt/ccp/CCP.Avalonia", null));      // unreadable: skip
            Assert.False(SingleInstance.IsSameBuild(null, null));
            if (!OperatingSystem.IsWindows())
                Assert.False(SingleInstance.IsSameBuild("/opt/ccp/CCP.Avalonia", "/opt/CCP/CCP.Avalonia"));
        }

        /// <summary>B251: the Windows installer installs the app as ConditioningControlPanel.exe, so a takeover of a
        /// hung copy of an installed app was always refused. Exactly two names are the app, nothing else.</summary>
        [Fact]
        public void TheInstalledNameIsTheAppAndNothingElseIs()
        {
            // A Windows path is a path only on Windows: Linux does not split at a backslash, so the whole text is the name there.
            Assert.Equal(OperatingSystem.IsWindows(), SingleInstance.IsAppExecutable(@"C:\Users\u\AppData\Local\Programs\Conditioning Control Panel\ConditioningControlPanel.exe"));
            Assert.True(SingleInstance.IsAppExecutable("/opt/ccp/ConditioningControlPanel"));
            Assert.True(SingleInstance.IsAppExecutable("/opt/ccp/ConditioningControlPanel.exe"));
            Assert.Equal(OperatingSystem.IsWindows(), SingleInstance.IsAppExecutable(@"C:\ccp\CONDITIONINGCONTROLPANEL.EXE"));
            Assert.False(SingleInstance.IsAppExecutable(@"C:\Program Files\dotnet\dotnet.exe"));
            Assert.False(SingleInstance.IsAppExecutable(@"C:\x\testhost.exe"));
            Assert.False(SingleInstance.IsAppExecutable(Environment.ProcessPath));
            Assert.False(SingleInstance.IsAppExecutable(""));
            Assert.False(SingleInstance.IsAppExecutable(@"C:\ccp\ConditioningControlPanel-old.exe"));
            Assert.False(SingleInstance.IsAppExecutable(@"C:\ccp\ConditioningControlPanel.exe.bak"));
            Assert.False(SingleInstance.IsAppExecutable(@"C:\ccp\ConditioningControlPanel.Avalonia.exe"));
        }

        /// <summary>B251: the installed name is read from the installer, so a rename there breaks this build.</summary>
        [Fact]
        public void TheInstalledNameIsTheOneTheInstallerWrites()
        {
            var root = System.IO.Path.GetFullPath(System.IO.Path.Combine(ThisFolder(), "..", ".."));
            var iss = File.ReadAllText(System.IO.Path.Combine(root, "installer-avalonia.iss"));
            var m = System.Text.RegularExpressions.Regex.Match(iss, "#define MyAppExeName \"([^\"]+)\"");
            Assert.True(m.Success, "installer-avalonia.iss no longer defines MyAppExeName");
            Assert.Equal(SingleInstance.InstalledName + ".exe", m.Groups[1].Value);
        }

        static string ThisFolder([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
            System.IO.Path.GetDirectoryName(here)!;

        /// <summary>B253: a show that never finishes held the one pipe instance, so every later launch read "nobody
        /// listening" and exited with no window. Now the show is bounded by the ack time, the connection is dropped
        /// with no byte (read as "not shown"), and a request that arrives while that show runs is dropped at once
        /// and queues no second show. Windows: a Unix socket queues the connect, so this proves nothing there.
        /// Row C83 c: driven through Claim, the path the product uses; a launch that read "not shown" asks for the kill
        /// (stood in here), one that read "nobody listening" never does.</summary>
        [Fact]
        public void AShowThatNeverFinishesLeavesLaterLaunchesAnsweredNotShown()
        {
            if (!OperatingSystem.IsWindows()) return;
            var savedAck = SingleInstance.ShowAckTimeoutMs;
            var savedKill = SingleInstance.KillStale;
            var savedWait = SingleInstance.StaleTakeoverWait;
            var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int shows = 0, kills = 0;
            var launches = new System.Collections.Generic.List<SingleInstance?>();
            var (savedKillUnowned, savedClose) = (SingleInstance.KillUnowned, SingleInstance.CloseOlder);
            try
            {
                SingleInstance.KillUnowned = () => 0;   // row C89: stand-ins, nothing real is ended
                SingleInstance.CloseOlder = () => 0;
                SingleInstance.ShowAckTimeoutMs = 500;
                SingleInstance.KillStale = () => { Interlocked.Increment(ref kills); return 0; };
                SingleInstance.StaleTakeoverWait = TimeSpan.FromMilliseconds(100);
                var suffix = "_test_" + Guid.NewGuid().ToString("N")[..8];
                using var primary = SingleInstance.Claim(suffix, _ => { Interlocked.Increment(ref shows); return never.Task; });
                primary!.EndStartupPhase();
                foreach (var payload in new[] { null, "game:race", null })
                {
                    SingleInstance? launch = null;
                    var t = new Thread(() => launch = SingleInstance.Claim(suffix, _ => Task.CompletedTask, payload));
                    t.Start();
                    Assert.True(t.Join(TimeSpan.FromSeconds(20)));
                    launches.Add(launch);
                }
                Assert.Equal(3, Volatile.Read(ref kills));                     // each read "not shown", none "nobody listening"
                Assert.Equal(1, Volatile.Read(ref shows));                     // no second show queued
            }
            finally
            {
                foreach (var launch in launches) launch?.Dispose();
                never.TrySetResult();
                SingleInstance.ShowAckTimeoutMs = savedAck;
                SingleInstance.KillStale = savedKill;
                SingleInstance.StaleTakeoverWait = savedWait;
                (SingleInstance.KillUnowned, SingleInstance.CloseOlder) = (savedKillUnowned, savedClose);
            }
        }

        [Fact]
        public void AFailedShowStillAcksSoTheSecondLaunchExits()
        {
            var suffix = "_test_" + Guid.NewGuid().ToString("N")[..8];
            using var primary = SingleInstance.Claim(suffix, _ => throw new InvalidOperationException("show failed"));
            primary!.EndStartupPhase();
            SingleInstance? second = null;
            var t = new Thread(() => second = SingleInstance.Claim(suffix, _ => Task.CompletedTask));
            t.Start();
            Assert.True(t.Join(TimeSpan.FromSeconds(20)));
            Assert.Null(second);
        }
    
        [Fact]
        public void SecondLaunchHandsItsSurfaceToThePrimary()
        {
            var suffix = "_test_" + Guid.NewGuid().ToString("N")[..8];
            string? got = "unset";
            using var primary = SingleInstance.Claim(suffix, p => { got = p; return Task.CompletedTask; });
            primary!.EndStartupPhase();
            var t = new Thread(() => SingleInstance.Claim(suffix, _ => Task.CompletedTask, "game:race"));
            t.Start();
            Assert.True(t.Join(TimeSpan.FromSeconds(20)));
            Assert.Equal("game:race", got);

            t = new Thread(() => SingleInstance.Claim(suffix, _ => Task.CompletedTask));
            t.Start();
            Assert.True(t.Join(TimeSpan.FromSeconds(20)));
            Assert.Null(got);                                   // a bare relaunch
        }

        [Theory]
        [InlineData(242)]
        [InlineData(243)]
        [InlineData(1024)]
        public void MediaPayloadsSurviveThePipeLengthBoundary(int length)
        {
            var payload = "deeper:edit\n" + new string('x', length);
            var suffix = "_test_" + Guid.NewGuid().ToString("N");
            string? got = null;
            using var primary = SingleInstance.Claim(suffix, p => { got = p; return Task.CompletedTask; });
            primary!.EndStartupPhase();   // the ack then waits for the show, so got is set before Join returns
            var t = new Thread(() => SingleInstance.Claim(suffix, _ => Task.CompletedTask, payload));
            t.Start();
            Assert.True(t.Join(TimeSpan.FromSeconds(20)));
            Assert.Equal(payload, got);
        }

        /// <summary>Row C83 c: a stand-in primary on this suffix's names. The calling thread holds the instance mutex, so a
        /// Claim from another thread finds it taken and sends its request on the product's own path.</summary>
        // Keep the historical protocol literal independent of production on Windows and Linux.
        static string FixturePipe(string suffix) => OperatingSystem.IsMacOS() ? SingleInstance.ShowPipe(suffix) :
            "ConditioningControlPanel_ShowWindow_Signal_" + Environment.UserName + suffix;

        static (Mutex Instance, string Pipe) StandInPrimary(string suffix)
        {
            var name = SingleInstance.MutexName + suffix;
            var mutex = SingleInstance.UnixMutexOptions() is { } options
                ? new Mutex(true, name, options, out _) : new Mutex(true, name, out _);
            return (mutex, FixturePipe(suffix));
        }

        /// <summary>A launch on another thread, as another process would be; Claim's result lands in the returned box.</summary>
        static (Thread Thread, ManualResetEventSlim Done, System.Runtime.CompilerServices.StrongBox<SingleInstance?> Result) ClaimOnAThread(string suffix, string? payload)
        {
            var done = new ManualResetEventSlim();
            var result = new System.Runtime.CompilerServices.StrongBox<SingleInstance?>();
            var t = new Thread(() => { result.Value = SingleInstance.Claim(suffix, _ => Task.CompletedTask, payload); done.Set(); })
                { IsBackground = true };
            t.Start();
            return (t, done, result);
        }

        [Fact]
        public void AcknowledgedSenderKeepsItsGateUntilThePipeCloses()
        {
            var suffix = "_test_" + Guid.NewGuid().ToString("N")[..8];
            var (instance, pipe) = StandInPrimary(suffix);
            using var held = instance;
            using var server = new System.IO.Pipes.NamedPipeServerStream(pipe, System.IO.Pipes.PipeDirection.InOut, 1,
                System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous | System.IO.Pipes.PipeOptions.CurrentUserOnly);
            using var ackSent = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var serverTask = Task.Run(() =>
            {
                server.WaitForConnection();
                Assert.Equal(0, server.ReadByte());
                server.WriteByte(1);
                server.Flush();
                ackSent.Set();
                release.Wait(TimeSpan.FromSeconds(20));
                server.Dispose();
            });
            var client = ClaimOnAThread(suffix, null);
            try
            {
                Assert.True(ackSent.Wait(TimeSpan.FromSeconds(20)));
                Assert.False(client.Done.Wait(TimeSpan.FromMilliseconds(250)));
            }
            finally { release.Set(); }
            Assert.True(serverTask.Wait(TimeSpan.FromSeconds(20)));
            Assert.True(client.Done.Wait(TimeSpan.FromSeconds(20)));
            Assert.Null(client.Result.Value);   // acknowledged: the launch exits
            client.Done.Dispose();
            held.ReleaseMutex();
        }

        /// <summary>Launches racing each other (several files opened at once) each reach a primary that is busy
        /// showing: none is lost and none reads the busy primary as wedged and kills it, even when the queue
        /// as a whole takes longer than one ack timeout.</summary>
        [Fact]
        public void ConcurrentLaunchesAllReachABusyPrimaryAndNoneKillsIt()
        {
            var savedKill = SingleInstance.KillStale;
            var savedAck = SingleInstance.ShowAckTimeoutMs;
            int kills = 0;
            SingleInstance.KillStale = () => { Interlocked.Increment(ref kills); return 0; };
            SingleInstance.ShowAckTimeoutMs = 1500;
            try
            {
                var suffix = "_test_" + Guid.NewGuid().ToString("N");
                var received = new System.Collections.Concurrent.ConcurrentBag<string?>();
                using var primary = SingleInstance.Claim(suffix, async p => { await Task.Delay(500); received.Add(p); });
                primary!.EndStartupPhase();
                // Claim queues the listener. Complete one bare handoff before racing the ten payloads.
                var limit = TimeSpan.FromSeconds(60);
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                var pipe = FixturePipe(suffix);
                using (var ready = new NamedPipeClientStream(".", pipe, PipeDirection.InOut,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken))
                {
                    deadline.CancelAfter(limit);
                    ready.ConnectAsync(deadline.Token).GetAwaiter().GetResult();
                    ready.WriteByte(0);
                    var ack = new byte[1];
                    ready.ReadExactlyAsync(ack, deadline.Token).AsTask().GetAwaiter().GetResult();
                    Assert.Equal(1, ack[0]);
                    ready.WriteByte(1);
                    Assert.Equal(0, ready.ReadAsync(ack.AsMemory(), deadline.Token).AsTask().GetAwaiter().GetResult());
                }
                Assert.True(received.TryTake(out var probe));
                Assert.Null(probe);
                // 10 x 500 ms of showing is well past one ack timeout (1.5 s) plus the connect second.
                var payloads = Enumerable.Range(0, 10).Select(i => "deeper:play\n/" + i + ".mp4").ToArray();
                var threads = Array.ConvertAll(payloads, p => new Thread(() =>
                    SingleInstance.Claim(suffix, _ => Task.CompletedTask, p)?.Dispose()));
                foreach (var t in threads) t.Start();
                foreach (var t in threads)
                {
                    var remaining = limit - elapsed.Elapsed;
                    Assert.True(remaining > TimeSpan.Zero && t.Join(remaining));
                }
                Assert.Equal(0, Volatile.Read(ref kills));
                Assert.Equal(payloads.OrderBy(p => p), received.OrderBy(p => p));
            }
            finally
            {
                SingleInstance.KillStale = savedKill;
                SingleInstance.ShowAckTimeoutMs = savedAck;
            }
        }

        /// <summary>A queued sender must not hand the send gate on while the primary still holds its connection:
        /// the next sender's one connect second would then include the primary's way to Disconnect.
        /// Row C83 c: through Claim, the path the product uses; a synchronous test, so the stand-in primary's mutex is let
        /// go on the thread that took it.</summary>
        [Fact]
        public void SenderKeepsTheQueueUntilThePrimaryDropsItsConnection()
        {
            var suffix = "_test_" + Guid.NewGuid().ToString("N")[..8];
            var (instance, name) = StandInPrimary(suffix);
            using var held = instance;
            using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            bool dropped = false;
            var primary = Task.Run(async () =>
            {
                await server.WaitForConnectionAsync();
                var request = new byte[2];
                await server.ReadExactlyAsync(request);            // length 1, then the payload byte
                await server.WriteAsync(new byte[] { 1 });
                await server.ReadExactlyAsync(new byte[1]);        // the client's receipt
                await Task.Delay(1500);                             // a slow hop to Disconnect
                Volatile.Write(ref dropped, true);
                server.Disconnect();
            });
            var client = ClaimOnAThread(suffix, "x");
            Assert.True(client.Done.Wait(TimeSpan.FromSeconds(20)));
            Assert.Null(client.Result.Value);   // acknowledged: the launch exits
            Assert.True(Volatile.Read(ref dropped));
            Assert.True(primary.Wait(TimeSpan.FromSeconds(10)));
            client.Done.Dispose();
            held.ReleaseMutex();
        }

        [Fact]
        public async Task AcknowledgementIsKeptUntilClientConfirmsReceipt()
        {
            var name = "ccp_ack_test_" + Guid.NewGuid().ToString("N");
            if (OperatingSystem.IsMacOS()) name = SingleInstance.ShowPipe(name);
            await using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            var connected = server.WaitForConnectionAsync();
            await client.ConnectAsync(10000);
            await connected;

            var observed = new ReadObservedStream(server);
            var acknowledgement = SingleInstance.AcknowledgeAsync(observed, CancellationToken.None);
            var ack = new byte[1];
            await client.ReadExactlyAsync(ack).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(1, ack[0]);
            var first = await Task.WhenAny(acknowledgement, observed.ReadStarted.Task).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Same(observed.ReadStarted.Task, first);
            Assert.False(acknowledgement.IsCompleted); // Disconnect must wait for this client.
            await client.WriteAsync(new byte[] { 1 });
            await acknowledgement.WaitAsync(TimeSpan.FromSeconds(10));
            server.Disconnect();
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void LegacyClientCanCloseAfterAckAndNextLaunchStillReachesPrimary(bool startup)
        {
            var suffix = "_test_" + Guid.NewGuid().ToString("N");
            using var shown = new CountdownEvent(2);
            using var primary = SingleInstance.Claim(suffix, _ => { shown.Signal(); return Task.CompletedTask; });
            if (!startup) primary!.EndStartupPhase();
            var name = FixturePipe(suffix);
            using (var legacy = new NamedPipeClientStream(".", name, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
            {
                legacy.Connect(10000);
                legacy.WriteByte(0);
                Assert.Equal(1, legacy.ReadByte());
                // Older versions close without sending a receipt.
            }
            SingleInstance? secondary = null;
            var launch = new Thread(() =>
            {
                using var result = SingleInstance.Claim(suffix, _ => Task.CompletedTask);
                secondary = result;
            });
            launch.Start();
            Assert.True(launch.Join(TimeSpan.FromSeconds(20)));
            Assert.Null(secondary);
            Assert.True(shown.Wait(TimeSpan.FromSeconds(20)));
        }

        sealed class ReadObservedStream(Stream inner) : Stream
        {
            public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
            {
                ReadStarted.TrySetResult();
                return inner.ReadAsync(buffer, ct);
            }
            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => inner.WriteAsync(buffer, ct);
            public override Task FlushAsync(CancellationToken ct) => inner.FlushAsync(ct);
            public override bool CanRead => inner.CanRead;
            public override bool CanSeek => false;
            public override bool CanWrite => inner.CanWrite;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() => inner.Flush();
            public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
            public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
        }

        [Fact]
        public void ImmediateShowsDoNotLoseSuccessiveHandoffs()
        {
            var suffix = "_test_" + Guid.NewGuid().ToString("N");
            var received = new System.Collections.Concurrent.ConcurrentBag<string?>();
            using var primary = SingleInstance.Claim(suffix, p => { received.Add(p); return Task.CompletedTask; });
            primary!.EndStartupPhase();
            var payloads = Enumerable.Range(0, 12).Select(i => "handoff-" + i).ToArray();
            var results = new SingleInstance?[payloads.Length];
            var threads = payloads.Select((p, i) => new Thread(() =>
            {
                using var result = SingleInstance.Claim(suffix, _ => Task.CompletedTask, p);
                results[i] = result;
            })).ToArray();
            foreach (var t in threads) t.Start();
            foreach (var t in threads) Assert.True(t.Join(TimeSpan.FromSeconds(60)));
            Assert.All(results, Assert.Null);
            Assert.Equal(payloads.OrderBy(p => p, StringComparer.Ordinal),
                received.OrderBy(p => p, StringComparer.Ordinal));
        }

        /// <summary>During startup the listener acks first; each request still reaches the handoff queue before
        /// the next one is accepted, so a slow hand-over cannot let a later launch overtake it.</summary>
        [Fact]
        public void StartupHandoffsReachTheQueueInArrivalOrder()
        {
            var suffix = "_test_" + Guid.NewGuid().ToString("N");
            var queue = new HandoffQueue();
            int handed = 0;
            using var primary = SingleInstance.Claim(suffix, p =>
            {
                if (p == "first") Thread.Sleep(300);
                var queued = queue.Enqueue(p);
                Interlocked.Increment(ref handed);
                return queued;
            });
            foreach (var payload in new[] { "first", "second", "third" })
            {
                var t = new Thread(() => SingleInstance.Claim(suffix, _ => Task.CompletedTask, payload)?.Dispose());
                t.Start();
                Assert.True(t.Join(TimeSpan.FromSeconds(20)));
            }
            // The ack precedes the hand-over, so the last one may still be on its way.
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref handed) == 3, TimeSpan.FromSeconds(10)));
            var received = new System.Collections.Generic.List<string?>();
            queue.Ready(p => { received.Add(p); return Task.CompletedTask; });
            Assert.Equal(new string?[] { "first", "second", "third" }, received);
        }

        /// <summary>B258 a: a sandbox value that resolves to the real profile was hashed into its own names, so a second
        /// copy ran on the real profile. The names now follow the resolved folder.</summary>
        [Fact]
        public void AValueThatResolvesToTheRealProfileHoldsTheRealNames()
        {
            var def = ConditioningControlPanel.CorePaths.UserDataFor(null);
            string Suffix(string? value, bool preview = false) =>
                SingleInstance.SuffixForProfile(ConditioningControlPanel.CorePaths.UserDataFor(value), def, preview);
            Assert.Equal("", Suffix(null));
            Assert.Equal("", Suffix(def));
            Assert.Equal("", Suffix(def + System.IO.Path.DirectorySeparatorChar));
            Assert.Throws<ArgumentException>(() => Suffix("relative-folder"));
            Assert.Throws<ArgumentException>(() => Suffix("   "));
            Assert.Throws<ArgumentException>(() => Suffix(System.IO.Path.GetPathRoot(System.IO.Path.GetTempPath())));
            Assert.Equal(SingleInstance.PreviewSuffix, Suffix(def, preview: true));

            var sandbox = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ccp-sandbox-" + Guid.NewGuid().ToString("N"));
            var own = Suffix(sandbox);
            Assert.Equal(SingleInstance.SuffixFor(sandbox, preview: false), own);   // a plain sandbox keeps its names
            Assert.Equal(own, Suffix(sandbox + System.IO.Path.DirectorySeparatorChar));
            if (OperatingSystem.IsWindows()) Assert.Equal(own, Suffix(sandbox.ToUpperInvariant()));
        }

        /// <summary>A sandbox profile (CCP_USERDATA_DIR, as kc and the tests use) never wakes or blocks the
        /// user's real instance: its mutex/pipe names carry a per-directory suffix; a shipped build has none.</summary>
        [Fact]
        public void ASandboxProfileIsItsOwnInstance()
        {
            var saved = Environment.GetEnvironmentVariable("CCP_USERDATA_DIR");
            try
            {
                Environment.SetEnvironmentVariable("CCP_USERDATA_DIR", null);
                Assert.Equal("", SingleInstance.SandboxSuffix());   // WPF's exact names
                Environment.SetEnvironmentVariable("CCP_USERDATA_DIR", "/tmp/ccp-sandbox-a-" + Guid.NewGuid().ToString("N"));
                var a = SingleInstance.SandboxSuffix();
                Assert.Equal(a, SingleInstance.SandboxSuffix());     // stable for one directory
                Environment.SetEnvironmentVariable("CCP_USERDATA_DIR", "/tmp/ccp-sandbox-b-" + Guid.NewGuid().ToString("N"));
                var b = SingleInstance.SandboxSuffix();
                Assert.NotEqual("", a);
                Assert.NotEqual(a, b);

                // Two profiles both own their instance: neither launch asks the other to show and exits.
                int shown = 0;
                using var first = SingleInstance.Claim(a, _ => { Interlocked.Increment(ref shown); return Task.CompletedTask; });
                SingleInstance? second = null;
                var t = new Thread(() => second = SingleInstance.Claim(b, _ => Task.CompletedTask));
                t.Start();
                Assert.True(t.Join(TimeSpan.FromSeconds(20)));
                Assert.NotNull(first);
                Assert.NotNull(second);
                Assert.Equal(0, Volatile.Read(ref shown));
                second!.Dispose();
            }
            finally { Environment.SetEnvironmentVariable("CCP_USERDATA_DIR", saved); }
        }

        /// <summary>Row C89: a launch on its own thread that stays alive, as a process would (the marker mutex belongs to
        /// the thread that took it). Work handed to <see cref="Run"/> runs on that thread; <see cref="End"/> disposes the
        /// instance there and lets the thread finish, as the process ending would.</summary>
        sealed class LaunchThread
        {
            readonly System.Collections.Concurrent.BlockingCollection<Action> _work = new();
            readonly Thread _thread;
            public SingleInstance? Instance;
            public Exception? Failure;

            public LaunchThread(string suffix, Func<string?, Task> show, string? payload = null)
            {
                using var claimed = new ManualResetEventSlim();
                _thread = new Thread(() =>
                {
                    try
                    {
                        try { Instance = SingleInstance.Claim(suffix, show, payload); Instance?.EndStartupPhase(); }
                        finally { claimed.Set(); }
                        foreach (var action in _work.GetConsumingEnumerable()) action();
                        Instance?.Dispose();
                    }
                    catch (Exception ex) { Failure = ex; }
                }) { IsBackground = true };
                _thread.Start();
                Assert.True(claimed.Wait(TimeSpan.FromSeconds(30)));
                Assert.Null(Failure);
            }

            public void Run(Action<SingleInstance?> action, TimeSpan? timeout = null)
            {
                using var done = new ManualResetEventSlim();
                _work.Add(() => { try { action(Instance); } finally { done.Set(); } });
                Assert.True(done.Wait(timeout ?? TimeSpan.FromSeconds(10)), "the work handed to the launch's thread did not finish in time");
            }

            public void End()
            {
                if (!_work.IsAddingCompleted) _work.CompleteAdding();
                _thread.Join(TimeSpan.FromSeconds(10));
            }
        }

        static (Func<int> Kill, Func<int> KillUnowned, Func<int> Close, int Ack, TimeSpan Wait) SaveSeams() =>
            (SingleInstance.KillStale, SingleInstance.KillUnowned, SingleInstance.CloseOlder, SingleInstance.ShowAckTimeoutMs, SingleInstance.StaleTakeoverWait);

        static void RestoreSeams((Func<int> Kill, Func<int> KillUnowned, Func<int> Close, int Ack, TimeSpan Wait) s) =>
            (SingleInstance.KillStale, SingleInstance.KillUnowned, SingleInstance.CloseOlder, SingleInstance.ShowAckTimeoutMs, SingleInstance.StaleTakeoverWait)
                = (s.Kill, s.KillUnowned, s.Close, s.Ack, s.Wait);

        /// <summary>Row C89 T1: a hung copy that cannot be ended (the kill stand-in ends nothing) leaves the first relaunch
        /// running without the instance mutex; a later relaunch is handed to that copy, which shows its request, and exits.
        /// No process is closed or killed: every seam is a stand-in, every name carries this test's suffix.</summary>
        [Fact]
        public void ARelaunchBesideTheCopyWithoutTheMutexIsHandedToIt()
        {
            var saved = SaveSeams();
            using var wedge = new ManualResetEventSlim();
            LaunchThread? unowned = null;
            int kills = 0, unownedKills = 0;
            try
            {
                SingleInstance.KillStale = () => { Interlocked.Increment(ref kills); return 0; };
                SingleInstance.KillUnowned = () => { Interlocked.Increment(ref unownedKills); return 0; };
                SingleInstance.CloseOlder = () => 0;
                SingleInstance.ShowAckTimeoutMs = 500;
                SingleInstance.StaleTakeoverWait = TimeSpan.FromMilliseconds(100);
                var suffix = "_test_" + Guid.NewGuid().ToString("N")[..8];
                using var primary = SingleInstance.Claim(suffix, _ => Task.Run(() => wedge.Wait()));
                primary!.EndStartupPhase();
                var shown = new System.Collections.Concurrent.ConcurrentQueue<string?>();
                unowned = new LaunchThread(suffix, p => { shown.Enqueue(p); return Task.CompletedTask; });
                Assert.NotNull(unowned.Instance);                       // the first relaunch still runs
                var relaunch = ClaimOnAThread(suffix, "game:race");
                Assert.True(relaunch.Done.Wait(TimeSpan.FromSeconds(20)));
                relaunch.Done.Dispose();
                Assert.Null(relaunch.Result.Value);                     // handed over: the launch exits
                Assert.Equal(new string?[] { "game:race" }, shown.ToArray());   // and the copy showed its request
                Assert.Equal(0, Volatile.Read(ref unownedKills));
                Assert.Equal(2, Volatile.Read(ref kills));
            }
            finally
            {
                wedge.Set();
                unowned?.End();
                RestoreSeams(saved);
            }
        }

        /// <summary>Row C89 T2: a copy without the instance mutex whose show never finishes is ended (stood in here: its
        /// thread disposes it, as the process ending would) and the relaunch takes its place, answering the next one.
        /// Row C99: a process that ends closes its pipe at once; the stand-in returns only when the old listener has
        /// ended, so the replacement's listener never finds the old pipe still open and backs off.</summary>
        [Fact]
        public void AHungCopyWithoutTheMutexIsEndedAndReplaced()
        {
            var saved = SaveSeams();
            using var wedge = new ManualResetEventSlim();
            var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            LaunchThread? unowned = null, replacement = null;
            int unownedKills = 0;
            bool oldListenerEnded = false;
            try
            {
                SingleInstance.KillStale = () => 0;
                SingleInstance.KillUnowned = () =>
                {
                    Interlocked.Increment(ref unownedKills);
                    var old = unowned?.Instance;
                    unowned?.End();
                    Volatile.Write(ref oldListenerEnded, old?.Listener?.Wait(TimeSpan.FromSeconds(10)) == true);
                    return 1;
                };
                SingleInstance.CloseOlder = () => 0;
                SingleInstance.ShowAckTimeoutMs = 500;
                SingleInstance.StaleTakeoverWait = TimeSpan.FromMilliseconds(100);
                var suffix = "_test_" + Guid.NewGuid().ToString("N")[..8];
                using var primary = SingleInstance.Claim(suffix, _ => Task.Run(() => wedge.Wait()));
                primary!.EndStartupPhase();
                unowned = new LaunchThread(suffix, _ => never.Task);
                Assert.NotNull(unowned.Instance);
                replacement = new LaunchThread(suffix, _ => Task.CompletedTask);
                Assert.NotNull(replacement.Instance);                   // it took the hung copy's place
                Assert.Equal(1, Volatile.Read(ref unownedKills));
                Assert.True(Volatile.Read(ref oldListenerEnded));       // the old pipe closed before the new one opened
                var next = ClaimOnAThread(suffix, null);
                Assert.True(next.Done.Wait(TimeSpan.FromSeconds(20)));
                next.Done.Dispose();
                Assert.Null(next.Result.Value);                         // the replacement answers
                Assert.Equal(1, Volatile.Read(ref unownedKills));
            }
            finally
            {
                never.TrySetResult();
                wedge.Set();
                replacement?.End();
                unowned?.End();
                RestoreSeams(saved);
            }
        }

        /// <summary>Row C89 T3: a copy without the instance mutex that is closing has stepped down (the first thing its exit
        /// runs), so a relaunch runs as the new copy and never asks for it to be ended. Row C99: the relaunch starts once
        /// the closing copy's listener has ended, not after a pause.</summary>
        [Fact]
        public void AClosingCopyWithoutTheMutexIsNeverEnded()
        {
            var saved = SaveSeams();
            using var wedge = new ManualResetEventSlim();
            LaunchThread? closing = null, replacement = null;
            int unownedKills = 0;
            try
            {
                SingleInstance.KillStale = () => 0;
                SingleInstance.KillUnowned = () => { Interlocked.Increment(ref unownedKills); return 0; };
                SingleInstance.CloseOlder = () => 0;
                SingleInstance.ShowAckTimeoutMs = 500;
                SingleInstance.StaleTakeoverWait = TimeSpan.FromMilliseconds(100);
                var suffix = "_test_" + Guid.NewGuid().ToString("N")[..8];
                using var primary = SingleInstance.Claim(suffix, _ => Task.Run(() => wedge.Wait()));
                primary!.EndStartupPhase();
                closing = new LaunchThread(suffix, _ => Task.CompletedTask);
                Assert.NotNull(closing.Instance);
                closing.Run(instance => instance!.StepDown());
                Assert.True(closing.Instance!.Listener!.Wait(TimeSpan.FromSeconds(10)));   // its pipe is closed
                replacement = new LaunchThread(suffix, _ => Task.CompletedTask);
                Assert.NotNull(replacement.Instance);                   // runs as the new copy
                Assert.Equal(0, Volatile.Read(ref unownedKills));       // the closing copy was never a target
                var next = ClaimOnAThread(suffix, null);
                Assert.True(next.Done.Wait(TimeSpan.FromSeconds(20)));
                next.Done.Dispose();
                Assert.Null(next.Result.Value);                         // the new copy answers
            }
            finally
            {
                wedge.Set();
                replacement?.End();
                closing?.End();
                RestoreSeams(saved);
            }
        }

        /// <summary>Row C89 T4: the takeover's proof stays apart: the copy that holds the instance mutex carries the plain
        /// profile marker and not the tagged one, the copy without the mutex carries the tagged one, gone after it steps
        /// down.</summary>
        [Fact]
        public void TheCopyWithoutTheMutexCarriesOnlyItsOwnProof()
        {
            var saved = SaveSeams();
            using var wedge = new ManualResetEventSlim();
            using var me = System.Diagnostics.Process.GetCurrentProcess();
            LaunchThread? unowned = null;
            try
            {
                SingleInstance.KillStale = () => 0;
                SingleInstance.KillUnowned = () => 0;
                SingleInstance.CloseOlder = () => 0;
                SingleInstance.ShowAckTimeoutMs = 500;
                SingleInstance.StaleTakeoverWait = TimeSpan.FromMilliseconds(100);
                var suffix = "_test_" + Guid.NewGuid().ToString("N")[..8];
                var tagged = suffix + SingleInstance.UnownedTag;
                using var primary = SingleInstance.Claim(suffix, _ => Task.Run(() => wedge.Wait()));
                primary!.EndStartupPhase();
                Assert.True(SingleInstance.HasProfileMarker(me, suffix));
                Assert.False(SingleInstance.HasProfileMarker(me, tagged));
                unowned = new LaunchThread(suffix, _ => Task.CompletedTask);
                Assert.NotNull(unowned.Instance);
                Assert.True(SingleInstance.HasProfileMarker(me, tagged));
                unowned.Run(instance => instance!.StepDown());
                Assert.False(SingleInstance.HasProfileMarker(me, tagged));
                Assert.True(SingleInstance.HasProfileMarker(me, suffix));   // the owned copy keeps its own
            }
            finally
            {
                wedge.Set();
                unowned?.End();
                RestoreSeams(saved);
            }
        }

        /// <summary>Row C97: the step-down drops the copy's proof BEFORE it stops its listener. A relaunch already waiting on
        /// a copy whose show is stuck reads "no answer" the moment that listener stops and asks for the copy to be ended;
        /// by then the proof must be gone, so a real kill would find nothing to end. A callback on the copy's own
        /// cancellation token (reached by reflection, no new seam) runs inside the cancel and holds the rest of the
        /// step-down until the kill stand-in has looked, so a step-down that still held its proof at that moment is caught
        /// every time, not by chance. Row C109: the test asserts the hold ran on the thread that called the step-down, so a
        /// cancel moved off that thread cannot pass by timing; a relaunch that gave up before the step-down began fails
        /// with its own message, not as an order failure. No process is closed or killed: every seam is a stand-in, every
        /// name carries this test's suffix.
        /// Row C121: inside the hold the marker is read by its name from another thread (a try to take it, given back at
        /// once), so a marker let go before the cancel fails here; at the end the relaunch must have become the new copy
        /// that holds the marker the closing copy let go. The real-clock waits no longer decide the verdict on a slow
        /// runner: the answer wait is short only for the wedged primary and is widened (in the stale-kill stand-in, which
        /// runs just before the relaunch asks the closing copy) for the wait the step-down cuts off; the marker wait is
        /// widened the same way in the kill stand-in; every other wait is a minute and fails with a message naming it.
        /// The relaunch's one-second pipe connect is the runtime's own and stays; missing it fails at the "asked" wait.</summary>
        [Fact]
        public void ARelaunchWaitingOnAClosingCopyFindsItsProofGone()
        {
            var saved = SaveSeams();
            var slow = TimeSpan.FromMinutes(1);
            using var wedge = new ManualResetEventSlim();
            using var asked = new ManualResetEventSlim();
            using var looked = new ManualResetEventSlim();
            using var me = System.Diagnostics.Process.GetCurrentProcess();
            var stuck = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            LaunchThread? closing = null;
            (Thread Thread, ManualResetEventSlim Done, System.Runtime.CompilerServices.StrongBox<SingleInstance?> Result)? relaunch = null;
            int unownedKills = 0, proofAtKill = -1;   // -1: the kill stand-in never looked
            int stepDownBegun = 0, killBeforeStepDown = -1, holdThread = 0, stepDownThread = 0;
            int markerHeldInHold = -1;                // -1: the hold never read the marker
            CancellationTokenRegistration hold = default;
            try
            {
                var suffix = "_test_" + Guid.NewGuid().ToString("N")[..8];
                var tagged = suffix + SingleInstance.UnownedTag;
                var markerName = SingleInstance.MutexName + suffix + SingleInstance.UnownedTag;
                // Row C121: whether another thread could take the marker now; if it could, it gives it back at once.
                bool MarkerHeldElsewhere()
                {
                    var held = true;
                    var reader = new Thread(() =>
                    {
                        using var m = SingleInstance.UnixMutexOptions() is { } options
                            ? new Mutex(false, markerName, options, out _) : new Mutex(false, markerName, out _);
                        bool took;
                        try { took = m.WaitOne(0); } catch (AbandonedMutexException) { took = true; }
                        if (took) { held = false; m.ReleaseMutex(); }
                    }) { IsBackground = true };
                    reader.Start();
                    Assert.True(reader.Join(slow), "the marker read inside the hold did not finish");
                    return held;
                }
                // The stale-kill stand-in runs on the relaunch's thread after the wedged primary's short answer wait ran out
                // and before the relaunch asks the closing copy: from there on the answer wait is long, so only the
                // step-down's cancel ends it.
                SingleInstance.KillStale = () => { SingleInstance.ShowAckTimeoutMs = (int)slow.TotalMilliseconds; return 0; };
                SingleInstance.KillUnowned = () =>
                {
                    Interlocked.Increment(ref unownedKills);
                    Volatile.Write(ref killBeforeStepDown, Volatile.Read(ref stepDownBegun) == 0 ? 1 : 0);
                    Volatile.Write(ref proofAtKill, SingleInstance.HasProfileMarker(me, tagged) ? 1 : 0);
                    SingleInstance.StaleTakeoverWait = slow;   // the relaunch's marker wait, next: ends when the marker goes
                    looked.Set();
                    return 0;
                };
                SingleInstance.CloseOlder = () => 0;
                SingleInstance.ShowAckTimeoutMs = 500;    // the wedged primary's answer wait only (see the stale-kill stand-in)
                SingleInstance.StaleTakeoverWait = TimeSpan.FromMilliseconds(100);
                using var primary = SingleInstance.Claim(suffix, _ => Task.Run(() => wedge.Wait()));
                primary!.EndStartupPhase();
                closing = new LaunchThread(suffix, _ => { asked.Set(); return stuck.Task; });
                Assert.NotNull(closing.Instance);
                Assert.True(SingleInstance.HasProfileMarker(me, tagged));
                // The hold: a callback on the copy's own token, so the cancel runs it inside the step-down and the rest of
                // the step-down waits until the kill stand-in has looked. Whether the cancel runs it before or after the
                // listener's own callback on that token, the relaunch reads no answer while the hold waits (at once, or
                // when its answer wait runs out), so the verdict does not rest on the order of the token's callbacks.
                var cts = typeof(SingleInstance).GetField("_cts", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    ?.GetValue(closing.Instance) as CancellationTokenSource;
                Assert.True(cts != null, "the test binds the private field name _cts of SingleInstance by reflection; it was renamed or retyped");
                hold = cts!.Token.Register(() =>
                {
                    Volatile.Write(ref holdThread, Environment.CurrentManagedThreadId);
                    Volatile.Write(ref markerHeldInHold, MarkerHeldElsewhere() ? 1 : 0);
                    looked.Wait(slow);
                });
                relaunch = ClaimOnAThread(suffix, null);
                Assert.True(asked.Wait(slow),
                    "the relaunch never reached the closing copy's show (its one-second pipe connect may have run out on a slow runner)");
                closing.Run(instance =>
                {
                    Volatile.Write(ref stepDownThread, Environment.CurrentManagedThreadId);
                    Volatile.Write(ref stepDownBegun, 1);
                    instance!.StepDown();
                }, slow + slow);
                Assert.True(relaunch.Value.Done.Wait(slow + slow), "the relaunch did not finish within two minutes of the step-down");
                Assert.Equal(1, Volatile.Read(ref unownedKills));       // the relaunch read no answer and asked for the end
                Assert.True(Volatile.Read(ref killBeforeStepDown) == 0,
                    "the relaunch gave up before the step-down released the proof (its answer wait ran out before the step-down began): a slow run, not an order failure");
                Assert.True(Volatile.Read(ref holdThread) != 0 && Volatile.Read(ref holdThread) == Volatile.Read(ref stepDownThread),
                    "the hold did not run on the thread that called the step-down, so it did not hold the step-down and the order below is not proven");
                Assert.Equal(0, Volatile.Read(ref proofAtKill));        // and the proof was already gone
                Assert.True(Volatile.Read(ref markerHeldInHold) == 1,
                    "the marker was not held while the cancel ran: the step-down let it go before stopping the listener");
                var became = relaunch.Value.Result.Value;
                Assert.True(became != null, "the relaunch exited instead of running as the new copy");
                var markerField = typeof(SingleInstance).GetField("_unownedMarker", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                Assert.True(markerField != null, "the test binds the private field name _unownedMarker of SingleInstance; it was renamed");
                Assert.True(markerField!.GetValue(became) != null,
                    "the relaunch runs without the marker: it did not take the one the closing copy let go");
            }
            finally
            {
                looked.Set();
                hold.Dispose();
                stuck.TrySetResult();
                wedge.Set();
                try
                {
                    if (relaunch is { } r)
                    {
                        try { if (r.Done.Wait(TimeSpan.FromSeconds(20))) r.Result.Value?.Dispose(); }
                        finally { r.Done.Dispose(); }
                    }
                }
                finally
                {
                    closing?.End();
                    RestoreSeams(saved);
                }
            }
        }

        /// <summary>Row C100: a step-down whose cancel throws (stood in by a throwing callback on the copy's own token,
        /// reached by reflection as in the C97 test, no new seam) still lets go of the marker, and the second step-down,
        /// the one Dispose runs at the end of Main, does nothing and throws nothing. No process is closed or killed.</summary>
        [Fact]
        public void ASecondStepDownAfterAFailedOneCannotThrow()
        {
            var saved = SaveSeams();
            using var wedge = new ManualResetEventSlim();
            LaunchThread? unowned = null;
            CancellationTokenRegistration fault = default;
            try
            {
                SingleInstance.KillStale = () => 0;
                SingleInstance.KillUnowned = () => 0;
                SingleInstance.CloseOlder = () => 0;
                SingleInstance.ShowAckTimeoutMs = 500;
                SingleInstance.StaleTakeoverWait = TimeSpan.FromMilliseconds(100);
                var suffix = "_test_" + Guid.NewGuid().ToString("N")[..8];
                using var primary = SingleInstance.Claim(suffix, _ => Task.Run(() => wedge.Wait()));
                primary!.EndStartupPhase();
                unowned = new LaunchThread(suffix, _ => Task.CompletedTask);
                Assert.NotNull(unowned.Instance);
                var cts = typeof(SingleInstance).GetField("_cts", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    ?.GetValue(unowned.Instance) as CancellationTokenSource;
                Assert.True(cts != null, "the test binds the private field name _cts of SingleInstance by reflection; it was renamed or retyped");
                fault =cts!.Token.Register(() => throw new InvalidOperationException("the cancel failed"));
                Exception? first = null, second = null;
                unowned.Run(instance =>
                {
                    try { instance!.StepDown(); } catch (Exception ex) { first = ex; }   // the exit logs it and goes on
                    try { instance!.Dispose(); } catch (Exception ex) { second = ex; }   // the end of Main
                });
                Assert.NotNull(first);                                   // the stand-in fault did fire
                Assert.Null(second);                                     // and the second step-down threw nothing
                var markerName = SingleInstance.MutexName + suffix + SingleInstance.UnownedTag;
                using var marker = SingleInstance.UnixMutexOptions() is { } options
                    ? new Mutex(false, markerName, options, out bool created) : new Mutex(false, markerName, out created);
                Assert.True(created);                                    // the marker was let go after the failed cancel
            }
            finally
            {
                fault.Dispose();
                wedge.Set();
                unowned?.End();
                RestoreSeams(saved);
            }
        }

        /// <summary>Row C108: a step-down whose proof release throws a kind it does not swallow (stood in by a disposed
        /// mutex put in the proof's private field by reflection, the reach the C97 and C100 tests use, no new seam) still
        /// cancels the listener while the marker is held, and then lets the marker go. The real proof is kept aside and
        /// released on the copy's own thread. No process is closed or killed: every seam is a stand-in, every name carries
        /// this test's suffix. Row C120: the cancel also reads the proof's field, which must be empty by then. The stand-in's
        /// handle is closed before the step-down begins, so this does not prove the dispose in the step-down's finally:
        /// no release of a lock with an open handle throws an unswallowed kind on Windows, so that part has no test here.</summary>
        [Fact]
        public void AProofReleaseThatThrowsStillCancelsAndThenLetsTheMarkerGo()
        {
            var saved = SaveSeams();
            using var wedge = new ManualResetEventSlim();
            LaunchThread? unowned = null;
            CancellationTokenRegistration probe = default;
            try
            {
                SingleInstance.KillStale = () => 0;
                SingleInstance.KillUnowned = () => 0;
                SingleInstance.CloseOlder = () => 0;
                SingleInstance.ShowAckTimeoutMs = 500;
                SingleInstance.StaleTakeoverWait = TimeSpan.FromMilliseconds(100);
                var suffix = "_test_" + Guid.NewGuid().ToString("N")[..8];
                var markerName = SingleInstance.MutexName + suffix + SingleInstance.UnownedTag;
                bool MarkerHeld()
                {
                    using var m = SingleInstance.UnixMutexOptions() is { } options
                        ? new Mutex(false, markerName, options, out bool created) : new Mutex(false, markerName, out created);
                    return !created;
                }
                using var primary = SingleInstance.Claim(suffix, _ => Task.Run(() => wedge.Wait()));
                primary!.EndStartupPhase();
                unowned = new LaunchThread(suffix, _ => Task.CompletedTask);
                Assert.NotNull(unowned.Instance);
                const System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                var proofField = typeof(SingleInstance).GetField("_unownedProfile", Private);
                Assert.True(proofField != null, "the test binds the private field name _unownedProfile of SingleInstance; it was renamed");
                var cts = typeof(SingleInstance).GetField("_cts", Private)?.GetValue(unowned.Instance) as CancellationTokenSource;
                Assert.True(cts != null, "the test binds the private field name _cts of SingleInstance; it was renamed");
                int markerHeldAtCancel = -1, proofGoneAtCancel = -1;     // -1: the cancel never ran
                var copy = unowned.Instance;
                probe = cts!.Token.Register(() =>
                {
                    Volatile.Write(ref markerHeldAtCancel, MarkerHeld() ? 1 : 0);
                    Volatile.Write(ref proofGoneAtCancel, proofField!.GetValue(copy) == null ? 1 : 0);
                });
                Exception? thrown = null;
                unowned.Run(instance =>
                {
                    var real = proofField!.GetValue(instance) as Mutex;
                    Assert.NotNull(real);
                    var dead = new Mutex();
                    dead.Dispose();
                    proofField!.SetValue(instance, dead);                // its release throws ObjectDisposedException
                    try { instance!.StepDown(); }
                    catch (Exception ex) { thrown = ex; }
                    finally
                    {
                        try { real!.ReleaseMutex(); } catch (ApplicationException) { }
                        real!.Dispose();
                    }
                });
                Assert.IsType<ObjectDisposedException>(thrown);          // the proof step did throw, unswallowed
                Assert.Equal(1, Volatile.Read(ref markerHeldAtCancel)); // the cancel still ran, with the marker still held
                Assert.Equal(1, Volatile.Read(ref proofGoneAtCancel));  // row C120: the proof had left its field by then
                Assert.False(MarkerHeld());                              // and then the marker was let go
            }
            finally
            {
                probe.Dispose();
                wedge.Set();
                unowned?.End();
                RestoreSeams(saved);
            }
        }

        /// <summary>Row C98: the step-down is called at the start of the desktop exit, before the toy stop and the save, and
        /// Program hands the exit the claimed instance's own step-down. The exit cannot run in a test (it stops the toys
        /// and saves the settings of the profile it runs on), so the two files are read in order, comments left out.
        /// Row C110: the scan matches literal source text. The exit method must OPEN with the guarded step-down call (one
        /// pattern anchored at the method's signature, so nothing can run above the call and the call cannot sit inside a
        /// condition, a lambda or a block comment), and Program must name DesktopExiting exactly once, in the assignment
        /// alone on its line after a finished statement. Every failure message names the text to restore.
        /// Row C122: STILL A TEXT MATCH, made harder to pass by a harmful edit. Comments are removed by a small reader that
        /// knows C# strings and characters, so a "//" inside a string no longer hides the rest of its line. The hook's name
        /// is counted across every source file of the app (bin and obj left out): one declaration, one invoke, one
        /// assignment, so a second write anywhere fails. The app's own subscription of the exit is pinned (one
        /// subscription to any Exit event in the app, one other mention of the exit method), so a wrapper in its place
        /// fails. The assignment must sit at the brace depth of the claim, with no preprocessor line between the two, so a
        /// block, a lambda body or an #if around it fails; a block comment around it removes it and fails the count.</summary>
        [Fact]
        public void TheDesktopExitStepsTheCopyDownBeforeTheToyStopAndTheSave()
        {
            var root = System.IO.Path.GetFullPath(System.IO.Path.Combine(ThisFolder(), "..", ".."));
            var appDir = System.IO.Path.Combine(root, "CCP.Avalonia");
            static string Code(string path) => StripComments(File.ReadAllText(path), blankStrings: false);
            static string Literal(string what) =>
                "this test matches literal source text (comments removed by a reader that knows C# strings): " + what;
            static int Count(string text, string pattern) => System.Text.RegularExpressions.Regex.Matches(text, pattern).Count;

            // Every source file of the app, bin and obj (build output, generated code) left out; strings blanked too.
            var sources = new System.Collections.Generic.List<(string Name, string Code)>();
            void Walk(string dir)
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*.cs"))
                    sources.Add((System.IO.Path.GetRelativePath(appDir, file), StripComments(File.ReadAllText(file), blankStrings: true)));
                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    var name = System.IO.Path.GetFileName(sub);
                    if (dir == appDir && (name.Equals("bin", StringComparison.OrdinalIgnoreCase) || name.Equals("obj", StringComparison.OrdinalIgnoreCase))) continue;
                    Walk(sub);
                }
            }
            Walk(appDir);
            Assert.True(sources.Count > 100, Literal($"the app's source files were not found under {appDir}"));
            string Where(string pattern) => string.Join(", ", sources.Where(s => Count(s.Code, pattern) > 0)
                .Select(s => $"{s.Name} x{Count(s.Code, pattern)}"));
            int Total(string pattern) => sources.Sum(s => Count(s.Code, pattern));
            Assert.True(Total(@"\bDesktopExiting\b") == 3,
                Literal($"the app must name DesktopExiting exactly three times (its declaration and invoke in App.axaml.cs, its assignment in Program.cs); found in: {Where(@"\bDesktopExiting\b")}"));
            Assert.True(Total(@"internal static Action\? DesktopExiting;") == 1 && Total(@"\bDesktopExiting\?\.Invoke\(\)") == 1
                    && Total(@"\bApp\.DesktopExiting = instance\.StepDown;") == 1,
                Literal("the three mentions must be \"internal static Action? DesktopExiting;\", \"DesktopExiting?.Invoke()\" and \"App.DesktopExiting = instance.StepDown;\"; restore them"));
            Assert.True(Total(@"\bExit\s*\+=") == 1 && Total(@"(?m)^[ \t]*desktop\.Exit \+= OnDesktopExit;[ \t\r]*$") == 1,
                Literal($"the app must subscribe to an Exit event exactly once, with \"desktop.Exit += OnDesktopExit;\" alone on its line; found in: {Where(@"\bExit\s*\+=")}"));
            Assert.True(Total(@"\bOnDesktopExit\b") == 2,
                Literal($"the app must name OnDesktopExit exactly twice (its signature and its subscription); found in: {Where(@"\bOnDesktopExit\b")}"));

            const string signature = "private void OnDesktopExit(object? sender, ControlledApplicationLifetimeExitEventArgs e)";
            const string opening = "{ try { DesktopExiting?.Invoke(); }";
            var app = Code(System.IO.Path.Combine(root, "CCP.Avalonia", "App.axaml.cs"));
            int start = app.IndexOf(signature, StringComparison.Ordinal);
            Assert.True(start >= 0 && start == app.LastIndexOf(signature, StringComparison.Ordinal),
                Literal($"App.axaml.cs must hold the signature \"{signature}\" exactly once; restore it"));
            var exit = app[start..];
            Assert.True(System.Text.RegularExpressions.Regex.IsMatch(exit,
                    @"\Aprivate void OnDesktopExit\(object\? sender, ControlledApplicationLifetimeExitEventArgs e\)\s*\{\s*try\s*\{\s*DesktopExiting\?\.Invoke\(\);\s*\}"),
                Literal($"the desktop exit must open with \"{opening}\" as its first statement, nothing above it and no condition around it; restore that text"));
            int stepDown = exit.IndexOf("DesktopExiting?.Invoke()", StringComparison.Ordinal);
            int toys = exit.IndexOf("StopHapticsForExit()", StringComparison.Ordinal);
            int save = exit.IndexOf("SaveSettingsOnExit(", StringComparison.Ordinal);
            Assert.True(toys > 0 && save > 0,
                Literal("the desktop exit must still call \"StopHapticsForExit()\" and \"SaveSettingsOnExit(\"; restore them or update this test"));
            Assert.True(stepDown < toys, Literal("\"DesktopExiting?.Invoke()\" must come before \"StopHapticsForExit()\"; restore that order"));
            Assert.True(stepDown < save, Literal("\"DesktopExiting?.Invoke()\" must come before \"SaveSettingsOnExit(\"; restore that order"));

            const string assignment = "App.DesktopExiting = instance.StepDown;";
            var program = Code(System.IO.Path.Combine(root, "CCP.Avalonia", "Program.cs"));
            int claim = program.IndexOf("using var instance = Platform.SingleInstance.Claim(", StringComparison.Ordinal);
            int run = program.IndexOf("StartWithClassicDesktopLifetime(", StringComparison.Ordinal);
            Assert.True(claim >= 0 && run > claim,
                Literal("Program.cs must hold \"using var instance = Platform.SingleInstance.Claim(\" before \"StartWithClassicDesktopLifetime(\"; restore them or update this test"));
            Assert.True(System.Text.RegularExpressions.Regex.Matches(program, @"\bDesktopExiting\b").Count == 1,
                Literal($"Program.cs must name DesktopExiting exactly once, in \"{assignment}\"; restore that single line"));
            var line = System.Text.RegularExpressions.Regex.Match(program,
                @"^[ \t]*App\.DesktopExiting = instance\.StepDown;[ \t\r]*$", System.Text.RegularExpressions.RegexOptions.Multiline);
            Assert.True(line.Success, Literal($"\"{assignment}\" must stand alone on its line in Program.cs; restore that line"));
            Assert.True(program[..line.Index].TrimEnd().EndsWith(';'),
                Literal($"the code line above \"{assignment}\" in Program.cs must end a statement with \";\" (no condition or opening brace above it); restore the plain line"));
            int assign = line.Index;
            Assert.True(assign > claim && assign < run,
                Literal($"\"{assignment}\" must sit after the claim and before \"StartWithClassicDesktopLifetime(\" in Program.cs; restore it there"));
            // Row C122: the same block as the claim (strings blanked, so a brace inside a string is not counted) and no
            // preprocessor line between the claim and the assignment.
            var blank = StripComments(File.ReadAllText(System.IO.Path.Combine(appDir, "Program.cs")), blankStrings: true);
            Assert.Equal(program.Length, blank.Length);
            static int Depth(string text, int at) => text[..at].Count(c => c == '{') - text[..at].Count(c => c == '}');
            // Neither the claim nor the exit subscription may disappear in a build configuration.
            static void RequireUnconditional(string source, int position)
            {
                Assert.True(position >= 0);
                int depth = 0;
                foreach (System.Text.RegularExpressions.Match directive in
                    System.Text.RegularExpressions.Regex.Matches(source[..position], @"(?m)^\s*#\s*(if|endif)\b"))
                    depth += directive.Groups[1].Value == "if" ? 1 : -1;
                Assert.Equal(0, depth);
            }
            RequireUnconditional(blank, claim);
            var appBlank = StripComments(File.ReadAllText(System.IO.Path.Combine(appDir, "App.axaml.cs")), blankStrings: true);
            RequireUnconditional(appBlank, appBlank.IndexOf("desktop.Exit += OnDesktopExit;", StringComparison.Ordinal));
            // Only a failed claim may return before the exit hook is installed.
            var gap = blank[claim..assign];
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(gap, @"\breturn\b").Cast<System.Text.RegularExpressions.Match>());
            Assert.Matches(@"if\s*\(instance is null\)\s*\{[^{}]*\breturn\b[^{}]*\}", gap);
            Assert.True(Depth(blank, assign) == Depth(blank, claim),
                Literal($"\"{assignment}\" must sit in the same block as the claim in Program.cs (no block, lambda body or other braces around it); restore it there"));
            Assert.False(System.Text.RegularExpressions.Regex.IsMatch(program[claim..assign], @"^[ \t]*#", System.Text.RegularExpressions.RegexOptions.Multiline),
                Literal($"no preprocessor line (#if, #else, #endif, ...) may stand between the claim and \"{assignment}\" in Program.cs; remove it"));
        }

        [Fact]
        public void EscapedLeadingQuoteDoesNotHideTheFollowingStatement()
        {
            var code = StripComments("var value = @\"\"\"quoted\"; Next();", blankStrings: true);
            Assert.Contains("Next();", code);
            Assert.DoesNotContain("quoted", code);
        }

        /// <summary>Row C122: C# source with its comments turned into spaces (line breaks kept, so positions and lines stay),
        /// reading strings ("...", @"...", $"...", raw """...""") and characters ('.') so that comment marks inside them
        /// stay code. With <paramref name="blankStrings"/> the insides of strings and characters become spaces too. A text
        /// reader, not a compiler: an interpolation hole holding a string of its own may be read a little off.</summary>
        static string StripComments(string src, bool blankStrings)
        {
            var o = new System.Text.StringBuilder(src.Length);
            int i = 0, n = src.Length;
            void Blank(int from, int to, bool keep)
            {
                for (int k = from; k < to; k++) o.Append(keep || src[k] == '\n' || src[k] == '\r' ? src[k] : ' ');
            }
            while (i < n)
            {
                char c = src[i];
                if (c == '/' && i + 1 < n && src[i + 1] == '/')
                {
                    int end = src.IndexOf('\n', i);
                    if (end < 0) end = n;
                    Blank(i, end, keep: false);
                    i = end;
                }
                else if (c == '/' && i + 1 < n && src[i + 1] == '*')
                {
                    int end = src.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    end = end < 0 ? n : end + 2;
                    Blank(i, end, keep: false);
                    i = end;
                }
                else if (c == '"' || ((c == '@' || c == '$') && i + 1 < n && (src[i + 1] == '"' || src[i + 1] == '@' || src[i + 1] == '$')))
                {
                    int start = i;
                    bool verbatim = false;
                    while (i < n && (src[i] == '@' || src[i] == '$')) { verbatim |= src[i] == '@'; i++; }
                    if (i >= n || src[i] != '"') { Blank(start, i, keep: true); continue; }
                    int quotes = 0;
                    while (i + quotes < n && src[i + quotes] == '"') quotes++;
                    int open = i;
                    int body;
                    int end;
                    if (quotes >= 3 && !verbatim)
                    {
                        // A raw string: it ends at the same run of quotes.
                        body = i + quotes;
                        int close = src.IndexOf(new string('"', quotes), body, StringComparison.Ordinal);
                        end = close < 0 ? n : close + quotes;
                        Blank(start, body, keep: true);
                        Blank(body, close < 0 ? n : close, keep: !blankStrings);
                        Blank(close < 0 ? n : close, end, keep: true);
                        i = end;
                        continue;
                    }
                    body = open + 1;
                    int k2 = body;
                    while (k2 < n)
                    {
                        if (verbatim) { if (src[k2] == '"') { if (k2 + 1 < n && src[k2 + 1] == '"') { k2 += 2; continue; } break; } }
                        else if (src[k2] == '\\') { k2 += 2; continue; }
                        else if (src[k2] == '"' || src[k2] == '\n') break;
                        k2++;
                    }
                    if (k2 > n) k2 = n;
                    end = k2 < n && src[k2] == '"' ? k2 + 1 : k2;
                    Blank(start, body, keep: true);
                    Blank(body, k2, keep: !blankStrings);
                    Blank(k2, end, keep: true);
                    i = end;
                }
                else if (c == '\'')
                {
                    int k3 = i + 1;
                    while (k3 < n && src[k3] != '\'' && src[k3] != '\n') k3 += src[k3] == '\\' ? 2 : 1;
                    if (k3 > n) k3 = n;
                    int end = k3 < n && src[k3] == '\'' ? k3 + 1 : k3;
                    o.Append('\'');
                    Blank(i + 1, k3, keep: !blankStrings);
                    Blank(k3, end, keep: true);
                    i = end;
                }
                else { o.Append(c); i++; }
            }
            return o.ToString();
        }

        /// <summary>Row C89 T5: the new pipe is one character longer than the show pipe and never equal to it. On Unix .NET
        /// puts a pipe at the temp folder plus "CoreFxPipe_" plus its name, and a socket path holds 107 characters: with
        /// the default "/tmp/" a user name of 32 and a profile suffix of 13 still fit.</summary>
        [Fact]
        public void ThePipeOfTheCopyWithoutTheMutexFits()
        {
            var suffix = SingleInstance.SuffixFor("/home/u/ccp-profile", preview: false);
            Assert.Equal(13, suffix.Length);
            var show = FixturePipe(suffix);
            var pipe = SingleInstance.UnownedPipe(suffix);
            Assert.Equal(show.Length + 1, pipe.Length);
            Assert.NotEqual(show, pipe);
            int forAUserOf32 = pipe.Length - Environment.UserName.Length + 32;
            Assert.True("/tmp/CoreFxPipe_".Length + forAUserOf32 <= 107, $"{forAUserOf32}");
        }

        /// <summary>Review R4: on Unix a plain mutex name is per Unix session, so an autostart launch and a
        /// menu launch ran as two instances on one profile. Unix claims one mutex per user for every session;
        /// Windows keeps WPF's plain name for the installer's AppMutex.</summary>
        [Fact]
        public void UnixClaimsOneInstancePerUserAcrossSessions()
        {
            var options = SingleInstance.UnixMutexOptions();
            if (OperatingSystem.IsWindows())
            {
                Assert.Null(options);
                return;
            }
            Assert.NotNull(options);
            Assert.False(options!.Value.CurrentSessionOnly);
            Assert.True(options.Value.CurrentUserOnly);
        }
    }
}
