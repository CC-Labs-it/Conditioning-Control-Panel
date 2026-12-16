using System.IO;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.BackRoom;
using Newtonsoft.Json.Linq;
using Xunit;

namespace ConditioningControlPanel.Tests;

public class BackRoomWireTests
{
    [Fact]
    public void SettingsRespectMotionAndConsent()
    {
        var s = new AppSettings { MotionLevel = MotionLevel.Reduced, BackRoomFxIntensity = BackRoomFxIntensity.Full,
            BackRoomTunnel = true, BackRoomMediaSource = "online" };
        Assert.Equal("calm", BackRoomWire.IntensityWire(s, s.MotionLevel));
        Assert.Equal("full", BackRoomWire.IntensityChoiceWire(s));
        Assert.Equal("full", BackRoomWire.IntensityWire(s, MotionLevel.Full));
        Assert.True((bool)JObject.FromObject(BackRoomWire.GatesWire(s))["tunnel"]!);
        Assert.Equal("local", BackRoomWire.EffectiveMediaSource(s));
        s.RemoteMediaConsented = true;
        Assert.Equal("online", (string?)JObject.FromObject(BackRoomWire.MediaWire(s))["effective"]);
    }

    private static BackRoomBridge.RoomOption Opt(string key, JToken value) =>
        BackRoomBridge.ReadRoomOption(new JObject { ["type"] = "room-option", ["key"] = key, ["value"] = value })!;

    // WPF BackRoomHostService.cs:64-91,123-150: a Breakout page writes the room's shared options and niche list,
    // its three levels go to its own settings, and a save and reload keeps every value and nothing else moves.
    [Fact]
    public void BreakoutRoomOptionsSaveAndReloadWithoutTouchingOtherSettings()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-backroom-option-").FullName;
        var path = Path.Combine(dir, "settings.json");
        try
        {
        var service = new SettingsService(path);
        var s = service.Current;
        s.BackRoomTunnel = false; s.BackRoomMelt = false; s.BackRoomInvertLook = false; s.BackRoomWelcomeSeen = false;
        s.BackRoomFxIntensity = BackRoomFxIntensity.Normal; s.BackRoomMediaSource = "auto";
        s.BackRoomMediaSubs = new() { "keep" }; s.BackRoomMediaSubsOff = new();
        s.BackRoomMusicVolume = 7; s.BreakoutMusicVolume = 50; s.MediaSource = "local"; s.RemoteMediaRatio = 30;
        foreach (var (key, value) in new (string, JToken)[] {
            ("tunnel", true), ("melt", true), ("invertLook", true), ("welcomeSeen", true), ("intensity", "full"),
            ("mediaSource", "mixed"), ("musicVolume", 23), ("mediaSubAdd", "hypno"), ("mediaSubAdd", "HYPNO"),
            ("mediaSubAdd", "drop_me"), ("mediaSubToggle", "hypno"), ("mediaSubToggle", "drop_me"),
            ("mediaSubRemove", "drop_me"), ("mediaSubToggle", "absent") })
            BackRoomWire.ApplyRoomOption(s, Opt(key, value), breakout: true);
        Assert.True(service.TrySaveImmediate(suppressCloudBackup: true));

        var r = new SettingsService(path).Current;
        Assert.True(r.BackRoomTunnel && r.BackRoomMelt && r.BackRoomInvertLook && r.BackRoomWelcomeSeen);
        Assert.Equal(BackRoomFxIntensity.Full, r.BackRoomFxIntensity);
        Assert.Equal("mixed", r.BackRoomMediaSource);
        Assert.Equal(new[] { "keep", "hypno" }, r.BackRoomMediaSubs);
        Assert.Equal(new[] { "hypno" }, r.BackRoomMediaSubsOff);
        Assert.Equal(23, r.BreakoutMusicVolume);
        Assert.Equal(7, r.BackRoomMusicVolume);   // the casino's level stays its own
        Assert.Equal("local", r.MediaSource);
        Assert.Equal(30, r.RemoteMediaRatio);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
