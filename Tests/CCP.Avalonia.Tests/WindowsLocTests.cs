using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Newtonsoft.Json.Linq;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

public sealed class WindowsLocTests
{
    private static string BtnText(Button b) => b.Content is TextBlock t ? t.Text ?? "" : b.Content?.ToString() ?? "";

    private static Task RunIsolated(Action<LocalizationManager> body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var loc = LocalizationManager.Instance;
        var previous = loc.CurrentLanguage;
        var oldProvider = CoreSettings.ServiceProvider;
        var path = Path.Combine(Path.GetTempPath(), $"ccp-winloc-{Guid.NewGuid():N}.json");
        var service = new SettingsService(path);
        CoreSettings.ServiceProvider = () => service;
        try { body(loc); }
        finally
        {
            SettingsService.DisarmAllPendingSaves();
            CoreSettings.ServiceProvider = oldProvider;
            loc.SetLanguage(previous);
            Dispatcher.UIThread.RunJobs();
            if (File.Exists(path)) File.Delete(path);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public void PartAKeysExistInAllTenLanguages()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "Localization", "Languages");
        if (!Directory.Exists(dir)) dir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "CCP.Core", "Localization", "Languages"));
        var files = Directory.GetFiles(dir, "*.json");
        Assert.Equal(10, files.Length);
        var dicts = files.ToDictionary(f => Path.GetFileNameWithoutExtension(f), f => JObject.Parse(File.ReadAllText(f)));
        var keys = new[]
        {
            "achievement_unlocked", "btn_done", "btn_close", "btn_got_it", "btn_delete", "btn_add_2", "btn_clear",
            "btn_import", "fr8_wizard_title", "title_audio_layers", "setting_volume", "audio_player_picker_filter",
            "programs_browse_header", "label_loading_2", "login_welcome", "btn_previous", "btn_next",
            "fr8_wizard_step_of", "toast_legacy_calibration_action", "btn_yes", "btn_no", "tab_gradedintake",
            "lb_tooltip_offline", "modpicker_status_done", "leash_step_done", "shop_sheet_to_go", "label_paused",
            "label_badge_earned",
        };
        foreach (var key in keys)
        {
            foreach (var (lang, json) in dicts) Assert.True(json[key] != null, $"Missing key '{key}' in {lang}.json");
            Assert.NotEqual(dicts["en"][key]?.ToString(), dicts[key == "lb_tooltip_offline" ? "fr" : "de"][key]?.ToString());
        }
    }

    [Fact]
    public Task StandaloneWindowsFollowGermanLocalization() => RunIsolated(loc =>
    {
        var wins = new List<Window>();
        T Track<T>(T w) where T : Window { wins.Add(w); return w; }
        try
        {
            loc.SetLanguage("de");
            Dispatcher.UIThread.RunJobs();
            Assert.NotEqual("Done", Loc.Get("btn_done"));
            Assert.Equal(Loc.Get("achievement_unlocked"), Track(new AchievementPopup("Test", "Flavor", "")).FindControl<TextBlock>("TxtHeaderText")!.Text);
            Assert.Equal(Loc.Get("btn_done"), BtnText(Track(new CornerGifWindow()).FindControl<Button>("BtnClose")!));
            var intro = Track(new FeatureIntroPopup(FeatureIntros.All["lockdown"]));
            Assert.Equal(Loc.Get("btn_close"), AutomationProperties.GetName(intro.FindControl<Button>("BtnCloseX")!));
            Assert.Equal(Loc.Get("btn_got_it"), BtnText(intro.FindControl<Button>("BtnDismiss")!));
            var settings = new FeatureSettingsPopup();
            Track(new Window { Content = settings }).Show();
            Assert.Equal(Loc.Get("btn_delete"), BtnText(settings.FindControl<Button>("BtnDelete")!));
            Assert.Equal(Loc.Get("btn_done"), BtnText(settings.FindControl<Button>("BtnDone")!));
            settings.LoadEvent(new TimelineEvent { FeatureId = "subliminal", EventType = TimelineEventType.Start }, 60, new List<string>());
            var phraseBtns = settings.FindControl<StackPanel>("SettingsPanel")!.GetVisualDescendants().OfType<Button>().Select(BtnText).ToList();
            Assert.Contains(Loc.Get("btn_add_2"), phraseBtns);
            Assert.Contains(Loc.Get("btn_clear"), phraseBtns);
            Assert.Equal(Loc.Get("fr8_wizard_title"), Track(new FirstRunWizard()).Title);
            CoreSettings.Current.AudioLayers = new List<AudioLayerTrack> { new() { Path = "track.mp3", Volume = 70, Enabled = true } };
            var audio = Track(new LayeredAudioWindow());
            audio.Show();
            Assert.Equal(Loc.Get("title_audio_layers"), audio.Title);
            Assert.Equal(Loc.Get("title_audio_layers"), audio.GetVisualDescendants().OfType<IconLabel>().First().Label.Text);
            Assert.Equal(Loc.Get("btn_done"), BtnText(audio.FindControl<Button>("BtnClose")!));
            Assert.Contains(audio.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == Loc.Get("setting_volume"));
            var prog = Track(new ProgramsIntroPopup(null));
            Assert.Equal(Loc.Get("programs_browse_header"), prog.Title);
            Assert.Equal(Loc.Get("btn_got_it"), BtnText(prog.FindControl<Button>("BtnDismiss")!));
            Assert.Equal(Loc.Get("label_loading_2"), Track(new SplashScreen()).Title);
            var tutorial = Track(new TutorialOverlay());
            Assert.Equal(Loc.Get("login_welcome"), tutorial.FindControl<TextBlock>("TxtTitle")!.Text);
            Assert.Equal(Loc.Get("btn_previous"), BtnText(tutorial.FindControl<Button>("BtnPrevious")!));
            Assert.Equal(Loc.Get("btn_next"), BtnText(tutorial.FindControl<Button>("BtnNext")!));
            tutorial.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Loc.GetF("fr8_wizard_step_of", 1, 6), tutorial.FindControl<TextBlock>("TxtStepCounter")!.Text);
            var cal = Track(new WebcamCalibrationWindow());
            Assert.Equal(Loc.Get("btn_close"), BtnText(cal.FindControl<Button>("BtnErrorClose")!));
            Assert.Equal(Loc.Get("toast_legacy_calibration_action"), BtnText(cal.FindControl<Button>("BtnVerifyRecalibrate")!));
            Assert.Equal(Loc.Get("btn_done"), BtnText(cal.FindControl<Button>("BtnVerifyDone")!));
            Assert.Equal(Loc.Get("btn_close"), BtnText(Track(new WebcamGazeTrackerWindow()).FindControl<Button>("BtnErrorClose")!));
            Assert.Equal(Loc.Get("btn_close"), BtnText(Track(new WebcamQuickRecalWindow()).FindControl<Button>("BtnErrorClose")!));
            Assert.Equal(Loc.Get("tab_gradedintake"), Track(new IntakeHostWindow()).Title);
        }
        finally { foreach (var w in wins) try { w.Close(); } catch (InvalidOperationException) { /* swallow: window already closed */ } }
    });

    [Fact]
    public Task ShellPartialsFollowLocalization() => RunIsolated(loc =>
    {
        var oldSessions = AvApp.Sessions;
        MainShellWindow? shell = null;
        SessionRunner? runner = null;
        try
        {
            shell = new MainShellWindow();
            shell.Show();
            var home = shell.Named<SettingsTabView>("SettingsTab")!;
            var status = home.FindControl<TextBlock>("TxtBrowserStatus")!;
            CoreSettings.Current.OfflineMode = true;
            shell.SyncOfflineModeState();
            loc.SetLanguage("fr");
            Dispatcher.UIThread.RunJobs();
            Assert.NotEqual("Offline", Loc.Get("lb_tooltip_offline"));
            Assert.Equal($"● {Loc.Get("lb_tooltip_offline")}", status.Text);
            Assert.Equal(Loc.Get("tooltip_disabled_in_offline_mode"), ToolTip.GetTip(home.FindControl<RadioButton>("RbHypnoTube")!));
            CoreSettings.Current.OfflineMode = false;
            shell.SyncOfflineModeState();
            loc.SetLanguage("de");
            Dispatcher.UIThread.RunJobs();
            Assert.NotEqual("Done", Loc.Get("btn_done"));
            Assert.Equal($"● {Loc.Get("modpicker_status_done")}", status.Text);
            runner = AvApp.Sessions = new SessionRunner(new SessionLogService());
            shell.StartSession(new Session { Id = "loc_pause_test", Name = "Test", DurationMinutes = 1 });
            runner.Pause();
            shell.RemoteOverlayTick();
            Assert.Contains(Loc.Get("label_paused"), shell.Named<TextBlock>("TxtRemoteSessionTime")!.Text);
        }
        finally { runner?.Stop(); AvApp.Sessions = oldSessions; shell?.MarkExitRequestedForTest(); shell?.Close(); }
    });
}
