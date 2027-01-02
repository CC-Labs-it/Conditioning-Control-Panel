using System;
using System.Buffers;
using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;

namespace ConditioningControlPanel.Avalonia.Views.Overlays;

/// <summary>
/// Picks this desktop's Brain Drain frame source (WPF has one, the GDI shrink, on every machine). Windows keeps
/// the pump's own GDI path (<see cref="Source"/> is null there); an X11 session composes the frames from X
/// (<see cref="X11DesktopCapture"/>); a Wayland session, where X sees only XWayland clients, reads the desktop
/// through the ScreenCast portal (<see cref="PortalFrameSource"/>). <see cref="Available"/> is what Brain Drain,
/// Super Undertow and the welcome show ask before they plan on frames.
/// </summary>
internal static class DesktopFrames
{
    internal static Func<string, string?> GetEnv = Environment.GetEnvironmentVariable;
    /// <summary>Windows keeps its GDI pump; tests flip this to drive the Linux wiring on any OS.</summary>
    internal static Func<bool> OnWindows = OperatingSystem.IsWindows;
    internal static FrameSession Session => DesktopFrameRules.Classify(OnWindows(),
        GetEnv("XDG_SESSION_TYPE"), GetEnv("WAYLAND_DISPLAY"), GetEnv("DISPLAY"));

    /// <summary>Builds the source for <see cref="Session"/> (tests swap it).</summary>
    internal static Func<FrameSession, IDesktopFrameSource?> Factory = Create;
    private static IDesktopFrameSource? _source;
    private static bool _probed;
    private static readonly object Gate = new();

    /// <summary>The Linux frame source, or null (Windows, headless, or a desktop that gave no frame).</summary>
    internal static IDesktopFrameSource? Source
    {
        get
        {
            lock (Gate)
            {
                if (_probed) return _source;
                _probed = true;
                try { _source = Factory(Session); }
                catch (Exception ex) { Serilog.Log.Debug(ex, "Desktop frames: no source"); _source = null; }
                Serilog.Log.Information("Desktop frames: {Session} -> {Source}", Session, _source?.Name ?? "none");
                return _source;
            }
        }
    }

    /// <summary>True when this head has Linux desktop frames to blur (Windows answers through its own pump).</summary>
    internal static bool Available => Source is { } s && s.Usable;

    /// <summary>Check the existing consent result without probing for a new frame source.</summary>
    internal static bool ShareRefused { get { lock (Gate) return _source is { Usable: false }; } }

    /// <summary>True while the source waits on the desktop (the share dialog) rather than having failed.</summary>
    internal static Func<bool> Pending = () => { lock (Gate) return _probed && _source is { Pending: true }; };

    /// <summary>The drain carries its alpha in its pixels, not the window opacity (a Wayland session: see BrainDrainOverlay.Alpha).</summary>
    internal static Func<bool> PixelAlpha = () => !OnWindows() && Session == FrameSession.Wayland;

    /// <summary>
    /// An X11 lens needs a compositing manager (EWMH <c>_NET_WM_CM_S0</c> owned). Read at most
    /// every 2 s, since the compositor can start or stop mid-session.
    /// </summary>
    internal static Func<bool> SeeThrough = () =>
    {
        if (Session != FrameSession.X11) return true;
        long now = Environment.TickCount64;
        if (now - _seeThroughAt > 2000) { _seeThrough = ConditioningControlPanel.Avalonia.Platform.X11Overlay.IsCompositing; _seeThroughAt = now; }
        return _seeThrough;
    };
    private static bool _seeThrough;
    private static long _seeThroughAt = long.MinValue / 2;

    /// <summary>A portal missing at startup can become available later. Only an explicit Melting
    /// request retries that probe. A refused share retains its source and stays refused.</summary>
    internal static void RetryMissingPortal()
    {
        if (Session != FrameSession.Wayland) return;
        lock (Gate) { if (_source == null) _probed = false; }
    }

    internal static void Reset()
    {
        lock (Gate) { (_source as IDisposable)?.Dispose(); _source = null; _probed = false; }
    }

    private static IDesktopFrameSource? Create(FrameSession session) =>
        OperatingSystem.IsMacOS() ? MacDesktopFrameSource.Create() : session switch
    {
        FrameSession.X11 => X11FrameSource.TryCreate(),
        FrameSession.Wayland => PortalFrameSource.TryCreate(),
        _ => null,
    };

    // ---- the drain hosts: left out of the frames by id, whatever the window manager says about them ----
    private static readonly ConcurrentDictionary<IntPtr, byte> Hosts = new();

    /// <summary>True for an X window this app asked to keep out of the frames.</summary>
    internal static bool IsLeftOut(IntPtr xid) => xid != IntPtr.Zero && Hosts.ContainsKey(xid);

    /// <summary>Keep <paramref name="window"/> out of every frame for as long as it lives (the drain host itself:
    /// a blur that read its own picture would smear into itself). True, so it chains in a Prepare step.</summary>
    internal static bool Adopt(Window window)
    {
        var h = window.TryGetPlatformHandle();
        if (h != null && h.HandleDescriptor == "XID" && h.Handle != IntPtr.Zero)
        {
            var id = h.Handle;
            Hosts[id] = 0;
            window.Closed += (_, _) => Hosts.TryRemove(id, out _);
        }
        return true;
    }

    /// <summary>X11: the composed desktop, our overlays left out.</summary>
    internal sealed class X11FrameSource : IDesktopFrameSource, IDisposable
    {
        private readonly X11DesktopCapture _capture = new();
        public string Name => "x11";

        /// <summary>One tiny frame proves libX11, Composite 0.2 and Render answer on this display.</summary>
        internal static X11FrameSource? TryCreate()
        {
            var source = new X11FrameSource();
            var probe = new byte[16];
            if (source._capture.Capture(0, 0, 8, 8, 4, probe, out _, out _)) return source;
            Serilog.Log.Information("Desktop frames: X11 composer unavailable ({Why})", source._capture.LastFailure);
            source.Dispose();
            return null;
        }

        private X11FrameSource() => X11DesktopCapture.ExtraLeaveOut = IsLeftOut;

        public BrainDrainCapturePump.Frame? Capture(PixelRect monitor, int downscale)
        {
            var (w, h) = DesktopFrameRules.SmallSize(monitor.Width, monitor.Height, downscale);
            var pool = ArrayPool<byte>.Shared;
            var pixels = pool.Rent(w * h * 4);
            if (_capture.Capture(monitor.X, monitor.Y, monitor.Width, monitor.Height, downscale, pixels, out _, out _))
                return new BrainDrainCapturePump.Frame(w, h, pixels, pool);
            pool.Return(pixels);
            return null;
        }

        public void Dispose() => _capture.Dispose();
    }
}
