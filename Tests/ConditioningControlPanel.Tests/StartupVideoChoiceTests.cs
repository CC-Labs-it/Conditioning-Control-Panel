using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using ConditioningControlPanel.Services.Video;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// ccp-bugs #1821 (7.4.5): a chosen start-up video whose file was moved used to fall back to a random
/// video without a word while Settings still showed its name. The fallback stays; the missing case is
/// told apart so the launch logs it and files one Inbox row, and every Settings writer says so.
/// </summary>
public class StartupVideoChoiceTests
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

    private static string AppDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "ConditioningControlPanel", "Localization")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "ConditioningControlPanel");
    }

    [Fact]
    public void Every_language_carries_the_four_lines_with_the_file_name_slot()
    {
        var files = Directory.GetFiles(Path.GetDirectoryName(SourceRoots.FindProductFile("Localization", "Languages", "en.json"))!, "*.json");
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

    [Fact]
    public void The_launch_and_both_settings_writers_use_the_one_rule()
    {
        var app = AppDir();
        var launch = File.ReadAllText(Path.Combine(app, "MainWindow", "MainWindow.UiUpdates.cs"));
        Assert.Contains("StartupVideoChoice.Decide(startupPath", launch);
        Assert.Contains("StartupVideoPick.ChosenMissing", launch);
        // Picking or clearing the video takes the Inbox row back.
        Assert.Equal(2, launch.Split("RemoveRow(Services.Video.StartupVideoChoice.InboxKey)").Length - 1);

        var load = File.ReadAllText(Path.Combine(app, "MainWindow", "MainWindow.Settings.cs"));
        Assert.Contains("GeneralSettingsSection.StartupVideoText(s.StartupVideoPath)", load);

        var page = File.ReadAllText(Path.Combine(app, "Views", "Controls", "AppSettings", "GeneralSettingsSection.xaml.cs"));
        Assert.Contains("TxtStartupVideo.Text = StartupVideoText(s.StartupVideoPath)", page);
        Assert.DoesNotContain("System.IO.Path.GetFileName(s.StartupVideoPath)", page);
    }
}
