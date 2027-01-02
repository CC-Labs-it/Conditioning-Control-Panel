using System;
using System.Collections.Generic;
using System.Threading;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Platform;

// One buffer per screen and one dispatcher handoff for the entire desktop.
// The producer never waits for AppKit or writes a buffer it is still reading.
internal sealed class MacWallpaperBatch
{
    internal static bool Fits(IReadOnlyList<(int X, int Y, int W, int H)> screens)
    {
        if (screens.Count is < 1 or > 4) return false;
        long pixels = 0;
        for (int i = 0; i < screens.Count; i++)
        {
            var a = screens[i];
            if (a.W is < 16 or > 8192 || a.H is < 16 or > 8192 ||
                (long)a.X + a.W > int.MaxValue || (long)a.Y + a.H > int.MaxValue) return false;
            pixels += (long)a.W * a.H;
            if (pixels > 16_777_216) return false;
            for (int j = 0; j < i; j++)
            {
                var b = screens[j];
                if (a.X < b.X + b.W && b.X < a.X + a.W &&
                    a.Y < b.Y + b.H && b.Y < a.Y + a.H) return false;
            }
        }
        return true;
    }

    private sealed class Surface((int X, int Y, int W, int H) area)
    {
        public readonly (int X, int Y, int W, int H) Area = area;
        public SKBitmap? Buffer;
        public nint Token;
        public bool Hidden, Ready;
    }

    private readonly List<Surface> _screens = new();
    private readonly IMacWallpaperOutput _output;
    private readonly Action<Action> _post, _urgent;
    private int _busy, _stop, _retired;
    internal volatile bool Covered, Failed, Powered, Animations;
    internal volatile bool NeedsRefresh = true;
    private bool Stopped => Volatile.Read(ref _stop) != 0;

    internal MacWallpaperBatch(IReadOnlyList<(int X, int Y, int W, int H)> screens, IMacWallpaperOutput output,
        Action<Action> post, Action<Action> urgent)
    {
        if (!Fits(screens)) throw new ArgumentOutOfRangeException(nameof(screens));
        foreach (var area in screens) _screens.Add(new Surface(area));
        _output = output;
        _post = post;
        _urgent = urgent;
    }

    internal bool Pump(bool poll, bool dirty, Func<(int X, int Y, int W, int H), SKBitmap, bool> draw)
    {
        if (Failed || Stopped || Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return false;
        bool posted = false;
        try
        {
            if (Stopped) return false;
            bool render = dirty || NeedsRefresh;
            NeedsRefresh = false;
            foreach (var s in _screens)
            {
                s.Ready = false;
                if (!render || s.Hidden) continue;
                s.Buffer ??= new SKBitmap(s.Area.W, s.Area.H, SKColorType.Bgra8888, SKAlphaType.Premul);
                if (!draw(s.Area, s.Buffer))
                {
                    Failed = true;
                    Stop();
                    return false;
                }
                s.Ready = true;
            }
            if (Stopped) return false;
            _post(() => Flush(poll));
            posted = true;
            return true;
        }
        finally
        {
            if (!posted) Volatile.Write(ref _busy, 0);
        }
    }

    private void Flush(bool poll)
    {
        try
        {
            if (Stopped) return;
            if (poll)
            {
                Powered = _output.Powered;
                Animations = _output.Animations;
            }
            int hidden = 0;
            foreach (var s in _screens)
            {
                if (Stopped) return;
                if (s.Token == 0)
                {
                    if (!s.Ready) throw new InvalidOperationException();
                    var (x, y, w, h) = s.Area;
                    s.Token = _output.Open(x, y, w, h);
                    if (s.Token == 0) throw new InvalidOperationException();
                }
                else if (poll)
                {
                    int visible = _output.Visible(s.Token);
                    if (visible is not (0 or 1)) throw new InvalidOperationException();
                    if (s.Hidden && visible == 1) NeedsRefresh = true;
                    s.Hidden = visible == 0;
                }
                if (s.Hidden) hidden++;
                else if (s.Ready && !_output.Present(s.Token, s.Buffer!)) throw new InvalidOperationException();
            }
            Covered = hidden == _screens.Count;
        }
        catch (Exception ex)
        {
            Failed = true;
            Serilog.Log.Warning("[Wallpaper] Desktop picture unavailable ({Type})", ex.GetType().Name);
            Stop();
        }
        finally { Volatile.Write(ref _busy, 0); }
    }

    internal void Stop()
    {
        if (Interlocked.Exchange(ref _stop, 1) != 0) return;
        _urgent(() =>
        {
            foreach (var s in _screens)
            {
                if (s.Token == 0) continue;
                try { _output.Close(s.Token); }
                catch (Exception ex) { Serilog.Log.Warning("[Wallpaper] Desktop close failed ({Type})", ex.GetType().Name); }
                s.Token = 0;
            }
        });
    }

    // Only the producer retires a batch. Close may already have run on the UI.
    // Pending callbacks see Stopped before they can use the released buffers.
    internal void Retire()
    {
        Stop();
        if (Interlocked.Exchange(ref _retired, 1) != 0) return;
        _urgent(() =>
        {
            foreach (var s in _screens)
            {
                s.Buffer?.Dispose();
                s.Buffer = null;
            }
        });
    }
}
