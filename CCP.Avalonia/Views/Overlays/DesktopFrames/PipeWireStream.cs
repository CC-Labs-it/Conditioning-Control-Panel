using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace ConditioningControlPanel.Avalonia.Views.Overlays;

/// <summary>
/// One ScreenCast node read through libpipewire-0.3: shared-memory BGRx/RGBx frames (no dmabuf modifiers are offered,
/// so the compositor hands mappable memory), copied whole on the PipeWire thread into a back buffer, at most 30 a second.
/// The small frame is made from it on the pump's worker (<see cref="TakeSmall"/>), so the PipeWire thread only copies.
/// </summary>
internal sealed class PipeWireStream
{
    private const string Pw = "libpipewire-0.3.so.0";

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ParamChanged(IntPtr data, uint id, IntPtr pod);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Process(IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void StateChanged(IntPtr data, int old, int state, IntPtr error);

    [DllImport(Pw)] private static extern void pw_init(IntPtr argc, IntPtr argv);
    [DllImport(Pw)] private static extern IntPtr pw_thread_loop_new(string name, IntPtr props);
    [DllImport(Pw)] private static extern IntPtr pw_thread_loop_get_loop(IntPtr loop);
    [DllImport(Pw)] private static extern int pw_thread_loop_start(IntPtr loop);
    [DllImport(Pw)] private static extern void pw_thread_loop_stop(IntPtr loop);
    [DllImport(Pw)] private static extern void pw_thread_loop_destroy(IntPtr loop);
    [DllImport(Pw)] private static extern void pw_thread_loop_lock(IntPtr loop);
    [DllImport(Pw)] private static extern void pw_thread_loop_unlock(IntPtr loop);
    [DllImport(Pw)] private static extern IntPtr pw_context_new(IntPtr loop, IntPtr props, UIntPtr userData);
    [DllImport(Pw)] private static extern void pw_context_destroy(IntPtr context);
    [DllImport(Pw)] private static extern IntPtr pw_context_connect_fd(IntPtr context, int fd, IntPtr props, UIntPtr userData);
    [DllImport(Pw)] private static extern IntPtr pw_context_connect(IntPtr context, IntPtr props, UIntPtr userData);
    [DllImport(Pw)] private static extern int pw_core_disconnect(IntPtr core);
    [DllImport(Pw)] private static extern IntPtr pw_properties_new_string(string text);
    [DllImport(Pw)] private static extern IntPtr pw_stream_new(IntPtr core, string name, IntPtr props);
    [DllImport(Pw)] private static extern void pw_stream_add_listener(IntPtr stream, IntPtr hook, IntPtr events, IntPtr data);
    [DllImport(Pw)] private static extern int pw_stream_connect(IntPtr stream, int direction, uint target, int flags, IntPtr[] pods, uint count);
    [DllImport(Pw)] private static extern int pw_stream_update_params(IntPtr stream, IntPtr[] pods, uint count);
    [DllImport(Pw)] private static extern IntPtr pw_stream_dequeue_buffer(IntPtr stream);
    [DllImport(Pw)] private static extern int pw_stream_queue_buffer(IntPtr stream, IntPtr buffer);
    [DllImport(Pw)] private static extern int pw_stream_disconnect(IntPtr stream);
    [DllImport(Pw)] private static extern void pw_stream_destroy(IntPtr stream);

    private static int _initialised;

    /// <summary>True when libpipewire-0.3 loads here.</summary>
    internal static bool LibraryPresent()
    {
        if (!NativeLibrary.TryLoad(Pw, out var h)) return false;
        NativeLibrary.Free(h);
        return true;
    }

    // ---- one connection (the portal's fd) with one loop, holding every stream of the session ----

    internal sealed class Connection : IDisposable
    {
        internal readonly IntPtr Loop, Context, Core;
        private readonly List<PipeWireStream> _streams = new();

        /// <summary>The portal's remote (<paramref name="fd"/>), or with -1 the user's own PipeWire daemon (the tests'
        /// local video source).</summary>
        internal Connection(int fd)
        {
            if (Interlocked.Exchange(ref _initialised, 1) == 0) pw_init(IntPtr.Zero, IntPtr.Zero);
            Loop = pw_thread_loop_new("ccp-brain-drain", IntPtr.Zero);
            if (Loop == IntPtr.Zero) throw new InvalidOperationException("pw_thread_loop_new failed");
            Context = pw_context_new(pw_thread_loop_get_loop(Loop), IntPtr.Zero, UIntPtr.Zero);
            if (Context == IntPtr.Zero) { pw_thread_loop_destroy(Loop); throw new InvalidOperationException("pw_context_new failed"); }
            if (pw_thread_loop_start(Loop) < 0) { pw_context_destroy(Context); pw_thread_loop_destroy(Loop); throw new InvalidOperationException("pw_thread_loop_start failed"); }
            pw_thread_loop_lock(Loop);
            try { Core = fd >= 0 ? pw_context_connect_fd(Context, fd, IntPtr.Zero, UIntPtr.Zero) : pw_context_connect(Context, IntPtr.Zero, UIntPtr.Zero); }   // takes the fd
            finally { pw_thread_loop_unlock(Loop); }
            if (Core == IntPtr.Zero) { Dispose(); throw new InvalidOperationException("pw_context_connect_fd failed"); }
        }

        internal PipeWireStream Open(uint node)
        {
            var s = new PipeWireStream(this, node);
            lock (_streams) _streams.Add(s);
            return s;
        }

        public void Dispose()
        {
            PipeWireStream[] streams;
            lock (_streams) { streams = _streams.ToArray(); _streams.Clear(); }
            if (Loop != IntPtr.Zero) pw_thread_loop_lock(Loop);
            try
            {
                foreach (var s in streams) s.DestroyLocked();
                if (Core != IntPtr.Zero) pw_core_disconnect(Core);
            }
            finally { if (Loop != IntPtr.Zero) pw_thread_loop_unlock(Loop); }
            if (Loop != IntPtr.Zero) pw_thread_loop_stop(Loop);
            if (Context != IntPtr.Zero) pw_context_destroy(Context);
            if (Loop != IntPtr.Zero) pw_thread_loop_destroy(Loop);
            foreach (var s in streams) s.FreeNative();
        }
    }

    private IntPtr _stream, _hook, _events;
    private readonly List<IntPtr> _pods = new();
    // Kept alive for as long as PipeWire holds the function pointers.
    private readonly ParamChanged _onParam;
    private readonly Process _onProcess;
    private readonly StateChanged _onState;

    private readonly object _gate = new();
    private int _width, _height;
    private bool _rgb;
    private byte[] _front = Array.Empty<byte>(), _back = Array.Empty<byte>();
    private int _frontW, _frontH;
    private long _frontSeq;
    private long _lastCopy;
    private int _unmappedFrames;
    private bool _shmRetried;
    internal const int UnmappedFrameFailureThreshold = 3;
    internal volatile bool Failed;
    internal long Frames;
    internal bool FormatReady { get { lock (_gate) return _width > 0 && _height > 0; } }

    private PipeWireStream() { _onParam = OnParam; _onProcess = OnProcess; _onState = OnState; }
    internal static PipeWireStream CreateForTest() => new();
    internal void RecordFrameForTest() { _unmappedFrames = 0; Interlocked.Increment(ref Frames); }

    private PipeWireStream(Connection owner, uint node)
    {
        _onParam = OnParam; _onProcess = OnProcess; _onState = OnState;
        pw_thread_loop_lock(owner.Loop);
        try
        {
            _stream = pw_stream_new(owner.Core, "ccp-brain-drain",
                pw_properties_new_string("media.type=Video media.category=Capture media.role=Screen"));
            if (_stream == IntPtr.Zero) throw new InvalidOperationException("pw_stream_new failed");
            _hook = Marshal.AllocHGlobal(64);
            for (int i = 0; i < 64; i += 8) Marshal.WriteInt64(_hook, i, 0);
            // struct pw_stream_events (PW_VERSION_STREAM_EVENTS 2): version, destroy, state_changed, control_info,
            // io_changed, param_changed, add_buffer, remove_buffer, process, drained, command, trigger_done.
            _events = Marshal.AllocHGlobal(96);
            for (int i = 0; i < 96; i += 8) Marshal.WriteInt64(_events, i, 0);
            Marshal.WriteInt32(_events, 0, 2);
            Marshal.WriteIntPtr(_events, 16, Marshal.GetFunctionPointerForDelegate(_onState));
            Marshal.WriteIntPtr(_events, 40, Marshal.GetFunctionPointerForDelegate(_onParam));
            Marshal.WriteIntPtr(_events, 64, Marshal.GetFunctionPointerForDelegate(_onProcess));
            pw_stream_add_listener(_stream, _hook, _events, IntPtr.Zero);
            var format = Pin(SpaPods.EnumFormat());
            // PW_DIRECTION_INPUT, PW_STREAM_FLAG_AUTOCONNECT | PW_STREAM_FLAG_MAP_BUFFERS
            int r = pw_stream_connect(_stream, 0, node, (1 << 0) | (1 << 2), new[] { format }, 1);
            if (r < 0) throw new InvalidOperationException($"pw_stream_connect failed ({r})");
        }
        finally { pw_thread_loop_unlock(owner.Loop); }
    }

    private IntPtr Pin(byte[] pod)
    {
        var p = Marshal.AllocHGlobal(pod.Length);
        Marshal.Copy(pod, 0, p, pod.Length);
        _pods.Add(p);
        return p;
    }

    private void OnState(IntPtr data, int old, int state, IntPtr error)
    {
        if (state < 0) { Failed = true; Serilog.Log.Information("Desktop frames: the ScreenCast stream failed ({Why})", Marshal.PtrToStringUTF8(error) ?? "?"); }
    }

    private void RequestShmBuffers()
    {
        if (_stream != IntPtr.Zero) pw_stream_update_params(_stream, new[] { Pin(SpaPods.ShmBuffers()) }, 1);
    }

    internal void HandleFormatPod(byte[] bytes, Action? updateShm = null)
    {
        if (SpaPods.ReadVideoFormat(bytes) is { } f)
        {
            lock (_gate) { _width = f.Width; _height = f.Height; _rgb = f.Rgb; }
            (updateShm ?? RequestShmBuffers)();
            return;
        }
        // Fail fast only on a concrete negotiated format (e.g. 10-bit xRGB2101010), never empty renegotiation pods.
        if (SpaPods.ReadVideoFormatRaw(bytes, out _, out _, out _))
        {
            Failed = true;
            Serilog.Log.Information("Desktop frames: the ScreenCast stream negotiated an unsupported pixel format");
        }
    }

    internal void HandleUnmappedBuffer(Action? requestShm = null)
    {
        if (!_shmRetried)
        {
            _shmRetried = true;
            (requestShm ?? RequestShmBuffers)();
        }
        if (++_unmappedFrames >= UnmappedFrameFailureThreshold)
        {
            Failed = true;
            Serilog.Log.Information("Desktop frames: the ScreenCast stream produced unmapped buffers");
        }
    }

    private void OnParam(IntPtr data, uint id, IntPtr pod)
    {
        if (id != 4 /* SPA_PARAM_Format */ || pod == IntPtr.Zero) return;
        var size = Marshal.ReadInt32(pod, 0);
        if (size <= 0 || size > 65536) return;
        var bytes = new byte[8 + size];
        Marshal.Copy(pod, bytes, 0, bytes.Length);
        HandleFormatPod(bytes);
    }

    private void OnProcess(IntPtr data)
    {
        var buffer = pw_stream_dequeue_buffer(_stream);
        if (buffer == IntPtr.Zero) return;
        try
        {
            long now = Environment.TickCount64;
            if (now - _lastCopy < 30) return;
            // pw_buffer.buffer -> spa_buffer { n_metas, n_datas, metas, datas } -> spa_data[0]
            var spa = Marshal.ReadIntPtr(buffer, 0);
            if (spa == IntPtr.Zero || Marshal.ReadInt32(spa, 4) < 1) return;
            var d = Marshal.ReadIntPtr(spa, 16);
            var mem = Marshal.ReadIntPtr(d, 24);
            var chunk = Marshal.ReadIntPtr(d, 32);
            if (mem == IntPtr.Zero) { HandleUnmappedBuffer(); return; }
            if (chunk == IntPtr.Zero) return;
            _unmappedFrames = 0;
            int offset = Marshal.ReadInt32(chunk, 0), chunkSize = Marshal.ReadInt32(chunk, 4), stride = Marshal.ReadInt32(chunk, 8), flags = Marshal.ReadInt32(chunk, 12);
            int maxSize = Marshal.ReadInt32(d, 20);
            if ((flags & 1) != 0 || offset < 0 || chunkSize <= 0) return;  // SPA_CHUNK_FLAG_CORRUPTED or empty chunk
            int w, h; lock (_gate) { w = _width; h = _height; }
            if (w <= 0 || h <= 0) return;
            int row = w * 4;
            if (stride <= 0) stride = row;
            if (stride < row) return;
            long needed = (long)(h - 1) * stride + row;
            if (chunkSize < needed || (maxSize > 0 && (long)offset + needed > maxSize)) return;
            if (_back.Length != row * h) _back = new byte[row * h];
            var src = mem + offset;
            for (int y = 0; y < h; y++) Marshal.Copy(src + y * stride, _back, y * row, row);
            lock (_gate)
            {
                (_front, _back) = (_back, _front);
                (_frontW, _frontH) = (w, h);
                _frontSeq++;
            }
            _lastCopy = now;
            Interlocked.Increment(ref Frames);
        }
        finally { pw_stream_queue_buffer(_stream, buffer); }
    }

    /// <summary>The newest frame box-shrunk into <paramref name="dst"/> (BGRA, opaque); false before the first frame.</summary>
    internal bool TakeSmall(byte[] dst, int dstW, int dstH) => TakeSmall(dst, dstW, dstH, out _);

    /// <summary>The newest frame box-shrunk into <paramref name="dst"/> along with its monotonic frame sequence.</summary>
    internal bool TakeSmall(byte[] dst, int dstW, int dstH, out long frameSeq)
    {
        lock (_gate)
        {
            frameSeq = _frontSeq;
            if (_frontW <= 0 || _front.Length < _frontW * _frontH * 4) return false;
            DesktopFrameRules.Shrink(_front, _frontW, _frontH, _frontW * 4, _rgb, dst, dstW, dstH);
            return true;
        }
    }

    internal (int Width, int Height) Size { get { lock (_gate) return (_width, _height); } }

    private void DestroyLocked()
    {
        if (_stream == IntPtr.Zero) return;
        pw_stream_disconnect(_stream);
        pw_stream_destroy(_stream);
        _stream = IntPtr.Zero;
    }

    private void FreeNative()
    {
        if (_hook != IntPtr.Zero) { Marshal.FreeHGlobal(_hook); _hook = IntPtr.Zero; }
        if (_events != IntPtr.Zero) { Marshal.FreeHGlobal(_events); _events = IntPtr.Zero; }
        foreach (var p in _pods) Marshal.FreeHGlobal(p);
        _pods.Clear();
    }

}

/// <summary>The few SPA pods a raw video capture needs, built and read by hand (spa/pod/pod.h layout: a pod is a
/// 32-bit body size, a 32-bit type, the body, padded to 8 bytes).</summary>
internal static class SpaPods
{
    private const uint TypeId = 3, TypeInt = 4, TypeRectangle = 10, TypeFraction = 11, TypeObject = 15, TypeChoice = 19;
    private const uint ObjectFormat = 0x40003, ObjectParamBuffers = 0x40004, ParamEnumFormat = 3, ParamBuffers = 5;
    private const uint KeyMediaType = 1, KeyMediaSubtype = 2, KeyVideoFormat = 0x20001, KeyVideoSize = 0x20003, KeyVideoFramerate = 0x20004;
    private const uint KeyBuffersDataType = 6;
    internal const uint VideoRGBx = 7, VideoBGRx = 8, VideoRGBA = 11, VideoBGRA = 12;

    private static void U32(List<byte> b, uint v) => b.AddRange(BitConverter.GetBytes(v));
    private static void Pad(List<byte> b) { while (b.Count % 8 != 0) b.Add(0); }

    private static byte[] Pod(uint type, List<byte> body)
    {
        var b = new List<byte>(8 + body.Count + 8);
        U32(b, (uint)body.Count); U32(b, type);
        b.AddRange(body); Pad(b);
        return b.ToArray();
    }

    private static byte[] Id(uint v) { var body = new List<byte>(); U32(body, v); return Pod(TypeId, body); }

    private static byte[] Choice(uint choice, uint childType, uint childSize, params uint[] values)
    {
        var body = new List<byte>();
        U32(body, choice); U32(body, 0); U32(body, childSize); U32(body, childType);
        foreach (var v in values) U32(body, v);
        return Pod(TypeChoice, body);
    }

    private static byte[] Object(uint type, uint id, params (uint Key, byte[] Value)[] props)
    {
        var body = new List<byte>();
        U32(body, type); U32(body, id);
        foreach (var (key, value) in props) { U32(body, key); U32(body, 0); body.AddRange(value); }
        return Pod(TypeObject, body);
    }

    /// <summary>EnumFormat: raw video, BGRx/BGRA/RGBx/RGBA, any size up to 16384, up to 60 fps.</summary>
    internal static byte[] EnumFormat() => Object(ObjectFormat, ParamEnumFormat,
        (KeyMediaType, Id(2 /* video */)),
        (KeyMediaSubtype, Id(1 /* raw */)),
        (KeyVideoFormat, Choice(3 /* Enum */, TypeId, 4, VideoBGRx, VideoBGRx, VideoBGRA, VideoRGBx, VideoRGBA)),
        (KeyVideoSize, Choice(1 /* Range */, TypeRectangle, 8, 1920, 1080, 1, 1, 16384, 16384)),
        (KeyVideoFramerate, Choice(1 /* Range */, TypeFraction, 8, 30, 1, 0, 1, 60, 1)));

    /// <summary>Buffers: shared memory only (MemPtr | MemFd), so every frame maps.</summary>
    internal static byte[] ShmBuffers() => Object(ObjectParamBuffers, ParamBuffers,
        (KeyBuffersDataType, Choice(4 /* Flags */, TypeInt, 4, (1u << 1) | (1u << 2))));

    internal static bool ReadVideoFormatRaw(byte[] pod, out int width, out int height, out uint format)
    {
        width = 0; height = 0; format = 0;
        if (pod.Length < 16 || BitConverter.ToUInt32(pod, 4) != TypeObject) return false;
        int end = Math.Min(pod.Length, 8 + (int)BitConverter.ToUInt32(pod, 0));
        int p = 16;
        while (p + 16 <= end)
        {
            uint key = BitConverter.ToUInt32(pod, p);
            int size = (int)BitConverter.ToUInt32(pod, p + 8);
            if (size < 0) break;
            uint type = BitConverter.ToUInt32(pod, p + 12);
            int propEnd = Math.Min(end, p + 16 + size);
            int body = p + 16;
            // A fixed value, or the first (default) value of a choice.
            if (type == TypeChoice && body + 16 <= propEnd) { type = BitConverter.ToUInt32(pod, body + 12); body += 16; }
            if (key == KeyVideoFormat && type == TypeId && body + 4 <= propEnd) format = BitConverter.ToUInt32(pod, body);
            if (key == KeyVideoSize && type == TypeRectangle && body + 8 <= propEnd) { width = (int)BitConverter.ToUInt32(pod, body); height = (int)BitConverter.ToUInt32(pod, body + 4); }
            p += 16 + ((size + 7) & ~7);
        }
        return width > 0 && height > 0 && format != 0;
    }

    /// <summary>Size and channel order of a negotiated Format pod; null for anything this reader cannot copy.</summary>
    internal static (int Width, int Height, bool Rgb)? ReadVideoFormat(byte[] pod)
    {
        if (!ReadVideoFormatRaw(pod, out int w, out int h, out uint format)) return null;
        return format switch
        {
            VideoBGRx or VideoBGRA => (w, h, false),
            VideoRGBx or VideoRGBA => (w, h, true),
            _ => null,
        };
    }
}
