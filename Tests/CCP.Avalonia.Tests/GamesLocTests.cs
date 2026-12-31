using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Newtonsoft.Json.Linq;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

public sealed class GamesLocTests
{
    private static readonly string[] AllLanguages = { "de", "en", "es", "fr", "it", "ja", "ko", "pt-BR", "ru", "zh-CN" };

    private static readonly string[] NewKeys =
    {
        "race_err_no_audio", "race_load_track_title", "race_filter_audio",
        "race_err_not_found", "race_err_open", "race_err_decode_timeout", "race_err_decode",
        "video_attention_default_target", "video_attention_mercy", "video_attention_troll",
        "video_attention_fail", "takeover_announcer_eyebrow", "speak_cue_eyebrow",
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
    public void GameWindowAndCloudTitlesStayWpfsLiteralsInGerman() => AvaloniaTestDispatcher.Run(() =>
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
                    // WPF hard-codes each host's WindowTitle in English (LoomHostService.cs:62, JustDropHostService.cs:128
                    // shown again in its chrome strip, RaceCloudWindow.cs:134), so no language moves them.
                    Assert.Equal("The Loom", loom.Title);
                    jd.Load(server);
                    jd.Show();
                    Dispatcher.UIThread.RunJobs();
                    Assert.Contains(jd.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Just Drop");
                    Assert.Equal("BambiCloud", cloud.Window.Title);
                }
                finally { loom.Close(); jd.Close(); }
            });
        }
        finally { Directory.Delete(root, true); }
    });

    [Fact]
    public void TakeoverAnnouncerEyebrowUsesLocalizedStringInGerman() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureHeadless();
        WithLanguage("de", () =>
        {
            var window = new TakeoverAnnouncerWindow(live: true);
            try
            {
                window.Display("FLASH");
                Assert.Equal(Loc.Get("takeover_announcer_eyebrow"), window.Eyebrow!.Text);
                Assert.NotEqual("TAKEOVER", window.Eyebrow!.Text);
            }
            finally { window.Close(); }
        });
    });

    [Fact]
    public void SpeakCueEyebrowUsesLocalizedStringInGerman() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureHeadless();
        var (prepare, alpha, composited) = (SpeakCueOverlay.Prepare, SpeakCueOverlay.ApplyAlpha, SpeakCueOverlay.Composited);
        SpeakCueOverlay.Prepare = (_, _) => true;
        SpeakCueOverlay.Composited = () => true;   // a Linux runner has no compositing X server; the cue would be skipped
        SpeakCueOverlay.ApplyAlpha = (_, _) => { };
        try
        {
            WithLanguage("de", () =>
            {
                try
                {
                    SpeakCueOverlay.ShowCue("Say YES");
                    var eyebrow = SpeakCueOverlay.Active!.GetLogicalDescendants().OfType<OutlinedTextBlock>().Select(t => t.Text).First();
                    Assert.Equal(Loc.Get("speak_cue_eyebrow"), eyebrow);
                    Assert.NotEqual("SAY IT", eyebrow);
                }
                finally { SpeakCueOverlay.CloseActive(); }
            });
        }
        finally { (SpeakCueOverlay.Prepare, SpeakCueOverlay.ApplyAlpha, SpeakCueOverlay.Composited) = (prepare, alpha, composited); }
    });

    [Fact]
    public void MandatoryVideoAttentionDefaultTargetUsesLocalizedStringInGerman()
    {
        WithLanguage("de", () =>
        {
            var text = MandatoryVideoOverlay.PickAttentionTargetText(new Dictionary<string, bool>(), new Random(0));
            Assert.Equal(MandatoryVideoScheduler.FormatTriggerText(Loc.Get("video_attention_default_target")), text);
            Assert.NotEqual(MandatoryVideoScheduler.FormatTriggerText("CLICK ME"), text);
        });
    }

    [Theory]
    [InlineData(AttentionVerdict.Mercy, "video_attention_mercy", "BAMBI GETS MERCY")]
    [InlineData(AttentionVerdict.Troll, "video_attention_troll", "NICE TRY!\nWATCH AGAIN \U0001F61C")]
    [InlineData(AttentionVerdict.Fail, "video_attention_fail", "MISSED IT!\nTRY AGAIN")]
    public void MandatoryVideoVerdictMessagesUseLocalizedStringsInGerman(AttentionVerdict verdict, string key, string english) => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureHeadless();
        var modsProp = typeof(AvApp).GetProperty(nameof(AvApp.Mods), BindingFlags.Static | BindingFlags.NonPublic)!;
        var prevMods = modsProp.GetValue(null);
        modsProp.SetValue(null, null);
        try
        {
            WithLanguage("de", () =>
            {
                var overlay = new MandatoryVideoOverlay(null);
                try
                {
                    overlay.ShowMessage(verdict, 60_000, () => { });
                    var text = ((TextBlock)Assert.Single(overlay.Messages).Content!).Text;
                    Assert.Equal(Loc.Get(key), text);
                    Assert.NotEqual(english, text);
                }
                finally
                {
                    foreach (var w in overlay.Messages.ToList()) w.Close();
                }
            });
        }
        finally { modsProp.SetValue(null, prevMods); }
    });
}
