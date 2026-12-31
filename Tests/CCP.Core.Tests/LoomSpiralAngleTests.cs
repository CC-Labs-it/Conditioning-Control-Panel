using System;
using ConditioningControlPanel.SuperCore;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>The pool's turn grows for hours (up to about 1e6): it is reduced in double before the float
/// draw, so the arm edges stay smooth. Tau times the colour count keeps style 4's colour bands exact.</summary>
public class LoomSpiralAngleTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(4, 3)]
    public void A_huge_turn_draws_the_same_as_its_reduced_twin(int style, int colours)
    {
        var q = new LoomSpec();
        q.Layer.Style = style;
        q.Layer.Colors = new uint[] { 0xff69b4, 0x00e5ff, 0xffd94d }[..colours];
        double period = Math.PI * 2 * colours;
        double huge = 1e6 + 0.3, small = huge - Math.Floor(huge / period) * period;
        var a = new LoomSpiral(96); a.Add(q, huge, 0.2, 1);
        var b = new LoomSpiral(96); b.Add(q, small, 0.2, 1);
        Assert.True(Worst(a, b) <= 1, $"style {style}: a channel differs by {Worst(a, b)}");
    }

    // A Tau-only reduction keeps the alpha but jumps style 4's colour bands by one each time the turn passes Tau.
    [Fact]
    public void Passing_a_full_turn_never_jumps_a_colour_band()
    {
        var q = new LoomSpec();
        q.Layer.Style = 4;
        q.Layer.Colors = new uint[] { 0xff69b4, 0x00e5ff, 0xffd94d };
        var a = new LoomSpiral(96); a.Add(q, Math.PI * 2 - 1e-5, 0.2, 1);
        var b = new LoomSpiral(96); b.Add(q, Math.PI * 2 + 1e-5, 0.2, 1);
        Assert.True(Worst(a, b) <= 8, $"a channel jumps by {Worst(a, b)}");
    }

    private static int Worst(LoomSpiral a, LoomSpiral b)
    {
        byte[] pa = new byte[a.Size * a.Size * 4], pb = new byte[b.Size * b.Size * 4];
        a.CopyTo(pa); b.CopyTo(pb);
        int worst = 0;
        for (int i = 0; i < pa.Length; i++) worst = Math.Max(worst, Math.Abs(pa[i] - pb[i]));
        return worst;
    }
}
