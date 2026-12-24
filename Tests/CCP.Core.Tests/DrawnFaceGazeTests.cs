using System;
using System.Collections.Generic;
using System.Linq;
using CCP.Testing;
using ConditioningControlPanel.Services.Webcam;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>From a camera frame to the dot, on a drawn face: the standard face put somewhere in front of the camera,
/// with two light ovals and dark irises that turn towards the place looked at. No camera, nobody's picture.</summary>
public sealed class DrawnFaceGazeTests : IDisposable
{
    private const int W = 640, H = 480;
    private const double Skin = 140, White = 205, Iris = 60, Pupil = 20;
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);

    public DrawnFaceGazeTests() => GazeMemoryFile.DeleteAll();
    public void Dispose() => GazeMemoryFile.DeleteAll();

    private sealed record Face(byte[] Bgr, float[][] Points, float[] Depth, double[] Turn, double[] Place);

    private static double[] Turned(double yaw, double pitch)
    {
        double a = yaw * Math.PI / 180, b = pitch * Math.PI / 180, ca = Math.Cos(a), sa = Math.Sin(a), cb = Math.Cos(b), sb = Math.Sin(b);
        return new[] { ca, sa * sb, sa * cb, 0, cb, -sb, -sa, ca * sb, ca * cb };
    }

    private static double[] Put(double[] turn, double[] place, double x, double y, double z) => Enumerable.Range(0, 3)
        .Select(r => turn[r * 3] * x + turn[r * 3 + 1] * y + turn[r * 3 + 2] * z + place[r]).ToArray();

    /// <param name="x">The place looked at, in DIPs of the made-up screen.</param>
    private static Face Draw(double x, double y, double[] place, double yaw = 0, double pitch = 0, double light = 1)
    {
        var turn = Turned(yaw, pitch); double f = HeadPlace.FocalLength(W, H);
        var points = new float[468][]; var depth = new float[468];
        for (int i = 0; i < 468; i++)
        {
            var p = Put(turn, place, StandardFace.At(i, 0), -StandardFace.At(i, 1), -StandardFace.At(i, 2));
            points[i] = new[] { (float)(f * p[0] / p[2] + W / 2.0), (float)(f * p[1] / p[2] + H / 2.0), 0f };
            depth[i] = (float)((p[2] - place[2]) * f / place[2]);
        }
        var grey = new double[W * H];
        for (int v = 0, i = 0; v < H; v++) for (int u = 0; u < W; u++, i++) grey[i] = Skin + 12 * Math.Sin(u / 9.0) * Math.Sin(v / 7.0);
        for (int e = 0; e < 2; e++)
        {
            var m = HeadPlace.EyeMiddle(e);
            var middle = Put(turn, place, m[0], m[1], m[2]); var ball = Put(turn, place, m[0], m[1], m[2] + .92);
            double[] to = { MadeUpEyes.WidthCm / 2 - x / MadeUpEyes.Width * MadeUpEyes.WidthCm - ball[0], y / MadeUpEyes.Height * MadeUpEyes.HeightCm + 1.5 - ball[1], -ball[2] };
            double l = Math.Sqrt(to.Sum(t => t * t));
            var iris = Enumerable.Range(0, 3).Select(k => ball[k] + 1.05 * to[k] / l).ToArray();
            double cm = f / middle[2], mu = f * middle[0] / middle[2] + W / 2.0, mv = f * middle[1] / middle[2] + H / 2.0,
                   iu = f * iris[0] / iris[2] + W / 2.0, iv = f * iris[1] / iris[2] + H / 2.0;
            for (int v = Math.Max(0, (int)(mv - 2 * cm)); v < Math.Min(H, mv + 2 * cm); v++)
                for (int u = Math.Max(0, (int)(mu - 2 * cm)); u < Math.Min(W, mu + 2 * cm); u++)
                {
                    static double Inside(double by) => Math.Clamp(by + .5, 0, 1);
                    double oval = Math.Sqrt(Math.Pow((u - mu) / 1.4, 2) + Math.Pow((v - mv) / .6, 2)), eye = Inside((cm - oval) * .6);
                    if (eye <= 0) continue;
                    double far = Math.Sqrt(Math.Pow(u - iu, 2) + Math.Pow(v - iv, 2)), c = White;
                    c += (Iris - c) * Inside(.6 * cm - far); c += (Pupil - c) * Inside(.22 * cm - far);
                    grey[v * W + u] += (c - grey[v * W + u]) * eye;
                }
        }
        var bgr = new byte[W * H * 3];
        for (int i = 0; i < grey.Length; i++)
        {
            byte g = (byte)Math.Clamp(grey[i] * light * (.8 + .4 * (i % W) / W), 0, 255);   // the lamp stands on one side
            bgr[i * 3] = bgr[i * 3 + 1] = bgr[i * 3 + 2] = g;
        }
        return new Face(bgr, points, depth, turn, place);
    }

    [Theory]
    [InlineData(0, 0, 0, 5, 60)]
    [InlineData(14, -6, 8, 9, 72)]
    [InlineData(-20, 10, -9, 2, 48)]
    public void TheHead_IsFoundWhereItIs(double yaw, double pitch, double x, double y, double z)
    {
        var face = Draw(1000, 550, new[] { x, y, z }, yaw, pitch);
        var r = new Random(4);
        for (int i = 0; i < 468; i++) { face.Points[i][0] += (float)(r.NextDouble() - .5); face.Points[i][1] += (float)(r.NextDouble() - .5); }
        // A hand over one cheek: a few points are far off and must not count much.
        for (int i = 0; i < 25; i++) face.Points[r.Next(468)][0] += 40;
        var head = HeadPlace.Fit(face.Points, face.Depth, W, H);
        Assert.NotNull(head);
        for (int i = 0; i < 9; i++) Assert.InRange(Math.Abs(head.Turn[i] - face.Turn[i]), 0, .02);
        for (int i = 0; i < 3; i++) Assert.InRange(Math.Abs(head.Place[i] - face.Place[i]), 0, i == 2 ? .8 : .2);
    }

    [Fact]
    public void NoFace_IsNoHead()
    {
        var face = Draw(1000, 550, new[] { 0.0, 5, 60 });
        Assert.Null(HeadPlace.Fit(face.Points.Take(100).ToArray(), face.Depth, W, H));
        var same = Enumerable.Range(0, 468).Select(_ => new[] { 300f, 200f, 0f }).ToArray();
        Assert.Null(HeadPlace.Fit(same, new float[468], W, H));
        var broken = Enumerable.Range(0, 468).Select(_ => new[] { float.NaN, float.NaN, 0f }).ToArray();
        Assert.Null(HeadPlace.Fit(broken, new float[468], W, H));
    }

    /// <summary>Where the dark iris is in a cut, and how big: in pixels from the middle.</summary>
    private static (double X, double Y, int Size) Dark(byte[] cut)
    {
        double x = 0, y = 0; int n = 0;
        for (int i = 0; i < cut.Length; i++)
            if (cut[i] < 95) { x += i % EyePicture.Width; y += i / EyePicture.Width; n++; }
        return (x / n - (EyePicture.Width - 1) / 2.0, y / n - (EyePicture.Height - 1) / 2.0, n);
    }

    [Fact]
    public void TheEye_IsCutOutUprightAndTheSameSize_HoweverThePersonSits()
    {
        var sizes = new List<int>();
        foreach (var (place, yaw) in new[] { (new[] { 0.0, 5, 50 }, 0.0), (new[] { 6.0, 2, 70 }, 0.0), (new[] { -10.0, 9, 60 }, 12.0) })
            for (int e = 0; e < 2; e++)
            {
                // Looking at the camera, so the iris sits near the middle of the lids whichever way the head points.
                var face = Draw(MadeUpEyes.Width / 2, -1.5 / MadeUpEyes.HeightCm * MadeUpEyes.Height, place, yaw);
                var cut = EyePicture.Cut(face.Bgr, W, H, W * 3, HeadPlace.Fit(face.Points, face.Depth, W, H)!, e);
                var dark = Dark(cut);
                Assert.InRange(Math.Abs(dark.Y), 0, 4);
                Assert.InRange(Math.Abs(dark.X), 0, 11);
                sizes.Add(dark.Size);
            }
        Assert.InRange(sizes.Max() / (double)sizes.Min(), 1, 1.25);
    }

    [Fact]
    public void TheNumbersOfAnEye_HardlyKnowTheLamp_ButKnowTheLook()
    {
        float[] Row(double x, double light)
        {
            var face = Draw(x, 500, new[] { 0.0, 5, 60 }, light: light); var row = new float[EyePicture.Count];
            EyePicture.Numbers(EyePicture.Cut(face.Bgr, W, H, W * 3, HeadPlace.Fit(face.Points, face.Depth, W, H)!, 0), row);
            return row;
        }
        var bright = Row(900, 1.1);
        Assert.Equal(1, Dense.Dot(bright, bright), 2);
        Assert.InRange(Dense.Dot(bright, Row(900, .45)), .96, 1.001);
        Assert.InRange(Dense.Dot(bright, Row(1700, 1.1)), -1, .8);
        Assert.InRange(Dense.Dot(bright, Row(300, 1.1)), -1, .8);
    }

    [Fact]
    public void ACalibrationOnFrames_ThenTheDotFollows_AlsoAfterMovingAndInTheDark_AndABlinkIsLeftOut()
    {
        var gaze = new RememberedGaze(); var r = new Random(6); double t = 100;
        gaze.UseScreen(MadeUpEyes.Screen("drawn"));
        gaze.Collecting = true;
        (double X, double Y)? See(double x, double y, double[] place, double yaw = 0, double light = 1, double open = .3)
        {
            var face = Draw(x, y, place.Select(p => p + (r.NextDouble() - .5) * .3).ToArray(), yaw + (r.NextDouble() - .5) * .6, (r.NextDouble() - .5) * .6, light);
            return gaze.See(face.Bgr, W, H, W * 3, face.Points, face.Depth, open, t += 1 / 30.0);
        }
        double[] here = { 0, 6, 62 };
        var dots = new List<RememberedGaze.Taken>();
        for (int i = 0; i < 16; i++)
        {
            double x = MadeUpEyes.Width * (.05 + .3 * (i % 4)), y = MadeUpEyes.Height * (.05 + .3 * (i / 4)), from = t + .001;
            for (int k = 0; k < (i == 0 ? 8 : 6); k++) Assert.Null(See(x, y, here));
            dots.Add(gaze.Take(from, t, _ => (x, y))!);
        }
        Assert.DoesNotContain(null, dots);
        gaze.Calibrated(gaze.Judge(dots).Result);
        Assert.True(gaze.WaitUntilIdle(Long));
        Assert.True(gaze.Trusted);

        double Off(double[] place, double yaw, double light)
        {
            double sum = 0; int n = 0;
            for (int i = 0; i < 12; i++)
            {
                double x = MadeUpEyes.Width * (.1 + .8 * r.NextDouble()), y = MadeUpEyes.Height * (.1 + .8 * r.NextDouble()); (double X, double Y)? dot = null;
                for (int k = 0; k < 6; k++) dot = See(x, y, place, yaw, light);
                Assert.NotNull(dot);
                sum += Math.Sqrt(Math.Pow((dot.Value.X - x) / MadeUpEyes.Width * MadeUpEyes.WidthCm, 2) + Math.Pow((dot.Value.Y - y) / MadeUpEyes.Height * MadeUpEyes.HeightCm, 2)); n++;
            }
            return sum / n;
        }
        double still = Off(here, 0, 1), moved = Off(new[] { 5.0, 8, 68 }, 5, 1), dark = Off(here, 0, .5);
        Assert.True(still < 3 && dark < 3.5 && moved < 5, $"cm off: sitting still {still:F2}, moved {moved:F2}, in the dark {dark:F2}");

        for (int i = 0; i < 9; i++) Assert.NotNull(See(900, 1000, here, open: .21));   // a webcam on top sees the lids of some people this low when they look at the bottom of the screen
        Assert.Null(See(900, 500, here, open: .1));
        Assert.Null(See(900, 500, here));                    // lids still on their way up
        Assert.Null(See(900, 500, here));
        Assert.NotNull(See(900, 500, here));
        gaze.Forget();
    }
}
