using System;
using System.Collections.Generic;

namespace ConditioningControlPanel.Avalonia.Views.Overlays;

/// <summary>Which desktop gives Brain Drain frames, read from the session's environment.</summary>
internal enum FrameSession
{
    /// <summary>Windows: the GDI shrink (BrainDrainCapturePump).</summary>
    Windows,
    /// <summary>An X11 session: every window is an X window, so the X11 composer sees the whole desktop.</summary>
    X11,
    /// <summary>A Wayland session reached through XWayland: X holds only X clients, the desktop is the
    /// compositor's, so frames come from the ScreenCast portal.</summary>
    Wayland,
    /// <summary>No display at all (headless CI).</summary>
    None,
}

/// <summary>The pure rules of the Linux frame sources (window filtering, geometry, the session), kept apart from
/// the X and D-Bus calls so tests pin them on any OS.</summary>
internal static class DesktopFrameRules
{
    /// <summary>The session kind from <c>XDG_SESSION_TYPE</c>, <c>WAYLAND_DISPLAY</c> and <c>DISPLAY</c>. A Wayland
    /// session counts as Wayland even though this app draws through XWayland there.</summary>
    internal static FrameSession Classify(bool isWindows, string? sessionType, string? waylandDisplay, string? display)
    {
        if (isWindows) return FrameSession.Windows;
        bool wayland = string.Equals(sessionType, "wayland", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(waylandDisplay) && !string.Equals(sessionType, "x11", StringComparison.OrdinalIgnoreCase);
        if (wayland) return FrameSession.Wayland;
        return string.IsNullOrEmpty(display) ? FrameSession.None : FrameSession.X11;
    }

    /// <summary>
    /// True when one of OUR windows is left out of the frames: the overlays (override-redirect, keep-above, or
    /// WM_CLASS <c>ccp-overlay</c>), which on Windows are the layered windows a plain SRCCOPY never reads and the
    /// drain host that WDA_EXCLUDEFROMCAPTURE hides. The panel window stays in the picture, as on WPF. Any other
    /// app's window always stays in.
    /// </summary>
    internal static bool LeaveOut(bool ownProcess, bool overrideRedirect, bool keepAbove, string? wmClass)
        => ownProcess && (overrideRedirect || keepAbove
            || string.Equals(wmClass, ConditioningControlPanel.Avalonia.Platform.X11Overlay.OverlayWmClass, StringComparison.Ordinal));

    /// <summary>WPF BrainDrainCapturePump.CreateSlot: 1/downscale of the monitor, even sizes, at least 2.</summary>
    internal static (int Width, int Height) SmallSize(int width, int height, int downscale)
    {
        int ds = Math.Max(1, downscale);
        return (Math.Max(2, (width / ds) & ~1), Math.Max(2, (height / ds) & ~1));
    }

    internal static bool Intersects(int x, int y, int w, int h, int monitorW, int monitorH)
        => w > 0 && h > 0 && x < monitorW && y < monitorH && x + w > 0 && y + h > 0;

    /// <summary>The small-frame pixels a window at (x, y, w, h) monitor pixels covers, grown to whole pixels and
    /// clipped to the frame.</summary>
    internal static (int X, int Y, int Width, int Height) SmallRect(int x, int y, int w, int h, int ds, int frameW, int frameH)
    {
        ds = Math.Max(1, ds);
        int x0 = Math.Max(0, FloorDiv(x, ds)), y0 = Math.Max(0, FloorDiv(y, ds));
        int x1 = Math.Min(frameW, CeilDiv(x + w, ds)), y1 = Math.Min(frameH, CeilDiv(y + h, ds));
        return (x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
    }

    /// <summary>True when a window's bounding shape is just its own rectangle (no clip needed).</summary>
    internal static bool IsWholeWindow((int X, int Y, int W, int H)[] shape, int width, int height)
        => shape.Length == 1 && shape[0].X <= 0 && shape[0].Y <= 0
           && shape[0].X + shape[0].W >= width && shape[0].Y + shape[0].H >= height;

    /// <summary>A bounding shape (window-relative rectangles of a window whose inside starts at monitor pixel
    /// (x, y)) in small-frame pixels, each grown to whole pixels and clipped; empty ones dropped.</summary>
    internal static (int X, int Y, int W, int H)[] ShrinkShape((int X, int Y, int W, int H)[] shape, int x, int y, int ds, int frameW, int frameH)
    {
        var list = new System.Collections.Generic.List<(int, int, int, int)>(shape.Length);
        foreach (var r in shape)
        {
            var s = SmallRect(x + r.X, y + r.Y, r.W, r.H, ds, frameW, frameH);
            if (s.Width > 0 && s.Height > 0) list.Add((s.X, s.Y, s.Width, s.Height));
        }
        return list.ToArray();
    }

    /// <summary>The Render transform (16.16 fixed, row major) mapping small-frame pixel p to source pixel
    /// ds * p + t, so pixel centres land on the centre of each ds x ds block.</summary>
    internal static int[] ShrinkTransform(int ds, int tx, int ty)
    {
        const int one = 65536;
        int s = Math.Max(1, ds) * one;
        return new[] { s, 0, tx * one, 0, s, ty * one, 0, 0, one };
    }

    /// <summary>The Render convolution filter that averages a ds x ds block (width, height, then the weights).</summary>
    internal static int[] BoxKernel(int ds)
    {
        ds = Math.Max(1, ds);
        var p = new int[2 + ds * ds];
        p[0] = p[1] = ds << 16;
        int weight = 65536 / (ds * ds);
        for (int i = 2; i < p.Length; i++) p[i] = weight;
        return p;
    }

    /// <summary>
    /// The Wayland stream minus our own drain host (ScreenCast portal frames contain every visible window, ours
    /// included): the screen showed <c>s = a * o + (1 - a) * d</c>, with <c>o</c> the blurred frame the host drew
    /// at opacity <c>a</c>; solve for the desktop <c>d</c>. The frame is premultiplied (WPF's Decal blur thins it
    /// toward the monitor edges), so a pixel of coverage <c>k</c> showed <c>s = a * o + (1 - a * k) * d</c>. Clamped;
    /// at <c>a</c> close to 1 the host covers the desktop and the last desktop frame is kept instead (<c>false</c>).
    /// </summary>
    internal static bool Unblend(byte[] screen, byte[]? overlay, double alpha, int length)
    {
        if (overlay == null || alpha <= 0.001) return true;
        if (alpha >= 0.97) return false;
        for (int i = 0; i < length; i += 4) UnblendPixel(screen, overlay, alpha, i);
        return true;
    }

    private static void UnblendPixel(byte[] screen, byte[] overlay, double alpha, int i)
    {
        double inv = 1 / (1 - alpha * overlay[i + 3] / 255.0);
        for (int c = 0; c < 3; c++)
            screen[i + c] = (byte)Math.Clamp((int)Math.Round((screen[i + c] - alpha * overlay[i + c]) * inv), 0, 255);
    }

    /// <summary>
    /// <see cref="Unblend(byte[], byte[], double, int)"/> with the Undertow lens left alone: inside the lens circle
    /// (small-frame pixels) the host draws no blur, so the screen there already is the desktop.
    /// </summary>
    internal static bool Unblend(byte[] screen, byte[]? overlay, double alpha, int width, int height, (double X, double Y, double R)? clear)
    {
        if (clear is not { } c || c.R <= 0) return Unblend(screen, overlay, alpha, width * height * 4);
        if (overlay == null || alpha <= 0.001) return true;
        if (alpha >= 0.97) return false;
        double r2 = c.R * c.R;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                double dx = x + .5 - c.X, dy = y + .5 - c.Y;
                if (dx * dx + dy * dy <= r2) continue;
                UnblendPixel(screen, overlay, alpha, (y * width + x) * 4);
            }
        return true;
    }

    /// <summary>
    /// Damped iterative unblending for live Wayland ScreenCast feedback loops: direct division by
    /// <c>(1 - alpha * k)</c> has error gain &gt; 1 whenever <c>alpha &gt; 1/3</c>, so 1-frame PipeWire lag or
    /// fractional-scaling differences amplify into full-scale RGB static. Capping the effective unblend weight
    /// and relaxing against <paramref name="lastDesktop"/> keeps the loop strictly contractive for any lag
    /// and alpha &lt; 1 while preserving uniform colors and Decal edge coverage.
    /// </summary>
    internal const double MaxStableUnblendWeight = 0.50;
    internal const double UnblendRelaxation = 0.50;

    internal static bool UnblendDamped(byte[] screen, byte[]? overlay, byte[]? lastDesktop, double alpha,
        int width, int height, (double X, double Y, double R)? clear)
    {
        if (overlay == null || alpha <= 0.001) return true;
        if (alpha >= 0.97) return false;
        int len = width * height * 4;
        if (overlay.Length < len || screen.Length < len) return true;
        var prevBuf = lastDesktop != null && lastDesktop.Length >= len ? lastDesktop : screen;
        bool hasLens = clear is { } c && c.R > 0;
        double lx = clear?.X ?? 0, ly = clear?.Y ?? 0, r2 = hasLens ? clear!.Value.R * clear.Value.R : 0;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                if (hasLens)
                {
                    double dx = x + .5 - lx, dy = y + .5 - ly;
                    if (dx * dx + dy * dy <= r2) continue;
                }
                int i = (y * width + x) * 4;
                double k = overlay[i + 3] / 255.0;
                double ak = alpha * k;
                if (ak <= 0.001) continue;
                double w = Math.Min(ak, MaxStableUnblendWeight);
                double cScale = ak <= MaxStableUnblendWeight ? alpha : MaxStableUnblendWeight / k;
                for (int ch = 0; ch < 3; ch++)
                {
                    double prev = prevBuf[i + ch];
                    double residual = (screen[i + ch] - cScale * overlay[i + ch]) - (1.0 - w) * prev;
                    screen[i + ch] = (byte)Math.Clamp((int)Math.Round(prev + UnblendRelaxation * residual), 0, 255);
                }
                screen[i + 3] = 255;
            }
        }
        return true;
    }

    /// <summary>
    /// Which ScreenCast stream shows <paramref name="monitor"/>: the portal reports stream positions in its own
    /// (logical) pixels, Avalonia the monitors in device pixels. When all monitors are shared, each is placed
    /// 1-to-1 by its normalised centre inside the union of its own set. When only a subset of monitors was
    /// shared, streams are matched 1-to-1 only to monitors whose geometry corresponds; unshared monitors
    /// return -1 so one monitor's stream is never painted onto another monitor.
    /// </summary>
    internal static int MatchStream(IReadOnlyList<(int X, int Y, int W, int H)> streams, (int X, int Y, int W, int H) monitor,
        IReadOnlyList<(int X, int Y, int W, int H)> monitors)
    {
        if (streams.Count == 0) return -1;
        var set = new List<(int X, int Y, int W, int H)>(monitors.Count + 1);
        int monitorIdx = -1;
        for (int i = 0; i < monitors.Count; i++)
        {
            if (monitors[i] == monitor) monitorIdx = i;
            set.Add(monitors[i]);
        }
        if (monitorIdx < 0) { monitorIdx = set.Count; set.Add(monitor); }
        if (set.Count == 1) return streams.Count == 1 ? 0 : NearestByCentre(streams, monitor, set);

        if (streams.Count < set.Count)
            return MatchPartialStreams(streams, set, monitorIdx);

        // All monitors (or more streams than monitors) are present: assign 1-to-1 by normalised centre.
        var pairs = new List<(double Cost, int Stream, int Monitor)>(streams.Count * set.Count);
        for (int s = 0; s < streams.Count; s++)
        {
            var (sx, sy) = NormalisedCentre(streams[s], streams);
            for (int m = 0; m < set.Count; m++)
            {
                var (mx, my) = NormalisedCentre(set[m], set);
                double d = (sx - mx) * (sx - mx) + (sy - my) * (sy - my);
                pairs.Add((d, s, m));
            }
        }
        return AssignOneToOne(pairs, streams.Count, set.Count, monitorIdx);
    }

    private static (double X, double Y) NormalisedCentre((int X, int Y, int W, int H) r, IReadOnlyList<(int X, int Y, int W, int H)> set)
    {
        int l = int.MaxValue, t = int.MaxValue, rr = int.MinValue, b = int.MinValue;
        foreach (var s in set) { l = Math.Min(l, s.X); t = Math.Min(t, s.Y); rr = Math.Max(rr, s.X + s.W); b = Math.Max(b, s.Y + s.H); }
        double w = Math.Max(1, rr - l), h = Math.Max(1, b - t);
        return ((r.X + r.W / 2.0 - l) / w, (r.Y + r.H / 2.0 - t) / h);
    }

    private static int NearestByCentre(IReadOnlyList<(int X, int Y, int W, int H)> streams, (int X, int Y, int W, int H) monitor,
        IReadOnlyList<(int X, int Y, int W, int H)> set)
    {
        var (mx, my) = NormalisedCentre(monitor, set);
        int best = 0;
        double bestD = double.MaxValue;
        for (int i = 0; i < streams.Count; i++)
        {
            var (sx, sy) = NormalisedCentre(streams[i], streams);
            double d = (sx - mx) * (sx - mx) + (sy - my) * (sy - my);
            if (d < bestD) { bestD = d; best = i; }
        }
        return best;
    }

    private static int MatchPartialStreams(IReadOnlyList<(int X, int Y, int W, int H)> streams,
        IReadOnlyList<(int X, int Y, int W, int H)> set, int monitorIdx)
    {
        int l = int.MaxValue, t = int.MaxValue, rr = int.MinValue, b = int.MinValue;
        foreach (var m in set) { l = Math.Min(l, m.X); t = Math.Min(t, m.Y); rr = Math.Max(rr, m.X + m.W); b = Math.Max(b, m.Y + m.H); }
        double unionW = Math.Max(1, rr - l), unionH = Math.Max(1, b - t);

        var pairs = new List<(double Cost, int Stream, int Monitor)>();
        for (int si = 0; si < streams.Count; si++)
        {
            var s = streams[si];
            if (s.W <= 0 || s.H <= 0) continue;
            for (int mi = 0; mi < set.Count; mi++)
            {
                var m = set[mi];
                if (m.W <= 0 || m.H <= 0) continue;
                double sx = (double)m.W / s.W, sy = (double)m.H / s.H;
                if (sx < 0.25 || sx > 4.5 || sy < 0.25 || sy > 4.5) continue;
                if (Math.Abs(sx - sy) / Math.Max(sx, sy) > 0.12) continue;

                double cost;
                if (s == m) cost = 0;
                else if (s.X == m.X && s.Y == m.Y) cost = 0.001 + 0.01 * (Math.Abs(sx - 1) + Math.Abs(sy - 1));
                else
                {
                    bool sameSideX = (s.X == 0 && m.X == 0) || (s.X > 0 && m.X > 0) || (s.X < 0 && m.X < 0);
                    bool sameSideY = (s.Y == 0 && m.Y == 0) || (s.Y > 0 && m.Y > 0) || (s.Y < 0 && m.Y < 0);
                    if (!sameSideX || !sameSideY) continue;
                    double dx = (s.X - m.X) / unionW, dy = (s.Y - m.Y) / unionH;
                    cost = Math.Sqrt(dx * dx + dy * dy) + 0.25 * (Math.Abs(sx - 1) + Math.Abs(sy - 1));
                    if (cost >= 2.0) continue;
                }
                pairs.Add((cost, si, mi));
            }
        }
        return AssignOneToOne(pairs, streams.Count, set.Count, monitorIdx);
    }

    private static int AssignOneToOne(List<(double Cost, int Stream, int Monitor)> pairs, int streamCount, int monitorCount, int targetMonitor)
    {
        pairs.Sort((a, b) => a.Cost.CompareTo(b.Cost));
        var usedStream = new bool[streamCount];
        var usedMonitor = new bool[monitorCount];
        foreach (var (_, s, m) in pairs)
        {
            if (usedStream[s] || usedMonitor[m]) continue;
            usedStream[s] = true;
            usedMonitor[m] = true;
            if (m == targetMonitor) return s;
        }
        return -1;
    }

    /// <summary>A box shrink of a full-size BGRx frame to 1/ds (the GDI HALFTONE average), for the portal stream.</summary>
    internal static void Shrink(ReadOnlySpan<byte> src, int srcW, int srcH, int srcStride, bool rgbOrder, byte[] dst, int dstW, int dstH)
    {
        int bx = Math.Max(1, srcW / Math.Max(1, dstW)), by = Math.Max(1, srcH / Math.Max(1, dstH));
        int n = bx * by;
        for (int y = 0; y < dstH; y++)
        {
            int sy0 = Math.Min(srcH - by, y * srcH / dstH);
            for (int x = 0; x < dstW; x++)
            {
                int sx0 = Math.Min(srcW - bx, x * srcW / dstW);
                int b = 0, g = 0, r = 0;
                for (int yy = 0; yy < by; yy++)
                {
                    int row = (sy0 + yy) * srcStride + sx0 * 4;
                    for (int xx = 0; xx < bx; xx++, row += 4) { b += src[row]; g += src[row + 1]; r += src[row + 2]; }
                }
                int o = (y * dstW + x) * 4;
                if (rgbOrder) { dst[o] = (byte)(r / n); dst[o + 2] = (byte)(b / n); }
                else { dst[o] = (byte)(b / n); dst[o + 2] = (byte)(r / n); }
                dst[o + 1] = (byte)(g / n); dst[o + 3] = 255;
            }
        }
    }

    private static int FloorDiv(int a, int b) => a >= 0 ? a / b : -((-a + b - 1) / b);
    private static int CeilDiv(int a, int b) => -FloorDiv(-a, b);
}
