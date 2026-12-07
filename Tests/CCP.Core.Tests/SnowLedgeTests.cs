using System;
using System.Linq;
using ConditioningControlPanel.Services.Season;
using SkiaSharp;
using Xunit;

namespace CCP.Core.Tests;

public sealed class SnowLedgeTests
{
    [Fact]
    public void Create_And_MaxHeightFor_SeedDeterminism_ArrivalMix_And_BuildSecs()
    {
        Assert.Equal(8f, SnowLedge.MaxHeightFor(0f));
        Assert.Equal(21f, SnowLedge.MaxHeightFor(200f), 3);
        Assert.Equal(32f, SnowLedge.MaxHeightFor(1000f));

        var a = SnowLedge.Create(20f, 260f, 80f, 50f, seed: 4242);
        var b = SnowLedge.Create(20f, 260f, 80f, 50f, seed: 4242);
        Assert.True(a.Clip.IsEmpty);
        Assert.Equal(a.Family, b.Family);
        Assert.Equal(a.Side, b.Side);
        Assert.True(a.Side is -1 or 1);
        Assert.InRange(a.Family, (byte)0, SnowLedge.Cornice);
        Assert.Equal(a.H, b.H);
        Assert.Equal(a.Drips, b.Drips);
        Assert.Equal(a.Glints, b.Glints);

        int full = 0, half = 0, dust = 0;
        for (int i = 0; i < 200; i++)
        {
            var l = SnowLedge.Create(10f + i * 3f, 250f + i * 3f, 40f, 60f, seed: 1000 + i * 7919);
            Assert.InRange(l.BuildSecs, 40f, 90f);
            float cov = l.Coverage();
            if (cov >= 0.9f) full++;
            else if (cov is >= 0.35f and <= 0.65f) half++;
            else if (cov <= 0.3f) dust++;
        }
        Assert.InRange(full, 75, 125);
        Assert.InRange(half, 25, 75);
        Assert.InRange(dust, 25, 75);
    }

    [Fact]
    public void Place_KeepsCellsWithinQuarterWidth_And_ResamplesBeyondKeepingSeedDecor()
    {
        var l = SnowLedge.Create(10f, 210f, 50f, 40f, seed: 777);
        int n0 = l.N, v0 = l.Version;
        var drips0 = l.Drips.ToArray();
        var glints0 = l.Glints.ToArray();

        l.Place(30f, 270f, 60f, 45f); // width 240 (+20 percent)
        Assert.Equal(n0, l.N);
        Assert.Equal(v0, l.Version);
        Assert.Equal(drips0, l.Drips);
        Assert.Equal(glints0, l.Glints);

        l.Place(30f, 350f, 60f, 45f); // width 320 (+60 percent)
        Assert.True(l.N > n0);
        Assert.True(l.Version > v0);
        Assert.True(l.Urgent);
        Assert.Equal(l.N, l.H.Length);
        Assert.Equal(l.N, l.T.Length);
        Assert.Equal(l.N, l.TBase.Length);

        var fresh = SnowLedge.Create(30f, 350f, 60f, 45f, seed: 777);
        Assert.Equal(fresh.Drips, l.Drips);
        Assert.Equal(fresh.Glints, l.Glints);
    }

    [Fact]
    public void SetGround_ComputesSlopeHold_SwapPending_And_WidenedWordDusting()
    {
        var l = SnowLedge.Create(0f, 240f, 100f, 80f, seed: 123);
        int n = l.N;
        var ground = new float[n];
        for (int i = 0; i < n; i++)
        {
            if (i < 10) ground[i] = float.NaN;
            else if (i < 22) ground[i] = 20f - (i - 10) * 1.5f; // steep ramp
            else ground[i] = 2f;                                // flat top
        }

        Assert.Equal(0.18f, SnowLedge.OnWords);
        Assert.Null(SnowLedge.HoldScale(ground));
        var wordScale = new float[n];
        Array.Fill(wordScale, 1f);
        for (int i = 45; i <= 50; i++) wordScale[i] = SnowLedge.OnWords;
        SnowLedge.SetHoldScale(ground, wordScale);
        Assert.Same(wordScale, SnowLedge.HoldScale(ground));

        l.SetGround(ground, 80f);
        Assert.True(l.SwapPending);
        Assert.Same(ground, l.GroundSrc);
        Assert.True(float.IsNaN(l.G(3)));
        Assert.Equal(0f, l.Hold(3));
        Assert.Equal(0f, l.H[3]);
        Assert.True(l.Hold(15) < 0.25f); // steep slope sheds snow
        Assert.Equal(2f, l.G(30), 2);
        Assert.Equal(1f, l.Hold(30), 3);

        // word dusting widens by one column on each side
        Assert.Equal(1f, l.Hold(43), 3);
        Assert.Equal(SnowLedge.OnWords, l.Hold(44), 3);
        Assert.Equal(SnowLedge.OnWords, l.Hold(47), 3);
        Assert.Equal(SnowLedge.OnWords, l.Hold(51), 3);
        Assert.Equal(1f, l.Hold(52), 3);
    }

    [Fact]
    public void Grow_Coverage_And_SnapshotRestore_PreserveRestoredThroughSetGround()
    {
        var l = SnowLedge.Create(0f, 200f, 50f, 60f, seed: 321);
        Array.Clear(l.H);
        Assert.Equal(0f, l.Coverage(), 3);

        int v0 = l.Version;
        l.Grow(l.BuildSecs * 0.5f);
        Assert.InRange(l.Coverage(), 0.45f, 0.55f);
        Assert.True(l.Version > v0);

        l.Grow(l.BuildSecs);
        Assert.Equal(1f, l.Coverage(), 3);

        var snap = l.Snapshot();
        snap[0] = 999f;
        Assert.NotEqual(999f, l.H[0]);

        var restored = SnowLedge.Create(0f, 200f, 50f, 60f, seed: 321);
        var saved = new float[restored.N];
        Array.Fill(saved, 4f);
        restored.Restore(new float[restored.N + 1]); // wrong length ignored
        Assert.False(restored.Restored);

        restored.Restore(saved);
        Assert.True(restored.Restored);
        Assert.Equal(4f, restored.H[5], 3);

        // half hold on flat ground: restored height below hold * MaxH is preserved, not multiplied by hold
        var g = new float[restored.N];
        var halfHold = new float[restored.N];
        Array.Fill(halfHold, 0.5f);
        SnowLedge.SetHoldScale(g, halfHold);

        var unRestored = SnowLedge.Create(0f, 200f, 50f, 60f, seed: 321);
        Array.Copy(saved, unRestored.H, unRestored.N);
        unRestored.SetGround(g, 60f);
        restored.SetGround(g, 60f);

        Assert.Equal(2f, unRestored.H[5], 3);
        Assert.Equal(4f, restored.H[5], 3);
    }

    [Fact]
    public void Knock_FullAndLocal_RespectsCoreRampAndUntouchedExterior()
    {
        var l = SnowLedge.Create(0f, 240f, 40f, 40f, seed: 99);
        Array.Fill(l.H, 10f);
        var takes = new float[l.N];

        float total = l.Knock(0.5f, takes);
        Assert.Equal(l.N * 5f, total, 2);
        Assert.All(l.H, h => Assert.Equal(5f, h, 3));
        Assert.All(takes, t => Assert.Equal(5f, t, 3));

        Array.Fill(l.H, 10f);
        Array.Clear(takes);
        l.Knock(0.8f, takes, cx: 120f, halfWidth: 40f);

        int core = l.CellAt(120f);
        int edge70 = l.CellAt(146f);  // d = 26 / 40 = 0.65 <= 0.7
        int ramp = l.CellAt(154f);    // d = 34 / 40 = 0.85 in (0.7, 1)
        int outside = l.CellAt(170f); // d = 50 / 40 > 1

        Assert.Equal(2f, l.H[core], 3);
        Assert.Equal(2f, l.H[edge70], 3);
        Assert.InRange(l.H[ramp], 2.5f, 9.5f);
        Assert.Equal(10f, l.H[outside], 3);
        Assert.Equal(0f, takes[outside], 3);
    }

    [Fact]
    public void Deposit_And_Relax_BoundByHold_And_NeverSlumpIntoEmptyGround()
    {
        var l = SnowLedge.Create(0f, 120f, 40f, 40f, seed: 55);
        Array.Clear(l.H);
        int mid = l.N / 2;

        l.Deposit(mid, 2f);
        Assert.True(l.H[mid] > l.H[mid - 1] && l.H[mid - 1] > l.H[mid - 2] && l.H[mid - 2] > 0f);
        Assert.Equal(l.H[mid - 1], l.H[mid + 1], 4);
        Assert.Equal(0f, l.H[mid - 3]);
        Assert.Equal(0f, l.H[mid + 3]);

        for (int k = 0; k < 200; k++) l.Deposit(mid, 5f);
        Assert.True(l.H[mid] <= l.MaxH + 1e-4f);

        // Relax slumps tall spike sideways while conserving mass
        Array.Clear(l.H);
        l.H[mid] = 10f;
        float massBefore = l.H.Sum();
        int vBefore = l.Version;
        l.Relax();
        Assert.True(l.H[mid] < 10f && l.H[mid - 1] > 0f && l.H[mid + 1] > 0f);
        Assert.Equal(massBefore, l.H.Sum(), 3);
        Assert.True(l.Version > vBefore);

        // Relax never slumps into a Hold <= 0 cell
        var g = new float[l.N];
        g[mid + 1] = float.NaN;
        l.SetGround(g, 40f);
        Array.Clear(l.H);
        l.H[mid] = 10f;
        l.Relax();
        Assert.Equal(0f, l.H[mid + 1]);
    }

    [Fact]
    public void GeometryQueries_Mean_And_CapDisposal()
    {
        var l = SnowLedge.Create(50f, 170f, 100f, 40f, seed: 11);
        Assert.Equal(-1, l.CellAt(49f));
        Assert.Equal(-1, l.CellAt(171f));
        Assert.Equal(0, l.CellAt(50f));
        Assert.Equal(l.N - 1, l.CellAt(170f));
        Assert.Equal(100f, l.SurfaceY(10f));

        Array.Fill(l.H, 6f);
        Assert.Equal(6f, l.Mean(), 3);
        int c = l.CellAt(110f);
        Assert.Equal(94f, l.TopAt(c), 3);
        Assert.Equal(l.TopAt(c), l.SurfaceY(110f), 3);

        using var s1 = SKSurface.Create(new SKImageInfo(8, 8, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var s2 = SKSurface.Create(new SKImageInfo(8, 8, SKColorType.Bgra8888, SKAlphaType.Premul));
        l.Cap = s1.Snapshot();
        l.CapOld = s2.Snapshot();
        l.CapVersion = 7;

        l.DisposeOld();
        Assert.Null(l.CapOld);
        Assert.NotNull(l.Cap);

        l.CapOld = s2.Snapshot();
        l.DisposeCap();
        Assert.Null(l.Cap);
        Assert.Null(l.CapOld);
        Assert.Equal(-1, l.CapVersion);
    }
}
