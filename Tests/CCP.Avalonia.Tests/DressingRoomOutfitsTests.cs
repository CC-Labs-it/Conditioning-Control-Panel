using System;
using System.Collections.Generic;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Companion;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Round 3 (Mort, 2026-12-11): "a default 3d outfit picker in the Mod Manager ... which references those saved
/// slots". The Customise window lists her filled slots by number, and switching to a mod puts its picked outfit on her
/// through the dressing room's own store.</summary>
public class DressingRoomOutfitsTests
{
    private const string Pinup = "{\"v\":1,\"look\":\"pinup\",\"parts\":[\"outfit_pinup_dress\"],\"hair\":\"own\",\"tints\":{},\"morphs\":{}}";
    private const string Bikini = "{\"v\":1,\"look\":\"custom\",\"parts\":[\"w:zara_top\"],\"hair\":\"lyra\",\"tints\":{},\"morphs\":{}}";

    [Fact]
    public void TheModManagerListsOnlyTheFilledSlotsByNumber()
    {
        var choices = ModManagerDialog.Outfit3dChoices($"[{Pinup},null,{Bikini}]");
        Assert.Equal(new[] { "1", "3" }, choices.ConvertAll(c => c.Id));
        Assert.Equal(ConditioningControlPanel.Localization.Loc.GetF("modmgr_3d_outfit_fmt", 3), choices[1].Name);
        Assert.DoesNotContain("modmgr_", choices[1].Name);
        Assert.Empty(ModManagerDialog.Outfit3dChoices(""));
    }

    /// <summary>Owner pick 2026-12-13 (preview bug 31): the Customise window offers the 3D avatar tick only for a mod
    /// whose own row does not carry her (Circe's Lock, a mod the player installed), while her set ships; the outfit
    /// dropdown shows once an outfit is saved and she is on that mod, by its row or by the tick.</summary>
    [Fact]
    public void TheCustomiseWindowOffersHerOnAModWithoutHerAndTheOutfitRowFollowsTheTick()
    {
        const string Her = "avatar3d_emotes";
        Assert.Equal((false, true), ModManagerDialog.Her3dRows(true, Her, false, 2));    // CCP Default: her row, no tick
        Assert.Equal((false, false), ModManagerDialog.Her3dRows(true, Her, false, 0));   // nothing saved yet
        Assert.Equal((true, false), ModManagerDialog.Her3dRows(true, null, false, 2));   // Circe's Lock, unticked
        Assert.Equal((true, true), ModManagerDialog.Her3dRows(true, null, true, 2));     // ticked
        Assert.Equal((false, false), ModManagerDialog.Her3dRows(false, null, true, 2));  // a build without her set
        Assert.False(string.IsNullOrEmpty(ConditioningControlPanel.Localization.Loc.Get("modmgr_3d_on_mod")));
        Assert.DoesNotContain("modmgr_", ConditioningControlPanel.Localization.Loc.Get("modmgr_3d_on_mod"));
    }

    [Fact]
    public void SwitchingToAModPutsItsOutfitOnHer_KeepCurrentAndAnEmptySlotChangeNothing()
    {
        var (oldSaved, oldSave, oldClamp) = (DressingRoomHost.SavedLook, DressingRoomHost.SaveLook, DressingRoomHost.Clamp);
        string stored = Pinup;
        var saves = new List<string>();
        try
        {
            DressingRoomHost.SavedLook = () => stored;
            DressingRoomHost.SaveLook = json => { stored = json; saves.Add(json); };
            DressingRoomHost.Clamp = r => r;   // an account that owns all of it
            var s = new AppSettings { Avatar3dOutfits = $"[{Pinup},null,{Bikini}]" };
            s.ModDefault3dOutfit["builtin-sissy"] = "3";
            s.ModDefault3dOutfit["builtin-bambisleep"] = "";        // Keep current, chosen on purpose
            s.ModDefault3dOutfit["builtin-drone"] = "2";            // an empty slot

            Assert.True(MainShellWindow.ApplyModDefault3dOutfit(s, "builtin-sissy"));
            Assert.Single(saves);
            Assert.Equal("lyra", (string?)Avatar3dLookRecord.Read(stored)!["hair"]);

            Assert.False(MainShellWindow.ApplyModDefault3dOutfit(s, "builtin-bambisleep"));
            Assert.False(MainShellWindow.ApplyModDefault3dOutfit(s, "builtin-drone"));
            Assert.False(MainShellWindow.ApplyModDefault3dOutfit(s, "never-picked"));
            Assert.Single(saves);
        }
        finally
        {
            (DressingRoomHost.SavedLook, DressingRoomHost.SaveLook, DressingRoomHost.Clamp) = (oldSaved, oldSave, oldClamp);
        }
    }
}
