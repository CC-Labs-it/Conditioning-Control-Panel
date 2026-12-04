using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using ConditioningControlPanel.Services.Super.Draw;
using ConditioningControlPanel.SuperCore;
using SkiaSharp;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>ccp-bugs #1814: the Whirlpool works its Loom spiral out near the size it shows at,
/// split over cores, and caps the size on a PC that cannot keep up. Set CCP_LOOM_BENCH to a file
/// path to write frame times for 1, 4 and all cores.</summary>
public sealed class LoomSpiralSizeTests
{
    private static LoomSpec Busy()
    {
        // Two weaves, glow, pulse and wobble: every branch of the per-pixel maths.
        var q = LoomSpec.Random(new Random(5));
        q.Layer2On = true; q.Glow = 0.4; q.PulseAmp = 0.1; q.WobAmp = 0.15;
        return q;
    }

    [Fact]
    public void Split_over_cores_the_picture_is_the_same_bytes()
    {
        var a = new LoomSpiral(200, 1);
        var b = new LoomSpiral(200, 4);
        var fade = WhirlpoolDraw.MakeRimFade(200);
        var from = Busy(); var to = LoomSpec.Random(new Random(9));
        var pa = new byte[200 * 200 * 4]; var pb = new byte[pa.Length];
        foreach (var x in new[] { a, b }) { x.Clear(); x.Add(from, 1.1, 0.3, 0.6); x.Add(to, 1.1, 0.3, 0.4); }
        a.CopyToBgra(pa, fade); b.CopyToBgra(pb, fade);
        Assert.Equal(pa, pb);
        Assert.Contains(pa, v => v != 0);
    }

    [Fact]
    public void The_one_pass_copy_matches_copy_then_fade_then_swap()
    {
        var pic = new LoomSpiral(120, 3);
        pic.Add(Busy(), 0.7, 0.1, 1);
        var fade = WhirlpoolDraw.MakeRimFade(120);
        var old = new byte[120 * 120 * 4];
        pic.CopyTo(old);
        for (int q = 0, c = 0; q < old.Length; q += 4, c++)
        {
            int f = fade[c];
            if (f != 255)
                for (int i = 0; i < 4; i++) old[q + i] = (byte)(old[q + i] * f / 255);
            (old[q], old[q + 2]) = (old[q + 2], old[q]);
        }
        var now = new byte[old.Length];
        pic.CopyToBgra(now, fade);
        Assert.Equal(old, now);
    }

    [Fact]
    public void The_size_follows_the_pool_on_screen_under_the_cap()
    {
        var s = new LoomSizer(24);
        Assert.Equal(1280, s.Cap);
        Assert.Equal(320, s.Pick(200));
        Assert.Equal(640, s.Pick(600));
        Assert.Equal(1280, s.Pick(1210));
        Assert.Equal(1280, s.Pick(2722));             // a 4K pool at 150%: the cap, not 2722
        Assert.Equal(960, new LoomSizer(8).Cap);           // eight cores start at 960
        Assert.Equal(640, new LoomSizer(4).Cap);           // four at 640 (measured: 960 on 4 cores is 19 ms)
    }

    [Fact]
    public void It_grows_at_once_and_shrinks_only_after_a_second_of_asking()
    {
        var s = new LoomSizer(24);
        Assert.Equal(960, s.Pick(900));
        for (int i = 0; i < LoomSizer.LowToShrink - 1; i++) Assert.Equal(960, s.Pick(300));
        Assert.Equal(960, s.Pick(900));               // a bigger ask resets the count
        for (int i = 0; i < LoomSizer.LowToShrink - 1; i++) s.Pick(300);
        Assert.Equal(320, s.Pick(300));
    }

    [Fact]
    public void A_PC_that_keeps_going_over_the_budget_gets_a_lower_cap_for_good()
    {
        var s = new LoomSizer(24);
        s.Pick(1300);
        s.Note(LoomSizer.BudgetMs * 3);               // one slow frame is not a weak PC
        s.Note(1);
        s.Note(LoomSizer.BudgetMs * 3); s.Note(LoomSizer.BudgetMs * 3);
        Assert.Equal(1280, s.Size);
        s.Note(LoomSizer.BudgetMs * 3);
        Assert.Equal(960, s.Size); Assert.Equal(960, s.Cap);
        Assert.Equal(960, s.Pick(1300));              // and it does not climb back
        for (int i = 0; i < LoomSizer.OverToDrop * 3; i++) s.Note(999);
        Assert.Equal(320, s.Cap);                     // never below the smallest step
    }

    [Fact]
    public void The_whirlpool_draws_its_spiral_at_the_size_it_shows()
    {
        var pool = new Whirlpool();
        for (int i = 0; i < 600; i++) pool.Step(1 / 30.0, 0, 0, 0, 1, 1440, false);
        using var bmp = new SKBitmap(new SKImageInfo(64, 64, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bmp);
        using var draw = new WhirlpoolDraw();
        draw.Draw(canvas, pool, 1, Busy());
        Assert.InRange(2 * pool.Radius, 1100, 1300);
        Assert.Equal(Math.Min(1280, draw.Sizer.Cap), draw.Sizer.Size);
        // The same pool drawn shrunk to a 300 px preview asks for the smallest step.
        using var small = new WhirlpoolDraw();
        canvas.Scale(0.25f);
        small.Draw(canvas, pool, 1, Busy());
        Assert.Equal(320, small.Sizer.Size);
    }

    [Fact]
    public void Bench_frame_times()
    {
        var path = Environment.GetEnvironmentVariable("CCP_LOOM_BENCH");
        if (string.IsNullOrEmpty(path)) return;
        var sb = new StringBuilder();
        sb.AppendLine($"cores {Environment.ProcessorCount}; median of 40 pictures (ms), one spiral / a melt of two; build {(Debugger.IsAttached ? "debugger" : "no debugger")}");
        var from = Busy(); var to = LoomSpec.Random(new Random(9));
        foreach (int threads in new[] { 1, 4, LoomSizer.Threads })
            foreach (int size in LoomSizer.Steps)
            {
                var sw = Stopwatch.StartNew();
                var pic = new LoomSpiral(size, threads);
                double build = sw.Elapsed.TotalMilliseconds;
                var px = new byte[size * size * 4]; var fade = WhirlpoolDraw.MakeRimFade(size);
                double One(bool melt, double turn)
                {
                    var t = Stopwatch.StartNew();
                    pic.Clear(); pic.Add(from, turn, 0.2, melt ? 0.5 : 1); if (melt) pic.Add(to, turn, 0.2, 0.5);
                    pic.CopyToBgra(px, fade);
                    return t.Elapsed.TotalMilliseconds;
                }
                double Median(bool melt)
                {
                    One(melt, 0); One(melt, 0.1);
                    var v = new double[40];
                    for (int i = 0; i < v.Length; i++) v[i] = One(melt, 0.05 * i);
                    Array.Sort(v); return v[v.Length / 2];
                }
                // The stretch onto a screen-sized canvas, as the compositor draws it.
                using var bmp = new SKBitmap(new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul));
                using var target = new SKBitmap(new SKImageInfo(1400, 1400, SKColorType.Bgra8888, SKAlphaType.Premul));
                using var canvas = new SKCanvas(target);
                using var paint = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.Low };
                var st = new double[20];
                for (int i = 0; i < st.Length; i++)
                {
                    var t = Stopwatch.StartNew();
                    canvas.DrawBitmap(bmp, new SKRect(95, 95, 1305, 1305), paint); canvas.Flush();
                    st[i] = t.Elapsed.TotalMilliseconds;
                }
                Array.Sort(st);
                sb.AppendLine($"threads {threads,2} size {size,4}: one {Median(false),6:F1}  melt {Median(true),6:F1}  stretch to 1210 px {st[10],5:F1}  build {build,6:F1}");
            }
        File.WriteAllText(path, sb.ToString());
    }
}
