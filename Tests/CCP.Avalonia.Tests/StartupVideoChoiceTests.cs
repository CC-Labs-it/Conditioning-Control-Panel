using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Startup;
using ConditioningControlPanel.Services.Video;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Port of WPF 7.4.7 <c>StartupVideoChoiceTests</c> (ccp-bugs #1821): a chosen start-up video whose file is gone still
/// lets a random one play, and now the launch logs it and files ONE Inbox row with a door to Settings > General, the
/// Settings line reads "Not found, pick it again", and picking or clearing the video takes the row back. The pure rule
/// tests run in <c>CCP.Core.Tests.StartupVideoChoiceTests</c> (the rule moved to Core).
/// </summary>
public sealed class StartupVideoChoiceTests
{
    [Fact]
    public void The_launch_and_both_settings_writers_use_the_one_rule()
    {
        var launch = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia", "Views", "Windows", "MainShellWindow.UiUpdates.cs"));
        Assert.Contains("StartupVideoChoice.Decide(startupPath", launch);
        Assert.Contains("StartupVideoPick.ChosenMissing", launch);
        Assert.Contains("FileStartupVideoMissingRow(startupPath!)", launch);

        var page = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia", "Views", "Controls", "AppSettings", "GeneralSettingsSection.axaml.cs"));
        Assert.Contains("TxtStartupVideo.Text = StartupVideoText(s.StartupVideoPath)", page);
        Assert.Contains("TxtStartupVideo.Text = StartupVideoText(CoreSettings.Current.StartupVideoPath)", page);
        Assert.DoesNotContain("System.IO.Path.GetFileName(s.StartupVideoPath)", page);
        // Picking or clearing the video takes the Inbox row back.
        Assert.Equal(2, page.Split("StartupLadder.Inbox.Remove(ConditioningControlPanel.Services.Video.StartupVideoChoice.InboxKey)").Length - 1);
    }

    [Fact]
    public void The_settings_line_names_the_file_says_random_or_says_not_found()
    {
        var file = Path.GetTempFileName();
        try
        {
            Assert.Equal(Loc.Get("label_random"), GeneralSettingsSection.StartupVideoText(null));
            Assert.Equal(Path.GetFileName(file), GeneralSettingsSection.StartupVideoText(file));
            File.Delete(file);
            Assert.Equal(Loc.GetF("startup_video_missing", Path.GetFileName(file)), GeneralSettingsSection.StartupVideoText(file));
        }
        finally { if (File.Exists(file)) File.Delete(file); }
    }

    [Fact]
    public Task A_missing_video_files_one_row_whose_card_opens_settings_and_a_pick_or_clear_takes_it_back() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        AmbientBeatLoopsTests.Setup();
        var previousProvider = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var st = CoreSettings.Current;
        (st.Welcomed, st.HasAcceptedAgeVerification, st.WhatMovedCardShown, st.AvatarEnabled) = (true, true, 1, false);
        var gone = Path.Combine(Path.GetTempPath(), "no-such-startup-clip-zp746.mp4");
        st.StartupVideoPath = gone;
        var picked = Path.GetTempFileName();
        MainShellWindow? shell = null;
        foreach (var stale in StartupLadder.Inbox.Items.Where(i => i.Key == StartupVideoChoice.InboxKey).ToList())
            StartupLadder.Inbox.Remove(stale.Key);
        try
        {
            shell = new MainShellWindow();
            shell.Show();
            Dispatcher.UIThread.RunJobs();

            shell.FileStartupVideoMissingRow(gone);
            shell.FileStartupVideoMissingRow(gone);
            var row = Assert.Single(StartupLadder.Inbox.Items, i => i.Key == StartupVideoChoice.InboxKey);
            Assert.Equal("\U0001F3AC", row.Glyph);
            Assert.Equal(Loc.Get("startup_video_missing_title"), row.Title);
            Assert.Equal(MainShellWindow.Summarise(Loc.GetF("startup_video_missing_body", "no-such-startup-clip-zp746.mp4")), row.Summary);

            // Opening the row shows the notice card with its door to Settings > General.
            row.Open!();
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(InboxNoticeCard.Open);
            InboxNoticeCard.Open!.Close();
            Dispatcher.UIThread.RunJobs();

            shell.ShowTab("appsettings");
            shell.AppSettingsPage!.FocusSection("general");
            Dispatcher.UIThread.RunJobs();
            var general = Assert.IsType<GeneralSettingsSection>(shell.AppSettingsPage.FindControl<GeneralSettingsSection>("SectionGeneral"));
            var txt = general.FindControl<TextBlock>("TxtStartupVideo")!;
            general.RelabelStartupVideo();
            Assert.Equal(Loc.GetF("startup_video_missing", "no-such-startup-clip-zp746.mp4"), txt.Text);

            // Picking a video takes the row back.
            general.ApplyPickedStartupVideo(picked);
            Assert.DoesNotContain(StartupLadder.Inbox.Items, i => i.Key == StartupVideoChoice.InboxKey);
            Assert.Equal(Path.GetFileName(picked), txt.Text);

            // So does clearing it.
            shell.FileStartupVideoMissingRow(gone);
            Assert.Contains(StartupLadder.Inbox.Items, i => i.Key == StartupVideoChoice.InboxKey);
            general.FindControl<Button>("BtnClearStartupVideo")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(StartupLadder.Inbox.Items, i => i.Key == StartupVideoChoice.InboxKey);
            Assert.Equal(Loc.Get("label_random"), txt.Text);
            Assert.Null(st.StartupVideoPath);
        }
        finally
        {
            shell?.Close();
            Dispatcher.UIThread.RunJobs();
            StartupLadder.Inbox.Remove(StartupVideoChoice.InboxKey);
            CoreSettings.ServiceProvider = previousProvider;
            if (File.Exists(picked)) File.Delete(picked);
        }
        return Task.CompletedTask;
    });

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
