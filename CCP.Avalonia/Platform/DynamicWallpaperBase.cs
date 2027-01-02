using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Safety;
using ConditioningControlPanel.Services.WallpaperEngine;
using Serilog;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// PORTED from WPF <c>Services/Video/DynamicWallpaperService.cs</c> (7.4.5): Studio > Wallpaper > Dynamic, the same
/// collage as Static but up to 19 of its gif / webp tiles MOVE, live, one collage per monitor at that monitor's own
/// pixel size, rotating together. This is the platform-free half (lifecycle, build hand-over, rotation, restarts, the
/// render tick's timing and cross-fade); <see cref="WindowsDynamicWallpaper"/> draws it behind the desktop icons with
/// DirectComposition exactly as WPF does, <see cref="X11DynamicWallpaper"/> in a desktop-type window on Linux.
///
/// House rules kept from WPF: Start and Stop never wait (panic runs through Stop on the UI thread); Gentle Visuals slows
/// the gifs and lengthens the cross-fade; nothing is drawn while a window covers the monitor, and the gifs hold still on
/// battery; frames live under one budget (<see cref="DynamicFrameBudget"/>); a lost device, a desktop restart or a
/// display change rebuilds it, and a device lost three times in ten minutes hands over to Static for the run.
/// It never writes a wallpaper, so nothing needs restoring after a crash.
/// </summary>
internal abstract class DynamicWallpaperBase<TFrame> : IDynamicWallpaper where TFrame : class, IDisposable
{
    protected const int RenderTickMs = 16;
    private const int CrossfadeMs = 900;                 // new collage over the old; Gentle only lengthens it
    private const int MinRotateSeconds = 30;             // a build decodes every frame: never back to back
    private const int MaxRestarts = 3;                   // lost device in a row before Static takes over
    private static readonly TimeSpan RestartDelay = TimeSpan.FromSeconds(4);

    protected readonly WallpaperHost Host;
    private readonly DynamicCollageBuilder<TFrame> _builder;

    // ---- run state (UI thread) ----
    private volatile bool _active;
    private Thread? _thread;
    private Task? _stopTask;
    protected readonly ManualResetEventSlim GpuReady = new(false);
    protected volatile bool GpuFailed;
    private volatile bool _unavailable;
    private CancellationTokenSource? _runCts;
    private DispatcherTimer? _rotateTimer, _restartTimer, _displayTimer;
    private int _restarts;
    private DateTime _lastRestartUtc;
    private volatile bool _restartAsked;
    private Task? _buildTask;
    private int _building;

    // ---- device (made and released on the wallpaper thread; builders only upload, under GpuLock) ----
    protected readonly object GpuLock = new();
    private bool _gpuGone;

    // ---- desktop + render (wallpaper thread only) ----
    private DynamicCollageSet<TFrame>? _pending;          // builder to render thread hand-off (Interlocked)
    protected DynamicCollageSet<TFrame>? Current, Outgoing;
    protected volatile IReadOnlyList<(int X, int Y, int W, int H)> Monitors = Array.Empty<(int, int, int, int)>();
    protected bool DeviceLost, HoldStill;
    private long _lastTick, _fadeStart, _fadeMs;

    protected DynamicWallpaperBase(WallpaperHost host, long frameBudgetBytes = DynamicFrameBudget.Bytes)
    {
        Host = host;
        _builder = new DynamicCollageBuilder<TFrame>((surface, w, h) =>
        {
            lock (GpuLock)
            {
                if (_gpuGone) throw new OperationCanceledException();
                return UploadFrame(surface, w, h);
            }
        }, frameBudgetBytes);
    }

    /// <summary>Tests: what to build instead of the live snapshot.</summary>
    internal Func<DynamicBuildInput>? InputOverride;

    public bool IsUnavailable => _unavailable;
    protected void MarkUnavailable() => _unavailable = true;
    public bool IsRunning => _active;
    protected bool Active => _active;
    // A rapid Start can re-enable Active while the previous worker is still
    // starting. Its original thread has already been detached by Stop.
    protected bool OwnsRun => Active && ReferenceEquals(Thread.CurrentThread, Volatile.Read(ref _thread));

    // ================================================================ platform pieces

    protected abstract string Backend { get; }
    /// <summary>Render loop cadence in milliseconds. GPU backends tick at 60 Hz; CPU backends can pace slower.</summary>
    protected virtual int TickIntervalMs => RenderTickMs;
    /// <summary>Wallpaper thread: the device the frames live on. False = this PC cannot run Dynamic.</summary>
    protected abstract bool InitDevice();
    /// <summary>Wallpaper thread: find the desktop layer. False = there is none to draw into.</summary>
    protected abstract bool PrepareDesktop();
    /// <summary>Wallpaper thread: tick <see cref="RenderTick"/> and the once-a-second checks until asked to exit.</summary>
    protected abstract void RunLoop();
    /// <summary>Any thread: make <see cref="RunLoop"/> return on its next turn.</summary>
    protected abstract void RequestThreadExit();
    /// <summary>Wallpaper thread: the per-monitor windows, made on the first collage. False when none could be bound.</summary>
    protected abstract bool CreateSurfaces();
    protected abstract bool HasSurfaces { get; }
    protected abstract void MarkAllDirty();
    /// <summary>Wallpaper thread, once a second: which monitors anyone can see, and battery.</summary>
    protected abstract void UpdateDesktopState();
    /// <summary>Wallpaper thread: draw every surface that needs it. False when the device was lost.</summary>
    protected abstract bool DrawSurfaces(DynamicCollageSet<TFrame> current, DynamicCollageSet<TFrame>? outgoing, float fade, bool dirty);
    /// <summary>Wallpaper thread, last: windows first, then the device.</summary>
    protected abstract void DestroySurfaces();
    protected abstract void ReleaseDevice();
    /// <summary>Builder thread, under <see cref="GpuLock"/>: one baked surface into a frame.</summary>
    protected abstract TFrame UploadFrame(SKSurface surface, int w, int h);
    /// <summary>Off-thread, after the render thread is gone: the desktop repaints from the user's own wallpaper.</summary>
    protected virtual void AfterStopped() { }

    // ================================================================ lifecycle (UI thread)

    /// <summary>Put the moving collage up. UI thread; idempotent. Called through <see cref="WallpaperHost.StartCollage"/>.</summary>
    public void Start()
    {
        if (_active) return;
        _active = true;
        CoreMods.ModChanged += OnModChanged;

        // A Stop may still be finishing off-thread: the next run starts only after the last one is gone.
        var prior = _stopTask;
        if (prior is { IsCompleted: false })
            prior.ContinueWith(_ => Dispatcher.UIThread.Post(BeginRun), TaskScheduler.Default);
        else
            BeginRun();
    }

    private void BeginRun()
    {
        if (!_active || _thread != null) return;
        Monitors = ReadMonitors();
        _runCts = new CancellationTokenSource();
        GpuReady.Reset();
        GpuFailed = false;
        _restartAsked = false;
        _thread = new Thread(WallpaperThreadMain)
        {
            IsBackground = true,
            Name = "CCP dynamic wallpaper",
            Priority = ThreadPriority.BelowNormal,
        };
        if (OperatingSystem.IsWindows()) _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();

        Log.Information("[DynamicWallpaper] Started on {Backend} (rotate={Rotate}, every {Sec}s)", Backend,
            WallpaperHost.RotateOn(CoreSettings.Current), WallpaperHost.CollageInterval(CoreSettings.Current));
        RequestBuild();
        RefreshSchedule();
        // WPF SystemEvents.DisplaySettingsChanged: the monitors moved, so the windows no longer match.
        _displayTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) =>
        {
            if (!_active) return;
            var now = ReadMonitors();
            if (now.Count > 0 && !now.SequenceEqual(Monitors)) RequestRestart("display change", countsAsFailure: false);
        });
        _displayTimer.Start();
    }

    /// <summary>Take the moving collage down. Never waits: the render thread drops its windows on its next turn, and
    /// the rest finishes off-thread. Panic runs through here. UI thread.</summary>
    public void Stop()
    {
        if (!_active) return;
        _active = false;

        try { _rotateTimer?.Stop(); } catch (Exception ex) { Diag.Swallowed(ex, "dynamic rotate timer stop"); }
        try { _restartTimer?.Stop(); } catch (Exception ex) { Diag.Swallowed(ex, "dynamic restart timer stop"); }
        try { _displayTimer?.Stop(); } catch (Exception ex) { Diag.Swallowed(ex, "dynamic display timer stop"); }
        CoreMods.ModChanged -= OnModChanged;

        var thread = _thread;
        var cts = _runCts;
        var build = _buildTask;
        _thread = null;
        _runCts = null;
        if (thread == null) return;   // a Start still waiting for the last Stop: nothing of ours is up

        try { cts?.Cancel(); } catch (Exception ex) { Diag.Swallowed(ex, "dynamic build cancel"); }
        try { RequestThreadExit(); } catch (Exception ex) { Diag.Swallowed(ex, "dynamic thread exit"); }

        _stopTask = Task.Run(() =>
        {
            try { build?.Wait(3000); } catch (Exception ex) { Diag.Swallowed(ex, "dynamic build wait"); }
            if (!thread.Join(5000))
            {
                Log.Warning("[DynamicWallpaper] Render thread did not exit within 5s");
                // The Mac worker and its replacement must never share pixel buffers.
                // This wait is off the UI thread. Stop still returns immediately.
                if (OperatingSystem.IsMacOS()) thread.Join();
            }
            try { cts?.Dispose(); } catch (Exception ex) { Diag.Swallowed(ex, "dynamic cts dispose"); }
            try { AfterStopped(); } catch (Exception ex) { Diag.Swallowed(ex, "dynamic desktop refresh"); }
            Log.Information("[DynamicWallpaper] Stopped; desktop refreshed");
        });
    }

    /// <summary>Exit and logoff only: wait for the last Stop to finish. False on timeout.</summary>
    public bool WaitStopped(TimeSpan timeout)
    {
        try { return _stopTask?.Wait(timeout) ?? true; }
        catch (Exception ex) { Diag.Swallowed(ex, "dynamic stop wait"); return true; }
    }

    /// <summary>Arm or disarm rotation to match Rotate + interval, live.</summary>
    public void RefreshSchedule()
    {
        if (!_active) return;
        _rotateTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(MinRotateSeconds), DispatcherPriority.Background, (_, _) => RequestBuild());
        var s = CoreSettings.Current;
        if (WallpaperHost.RotateOn(s))
        {
            _rotateTimer.Interval = TimeSpan.FromSeconds(Math.Max(MinRotateSeconds, WallpaperHost.CollageInterval(s)));
            _rotateTimer.Start();
        }
        else _rotateTimer.Stop();
    }

    private void OnModChanged(object? sender, ModPackage e)
    {
        if (_active) Dispatcher.UIThread.Post(RequestBuild);
    }

    /// <summary>The windows no longer match the desktop (lost device, a desktop restart, a display change): take them
    /// down and come back shortly. Any thread. A lost device that keeps coming back ends in Static for this run.</summary>
    protected void RequestRestart(string why, bool countsAsFailure)
    {
        if (_restartAsked) return;
        _restartAsked = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_active) return;
            Log.Warning("[DynamicWallpaper] Rebuilding: {Why}", why);
            if (countsAsFailure)
            {
                if (DateTime.UtcNow - _lastRestartUtc > TimeSpan.FromMinutes(10)) _restarts = 0;
                _lastRestartUtc = DateTime.UtcNow;
                if (++_restarts > MaxRestarts) { FallBackToStatic(); return; }
            }
            if (_restartTimer == null)
            {
                _restartTimer = new DispatcherTimer { Interval = RestartDelay };
                _restartTimer.Tick += (_, _) =>
                {
                    _restartTimer.Stop();
                    if (!_active) return;
                    Stop();
                    Start();
                };
            }
            _restartTimer.Stop();
            _restartTimer.Start();
        });
    }

    /// <summary>This PC could not run the moving wallpaper: Static stands in for the rest of this run.</summary>
    private void FallBackToStatic()
    {
        _unavailable = true;
        Log.Warning("[DynamicWallpaper] Could not run on this PC - using the Static wallpaper instead");
        try { if (_active) Host.RestartCollage(); }
        catch (Exception ex) { Log.Warning("[DynamicWallpaper] Static fallback failed: {Error}", ex.Message); }
    }

    /// <summary>The monitors in physical pixels, as Avalonia reports them. UI thread.</summary>
    internal static List<(int X, int Y, int W, int H)> ReadMonitors()
    {
        try
        {
            var lifetime = global::Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
            var top = lifetime?.MainWindow ?? lifetime?.Windows.FirstOrDefault();
            var all = top?.Screens?.All;
            if (all == null) return new();
            return all.Select(s => (s.Bounds.X, s.Bounds.Y, Math.Max(16, s.Bounds.Width), Math.Max(16, s.Bounds.Height)))
                .OrderBy(m => m.X).ThenBy(m => m.Y).ToList();
        }
        catch (Exception ex) { Diag.Swallowed(ex, "dynamic monitors"); return new(); }
    }

    // ================================================================ build (UI thread snapshot, built off-thread)

    /// <summary>Snapshot on the UI thread, build off-thread. Single-flighted: a tick that lands mid-build is skipped.</summary>
    private void RequestBuild()
    {
        if (!_active || _runCts == null) return;
        if (Interlocked.CompareExchange(ref _building, 1, 0) != 0) return;

        DynamicBuildInput input;
        try { input = InputOverride?.Invoke() ?? DynamicBuildInput.Snapshot(Host, Monitors); }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref _building, 0);
            Log.Warning("[DynamicWallpaper] Could not read the build settings: {Error}", ex.Message);
            return;
        }

        var token = _runCts.Token;
        _buildTask = Task.Factory.StartNew(() =>
        {
            try
            {
                Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;   // LongRunning: our own thread
                if (!GpuReady.Wait(15000, token) || GpuFailed) return;
                var set = _builder.Build(input, token);
                if (set == null) return;
                lock (GpuLock)
                {
                    if (_gpuGone || token.IsCancellationRequested) { set.Dispose(); return; }
                    Interlocked.Exchange(ref _pending, set)?.Dispose();
                }
            }
            catch (OperationCanceledException) { }   // stopped mid-build
            catch (Exception ex) { Log.Warning("[DynamicWallpaper] Build failed: {Error}", ex.Message); }
            finally
            {
                Interlocked.Exchange(ref _building, 0);
                // A builder from an earlier run outlived Stop and held the flag, so a newer Start's first build was
                // skipped: ask again now that the flag is free.
                if (token.IsCancellationRequested && _active) Dispatcher.UIThread.Post(RequestBuild);
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    // ================================================================ wallpaper thread

    private void WallpaperThreadMain()
    {
        try
        {
            if (!InitDevice()) { GpuFailed = true; return; }
            if (!PrepareDesktop())
            {
                Log.Warning("[DynamicWallpaper] No desktop layer available - not starting");
                GpuFailed = true;
                return;
            }
            // The monitor windows are made only once the first collage is ready (RenderTick): until then the user's
            // own wallpaper stays up, and a build that yields nothing never blanks the desktop.
            _lastTick = Environment.TickCount64;
            GpuReady.Set();
            if (_active) RunLoop();
        }
        catch (Exception ex)
        {
            GpuFailed = true;
            Log.Error(ex, "[DynamicWallpaper] Render thread failed");
        }
        finally
        {
            GpuReady.Set();   // never leave a builder waiting
            Teardown();
            if (GpuFailed && _active) Dispatcher.UIThread.Post(FallBackToStatic);
        }
    }

    /// <summary>WPF RenderTick: take a finished build, advance every tile once, cross-fade, draw what changed.</summary>
    protected void RenderTick()
    {
        long now = Environment.TickCount64;
        var next = Interlocked.Exchange(ref _pending, null);
        if (next != null)
        {
            // The old one stays on screen under the new one until the fade ends.
            Outgoing?.Dispose();
            Outgoing = Current;
            Current = next;
            _fadeStart = now;
            _fadeMs = GentleVisuals.FadeMs(CrossfadeMs);
            _lastTick = now;   // build time is not animation time
            MarkAllDirty();

            // First collage of the run: only now do the windows go up.
            if (!HasSurfaces)
            {
                if (!CreateSurfaces())
                {
                    GpuFailed = true;   // no monitor could show it: Static takes over
                    RequestThreadExit();
                    return;
                }
                MarkAllDirty();
                UpdateDesktopState();
            }
        }

        var c = Current;
        if (c == null || DeviceLost) return;

        long dt = Math.Clamp(now - _lastTick, 0, 250);   // a sleep or stall must not leave a backlog
        _lastTick = now;
        bool changed = !HoldStill && c.Advance(dt, GentleVisuals.Speed);

        // First collage: the tiles fade in over its own backdrop. After that: the new collage over the old.
        float fade = _fadeMs <= 0 ? 1f : Math.Clamp((now - _fadeStart) / (float)_fadeMs, 0f, 1f);
        bool fading = fade < 1f;
        if (!fading && _fadeMs > 0)   // done: one last draw at full strength, then the old one goes
        {
            Outgoing?.Dispose();
            Outgoing = null;
            _fadeMs = 0;
            MarkAllDirty();
            changed = true;
        }

        bool ok = DrawSurfaces(c, Outgoing, fade, changed || fading);
        foreach (var screen in c.Screens) screen.Dirty = false;
        if (!ok)
        {
            DeviceLost = true;
            RequestRestart("lost the display device", countsAsFailure: true);
        }
    }

    private void Teardown()
    {
        lock (GpuLock) { _gpuGone = true; }   // a late builder now stops before touching the device
        try { DestroySurfaces(); } catch (Exception ex) { Diag.Swallowed(ex, "dynamic surfaces"); }
        Outgoing?.Dispose();
        Outgoing = null;
        Current?.Dispose();
        Current = null;
        Interlocked.Exchange(ref _pending, null)?.Dispose();
        try { ReleaseDevice(); } catch (Exception ex) { Diag.Swallowed(ex, "dynamic device"); }
        DeviceLost = false;
        lock (GpuLock) { _gpuGone = false; }
    }
}
