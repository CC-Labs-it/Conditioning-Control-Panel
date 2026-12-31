using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Models;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class GameWindowTests
{
    /// <summary>WPF DtrhHostService.cs:85-86,191-193,292: the active mod's dtrh folder reaches init (modContent),
    /// the manifest (mod: media) and the server (/__mod__/), and nothing outside that folder is served.</summary>
    [Fact]
    public void Dtrh_ModContent_ReachesInitManifestAndServer() => RunDtrh(lab: true, (_, _, _, _) =>
    {
        var mod = Directory.CreateTempSubdirectory("dtrh-mod-").FullName;
        var dtrh = Path.Combine(mod, "resources", "dtrh");
        Directory.CreateDirectory(Path.Combine(dtrh, "images"));
        Directory.CreateDirectory(Path.Combine(dtrh, "barks"));
        File.WriteAllBytes(Path.Combine(dtrh, "images", "my pic.png"), new byte[] { 1 });
        File.WriteAllBytes(Path.Combine(dtrh, "barks", "fall_drift_1.mp3"), new byte[] { 1 });
        File.WriteAllText(Path.Combine(mod, "secret.json"), "{}");
        var snapshot = new CoreModsSnapshot();
        try
        {
            var package = new ModPackage(new ModManifest { Id = "creator", Name = "Circe",
                Identity = new ModIdentity { CompanionName = "Circe" } }, mod, isBuiltIn: false);
            CoreMods.ActiveModPackageProvider = () => package;
            var w = GameWindow.Launch("dtrh")!;
            var server = GameWindow.Server();
            var sent = new List<JObject>();
            w.Posted += json => sent.Add(JObject.Parse(json));
            w.Web.OnNavigationCompleted(w.PageUrl!);
            w.Web.OnWebMessage("{\"type\":\"ready\"}");

            var clip = (string)sent.Single(o => (string?)o["type"] == "init")["modContent"]!["drift"]!["pools"]!["drift"]![0]!["url"]!;
            Assert.Equal("/__mod__/barks/fall_drift_1.mp3", clip);
            Assert.Equal(Path.Combine(dtrh, "barks", "fall_drift_1.mp3"), server.ResolveFile(clip));
            var image = sent.Single(o => (string?)o["type"] == "manifest")["images"]!.Single(i => (string?)i["name"] == "mod:my pic.png");
            Assert.Equal(Path.Combine(dtrh, "images", "my pic.png"), server.ResolveFile((string)image["url"]!));
            Assert.Null(server.ResolveFile("/__mod__/../../secret.json"));
            Assert.Null(server.ResolveFile("/__mod__/"));
            w.Close();

            CoreMods.ActiveModPackageProvider = () => null;
            Assert.Null(server.ResolveFile(clip));
        }
        finally
        {
            snapshot.Dispose();
            Directory.Delete(mod, true);
        }
    });
}
