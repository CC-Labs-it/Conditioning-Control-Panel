using Avalonia;
using Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Controls;
using IconKind = FluentIcons.Common.Symbol;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>She's Listening on this head (WPF MainWindow.SheListening.cs): the master button arms
/// and disarms the real settings behind the premium bar, and the hero follows the armed state.</summary>
public sealed class SheListeningTests
{
    [Fact]
    public void RefreshSeedsSensitivityWithoutChangingTheStoredThreshold()
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var s = CoreSettings.Current;
            var saved = s.SpeechLoudnessThreshold;
            var shell = new MainShellWindow();
            shell.Show();
            try
            {
                shell.ShowTab("shelistening");
                Dispatcher.UIThread.RunJobs();
                var tab = shell.SheListeningPage!;
                s.SpeechLoudnessThreshold = 0.1;
                shell.RefreshSheListeningTab();
                Assert.Equal(0.1, s.SpeechLoudnessThreshold);
                Assert.Equal("0%", tab.TxtSL_MicSensitivity.Text);
                tab.TxtSL_MicSensitivity.Text = "stale";
                shell.RefreshSheListeningTab();
                Assert.Equal("0%", tab.TxtSL_MicSensitivity.Text);
                tab.SldSL_MicSensitivity.Value = 50;
                Assert.Equal(ConditioningControlPanel.Services.Speech.VoiceInputRules.SensToThreshold(50), s.SpeechLoudnessThreshold);
                Assert.Equal("50%", tab.TxtSL_MicSensitivity.Text);
            }
            finally
            {
                shell.Close();
                s.SpeechLoudnessThreshold = saved;
            }
        });
    }

    [Fact]
    public void MasterButtonArmsBehindThePremiumBarAndTheHeroStaysHonest()
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var s = CoreSettings.Current;
            var saved = (s.MicConsentGiven, s.SpeechWakeWordEnabled, s.SpeechPushToTalkEnabled,
                CoreEntitlement.HasPremiumProvider, CoreEntitlement.IsFreeTodayProvider);
            var shell = new MainShellWindow();
            shell.Show();
            try
            {
                CoreSpeech.IsAvailableProvider = () => true;
                CoreSpeech.HasCaptureDeviceProvider = () => true;
                (s.MicConsentGiven, s.SpeechWakeWordEnabled, s.SpeechPushToTalkEnabled) = (true, false, false);
                shell.ShowTab("shelistening");
                Dispatcher.UIThread.RunJobs();
                var tab = shell.SheListeningPage!;
                void Master() { tab.BtnSL_MicMaster.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs(); }

                // Lapsed free account: the bar refuses to arm.
                (CoreEntitlement.HasPremiumProvider, CoreEntitlement.IsFreeTodayProvider) = (() => false, _ => false);
                Master();
                Assert.False(s.SpeechWakeWordEnabled);
                Assert.Equal("Mic off", tab.SL_StatusTitle.Text);
                Assert.StartsWith("Tap Start listening", tab.SL_StatusSub.Text);
                var masterLabel = Assert.IsType<IconLabel>(tab.BtnSL_MicMaster.Content);
                Assert.Equal(IconKind.Play, masterLabel.Kind);
                Assert.Equal("Start listening", masterLabel.Text);

                // Voice free day: arming defaults to the wake word and the hero says the mic is open
                // (MainShellWindow.VoiceCommands.cs is the consumer; VoiceCommandsTests proves it opens).
                CoreEntitlement.IsFreeTodayProvider = k => k == "voice";
                Master();
                Assert.True(s.SpeechWakeWordEnabled);
                Assert.Equal("She's listening", tab.SL_StatusTitle.Text);
                Assert.Equal(IconKind.Stop, masterLabel.Kind);
                Assert.Equal("Stop listening", masterLabel.Text);
                Assert.Equal("The mic is open. Call her, then say a command.", tab.SL_StatusSub.Text);
                Assert.NotEqual(Loc.Get("set2_chip_off"), tab.TxtSL_WakeWordChip.Text);
                // WPF UpdateMicPill / SetSheListeningStatusPulse: the pill lights and the disc breathes.
                var pill = shell.FindControl<Border>("MicActivePill")!;
                Assert.True(pill.IsVisible);
                Assert.Null(tab.SL_StatusDot.Effect);
                Assert.True(tab.FindControl<Border>("SL_StatusGlow")!.IsVisible);
                Assert.False(tab.BtnSL_OpenModels.IsVisible);

                // The pill is the privacy stop, by mouse and by keyboard (P17).
                // Visibility invalidates layout; input hit testing needs the newly arranged pill.
                shell.UpdateLayout();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Assert.True(pill.Bounds.Width > 0 && pill.Bounds.Height > 0);
                var at = pill.TranslatePoint(new Point(pill.Bounds.Width / 2, pill.Bounds.Height / 2), shell)!.Value;
                shell.MouseDown(at, global::Avalonia.Input.MouseButton.Left);
                shell.MouseUp(at, global::Avalonia.Input.MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                Assert.False(s.SpeechWakeWordEnabled);
                Assert.False(pill.IsVisible);
                Assert.Null(tab.SL_StatusDot.Effect);
                Assert.False(tab.FindControl<Border>("SL_StatusGlow")!.IsVisible);
                Assert.Equal("Mic off", tab.SL_StatusTitle.Text);
                Master();
                Assert.True(pill.IsVisible);
                pill.RaiseEvent(new global::Avalonia.Input.KeyEventArgs
                    { RoutedEvent = global::Avalonia.Input.InputElement.KeyDownEvent, Key = global::Avalonia.Input.Key.Enter });
                Dispatcher.UIThread.RunJobs();
                Assert.False(s.SpeechWakeWordEnabled);
                Assert.False(pill.IsVisible);
                Master();

                // Disarming is never barred.
                CoreEntitlement.IsFreeTodayProvider = _ => false;
                Master();
                Assert.False(s.SpeechWakeWordEnabled || s.SpeechPushToTalkEnabled);
                Assert.Equal(Loc.Get("set2_chip_off"), tab.TxtSL_WakeWordChip.Text);
            }
            finally
            {
                shell.Close();
                (s.MicConsentGiven, s.SpeechWakeWordEnabled, s.SpeechPushToTalkEnabled,
                    CoreEntitlement.HasPremiumProvider, CoreEntitlement.IsFreeTodayProvider) = saved;
                CoreSpeech.IsAvailableProvider = null;
                CoreSpeech.HasCaptureDeviceProvider = null;
            }
        });
    }

    [Fact]
    public void RevokeConsentClearsTakeoverVoiceCheckbox()
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var s = CoreSettings.Current;
            var saved = (s.MicConsentGiven, s.AutonomyCanTriggerVoiceCommand, s.SpokenMantrasEnabled,
                s.LockCardVoiceMode, s.SpeechWakeWordEnabled, s.SpeechPushToTalkEnabled);
            var shell = new MainShellWindow();
            shell.Show();
            try
            {
                s.MicConsentGiven = true;
                s.AutonomyCanTriggerVoiceCommand = true;
                shell.ShowTab("bambitakeover");
                var takeover = shell.FindControl<BambiTakeoverTabView>("BambiTakeoverTab")!;
                var checkbox = takeover.FindControl<CheckBox>("ChkAutonomyVoice")!;
                checkbox.IsChecked = true;
                shell.RevokeMicConsent();
                Assert.False(checkbox.IsChecked);
                Assert.False(s.AutonomyCanTriggerVoiceCommand);
                Assert.False(s.MicConsentGiven);
            }
            finally
            {
                shell.Close();
                (s.MicConsentGiven, s.AutonomyCanTriggerVoiceCommand, s.SpokenMantrasEnabled,
                    s.LockCardVoiceMode, s.SpeechWakeWordEnabled, s.SpeechPushToTalkEnabled) = saved;
            }
        });
    }

    [Fact]
    public void RefreshUpdatesVoicePremiumGate()
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var saved = (CoreEntitlement.HasPremiumProvider, CoreEntitlement.IsFreeTodayProvider);
            var shell = new MainShellWindow();
            shell.Show();
            try
            {
                shell.ShowTab("shelistening");
                var gate = shell.SheListeningPage!.FindControl<Border>("SheListeningGate")!;
                CoreEntitlement.HasPremiumProvider = () => false;
                CoreEntitlement.IsFreeTodayProvider = _ => false;
                shell.RefreshSheListeningTab();
                Assert.True(gate.IsVisible);
                CoreEntitlement.IsFreeTodayProvider = key => key == "voice";
                shell.RefreshSheListeningTab();
                Assert.False(gate.IsVisible);
            }
            finally
            {
                shell.Close();
                (CoreEntitlement.HasPremiumProvider, CoreEntitlement.IsFreeTodayProvider) = saved;
            }
        });
    }

    /// <summary>WPF SheListening.cs:445: the folder button is up exactly while the status line is
    /// about a model (mic present, model missing), never when the mic itself is missing.</summary>
    [Fact]
    public void OpenModelsButtonFollowsTheModelStatus()
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var shell = new MainShellWindow();
            shell.Show();
            try
            {
                CoreSpeech.IsAvailableProvider = () => false;
                CoreSpeech.HasCaptureDeviceProvider = () => true;
                CoreSpeech.ModelStatusProvider = () => CoreSpeechModelStatus.NoModelFound;
                shell.ShowTab("shelistening");
                Dispatcher.UIThread.RunJobs();
                var tab = shell.SheListeningPage!;
                Assert.Equal("Microphone not ready", tab.SL_StatusTitle.Text);
                Assert.True(tab.BtnSL_OpenModels.IsVisible);
                Assert.Null(tab.SL_StatusDot.Effect);
                Assert.False(tab.FindControl<Border>("SL_StatusGlow")!.IsVisible);

                CoreSpeech.HasCaptureDeviceProvider = () => false;
                shell.RefreshSheListeningTab();
                Assert.False(tab.BtnSL_OpenModels.IsVisible);
            }
            finally
            {
                shell.Close();
                CoreSpeech.IsAvailableProvider = null;
                CoreSpeech.HasCaptureDeviceProvider = null;
                CoreSpeech.ModelStatusProvider = null;
            }
        });
    }
}
