using System;
using System.Runtime.InteropServices;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class MacMicSourceTests
{
    [Theory]
    [InlineData(true, true, 3, false)]
    [InlineData(false, false, 3, false)]
    [InlineData(false, true, -1, false)]
    [InlineData(false, true, 0, false)]
    [InlineData(false, true, 1, false)]
    [InlineData(false, true, 2, false)]
    [InlineData(false, true, 3, true)]
    public void CaptureNeedsBothPermissionsAndAnOrdinaryProfile(bool isolated, bool consent, int status, bool expected) =>
        Assert.Equal(expected, MacMicSource.CanOpen(isolated, consent, status));

    [Fact]
    public void PcmIsPackedSignedMonoAndFitsFiftyMilliseconds()
    {
        var f = MacMicSource.Pcm;
        Assert.Equal(40, Marshal.SizeOf<MacMicSource.StreamFormat>());
        Assert.Equal(16000d, f.Rate);
        Assert.Equal(16u, f.Bits);
        Assert.Equal(12u, f.Flags);
        Assert.Equal(1u, f.Channels);
        Assert.Equal(2u, f.BytesPerPacket);
        Assert.Equal(1u, f.FramesPerPacket);
        Assert.Equal(2u, f.BytesPerFrame);
        Assert.Equal((double)MacMicSource.BytesPerBuffer, f.Rate * f.BytesPerFrame / 20);
    }

    [Fact]
    public void FrameCopiesOnlyValidSamplesBeforeRequeue()
    {
        byte[] source = { 0x34, 0x12, 0x78, 0x56, 1, 1 };
        var pin = GCHandle.Alloc(source, GCHandleType.Pinned);
        try
        {
            var h = new MacMicSource.BufferHeader { Data = pin.AddrOfPinnedObject(), Capacity = 6, Length = 4 };
            var target = new byte[6];
            Assert.Equal(4, MacMicSource.CopyFrame(h, target));
            Assert.Equal(new byte[] { 0x34, 0x12, 0x78, 0x56, 0, 0 }, target);
            h.Length = 5;
            Assert.Throws<ArgumentException>(() => MacMicSource.CopyFrame(h, target));
            h.Length = 8;
            Assert.Throws<ArgumentException>(() => MacMicSource.CopyFrame(h, target));
        }
        finally { pin.Free(); }
    }

    [Fact]
    public void AStalledSinkHasABoundAndEndsOnce()
    {
        using var frames = new MacMicSource.Frames();
        for (byte i = 0; i < 8; i++) Assert.True(frames.Push(new byte[] { i, 0 }, 2));
        Assert.False(frames.Push(new byte[2], 2));
        int seen = 0, ended = 0;
        frames.Drain((data, n) => { Assert.Equal(2, n); Assert.Equal(seen++, (int)data[0]); }, 10);
        frames.Notify(() => ended++);
        frames.Notify(() => ended++);
        Assert.Equal(8, seen);
        Assert.Equal(1, ended);
    }

    [Fact]
    public void StopDiscardsPendingAudioAndSuppressesUnexpectedEnd()
    {
        var frames = new MacMicSource.Frames();
        Assert.True(frames.Push(new byte[2], 2));
        frames.Dispose();
        frames.Drain((_, _) => Assert.Fail("Capture already stopped"));
        frames.Notify(() => Assert.Fail("Expected an explicit stop"));
        Assert.False(frames.Push(new byte[2], 2));
    }

    [Fact]
    public void FrameworkExportsAndDeviceListsRequireNoOpenStream()
    {
        if (!OperatingSystem.IsMacOS()) return;
        nint framework = NativeLibrary.Load(MacMicSource.Toolbox);
        try
        {
            foreach (string name in new[] { "AudioQueueNewInput", "AudioQueueAllocateBuffer", "AudioQueueEnqueueBuffer",
                "AudioQueueSetProperty", "AudioQueueStart", "AudioQueueStop", "AudioQueueDispose" })
                Assert.True(NativeLibrary.TryGetExport(framework, name, out _), name);
            Assert.InRange(MacAudioDevices.Authorization(false), 0, 3);
            foreach (bool input in new[] { false, true })
            {
                var devices = MacAudioDevices.List(input);
                Assert.Equal(-1, devices[0].Index);
                for (int i = 1; i < devices.Count; i++)
                {
                    Assert.True(devices[i].Index > 0);
                    Assert.False(string.IsNullOrWhiteSpace(devices[i].Name));
                }
            }
        }
        finally { NativeLibrary.Free(framework); }
    }
}
