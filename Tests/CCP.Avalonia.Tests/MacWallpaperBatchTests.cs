using System;
using System.Collections.Generic;
using ConditioningControlPanel.Avalonia.Platform;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

// No desktop access. Queue the UI handoff explicitly so the tests can cancel
// between producing a frame and asking the native layer to copy it.
public sealed class MacWallpaperBatchTests
{
    private sealed class Fake : IMacWallpaperOutput
    {
        public bool Animations { get; set; }
        public bool Powered { get; set; }
        public int Visibility = 1, Opens, RefuseOpen, RefuseCopy;
        public List<nint> Closed = new();
        public List<SKColor> Colours = new();
        public Queue<Action> Work = new();
        public Action? OnOpen, OnVisible;
        public bool HideLeft;
        public nint Open(int x, int y, int width, int height)
        {
            OnOpen?.Invoke();
            return ++Opens == RefuseOpen ? 0 : Opens;
        }
        public int Visible(nint token)
        {
            OnVisible?.Invoke();
            return HideLeft && token == 1 ? 0 : Visibility;
        }
        public void Close(nint token) => Closed.Add(token);
        public bool Present(nint token, SKBitmap bitmap)
        {
            Colours.Add(bitmap.GetPixel(0, 0));
            return token != RefuseCopy;
        }
        public MacWallpaperBatch Start() => new(new[] { (-64, 0, 64, 32), (0, 0, 80, 48) },
            this, Work.Enqueue, action => action());
        public void Drain() { while (Work.TryDequeue(out var a)) a(); }
    }

    private static bool Paint((int X, int Y, int W, int H) area, SKBitmap frame)
    {
        Assert.Equal((area.W, area.H), (frame.Width, frame.Height));
        Assert.Equal(SKColorType.Bgra8888, frame.ColorType);
        frame.Erase(area.X == 0 ? SKColors.Blue : SKColors.Red);
        return true;
    }

    [Fact]
    public void AQueuedFrameCannotBeRewrittenByALaterTick()
    {
        var native = new Fake { Powered = true, Animations = true };
        var batch = native.Start();
        try
        {
            Assert.True(batch.Pump(true, true, Paint));
            Assert.False(batch.Pump(true, true, (_, _) => throw new InvalidOperationException()));
            Assert.Single(native.Work);
            Assert.Empty(native.Colours);
            native.Drain();
            Assert.Equal(new[] { SKColors.Red, SKColors.Blue }, native.Colours);
            Assert.True(batch.Powered && batch.Animations);
            native.Powered = false;
            native.Animations = false;
            Assert.True(batch.Pump(true, false, Paint));
            native.Drain();
            Assert.False(batch.Powered || batch.Animations);
            Assert.Equal(2, native.Colours.Count);
            Assert.True(batch.Pump(false, true, Paint));
            native.Drain();
            Assert.Equal(4, native.Colours.Count);
            Assert.Equal(2, native.Opens);
        }
        finally { batch.Retire(); }
        Assert.Equal(new nint[] { 1, 2 }, native.Closed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AStopWinsAgainstBothTheFirstAndTheNextFrame(bool first)
    {
        var native = new Fake();
        var batch = native.Start();
        if (!first)
        {
            Assert.True(batch.Pump(true, true, Paint));
            native.Drain();
        }
        Assert.True(batch.Pump(true, true, Paint));
        batch.Stop();
        Assert.Equal(first ? 0 : 2, native.Closed.Count);
        batch.Retire();
        batch.Retire();
        native.Drain();
        Assert.False(batch.Pump(true, true, Paint));
        Assert.Equal(first ? 0 : 2, native.Colours.Count);
        Assert.Equal(native.Opens, native.Closed.Count);
    }

    [Theory]
    [InlineData(2, 0, 1)]
    [InlineData(0, 2, 2)]
    public void APartialDesktopIsRemoved(int refuse, int reject, int closed)
    {
        var native = new Fake { RefuseOpen = refuse, RefuseCopy = reject };
        var batch = native.Start();
        Assert.True(batch.Pump(true, true, Paint));
        native.Drain();
        Assert.True(batch.Failed);
        Assert.Equal(closed, native.Closed.Count);
        batch.Retire();
        Assert.Equal(closed, native.Closed.Count);
    }

    [Fact]
    public void CoveredScreensSleepThenRequestANewFrameAndInvalidationClosesBoth()
    {
        var native = new Fake();
        var batch = native.Start();
        try
        {
            Assert.True(batch.Pump(true, true, Paint));
            native.Drain();
            native.Visibility = 0;
            Assert.True(batch.Pump(true, true, Paint));
            native.Drain();
            Assert.True(batch.Covered);
            Assert.Equal(2, native.Colours.Count);
            native.Visibility = 1;
            Assert.True(batch.Pump(true, true, (_, _) => throw new InvalidOperationException()));
            native.Drain();
            Assert.True(batch.NeedsRefresh);
            Assert.False(batch.Covered);
            Assert.True(batch.Pump(false, false, Paint));
            native.Drain();
            Assert.Equal(4, native.Colours.Count);
            native.Visibility = -1;
            Assert.True(batch.Pump(true, false, Paint));
            native.Drain();
            Assert.True(batch.Failed);
            Assert.Equal(2, native.Closed.Count);
        }
        finally { batch.Retire(); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AReentrantStopCannotLeakOrPresentANewToken(bool duringOpen)
    {
        var native = new Fake();
        var batch = native.Start();
        if (duringOpen) native.OnOpen = batch.Stop;
        else
        {
            Assert.True(batch.Pump(true, true, Paint));
            native.Drain();
            native.Colours.Clear();
            native.OnVisible = batch.Stop;
        }
        Assert.True(batch.Pump(true, true, Paint));
        native.Drain();
        batch.Retire();
        batch.Retire();
        Assert.Empty(native.Colours);
        Assert.Equal(duringOpen ? 1 : 2, native.Opens);
        Assert.Equal(native.Opens, native.Closed.Count);
        Assert.False(batch.Failed);
    }

    [Fact]
    public void OnlyDisplayChangesThatCanBeSeenAreSent()
    {
        var native = new Fake { HideLeft = true };
        var batch = native.Start();
        try
        {
            Assert.True(batch.Pump(true, true, Paint));
            native.Drain();
            Assert.True(batch.Pump(true, false, Paint));
            native.Drain();
            Assert.False(batch.Covered);
            Assert.True(batch.Pump(false, true, (_, _) => throw new InvalidOperationException(), s => s.X < 0));
            native.Drain();
            Assert.True(batch.Pump(false, true, Paint));
            native.Drain();
            Assert.Equal(new[] { SKColors.Red, SKColors.Blue, SKColors.Blue }, native.Colours);
        }
        finally { batch.Retire(); }
    }

    [Fact]
    public void ANewCompositionFadesEvenWhenAnimatedTilesAreHeld()
    {
        bool done = false;
        Assert.Equal(0f, MacDynamicWallpaper.FadeProgress(ref done, false, 0));
        Assert.Equal(.5f, MacDynamicWallpaper.FadeProgress(ref done, false, .5f));
        Assert.False(done);
        Assert.Equal(1f, MacDynamicWallpaper.FadeProgress(ref done, true, .6f));
        Assert.Equal(1f, MacDynamicWallpaper.FadeProgress(ref done, false, .7f));
        Assert.True(done);
    }

    [Fact]
    public void BadMonitorLayoutsNeverAllocateABuffer()
    {
        Assert.True(MacWallpaperBatch.Fits(new[] { (-3840, 0, 3840, 2160), (0, -2160, 3840, 2160) }));
        Assert.False(MacWallpaperBatch.Fits(Array.Empty<(int, int, int, int)>()));
        Assert.False(MacWallpaperBatch.Fits(new[] { (0, 0, 0, 1) }));
        Assert.False(MacWallpaperBatch.Fits(new[] { (0, 0, 8193, 900) }));
        Assert.False(MacWallpaperBatch.Fits(new[] { (0, 0, 6880, 4096) }));
        Assert.False(MacWallpaperBatch.Fits(new[] { (int.MaxValue, 0, 640, 480) }));
        Assert.False(MacWallpaperBatch.Fits(new[] { (-600, 0, 640, 480), (0, 0, 640, 480) }));
    }
}
