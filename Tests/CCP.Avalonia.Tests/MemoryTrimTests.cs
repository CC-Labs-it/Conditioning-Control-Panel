using System;
using ConditioningControlPanel.Avalonia.Platform;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class MemoryTrimTests
{
    [Fact]
    public void ConfigureStartupSetsSkiaCpuCacheBudgetAndIsIdempotent()
    {
        MemoryTrim.ConfigureStartup();
        var afterFirst = SKGraphics.GetResourceCacheTotalByteLimit();
        MemoryTrim.ConfigureStartup();
        var afterSecond = SKGraphics.GetResourceCacheTotalByteLimit();

        Assert.InRange(afterFirst, 1, MemoryTrim.CpuResourceCacheBytes);
        Assert.Equal(afterFirst, afterSecond);
    }

    [Fact]
    public void TrimInvokesSubscribersAndDebouncesUnlessBypassed()
    {
        var previousBypass = MemoryTrim.BypassDebounceForTests;
        int calls = 0;
        bool lastCompact = false;
        void OnTrim(bool compact) { calls++; lastCompact = compact; }

        MemoryTrim.Trimming += OnTrim;
        try
        {
            MemoryTrim.BypassDebounceForTests = true;
            MemoryTrim.Trim("test-immediate", compactLoh: false);
            Assert.Equal(1, calls);
            Assert.False(lastCompact);

            MemoryTrim.BypassDebounceForTests = false;
            MemoryTrim.Trim("test-debounced", compactLoh: true);
            Assert.Equal(1, calls);

            MemoryTrim.BypassDebounceForTests = true;
            MemoryTrim.Trim("test-compact", compactLoh: true);
            Assert.Equal(2, calls);
            Assert.True(lastCompact);
        }
        finally
        {
            MemoryTrim.Trimming -= OnTrim;
            MemoryTrim.BypassDebounceForTests = previousBypass;
        }
    }
}
