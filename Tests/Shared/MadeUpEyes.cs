using System;
using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel.Services.Webcam;

namespace CCP.Testing;

/// <summary>Eyes that never existed, for tests of the remembering gaze dot: rows of numbers that change smoothly with
/// where they look, about as fast as real ones do, on a 70 x 39 cm screen of 2000 x 1100 DIPs. No camera and no picture
/// of anybody.</summary>
internal sealed class MadeUpEyes
{
    public const double WidthCm = 70, HeightCm = 39, Width = 2000, Height = 1100;
    /// <param name="size">1 is that big screen, .42 a small laptop's.</param>
    public static GazeScreen Screen(string key = "made up", double size = 1) => new(key, WidthCm * size, HeightCm * size, Width, Height);

    private readonly (double Side, double Up, double Shift)[] _ways = new (double, double, double)[GazeLook.Row];
    private readonly Random _noise = new(5);
    private readonly double _size;

    /// <param name="person">Another number, other eyes.</param>
    /// <param name="size">How big the screen is they look at, as <see cref="Screen"/>.</param>
    public MadeUpEyes(int person = 1, double size = 1)
    {
        _size = size;
        var r = new Random(person);
        double Bell() => Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble());
        for (int k = 0; k < _ways.Length; k++) _ways[k] = (Bell() / 18, Bell() / 13.5, r.NextDouble() * 2 * Math.PI);
    }

    /// <summary>One frame of these eyes looking at a place in DIPs.</summary>
    /// <param name="headX">The head's place sideways, cm; <paramref name="turned"/> degrees to one side.</param>
    public RememberedGaze.Shot Look(double x, double y, double at, double headX = 0, double turned = 0, (double X, double Y)? old = null)
    {
        double s = Math.Sin(turned * Math.PI / 180), c = Math.Cos(turned * Math.PI / 180);
        double[] turn = { c, 0, s, 0, 1, 0, -s, 0, c }, eyes = { headX, 10, 60 };
        // From the eyes to the place, seen from the head.
        double vx = (.5 - x / Width) * WidthCm * _size - headX, vy = y / Height * HeightCm * _size + 1.5 - 10, vz = -60;
        double a = c * vx - s * vz, b = -vy, d = -(s * vx + c * vz);
        double side = Math.Atan2(a, d) * 180 / Math.PI, up = Math.Atan2(b, Math.Sqrt(a * a + d * d)) * 180 / Math.PI;
        var numbers = new float[GazeLook.Row * (1 + GazeLook.Copies)];
        for (int copy = 0; copy <= GazeLook.Copies; copy++)
        {
            double ds = side + (_noise.NextDouble() - .5) * (copy == 0 ? .5 : 1.5), du = up + (_noise.NextDouble() - .5) * (copy == 0 ? .5 : 1.5);
            for (int e = 0; e < 2; e++)
            {
                var row = numbers.AsSpan(copy * GazeLook.Row + e * EyePicture.Count, EyePicture.Count);
                double sum = 0, squares = 0;
                for (int k = 0; k < row.Length; k++)
                {
                    var w = _ways[e * EyePicture.Count + k];
                    row[k] = (float)Math.Cos(ds * w.Side + du * w.Up + w.Shift); sum += row[k];
                }
                for (int k = 0; k < row.Length; k++) { row[k] -= (float)(sum / row.Length); squares += row[k] * row[k]; }
                for (int k = 0; k < row.Length; k++) row[k] /= (float)Math.Sqrt(squares);
            }
        }
        return new RememberedGaze.Shot(at, turn, eyes, numbers, old);
    }

    private double _now = 100;

    /// <summary>These eyes rest on a place; what comes back is that look, said to have been at <paramref name="said"/>.</summary>
    /// <param name="came">Where they were until just before. Left out: nothing is known about that.</param>
    public RememberedGaze.Taken Take(RememberedGaze gaze, double x, double y, (double X, double Y)? said = null, (double X, double Y)? old = null, (double X, double Y)? came = null)
    {
        double from = _now += 10;   // long after the last one, so its frames are gone
        if (came is { } c) for (int i = 0; i < 18; i++) gaze.Seen(Look(c.X, c.Y, from - .9 + i / 30.0));
        for (int i = 0; i < 8; i++) gaze.Seen(Look(x, y, from + i / 30.0, old: old));
        return gaze.Take(from, from + 1, _ => said ?? (x, y)) ?? throw new InvalidOperationException("no look was taken");
    }

    /// <summary>The first <paramref name="count"/> dots of a 4 x 4 calibration, on whatever screen it is about.</summary>
    public IReadOnlyList<RememberedGaze.Taken> Dots(RememberedGaze gaze, int count = 16) => Enumerable.Range(0, count)
        .Select(i => (X: .05 + .3 * (i * 7 % 16 % 4), Y: .05 + .3 * (i * 7 % 16 / 4)))
        .Select(p => Take(gaze, Width * p.X, Height * p.Y, (p.X * gaze.Screen!.Width, p.Y * gaze.Screen.Height))).ToList();

    /// <summary>Known and trusted on <paramref name="screen"/> when this returns.</summary>
    public void Teach(RememberedGaze gaze, GazeScreen? screen = null)
    {
        gaze.UseScreen(screen ?? Screen());
        gaze.Collecting = true;
        gaze.Calibrated(gaze.Judge(Dots(gaze)).Result);
        gaze.WaitUntilIdle(TimeSpan.FromSeconds(30));
        gaze.Collecting = false;
    }
}
