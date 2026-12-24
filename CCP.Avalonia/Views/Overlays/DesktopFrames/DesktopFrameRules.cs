using System;
using System.Collections.Generic;
using System.Linq;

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
        => UnblendDamped(screen, overlay, lastDesktop, alpha, width, height, clear, hdrLinearBlend: false, melting: false);

    private static readonly float[] InvAlpha255Lut = BuildInvAlpha255Lut();
    private static float[] BuildInvAlpha255Lut()
    {
        var lut = new float[256];
        for (int i = 1; i < 256; i++) lut[i] = 255f / i;
        return lut;
    }

    /// <summary>
    /// HDR- and Melt-aware damped unblending. When <paramref name="hdrLinearBlend"/> is true (Wayland HDR
    /// compositors blend XWayland SDR surfaces in linear light with tone-mapping) or <paramref name="melting"/>
    /// is true (Melt displaces overlay pixels spatially), unblending runs in linear light via LUTs, attenuates
    /// unblend weight whenever the captured pixel diverges from the expected blend (HDR curve mismatch, melt
    /// shift, or sudden video motion), and bounds output chroma to the input hull so RGB-only clipping and
    /// recursive warp runaway cannot occur.
    /// </summary>
    internal static bool UnblendDamped(byte[] screen, byte[]? overlay, byte[]? lastDesktop, double alpha,
        int width, int height, (double X, double Y, double R)? clear, bool hdrLinearBlend, bool melting)
    {
        if (overlay == null || alpha <= 0.001) return true;
        if (alpha >= 0.97) return false;
        int len = width * height * 4;
        if (overlay.Length < len || screen.Length < len) return true;
        var prevBuf = lastDesktop != null && lastDesktop.Length >= len ? lastDesktop : screen;
        bool hasLens = clear is { } c && c.R > 0;
        double lx = clear?.X ?? 0, ly = clear?.Y ?? 0, r2 = hasLens ? clear!.Value.R * clear.Value.R : 0;

        if (!hdrLinearBlend && !melting)
        {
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

        // HDR linear-light or Melt-active path: LUT-based, zero-allocation, hue- and chroma-bounded.
        float alphaF = (float)alpha;
        float wMax = melting ? 0.35f : 0.45f;
        float[] s2l = Platform.HdrToneMap.SrgbToLinearLut;
        byte[] l2s = Platform.HdrToneMap.LinearToSrgbLut;
        float[] inv255Lut = InvAlpha255Lut;
        int l2sMax = l2s.Length - 1;

        for (int y = 0, i = 0; y < height; y++)
        {
            double dy2 = 0;
            bool rowMayHitLens = false;
            if (hasLens)
            {
                double dy = y + .5 - ly;
                dy2 = dy * dy;
                rowMayHitLens = dy2 <= r2;
            }
            for (int x = 0; x < width; x++, i += 4)
            {
                if (rowMayHitLens)
                {
                    double dx = x + .5 - lx;
                    if (dx * dx + dy2 <= r2) continue;
                }
                byte oa = overlay[i + 3];
                float k = oa * (1f / 255f);
                float ak = alphaF * k;
                if (ak <= 0.001f) continue;

                float sb, sg, sr, pb, pg, pr, ob, og, or_;
                if (hdrLinearBlend)
                {
                    sb = s2l[screen[i]]; sg = s2l[screen[i + 1]]; sr = s2l[screen[i + 2]];
                    pb = s2l[prevBuf[i]]; pg = s2l[prevBuf[i + 1]]; pr = s2l[prevBuf[i + 2]];
                    // Overlay pixels are premultiplied sRGB: unpremultiply to straight sRGB, then linearize.
                    if (oa == 255)
                    {
                        ob = s2l[overlay[i]];
                        og = s2l[overlay[i + 1]];
                        or_ = s2l[overlay[i + 2]];
                    }
                    else
                    {
                        float invK = inv255Lut[oa];
                        int bi = (int)(overlay[i] * invK + 0.5f);
                        int gi = (int)(overlay[i + 1] * invK + 0.5f);
                        int ri = (int)(overlay[i + 2] * invK + 0.5f);
                        ob = s2l[bi > 255 ? 255 : bi];
                        og = s2l[gi > 255 ? 255 : gi];
                        or_ = s2l[ri > 255 ? 255 : ri];
                    }
                }
                else
                {
                    const float inv255 = 1f / 255f;
                    sb = screen[i] * inv255; sg = screen[i + 1] * inv255; sr = screen[i + 2] * inv255;
                    pb = prevBuf[i] * inv255; pg = prevBuf[i + 1] * inv255; pr = prevBuf[i + 2] * inv255;
                    float invK = 1f / oa;
                    ob = MathF.Min(1f, overlay[i] * invK);
                    og = MathF.Min(1f, overlay[i + 1] * invK);
                    or_ = MathF.Min(1f, overlay[i + 2] * invK);
                }

                // Compare captured screen pixel against expected compositor blend; large mismatch means
                // HDR tone-map shift, melt displacement, or sudden moving video -> damp unblend weight.
                float oneMinusAk = 1f - ak;
                float dr = sr - (ak * or_ + oneMinusAk * pr); if (dr < 0f) dr = -dr;
                float dg = sg - (ak * og + oneMinusAk * pg); if (dg < 0f) dg = -dg;
                float db = sb - (ak * ob + oneMinusAk * pb); if (db < 0f) db = -db;
                float err = dr > dg ? (dr > db ? dr : db) : (dg > db ? dg : db);
                float trust = err <= 0.06f ? 1f : 1f - (err - 0.06f) * (1f / 0.18f);
                if (trust < 0f) trust = 0f;

                float w = (ak < wMax ? ak : wMax) * trust;
                float oneMinusW = 1f - w;
                float nr = pr + 0.5f * ((sr - w * or_) - oneMinusW * pr);
                float ng = pg + 0.5f * ((sg - w * og) - oneMinusW * pg);
                float nb = pb + 0.5f * ((sb - w * ob) - oneMinusW * pb);

                // Hue-preserving negative clamp (desaturate toward luminance instead of clipping single channels to 0).
                float minC = nr < ng ? (nr < nb ? nr : nb) : (ng < nb ? ng : nb);
                if (minC < 0f)
                {
                    float luma = 0.2126f * nr + 0.7152f * ng + 0.0722f * nb;
                    if (luma < 0f) luma = 0f; else if (luma > 1f) luma = 1f;
                    float denom = luma - minC;
                    if (denom > 1e-5f)
                    {
                        float t = luma / denom;
                        nr = luma + (nr - luma) * t;
                        ng = luma + (ng - luma) * t;
                        nb = luma + (nb - luma) * t;
                    }
                    else { nr = ng = nb = luma; }
                }

                // Hue-preserving ceiling scale.
                float maxC = nr > ng ? (nr > nb ? nr : nb) : (ng > nb ? ng : nb);
                if (maxC > 1f)
                {
                    float s = 1f / maxC;
                    nr *= s; ng *= s; nb *= s;
                }

                // Bound output chroma to the hull of the observed screen and previous desktop estimate so
                // multi-frame feedback can never amplify saturation into RGB-only blotches.
                float sMax = sr > sg ? (sr > sb ? sr : sb) : (sg > sb ? sg : sb);
                float sMin = sr < sg ? (sr < sb ? sr : sb) : (sg < sb ? sg : sb);
                float pMax = pr > pg ? (pr > pb ? pr : pb) : (pg > pb ? pg : pb);
                float pMin = pr < pg ? (pr < pb ? pr : pb) : (pg < pb ? pg : pb);
                float sChroma = sMax - sMin;
                float pChroma = pMax - pMin;
                float maxChroma = sChroma > pChroma ? sChroma : pChroma;
                float oMax = nr > ng ? (nr > nb ? nr : nb) : (ng > nb ? ng : nb);
                float oMin = nr < ng ? (nr < nb ? nr : nb) : (ng < nb ? ng : nb);
                float oChroma = oMax - oMin;
                if (oChroma > maxChroma + 0.004f)
                {
                    float luma = 0.2126f * nr + 0.7152f * ng + 0.0722f * nb;
                    float scale = maxChroma / oChroma;
                    nr = luma + (nr - luma) * scale;
                    ng = luma + (ng - luma) * scale;
                    nb = luma + (nb - luma) * scale;
                }

                if (hdrLinearBlend)
                {
                    int ib = (int)(nb * l2sMax + 0.5f);
                    int ig = (int)(ng * l2sMax + 0.5f);
                    int ir = (int)(nr * l2sMax + 0.5f);
                    screen[i] = (uint)ib <= (uint)l2sMax ? l2s[ib] : (nb >= 1f ? (byte)255 : (byte)0);
                    screen[i + 1] = (uint)ig <= (uint)l2sMax ? l2s[ig] : (ng >= 1f ? (byte)255 : (byte)0);
                    screen[i + 2] = (uint)ir <= (uint)l2sMax ? l2s[ir] : (nr >= 1f ? (byte)255 : (byte)0);
                }
                else
                {
                    screen[i] = (byte)Math.Clamp((int)(nb * 255f + 0.5f), 0, 255);
                    screen[i + 1] = (byte)Math.Clamp((int)(ng * 255f + 0.5f), 0, 255);
                    screen[i + 2] = (byte)Math.Clamp((int)(nr * 255f + 0.5f), 0, 255);
                }
                screen[i + 3] = 255;
            }
        }
        return true;
    }

    /// <summary>
    /// Which ScreenCast stream shows <paramref name="monitor"/>: the portal reports stream positions in its own
    /// (logical) pixels, Avalonia the monitors in device pixels. Complete rows and columns are matched in order,
    /// other full layouts by mutually nearest normalised centres. When only a subset of monitors was
    /// shared, streams are matched 1-to-1 only to monitors whose geometry corresponds; unshared monitors
    /// return -1 so one monitor's stream is never painted onto another monitor.
    /// </summary>
    internal static int MatchStream(IReadOnlyList<(int X, int Y, int W, int H)> streams, (int X, int Y, int W, int H) monitor,
        IReadOnlyList<(int X, int Y, int W, int H)> monitors)
    {
        if (streams.Count == 0 || streams.Count > monitors.Count) return -1;
        int monitorIdx = -1;
        for (int i = 0; i < monitors.Count; i++)
            if (monitors[i] == monitor) monitorIdx = i;
        if (monitorIdx < 0) return -1;
        if (monitors.Count == 1)
        {
            var only = streams[0];
            return only.X == int.MinValue || (only.X == monitor.X && only.Y == monitor.Y) ? 0 : -1;
        }
        // Position is optional in the portal result. Never interpret an omitted origin as (0,0).
        foreach (var s in streams)
            if (s.X == int.MinValue || s.Y == int.MinValue || s.W <= 0 || s.H <= 0) return -1;

        if (streams.Count < monitors.Count)
            return MatchPartialStreams(streams, monitors, monitorIdx);

        // A row or column preserves order even if per-display scaling moves centres past a neighbour.
        bool row = InLine(monitors, true) && InLine(streams, true);
        if (row || InLine(monitors, false) && InLine(streams, false))
        {
            int Axis((int X, int Y, int W, int H) r) => row ? r.X : r.Y;
            int rank = monitors.Count(m => Axis(m) < Axis(monitor));
            return Enumerable.Range(0, streams.Count).OrderBy(i => Axis(streams[i])).ElementAt(rank);
        }
        // All monitors are present. Only use an unambiguous match in both directions.
        var pairs = new List<(double Cost, int Stream, int Monitor)>(streams.Count * monitors.Count);
        for (int s = 0; s < streams.Count; s++)
        {
            var (sx, sy) = NormalisedCentre(streams[s], streams);
            for (int m = 0; m < monitors.Count; m++)
            {
                var (mx, my) = NormalisedCentre(monitors[m], monitors);
                double d = (sx - mx) * (sx - mx) + (sy - my) * (sy - my);
                pairs.Add((d, s, m));
            }
        }
        return UniqueMatch(pairs, monitorIdx);
    }

    private static bool InLine(IReadOnlyList<(int X, int Y, int W, int H)> displays, bool horizontal)
    {
        // Bottom, centre and top alignment all preserve order. Require a common cross-section
        // perpendicular to the ordered axis, and disjoint intervals along that axis.
        long end = long.MinValue, startAcross = long.MinValue, endAcross = long.MaxValue;
        foreach (var d in displays.OrderBy(d => horizontal ? d.X : d.Y))
        {
            long start = horizontal ? d.X : d.Y;
            if (start < end) return false;
            end = start + (horizontal ? d.W : d.H);
            startAcross = Math.Max(startAcross, horizontal ? d.Y : d.X);
            endAcross = Math.Min(endAcross, horizontal ? (long)d.Y + d.H : (long)d.X + d.W);
        }
        return startAcross < endAcross;
    }

    private static (double X, double Y) NormalisedCentre((int X, int Y, int W, int H) r, IReadOnlyList<(int X, int Y, int W, int H)> set)
    {
        int l = int.MaxValue, t = int.MaxValue, rr = int.MinValue, b = int.MinValue;
        foreach (var s in set) { l = Math.Min(l, s.X); t = Math.Min(t, s.Y); rr = Math.Max(rr, s.X + s.W); b = Math.Max(b, s.Y + s.H); }
        double w = Math.Max(1, rr - l), h = Math.Max(1, b - t);
        return ((r.X + r.W / 2.0 - l) / w, (r.Y + r.H / 2.0 - t) / h);
    }

    private static int MatchPartialStreams(IReadOnlyList<(int X, int Y, int W, int H)> streams,
        IReadOnlyList<(int X, int Y, int W, int H)> set, int monitorIdx)
    {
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

                if (Math.Sign(s.X) != Math.Sign(m.X) || Math.Sign(s.Y) != Math.Sign(m.Y)) continue;
                // Scaling the preceding displays can put a third display at the second display's
                // physical origin. Treat every plausible origin as an equal candidate. A logical
                // offset beyond the physical extent cannot be explained by downscaling.
                if (Math.Abs((long)s.X) > Math.Abs((long)m.X) + 1 ||
                    Math.Abs((long)s.Y) > Math.Abs((long)m.Y) + 1) continue;
                pairs.Add((0, si, mi));
            }
        }
        return UniqueMatch(pairs, monitorIdx);
    }

    private static int UniqueMatch(List<(double Cost, int Stream, int Monitor)> pairs, int targetMonitor)
    {
        int best = -1;
        for (int i = 0; i < pairs.Count; i++)
            if (pairs[i].Monitor == targetMonitor && (best < 0 || pairs[i].Cost < pairs[best].Cost)) best = i;
        if (best < 0) return -1;
        var match = pairs[best];
        for (int i = 0; i < pairs.Count; i++)
            if (i != best && pairs[i].Cost <= match.Cost &&
                (pairs[i].Monitor == match.Monitor || pairs[i].Stream == match.Stream)) return -1;
        return match.Stream;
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
