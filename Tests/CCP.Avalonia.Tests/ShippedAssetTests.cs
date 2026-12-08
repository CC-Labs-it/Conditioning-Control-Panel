using System;
using System.IO;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Helpers;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class ShippedAssetTests
{
    private static void EnsureApp()
    {
        if (Application.Current is not null) return;
        global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("../secret.png")]
    [InlineData("features/../../secret.png")]
    [InlineData("/etc/passwd")]
    [InlineData(@"C:\secret.png")]
    [InlineData("avares://CCP.Avalonia/Resources/../../secret.png")]
    public void RejectsUnsafeOrEmptyPaths(string? candidate)
    {
        Assert.Null(ShippedAsset.NormalizeRelative(candidate));
        Assert.Null(ShippedAsset.TryResolveDiskPath(candidate));
        Assert.Null(ShippedAsset.TryOpen(candidate));
        Assert.False(ShippedAsset.Exists(candidate));
    }

    [Theory]
    [InlineData("features/flash.png", "features/flash.png")]
    [InlineData(@"features\flash.png", "features/flash.png")]
    [InlineData("/Resources/features/flash.png", "features/flash.png")]
    [InlineData("avares://CCP.Avalonia/Resources/features/flash.png", "features/flash.png")]
    public void NormalizesRelativeAndAvaresPathsConsistently(string input, string expected)
    {
        Assert.Equal(expected, ShippedAsset.NormalizeRelative(input));
        Assert.Equal(new Uri("avares://CCP.Avalonia/Resources/" + expected, UriKind.Absolute), ShippedAsset.ToAvaresUri(input));
    }

    [Fact]
    public void ResolvesMovedMediaFromDiskResourcesAndFallsBackToEmbeddedAssets()
    {
        EnsureApp();

        // Moved out of AvaloniaResource into loose Resources/ next to the test/app assembly.
        var diskPath = ShippedAsset.TryResolveDiskPath("features/takeover.png");
        Assert.NotNull(diskPath);
        Assert.True(File.Exists(diskPath));
        Assert.True(ShippedAsset.Exists("avares://CCP.Avalonia/Resources/features/takeover.png"));
        using (var moved = ShippedAsset.Open("avares://CCP.Avalonia/Resources/features/takeover.png"))
        {
            Assert.True(moved.Length > 0);
        }

        // Kept as embedded AvaloniaResource; resolves through the fallback even without a loose copy.
        Assert.Null(ShippedAsset.TryResolveDiskPath("app.ico"));
        Assert.True(ShippedAsset.Exists("app.ico"));
        Assert.Equal(new Uri("avares://CCP.Avalonia/Resources/app.ico", UriKind.Absolute), ShippedAsset.ResolveUri("app.ico"));
        using (var embedded = ShippedAsset.Open("app.ico"))
        {
            Assert.True(embedded.ReadByte() >= 0);
        }
    }

    [Fact]
    public void ModArtDownscaleOnlyPreservesTinyOverridesAndCapsLargeShippedArt()
    {
        EnsureApp();
        var dir = Directory.CreateTempSubdirectory("ccp-modart-downscale-");
        var smallPng = Path.Combine(dir.FullName, "small.png");
        var largePng = Path.Combine(dir.FullName, "large.png");
        using (var bmp = new WriteableBitmap(new PixelSize(6, 3), new Vector(96, 96))) bmp.Save(smallPng);
        using (var bmp = new WriteableBitmap(new PixelSize(1200, 600), new Vector(96, 96))) bmp.Save(largePng);

        var previousOverride = CoreModArt.OverridePathProvider;
        try
        {
            CoreModArt.OverridePathProvider = key => key switch
            {
                "features/tiny_test.png" => smallPng,
                "features/huge_test.png" => largePng,
                _ => null,
            };

            using var preserved = ModArt.TryLoad("features/tiny_test.png", 512, downscaleOnly: true);
            Assert.NotNull(preserved);
            Assert.Equal(new PixelSize(6, 3), preserved!.PixelSize);

            using var capped = ModArt.TryLoad("features/huge_test.png", 512, downscaleOnly: true);
            Assert.NotNull(capped);
            Assert.Equal(512, capped!.PixelSize.Width);
        }
        finally
        {
            CoreModArt.OverridePathProvider = previousOverride;
            dir.Delete(true);
        }
    }
}
