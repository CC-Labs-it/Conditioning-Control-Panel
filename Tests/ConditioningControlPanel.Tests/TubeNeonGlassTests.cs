using System.IO;
using System.Text.Json;
using ConditioningControlPanel.Models;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// TUBE GLASS: NEON (2026-12-02). The original tube art (from before the 7 October 2026 redraw)
/// comes back as a free look the player can pick on the Companion tab, next to Midnight Glass.
/// These pin that nothing changes for anyone who does not pick it, that the pick is saved, that
/// the art ships, and that only one glass is worn at a time.
/// </summary>
public class TubeNeonGlassTests
{
    [Fact]
    public void The_pick_defaults_off_and_is_saved()
    {
        var s = new AppSettings();
        Assert.False(s.TubeNeonGlass);

        s.TubeNeonGlass = true;
        var back = Newtonsoft.Json.JsonConvert.DeserializeObject<AppSettings>(Newtonsoft.Json.JsonConvert.SerializeObject(s))!;
        Assert.True(back.TubeNeonGlass);
    }

    [Theory]
    [InlineData(false, false, null)]          // the default: the standard pane, unchanged
    [InlineData(false, true, "_neon")]
    [InlineData(true, false, "_midnight")]
    [InlineData(true, true, "_midnight")]     // hand-edited file with both: the bought one wins
    public void The_glass_is_chosen_from_the_two_picks(bool midnight, bool neon, string? expected)
    {
        Assert.Equal(expected, AvatarTubeWindow.TubeGlassSuffix(midnight, neon));
    }

    [Fact]
    public void Neon_is_free_and_still_yields_to_a_mods_tube()
    {
        var src = File.ReadAllText(Path.Combine(RepoRoot(), "ConditioningControlPanel", "AvatarTube", "AvatarTubeWindow.Windowing.cs"));
        int at = src.IndexOf("private static bool NeonGlassWanted()");
        Assert.True(at > 0);
        var body = src.Substring(at, src.IndexOf("catch { return false; }", at) - at);
        Assert.Contains("HasModOverride(\"tube.png\")", body);
        Assert.Contains("HasModOverride(\"tube2.png\")", body);
        Assert.DoesNotContain("WalletOwnsSku", body);
    }

    [Theory]
    [InlineData("tube_neon.png")]
    [InlineData("tube2_neon.png")]
    public void The_art_ships_as_a_resource(string name)
    {
        var root = RepoRoot();
        // The port line keeps shipped art under Assets/, linked into the WPF head as Resources\<name>.
        var file = Path.Combine(root, "Assets", name);
        Assert.True(File.Exists(file), name + " is missing");
        // A real PNG, square 2048 like the other tube panes (the chamber boxes are measured on 2048).
        var head = new byte[24];
        using (var f = File.OpenRead(file)) Assert.Equal(24, f.Read(head, 0, 24));
        Assert.Equal(0x89, head[0]);
        Assert.Equal((byte)'P', head[1]);
        int w = (head[16] << 24) | (head[17] << 16) | (head[18] << 8) | head[19];
        int h = (head[20] << 24) | (head[21] << 16) | (head[22] << 8) | head[23];
        Assert.Equal(2048, w);
        Assert.Equal(2048, h);

        var csproj = File.ReadAllText(Path.Combine(root, "ConditioningControlPanel", "ConditioningControlPanel.csproj"));
        Assert.Contains($"<Resource Include=\"..\\Assets\\{name}\" Link=\"Resources\\{name}\"", csproj);
    }

    [Fact]
    public void Only_one_glass_at_a_time_on_the_companion_tab()
    {
        var cs = File.ReadAllText(Path.Combine(RepoRoot(), "ConditioningControlPanel", "Views", "Controls", "Companion", "Runtime", "WorkshopBehaviorCell.xaml.cs"));
        Assert.Contains("if (on) TurnOtherGlassOff(neon: true);", cs);   // midnight on -> neon off
        Assert.Contains("if (on) TurnOtherGlassOff(neon: false);", cs);  // neon on -> midnight off
        Assert.Contains("App.Settings.Current.TubeNeonGlass = on;", cs);
    }

    [Fact]
    public void Every_language_has_the_row_text()
    {
        var dir = Path.GetDirectoryName(SourceRoots.FindProductFile("Localization", "Languages", "en.json"))!;
        foreach (var f in Directory.GetFiles(dir, "*.json"))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(f));
            foreach (var key in new[] { "tube_neon_setting", "tube_neon_setting_hint" })
            {
                Assert.True(doc.RootElement.TryGetProperty(key, out var v), $"{Path.GetFileName(f)} lacks {key}");
                Assert.False(string.IsNullOrWhiteSpace(v.GetString()));
            }
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(System.AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "ConditioningControlPanel", "Views")))
            dir = dir.Parent;
        Assert.True(dir != null, "could not locate the repo root");
        return dir!.FullName;
    }
}
