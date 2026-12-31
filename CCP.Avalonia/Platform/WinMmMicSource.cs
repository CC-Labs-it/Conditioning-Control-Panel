using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using ConditioningControlPanel.Services.Speech;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform
{
    /// <summary>
    /// Windows microphone for the Core <see cref="SpeechEngine"/>, the twin of WPF SpeechService's NAudio
    /// <c>WaveInEvent</c> (ConditioningControlPanel/Services/Speech/SpeechService.cs:36-102: 16 kHz, 16-bit mono,
    /// 50 ms buffers, NAudio's 3 of them) over the same winmm waveIn API, with no package. Device list =
    /// "System default" then every waveIn device by its product name; the saved NAME wins over the saved
    /// index, else device 0 (WPF ResolveDeviceNumber, #441b, through Core's ResolveInputDevice). Audio only
    /// lives in memory. Taken from parity/trunk 1fe230a1d, resolve rule put back to WPF's.
    /// The shared SpeechEngine retains its high-pass/noise gate. The sherpa wake spotter is made beside
    /// this mic as beside the Linux one (PulseMicSource.Use creates a SherpaWakeSpotter for either).
    /// </summary>
    internal sealed class WinMmMicSource : IMicSource
    {
        private const int SampleRate = 16000;
        internal const int BufferBytes = SampleRate * 2 / 20;   // 50 ms of s16 mono = 1600 bytes
        internal const int BufferCount = 3;
        private const uint CallbackEvent = 0x00050000;
        private const uint WhdrDone = 0x00000001;

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        internal struct WaveFormatEx
        {
            public ushort wFormatTag, nChannels;
            public uint nSamplesPerSec, nAvgBytesPerSec;
            public ushort nBlockAlign, wBitsPerSample, cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct WaveHdr
        {
            public IntPtr lpData;
            public uint dwBufferLength, dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags, dwLoops;
            public IntPtr lpNext, reserved;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WaveInCaps
        {
            public ushort wMid, wPid;
            public uint vDriverVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname;
            public uint dwFormats;
            public ushort wChannels, wReserved1;
        }

        [DllImport("winmm.dll")] private static extern uint waveInGetNumDevs();
        [DllImport("winmm.dll", CharSet = CharSet.Unicode, EntryPoint = "waveInGetDevCapsW")]
        private static extern int waveInGetDevCaps(UIntPtr id, ref WaveInCaps caps, uint size);
        [DllImport("winmm.dll")] private static extern int waveInOpen(out IntPtr hwi, uint id, ref WaveFormatEx fmt, IntPtr callback, IntPtr instance, uint flags);
        [DllImport("winmm.dll")] private static extern int waveInPrepareHeader(IntPtr hwi, IntPtr hdr, uint size);
        [DllImport("winmm.dll")] private static extern int waveInUnprepareHeader(IntPtr hwi, IntPtr hdr, uint size);
        [DllImport("winmm.dll")] private static extern int waveInAddBuffer(IntPtr hwi, IntPtr hdr, uint size);
        [DllImport("winmm.dll")] private static extern int waveInStart(IntPtr hwi);
        [DllImport("winmm.dll")] private static extern int waveInReset(IntPtr hwi);
        [DllImport("winmm.dll")] private static extern int waveInClose(IntPtr hwi);

        private static readonly uint HdrSize = (uint)Marshal.SizeOf<WaveHdr>();

        /// <summary>waveIn devices the OS reports (0 = no microphone, or not Windows).</summary>
        internal static int DeviceCount
        {
            get
            {
                if (!OperatingSystem.IsWindows()) return 0;
                try { return StrictDeviceCount(); } catch { return 0; }
            }
        }

        /// <summary>The quest probe's count: a winmm failure throws instead of reading as no microphone.</summary>
        internal static int StrictDeviceCount() => (int)waveInGetNumDevs();

        private static string NameOf(int i)
        {
            try
            {
                var caps = new WaveInCaps();
                return waveInGetDevCaps((UIntPtr)(uint)i, ref caps, (uint)Marshal.SizeOf<WaveInCaps>()) == 0 ? caps.szPname ?? "" : "";
            }
            catch { return ""; }
        }

        public bool HasDevice => DeviceCount > 0;

        /// <summary>WPF SpeechService.EnumerateInputDevices: "System default" (-1), then each device.</summary>
        public IReadOnlyList<SpeechInputDevice> ListDevices()
        {
            var list = new List<SpeechInputDevice> { new(-1, "System default") };
            var n = DeviceCount;
            for (var i = 0; i < n; i++)
            {
                var name = NameOf(i);
                list.Add(new SpeechInputDevice(i, string.IsNullOrWhiteSpace(name) ? $"Device {i}" : name));
            }
            return list;
        }

        /// <summary>WPF ResolveDeviceNumber: saved name, then saved index, else device 0 ("WaveIn 0 == Windows default").</summary>
        internal static uint ResolveDevice(IReadOnlyList<SpeechInputDevice> devices, int savedIndex, string? savedName)
            => (uint)(SpeechEngine.ResolveInputDevice(devices, savedIndex, savedName)?.Index ?? 0);

        public IDisposable Start(Action<byte[], int> onPcm) => Open(onPcm, null);

        public IDisposable Start(Action<byte[], int> onPcm, Action onEnded) => Open(onPcm, onEnded);

        private Session Open(Action<byte[], int> onPcm, Action? onEnded)
        {
            var s = CoreSettings.Current;
            return new Session(ResolveDevice(ListDevices(), s.SpeechInputDeviceIndex, s.SpeechInputDeviceName), onPcm, onEnded: onEnded);
        }

        internal static WaveFormatEx CaptureFormat => new()
        {
            wFormatTag = 1, nChannels = 1, nSamplesPerSec = SampleRate, nAvgBytesPerSec = SampleRate * 2,
            nBlockAlign = 2, wBitsPerSample = 16, cbSize = 0,
        };

        // Same checked WinMM calls used by WPF's NAudio WaveInEvent (SpeechService.cs:85-106).
        internal class CaptureApi
        {
            public virtual ushort Channels(uint id)
            {
                var caps = new WaveInCaps();
                return waveInGetDevCaps((UIntPtr)id, ref caps, (uint)Marshal.SizeOf<WaveInCaps>()) == 0
                    && caps.wChannels is >= 1 and <= 32 ? caps.wChannels : (ushort)1;
            }

            public virtual int Open(out IntPtr h, uint id, ref WaveFormatEx fmt, AutoResetEvent ready) => waveInOpen(out h, id, ref fmt, ready.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, CallbackEvent);
            public virtual int Prepare(IntPtr h, IntPtr p) => waveInPrepareHeader(h, p, HdrSize);
            public virtual int Add(IntPtr h, IntPtr p) => waveInAddBuffer(h, p, HdrSize);
            public virtual int Unprepare(IntPtr h, IntPtr p) => waveInUnprepareHeader(h, p, HdrSize);
            public virtual int Start(IntPtr h) => waveInStart(h);
            public virtual int Reset(IntPtr h) => waveInReset(h);
            public virtual int Close(IntPtr h) => waveInClose(h);
        }

        internal sealed class Session : IDisposable
        {
            private readonly CaptureApi _api;
            private readonly int _channels;
            private readonly IntPtr _hwi;
            private readonly IntPtr[] _hdrs = new IntPtr[BufferCount];
            private readonly bool[] _prepared = new bool[BufferCount];
            private readonly AutoResetEvent _ready = new(false);
            private readonly Thread? _reader;
            private volatile bool _stopping, _disposeAsked;
            private int _released;
            private readonly Action? _onEnded;

            /// <summary>A live microphone fills a buffer every 50 ms, silence included. An unplugged one may never
            /// report an error, so this long without a buffer is the end. A Bluetooth headset takes its time to begin.</summary>
            internal static TimeSpan FirstBufferWait = TimeSpan.FromSeconds(12), NextBufferWait = TimeSpan.FromSeconds(5);
            internal bool IsStopping => _stopping;

            internal Session(uint device, Action<byte[], int> onPcm, CaptureApi? api = null, Action? onEnded = null)
            {
                _onEnded = onEnded;
                _api = api ?? new CaptureApi();
                var fmt = CaptureFormat;
                try
                {
                    // Some interfaces silently discard every input except the first when asked
                    // for mono. Read the advertised channels and mix them before speech processing.
                    fmt.nChannels = _api.Channels(device);
                    fmt.nBlockAlign = (ushort)(2 * fmt.nChannels);
                    fmt.nAvgBytesPerSec = (uint)(SampleRate * fmt.nBlockAlign);
                    int result = _api.Open(out _hwi, device, ref fmt, _ready);
                    if (result == 32 && _hwi == IntPtr.Zero && fmt.nChannels > 1) // WAVERR_BADFORMAT
                    {
                        fmt = CaptureFormat;
                        result = _api.Open(out _hwi, device, ref fmt, _ready);
                    }
                    Check(result, "open");
                    _channels = fmt.nChannels;
                    int bufferBytes = BufferBytes * _channels;
                    for (var i = 0; i < BufferCount; i++)
                    {
                        _hdrs[i] = Marshal.AllocHGlobal((int)HdrSize);
                        Marshal.StructureToPtr(default(WaveHdr), _hdrs[i], false);
                        var hdr = new WaveHdr { lpData = Marshal.AllocHGlobal(bufferBytes), dwBufferLength = (uint)bufferBytes };
                        Marshal.StructureToPtr(hdr, _hdrs[i], false);
                        Check(_api.Prepare(_hwi, _hdrs[i]), "prepare");
                        _prepared[i] = true;
                        Check(_api.Add(_hwi, _hdrs[i]), "add");
                    }
                    Check(_api.Start(_hwi), "start");
                    _reader = new Thread(() => Pump(onPcm)) { IsBackground = true, Name = "WinMmMic" };
                    _reader.Start();
                }
                catch { Release(); throw; }
            }

            private static void Check(int rc, string what)
            {
                if (rc != 0) throw new InvalidOperationException($"waveIn {what} failed ({rc})");
            }

            private void Pump(Action<byte[], int> onPcm)
            {
                try
                {
                    var quiet = System.Diagnostics.Stopwatch.StartNew();
                    var wait = FirstBufferWait;
                    while (!_stopping)
                    {
                        _ready.WaitOne(200);
                        foreach (var p in _hdrs)
                        {
                            if (_stopping) return;
                            var hdr = Marshal.PtrToStructure<WaveHdr>(p);
                            if ((hdr.dwFlags & WhdrDone) == 0) continue;
                            var n = (int)hdr.dwBytesRecorded;
                            if (n > 0)
                            {
                                var buf = new byte[n];
                                Marshal.Copy(hdr.lpData, buf, 0, n);
                                if (_channels > 1)
                                {
                                    var samples = MemoryMarshal.Cast<byte, short>(buf.AsSpan());
                                    int frames = samples.Length / _channels;
                                    for (int i = 0; i < frames; i++)
                                    {
                                        int total = 0;
                                        for (int c = 0; c < _channels; c++) total += samples[i * _channels + c];
                                        samples[i] = (short)(total / _channels);
                                    }
                                    n = frames * 2;
                                }
                                try { if (n > 0) onPcm(buf, n); }
                                catch (Exception ex) { Log.Debug(ex, "WinMmMicSource: consumer threw"); }
                            }
                            if (!_stopping) Check(_api.Add(_hwi, p), "requeue");
                            quiet.Restart();   // after the consumer: a slow one is not a silent microphone
                            wait = NextBufferWait;
                        }
                        if (_onEnded != null && !_stopping && quiet.Elapsed > wait) throw new TimeoutException("the microphone stopped delivering sound");
                    }
                }
                catch (Exception ex) { Log.Warning(ex, "WinMmMicSource: capture stopped"); }
                finally
                {
                    _stopping = true;
                    Release();
                    if (!_disposeAsked) { try { _onEnded?.Invoke(); } catch (Exception ex) { Log.Debug(ex, "WinMmMicSource: end callback threw"); } }
                }
            }

            public void Dispose()
            {
                _disposeAsked = true;
                _stopping = true;
                try { _ready.Set(); } catch (ObjectDisposedException) { }
                // The worker returns native buffers only after the active callback has finished.
                // A callback may itself dispose: its worker's finally then performs the cleanup.
                if (_reader != null && Thread.CurrentThread != _reader) _reader.Join();
            }

            private void Release()
            {
                if (Interlocked.Exchange(ref _released, 1) != 0) return;
                try { if (_hwi != IntPtr.Zero) _api.Reset(_hwi); } catch { }
                for (var i = 0; i < BufferCount; i++)
                {
                    var p = _hdrs[i];
                    if (p == IntPtr.Zero) continue;
                    var hdr = Marshal.PtrToStructure<WaveHdr>(p);
                    try { if (_prepared[i]) _api.Unprepare(_hwi, p); } catch { }
                    if (hdr.lpData != IntPtr.Zero) Marshal.FreeHGlobal(hdr.lpData);
                    Marshal.FreeHGlobal(p);
                }
                try { if (_hwi != IntPtr.Zero) _api.Close(_hwi); } catch { }
                _ready.Dispose();
            }
        }
    }
}
