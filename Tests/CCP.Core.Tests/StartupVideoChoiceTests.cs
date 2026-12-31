using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using ConditioningControlPanel;
using ConditioningControlPanel.Services.Video;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// ccp-bugs #1821 (WPF 7.4.5, carried in 7.4.7): a chosen start-up video whose file was moved used to fall back to a
/// random video without a word while Settings still showed its name. The fallback stays; the missing case is told
/// apart so the launch logs it and files one Inbox row. The rule now lives in Core for both heads (lane zp746), so the
/// WPF rule tests run here too, on Windows and Linux, and the Core scheduler's start-up trigger obeys the same rule.
/// </summary>
public sealed class StartupVideoChoiceTests
{
    [Fact]
    public void Nothing_chosen_plays_a_random_video()
    {
        Assert.Equal(StartupVideoPick.Random, StartupVideoChoice.Decide(null, _ => true));
        Assert.Equal(StartupVideoPick.Random, StartupVideoChoice.Decide("", _ => true));
    }

    [Fact]
    public void A_chosen_file_that_is_there_plays()
        => Assert.Equal(StartupVideoPick.Chosen, StartupVideoChoice.Decide(@"D:\clips\mine.mp4", _ => true));

    [Fact]
    public void A_chosen_file_that_is_gone_is_its_own_answer()
    {
        Assert.Equal(StartupVideoPick.ChosenMissing, StartupVideoChoice.Decide(@"D:\clips\mine.mp4", _ => false));
        Assert.Equal(StartupVideoPick.ChosenMissing,
            StartupVideoChoice.Decide(@"D:\clips\mine.mp4", _ => throw new UnauthorizedAccessException()));
    }

    [Fact]
    public void The_real_file_check_tells_the_three_apart()
    {
        var file = Path.GetTempFileName();
        try
        {
            Assert.Equal(StartupVideoPick.Chosen, StartupVideoChoice.Decide(file, File.Exists));
            File.Delete(file);
            Assert.Equal(StartupVideoPick.ChosenMissing, StartupVideoChoice.Decide(file, File.Exists));
        }
        finally { if (File.Exists(file)) File.Delete(file); }
    }

    [Fact]
    public void The_inbox_key_is_the_wpf_key() => Assert.Equal("startupvideo:missing", StartupVideoChoice.InboxKey);

    [Fact]
    public void The_core_startup_trigger_reads_the_one_rule()
    {
        var src = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Core", "Services", "Video", "MandatoryVideoScheduler.cs"));
        var at = src.IndexOf("public bool TriggerStartup()", StringComparison.Ordinal);
        Assert.True(at > 0);
        var body = src[at..src.IndexOf("freezeBeforePreroll:", at, StringComparison.Ordinal)];
        Assert.Contains("StartupVideoChoice.Decide(path, System.IO.File.Exists)", body);
        Assert.DoesNotContain("System.IO.File.Exists(path)", body);
    }

    [Fact]
    public void Every_language_carries_the_four_lines_with_the_file_name_slot()
    {
        var files = Directory.GetFiles(Path.Combine(RepoRoot(), "CCP.Core", "Localization", "Languages"), "*.json");
        Assert.Equal(10, files.Length);
        foreach (var file in files)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var root = doc.RootElement;
            foreach (var key in new[] { "startup_video_missing", "startup_video_missing_title", "startup_video_missing_body", "startup_video_missing_action" })
            {
                Assert.True(root.TryGetProperty(key, out var v), $"{Path.GetFileName(file)} lacks {key}");
                var text = v.GetString() ?? "";
                Assert.False(string.IsNullOrWhiteSpace(text), $"{Path.GetFileName(file)} {key} is empty");
                Assert.DoesNotContain("\u2014", text);
                Assert.DoesNotContain("!", text);
            }
            Assert.Contains("{0}", root.GetProperty("startup_video_missing").GetString());
            Assert.Contains("{0}", root.GetProperty("startup_video_missing_body").GetString());
        }
    }

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
