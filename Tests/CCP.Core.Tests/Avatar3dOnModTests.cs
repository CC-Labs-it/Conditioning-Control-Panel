using System.Collections.Generic;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Companion;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>Her 3D body on every mod (owner pick 2026-12-13, preview bug 31): a mod whose registry row carries her keeps
/// her as today; any other mod gets her only once the player ticks it in the Customise window, and her own laughs stay
/// silent there.</summary>
public class Avatar3dOnModTests
{
    private const string Her = "avatar3d_emotes";

    [Fact]
    public void AModThatCarriesHerKeepsHerRowAndAnyOtherModNeedsTheTick()
    {
        var ticks = new Dictionary<string, bool>(System.StringComparer.OrdinalIgnoreCase) { [BuiltInMods.LockedId] = true, ["user.drone"] = false };
        // her row wins, ticked or not: nobody's tube changes by itself
        Assert.Equal(Her, Avatar3dOnMod.V2Folder(Her, BuiltInMods.CCPDefaultId, null, Her));
        Assert.Equal("rain_emotes", Avatar3dOnMod.V2Folder("rain_emotes", BuiltInMods.BambiSleepId, ticks, Her));
        // Circe's Lock has no row: ticked, it gets her; a mod left unticked or never seen stays without
        Assert.Equal(Her, Avatar3dOnMod.V2Folder(null, "BUILTIN-LOCKED", ticks, Her));
        Assert.Null(Avatar3dOnMod.V2Folder(null, "user.drone", ticks, Her));
        Assert.Null(Avatar3dOnMod.V2Folder(null, BuiltInMods.DronificationId, ticks, Her));
        Assert.Null(Avatar3dOnMod.V2Folder(null, BuiltInMods.LockedId, null, Her));
        Assert.Null(Avatar3dOnMod.V2Folder("", null, ticks, Her));
    }

    [Fact]
    public void TheTickIsOfferedOnlyWhereTheModDoesNotCarryHer()
    {
        Assert.True(Avatar3dOnMod.Offered(null));
        Assert.True(Avatar3dOnMod.Offered(""));
        Assert.False(Avatar3dOnMod.Offered(Her));
    }

    [Fact]
    public void HerLaughsPlayOnlyOnAModThatCarriesHerAndKeepsGiggles()
    {
        // a mod with her row keeps today's giggle rule (CCP Default and the Bambi mods quiet, Sissy heard)
        Assert.False(Avatar3dOnMod.LaughsSilenced(BuiltInMods.SissyHypnoId, carriesHer: true));
        Assert.True(Avatar3dOnMod.LaughsSilenced(BuiltInMods.CCPDefaultId, carriesHer: true));
        Assert.True(Avatar3dOnMod.LaughsSilenced(BuiltInMods.BambiSleepId, carriesHer: true));
        // a mod that has her only by the tick has no clips of hers: she stays silent there, never borrowing
        Assert.True(Avatar3dOnMod.LaughsSilenced(BuiltInMods.LockedId, carriesHer: false));
        Assert.True(Avatar3dOnMod.LaughsSilenced("user.drone", carriesHer: false));
    }

    [Fact]
    public void TheTicksAreKeptPerModWithoutCaringForCase()
    {
        var s = new AppSettings();
        Assert.Empty(s.Mod3dCompanion);
        Avatar3dOnMod.Store(s.Mod3dCompanion, BuiltInMods.LockedId, true);
        Assert.True(Avatar3dOnMod.Ticked(s.Mod3dCompanion, "Builtin-Locked"));
        Avatar3dOnMod.Store(s.Mod3dCompanion, BuiltInMods.LockedId, false);
        Assert.False(Avatar3dOnMod.Ticked(s.Mod3dCompanion, BuiltInMods.LockedId));
        Assert.Empty(s.Mod3dCompanion);                     // off is the default, so it is not kept
        Avatar3dOnMod.Store(s.Mod3dCompanion, null, true);
        Assert.Empty(s.Mod3dCompanion);
        var json = Newtonsoft.Json.JsonConvert.SerializeObject(new AppSettings { Mod3dCompanion = new() { ["user.x"] = true } });
        var back = Newtonsoft.Json.JsonConvert.DeserializeObject<AppSettings>(json)!;
        Assert.True(Avatar3dOnMod.Ticked(back.Mod3dCompanion, "USER.X"));
    }
}
