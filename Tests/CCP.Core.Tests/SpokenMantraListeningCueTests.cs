using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using ConditioningControlPanel;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Speech;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>main-sync 209659be8 (ccp-bugs #841): the tube shows the "listening" cue while a spoken
/// mantra's mic is open, for the first listen and the retry, and hides it after each.</summary>
public sealed class SpokenMantraListeningCueTests
{
    /// <summary>ccp-bugs #2035: mantras saved into the mod being worn are there at once, not after a restart.</summary>
    [Fact]
    public void MantrasSavedIntoTheWornModAreReadAgain()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-mantra-edit-").FullName;
        var audio = Path.Combine(dir, "resources", "sounds", "companion_audio");
        Directory.CreateDirectory(audio);
        var file = Path.Combine(audio, "mantras.json");
        var (pkg, id) = (CoreMods.ActiveModPackageProvider, CoreMods.ActiveModIdProvider);
        var modId = "edit-test-" + Guid.NewGuid().ToString("N");
        CoreMods.ActiveModIdProvider = () => modId;
        CoreMods.ActiveModPackageProvider = () => new ModPackage(new ModManifest { Id = modId }, dir, isBuiltIn: false);
        try
        {
            void Save(string phrase, int minute)
            {
                File.WriteAllText(file, "{\"mantras\":[{\"id\":\"m1\",\"phrase\":\"" + phrase + "\",\"promptText\":\"Say it\"}]}");
                File.SetLastWriteTimeUtc(file, new DateTime(2026, 1, 1, 0, minute, 0, DateTimeKind.Utc));
            }
            var voice = new MantraVoiceService();
            Assert.Null(voice.NextMantra());
            Save("first", 1);
            Assert.Equal("first", voice.NextMantra()!.Phrase);
            Save("second", 2);
            Assert.Equal("second", voice.NextMantra()!.Phrase);
        }
        finally
        {
            (CoreMods.ActiveModPackageProvider, CoreMods.ActiveModIdProvider) = (pkg, id);
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task EveryListenIsWrappedInTheListeningCue()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-mantra-cue-").FullName;
        var audio = Path.Combine(dir, "resources", "sounds", "companion_audio");
        Directory.CreateDirectory(audio);
        File.WriteAllText(Path.Combine(audio, "mantras.json"),
            "{\"mantras\":[{\"id\":\"m1\",\"phrase\":\"good girl\",\"promptText\":\"Say it\"}]}");
        var (pkg, id) = (CoreMods.ActiveModPackageProvider, CoreMods.ActiveModIdProvider);
        var modId = "cue-test-" + Guid.NewGuid().ToString("N");
        CoreMods.ActiveModIdProvider = () => modId;
        CoreMods.ActiveModPackageProvider = () => new ModPackage(new ModManifest { Id = modId }, dir, isBuiltIn: false);
        try
        {
            var log = new List<string>();
            var host = new SpokenMantraHost
            {
                Delay = (_, _) => Task.CompletedTask,
                ShowListening = p => log.Add("show:" + p),
                HideListening = () => log.Add("hide"),
                Recognize = (p, _) =>
                {
                    log.Add("listen");
                    return Task.FromResult(new PhraseResult { TimedOut = true });   // a miss: one retry
                },
            };
            await SpokenMantra.RunAsync(new MantraVoiceService(), host);
            Assert.Equal(new[] { "show:good girl", "listen", "hide", "show:good girl", "listen", "hide" }, log);
        }
        finally
        {
            (CoreMods.ActiveModPackageProvider, CoreMods.ActiveModIdProvider) = (pkg, id);
            Directory.Delete(dir, true);
        }
    }
}
