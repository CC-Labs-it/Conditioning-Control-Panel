using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

// WPF VideoService.cs:7514-7750: rung 1 stops players, rung 2 retires the engine, rung 3 releases the windows.
internal sealed class VideoWedgeWatchdog : IDisposable
{
    private readonly DispatcherTimer _heartbeat;
    private readonly Timer _poll;
    private readonly object _gate = new();
    private readonly Dictionary<IntPtr, OverlayBackend> _handles = new();
    private readonly Action<IntPtr, OverlayBackend> _hide;
    private readonly Func<bool>? _cleaning;
    private readonly Action<VideoWedgeLadder.WedgeAction>? _rescue;
    private long _lastBeat = Stopwatch.GetTimestamp();
    private int _stallSeen, _rung, _live, _disposed;

    /// <param name="cleaning">Teardown owns the players: escape hatch only (WPF _isCleaningUp).</param>
    /// <param name="rescue">Runs rungs 1 and 2 on the poll thread; null leaves only the escape hatch.</param>
    internal VideoWedgeWatchdog(Action<IntPtr, OverlayBackend>? hide = null, Func<bool>? cleaning = null,
        Action<VideoWedgeLadder.WedgeAction>? rescue = null)
    {
        _hide = hide ?? Hide;
        _cleaning = cleaning;
        _rescue = rescue;
        _heartbeat = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _heartbeat.Tick += (_, _) => Interlocked.Exchange(ref _lastBeat, Stopwatch.GetTimestamp());
        _heartbeat.Start();
        _poll = new Timer(_ => Poll(), null, 1000, 1000);
    }

    internal bool StallSeen => Volatile.Read(ref _stallSeen) != 0;
    internal bool Live => Volatile.Read(ref _live) != 0;

    /// <summary>WPF VideoService.cs:3542-3550: windows are up, so the destructive rungs unlock and the
    /// pre-roll stall no longer counts.</summary>
    internal void ArmPlayback()
    {
        Interlocked.Exchange(ref _lastBeat, Stopwatch.GetTimestamp());
        Volatile.Write(ref _stallSeen, 0);
        Volatile.Write(ref _rung, 0);
        Volatile.Write(ref _live, 1);
    }
    internal void Add(IntPtr handle, OverlayBackend backend)
    {
        if (handle == IntPtr.Zero || backend == OverlayBackend.None) return;
        lock (_gate) _handles[handle] = backend;
    }
    internal void Remove(IntPtr handle) { lock (_gate) _handles.Remove(handle); }

    private void Poll()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        var ms = (long)Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastBeat)).TotalMilliseconds;
        if (ms < VideoWedgeLadder.StallMs) return;
        Volatile.Write(ref _stallSeen, 1);
        var done = Volatile.Read(ref _rung);
        var rescueAllowed = _rescue != null && Live && _cleaning?.Invoke() != true;
        var action = VideoWedgeLadder.NextRung(ms, done, rescueAllowed, retireRung: true);
        if (action == VideoWedgeLadder.WedgeAction.None) return;
        // Timer callbacks overlap while rung 1 waits: each rung runs once.
        var next = action == VideoWedgeLadder.WedgeAction.StopPlayers ? 1 : action == VideoWedgeLadder.WedgeAction.RetireInstance ? 2 : 3;
        if (Interlocked.CompareExchange(ref _rung, next, done) != done) return;
        if (next < 3)
        {
            try { _rescue!(action); }
            catch (Exception ex) { Log.Debug(ex, "Video wedge rescue failed"); }
            return;
        }
        KeyValuePair<IntPtr, OverlayBackend>[] handles;
        lock (_gate) { handles = new KeyValuePair<IntPtr, OverlayBackend>[_handles.Count]; ((ICollection<KeyValuePair<IntPtr, OverlayBackend>>)_handles).CopyTo(handles, 0); }
        ReleaseHandles(handles);
    }

    // One blocked native call must not prevent the other windows from being released.
    internal void ReleaseHandles(KeyValuePair<IntPtr, OverlayBackend>[] handles)
    {
        foreach (var (handle, backend) in handles)
            _ = Task.Run(() =>
            {
                if (Volatile.Read(ref _disposed) != 0) return;
                try { _hide(handle, backend); }
                catch (Exception ex) { Log.Debug(ex, "Video wedge window release failed"); }
            });
    }

    private static void Hide(IntPtr handle, OverlayBackend backend)
    {
        if (backend == OverlayBackend.Win32) Win32Overlay.ReleaseWedgedWindow(handle);
        else if (backend == OverlayBackend.X11) X11Overlay.ReleaseWedgedWindow(handle);
    }

    public void Dispose()
    {
        Volatile.Write(ref _disposed, 1);
        _poll.Dispose();
        _heartbeat.Stop();
    }
}
