using System;
using System.IO;
using ConditioningControlPanel.Services.Companion;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>The dressing room's door and her files (owner 2026-12-08, step one).</summary>
public class DressingRoomRuleTests
{
    [Fact]
    public void TheDoorNeedsTheSwitchThe3dSlotThePillAndHerFiles()
    {
        Assert.True(DressingRoom.DoorOpen(true, "avatar3d_emotes", "v2", true));
        Assert.False(DressingRoom.DoorOpen(false, "avatar3d_emotes", "v2", true));   // the switch off
        Assert.False(DressingRoom.DoorOpen(true, "avatar3d_emotes", "v1", true));    // the pill on Classic
        Assert.False(DressingRoom.DoorOpen(true, "avatar3d_emotes", null, true));
        Assert.False(DressingRoom.DoorOpen(true, "avatar3d_emotes", "v2", false));   // her files absent
        Assert.False(DressingRoom.DoorOpen(true, null, "v2", true));                 // the mod has no V2 row
        Assert.False(DressingRoom.DoorOpen(true, "rain_emotes", "v2", true));        // Rain's slot is not hers
    }

    [Fact]
    public void HerFolderCountsOnlyWithManifestAndModel()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dressing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var saved = DressingRoom.FilesSetting;
        try
        {
            Assert.Null(DressingRoom.Installed(null));
            Assert.Null(DressingRoom.Installed("  "));
            Assert.Null(DressingRoom.Installed(Path.Combine(dir, "missing")));
            File.WriteAllText(Path.Combine(dir, "manifest.json"), "{}");
            Assert.Null(DressingRoom.Installed(dir));
            File.WriteAllBytes(Path.Combine(dir, "avatar.glb"), new byte[] { 1 });
            Assert.Equal(Path.GetFullPath(dir), DressingRoom.Installed(dir));

            DressingRoom.FilesSetting = () => null;
            Assert.Null(DressingRoom.FilesFolder());
            DressingRoom.FilesSetting = () => dir;
            Assert.Equal(Path.GetFullPath(dir), DressingRoom.FilesFolder());
        }
        finally { DressingRoom.FilesSetting = saved; Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData("manifest.json", true)]
    [InlineData("avatar.glb", true)]
    [InlineData("hair/index.json", true)]
    [InlineData("hair/bob/hair.glb", true)]
    [InlineData("wear/top/tex/base.webp", true)]
    [InlineData("anims/idle.glb", true)]
    [InlineData("sfx/giggle1.mp3", true)]
    [InlineData("shop/av3d.wear.latex-suit.webp", true)]
    [InlineData("shop/notes.txt", false)]
    [InlineData("", false)]
    [InlineData("hair/", false)]
    [InlineData("hair", false)]
    [InlineData("../secret.json", false)]
    [InlineData("hair/../../x.glb", false)]
    [InlineData("hair/.hidden/x.glb", false)]
    [InlineData("hair\\x.glb", false)]
    [InlineData("tube/idle.strip.png", false)]
    [InlineData("work/notes.json", false)]
    [InlineData("hair/readme.txt", false)]
    [InlineData("avatar.blend", false)]
    public void OnlyHerModelFilesAreServed(string relative, bool served) => Assert.Equal(served, DressingRoom.Serves(relative));
}
