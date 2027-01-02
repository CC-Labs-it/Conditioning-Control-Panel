using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using ConditioningControlPanel.Services.Speech;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform
{
    /// <summary>
    /// Linux microphone for the Core <see cref="SpeechEngine"/>: a <c>parec</c> subprocess (PulseAudio
    /// or pipewire-pulse) writing 16 kHz mono s16le to stdout, read in 50 ms chunks; <c>pw-record</c>
    /// when parec is missing. Audio only ever lives in the pipe and in memory. If the app dies, the
    /// recorder takes SIGPIPE on its next write; Stop kills it anyway.
    /// </summary>
    internal sealed class PulseMicSource : IMicSource
    {
        /// <summary>The seeded engine (null until <see cref="Seed"/> ran on Linux or Windows).</summary>
        internal static SpeechEngine? Speech { get; private set; }

        internal static IMicSource? Mic { get; private set; }
        internal static SherpaWakeSpotter? Wake { get; private set; }
        private readonly string? _sourceOverride;

        /// <param name="sourceOverride">Record from this Pulse source instead of the saved mic
        /// (the capture check points it at a null sink's monitor, never at a real microphone).</param>
        internal PulseMicSource(string? sourceOverride = null) => _sourceOverride = sourceOverride;

        /// <summary>Seed <see cref="CoreSpeech"/> from one engine, as WPF App.xaml.cs:519 does.</summary>
        internal static void Seed()
        {
            var mic = OperatingSystem.IsMacOS() ? new MacMicSource()
                : CreateMic(OperatingSystem.IsLinux(), OperatingSystem.IsWindows());
            if (mic == null) return;
            Use(new SpeechEngine(mic, SpeechEngine.DefaultModelRoots), mic);
        }

        internal static IMicSource? CreateMic(bool linux, bool windows) =>
            linux ? new PulseMicSource() : windows ? new WinMmMicSource() : null;

        /// <summary>Point <see cref="Speech"/> and <see cref="CoreSpeech"/> at one engine and mic
        /// (the lock-card tests hand in a WAV-fed pair, never a real microphone).</summary>
        internal static void Use(SpeechEngine engine, IMicSource mic)
        {
            Wake?.Dispose();
            Mic = mic;
            Wake = new SherpaWakeSpotter(SherpaWakeService.DefaultModelRoots);
            Speech = engine;
            CoreSpeech.IsAvailableProvider = () => engine.IsAvailable;
            CoreSpeech.HasCaptureDeviceProvider = () => mic.HasDevice;
            CoreSpeech.ModelStatusProvider = () => engine.ModelStatus switch
            {
                SpeechModelStatus.Ok => CoreSpeechModelStatus.Ok,
                SpeechModelStatus.NoModelFound => CoreSpeechModelStatus.NoModelFound,
                SpeechModelStatus.LoadFailed => CoreSpeechModelStatus.LoadFailed,
                _ => CoreSpeechModelStatus.NotProbed,
            };
            CoreSpeech.EnumerateInputDevicesProvider = mic.ListDevices;
        }

        public bool HasDevice
        {
            get
            {
                if (_sourceOverride != null || ListDevices().Count > 1) return true;
                // pactl gave no answer: that is not "no microphone". The recorder settles it when it starts.
                lock (CacheGate) if (!_unanswered) return false;
                return RecorderInstalled();
            }
        }

        // Test seams.
        internal static Func<string> ListShortSources = () => LibVlcAudio.Pactl("list short sources");
        internal static Func<bool> RecorderInstalled = () => OnPath("parec") || OnPath("pw-record");
        internal static void ForgetDevices() { lock (CacheGate) { _cached = null; _unanswered = false; } }

        // Reuse recent pactl output for a few seconds without holding CacheGate across the subprocess call.
        private static readonly object CacheGate = new();
        private static IReadOnlyList<SpeechInputDevice>? _cached;
        private static DateTime _cachedAt;
        private static bool _unanswered;   // the last pactl call failed or timed out

        /// <summary>"System default" (-1), then every Pulse source that is not a sink monitor, by
        /// its source name. The picker saves index + name; <see cref="Start"/> matches by name first.</summary>
        public IReadOnlyList<SpeechInputDevice> ListDevices()
        {
            lock (CacheGate)
            {
                if (_cached != null && DateTime.UtcNow - _cachedAt < TimeSpan.FromSeconds(5)) return _cached;
            }
            IReadOnlyList<SpeechInputDevice>? result = null;
            string? failure = null;
            try { result = ParseSources(ListShortSources()); }
            catch (Exception ex) { failure = ex.Message; }
            lock (CacheGate)
            {
                // ccp-bugs #2051: a slow or failed answer read as "no microphone", with nothing in the log.
                // The last list that did arrive stands; without one the system default is still offered.
                if (failure != null && !_unanswered) Log.Warning("PulseMicSource: could not list microphones: {Error}", failure);
                _unanswered = failure != null;
                _cached = result ?? _cached ?? ParseSources("");
                _cachedAt = DateTime.UtcNow;
                return _cached;
            }
        }

        /// <summary>The quest microphone probe: without pactl the answer is unknown, so it fails open
        /// (present) without spawning a process that cannot exist.</summary>
        internal static bool MicrophonePresent(bool pactlInstalled, Func<string> listShortSources) =>
            !pactlInstalled || ParseSources(listShortSources()).Count > 1;

        /// <summary>The quest probe for this OS. Windows counts waveIn devices (WPF App.xaml.cs:527); a throw
        /// still reaches the gate's CachedProbe and fails open there.</summary>
        internal static Func<bool> QuestMicrophoneProbe(bool windows, Func<int> waveInCount) => windows
            ? () => waveInCount() > 0
            : () => MicrophonePresent(LibVlcAudio.PactlInstalled, () => LibVlcAudio.Pactl("list short sources"));

        internal static IReadOnlyList<SpeechInputDevice> ParseSources(string pactlShortSources)
        {
            var list = new List<SpeechInputDevice> { new(-1, "System default") };
            foreach (var line in pactlShortSources.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var cols = line.Split('\t');
                if (cols.Length < 2 || cols[1].EndsWith(".monitor", StringComparison.Ordinal)) continue;
                list.Add(new SpeechInputDevice(list.Count - 1, cols[1]));
            }
            return list;
        }

        /// <summary>Core ResolveInputDevice (WPF ResolveDeviceNumber): saved name, then saved index, else the default (null).</summary>
        private string? ResolveSource()
        {
            if (!string.IsNullOrWhiteSpace(_sourceOverride)) return _sourceOverride;
            var s = CoreSettings.Current;
            return SpeechEngine.ResolveInputDevice(ListDevices(), s.SpeechInputDeviceIndex, s.SpeechInputDeviceName)?.Name;
        }

        public IDisposable Start(Action<byte[], int> onPcm) => Open(onPcm, null);

        public IDisposable Start(Action<byte[], int> onPcm, Action onEnded) => Open(onPcm, onEnded);

        private IDisposable Open(Action<byte[], int> onPcm, Action? onEnded)
        {
            var src = ResolveSource();
            var psi = OnPath("parec")
                ? new ProcessStartInfo("parec", new[] { "--raw", "--format=s16le", "--rate=16000", "--channels=1", "--latency-msec=50" })
                : new ProcessStartInfo("pw-record", new[] { "--raw", "--format=s16", "--rate=16000", "--channels=1" });
            if (src != null) psi.ArgumentList.Add(psi.FileName == "parec" ? $"--device={src}" : $"--target={src}");
            if (psi.FileName == "pw-record") psi.ArgumentList.Add("-"); // raw to stdout, checked on pipewire 1.6.9
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.UseShellExecute = false;
            var p = Process.Start(psi) ?? throw new InvalidOperationException($"{psi.FileName} did not start");
            p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) Log.Debug("PulseMicSource: {Tool}: {Line}", psi.FileName, e.Data); };
            p.BeginErrorReadLine();
            var stop = new Stop(p);
            var reader = new Thread(() =>
            {
                var stdout = p.StandardOutput.BaseStream;
                var heard = false;
                try
                {
                    while (true)
                    {
                        var buf = new byte[1600]; // 50 ms of 16 kHz s16 mono
                        int n = 0, r;
                        while (n < buf.Length && (r = stdout.Read(buf, n, buf.Length - n)) > 0) n += r;
                        if (n == 0)
                        {
                            if (!heard) Log.Warning("PulseMicSource: {Tool} ended without any sound from the microphone", psi.FileName);
                            return;
                        }
                        heard = true;
                        onPcm(buf, n);
                        if (n < buf.Length) return;
                    }
                }
                catch (Exception ex) { Log.Debug("PulseMicSource: capture ended: {E}", ex.Message); }
                finally
                {
                    try { Log.Debug("PulseMicSource: {Tool} stream ended, exit code {Code}", psi.FileName, p.WaitForExit(2000) ? p.ExitCode : null); }
                    catch { /* Stop already disposed the process */ }
                    // The recorder went away by itself (sound server restart, microphone gone): row B147.
                    if (!stop.Asked) { try { onEnded?.Invoke(); } catch (Exception ex) { Log.Debug("PulseMicSource: end callback: {E}", ex.Message); } }
                }
            }) { IsBackground = true, Name = "mic-" + psi.FileName };
            reader.Start();
            Log.Information("PulseMicSource: {Tool} capturing from {Source}", psi.FileName, src ?? "default");
            return stop;
        }

        private static bool OnPath(string tool) =>
            (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':')
                .Any(d => d.Length > 0 && File.Exists(Path.Combine(d, tool)));

        private sealed class Stop(Process p) : IDisposable
        {
            private volatile bool _asked;
            internal bool Asked => _asked;
            public void Dispose()
            {
                _asked = true;
                try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
                try { p.WaitForExit(2000); } catch { }
                p.Dispose();
            }
        }
    }
}
