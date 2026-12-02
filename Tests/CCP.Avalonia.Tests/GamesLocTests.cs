using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class GamesLocTests
{
    private static readonly string[] AllLanguages = { "de", "en", "es", "fr", "it", "ja", "ko", "pt-BR", "ru", "zh-CN" };

    private static readonly string[] NewKeys =
    {
        "br_word_drop", "br_word_relax", "br_word_let_go", "br_word_sink",
        "race_err_no_audio", "race_load_track_title", "race_filter_audio",
        "race_err_not_found", "race_err_open", "race_err_decode_timeout", "race_err_decode",
    };

    private static string LanguagesDir([CallerFilePath] string file = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", "..", "CCP.Core", "Localization", "Languages"));

    private static void WithLanguage(string lang, Action body)
    {
        var loc = LocalizationManager.Instance;
        var prev = loc.CurrentLanguage;
        try { loc.SetLanguage(lang); body(); }
        finally { loc.SetLanguage(prev); }
    }

    private static void EnsureHeadless()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    [Fact]
    public void AllNewKeysExistAndAreNonEmptyInAllTenLanguages()
    {
        var dir = LanguagesDir();
        foreach (var lang in AllLanguages)
        {
            var json = JObject.Parse(File.ReadAllText(Path.Combine(dir, lang + ".json")));
            foreach (var key in NewKeys)
                Assert.False(string.IsNullOrWhiteSpace((string?)json[key]), $"{lang}.json missing or empty key '{key}'");
        }
    }

    [Fact]
    public void BreakoutPresetWordsUseLocalizedStringsInGerman() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureHeadless();
        var prevSettings = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var root = Directory.CreateTempSubdirectory("games-loc-br-").FullName;
        try
        {
            service.Current.SubliminalPool.Clear();
            service.Current.KeywordTriggers.Clear();
            using var server = new WebAssetServer(root);
            WithLanguage("de", () =>
            {
                var w = new GameWindow(GameWindow.Games[GameWindow.BreakoutDemoId]);
                try
                {
                    w.Load(server);
                    w.Show();
                    var sent = new List<JObject>();
                    w.Posted += json => sent.Add(JObject.Parse(json));
                    w.Web.OnNavigationCompleted(w.PageUrl!);
                    w.Web.OnWebMessage("{\"type\":\"media-request\",\"reqId\":\"loc1\",\"station\":\"breakout\",\"count\":4}");
                    var until = DateTime.UtcNow.AddSeconds(10);
                    while (sent.Count < 1 && DateTime.UtcNow < until) Dispatcher.UIThread.RunJobs();
                    var words = Assert.Single(sent)["words"]!.Select(x => (string?)x["text"]).ToArray();
                    var expected = new[] { "br_word_drop", "br_word_relax", "br_word_let_go", "br_word_sink" }
                        .Select(Loc.Get).ToArray();
                    Assert.Equal(expected, words);
                    Assert.NotEqual(new[] { "Drop", "Relax", "Let Go", "Sink" }, words);
                }
                finally { w.Close(); }
            });
        }
        finally
        {
            service.SealForReset();
            CoreSettings.ServiceProvider = prevSettings;
            Directory.Delete(root, true);
        }
    });

    [Fact]
    public void RaceTrackErrorsUseLocalizedStringsInGerman()
    {
        WithLanguage("de", () =>
        {
            Assert.Equal(Loc.Get("race_err_no_audio"), GameWindow.RaceNoAudioMessage);
            Assert.NotEqual("audio playback is not available on this machine", GameWindow.RaceNoAudioMessage);

            using var player = new RaceTrackPlayer();
            var missing = Path.Combine(Path.GetTempPath(), "ccp-missing-" + Guid.NewGuid().ToString("N") + ".mp3");
            var notFound = Assert.Throws<FileNotFoundException>(() => player.Load(missing));
            Assert.Equal(Loc.Get("race_err_not_found"), notFound.Message);
            Assert.NotEqual("Track file not found", notFound.Message);

            var decode = Assert.Throws<InvalidDataException>(() => RaceTrackPlayer.ReadMono16(new byte[64]));
            Assert.Equal(Loc.Get("race_err_decode"), decode.Message);
            Assert.NotEqual("the track would not decode", decode.Message);

            Assert.NotEqual("the track would not open", Loc.Get("race_err_open"));
            Assert.NotEqual("race_err_open", Loc.Get("race_err_open"));
            Assert.NotEqual("the track took too long to decode", Loc.Get("race_err_decode_timeout"));
            Assert.NotEqual("race_err_decode_timeout", Loc.Get("race_err_decode_timeout"));
        });
    }

    [Fact]
    public void RaceTrackPickerOptionsUseLocalizedStrings()
    {
        WithLanguage("de", () =>
        {
            var opts = GameWindow.RaceTrackPickerOptions();
            Assert.Equal(Loc.Get("race_load_track_title"), opts.Title);
            Assert.NotEqual("Load a track", opts.Title);
            Assert.Equal(Loc.Get("race_filter_audio"), opts.FileTypeFilter![0].Name);
        });
        WithLanguage("ja", () =>
        {
            var opts = GameWindow.RaceTrackPickerOptions();
            Assert.Equal(Loc.Get("race_filter_audio"), opts.FileTypeFilter![0].Name);
            Assert.NotEqual("Audio", opts.FileTypeFilter[0].Name);
        });
    }

    [Fact]
    public void GameWindowAndCloudTitlesMatchLocInGerman() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureHeadless();
        var root = Directory.CreateTempSubdirectory("games-loc-win-").FullName;
        try
        {
            using var server = new WebAssetServer(root);
            WithLanguage("de", () =>
            {
                var loom = new GameWindow(GameWindow.Games["loom"]);
                var jd = new GameWindow(GameWindow.Games[GameWindow.JustDropId]);
                using var cloud = new RaceCloudWindow(new Uri("https://bambicloud.com/"), _ => true);
                try
                {
                    Assert.Equal(Loc.Get("billboard_loom_title"), loom.Title);
                    jd.Load(server);
                    jd.Show();
                    Dispatcher.UIThread.RunJobs();
                    Assert.Contains(jd.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == Loc.Get("jd_door_title"));
                    Assert.Equal(Loc.Get("btn_bambicloud"), cloud.Window.Title);
                }
                finally { loom.Close(); jd.Close(); }
            });
        }
        finally { Directory.Delete(root, true); }
    });
}
