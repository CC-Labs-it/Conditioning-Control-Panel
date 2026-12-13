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
