using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ConditioningControlPanel.Avalonia.Platform
{
    /// <summary>
    /// WPF's single-instance gate (App.xaml.cs:2056-2223) on both OSes. The mutex name is WPF's, because the
    /// installer's AppMutex and InitializeSetup look for it. WPF's named EventWaitHandles do not exist on Unix,
    /// so the show request and its ack travel over a named pipe (a Unix socket on Linux) instead. The request
    /// carries WPF's surface handoff (LauncherHandoff payload, App.xaml.cs:1951) in place of its handoff file:
    /// one length byte (255 introduces a four-byte little-endian length, capped at 65536 bytes),
    /// then the UTF-8 payload; length 0 is a bare relaunch.
    /// </summary>
    internal sealed class SingleInstance : IDisposable
    {
        public const string MutexName = "ConditioningControlPanel_SingleInstance_Mutex";
        internal static int ShowAckTimeoutMs = 10000;                // WPF App.xaml.cs:68; tests shorten it
        /// <summary>WPF KillStaleInstances (App.xaml.cs:4157); tests swap it so nothing real is killed.</summary>
        internal static Func<int> KillStale = () => KillStaleInstances("");
        /// <summary>Row C89: the same takeover for the copy that runs without the instance mutex; it looks only for the
        /// tagged profile marker, so it can never end the copy that holds the mutex. Tests swap it.</summary>
        internal static Func<int> KillUnowned = () => KillStaleInstances(UnownedTag);
        internal static TimeSpan LegacyTakeoverWait = TimeSpan.FromSeconds(8);   // WPF App.xaml.cs:2099
        internal static TimeSpan StaleTakeoverWait = TimeSpan.FromSeconds(3);    // WPF App.xaml.cs:2151; tests shorten it

        /// <summary>Row C89: the name tag of the copy that runs without the instance mutex, on its marker mutex and on
        /// its profile marker.</summary>
        internal const string UnownedTag = "_unowned";

        /// <summary>Row C89: the pipe the copy that runs without the instance mutex answers on. Its prefix differs from
        /// the show pipe's, so no user name makes the two names equal.</summary>
        internal static string UnownedPipe(string suffix) =>
            OperatingSystem.IsMacOS() ? MacPipeName(Environment.UserName, suffix, true) :
            "ConditioningControlPanel_ShowWindow_Unowned_" + Environment.UserName + suffix;

        internal static string ShowPipe(string suffix) =>
            OperatingSystem.IsMacOS() ? MacPipeName(Environment.UserName, suffix, false) :
            "ConditioningControlPanel_ShowWindow_Signal_" + Environment.UserName + suffix;

        // .NET adds CoreFxPipe_ under the user's long Darwin temporary directory.
        // Bound both names in ASCII bytes without truncating the user or profile input.
        internal static string MacPipeName(string user, string suffix, bool unowned)
        {
            var identity = Encoding.UTF8.GetBytes(user + "\0" + suffix);
            return (unowned ? "ccpu_" : "ccp_") + Convert.ToHexString(SHA256.HashData(identity))[..24];
        }

        readonly Mutex _mutex;
        readonly bool _owned;
        readonly Mutex? _profileMarker;
        readonly CancellationTokenSource _cts = new();
        volatile bool _startupPhase = true;

        Mutex? _unownedMarker;
        Mutex? _unownedProfile;

        /// <summary>Row C99: the listener's task, null for a copy that does not listen. Nothing in the app waits on it;
        /// tests wait on it for an ended copy's pipe to close, as a process ending closes it.</summary>
        internal readonly Task? Listener;

        SingleInstance(Mutex mutex, bool owned, string pipe, string suffix, Func<string?, Task> show, Mutex? unownedMarker = null)
        {
            _mutex = mutex;
            _owned = owned;
            _unownedMarker = unownedMarker;
            if (owned) _profileMarker = RegisterProfileMarker(suffix);
            // Only the mutex owner answers; an unowned run (wedged primary) would fight it for the pipe.
            if (owned) Listener = Task.Run(() => ListenAsync(pipe, show, () => _startupPhase, _cts.Token));
            else if (unownedMarker != null)
            {
                // Row C89: the copy that runs without the instance mutex proves its profile under the tagged marker and
                // answers later launches on its own pipe, so a relaunch beside it brings it up instead of exiting.
                try { _unownedProfile = RegisterProfileMarker(suffix + UnownedTag); }
                catch (Exception ex) { Serilog.Log.Warning(ex, "[LIFECYCLE] Could not register the profile marker of the copy running without the instance mutex"); }
                Listener = Task.Run(() => ListenAsync(UnownedPipe(suffix), show, () => _startupPhase, _cts.Token));
            }
        }

        /// <summary>Row C89: the copy that runs without the instance mutex steps down at the start of its exit, before the
        /// save: first its profile proof goes, so a relaunch can no longer end it, then its listener, then the marker, so
        /// the next launch runs as the new copy. Call on the thread that claimed. Does nothing for an owned copy.
        /// Row C100: each field is nulled right after its dispose and the marker goes in a finally, so a second call (the
        /// one from Dispose) after a first that threw does nothing and cannot throw out of Main.
        /// Row C108: the three steps are nested, so a proof step that throws is still followed by the cancel and then the
        /// marker, in that order; the marker is taken out of its field in one exchange, so it is released only once.
        /// Row C120: the proof is taken out of its field the same way and disposed in a finally, so on every path its
        /// handle is closed and its field empty before the cancel runs, and a later call never touches it again. A real
        /// lock's release on Windows throws only the "not this thread's" kind (swallowed) or the disposed kind (its handle
        /// already closed), so the finally is a guard for a release that throws anything else, as it may on Unix.</summary>
        public void StepDown()
        {
            if (_unownedMarker == null) return;
            try
            {
                var proof = Interlocked.Exchange(ref _unownedProfile, null);
                if (proof != null)
                {
                    try { proof.ReleaseMutex(); }
                    catch (ApplicationException) { }
                    finally { proof.Dispose(); }
                }
            }
            finally
            {
                try { _cts.Cancel(); }
                finally
                {
                    var marker = Interlocked.Exchange(ref _unownedMarker, null);
                    if (marker != null)
                    {
                        try { marker.ReleaseMutex(); } catch (ApplicationException) { }
                        finally { marker.Dispose(); }
                    }
                }
            }
        }

        /// <summary>WPF App.xaml.cs:4069-4074: called after successful desktop initialization. Until then the listener
        /// acks before the show runs (WPF 2177-2185), so a relaunch during a slow cold start does not kill a healthy
        /// primary whose UI thread is not pumping yet; afterwards the ack waits for the show, so a wedged
        /// dispatcher reads as wedged again.</summary>
        public void EndStartupPhase() => _startupPhase = false;

        /// <summary>A sandboxed profile (CCP_USERDATA_DIR) is a different instance, so kc and tests never
        /// wake or block the user's real app. The Windows preview (PreviewProfile) runs beside WPF, so it takes
        /// <see cref="PreviewSuffix"/>; any other shipped build holds WPF's exact name.</summary>
        public static string SandboxSuffix() => SuffixFor(Environment.GetEnvironmentVariable("CCP_USERDATA_DIR"), Preview);

        /// <summary>Program.Main sets it from CCP.Core PreviewProfile.IsActive before the first Claim (this file also
        /// builds alone in Tests/CCP.SingleInstance.Probe, without Core).</summary>
        internal static bool Preview { get; set; }

        /// <summary>installer-preview.iss MyAppMutex is MutexName + this (InstallerPreviewContractTests).</summary>
        public const string PreviewSuffix = "_Preview";

        internal static string SuffixFor(string? userDataDir, bool preview)
        {
            var dir = userDataDir;
            if (string.IsNullOrEmpty(dir)) return preview ? PreviewSuffix : "";
            if (OperatingSystem.IsWindows()) dir = dir.ToUpperInvariant();
            return "_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(dir)))[..12];
        }

        /// <summary>B258 a: the suffix of the profile folder this run RESOLVED to, so a sandbox value that resolves to the
        /// default folder (that folder spelled out, with a trailing separator, or a blank or relative value, which the
        /// resolver ignores) holds the default names and cannot run a second copy on the real profile. Another folder
        /// is hashed in its normalised form.</summary>
        internal static string SuffixForProfile(string? resolvedDir, string? defaultDir, bool preview)
        {
            var resolved = NormalizeDir(resolvedDir);
            if (resolved is null || string.Equals(resolved, NormalizeDir(defaultDir), PathCmp)) return preview ? PreviewSuffix : "";
            return SuffixFor(resolved, preview);
        }

        static string? NormalizeDir(string? dir)
        {
            var full = Normalize(dir);
            if (full is null) return null;
            var trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return trimmed.Length == 0 || trimmed.EndsWith(':') ? full : trimmed;   // keep "/" and "C:\" whole
        }

        /// <summary>The suffix the running Claim was given, so the takeover looks for the profile marker it registered.</summary>
        static volatile string? _claimedSuffix;

        /// <summary>Null means a live primary acknowledged the show request and this launch must exit.</summary>
        public static SingleInstance? Claim(string suffix, Func<string?, Task> show, string? payload = null)
        {
            var pipe = ShowPipe(suffix);
            _claimedSuffix = suffix;
            var mutex = CreateMutex(MutexName + suffix, out bool owned);
            if (!owned && CloseOlder() > 0)
            {
                try { owned = mutex.WaitOne(StaleTakeoverWait); }
                catch (AbandonedMutexException) { owned = true; }
            }
            if (owned) return new SingleInstance(mutex, owned, pipe, suffix, show);
            // C73: the send gate is held across the whole takeover (the show request, the kill and the wait for the
            // mutex) and released on every path before this returns. A launch queued behind it then reaches the
            // replacement, or nobody, and exits; it no longer reaches the hung copy, is dropped unanswered and runs a
            // second takeover that starts without the mutex.
            using var gate = CreateMutex(pipe + "_send", out bool ownsGate);
            try
            {
                bool? acked;
                try { ownsGate = TakeSendGate(gate, ownsGate); acked = SendShow(pipe, payload); }
                catch (Exception ex) { Serilog.Log.Warning(ex, "Single-instance show request failed"); acked = null; }
                if (acked == true) { mutex.Dispose(); return null; }
                // No listener: a primary still exiting mid-update (#466) - wait for it, else exit (WPF 2089-2108).
                // Listener but no ack: wedged primary. Kill it and take over (WPF 2147); the kill fails closed.
                // If nothing is killed, run without the mutex after the short wait (WPF 2140-2154).
                if (acked == false)
                {
                    int killed = 0;
                    try { killed = KillStale(); } catch (Exception ex) { Serilog.Log.Warning(ex, "[LIFECYCLE] Takeover failed"); }
                    Serilog.Log.Warning("[LIFECYCLE] Recovered from a stale instance that did not acknowledge the show request; killed {Killed}", killed);
                }
                try { owned = mutex.WaitOne(acked == null ? LegacyTakeoverWait : StaleTakeoverWait); }
                catch (AbandonedMutexException) { owned = true; }
                if (!owned && acked == null)
                {
                    mutex.Dispose();
                    Serilog.Log.Warning("[LIFECYCLE] Instance name held without a reply. Other copies: {Copies}", OtherCopies());
                    return null;
                }
                // C79: a hung copy that cannot be ended (another install folder, an elevated copy) let every later
                // relaunch run as one more copy without the mutex. One unowned run per profile holds this marker.
                // Row C89: a launch beside it hands its request to that copy and exits only when the copy acknowledged;
                // a copy that does not answer is ended as a hung owner is, and this launch takes its place; one that
                // cannot be ended leaves this launch running beside it without the marker.
                Mutex? unowned = null;
                if (!owned)
                {
                    Mutex? marker = null;
                    Exception? failed = null;
                    try
                    {
                        marker = CreateMutex(MutexName + suffix + UnownedTag, out bool holds);
                        if (holds) { unowned = marker; marker = null; }
                        else
                        {
                            bool? heard = SendShow(UnownedPipe(suffix), payload);
                            if (heard == true)
                            {
                                Serilog.Log.Information("[LIFECYCLE] The copy running without the instance mutex acknowledged the show request; this launch exits");
                                marker.Dispose();
                                mutex.Dispose();
                                return null;
                            }
                            if (heard == false)
                            {
                                try { KillUnowned(); }
                                catch (Exception ex) { Serilog.Log.Warning(ex, "[LIFECYCLE] Takeover of the copy running without the instance mutex failed"); }
                            }
                            bool held;
                            try { held = marker.WaitOne(heard == null ? LegacyTakeoverWait : StaleTakeoverWait); }
                            catch (AbandonedMutexException) { held = true; }
                            if (held) { unowned = marker; marker = null; }
                        }
                    }
                    catch (Exception ex) { failed = ex; }
                    if (unowned == null)
                    {
                        Serilog.Log.Warning(failed, "[LIFECYCLE] The copy running without the instance mutex did not answer and could not be ended; this launch runs beside it");
                        marker?.Dispose();
                    }
                }
                // Built before the gate opens, so the listener of a replacement starts first.
                return new SingleInstance(mutex, owned, pipe, suffix, show, unowned);
            }
            finally { if (ownsGate) gate.ReleaseMutex(); }
        }

        /// <summary>Waits for the send gate when another launch holds it. No timeout: each holder is bounded (connect
        /// plus ack time, plus a takeover's kill and mutex wait) and a dead one abandons the gate, so the wait ends.
        /// A timeout here read a queue of slow but healthy handoffs as "nobody listening" and the launch exited with
        /// its request undelivered.</summary>
        static bool TakeSendGate(Mutex gate, bool ownsGate)
        {
            if (ownsGate) return true;
            try { gate.WaitOne(); }
            catch (AbandonedMutexException) { }
            return true;
        }

        /// <summary>The options of the instance mutex on Unix, null on Windows. Windows keeps WPF's plain
        /// name (session-local there, which is what the installer's AppMutex looks for). On Unix a plain name
        /// is scoped to the Unix SESSION, so an autostart launch and a menu launch (different sessions, or a
        /// <c>setsid</c> start) each got their own mutex and two instances ran on one profile (review R4).
        /// Per user across every session: one app per user, never blocked by another user's.</summary>
        internal static NamedWaitHandleOptions? UnixMutexOptions() =>
            OperatingSystem.IsWindows() ? null : new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = false };

        static Mutex CreateMutex(string name, out bool owned) =>
            UnixMutexOptions() is { } options
                ? new Mutex(true, name, options, out owned)
                : new Mutex(true, name, out owned);

        static StringComparison PathCmp => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        /// <summary>The name installer-avalonia.iss installs the executable under (MyAppExeName, without ".exe");
        /// a contract test reads it from the installer so a rename there breaks the build.</summary>
        internal const string InstalledName = "ConditioningControlPanel";

        /// <summary>Only the app's own executable may kill: under `dotnet x.dll` or a testhost the same path is
        /// shared by unrelated processes (other apps, parallel test shards), so the takeover aborts. Exactly two
        /// names are the app: the assembly's and the one the Windows installer gives it.</summary>
        internal static bool IsAppExecutable(string? selfPath)
        {
            if (string.IsNullOrWhiteSpace(selfPath)) return false;
            var name = Path.GetFileName(selfPath.Trim());   // not GetFileNameWithoutExtension: "CCP.Avalonia" -> "CCP"
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
            return string.Equals(name, typeof(SingleInstance).Assembly.GetName().Name, PathCmp)
                || string.Equals(name, InstalledName, PathCmp);
        }

        /// <summary>WPF's fail-closed match (App.xaml.cs:4141-4155): kill only a process whose image path is
        /// readable AND equals ours; an unreadable path is never a target.</summary>
        internal static bool IsSameBuild(string? selfPath, string? otherPath) =>
            Normalize(selfPath) is { } s && Normalize(otherPath) is { } o && string.Equals(s, o, PathCmp);

        static string? Normalize(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            try { return Path.GetFullPath(path.Trim()); } catch { return path.Trim(); }
        }

        internal static string OtherCopies()
        {
            var paths = new System.Collections.Generic.List<string>();
            try
            {
                using var me = Process.GetCurrentProcess();
                foreach (var other in Process.GetProcessesByName(me.ProcessName))
                {
                    using (other)
                        if (other.Id != me.Id && ImagePath(other) is { } path)
                            paths.Add($"{other.Id}: {path}");
                }
            }
            catch { }
            return paths.Count == 0 ? "held by a copy that does not answer" : string.Join(", ", paths);
        }

        // Linux answers from the kernel (/proc/<pid>/exe), like WPF's QueryFullProcessImageName; MainModule second.
        static string? ImagePath(Process proc)
        {
            try { if (OperatingSystem.IsLinux() && new FileInfo($"/proc/{proc.Id}/exe").LinkTarget is { } t) return t; }
            catch (Exception) { }
            try { return proc.MainModule?.FileName; } catch { return null; }
        }

        // WPF App.xaml.cs:4157 targets this executable. CCP_USERDATA_DIR adds a profile boundary:
        // a live kernel object proves the target claimed our profile, on Windows as well as Unix.
        // PID + start time prevent an old marker from identifying a reused PID. No target memory is read.
        static string ProfileMarkerName(Process process, string suffix)
        {
            // Linux Process.StartTime converts boot ticks through a per-process boot-time estimate.
            // Use the kernel's stable start tick directly so two processes compute the same marker.
            string started;
            if (OperatingSystem.IsLinux())
            {
                string stat = File.ReadAllText($"/proc/{process.Id}/stat");
                started = stat[(stat.LastIndexOf(')') + 2)..].Split(' ', StringSplitOptions.RemoveEmptyEntries)[19];
            }
            else started = process.StartTime.ToUniversalTime().Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return $"CCP_InstanceProfile_{process.Id}_{started}{suffix}";
        }

        internal static Mutex RegisterProfileMarker(string suffix)
        {
            using var me = Process.GetCurrentProcess();
            return CreateMutex(ProfileMarkerName(me, suffix), out _);
        }

        internal static bool HasProfileMarker(Process process, string suffix)
        {
            try
            {
                string name = ProfileMarkerName(process, suffix);
                bool found = UnixMutexOptions() is { } options
                    ? Mutex.TryOpenExisting(name, options, out var marker)
                    : Mutex.TryOpenExisting(name, out marker);
                marker?.Dispose();
                return found;
            }
            catch { return false; } // Missing, inaccessible or exited: never a kill target.
        }

        /// <summary>Tests swap it so nothing real is closed.</summary>
        internal static Func<int> CloseOlder = CloseOlderBuilds;
        /// <summary>The build an executable belongs to, null when it cannot be read; the test probe swaps it.</summary>
        internal static Func<string, Version?> BuildOf = ReadBuild;
        internal static TimeSpan OlderExitWait = TimeSpan.FromSeconds(5);   // a clean exit saves the settings; tests shorten it
        const string DeletedMark = " (deleted)";   // the kernel's suffix for a running file that was replaced or removed

        internal static Version? ReadBuild(string exePath)
        {
            try
            {
                // The Linux apphost carries no version, so the managed dll beside it answers.
                var dll = Path.Combine(Path.GetDirectoryName(exePath) ?? "", typeof(SingleInstance).Assembly.GetName().Name + ".dll");
                if (!File.Exists(dll)) return null;
                var v = FileVersionInfo.GetVersionInfo(dll);
                return v.FileVersion is null ? null : new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart, v.FilePrivatePart);
            }
            catch (Exception) { return null; }
        }

        /// <summary>True when the copy running from <paramref name="otherPath"/> should make room for ours: its files
        /// were replaced or removed under it, or it is a lower build in another folder. Unknown builds stay.</summary>
        internal static bool IsOlderBuild(string? selfPath, string? otherPath)
        {
            if (Normalize(selfPath) is not { } self || string.IsNullOrWhiteSpace(otherPath)) return false;
            if (otherPath.EndsWith(DeletedMark, StringComparison.Ordinal)) return true;
            if (IsSameBuild(self, otherPath)) return false;
            return BuildOf(self) is { } ours && BuildOf(otherPath) is { } theirs && theirs < ours;
        }

        /// <summary>Linux has no installer that closes the old app: a tester unpacks the new build beside the old one,
        /// which still runs, and the launch was handed to the OLD copy and ended without a window (preview 1216).
        /// So a newer build asks an older copy of this profile to exit, the same SIGTERM a logout sends, and only
        /// kills it when it is frozen. Returns how many are gone. Windows: Setup already does this.</summary>
        static int CloseOlderBuilds()
        {
            if (!OperatingSystem.IsLinux()) return 0;
            int closed = 0;
            try
            {
                string? self = Normalize(Environment.ProcessPath);
                if (!IsAppExecutable(self)) return 0;
                string suffix = _claimedSuffix ?? SandboxSuffix();
                using var me = Process.GetCurrentProcess();
                foreach (var proc in Process.GetProcessesByName(me.ProcessName))
                {
                    using (proc)
                    {
                        try
                        {
                            if (proc.Id == Environment.ProcessId) continue;
                            var other = ImagePath(proc);
                            if (!IsOlderBuild(self, other) || !HasProfileMarker(proc, suffix)) continue;
                            Serilog.Log.Information("[LIFECYCLE] An older copy is still running (pid {Pid}, {Path}); closing it", proc.Id, other);
                            SendSignal(proc.Id, SigTerm);
                            if (!proc.WaitForExit(OlderExitWait))
                            {
                                // Frozen: its second SIGTERM hands other apps their volume back and ends it without the UI.
                                SendSignal(proc.Id, SigTerm);
                                if (!proc.WaitForExit(TimeSpan.FromSeconds(2))) proc.Kill();
                                if (!proc.WaitForExit(TimeSpan.FromSeconds(5))) continue;
                            }
                            closed++;
                        }
                        catch (Exception ex) { Serilog.Log.Warning("[LIFECYCLE] Could not close an older copy: {Error}", ex.Message); }
                    }
                }
            }
            catch (Exception ex) { Serilog.Log.Warning("[LIFECYCLE] Could not look for older copies: {Error}", ex.Message); }
            return closed;
        }

        const int SigTerm = 15;
        [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
        static extern int SendSignal(int pid, int signal);

        /// <summary>WPF App.xaml.cs:4157-4217: terminate every OTHER process running our exact executable;
        /// returns how many were actually terminated. Each verdict is logged. Row C89: <paramref name="tag"/> is empty for
        /// the copy that holds the instance mutex and <see cref="UnownedTag"/> for the one that runs without it; the
        /// proof is the same for both.</summary>
        static int KillStaleInstances(string tag)
        {
            int killed = 0;
            try
            {
                string? self = Normalize(Environment.ProcessPath);
                string suffix = (_claimedSuffix ?? SandboxSuffix()) + tag;
                if (!IsAppExecutable(self))
                {
                    Serilog.Log.Warning("[LIFECYCLE] Takeover aborted: we run {Self}, not the app executable, so no other process can be confirmed to be this build", self);
                    return 0;
                }
                using var me = Process.GetCurrentProcess();
                foreach (var proc in Process.GetProcessesByName(me.ProcessName))
                {
                    int id = -1;
                    try
                    {
                        id = proc.Id;
                        if (id == Environment.ProcessId) continue;
                        var other = ImagePath(proc);
                        if (!IsSameBuild(self, other))
                        {
                            Serilog.Log.Warning("[LIFECYCLE] Takeover skipped pid {Pid}: it runs {Other}, we run {Self}", id, other ?? "(unreadable)", self);
                            continue;
                        }
                        if (!HasProfileMarker(proc, suffix))
                        {
                            Serilog.Log.Warning("[LIFECYCLE] Takeover skipped pid {Pid}: not provably the same profile (CCP_USERDATA_DIR)", id);
                            continue;
                        }
                        proc.Kill();
                        if (!proc.WaitForExit(5000)) continue;
                        killed++;
                        Serilog.Log.Warning("[LIFECYCLE] Takeover killed pid {Pid} ({Path}) after it failed to acknowledge the show request", id, other);
                    }
                    catch (Exception ex) { Serilog.Log.Warning("[LIFECYCLE] Takeover could not act on pid {Pid}: {Error}", id, ex.Message); }
                    finally { proc.Dispose(); }
                }
            }
            catch (Exception ex) { Serilog.Log.Warning("[LIFECYCLE] Takeover could not enumerate processes: {Error}", ex.Message); }
            return killed;
        }

        /// <summary>The show request, for a caller that already holds the send gate (one sender at a time: the listener
        /// serves one request at a time). true = acked, false = connected but no ack in time, null = nobody listening.</summary>
        static bool? SendShow(string pipe, string? payload)
        {
            var bytes = Encoding.UTF8.GetBytes(payload ?? "");
            if (bytes.Length > 65536) bytes = Array.Empty<byte>();   // unreadable reads as a bare relaunch
            try
            {
                using var c = new NamedPipeClientStream(".", pipe, PipeDirection.InOut,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                c.Connect(1000);
                // Preserve short launcher payloads; 255 introduces a bounded extended length for media paths.
                c.WriteByte(bytes.Length >= byte.MaxValue ? byte.MaxValue : (byte)bytes.Length);
                if (bytes.Length >= byte.MaxValue)
                {
                    var size = new byte[4];
                    System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(size, bytes.Length);
                    c.Write(size);
                }
                c.Write(bytes);
                c.Flush();
                using var cts = new CancellationTokenSource(ShowAckTimeoutMs);
                var buf = new byte[1];
                if (c.ReadAsync(buf, cts.Token).AsTask().GetAwaiter().GetResult() != 1) return false;
                // Older primaries may close immediately after the ack. It still proves liveness.
                try { c.WriteByte(1); } catch (IOException) { } catch (ObjectDisposedException) { }
                // Keep the send gate until the primary drops this connection. On Windows the next sender can
                // connect only once the listener listens again, and its one connect second must not include
                // the primary's hop from the receipt to Disconnect (a slow hop lost a queued launch in CI).
                using var drained = new CancellationTokenSource(ShowAckTimeoutMs);
                try { c.ReadAsync(buf, drained.Token).AsTask().GetAwaiter().GetResult(); }
                catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
                return true;
            }
            catch (TimeoutException) { return null; }
            catch (OperationCanceledException) { return false; }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Single-instance show request failed"); return null; }
        }

        // The client confirms receipt before Disconnect can discard an unread ack on Windows.
        internal static async Task AcknowledgeAsync(Stream pipe, CancellationToken ct)
        {
            await pipe.WriteAsync(new byte[] { 1 }, ct);
            await pipe.FlushAsync(ct);
            // A legacy client closes after reading the ack; a stalled client must not block the queue forever.
            using var receiptTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            receiptTimeout.CancelAfter(TimeSpan.FromSeconds(10));
            try { await pipe.ReadAsync(new byte[1], receiptTimeout.Token); }
            catch (IOException) { }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        }

        static async Task ListenAsync(string pipe, Func<string?, Task> show, Func<bool> startupPhase, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    // Keep the listening endpoint alive between requests. Recreating it after every ack
                    // lets a racing Unix client connect to the old socket just before it is disposed.
                    await using var s = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    // A show that outlived the ack time. While it runs every request is dropped unanswered
                    // (the client reads "not shown") and no second show is queued behind it.
                    Task? lateShow = null;
                    while (!ct.IsCancellationRequested)
                    {
                        bool connected = false;
                        try
                        {
                            await s.WaitForConnectionAsync(ct);
                            connected = true;
                            var len = new byte[1];
                            await s.ReadExactlyAsync(len, ct);
                            int count = len[0];
                            if (count == byte.MaxValue)
                            {
                                var size = new byte[4];
                                await s.ReadExactlyAsync(size, ct);
                                count = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(size);
                                if (count < 0 || count > 65536) continue;
                            }
                            var body = new byte[count];
                            await s.ReadExactlyAsync(body, ct);
                            string? payload = body.Length == 0 ? null : Encoding.UTF8.GetString(body);
                            if (startupPhase())
                            {
                                // Ack first while startup is in progress, but queue this handoff before
                                // accepting another one so startup requests keep their arrival order.
                                await AcknowledgeAsync(s, ct);
                                s.Disconnect();
                                connected = false;
                                Task shown;
                                try { shown = show(payload); } catch (Exception ex) { shown = Task.FromException(ex); }
                                _ = shown.ContinueWith(
                                    t => Serilog.Log.Warning(t.Exception, "Single-instance show failed"),
                                    TaskContinuationOptions.OnlyOnFaulted);
                                continue;
                            }
                            if (lateShow is { IsCompleted: false })
                            {
                                Serilog.Log.Warning("[LIFECYCLE] A relaunch arrived while an earlier show is still running; not answered");
                                continue;   // the finally drops the connection without a byte written
                            }
                            lateShow = null;
                            Task showing;
                            try { showing = show(payload); } catch (Exception ex) { showing = Task.FromException(ex); }
                            // The show is bounded by the ack time, so one that never finishes cannot hold the one
                            // pipe instance and turn every later launch into "nobody listening". On timeout the
                            // connection is dropped with NO byte written: the client counts bytes, any byte is an ack.
                            if (!showing.IsCompleted
                                && await Task.WhenAny(showing, Task.Delay(ShowAckTimeoutMs, ct)) != showing)
                            {
                                ct.ThrowIfCancellationRequested();
                                lateShow = showing;
                                _ = showing.ContinueWith(
                                    t => Serilog.Log.Warning(t.Exception, "Single-instance show failed"),
                                    TaskContinuationOptions.OnlyOnFaulted);
                                Serilog.Log.Warning("[LIFECYCLE] A show did not finish within {Ms} ms; the relaunch is not answered", ShowAckTimeoutMs);
                                continue;
                            }
                            // A failed show still gets an ack so a live primary is not treated as wedged.
                            try { await showing; } catch (Exception ex) { Serilog.Log.Warning(ex, "Single-instance show failed"); }
                            await AcknowledgeAsync(s, ct);
                        }
                        finally
                        {
                            // Not IsConnected: a client that hung up (a legacy one after the ack) leaves the pipe Broken on
                            // Windows, and without Disconnect the next WaitForConnection throws and the listener backs off 1 s.
                            if (connected) s.Disconnect();
                        }
                    }
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex)
                {
                    Serilog.Log.Warning(ex, "Single-instance listener");
                    try { await Task.Delay(1000, ct); } catch (OperationCanceledException) { return; }
                }
            }
        }

        /// <summary>Call on the thread that claimed: a mutex is released by its owning thread (WPF OnExit 6135).</summary>
        public void Dispose()
        {
            StepDown();
            _cts.Cancel();
            if (_owned) try { _mutex.ReleaseMutex(); } catch (ApplicationException) { }
            _mutex.Dispose();
            if (_profileMarker != null)
            {
                try { _profileMarker.ReleaseMutex(); } catch (ApplicationException) { }
                _profileMarker.Dispose();
            }
        }
    }
}
