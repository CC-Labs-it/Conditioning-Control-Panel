using ConditioningControlPanel.Services.Companion;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>Pokes on her in the tube: the zones on her standing pose and the ladder, as approved on the test page.</summary>
public sealed class TubePokeTests
{
    [Theory]
    [InlineData(190, 140, TubePoke.Pat)]
    [InlineData(190, 190, TubePoke.Face)]
    [InlineData(190, 250, null)]        // chest: no reaction
    [InlineData(190, 320, TubePoke.Laugh)]
    [InlineData(190, 380, null)]        // hips: no reaction
    [InlineData(190, 450, TubePoke.Startle)]
    [InlineData(150, 600, TubePoke.Startle)]   // her feet
    [InlineData(40, 320, null)]         // beside her
    [InlineData(190, 100, null)]        // above her head
    [InlineData(double.NaN, 300, null)]
    public void ZonesOnHerStandingPose(double x, double y, string? clip) => Assert.Equal(clip, TubePoke.Zone(x, y));

    [Fact]
    public void ZonesFollowHerBodyWhenBootsLiftHer()
    {
        var boots = new TubePoke.Stand(1, 56);   // her body is drawn 56 px higher than in the start look
        var (x, y) = boots.Map(190, 134);        // her face there
        Assert.Equal(TubePoke.Pat, TubePoke.Zone(190, 134));
        Assert.Equal(TubePoke.Face, TubePoke.Zone(x, y));
        Assert.Equal(618, boots.Map(190, 600).Y);   // the soles of her boots
        var read = TubePoke.Stand.Read(Newtonsoft.Json.Linq.JObject.Parse(new TubePoke.Stand(1.08, -12.5).ToJson()));
        Assert.Equal(new TubePoke.Stand(1.08, -12.5), read);
        Assert.Null(TubePoke.Stand.Read(Newtonsoft.Json.Linq.JObject.Parse("{k:0,d:0}")));
        Assert.Null(TubePoke.Stand.Read(Newtonsoft.Json.Linq.JObject.Parse("{k:'1',d:0}")));
        Assert.Null(TubePoke.Stand.Read(null));
        Assert.Equal((10, 20), TubePoke.Stand.Plain.Map(10, 20));
    }

    [Fact]
    public void ASecondTummyPokeInTheRunIsTheTickle()
    {
        var l = new TubePoke.Ladder();
        Assert.Equal(TubePoke.Laugh, l.Poke(TubePoke.Laugh, 0));
        Assert.Equal(TubePoke.Tickle, l.Poke(TubePoke.Laugh, 1000));
        Assert.Equal(TubePoke.Pat, l.Poke(TubePoke.Pat, 2000));
        Assert.Equal(TubePoke.Laugh, l.Poke(TubePoke.Laugh, 3000));   // the last zone was the head: a plain laugh again
        Assert.Equal(TubePoke.Laugh, new TubePoke.Ladder().Poke(TubePoke.Laugh, 0));
        // a run ends after 4.5 s: the tummy starts over with a laugh
        var m = new TubePoke.Ladder();
        m.Poke(TubePoke.Laugh, 0);
        Assert.Equal(TubePoke.Laugh, m.Poke(TubePoke.Laugh, TubePoke.ComboWindowMs));
        Assert.Equal(1, m.Combo);
    }

    [Fact]
    public void TheFifthSaysNoTheSixthTurnsAwayThenSheForgives()
    {
        var l = new TubePoke.Ladder();
        long t = 0;
        for (int i = 0; i < 4; i++, t += 1000) Assert.Equal(TubePoke.Startle, l.Poke(TubePoke.Startle, t));
        Assert.Equal(TubePoke.No, l.Poke(TubePoke.Pat, t)); t += 1000;
        Assert.Equal(TubePoke.Annoyed, l.Poke(TubePoke.Face, t));
        long annoyedAt = t;
        Assert.True(l.Sulking(annoyedAt + 4999));
        Assert.Null(l.Poke(TubePoke.Pat, annoyedAt + 1000));
        Assert.Null(l.Poke(TubePoke.Pat, annoyedAt + 4999));
        Assert.Equal(TubePoke.Pat, l.Poke(TubePoke.Pat, annoyedAt + TubePoke.SulkMs));   // forgiven: a fresh run
        Assert.Equal(1, l.Combo);
    }

    [Fact]
    public void AReactionGetsAMomentBeforeTheNextPokeCounts()
    {
        var l = new TubePoke.Ladder();
        Assert.Equal(TubePoke.Pat, l.Poke(TubePoke.Pat, 0));
        Assert.Null(l.Poke(TubePoke.Face, TubePoke.SettleMs - 1));
        Assert.Equal(1, l.Combo);   // the ignored poke did not count
        Assert.Equal(TubePoke.Face, l.Poke(TubePoke.Face, TubePoke.SettleMs));
        Assert.Null(l.Poke(null, 5000));   // chest or hips: nothing, and the run is untouched
        Assert.Equal(2, l.Combo);
        l.Reset();
        Assert.Equal(TubePoke.Pat, l.Poke(TubePoke.Pat, 5001));
        Assert.Equal(1, l.Combo);
    }

    [Fact]
    public void LaughAndTickleLaughAloud()
    {
        Assert.Equal(new[] { 350 }, TubePoke.LaughTimes(TubePoke.Laugh));
        Assert.Equal(new[] { 350, 2300 }, TubePoke.LaughTimes(TubePoke.Tickle));
        Assert.Empty(TubePoke.LaughTimes(TubePoke.Pat));
        Assert.Empty(TubePoke.LaughTimes("giggle"));
        Assert.Equal(7, TubePoke.Clips.Count);
        Assert.DoesNotContain("poke_fluster", TubePoke.Clips);
    }
}
