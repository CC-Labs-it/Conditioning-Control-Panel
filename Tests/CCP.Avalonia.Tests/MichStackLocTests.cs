using System;
using System.IO;
using System.Runtime.CompilerServices;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Lobby;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Player texts that came in with Mich's stack (#6780, #6782) in English only: the Lobby's join warnings and
/// busy badge, the Racing Thoughts and T&amp;C folder picker title and the built-in voice calibration result. Each one
/// is a key in all ten language files and the code reads it through Loc.</summary>
public sealed class MichStackLocTests
{
    private static readonly string[] AllLanguages = { "de", "en", "es", "fr", "it", "ja", "ko", "pt-BR", "ru", "zh-CN" };

    private static readonly string[] NewKeys =
    {
        "lobby_goon_host_failed", "lobby_goon_join_failed", "lobby_race_bad_link", "lobby_race_join_failed",
        "lobby_remote_browser_failed", "lobby_remote_no_link", "lobby_remote_taken", "lobby_remote_account_updated",
        "lobby_remote_join_failed", "lobby_badge_in_session", "lobby_badge_in_session_tip", "media_folder_picker_title",
        "she_wake_cal_done_builtin",
    };

    private static string RepoRoot([CallerFilePath] string file = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", ".."));

    [Fact]
    public void EveryNewKeyExistsAndIsNonEmptyInAllTenLanguages()
    {
        var dir = Path.Combine(RepoRoot(), "CCP.Core", "Localization", "Languages");
        Assert.Equal(10, Directory.GetFiles(dir, "*.json").Length);
        foreach (var lang in AllLanguages)
        {
            var json = JObject.Parse(File.ReadAllText(Path.Combine(dir, lang + ".json")));
            foreach (var key in NewKeys)
                Assert.False(string.IsNullOrWhiteSpace((string?)json[key]), $"{lang}.json missing or empty key '{key}'");
        }
    }

    [Theory]
    [InlineData("CCP.Avalonia/Views/Tabs/AvailableSubjectsTabView.axaml.cs", "Could not join remote session", "lobby_remote_join_failed")]
    [InlineData("CCP.Avalonia/Views/Tabs/AvailableSubjectsTabView.axaml.cs", "\"In session\"", "lobby_badge_in_session")]
    [InlineData("CCP.Avalonia/Views/Games/GameWindow.GlassroadPictures.cs", "\"Pick a folder of pictures or videos\"", "media_folder_picker_title")]
    [InlineData("CCP.Avalonia/Views/Games/GameWindow.Tc.Media.cs", "\"Pick a folder of pictures or videos\"", "media_folder_picker_title")]
    [InlineData("CCP.Core/Services/Speech/SpeechEngine.cs", "Calibrated built-in voice", "she_wake_cal_done_builtin")]
    public void TheCodeReadsTheKeyInsteadOfTheEnglishLine(string file, string english, string key)
    {
        var src = File.ReadAllText(Path.Combine(RepoRoot(), file));
        Assert.DoesNotContain(english, src, StringComparison.Ordinal);
        Assert.Contains("\"" + key + "\"", src, StringComparison.Ordinal);
    }

    [Fact]
    public void TheBusyBadgeSpeaksThePlayersLanguage()
    {
        var loc = LocalizationManager.Instance;
        var prev = loc.CurrentLanguage;
        try
        {
            loc.SetLanguage("de");
            var playing = new LobbyCardView(
                new LobbyRow { Game = LobbyGame.Remote, State = LobbyRowState.Playing, Key = null, HostName = "BusySub", RemoteTier = "full" },
                LobbyGates.From(true, false, false));
            Assert.True(playing.ShowStatusBadge);
            Assert.Equal(Loc.Get("lobby_badge_in_session"), playing.StatusBadgeText);
            Assert.NotEqual("In session", playing.StatusBadgeText);
            Assert.Equal(Loc.Get("lobby_badge_in_session_tip"), playing.StatusBadgeTip);
        }
        finally { loc.SetLanguage(prev); }
    }
}
