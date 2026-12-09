using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The Takeover voice hint shows what WPF 7.4.5 shows in every state. The expected hint comes from
/// <see cref="WpfHint"/>, a line-for-line copy of WPF's two writers (MainWindow.Autonomy.cs:502-534
/// RefreshAutonomyVoiceHint and :751-768 UpdateVoiceModeHints) and of who calls them: startup, the
/// "Surprise me with mantras" switch and a preset load refresh; the Settings > Devices wake word and
/// push-to-talk switches write text only; opening the tab writes nothing. The actual hint is read
/// off the real shell after each real toggle and after each tab reopen.
/// </summary>
[Collection(RunsAloneCollection.Name)]
public sealed class TakeoverVoiceHintParityTests
{
    /// <summary>WPF's hint, kept as WPF keeps it: one text, one colour, two writers.</summary>
    private sealed class WpfHint
    {
        public string Key = "takeover_voice_hint_off";
        public bool Amber;

        private static string Unavailable(bool mic, CoreSpeechModelStatus model) =>
            !mic ? "takeover_voice_hint_no_mic"
            : model == CoreSpeechModelStatus.LoadFailed ? "takeover_voice_hint_model_failed"
            : "takeover_voice_hint_model_missing";

        // MainWindow.Autonomy.cs:502-534.
        public void RefreshAutonomyVoiceHint(AppSettings s, bool available, bool mic, CoreSpeechModelStatus model)
        {
            bool on = s.AutonomyCanTriggerVoiceCommand && s.MicConsentGiven;
            if (on && !available) { Amber = true; Key = Unavailable(mic, model); return; }
            if (on && (s.SpeechWakeWordEnabled || s.SpeechPushToTalkEnabled)) { Amber = true; Key = "takeover_voice_hint_paused_mic"; return; }
            Amber = false;
            Key = on ? "takeover_voice_hint_on" : "takeover_voice_hint_off";
        }

        // MainWindow.Autonomy.cs:751-768: the text only.
        public void UpdateVoiceModeHints(bool available, bool mic, CoreSpeechModelStatus model) =>
            Key = available ? "takeover_voice_hint_offline_mic" : Unavailable(mic, model);
    }

    public static TheoryData<bool, bool, CoreSpeechModelStatus, bool> States => new()
    {
        // speech available, microphone present, model status, "Surprise me with mantras" on
        { true, true, CoreSpeechModelStatus.Ok, true },
        { true, true, CoreSpeechModelStatus.Ok, false },
        { false, false, CoreSpeechModelStatus.NotProbed, true },
        { false, false, CoreSpeechModelStatus.NotProbed, false },
        { false, true, CoreSpeechModelStatus.NoModelFound, true },
        { false, true, CoreSpeechModelStatus.NoModelFound, false },
        { false, true, CoreSpeechModelStatus.LoadFailed, true },
        { false, true, CoreSpeechModelStatus.LoadFailed, false },
    };

    [Theory]
    [MemberData(nameof(States))]
    public Task Hint_matches_wpf_after_every_toggle_and_reopen(bool available, bool mic, CoreSpeechModelStatus model, bool voiceOn) =>
        AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var s = CoreSettings.Current;
        var saved = (s.AutonomyCanTriggerVoiceCommand, s.MicConsentGiven, s.SpeechWakeWordEnabled, s.SpeechPushToTalkEnabled);
        var speech = (CoreSpeech.IsAvailableProvider, CoreSpeech.HasCaptureDeviceProvider, CoreSpeech.ModelStatusProvider);
        var premium = CoreEntitlement.HasPremiumProvider;
        MainShellWindow? shell = null;
        try
        {
            CoreEntitlement.HasPremiumProvider = () => true;
            CoreSpeech.IsAvailableProvider = () => available;
            CoreSpeech.HasCaptureDeviceProvider = () => mic;
            CoreSpeech.ModelStatusProvider = () => model;
            (s.AutonomyCanTriggerVoiceCommand, s.MicConsentGiven, s.SpeechWakeWordEnabled, s.SpeechPushToTalkEnabled) = (voiceOn, true, false, false);

            var wpf = new WpfHint();
            void WpfRefresh() => wpf.RefreshAutonomyVoiceHint(s, available, mic, model);
            void WpfModes() => wpf.UpdateVoiceModeHints(available, mic, model);

            shell = new MainShellWindow();
            shell.Show();
            WpfRefresh();   // startup LoadSettings
            shell.ShowTab("bambitakeover");
            Dispatcher.UIThread.RunJobs();
            var tab = shell.GetLogicalDescendants().OfType<BambiTakeoverTabView>().Single();
            var hint = tab.FindControl<TextBlock>("TxtAutonomyVoiceHint")!;
            var devices = shell.AppSettingsPage!.SectionDevices;
            devices.AskMicConsent = () => Task.FromResult(true);
            devices.AskAlwaysOn = () => Task.FromResult(true);
            var wake = devices.FindControl<CheckBox>("ChkSpeechWakeWord")!;
            var ptt = devices.FindControl<CheckBox>("ChkSpeechPushToTalk")!;
            var voice = tab.FindControl<CheckBox>("ChkAutonomyVoice")!;
            var presets = shell.GetLogicalDescendants().OfType<PresetsTabView>().Single();

            void Check(string step)
            {
                Dispatcher.UIThread.RunJobs();
                var colour = Assert.IsAssignableFrom<ISolidColorBrush>(hint.Foreground).Color;
                Assert.True(Loc.Get(wpf.Key) == hint.Text,
                    $"{step}: WPF shows {wpf.Key}, this head shows \"{hint.Text}\" (available {available}, mic {mic}, {model}, voice {voiceOn}, wake {s.SpeechWakeWordEnabled}, ptt {s.SpeechPushToTalkEnabled})");
                Assert.True((wpf.Amber ? Color.FromRgb(0xFF, 0xC1, 0x07) : Color.FromRgb(0x88, 0x88, 0x88)) == colour,
                    $"{step}: WPF paints {(wpf.Amber ? "amber" : "grey")}, this head paints {colour}");
            }
            void Reopen(string step)
            {
                shell.ShowTab("presets");
                Dispatcher.UIThread.RunJobs();
                shell.ShowTab("bambitakeover");
                Check(step + ", tab reopened");
            }
            void Toggle(CheckBox box, bool on, Action wpfWriter, string step)
            {
                box.IsChecked = on;
                Dispatcher.UIThread.RunJobs();
                // The switch really stuck (a refused one writes nothing on either head).
                Assert.Equal(on, ReferenceEquals(box, wake) ? s.SpeechWakeWordEnabled
                    : ReferenceEquals(box, ptt) ? s.SpeechPushToTalkEnabled : s.AutonomyCanTriggerVoiceCommand);
                wpfWriter();
                Check(step);
                Reopen(step);
            }

            Check("startup");
            Reopen("startup");
            Toggle(wake, true, WpfModes, "wake word on");
            Toggle(ptt, true, WpfModes, "push-to-talk on");
            Toggle(voice, !voiceOn, WpfRefresh, "surprise mantras flipped");
            Toggle(voice, voiceOn, WpfRefresh, "surprise mantras back");
            Toggle(wake, false, WpfModes, "wake word off");
            // A preset load runs WPF LoadSettings, which refreshes the hint.
            Assert.True(presets.LoadPreset(Preset.FromSettings(s, "Same as now", "")));
            WpfRefresh();
            Check("preset loaded");
            Reopen("preset loaded");
            Toggle(ptt, false, WpfModes, "push-to-talk off");
            Assert.Equal((false, false), (s.SpeechWakeWordEnabled, s.SpeechPushToTalkEnabled));
        }
        finally
        {
            shell?.StopVoiceInput();
            shell?.Close();
            Dispatcher.UIThread.RunJobs();
            TakeoverVoiceHint.ResetForTests();
            CoreEntitlement.HasPremiumProvider = premium;
            (CoreSpeech.IsAvailableProvider, CoreSpeech.HasCaptureDeviceProvider, CoreSpeech.ModelStatusProvider) = speech;
            (s.AutonomyCanTriggerVoiceCommand, s.MicConsentGiven, s.SpeechWakeWordEnabled, s.SpeechPushToTalkEnabled) = saved;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public void Writers_pick_the_wpf_keys()
    {
        var s = new AppSettings { AutonomyCanTriggerVoiceCommand = true, MicConsentGiven = true };
        Assert.Equal(("takeover_voice_hint_on", false), TakeoverVoiceHint.Refresh(s, true, true, CoreSpeechModelStatus.Ok));
        s.SpeechPushToTalkEnabled = true;
        Assert.Equal(("takeover_voice_hint_paused_mic", true), TakeoverVoiceHint.Refresh(s, true, true, CoreSpeechModelStatus.Ok));
        Assert.Equal(("takeover_voice_hint_model_failed", true), TakeoverVoiceHint.Refresh(s, false, true, CoreSpeechModelStatus.LoadFailed));
        s.MicConsentGiven = false;   // no consent reads as off, whatever the flag says
        Assert.Equal(("takeover_voice_hint_off", false), TakeoverVoiceHint.Refresh(s, false, false, CoreSpeechModelStatus.NotProbed));
        Assert.Equal("takeover_voice_hint_offline_mic", TakeoverVoiceHint.VoiceModes(true, true, CoreSpeechModelStatus.Ok));
        Assert.Equal("takeover_voice_hint_no_mic", TakeoverVoiceHint.VoiceModes(false, false, CoreSpeechModelStatus.Ok));
        Assert.Equal("takeover_voice_hint_model_missing", TakeoverVoiceHint.VoiceModes(false, true, CoreSpeechModelStatus.NoModelFound));
    }
}
