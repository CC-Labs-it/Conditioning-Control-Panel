using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Avalonia;
using ConditioningControlPanel.Services;
using Microsoft.Win32.SafeHandles;

namespace ConditioningControlPanel.Avalonia.Views.Overlays;

internal readonly record struct MacDisplay(uint Id, double X, double Y, double Width, double Height, bool Primary, bool Mirrored = false);
internal interface IMacDisplayStream : IDisposable
{
    int Status => 1;
    int Copy(byte[] output, int length);
}

internal interface IMacDisplayCapture
{
    bool Allowed { get; }
    IEnumerable<MacDisplay> Displays();
    IMacDisplayStream? Start(uint display, int width, int height, int excludingProcess);
}

internal sealed class MacDesktopFrameSource : IDesktopFrameSource, IDisposable
{
    private sealed class Target(double scale, bool primary)
    {
        internal readonly double Scale = scale;
        internal readonly bool Primary = primary;
        internal IMacDisplayStream? Stream;
        internal int Width, Height;
        internal uint Display;
    }

    private sealed class PrivatePool : ArrayPool<byte>
    {
        public override byte[] Rent(int minimumLength) => Shared.Rent(minimumLength);
        public override void Return(byte[] array, bool clearArray = false) => Shared.Return(array, clearArray: true);
    }

    private static readonly PrivatePool Frames = new();
    private readonly IMacDisplayCapture _capture;
    private readonly object _gate = new();
    private readonly Dictionary<PixelRect, Target> _targets = new();
    private volatile bool _usable;
    public string Name => "ScreenCaptureKit";
    public bool Usable => _usable;
    internal bool Allowed => _usable && _capture.Allowed;

    internal static bool Eligible =>
        OperatingSystem.IsMacOSVersionAtLeast(15) && RuntimeInformation.ProcessArchitecture == Architecture.Arm64 &&
        !SandboxNet.Active && Environment.GetEnvironmentVariable("CCP_USERDATA_DIR") is null &&
        Environment.GetEnvironmentVariable("CI") is null && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") is null;

    internal static MacDesktopFrameSource? Create() => Eligible ? new MacDesktopFrameSource(new Native()) : null;
    internal static bool StillAuthorized() => Eligible && new Native().Allowed;

    internal MacDesktopFrameSource(IMacDisplayCapture capture)
    {
        _capture = capture;
        _usable = capture.Allowed;
    }

    // Only the existing monitor selection is eligible. No images are taken on this path.
    internal void SetTargets(IEnumerable<(PixelRect Bounds, double Scaling, bool IsPrimary)> targets)
    {
        lock (_gate)
        {
            StopCapture();
            if (!_usable) return;
            foreach (var t in targets)
                if (!_targets.TryAdd(t.Bounds, new Target(t.Scaling, t.IsPrimary)))
                {
                    _targets.Clear();
                    _usable = false;
                    return;
                }
        }
    }

    // Quartz bounds are in desktop points. Account for Retina scaling without guessing
    // the nearest monitor, and decline a mirrored or otherwise ambiguous match.
    internal static uint Match(IEnumerable<MacDisplay> displays, PixelRect bounds, double scale, bool primary)
    {
        if (!double.IsFinite(scale) || scale <= 0 || bounds.Width <= 0 || bounds.Height <= 0) return 0;
        uint match = 0;
        foreach (var d in displays)
        {
            bool Same(double factor) => Math.Round(d.Width * factor) == bounds.Width &&
                Math.Round(d.Height * factor) == bounds.Height &&
                ((Math.Round(d.X * factor) == bounds.X && Math.Round(d.Y * factor) == bounds.Y) ||
                 (d.X == bounds.X && d.Y == bounds.Y));
            if (!Same(1) && !Same(scale)) continue;
            // A second geometry match is ambiguous even if the primary flags differ.
            if (match != 0 || d.Mirrored || d.Id == 0 || d.Primary != primary) return 0;
            match = d.Id;
        }
        return match;
    }

    internal IEnumerable<MacDisplay> DisplayLayout() => _capture.Displays();

    public BrainDrainCapturePump.Frame? Capture(PixelRect monitor, int downscale) => Capture(monitor, downscale, 0);

    internal BrainDrainCapturePump.Frame? Capture(PixelRect monitor, int downscale, uint expected)
    {
        var (w, h) = DesktopFrameRules.SmallSize(monitor.Width, monitor.Height, downscale);
        if (monitor.Width <= 0 || monitor.Height <= 0 || (long)w * h > 16_777_216) return null;
        Target target;
        lock (_gate)
        {
            if (!_usable || !_targets.TryGetValue(monitor, out var selected)) return null;
            target = selected;
        }

        // A stopped pump can still be returning from native work. Never publish its
        // frame or let a late failure tear down a newly selected session.
        bool Current() => _targets.TryGetValue(monitor, out var active) && ReferenceEquals(active, target);
        try
        {
            lock (target)
            {
                // An existing stream can still hold its last frame after a grant is withdrawn.
                if (!Allowed) throw new InvalidOperationException();
                var display = Match(_capture.Displays(), monitor, target.Scale, target.Primary);
                if (display == 0 || (expected != 0 && display != expected) ||
                    (target.Display != 0 && target.Display != display))
                    throw new InvalidOperationException();
                if (target.Stream == null || target.Width != w || target.Height != h)
                {
                    lock (_gate)
                    {
                        if (!Current()) return null;
                        var next = _capture.Start(display, w, h, Environment.ProcessId) ?? throw new InvalidOperationException();
                        target.Display = display;
                        target.Stream?.Dispose();
                        (target.Stream, target.Width, target.Height) = (next, w, h);
                    }
                }
                // An OCR request can be a full Retina frame. Don't rent and clear
                // that many bytes for each poll while the first sample is pending.
                int status = target.Stream.Status;
                if (status < 0) throw new InvalidOperationException();
                if (status == 0) return null;
                int size = w * h * 4;
                var pixels = Frames.Rent(size);
                try
                {
                    int result = target.Stream.Copy(pixels, size);
                    if (result < 0 || !Allowed) throw new InvalidOperationException();
                    if (result == 0) return null;
                    for (int i = 3; i < size; i += 4) pixels[i] = 255;
                    // Recheck identity after the native copy, including same-size swaps and mirroring.
                    if (Match(_capture.Displays(), monitor, target.Scale, target.Primary) != display || !Allowed)
                        throw new InvalidOperationException();
                    lock (_gate) { if (!Current()) return null; }
                    var frame = new BrainDrainCapturePump.Frame(w, h, pixels, Frames);
                    pixels = null!;
                    return frame;
                }
                finally { if (pixels != null) Frames.Return(pixels); }
            }
        }
        catch
        {
            lock (_gate)
            {
                if (Current()) { _usable = false; StopCapture(); }
            }
            return null;
        }
    }

    public void StopCapture()
    {
        lock (_gate)
        {
            foreach (var target in _targets.Values) target.Stream?.Dispose();
            _targets.Clear();
        }
    }

    public void Dispose() { _usable = false; StopCapture(); }

    // CoreGraphics supplies topology only. ScreenCaptureKit is the only pixel source.
    private sealed class Native : IMacDisplayCapture
    {
        private const string Library = "libCCPDesktopCapture.dylib";
        private const string Quartz = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
        [StructLayout(LayoutKind.Sequential)] private struct Bounds { public double X, Y, Width, Height; }
        [DllImport(Quartz)] private static extern int CGGetActiveDisplayList(uint capacity, [Out] uint[] ids, out uint count);
        [DllImport(Quartz)] private static extern Bounds CGDisplayBounds(uint id);
        [DllImport(Quartz)] private static extern uint CGDisplayIsMain(uint id);
        [DllImport(Quartz)] private static extern uint CGDisplayIsInMirrorSet(uint id);
        [DllImport(Library)] private static extern int ccp_desktop_allowed();
        [DllImport(Library)] private static extern IntPtr ccp_desktop_start(uint display, int width, int height, int excludingProcess);
        [DllImport(Library)] private static extern int ccp_desktop_status(Stream stream);
        [DllImport(Library)] private static extern int ccp_desktop_copy(Stream stream, [Out] byte[] pixels, int length);
        [DllImport(Library)] private static extern void ccp_desktop_stop(IntPtr handle);

        public bool Allowed => ccp_desktop_allowed() == 1;
        public IEnumerable<MacDisplay> Displays()
        {
            var ids = new uint[64];
            if (CGGetActiveDisplayList((uint)ids.Length, ids, out uint count) != 0 || count >= ids.Length) yield break;
            for (int i = 0; i < count; i++)
            {
                var b = CGDisplayBounds(ids[i]);
                yield return new MacDisplay(ids[i], b.X, b.Y, b.Width, b.Height,
                    CGDisplayIsMain(ids[i]) != 0, CGDisplayIsInMirrorSet(ids[i]) != 0);
            }
        }

        public IMacDisplayStream? Start(uint display, int width, int height, int excludingProcess)
        {
            var handle = ccp_desktop_start(display, width, height, excludingProcess);
            return handle == IntPtr.Zero ? null : new Stream(handle);
        }

        // The P/Invoke holds a reference until a concurrent copy returns. The UI
        // never waits for the capture thread or for ScreenCaptureKit shutdown.
        private sealed class Stream : SafeHandleZeroOrMinusOneIsInvalid, IMacDisplayStream
        {
            internal Stream(IntPtr value) : base(true) => SetHandle(value);
            public int Status => ccp_desktop_status(this);
            public int Copy(byte[] output, int length) => ccp_desktop_copy(this, output, length);
            protected override bool ReleaseHandle() { ccp_desktop_stop(handle); return true; }
        }
    }
}
