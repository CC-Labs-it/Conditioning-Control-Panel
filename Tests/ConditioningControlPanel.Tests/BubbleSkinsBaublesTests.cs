using System;
using System.Linq;
using ConditioningControlPanel.BubbleCore;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>The Baubles skin (lane DRESS; a free pick on the Bubbles page since owner 2026-12-01): drawn, never a shop
/// skin, a capped deterministic burst that stays in the glass, still under Off motion, no sparkles under Gentle, and the
/// plain soap pop.</summary>
public class BubbleSkinsBaublesTests
{
    private const string B = BubbleSkinIds.Baubles;

    [Fact]
    public void Baubles_is_drawn_owns_its_body_and_is_no_shop_skin()
    {
        Assert.True(BubbleSkinIds.IsDrawn(B));
        Assert.Equal(B, BubbleSkinChoice.Resolve(" Baubles "));
        Assert.DoesNotContain(B, BubbleSkinIds.All);
        Assert.True(BubbleSkins.OwnsBody(B));
        Assert.InRange(BubbleSkins.PreBurst(B, false), .05, .2);
        Assert.True(BubbleSkins.PreBurst(B, true) >= .3);
        Assert.False(BubbleSkinSounds.HasOwnPop(B));                              // owner 2026-12-01: the normal pop
        Assert.Equal(BubbleSkinSounds.SoapPops, BubbleSkinSounds.PopClips(B));
    }

    [Fact]
    public void The_season_no_longer_swaps_the_soap_bubble()
    {
        var keep = BubbleSkinChoice.Worn;
        try
        {
            BubbleSkinChoice.Worn = () => null;
            Assert.Equal(BubbleSkinIds.Soap, BubbleSkinChoice.Current());
            BubbleSkinChoice.Worn = () => B;
            Assert.Equal(B, BubbleSkinChoice.Current());
        }
        finally { BubbleSkinChoice.Worn = keep; }
        var root = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !System.IO.Directory.Exists(System.IO.Path.Combine(root.FullName, "ConditioningControlPanel", "Resources"))) root = root.Parent;
        Assert.NotNull(root);
        var svc = System.IO.File.ReadAllText(System.IO.Path.Combine(root!.FullName, "ConditioningControlPanel", "Services", "BubbleService.cs"));
        Assert.DoesNotContain("SeasonSkin", svc);
        Assert.DoesNotContain("BubbleSkinChoice.ForNewBubble", svc);
    }

    [Fact]
    public void The_ornament_sways_glints_and_holds_still_under_off()
    {
        foreach (var seed in new[] { 1, 7, 99, 12345 })
        {
            Assert.Contains(BubbleSkins.BaubleColor(seed), BubbleSkins.BaublePalette);
            Assert.InRange(BubbleSkins.BaubleSway(seed, 3.3, 1), -.121, .121);
            Assert.Equal(BubbleSkins.BaubleSway(seed, .1, 0), BubbleSkins.BaubleSway(seed, 50, 0));
        }
        Assert.Equal(5, Enumerable.Range(0, 400).Select(BubbleSkins.BaubleColor).Distinct().Count());

        var prims = new SkinPrim[BubbleSkins.MaxInterior];
        foreach (var r in new[] { 8.0, 60, 400 })
            for (double t = 0; t < 8; t += .37)
            {
                int n = BubbleSkins.Interior(B, 5, t, 1, r, prims);
                Assert.Equal(1 + BubbleSkins.BaubleSpecks, n);
                Assert.Equal(SkinPrimKind.Glint, prims[0].Kind);
                for (int i = 0; i < n; i++)
                    Assert.True(Math.Sqrt(prims[i].X * prims[i].X + prims[i].Y * prims[i].Y) + prims[i].R <= 1.0, $"r={r} t={t} i={i}");
            }
        BubbleSkins.Interior(B, 5, 9, 0, 60, prims);
        Assert.Equal(0, prims[0].R);   // no twinkle under Off motion
    }

    [Fact]
    public void The_pop_is_a_capped_deterministic_glass_burst_and_gentle_drops_the_sparkles()
    {
        var a = new SkinParticle[BubbleSkins.BurstCapacity];
        var b = new SkinParticle[BubbleSkins.BurstCapacity];
        foreach (var r in new[] { 8.0, 27, 60, 140, 400 })
            foreach (var seed in new[] { 3, 11, 42 })
            {
                int n = BubbleSkins.Burst(B, seed, r, 1, a);
                Assert.InRange(n, 1, BubbleSkins.BurstCapacity);
                Assert.Equal(n, BubbleSkins.Burst(B, seed, r, 1, b));
                for (int i = 0; i < n; i++)
                {
                    Assert.Equal(a[i], b[i]);
                    Assert.True(Math.Sqrt(a[i].X * a[i].X + a[i].Y * a[i].Y) <= 1.0);
                    Assert.False(BubbleSkins.At(a[i], a[i].Life + .01).Alive);
                }
                Assert.Contains(a.Take(n), p => p.Kind == SkinParticleKind.Star);
                int g = BubbleSkins.Burst(B, seed, r, 1, b, gentle: true);
                Assert.DoesNotContain(b.Take(g), p => p.Kind == SkinParticleKind.Star);
            }
        Assert.Equal(0, BubbleSkins.Burst(B, 42, 60, 0, a));
    }
}
