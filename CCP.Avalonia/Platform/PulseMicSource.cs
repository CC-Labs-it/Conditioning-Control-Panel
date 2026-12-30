using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using ConditioningControlPanel.Services.Speech;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform
{
    /// <summary>
    /// Linux microphone for the Core <see cref="SpeechEngine"/>: a <c>parec</c> subprocess (PulseAudio
    /// or pipewire-pulse) writing 16 kHz mono s16le to stdout, read in 50 ms chunks; <c>pw-record</c>
    /// when parec is missing. Audio only ever lives in the pipe and in memory. If the app dies, the
    /// recorder takes SIGPIPE on its next write; Stop terminates it gracefully first.
    /// </summary>
    internal sealed class PulseMicSource : IMicSource
    {
        private const int SigTerm = 15;
        private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(5);

        private static readonly Regex CardSourcesRegex = new(@"\bsources:\s*[1-9]\d*\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex ProfileUnavailableRegex = new(@"\bavailable:\s*no\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex SourcesZeroRegex = new(@"\bsources:\s*0\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex PortUnavailableRegex = new(@"\bnot available\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex PortMicTypeRegex = new(@"\btype:\s*Mic\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        [DllImport("libc", SetLastError = true)]
        private static extern int kill(int pid, int signal);

        /// <summary>The seeded engine (null until <see cref="Seed"/> ran on Linux or Windows).</summary>
        internal static SpeechEngine? Speech { get; private set; }

        internal static IMicSource? Mic { get; private set; }
        internal static SherpaWakeSpotter? Wake { get; private set; }

        private readonly string? _sourceOverride;
        private readonly Func<string, string> _pactl;
        private readonly Func<bool> _pactlInstalled;
        private readonly Func<string, bool> _onPath;

        private readonly object _fallbackGate = new();
        private bool? _fallbackCached;
        private DateTime _fallbackCachedAt;
        private int _fallbackEpoch = -1;

        /// <param name="sourceOverride">Record from this Pulse source instead of the saved mic
        /// (the capture check points it at a null sink's monitor, never at a real microphone).</param>
        internal PulseMicSource(string? sourceOverride = null)
            : this(sourceOverride, LibVlcAudio.Pactl, () => LibVlcAudio.PactlInstalled, OnPath) { }

        internal PulseMicSource(
            string? sourceOverride,
            Func<string, string> pactl,
            Func<bool> pactlInstalled,
            Func<string, bool> onPath)
        {
            _sourceOverride = sourceOverride;
            _pactl = pactl;
            _pactlInstalled = pactlInstalled;
            _onPath = onPath;
        }

        /// <summary>Seed <see cref="CoreSpeech"/> from one engine, as WPF App.xaml.cs:519 does.</summary>
        internal static void Seed()
        {
            var mic = CreateMic(OperatingSystem.IsLinux(), OperatingSystem.IsWindows());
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
            CoreSpeech.InvalidateInputDeviceCacheProvider = mic is PulseMicSource ? InvalidateCache : null;
        }

        public bool HasDevice
        {
            get
            {
                if (_sourceOverride != null) return true;
                if (!_pactlInstalled()) return _onPath("pw-record") || _onPath("parec");
                if (ListDevicesCore(forceRefresh: false, out bool shortSourcesSucceeded).Count > 1) return true;
                return ProbeFallbackInputAvailable(shortSourcesSucceeded);
            }
        }

        // Reuse recent pactl output for a few seconds without holding CacheGate across the subprocess call.
        private static readonly object CacheGate = new();
        private static IReadOnlyList<SpeechInputDevice>? _cached;
        private static DateTime _cachedAt;
        private static int _cacheEpoch;

        /// <summary>Drop any cached device list and fallback probe so the next read queries the OS.</summary>
        internal static void InvalidateCache()
        {
            lock (CacheGate)
            {
                _cached = null;
                _cachedAt = default;
                Interlocked.Increment(ref _cacheEpoch);
            }
        }

        /// <summary>"System default" (-1), then every Pulse source that is not a sink monitor, by
        /// its source name. The picker saves index + name; <see cref="Start"/> matches by name first.</summary>
        public IReadOnlyList<SpeechInputDevice> ListDevices() => ListDevices(forceRefresh: false);

        internal IReadOnlyList<SpeechInputDevice> ListDevices(bool forceRefresh) =>
            ListDevicesCore(forceRefresh, out _);

        private IReadOnlyList<SpeechInputDevice> ListDevicesCore(bool forceRefresh, out bool succeeded)
        {
            if (forceRefresh)
            {
                InvalidateCache();
            }
            else
            {
                lock (CacheGate)
                {
                    if (_cached != null && DateTime.UtcNow - _cachedAt < CacheTtl)
                    {
                        succeeded = true;
                        return _cached;
                    }
                }
            }

            int epoch = Volatile.Read(ref _cacheEpoch);
            IReadOnlyList<SpeechInputDevice> result;
            try
            {
                result = ParseSources(_pactl("list short sources"));
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "PulseMicSource: pactl list short sources failed");
                succeeded = false;
                return Array.Empty<SpeechInputDevice>();
            }

            lock (CacheGate)
            {
                if (Volatile.Read(ref _cacheEpoch) == epoch)
                {
                    _cached = result;
                    _cachedAt = DateTime.UtcNow;
                }
                succeeded = true;
                return result;
            }
        }

        private bool ProbeFallbackInputAvailable(bool shortSourcesSucceeded)
        {
            var epoch = Volatile.Read(ref _cacheEpoch);
            lock (_fallbackGate)
            {
                if (_fallbackEpoch == epoch && _fallbackCached.HasValue
                    && DateTime.UtcNow - _fallbackCachedAt < CacheTtl)
                {
                    return _fallbackCached.Value;
                }
            }

            bool allProbesSucceeded = true;

            try
            {
                var def = (_pactl("get-default-source") ?? "").Trim();
                if (IsValidDefaultSourceName(def))
                {
                    CacheFallback(epoch, true);
                    return true;
                }
            }
            catch (Exception ex)
            {
                allProbesSucceeded = false;
                Log.Warning(ex, "PulseMicSource: pactl get-default-source failed");
            }

            try
            {
                var cards = _pactl("list cards") ?? "";
                if (HasCardInputCapability(cards))
                {
                    CacheFallback(epoch, true);
                    return true;
                }
            }
            catch (Exception ex)
            {
                allProbesSucceeded = false;
                Log.Warning(ex, "PulseMicSource: pactl list cards failed");
            }

            if (shortSourcesSucceeded && allProbesSucceeded)
                CacheFallback(epoch, false);
            return false;
        }

        private void CacheFallback(int epoch, bool value)
        {
            lock (_fallbackGate)
            {
                if (Volatile.Read(ref _cacheEpoch) != epoch) return;
                _fallbackEpoch = epoch;
                _fallbackCached = value;
                _fallbackCachedAt = DateTime.UtcNow;
            }
        }

        internal static bool IsValidDefaultSourceName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            var trimmed = name.Trim();
            if (trimmed.EndsWith(".monitor", StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(trimmed, "@DEFAULT_SOURCE@", StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(trimmed, "(null)", StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(trimmed, "null", StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        private enum CardSection { None, Profiles, Ports }

        internal static bool HasCardInputCapability(string pactlListCards)
        {
            if (string.IsNullOrWhiteSpace(pactlListCards)) return false;

            var section = CardSection.None;
            int sectionIndent = 0;
            bool inPortProperties = false;
            int portPropsIndent = 0;

            foreach (var rawLine in pactlListCards.Split('\n'))
            {
                var line = rawLine.TrimEnd('\r');
                var trimmed = line.Trim();
                if (trimmed.Length == 0) continue;

                int indent = 0;
                while (indent < line.Length && (line[indent] == ' ' || line[indent] == '\t')) indent++;

                if (trimmed.StartsWith("Card #", StringComparison.OrdinalIgnoreCase))
                {
                    section = CardSection.None;
                    inPortProperties = false;
                    continue;
                }

                if (trimmed.Equals("Profiles:", StringComparison.OrdinalIgnoreCase))
                {
                    section = CardSection.Profiles;
                    sectionIndent = indent;
                    inPortProperties = false;
                    continue;
                }

                if (trimmed.Equals("Ports:", StringComparison.OrdinalIgnoreCase))
                {
                    section = CardSection.Ports;
                    sectionIndent = indent;
                    inPortProperties = false;
                    continue;
                }

                if (trimmed.StartsWith("Active Profile:", StringComparison.OrdinalIgnoreCase))
                {
                    section = CardSection.None;
                    inPortProperties = false;
                    var active = trimmed["Active Profile:".Length..].Trim();
                    if ((active.StartsWith("input:", StringComparison.OrdinalIgnoreCase)
                            || active.Contains("+input:", StringComparison.OrdinalIgnoreCase))
                        && !string.Equals(active, "off", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                    continue;
                }

                if (trimmed.Equals("Properties:", StringComparison.OrdinalIgnoreCase))
                {
                    if (section == CardSection.Ports)
                    {
                        inPortProperties = true;
                        portPropsIndent = indent;
                    }
                    else
                    {
                        section = CardSection.None;
                    }
                    continue;
                }

                if (section == CardSection.Profiles)
                {
                    if (indent <= sectionIndent) { section = CardSection.None; continue; }
                    if (ProfileUnavailableRegex.IsMatch(trimmed)) continue;
                    if (CardSourcesRegex.IsMatch(trimmed)) return true;

                    int colon = trimmed.IndexOf(':');
                    if (colon > 0)
                    {
                        var profileKey = trimmed[..colon].Trim();
                        if ((profileKey.StartsWith("input:", StringComparison.OrdinalIgnoreCase)
                                || profileKey.Contains("+input:", StringComparison.OrdinalIgnoreCase))
                            && !SourcesZeroRegex.IsMatch(trimmed))
                        {
                            return true;
                        }
                    }
                }
                else if (section == CardSection.Ports)
                {
                    if (indent <= sectionIndent) { section = CardSection.None; inPortProperties = false; continue; }
                    if (inPortProperties)
                    {
                        if (indent > portPropsIndent) continue;
                        inPortProperties = false;
                    }
                    if (trimmed.StartsWith("Part of profile(s):", StringComparison.OrdinalIgnoreCase)
                        || trimmed.Contains('='))
                    {
                        continue;
                    }
                    if (PortUnavailableRegex.IsMatch(trimmed)) continue;

                    int colon = trimmed.IndexOf(':');
                    if (colon <= 0) continue;
                    var portName = trimmed[..colon].Trim();
                    bool isInputPort = PortMicTypeRegex.IsMatch(trimmed)
                        || (!portName.Contains("output", StringComparison.OrdinalIgnoreCase)
                            && (portName.Contains("input", StringComparison.OrdinalIgnoreCase)
                                || portName.Contains("mic", StringComparison.OrdinalIgnoreCase)));
                    if (isInputPort) return true;
                }
            }

            return false;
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
            if (string.IsNullOrWhiteSpace(pactlShortSources)) return list;
            foreach (var rawLine in pactlShortSources.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var line = rawLine.Trim();
                if (line.Length == 0) continue;
                var cols = line.Split('\t');
                if (cols.Length < 2) continue;
                var name = cols[1].Trim();
                if (name.Length == 0 || name.EndsWith(".monitor", StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(new SpeechInputDevice(list.Count - 1, name));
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

        public IDisposable Start(Action<byte[], int> onPcm)
        {
            var src = ResolveSource();
            var psi = _onPath("parec")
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
            var reader = new Thread(() =>
            {
                var stdout = p.StandardOutput.BaseStream;
                try
                {
                    while (true)
                    {
                        var buf = new byte[1600]; // 50 ms of 16 kHz s16 mono
                        int n = 0, r;
                        while (n < buf.Length && (r = stdout.Read(buf, n, buf.Length - n)) > 0) n += r;
                        if (n == 0) return;
                        onPcm(buf, n);
                        if (n < buf.Length) return;
                    }
                }
                catch (Exception ex) { Log.Debug("PulseMicSource: capture ended: {E}", ex.Message); }
                finally
                {
                    try { Log.Debug("PulseMicSource: {Tool} stream ended, exit code {Code}", psi.FileName, p.WaitForExit(2000) ? p.ExitCode : null); }
                    catch { /* Stop already disposed the process */ }
                }
            }) { IsBackground = true, Name = "mic-" + psi.FileName };
            reader.Start();
            Log.Information("PulseMicSource: {Tool} capturing from {Source}", psi.FileName, src ?? "default");
            return new Stop(p);
        }

        private static bool OnPath(string tool) =>
            (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':')
                .Any(d => d.Length > 0 && File.Exists(Path.Combine(d, tool)));

        internal sealed class Stop : IDisposable
        {
            private readonly Process _p;
            private readonly Func<int, int, int>? _signal;
            private readonly int _graceMs;
            private int _disposed;

            internal Stop(Process p, Func<int, int, int>? signal = null, int graceMs = 500)
            {
                _p = p;
                _signal = signal;
                _graceMs = graceMs;
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
                try
                {
                    if (!_p.HasExited)
                    {
                        bool signaled = false;
                        if (_signal != null)
                        {
                            try { signaled = _signal(_p.Id, SigTerm) == 0; } catch { }
                        }
                        else if (OperatingSystem.IsLinux())
                        {
                            try { signaled = kill(_p.Id, SigTerm) == 0; } catch { }
                        }

                        if ((!signaled || !_p.WaitForExit(_graceMs)) && !_p.HasExited)
                        {
                            try { _p.Kill(entireProcessTree: true); } catch { }
                            try { _p.WaitForExit(2000); } catch { }
                        }
                    }
                }
                catch { }
                finally
                {
                    try { _p.Dispose(); } catch { }
                }
            }
        }
    }
}
