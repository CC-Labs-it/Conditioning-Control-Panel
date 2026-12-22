using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using LibVLCSharp.Shared;

namespace ConditioningControlPanel.Avalonia.Platform
{
    /// <summary>
    /// LibVLC's decode target (vmem) copied into one <see cref="WriteableBitmap"/> - the frame copy
    /// WPF InlineLoopVideo does, and the only video path on this head (LibVLCSharp.Avalonia is
    /// Avalonia-11 only). The buffer is written by the decoder thread and copied on the UI thread;
    /// the lock guards its lifetime, not tearing. Any number of <c>Image</c>s may show
    /// <see cref="Bitmap"/>: one decoder feeds every screen.
    /// </summary>
    internal sealed class VlcFrameSink
    {
        private readonly object _lock = new();
        private readonly Func<Media?> _media;
        private readonly Action<WriteableBitmap> _bitmapChanged;
        private readonly Action _frame;
        private readonly int _decodeWidth;
        private IntPtr _buffer;
        private int _width, _height, _blitQueued, _frames, _dropped;
        private bool _freed, _detached;
        private readonly Action _blit;

        /// <param name="bitmapChanged">UI thread: a new bitmap (first frame or a size change) to show.</param>
        /// <param name="frame">UI thread: the bitmap holds a new frame (invalidate what shows it).</param>
        public VlcFrameSink(MediaPlayer player, Func<Media?> media, Action<WriteableBitmap> bitmapChanged, Action frame, int decodeWidth = 0)
        {
            _media = media;
            _bitmapChanged = bitmapChanged;
            _frame = frame;
            _decodeWidth = decodeWidth;
            _blit = Blit;   // cached: Display runs per decoded frame
            player.SetVideoFormatCallbacks(Format, (ref IntPtr _) => { });
            player.SetVideoCallbacks(LockPicture, null, Display);
        }

        public WriteableBitmap? Bitmap { get; private set; }
        public int FrameCount => Volatile.Read(ref _frames);
        /// <summary>Decoded, but the UI thread was still busy with the one before.</summary>
        internal int Dropped => Volatile.Read(ref _dropped);
        private readonly TaskCompletionSource _secondFrame = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>Completes when the second frame is shown (tests await it instead of polling).</summary>
        internal Task SecondFrame => _secondFrame.Task;
        internal event Action? FramePresented;
        public bool Freed { get { lock (_lock) return _buffer == IntPtr.Zero; } }

        private uint Format(ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height, ref uint pitches, ref uint lines)
        {
            // RV32 = B,G,R,X in memory: Bgra8888 with the alpha ignored (AlphaFormat.Opaque).
            Marshal.Copy(new[] { (byte)'R', (byte)'V', (byte)'3', (byte)'2' }, 0, chroma, 4);
            // VLC offers padded decoder dimensions (320x240 arrives as 320x258) and scales into
            // whatever we answer, so answer the track's display size to keep the aspect ratio.
            foreach (var t in _media()?.Tracks ?? Array.Empty<MediaTrack>())
            {
                if (t.TrackType != TrackType.Video || t.Data.Video.Width == 0 || t.Data.Video.Height == 0) continue;
                var v = t.Data.Video;
                width = v.SarNum > 0 && v.SarDen > 0 ? v.Width * v.SarNum / v.SarDen : v.Width;
                height = v.Height;
                break;
            }
            // WPF MainWindow.Assets.cs:921 requests 100 px thumbnails off-thread. Ask VLC's
            // scaler for that size before allocating/copying a frame; normal playback is unchanged.
            if (_decodeWidth > 0)
            {
                height = Math.Max(1, (uint)((ulong)height * (uint)_decodeWidth / Math.Max(1u, width)));
                width = (uint)_decodeWidth;
            }
            pitches = width * 4;
            lines = height;
            lock (_lock)
            {
                if (_freed) return 0;
                if (_buffer != IntPtr.Zero) Marshal.FreeHGlobal(_buffer);
                _buffer = Marshal.AllocHGlobal((int)(pitches * lines));
                _width = (int)width;
                _height = (int)height;
            }
            return 1;
        }

        private IntPtr LockPicture(IntPtr opaque, IntPtr planes)
        {
            lock (_lock) Marshal.WriteIntPtr(planes, _buffer);
            return IntPtr.Zero;
        }

        private void Display(IntPtr opaque, IntPtr picture)
        {
            // One pending blit at a time: a slow UI thread drops frames rather than queueing them.
            if (Interlocked.Exchange(ref _blitQueued, 1) == 0)
                Dispatcher.UIThread.Post(_blit, DispatcherPriority.Render);
            else Interlocked.Increment(ref _dropped);
        }

        private void Blit()
        {
            Volatile.Write(ref _blitQueued, 0);
            if (_detached) return;
            lock (_lock)
            {
                if (_buffer == IntPtr.Zero) return;
                if (Bitmap == null || Bitmap.PixelSize.Width != _width || Bitmap.PixelSize.Height != _height)
                {
                    Bitmap?.Dispose();
                    Bitmap = new WriteableBitmap(new PixelSize(_width, _height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
                    _bitmapChanged(Bitmap);
                }
                using var fb = Bitmap.Lock();
                var rowBytes = _width * 4;
                // One native-to-native copy per row (no managed staging row). Refs from raw
                // addresses so no unsafe context is needed.
                for (var y = 0; y < _height; y++)
                    Unsafe.CopyBlockUnaligned(ref At(fb.Address + y * fb.RowBytes), ref At(_buffer + y * rowBytes), (uint)rowBytes);
            }
            if (Interlocked.Increment(ref _frames) >= 2) _secondFrame.TrySetResult();
            _frame();
            FramePresented?.Invoke();
        }

        private static ref byte At(IntPtr p) => ref Unsafe.AddByteOffset(ref Unsafe.NullRef<byte>(), p);

        // UI thread: ignore queued and future blits while the decoder is stopping.
        public void Detach() => _detached = true;

        /// <summary>Free the buffer and bitmap. Call after <c>MediaPlayer.Stop</c>, which joins the
        /// decoder thread, so no callback touches the buffer afterwards.</summary>
        public void Free()
        {
            lock (_lock)
            {
                _freed = true;
                if (_buffer != IntPtr.Zero) Marshal.FreeHGlobal(_buffer);
                _buffer = IntPtr.Zero;
                // Under the lock: an exiting app frees off the stopped dispatcher, and Blit checks _buffer here.
                Bitmap?.Dispose();
                Bitmap = null;
            }
        }
    }
}
