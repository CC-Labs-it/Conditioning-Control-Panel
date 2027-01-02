using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Speech;

namespace ConditioningControlPanel.Avalonia.Platform;

// The speech engine owns consent and the recognition lifecycle. Never open a device to
// enumerate it, request TCC permission implicitly, record to disk or launch a recorder.
internal sealed class MacMicSource : IMicSource
{
    internal const int BytesPerBuffer = 1600; // 50 ms, 16 kHz, signed mono 16-bit PCM
    internal const string Toolbox = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";
    public bool HasDevice => ListDevices().Count > 1;
    public IReadOnlyList<SpeechInputDevice> ListDevices() => MacAudioDevices.List(input: true);

    public IDisposable Start(Action<byte[], int> onPcm) => Open(onPcm, null);
    public IDisposable Start(Action<byte[], int> onPcm, Action onEnded) => Open(onPcm, onEnded);

    internal static bool CanOpen(bool sandbox, bool consent, int authorization) =>
        !sandbox && consent && authorization == 3;

    private IDisposable Open(Action<byte[], int> onPcm, Action? onEnded)
    {
        if (!OperatingSystem.IsMacOSVersionAtLeast(15) || SandboxNet.Active ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CCP_USERDATA_DIR")))
            throw new PlatformNotSupportedException();
        var s = CoreSettings.Current;
        if (!CanOpen(false, s.MicConsentGiven, MacAudioDevices.Authorization(camera: false)))
            throw new UnauthorizedAccessException();
        var device = SpeechEngine.ResolveInputDevice(ListDevices(), s.SpeechInputDeviceIndex, s.SpeechInputDeviceName);
        return new Capture(device?.Index ?? -1, onPcm, onEnded);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct StreamFormat
    {
        internal double Rate;
        internal uint Id, Flags, BytesPerPacket, FramesPerPacket, BytesPerFrame, Channels, Bits, Reserved;
    }
    internal static StreamFormat Pcm => new()
    {
        Rate = 16000, Id = 0x6c70636d, Flags = 12, BytesPerPacket = 2,
        FramesPerPacket = 1, BytesPerFrame = 2, Channels = 1, Bits = 16
    };

    // Only the first three members of AudioQueueBuffer are read.
    [StructLayout(LayoutKind.Sequential)]
    internal struct BufferHeader
    {
        internal uint Capacity;
        internal nint Data;
        internal uint Length;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Input(nint context, nint queue, nint buffer, nint time, uint count, nint descriptions);

    [DllImport(Toolbox)] private static extern int AudioQueueNewInput(ref StreamFormat format, Input callback,
        nint context, nint loop, nint mode, uint flags, out nint queue);
    [DllImport(Toolbox)] private static extern int AudioQueueAllocateBuffer(nint queue, uint capacity, out nint buffer);
    [DllImport(Toolbox)] private static extern int AudioQueueEnqueueBuffer(nint queue, nint buffer, uint count, nint descriptions);
    [DllImport(Toolbox)] private static extern int AudioQueueSetProperty(nint queue, uint key, ref nint value, uint size);
    [DllImport(Toolbox)] private static extern int AudioQueueStart(nint queue, nint startTime);
    [DllImport(Toolbox)] private static extern int AudioQueueStop(nint queue, byte immediately);
    [DllImport(Toolbox)] private static extern int AudioQueueDispose(nint queue, byte immediately);

    internal static int CopyFrame(BufferHeader header, byte[] target)
    {
        if (header.Data == 0 || header.Length > header.Capacity || header.Length > target.Length ||
            (header.Length & 1) != 0) throw new ArgumentException(nameof(header));
        if (header.Length > 0) Marshal.Copy(header.Data, target, 0, (int)header.Length);
        return (int)header.Length;
    }

    internal sealed class Frames : IDisposable
    {
        private readonly BlockingCollection<(byte[] Bytes, int Length)> _frames = new(8);
        private int _closed;
        internal bool Push(byte[] bytes, int length) =>
            Volatile.Read(ref _closed) == 0 && _frames.TryAdd((bytes, length));
        internal void End() => _frames.CompleteAdding();

        internal void Drain(Action<byte[], int> onPcm, int timeoutMs = 5000)
        {
            while (Volatile.Read(ref _closed) == 0 && _frames.TryTake(out var sample, timeoutMs))
            {
                if (Volatile.Read(ref _closed) != 0) return;
                onPcm(sample.Bytes, sample.Length);
            }
        }

        internal void Notify(Action? onEnded)
        {
            if (Interlocked.Exchange(ref _closed, 1) == 0) onEnded?.Invoke();
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref _closed, 1);
            End();
        }
    }

    private sealed class Capture : IDisposable
    {
        private readonly Frames _frames = new();
        private readonly Input _callback;
        private readonly Thread _worker;
        private nint _queue;

        internal Capture(int device, Action<byte[], int> onPcm, Action? onEnded)
        {
            _callback = Receive;
            _worker = new Thread(() =>
            {
                try { _frames.Drain(onPcm); }
                catch (Exception ex) { Serilog.Log.Debug("Mac microphone sink stopped ({Type})", ex.GetType().Name); }
                finally
                {
                    Release();
                    try { _frames.Notify(onEnded); }
                    catch (Exception ex) { Serilog.Log.Debug("Mac microphone end callback ({Type})", ex.GetType().Name); }
                }
            }) { Name = "Mac microphone PCM", IsBackground = true };
            try
            {
                var format = Pcm;
                Check(AudioQueueNewInput(ref format, _callback, 0, 0, 0, 0, out _queue));
                if (device >= 0)
                {
                    nint uid = MacAudioDevices.CopyUid(device);
                    if (uid == 0) throw new InvalidOperationException();
                    try { Check(AudioQueueSetProperty(_queue, 0x61716364, ref uid, (uint)IntPtr.Size)); } // aqcd
                    finally { MacAudioDevices.CFRelease(uid); }
                }
                for (int i = 0; i < 3; i++)
                {
                    Check(AudioQueueAllocateBuffer(_queue, BytesPerBuffer, out var buffer));
                    Check(AudioQueueEnqueueBuffer(_queue, buffer, 0, 0));
                }
                Check(AudioQueueStart(_queue, 0));
                _worker.Start();
            }
            catch
            {
                _frames.Dispose();
                Release();
                throw;
            }
        }

        private static void Check(int status)
        {
            if (status != 0) throw new InvalidOperationException($"AudioQueue OSStatus {status}");
        }

        private void Receive(nint context, nint queue, nint buffer, nint time, uint packets, nint descriptions)
        {
            try
            {
                var data = new byte[BytesPerBuffer];
                int size = CopyFrame(Marshal.PtrToStructure<BufferHeader>(buffer), data);
                if (size != 0 && !_frames.Push(data, size)) { _frames.End(); return; }
                if (AudioQueueEnqueueBuffer(queue, buffer, 0, 0) != 0) _frames.End();
            }
            catch { _frames.End(); }
        }

        private void Release()
        {
            nint queue = Interlocked.Exchange(ref _queue, 0);
            if (queue == 0) return;
            AudioQueueStop(queue, 1);
            AudioQueueDispose(queue, 1);
            GC.KeepAlive(_callback);
        }

        public void Dispose()
        {
            _frames.Dispose();
            if (Thread.CurrentThread != _worker) _worker.Join(1500);
        }
    }
}
