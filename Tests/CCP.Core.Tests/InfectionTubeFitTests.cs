using ConditioningControlPanel.Models;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>ccp-bugs #1972: the Infection pack ships its own tube2.png with a detached offset of 0, which only suits
/// the default detached glass, so Amber stood beside her tube.</summary>
public class InfectionTubeFitTests
{
    private static ModManifest Manifest(string id, ModTubeLayout? fit)
        => new() { Id = id, Name = "Test", TubeLayout = fit };

    [Fact]
    public void ThePackFitMovesAmberIntoHerOwnDetachedGlass()
    {
        // The fit the 1.1.0 pack ships.
        var manifest = Manifest(BuiltInMods.InfectionControlId, new ModTubeLayout { AvatarScale = 0.9, AvatarOffsetX = 40 });

        BuiltInMods.CorrectPackTubeFit(manifest);

        Assert.Equal(305, manifest.TubeLayout!.AvatarDetachedOffsetX);
        Assert.Equal(40, manifest.TubeLayout.AvatarOffsetX);
        Assert.Equal(0.9, manifest.TubeLayout.AvatarScale);
    }

    [Fact]
    public void APackWithItsOwnDetachedOffsetKeepsIt()
    {
        var manifest = Manifest(BuiltInMods.InfectionControlId, new ModTubeLayout { AvatarDetachedOffsetX = 290 });

        BuiltInMods.CorrectPackTubeFit(manifest);

        Assert.Equal(290, manifest.TubeLayout!.AvatarDetachedOffsetX);
    }

    [Fact]
    public void OtherModsAndAMissingFitAreLeftAlone()
    {
        var other = Manifest(BuiltInMods.BambiSleepId, new ModTubeLayout());
        var none = Manifest(BuiltInMods.InfectionControlId, null);

        BuiltInMods.CorrectPackTubeFit(other);
        BuiltInMods.CorrectPackTubeFit(none);

        Assert.Equal(0, other.TubeLayout!.AvatarDetachedOffsetX);
        Assert.Null(none.TubeLayout);
    }

    /// <summary>Without the pack Amber stands in the default glass, which needs no detached shift.</summary>
    [Fact]
    public void TheArtLessStubKeepsZero()
        => Assert.Equal(0, BuiltInMods.InfectionControl.TubeLayout?.AvatarDetachedOffsetX ?? 0);
}
