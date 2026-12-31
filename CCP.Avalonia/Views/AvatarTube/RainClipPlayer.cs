// WPF RainClipPlayer.cs at 9654cbdc3:149-299, SKCodec clock, composition and stop.
using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Platform;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using ConditioningControlPanel.Avalonia.Helpers;
using SkiaSharp;
namespace ConditioningControlPanel.Avalonia.Views.AvatarTube;
    internal sealed class RainClipPlayer : IDisposable
    {
        private const int MinFrameMs = 20;
        private const int DefaultFrameMs = 100;   // a 0/10 ms GIF delay plays as browsers do
        private readonly Image _target;
        private readonly BeatLoop _timer;
        private int _generation, _index;
        private SKCodec? _codec;
        private SKData? _data;
        private SKBitmap? _strip;
        // The next frame is unpacked beside the window's own work: 3 to 4 ms a frame on the thread that also moves the
        // mouse made hovering stutter (2026-12-24). The canvas holds the newest unpacked frame; the picture on screen gets a copy.
        private SKBitmap? _canvas;
        private Task<bool>? _ahead;
        /// <summary>The frame being unpacked now (tests wait for it: a beat that comes too early is skipped).</summary>
        internal Task? Ahead => _ahead;
        private int _canvasFrame = -1;
        private SKImageInfo _info;
        private int[] _durations = Array.Empty<int>(), _required = Array.Empty<int>();
        private long _frameStartMs; private long? _pausedAtMs;
        private WriteableBitmap? _bitmap;
        // The baked glow and hit cells per frame index (AvatarGlowImage.cs): a looping clip bakes each frame once.
        private AvatarGlowCells?[] _glowCache = Array.Empty<AvatarGlowCells?>();
        private byte[]? _glowScratch;
        internal int GlowBakes { get; private set; }
        public RainClipPlayer(Image target) {
            _target = target ?? throw new ArgumentNullException(nameof(target));
            _timer = new BeatLoop(_target, _ => Tick(Now()), TimeSpan.FromMilliseconds(33));
        }
        public bool IsReady { get; private set; }
        public bool IsComplete { get; private set; }
        public bool Loop { get; set; }
        public int FrameCount => _durations.Length;
        public int FrameIndex => _index;
        public event Action<RainClipPlayer>? Completed;
        /// <summary>Playback speed: 1 plays as encoded, 0.5 at half speed (the 3D tube's loops under Motion Reduced and
        /// Gentle Visuals). Every frame's time is divided by it; anything not above zero reads as 1.</summary>
        public double Rate { get => _rate; set => _rate = value > 0 && double.IsFinite(value) ? value : 1; }
        private double _rate = 1;
        private long FrameMs(int i) => _rate == 1 ? _durations[i] : Math.Max(1, (long)Math.Round(_durations[i] / _rate));
        /// <summary>Loaded but kept off its Image until <see cref="Reveal"/>: the 3D tube loads two layers (or the next
        /// loop) ahead and puts them up in one dispatcher turn. Pause the player before loading it held.</summary>
        public bool Held { get; set; }
        /// <summary>Puts a held player's current frame up and lets it run.</summary>
        public void Reveal() { Held = false; Show(); Resume(); }
        public Func<long> Now { get; set; } = static () => Environment.TickCount64;
        internal bool ManualClock { get; set; } internal bool TimerRunning => _timer.IsRunning; internal TimeSpan TimerInterval => _timer.Interval; internal long FrameStarted => _frameStartMs; internal int Decodes { get; private set; }
        public async Task Load(Uri source) {
            int gen = ++_generation;
            IsReady = false; IsComplete = false; _timer.Stop(); ReleaseCodec(); ResetGlow();
            Decoded? d = null; string? error = null;
            try {
                if (source.Scheme == Avatar3dShipped.Scheme)
                    d = await Task.Run(() => Decode(ReadClip(source)));
                else {
                    var bytes = ReadClip(source);
                    d = await Task.Run(() => Decode(bytes));
                }
            }
            catch (Exception ex) { error = ex.Message; }
            if (gen != _generation) { d?.Dispose(); return; }
            if (d == null) { Serilog.Log.Warning("Rain clip {Source} failed: {Error}", source, error ?? "not decodable"); return; }
            Adopt(d);
        }
        private static byte[] ReadClip(Uri source) {
            using var stream = Avatar3dShipped.OpenMedia(source);
            if (stream is MemoryStream memory && memory.Position == 0) return memory.ToArray();
            using var bytes = new MemoryStream();
            stream.CopyTo(bytes);
            return bytes.ToArray();
        }
        public async Task LoadStrip(string path, int frames, int fps) {
            int gen = ++_generation; IsReady = false; IsComplete = false; _timer.Stop(); ReleaseCodec(); ResetGlow();
            SKBitmap? strip = null; string? error = null;
            try { strip = await Task.Run(() => DecodeStrip(path, frames, fps)); }
            catch (Exception ex) { error = ex.Message; }
            if (gen != _generation) { strip?.Dispose(); return; }
            if (strip == null) { Serilog.Log.Warning("Rain strip {Path} failed: {Error}", path, error ?? "not decodable"); return; }
            _strip = strip;
            _info = new SKImageInfo(strip.Width, strip.Height / frames, SKColorType.Bgra8888, SKAlphaType.Premul);
            _durations = new int[frames]; Array.Fill(_durations, Math.Max(MinFrameMs, (int)Math.Round(1000.0 / fps)));
            _index = 0; _frameStartMs = Now(); if (_pausedAtMs != null) _pausedAtMs = _frameStartMs; EnsureBitmap(); CopyStripFrame(0); Show();
            IsReady = true; IsComplete = false;
            if (!ManualClock && _pausedAtMs == null && (!Loop || _durations.Length > 1)) _timer.Start();
        }
        internal static SKBitmap? DecodeStrip(string path, int frames, int fps) {
            if (frames <= 0 || fps <= 0) return null;
            using var stream = File.OpenRead(path); using var codec = SKCodec.Create(stream);
            if (codec == null || codec.Info.Height % frames != 0) return null;
            var bitmap = new SKBitmap(new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
            if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) == SKCodecResult.Success) return bitmap;
            bitmap.Dispose(); return null;
        }
        internal sealed class Decoded : IDisposable {
            public SKCodec Codec = null!; public SKData Data = null!; public SKBitmap Canvas = null!;
            public int[] Durations = null!, Required = null!;
            public void Dispose() { Codec.Dispose(); Data.Dispose(); Canvas.Dispose(); }
        }
        internal static Decoded? Decode(byte[]? bytes) {
            if (bytes == null || bytes.Length == 0) return null;
            var data = SKData.CreateCopy(bytes); var codec = SKCodec.Create(data);
            if (codec == null) { data.Dispose(); return null; }
            var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul); var canvas = new SKBitmap(info);
            var frames = codec.FrameInfo; int count = Math.Max(1, codec.FrameCount);
            int[] durations = new int[count], required = new int[count];
            for (int i = 0; i < count; i++) {
                int ms = i < frames.Length ? frames[i].Duration : 0;
                durations[i] = ms <= 10 ? DefaultFrameMs : Math.Max(MinFrameMs, ms);
                required[i] = i < frames.Length ? frames[i].RequiredFrame : -1;
            }
            canvas.Erase(SKColors.Transparent);
            var r = codec.GetPixels(info, canvas.GetPixels(), new SKCodecOptions(0));
            if (r != SKCodecResult.Success && r != SKCodecResult.IncompleteInput) { canvas.Dispose(); codec.Dispose(); data.Dispose(); return null; }
            return new Decoded { Codec = codec, Data = data, Canvas = canvas, Durations = durations, Required = required };
        }
        private void Adopt(Decoded d) {
            _codec = d.Codec; _data = d.Data; _info = d.Canvas.Info; _durations = d.Durations; _required = d.Required;
            _index = 0; _frameStartMs = Now(); if (_pausedAtMs != null) _pausedAtMs = _frameStartMs;
            var bmp = EnsureBitmap();
            using (var fb = bmp.Lock())
            using (var pm = d.Canvas.PeekPixels())
                pm.ReadPixels(_info, fb.Address, fb.RowBytes);
            _canvas = d.Canvas; _canvasFrame = 0; Show();
            IsReady = true; IsComplete = false;
            if (!ManualClock && _pausedAtMs == null && (!Loop || _durations.Length > 1)) _timer.Start();
            UnpackNext();
        }
        public void Tick(long nowMs) {
            if (!IsReady || IsComplete || _pausedAtMs != null || (_codec == null && _strip == null)) return;
            if (_ahead is { IsCompleted: false }) return;   // a busy PC: she waits one beat, the mouse never does
            bool moved = false;
            if (Loop && _durations.Length > 1) { // skip whole cycles after a long gap (sleep): WPF shows the next frame, never replays missed ones
                long cycle = 0; for (int i = 0; i < _durations.Length; i++) cycle += FrameMs(i);
                long gap = nowMs - _frameStartMs; if (gap >= cycle) _frameStartMs += gap / cycle * cycle;
            }
            while (nowMs - _frameStartMs >= FrameMs(_index)) {
                if (_index >= _durations.Length - 1) {
                    if (!Loop) { Finish(moved); return; }
                    _frameStartMs += FrameMs(_index);
                    if (_durations.Length <= 1) return;
                    _index = 0;
                }
                else _frameStartMs += FrameMs(_index++);

                // A late beat can cross many frames. Drop an expired frame only when its successor
                // can be drawn from scratch. Keep GIF composition and the final non-looping frame.
                int next = _index + 1;
                if (next == _durations.Length && Loop) next = 0;
                if (next < _durations.Length && nowMs - _frameStartMs >= FrameMs(_index)
                    && (_strip != null || _required[next] < 0)) continue;
                if (!DecodeInto(_index)) { Finish(moved); return; }
                moved = true;
            }
            if (moved) { Show(); UnpackNext(); }
        }

        /// <summary>Starts on the coming frame, so that it is ready when its time comes.</summary>
        private void UnpackNext()
        {
            if (ManualClock || _codec is not { } codec || _canvas is not { } canvas || _ahead != null || IsComplete) return;
            int next = _index + 1;
            if (next >= _durations.Length) { if (!Loop) return; next = 0; }
            if (next == _index) return;
            var (info, required) = (_info, _required);
            _canvasFrame = next;
            _ahead = Task.Run(() => Unpack(codec, info, canvas, required, next));
        }

        /// <summary>Waits for a frame that is still being unpacked: the codec and the canvas have one user at a time.</summary>
        private bool Settle()
        {
            if (_ahead is not { } running) return true;
            // Forgotten only once it is done: a window message that arrives during the wait may stop this player.
            try { return running.GetAwaiter().GetResult(); }
            catch (Exception ex) { Serilog.Log.Debug("[RainClip] {E}", ex.Message); return false; }
            finally { if (ReferenceEquals(_ahead, running)) _ahead = null; }
        }

        private static bool Unpack(SKCodec codec, SKImageInfo info, SKBitmap canvas, int[] required, int frame, bool afresh = false)
        {
            int req = frame < required.Length ? required[frame] : -1;
            int prior = !afresh && req >= 0 && req == frame - 1 ? req : -1;
            if (req < 0) canvas.Erase(SKColors.Transparent);
            var result = codec.GetPixels(info, canvas.GetPixels(), canvas.RowBytes, new SKCodecOptions(frame, prior));
            return result == SKCodecResult.Success || result == SKCodecResult.IncompleteInput;
        }
        private void Finish(bool moved) {
            IsComplete = true; _timer.Stop();
            if (moved) Show(); Completed?.Invoke(this);
        }
        private bool DecodeInto(int frame) {
            Decodes++;
            if (_strip != null) return CopyStripFrame(frame);
            bool whole = Settle();
            if (_codec == null || _bitmap == null || _canvas == null) return false;
            if (!whole || _canvasFrame != frame)
            {
                _canvasFrame = -1;
                if (!Unpack(_codec, _info, _canvas, _required, frame, afresh: !whole)) return false;
                _canvasFrame = frame;
            }
            using var fb = _bitmap.Lock();
            using var pixels = _canvas.PeekPixels();
            return pixels.ReadPixels(_info, fb.Address, fb.RowBytes);
        }
        private bool CopyStripFrame(int frame) {
            if (_strip == null || _bitmap == null) return false;
            using var fb = _bitmap.Lock(); using var pixels = _strip.PeekPixels();
            return pixels.ReadPixels(_info, fb.Address, fb.RowBytes, 0, frame * _info.Height);
        }
        private WriteableBitmap EnsureBitmap() {
            if (_bitmap == null || _bitmap.PixelSize.Width != _info.Width || _bitmap.PixelSize.Height != _info.Height) { _bitmap?.Dispose();
                _bitmap = new WriteableBitmap(new PixelSize(_info.Width, _info.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul); }
            return _bitmap;
        }
        private void Show() { if (Held) return; if (_bitmap != null) _target.Source = _bitmap; ShowGlow(); _target.InvalidateVisual(); }

        private void ResetGlow()
        {
            _glowCache = Array.Empty<AvatarGlowCells?>();
            if (_target is AvatarGlowImage glow) glow.ResetGlow();
        }

        /// <summary>WPF's DropShadowEffect on the animated layers, baked for the frame now on show (AvatarGlowImage.cs).</summary>
        private void ShowGlow()
        {
            if (_target is not AvatarGlowImage glow || _bitmap == null || _durations.Length == 0) return;
            if (_glowCache.Length != _durations.Length) _glowCache = new AvatarGlowCells?[_durations.Length];
            int i = Math.Clamp(_index, 0, _durations.Length - 1);
            var cells = _glowCache[i];
            if (cells == null)
            {
                int w = _bitmap.PixelSize.Width, h = _bitmap.PixelSize.Height;
                using (var fb = _bitmap.Lock())
                {
                    int bytes = fb.RowBytes * h;
                    if (_glowScratch == null || _glowScratch.Length < bytes) _glowScratch = new byte[bytes];
                    System.Runtime.InteropServices.Marshal.Copy(fb.Address, _glowScratch, 0, bytes);
                    cells = AvatarGlow.Bake(_glowScratch.AsSpan(0, bytes), w, h, fb.RowBytes,
                        AvatarGlow.LayoutScale(glow, w, h), AvatarGlow.AnimatedBlurRadius, AvatarGlow.AnimatedOpacity);
                }
                _glowCache[i] = cells;
                GlowBakes++;
            }
            glow.ShowGlow(cells);
        }
        public void Pause() { if (_pausedAtMs != null) return; _pausedAtMs = Now(); _timer.Stop(); } public void Resume() { if (_pausedAtMs is not long paused) return; _frameStartMs += Now() - paused; _pausedAtMs = null; if (IsReady && !IsComplete && !ManualClock && (!Loop || _durations.Length > 1)) _timer.Start(); }
        public void Stop() {
            _generation++; _timer.Stop(); _pausedAtMs = null; IsReady = false; IsComplete = false; ReleaseCodec();
            if (_bitmap != null && ReferenceEquals(_target.Source, _bitmap)) { _target.Source = null; (_target as AvatarGlowImage)?.ReleaseGlow(); }
            _glowCache = Array.Empty<AvatarGlowCells?>(); _glowScratch = null;
            _bitmap?.Dispose(); _bitmap = null;
        }
        private void ReleaseCodec() {
            Settle(); _canvas?.Dispose(); _canvas = null; _canvasFrame = -1;
            _codec?.Dispose(); _codec = null; _data?.Dispose(); _data = null;
            _strip?.Dispose(); _strip = null;
            _durations = _required = Array.Empty<int>();
        }
        public void Dispose() => Stop();
    }
