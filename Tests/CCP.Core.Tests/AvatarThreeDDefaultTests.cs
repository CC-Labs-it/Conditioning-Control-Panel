using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Companion;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>Owner 2026-12-10, "3D by default": new players and everyone who never touched the Classic | 3D pill get the
/// 3D companion; anyone who picked Classic on the pill keeps Classic; the pill stays. A saved "v1" from before this build
/// cannot be told apart from the default (the field is always written), so the step runs once per profile and the pill
/// records a pick from now on.</summary>
public class AvatarThreeDDefaultTests
{
    private static AppSettings Load(string json) => JsonConvert.DeserializeObject<AppSettings>(json)!;

    [Fact]
    public void AFreshProfileGetsThreeD()
    {
        var s = new AppSettings();
        Assert.Equal("v1", s.AvatarGeneration);   // the model default is unchanged: the WPF head never runs the step
        Assert.True(AvatarGenerationRule.ApplyThreeDDefault(s));
        Assert.Equal("v2", s.AvatarGeneration);
        Assert.True(s.AvatarGeneration3dDefaultApplied);
        Assert.False(s.AvatarGenerationChosen);
    }

    [Fact]
    public void AnOldProfileWhoseClassicWasNeverPickedGetsThreeDOnce()
    {
        var s = Load("""{"AvatarGeneration":"v1"}""");   // written by every build since Rain V2 (Oct 30), picked or not
        Assert.True(AvatarGenerationRule.ApplyThreeDDefault(s));
        Assert.Equal("v2", s.AvatarGeneration);

        // Once: a later Classic pick on the pill stays, launch after launch.
        s.AvatarGenerationChosen = true;
        s.AvatarGeneration = AvatarGenerationRule.Toggle(s.AvatarGeneration);
        var again = Load(JsonConvert.SerializeObject(s));
        Assert.False(AvatarGenerationRule.ApplyThreeDDefault(again));
        Assert.Equal("v1", again.AvatarGeneration);
    }

    [Fact]
    public void AClassicPickedOnThePillAfterThisBuildStaysClassic()
    {
        var s = Load("""{"AvatarGeneration":"v1","AvatarGenerationChosen":true}""");
        Assert.True(AvatarGenerationRule.ApplyThreeDDefault(s));   // the step is spent, nothing else moves
        Assert.Equal("v1", s.AvatarGeneration);
        Assert.True(s.AvatarGeneration3dDefaultApplied);
        Assert.False(AvatarGenerationRule.ApplyThreeDDefault(s));
        Assert.Equal("v1", s.AvatarGeneration);
    }

    [Fact]
    public void ThreeDAlreadyPickedStaysAndTheFlagsAreWrittenOnlyWhenSet()
    {
        var s = Load("""{"AvatarGeneration":"v2","AvatarGenerationChosen":true}""");
        AvatarGenerationRule.ApplyThreeDDefault(s);
        Assert.Equal("v2", s.AvatarGeneration);

        var fresh = JObject.FromObject(new AppSettings());
        Assert.Null(fresh["AvatarGenerationChosen"]);             // DefaultValueHandling.Ignore: old readers see nothing new
        Assert.Null(fresh["AvatarGeneration3dDefaultApplied"]);
        var spent = JObject.Parse(JsonConvert.SerializeObject(s));
        Assert.True((bool)spent["AvatarGenerationChosen"]!);
        Assert.True((bool)spent["AvatarGeneration3dDefaultApplied"]!);
    }
}
