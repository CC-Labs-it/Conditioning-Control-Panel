using System;
using System.IO;
using System.Runtime.InteropServices;
using ConditioningControlPanel.Avalonia.Platform;
using LibVLCSharp.Shared;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// 7.4.9 soak, 2026-12-16: the app held 20 GB after 35 minutes with the engine on. LibVLC's prefetch asks an input of
/// unknown size for 16 MB in one read, the inputs allocated a buffer that big, and a finished clip's input stays
/// reachable through its disposed player. Each read may therefore only cost a small block, and the clip must still
/// arrive whole.
/// </summary>
public sealed class DecodedInputMemoryTests
{
    private const uint PrefetchRead = 16 * 1024 * 1024;
    private static string Clip => Path.Combine(AppContext.BaseDirectory, "Assets", "quiz-drone-boundary.mp3");

    [Theory]
    [InlineData("oneshot")]
    [InlineData("layer")]
    [InlineData("drone")]
    public void A_prefetch_sized_read_allocates_a_small_block(string kind)
    {
        using MediaInput input = kind switch
        {
            "oneshot" => TailedClipInput.TryOpen(Clip)!,
            "layer" => DecodedLoopInput.TryOpen(Clip)!,
            _ => new QuizDroneInput(Clip),
        };
        Assert.True(input.Open(out _));
        var target = Marshal.AllocHGlobal((IntPtr)PrefetchRead);
        try
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            Assert.True(input.Read(target, PrefetchRead) > 0);
            Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1024 * 1024);
        }
        finally { Marshal.FreeHGlobal(target); }
    }

    [Fact]
    public void A_clip_read_in_small_blocks_is_whole_and_ends_after_its_tail()
    {
        long samples = 0;
        using (var mp3 = new NLayer.MpegFile(Clip))
        {
            var buffer = new float[8192];
            int read;
            while ((read = mp3.ReadSamples(buffer, 0, buffer.Length)) > 0) samples += read;
        }
        using var input = TailedClipInput.TryOpen(Clip)!;
        Assert.True(input.Open(out _));
        var tail = (long)TailedClipInput.TailMs * input.SampleRate / 1000 * input.Channels;
        var target = Marshal.AllocHGlobal((IntPtr)PrefetchRead);
        try
        {
            long bytes = 0;
            int got;
            while ((got = input.Read(target, PrefetchRead)) > 0) bytes += got;
            Assert.Equal(0, got);
            Assert.Equal(samples + tail, bytes / sizeof(float));
        }
        finally { Marshal.FreeHGlobal(target); }
    }
}
