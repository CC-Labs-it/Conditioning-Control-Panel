using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using Xunit;

namespace CCP.Avalonia.Tests;

// All pixels are synthetic. Neither the system grant nor any real screen is queried.
public sealed class MacDesktopFrameSourceTests
{
    private static readonly PixelRect Bounds = new(-256, 0, 256, 146);
    private static readonly (PixelRect Bounds, double Scaling, bool IsPrimary)[] Selected = [(Bounds, 2, false)];

    private sealed class FakeStream : IMacDisplayStream
    {
        internal int Result = 1;
        internal Action? BeforeCopy;
        internal bool Stopped;
        public int Copy(byte[] output, int length)
        {
            BeforeCopy?.Invoke();
            Array.Fill(output, (byte)17, 0, length);
            return Result;
        }
        public void Dispose() => Stopped = true;
    }

    private sealed class Fake : IMacDisplayCapture
    {
        public bool Allowed { get; set; } = true;
        internal readonly List<(uint Id, int Width, int Height, int Excluded)> Starts = new();
        internal readonly FakeStream Stream = new();
        internal MacDisplay[] Screens = [new(11, 0, 0, 256, 146, true), new(12, -128, 0, 128, 73, false)];
        public IEnumerable<MacDisplay> Displays() => Screens;
        public IMacDisplayStream? Start(uint display, int width, int height, int excludingProcess)
        {
            Starts.Add((display, width, height, excludingProcess));
            return Stream;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingOrRevokedGrantNeverStartsCapture(bool initiallyAllowed)
    {
        var fake = new Fake { Allowed = initiallyAllowed };
        using var source = new MacDesktopFrameSource(fake);
        source.SetTargets(Selected);
        fake.Allowed = false;
        Assert.Null(source.Capture(Bounds, 4));
        Assert.False(source.Usable);
        fake.Allowed = true;
        Assert.Null(source.Capture(Bounds, 4));
        Assert.Empty(fake.Starts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RevokingAnOpenStreamBeforeOrDuringCopyDiscardsTheFrame(bool duringCopy)
    {
        var fake = new Fake();
        using var source = new MacDesktopFrameSource(fake);
        source.SetTargets(Selected);
        using (var first = source.Capture(Bounds, 4)) Assert.NotNull(first);

        bool copied = false;
        fake.Stream.BeforeCopy = () => { copied = true; fake.Allowed = false; };
        fake.Allowed = duringCopy;
        Assert.Null(source.Capture(Bounds, 4));
        Assert.Equal(duringCopy, copied);
        Assert.True(fake.Stream.Stopped);
        Assert.False(source.Usable);
        fake.Allowed = true;
        Assert.Null(source.Capture(Bounds, 4));
        Assert.Single(fake.Starts);
    }

    [Fact]
    public void OnlyTheSelectedRetinaScreenStartsAndTheAppIsAlwaysExcluded()
    {
        var fake = new Fake();
        using var source = new MacDesktopFrameSource(fake);
        Assert.Null(source.Capture(Bounds, 4));
        source.SetTargets(Selected);
        Assert.Null(source.Capture(new PixelRect(0, 0, 256, 146), 4));
        Assert.Empty(fake.Starts);
        fake.Stream.Result = 0;
        Assert.Null(source.Capture(Bounds, 4));
        fake.Stream.Result = 1;
        using var frame = source.Capture(Bounds, 4);
        Assert.NotNull(frame);
        Assert.Equal((12u, 64, 36, Environment.ProcessId), Assert.Single(fake.Starts));
        Assert.Equal((64, 36), (frame.Width, frame.Height));
        Assert.Equal((byte)17, frame.Pixels[0]);
        Assert.Equal((byte)255, frame.Pixels[3]);
        Assert.Equal((byte)255, frame.Pixels[64 * 36 * 4 - 1]);
        source.StopCapture();
        Assert.True(fake.Stream.Stopped);
        Assert.Null(source.Capture(Bounds, 4));
        Assert.Single(fake.Starts);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void DisplayChangesDiscardTheStreamEvenAtIdenticalBounds(bool mirrored, bool before)
    {
        var fake = new Fake();
        using var source = new MacDesktopFrameSource(fake);
        source.SetTargets(Selected);
        using var first = source.Capture(Bounds, 4);
        Assert.NotNull(first);
        void Change() => fake.Screens[1] = fake.Screens[1] with { Id = mirrored ? 12u : 13u, Mirrored = mirrored };
        if (before) Change();
        else fake.Stream.BeforeCopy = Change;
        Assert.Null(source.Capture(Bounds, before ? 2 : 4));
        Assert.False(source.Usable);
        Assert.True(fake.Stream.Stopped);
        Assert.Single(fake.Starts);
    }

    [Fact]
    public void MixedPrimaryFlagsNeverDisambiguateClonedDisplayBounds()
    {
        var panel = new Fake().Screens[1];
        var clone = panel with { Id = 13, Primary = true };
        Assert.Equal(0u, MacDesktopFrameSource.Match([clone, panel], Bounds, 2, false));
        Assert.Equal(0u, MacDesktopFrameSource.Match([panel, clone], Bounds, 2, false));
        Assert.Equal(0u, MacDesktopFrameSource.Match([panel with { Mirrored = true }], Bounds, 2, false));
    }

    [Fact]
    public void AnUnmatchedOrAmbiguousDisplayNeverFallsBackToTheFirstScreen()
    {
        var fake = new Fake();
        var primary = fake.Screens[0];
        var retina = fake.Screens[1];
        Assert.Equal(0u, MacDesktopFrameSource.Match([primary], Bounds, 2, false));
        Assert.Equal(0u, MacDesktopFrameSource.Match([retina], Bounds, 1, false));
        Assert.Equal(0u, MacDesktopFrameSource.Match([retina], Bounds, 2, true));
        Assert.Equal(0u, MacDesktopFrameSource.Match([retina, retina with { Id = 13 }], Bounds, 2, false));
        fake.Screens = [primary];
        using var source = new MacDesktopFrameSource(fake);
        source.SetTargets(Selected);
        Assert.Null(source.Capture(Bounds, 4));
        Assert.Empty(fake.Starts);
    }

    [Fact]
    public void AFailedStreamIsStoppedAndNeverAutomaticallyRetried()
    {
        var fake = new Fake();
        using var source = new MacDesktopFrameSource(fake);
        source.SetTargets(Selected);
        fake.Stream.Result = -1;
        Assert.Null(source.Capture(Bounds, 4));
        Assert.True(fake.Stream.Stopped);
        Assert.False(source.Usable);
        Assert.Null(source.Capture(Bounds, 4));
        Assert.Single(fake.Starts);
    }

    [Fact]
    public async Task StopDiscardsAFrameAlreadyBeingCopied()
    {
        var fake = new Fake();
        using var source = new MacDesktopFrameSource(fake);
        source.SetTargets(Selected);
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        fake.Stream.BeforeCopy = () => { started.TrySetResult(true); resume.Wait(TimeSpan.FromSeconds(5)); };
        var copy = Task.Run(() => source.Capture(Bounds, 4));
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            source.StopCapture();
            Assert.True(fake.Stream.Stopped);
        }
        finally { resume.Set(); }
        using var frame = await copy;
        Assert.Null(frame);
    }
}
