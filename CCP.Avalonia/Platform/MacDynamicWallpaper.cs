using System;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia.Threading;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Safety;
using ConditioningControlPanel.Services.WallpaperEngine;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Platform;

// The existing Dynamic compositor owns the schedule, source frames and gentle
// crossfade. AppKit only receives a finished picture for the desktop layer.
internal sealed class MacDynamicWallpaper : DynamicWallpaperBase<SKImage>
{
    private volatile MacWallpaperBatch? _batch;
    private bool _redraw, _lastHold, _reduced, _fadeComplete, _motionOff;
    private DynamicCollageSet<SKImage>? _composition;
    private long _nextCheck;

    internal MacDynamicWallpaper(WallpaperHost host) : base(host, 128L * 1024 * 1024) { }
    protected override string Backend => "AppKit desktop";
    protected override int TickIntervalMs => _reduced ? 66 : 33;
    protected override bool InitDevice()
    {
        HoldStill = true;
        _nextCheck = 0;
        return MacWallpaperPlatform.Allowed && MacWallpaperOutput.Packaged;
    }
    protected override bool PrepareDesktop() => MacWallpaperBatch.Fits(Monitors);
    protected override void ReleaseDevice() { }
    protected override SKImage UploadFrame(SKSurface surface, int w, int h) => surface.Snapshot();

    protected override void RunLoop()
    {
        while (OwnsRun)
        {
            long start = Environment.TickCount64;
            UpdateDesktopState();
            RenderTick();
            int target = _batch is { Covered: true } || (HoldStill && _fadeComplete && !_redraw) ? 200 : TickIntervalMs;
            if (OwnsRun)
                Thread.Sleep((int)Math.Clamp(target - (Environment.TickCount64 - start), 1, target));
        }
    }

    protected override void RequestThreadExit()
    {
        // The UI can take down the pictures immediately, without joining the
        // worker. The worker retires the pixel buffers when it leaves Draw.
        _batch?.Stop();
    }

    protected override bool HasSurfaces => _batch != null;
    protected override void MarkAllDirty() => _redraw = true;
    protected override bool CreateSurfaces()
    {
        if (!OwnsRun) return true; // Cancellation is not a device failure.
        _batch = new MacWallpaperBatch(Monitors, new MacWallpaperOutput(),
            action => Dispatcher.UIThread.Post(action, DispatcherPriority.Background),
            action =>
            {
                if (Dispatcher.UIThread.CheckAccess()) action();
                else Dispatcher.UIThread.Post(action, DispatcherPriority.Send);
            });
        return true;
    }

    protected override void UpdateDesktopState()
    {
        var batch = _batch;
        if (batch == null) return;
        // The base already applies GentleVisuals.Speed and FadeMs on the shared
        // timeline. A battery hold affects animated tiles, never the gentle fade.
        var motion = UiMotionPreference.ResolveLevel(CoreSettings.Current.MotionLevel,
            batch.Animations, GentleVisuals.On);
        _reduced = motion == MotionLevel.Reduced;
        _motionOff = motion == MotionLevel.Off;
        HoldStill = _motionOff || !batch.Animations || !batch.Powered;
        if (HoldStill != _lastHold) _redraw = true;
        _lastHold = HoldStill;
    }

    protected override bool DrawSurfaces(DynamicCollageSet<SKImage> current,
        DynamicCollageSet<SKImage>? outgoing, float fade, bool dirty)
    {
        var batch = _batch;
        if (!OwnsRun || batch == null) return true;
        if (batch.Failed) return false;
        if (!ReferenceEquals(_composition, current))
        {
            _composition = current;
            _fadeComplete = false;
        }
        float progress = FadeProgress(ref _fadeComplete, _motionOff, fade);
        bool force = _redraw || progress < 1;
        bool render = force || (!HoldStill && dirty);
        bool poll = Environment.TickCount64 >= _nextCheck;
        if (!poll && !batch.NeedsRefresh && (!render || batch.Covered)) return true;
        if (batch.Pump(poll, render, (screen, bitmap) =>
        {
            var (x, y, w, h) = screen;
            var mine = current.For(x, y, w, h);
            if (mine?.Base == null) return false;
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(SKColors.Black);
            var old = _fadeComplete ? null : outgoing?.For(x, y, w, h);
            if (old != null) DynamicSkiaDraw.Draw(canvas, old, w, h, 1, 1);
            DynamicSkiaDraw.Draw(canvas, mine, w, h, old == null ? 1 : progress, progress);
            canvas.Flush();
            return true;
        }, area => force || current.For(area.X, area.Y, area.W, area.H)?.Dirty == true))
        {
            _redraw = false;
            if (poll) _nextCheck = Environment.TickCount64 + 500;
        }
        else if (render) _redraw = true; // The base clears dirty flags even when AppKit was busy.
        return !batch.Failed || !OwnsRun;
    }

    internal static float FadeProgress(ref bool complete, bool motionOff, float fade)
    {
        complete |= motionOff || fade >= 1;
        return complete ? 1f : fade;
    }

    protected override void DestroySurfaces()
    {
        var batch = _batch;
        _composition = null;
        _batch = null;
        batch?.Retire();
    }
}

internal interface IMacWallpaperOutput
{
    bool Animations { get; }
    bool Powered { get; }
    nint Open(int x, int y, int width, int height);
    bool Present(nint token, SKBitmap bitmap);
    int Visible(nint token);
    void Close(nint token);
}

internal sealed class MacWallpaperOutput : IMacWallpaperOutput
{
    private const string Library = "libCCPWallpaper.dylib";
    internal static bool Packaged => System.IO.File.Exists(System.IO.Path.Combine(AppContext.BaseDirectory, Library));
    [DllImport(Library)] private static extern nint ccp_wallpaper_open(int x, int y, int width, int height);
    [DllImport(Library)] private static extern int ccp_wallpaper_present(nint token, nint pixels, int width, int height, int stride, int length);
    [DllImport(Library)] private static extern int ccp_wallpaper_visible(nint token);
    [DllImport(Library)] private static extern void ccp_wallpaper_close(nint token);
    [DllImport(Library)] private static extern int ccp_wallpaper_external_power();
    public bool Animations => UiMotionPreference.AnimationsEnabled;
    public bool Powered => ccp_wallpaper_external_power() == 1;
    public nint Open(int x, int y, int width, int height) => ccp_wallpaper_open(x, y, width, height);
    public bool Present(nint token, SKBitmap bitmap)
    {
        if (bitmap.ColorType != SKColorType.Bgra8888 || bitmap.AlphaType != SKAlphaType.Premul ||
            bitmap.RowBytes < bitmap.Width * 4L || bitmap.ByteCount < (long)bitmap.RowBytes * bitmap.Height)
            return false;
        bool ok = ccp_wallpaper_present(token, bitmap.GetPixels(), bitmap.Width, bitmap.Height,
            bitmap.RowBytes, checked((int)bitmap.ByteCount)) == 1;
        GC.KeepAlive(bitmap);
        return ok;
    }
    public int Visible(nint token) => ccp_wallpaper_visible(token);
    public void Close(nint token) => ccp_wallpaper_close(token);
}
