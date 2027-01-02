using System;
using System.IO;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class MacVlcNativeTests
{
    [Fact]
    public void BuildAndBundleUseOnlyTheirOwnAppleSiliconTree()
    {
        var root = Path.GetFullPath("test output");
        var lib = Path.Combine("libvlc", "osx-arm64", "lib");
        Assert.Equal(Path.Combine(root, lib), MacVlcNative.LibraryPath(root));
        var contents = Path.Combine(root, "CCP.app", "Contents");
        Assert.Equal(Path.Combine(contents, "Resources", lib),
            MacVlcNative.LibraryPath(Path.Combine(contents, "MacOS") + Path.DirectorySeparatorChar));
    }

    [Fact]
    public void ExplicitAudioOutputWinsOverCoreAudio()
    {
        var options = new[] { "--aout=dummy", "--quiet" };
        Assert.Same(options, MacVlcNative.WithOutput(options));
        Assert.Equal(new[] { "--aout=auhal", "--quiet" }, MacVlcNative.WithOutput(new[] { "--quiet" }));
    }
}
