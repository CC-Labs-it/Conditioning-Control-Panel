using System;
using System.IO;
using System.Linq;
using ConditioningControlPanel.Services.Companion;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>Owner 2026-12-08: the V2 slot holds the new avatar, so what is Rain's own stays shut even with the gate on.</summary>
public class RainV2SlotTests
{
    [Fact]
    public void RainsDoorsFollowTheRegistryAndHerFolderName()
    {
        var (_, generations) = AvatarGenerationRule.ParseRegistry(File.ReadAllText(Path.Combine(RepoRoot(), "Assets", "avatar_emotes_registry.json")));
        Assert.Equal(generations.Any(g => RainV2Gate.IsRainFolder(g.folder)), RainV2Gate.RainHoldsV2);
        Assert.All(generations, g => Assert.Equal("avatar3d_emotes", g.folder));
        Assert.False(RainV2Gate.RainDoorsOn);
        Assert.True(RainV2Gate.IsRainFolder("rain_emotes"));
        Assert.True(RainV2Gate.IsRainFolder(@"C:\x\rain_emotes\"));
        Assert.True(RainV2Gate.IsRainFolder("/x/RAIN_EMOTES/"));
        Assert.False(RainV2Gate.IsRainFolder("avatar3d_emotes"));
        Assert.False(RainV2Gate.IsRainFolder(null));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "CCP.Core", "Services")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
