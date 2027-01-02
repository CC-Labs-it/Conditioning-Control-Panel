using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Avalonia;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>Report physical dimensions only for one unambiguous active display.
/// CoreGraphics supplies the desktop layout without a window or a UI-thread dispatch.</summary>
internal static class MacDisplayGeometry
{
    internal readonly record struct Display(PixelRect Points, PixelSize Backing,
        double WidthMm, double HeightMm, double Rotation = 0, bool Mirrored = false);

    internal static (double Width, double Height)? Centimetres(PixelRect pixels)
    {
        if (pixels.Width <= 0 || pixels.Height <= 0 || !OperatingSystem.IsMacOSVersionAtLeast(15) ||
            RuntimeInformation.ProcessArchitecture != Architecture.Arm64) return null;

        // Never cache the answer across a resolution change, unplug or wake.
        return Match(pixels, Native.Snapshot());
    }

    internal static (double Width, double Height)? Match(PixelRect pixels, IReadOnlyList<Display>? displays)
    {
        if (pixels.Width <= 0 || pixels.Height <= 0 || displays is not { Count: > 0 }) return null;
        Display? primary = null;
        for (var i = 0; i < displays.Count; i++)
        {
            var screen = displays[i];
            var bounds = screen.Points;
            var backing = screen.Backing;
            if (bounds.Width <= 0 || bounds.Height <= 0 ||
                backing.Width < bounds.Width || backing.Height < bounds.Height ||
                (long)backing.Width * bounds.Height != (long)backing.Height * bounds.Width) return null;

            for (var j = 0; j < i; j++)
                if (Overlaps(bounds, displays[j].Points)) return null;
            if (bounds.X != 0 || bounds.Y != 0) continue;
            primary = screen;
        }
        if (primary is not { } main) return null;

        Display? match = null;
        foreach (var screen in displays)
        {
            if (!Matches(screen, main, pixels)) continue;
            // Do not break ties with list order or the first plausible physical size.
            if (match.HasValue || screen.Mirrored) return null;
            match = screen;
        }
        if (match is not { } selected) return null;

        var width = selected.WidthMm / 10;
        var height = selected.HeightMm / 10;
        var turn = Math.Abs(selected.Rotation % 180);
        if (turn != 0 && turn != 90) return null;
        // A rotated monitor can still report dimensions in its original orientation.
        var direct = MonitorCentimetres.Plausible((width, height), pixels);
        var swapped = turn == 90 && MonitorCentimetres.Plausible((height, width), pixels);
        if (!direct && !swapped) return null;
        if (!direct) return (height, width);
        if (!swapped || width == height) return (width, height);

        // Both pass for a nearly square screen. Match its longer dimension to
        // the longer pixel axis, leaving a true pixel tie to manual calibration.
        if (pixels.Width == pixels.Height) return null;
        return (pixels.Width > pixels.Height) == (width > height) ? (width, height) : (height, width);
    }

    // Touching edges are normal. Overlap in the common point space is ambiguous.
    private static bool Overlaps(PixelRect a, PixelRect b) =>
        a.X < (long)b.X + b.Width && b.X < (long)a.X + a.Width &&
        a.Y < (long)b.Y + b.Height && b.Y < (long)a.Y + a.Height;

    private static bool Matches(Display screen, Display main, PixelRect pixels)
    {
        // Quartz uses a top-left desktop in points. Also accept an exact backing
        // rectangle whose origin is in desktop points, local pixels or primary pixels.
        // On mixed scales different displays can satisfy different representations.
        var points = screen.Points;
        if (points == pixels) return true;
        if (screen.Backing.Width != pixels.Width || screen.Backing.Height != pixels.Height) return false;
        return points.Position == pixels.Position || OriginAtScale(screen) || OriginAtScale(main);

        bool OriginAtScale(Display source) =>
            (long)points.X * source.Backing.Width == (long)pixels.X * source.Points.Width &&
            (long)points.Y * source.Backing.Height == (long)pixels.Y * source.Points.Height;
    }

    internal static PixelSize? OrientedBacking(PixelRect points, PixelSize mode, PixelSize backing, double rotation)
    {
        if (mode.Width == points.Width && mode.Height == points.Height) return backing;
        if (Math.Abs(rotation % 180) == 90 && mode.Width == points.Height && mode.Height == points.Width)
            return new PixelSize(backing.Height, backing.Width);
        return null;
    }

    private static class Native
    {
        private const string Graphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
        private const int Capacity = 64;

        [StructLayout(LayoutKind.Sequential)]
        private readonly record struct Frame(double X, double Y, double Width, double Height);
        [StructLayout(LayoutKind.Sequential)]
        private readonly record struct Size(double Width, double Height);

        [DllImport(Graphics)] private static extern int CGGetActiveDisplayList(uint capacity, [Out] uint[] ids, out uint count);
        [DllImport(Graphics)] private static extern Frame CGDisplayBounds(uint display);
        [DllImport(Graphics)] private static extern Size CGDisplayScreenSize(uint display);
        [DllImport(Graphics)] private static extern double CGDisplayRotation(uint display);
        [DllImport(Graphics)] private static extern uint CGDisplayIsInMirrorSet(uint display);
        [DllImport(Graphics)] private static extern nint CGDisplayCopyDisplayMode(uint display);
        [DllImport(Graphics)] private static extern nuint CGDisplayModeGetWidth(nint mode);
        [DllImport(Graphics)] private static extern nuint CGDisplayModeGetHeight(nint mode);
        [DllImport(Graphics)] private static extern nuint CGDisplayModeGetPixelWidth(nint mode);
        [DllImport(Graphics)] private static extern nuint CGDisplayModeGetPixelHeight(nint mode);
        [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
        private static extern void CFRelease(nint value);

        internal static Display[]? Snapshot()
        {
            var ids = new uint[Capacity];
            if (CGGetActiveDisplayList(Capacity, ids, out var count) != 0 || count == 0 || count >= Capacity)
                return null;

            var views = new Display[count];
            for (var i = 0; i < views.Length; i++)
            {
                if (ids[i] == 0 || Read(ids[i]) is not { } view) return null;
                views[i] = view;
            }

            // Reject a truncated list or a hotplug during enumeration, without polling.
            var current = new uint[Capacity];
            if (CGGetActiveDisplayList(Capacity, current, out var end) != 0 || end != count ||
                !ids.AsSpan(0, views.Length).SequenceEqual(current.AsSpan(0, views.Length))) return null;
            return views;
        }

        private static Display? Read(uint id)
        {
            var rect = CGDisplayBounds(id);
            if (!Integral(rect.X) || !Integral(rect.Y) || !Integral(rect.Width) || !Integral(rect.Height)) return null;
            var points = new PixelRect((int)rect.X, (int)rect.Y, (int)rect.Width, (int)rect.Height);
            var mode = CGDisplayCopyDisplayMode(id);
            if (mode == 0) return null;
            try
            {
                var logical = new PixelSize(checked((int)CGDisplayModeGetWidth(mode)), checked((int)CGDisplayModeGetHeight(mode)));
                var actual = new PixelSize(checked((int)CGDisplayModeGetPixelWidth(mode)), checked((int)CGDisplayModeGetPixelHeight(mode)));
                var rotation = CGDisplayRotation(id);
                if (OrientedBacking(points, logical, actual, rotation) is not { } backing) return null;
                var mm = CGDisplayScreenSize(id);
                return new Display(points, backing, mm.Width, mm.Height, rotation, CGDisplayIsInMirrorSet(id) != 0);
            }
            finally { CFRelease(mode); }
        }

        private static bool Integral(double value) =>
            value >= int.MinValue && value <= int.MaxValue && value == Math.Truncate(value);
    }
}
