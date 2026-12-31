using System;
using System.IO;
using ConditioningControlPanel.Services.Chaos;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF Services/Chaos/DtrhModContent.cs:29-313 as Core GameModDtrhContent.</summary>
public sealed class DtrhModContentTests : IDisposable
{
    private readonly string _mod = Path.Combine(Path.GetTempPath(), "ccp-dtrhmod-" + Guid.NewGuid().ToString("N"));
    private string Dtrh => Path.Combine(_mod, "resources", "dtrh");

    public void Dispose() { try { Directory.Delete(_mod, true); } catch { } }

    private void Put(string rel, int bytes = 4)
    {
        var p = Path.Combine(Dtrh, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, new byte[bytes]);
    }

    private JObject? Payload() =>
        GameModDtrhContent.BuildInitPayload(_mod, "creator", "Circe", "Mod") is { } o ? JObject.FromObject(o) : null;

    [Fact]
    public void NoFolderOrEmptyFolder_IsNull()
    {
        Assert.Null(GameModDtrhContent.BuildInitPayload(null, "builtin", null, null));
        Assert.Null(Payload());
        Directory.CreateDirectory(Dtrh);
        Assert.Null(Payload());
    }

    [Fact]
    public void ManifestBarksPortraitDrone_BuildThePayload()
    {
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Dtrh).FullName, "dtrh.json"),
            "{\"tintA\":\"#FF8000\",\"driftMode\":\"MIX\",\"drone\":\"audio/drone.mp3\"}");
        Put("audio/drone.mp3");
        Put("barks/fall_sensory_001.mp3");
        Put("barks/fall_babble.ogg");
        Put("barks/my voice.wav");
        Put("barks/notes.txt");
        Put("portrait/default.png");
        Put("portrait/happy.png");

        var p = Payload()!;
        Assert.Equal("creator", (string?)p["id"]);
        Assert.Equal("CIRCE", (string?)p["companion"]);
        Assert.Equal("255,128,0", (string?)p["tint"]!["a"]);
        Assert.Equal("255,128,0", (string?)p["tint"]!["b"]);
        Assert.Equal("https://ccp.mod/audio/drone.mp3", (string?)p["droneUrl"]);
        Assert.Equal("mix", (string?)p["drift"]!["mode"]);
        var pools = (JObject)p["drift"]!["pools"]!;
        Assert.Equal("https://ccp.mod/barks/my%20voice.wav", (string?)pools["drift"]![0]!["url"]);
        Assert.Equal("fall_sensory_001.mp3", (string?)pools["sensory"]![0]!["file"]);
        Assert.Single((JArray)pools["babble"]!);
        Assert.Empty((JArray)pools["resolve"]!);
        Assert.Equal("https://ccp.mod/portrait/default.png", (string?)p["portrait"]!["defaultUrl"]);
        Assert.Equal("https://ccp.mod/portrait/happy.png", (string?)p["portrait"]!["emotes"]!["happy"]);
    }

    [Fact]
    public void HostilePiecesDegrade_ToDefaults()
    {
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Dtrh).FullName, "dtrh.json"),
            "{\"tintA\":\"red\",\"driftMode\":\"weird\",\"drone\":\"../../secret.mp3\"}");
        File.WriteAllBytes(Path.Combine(_mod, "secret.mp3"), new byte[4]);
        Put("portrait/happy.png");   // no default still: no portrait
        Put("images/a.png");         // media alone still yields a payload

        var p = Payload()!;
        Assert.Equal(JTokenType.Null, p["tint"]!.Type);
        Assert.Equal(JTokenType.Null, p["droneUrl"]!.Type);
        Assert.Equal(JTokenType.Null, p["portrait"]!.Type);
        Assert.Equal("replace", (string?)p["drift"]!["mode"]);

        File.WriteAllText(Path.Combine(Dtrh, "dtrh.json"), "{ not json");
        Assert.NotNull(Payload());
    }

    private static GameMediaManifest.Manifest Preset()
    {
        var m = new GameMediaManifest.Manifest();
        m.Images.Add(new GameMediaManifest.Entry("a.png", "/a.png"));
        m.Videos.Add(new GameMediaManifest.Entry("v.mp4", "/v.mp4"));
        return m;
    }

    [Fact]
    public void MergeMedia_MixAppendsModMediaWithPrefix()
    {
        Put("images/my pic.png");
        Put("images/empty.png", 0);
        Put("images/notes.txt");
        Put("videos/clip.webm");

        var m = Preset();
        GameModDtrhContent.MergeMedia(m, _mod);
        Assert.Equal(new[] { "a.png", "mod:my pic.png" }, m.Images.ConvertAll(e => e.Name));
        Assert.Equal("https://ccp.mod/images/my%20pic.png", m.Images[1].Url);
        Assert.Equal(new[] { "v.mp4", "mod:clip.webm" }, m.Videos.ConvertAll(e => e.Name));
    }

    [Fact]
    public void MergeMedia_ReplaceSwapsOnlyKindsTheModShips()
    {
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Dtrh).FullName, "dtrh.json"), "{\"imageMode\":\" Replace \"}");
        Put("images/b.jpg");

        var m = Preset();
        GameModDtrhContent.MergeMedia(m, _mod);
        Assert.Equal(new[] { "mod:b.jpg" }, m.Images.ConvertAll(e => e.Name));
        Assert.Equal(new[] { "v.mp4" }, m.Videos.ConvertAll(e => e.Name));

        var untouched = Preset();
        GameModDtrhContent.MergeMedia(untouched, null);
        Assert.Single(untouched.Images);
    }
}
