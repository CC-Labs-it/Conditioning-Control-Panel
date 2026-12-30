using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Flash;
using ConditioningControlPanel.Services.Safety;
using LibVLCSharp.Shared;

namespace ConditioningControlPanel.Avalonia.Platform;

// WPF Services/Media/FlashClipPlayer.cs:14-193. The lease is returned immediately;
// native Stop is kept off the UI thread and bounded separately from live players.
internal sealed class FlashClipPlayer : IDisposable
{
    internal const int MaxPlayers = 8, MaxSharedPlayers = 5, MaxTearingDown = 8, MaxLoggedFailures = 64;
    internal static readonly ClipSlotBudget Budget = new(MaxPlayers, MaxSharedPlayers);
    private static int _tearingDown;
    private static readonly SemaphoreSlim TeardownSlots = new(MaxTearingDown);
    private static readonly ConcurrentDictionary<string, byte> WarnedFailures = new(StringComparer.Ordinal);
    private static int _warnedFailureCount;
    private static long _startFailures;
    internal static int TearingDown => Volatile.Read(ref _tearingDown);
    internal static long StartFailures => Interlocked.Read(ref _startFailures);
    internal static int TrackedFailureCount => WarnedFailures.Count;
    internal static bool CanStartFlash => TearingDown < MaxTearingDown && Budget.CanAcquireFor(true);
    internal static readonly Func<string, int, double, Action<Bitmap>, IDisposable> DefaultCreate =
        (path, width, speed, show) => new NativePlayer(
            LibVlcAudio.Shared ?? throw new InvalidOperationException("LibVLC unavailable"), path, width, speed, show);
    internal static Func<string, int, double, Action<Bitmap>, IDisposable> Create = DefaultCreate;
    internal static Action<Action> PostSinkFree = static action => Dispatcher.UIThread.Post(action);

    private readonly ClipSlotBudget.Lease _lease;
    private IDisposable? _native;
    private int _disposed;
    internal bool IsDisposed => Volatile.Read(ref _disposed) != 0;
    internal bool Evictable { get => _lease.Evictable; set => _lease.Evictable = value; }

    private FlashClipPlayer(ClipSlotBudget.Lease lease) => _lease = lease;

    // WPF FlashClipPlayer.cs:19-22,53-78: non-flash clips share MaxSharedPlayers; flashes may use the rest.
    internal static FlashClipPlayer? TryStart(string? path, int width, double speed, Action<Bitmap> show, Action evicted, out bool atCap, bool flash = false)
    {
        atCap = false;
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        if (TearingDown >= MaxTearingDown) { atCap = true; return null; }
        // A retired shared LibVLC rebuilds asynchronously; retry on a later beat instead of giving up permanently.
        if (ReferenceEquals(Create, DefaultCreate) && LibVlcAudio.IsRebuildPending)
        {
            _ = LibVlcAudio.Shared;
            atCap = true;
            return null;
        }
        FlashClipPlayer? result = null;
        var lease = Budget.TryAcquire(() => { try { evicted(); } finally { result?.Dispose(); } }, out _, reserved: flash);
        if (lease == null) { atCap = true; return null; }
        result = new FlashClipPlayer(lease);
        try
        {
            var native = ReferenceEquals(Create, DefaultCreate)
                ? new NativePlayer(
                    LibVlcAudio.Shared ?? throw new InvalidOperationException("LibVLC unavailable"),
                    path, width, speed,
                    frame => { if (!result.IsDisposed) show(frame); },
                    onStartFailed: ex => OnStartupFailed(result, path, ex))
                : Create(path, width, speed, frame => { if (!result.IsDisposed) show(frame); });
            Volatile.Write(ref result._native, native);
            if (result.IsDisposed)
            {
                var stray = Interlocked.Exchange(ref result._native, null);
                if (stray != null) ScheduleTeardown(stray);
            }
            return result;
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref result._disposed, 1);
            lease.Dispose();
            RecordStartFailure(path, ex);
            return null;
        }
    }

    private static void RecordStartFailure(string path, Exception ex)
    {
        Interlocked.Increment(ref _startFailures);
        try
        {
            var target = CornerGifPlanner.LogWhere(path);
            var errorType = ex.GetType().Name;
            var error = ex.Message;
            var key = $"{errorType}|{error}|{target}";
            if (ShouldWarn(key))
                Serilog.Log.Warning(ex, "FlashClipPlayer: failed to start clip ({Target}): {ErrorType}: {Error}", target, errorType, error);
            else
                Serilog.Log.Debug("FlashClipPlayer: failed to start clip ({Target}): {ErrorType}: {Error}", target, errorType, error);
        }
        catch
        {
            // Logging must never turn a failed clip start into an unhandled exception.
        }
    }

    private static bool ShouldWarn(string key)
    {
        if (WarnedFailures.ContainsKey(key)) return false;
        if (Volatile.Read(ref _warnedFailureCount) >= MaxLoggedFailures) return false;
        if (!WarnedFailures.TryAdd(key, 0)) return false;
        if (Interlocked.Increment(ref _warnedFailureCount) <= MaxLoggedFailures) return true;
        if (WarnedFailures.TryRemove(key, out _)) Interlocked.Decrement(ref _warnedFailureCount);
        return false;
    }

    internal static void ResetStartFailuresForTests()
    {
        WarnedFailures.Clear();
        Volatile.Write(ref _warnedFailureCount, 0);
        Interlocked.Exchange(ref _startFailures, 0);
    }

    private static void OnStartupFailed(FlashClipPlayer player, string path, Exception ex)
    {
        RecordStartFailure(path, ex);
        player.Dispose();
    }

    private static void ScheduleTeardown(IDisposable? native)
    {
        Interlocked.Increment(ref _tearingDown);
        _ = Task.Run(async () =>
        {
            await TeardownSlots.WaitAsync();
            try { native?.Dispose(); }
            catch (Exception ex) { Serilog.Log.Debug(ex, "Flash clip teardown failed"); }
            finally { TeardownSlots.Release(); Interlocked.Decrement(ref _tearingDown); }
        });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _lease.Dispose();
        var native = Interlocked.Exchange(ref _native, null);
        ScheduleTeardown(native);
    }

    private static void FreeSinkSafe(VlcFrameSink? sink)
    {
        if (sink == null) return;
        if (sink.FrameCount == 0 || CrashLog.DispatcherShutdownStarted())
            sink.Free();
        else
            PostSinkFree(sink.Free);
    }

    internal sealed class NativePlayer : IDisposable
    {
        internal static Action<int, CancellationToken>? StartupCheckpointForTests;

        private readonly CancellationTokenSource _startCts = new();
        private readonly Task _startup;
        private int _disposed;
        private MediaPlayer? _player;
        private Media? _media;
        private VlcFrameSink? _sink;

        internal NativePlayer(LibVLC vlc, string path, int width, double speed, Action<Bitmap> show,
            Action<Exception>? onStartFailed = null)
        {
            _ = CrashLog.DispatcherShutdownStarted();
            var rate = (float)Math.Clamp(speed * GentleVisuals.Speed, .25, 4);
            var clampedWidth = Math.Clamp(width, 2, 480);
            _startup = Task.Run(() => RunStart(vlc, path, clampedWidth, rate, show, onStartFailed));
        }

        private void RunStart(LibVLC vlc, string path, int width, float rate, Action<Bitmap> show,
            Action<Exception>? onStartFailed)
        {
            MediaPlayer? player = null;
            Media? media = null;
            VlcFrameSink? sink = null;
            bool playing = false;
            Exception? failure = null;
            try
            {
                var ct = _startCts.Token;
                StartupCheckpointForTests?.Invoke(0, ct);
                if (ct.IsCancellationRequested) return;

                player = new MediaPlayer(vlc) { EnableHardwareDecoding = false };
                if (ct.IsCancellationRequested) return;

                var ownedMedia = media = new Media(vlc, path, FromType.FromPath);
                media.AddOption(ConditioningControlPanel.Services.LibVlcSilence.NoAudioOption);
                media.AddOption(":input-repeat=65535");
                VlcFrameSink? ownedSink = null;
                ownedSink = sink = new VlcFrameSink(player, () => ownedMedia, show,
                    () => { if (ownedSink?.Bitmap is { } frame) show(frame); }, width);

                StartupCheckpointForTests?.Invoke(1, ct);
                if (ct.IsCancellationRequested) return;

                if (!player.Play(media)) throw new InvalidOperationException("Clip playback refused");
                playing = true;

                StartupCheckpointForTests?.Invoke(2, ct);
                if (ct.IsCancellationRequested) return;

                player.SetRate(rate);

                _player = player;
                _media = media;
                _sink = sink;
                player = null;
                media = null;
                sink = null;
            }
            catch (OperationCanceledException) when (_startCts.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                if (player != null || media != null || sink != null)
                {
                    try
                    {
                        sink?.Detach();
                        if (playing) player?.Stop();
                        player?.Dispose();
                        media?.Dispose();
                        FreeSinkSafe(sink);
                    }
                    catch (Exception ex)
                    {
                        Serilog.Log.Debug(ex, "Flash clip startup cleanup failed");
                    }
                }
            }

            if (failure != null && Volatile.Read(ref _disposed) == 0 && !_startCts.IsCancellationRequested)
                onStartFailed?.Invoke(failure);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _startCts.Cancel();
            try { _startup.GetAwaiter().GetResult(); }
            catch (Exception ex) { Serilog.Log.Debug(ex, "Flash clip startup task failed during dispose"); }
            finally
            {
                try
                {
                    if (_player != null)
                    {
                        // Detach UI blits before stopping, and keep the buffer alive if Stop fails.
                        _sink?.Detach();
                        _player.Stop();
                        _player.Dispose();
                        _media?.Dispose();
                        FreeSinkSafe(_sink);
                        _player = null;
                        _media = null;
                        _sink = null;
                    }
                }
                finally
                {
                    _startCts.Dispose();
                }
            }
        }
    }
}
