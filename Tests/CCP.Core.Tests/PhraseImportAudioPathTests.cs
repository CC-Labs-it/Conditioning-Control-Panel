using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Companion;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>Row B51 (files review FL2): an imported phrase file could name a companion phrase's audio as a network
/// share, a drive path or a climb out of the audio folder, and every reader combined it with the folder unchecked.
/// Only a bare file name is accepted, on import and at use, and the import takes the mod caps (500 x 500).</summary>
public sealed class PhraseImportAudioPathTests
{
    private static readonly string[] BadEverywhere = { "../outside.mp3", "/etc/outside.mp3", "sub/x.mp3", "..", "." };
    private static readonly string[] BadOnWindows = { @"\\server\share\x.mp3", @"C:\Windows\x.wav", @"..\outside.mp3", "C:x.mp3", "ok.mp3:stream" };

    private static IEnumerable<string> Bad => OperatingSystem.IsWindows() ? BadEverywhere.Concat(BadOnWindows) : BadEverywhere;

    [Fact]
    public void Only_a_bare_file_name_is_a_phrase_audio_name()
    {
        Assert.Equal("ok.mp3", CompanionPhrase.BareFileName("ok.mp3"));
        Assert.Equal("my_phrase_1.wav", CompanionPhrase.BareFileName("my_phrase_1.wav"));
        Assert.Null(CompanionPhrase.BareFileName(null));
        Assert.Null(CompanionPhrase.BareFileName(""));
        foreach (var bad in Bad) Assert.Null(CompanionPhrase.BareFileName(bad));
    }

    [Fact]
    public void A_phrase_naming_a_file_outside_its_folder_has_no_audio()
    {
        var root = Directory.CreateTempSubdirectory("ccp-phrase-audio-").FullName;
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, "companion_audio")).FullName;
            File.WriteAllText(Path.Combine(root, "outside.mp3"), "x");
            File.WriteAllText(Path.Combine(folder, "inside.mp3"), "x");
            var outside = new CompanionPhrase { AudioFolder = folder, AudioFileName = "../outside.mp3" };
            Assert.False(outside.AudioFileExists);
            Assert.Null(outside.AudioFilePath);
            var inside = new CompanionPhrase { AudioFolder = folder, AudioFileName = "inside.mp3" };
            Assert.Equal(Path.Combine(folder, "inside.mp3"), inside.AudioFilePath);

            var custom = new[]
            {
                new CustomCompanionPhrase { Category = CompanionPhraseIds.VoiceLineCategory, AudioFileName = "../outside.mp3" },
                new CustomCompanionPhrase { Category = CompanionPhraseIds.VoiceLineCategory, AudioFileName = "inside.mp3" },
            };
            Assert.Equal(new[] { Path.Combine(folder, "inside.mp3") }, IdleVoiceLines.OwnClips(custom, folder, File.Exists));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void The_phrase_import_drops_any_audio_path_and_takes_the_mod_caps()
    {
        var root = Directory.CreateTempSubdirectory("ccp-phrase-import-").FullName;
        try
        {
            var phrases = new JArray();
            foreach (var bad in Bad) phrases.Add(new JObject { ["id"] = "bad", ["text"] = "bad", ["audioFileName"] = bad });
            phrases.Add(new JObject { ["id"] = "good", ["text"] = new string('a', 700), ["audioFileName"] = "good.mp3" });
            // 499 a-characters then an emoji: the cut must not keep half of it.
            phrases.Add(new JObject { ["id"] = "emoji", ["text"] = new string('b', 499) + "\U0001F600" + "tail" });
            for (int i = 0; i < 600; i++) phrases.Add(new JObject { ["id"] = "n" + i, ["text"] = "n" + i });
            var file = Path.Combine(root, "x.ccpphrases.json");
            File.WriteAllText(file, new JObject
            {
                ["schema"] = PhraseBackupService.Schema,
                ["phrases"] = new JObject { ["CustomCompanionPhrases"] = phrases },
            }.ToString());

            var s = new AppSettings();
            Assert.Equal(500, new PhraseBackupService().Import(s, file));

            Assert.Equal(500, s.CustomCompanionPhrases.Count);
            Assert.All(s.CustomCompanionPhrases.Where(p => p.Id == "bad"), p => Assert.Null(p.AudioFileName));
            var good = Assert.Single(s.CustomCompanionPhrases, p => p.Id == "good");
            Assert.Equal("good.mp3", good.AudioFileName);
            Assert.Equal(500, good.Text.Length);
            var emoji = Assert.Single(s.CustomCompanionPhrases, p => p.Id == "emoji");
            Assert.Equal(499, emoji.Text.Length);
            Assert.All(s.CustomCompanionPhrases, p => Assert.True(p.Text.Length <= 500));
        }
        finally { Directory.Delete(root, true); }
    }
}
