using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF MainWindow.Patreon.cs:195: when the voice-mic entitlement lapses the flags clear
/// (Core EntitlementLapse) and AutonomyService.RefreshVoiceInputModes stops the wake-word loop and
/// the push-to-talk hook, so no microphone input stays armed behind the padlock.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class EntitlementLapseVoiceMicTests
{
    [Theory]
    [InlineData(true)]    // wake word
    [InlineData(false)]   // push-to-talk
    public void ALapseClosesTheMicAsWpfDoes(bool wake) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var s = CoreSettings.Current;
        var old = (CoreEntitlement.HasPremiumProvider, CoreEntitlement.IsFreeTodayProvider, CoreSpeech.IsAvailableProvider);
        var oldFlags = (s.MicConsentGiven, s.SpeechWakeWordEnabled, s.SpeechPushToTalkEnabled);
        bool premium = true;
        CoreEntitlement.HasPremiumProvider = () => premium;
        CoreEntitlement.IsFreeTodayProvider = _ => false;
        CoreSpeech.IsAvailableProvider = () => true;
        s.MicConsentGiven = true;
        s.SpeechWakeWordEnabled = wake;
        s.SpeechPushToTalkEnabled = !wake;
        var shell = new MainShellWindow();
        try
        {
            shell.RefreshVoiceInputModes();
            Dispatcher.UIThread.RunJobs();
            Assert.True(shell.UserDrivenVoiceArmed);

            premium = false;   // the account lapses
            shell.RefreshEntitlementVeils();
            Dispatcher.UIThread.RunJobs();

            Assert.False(s.SpeechWakeWordEnabled);
            Assert.False(s.SpeechPushToTalkEnabled);
            Assert.False(shell.UserDrivenVoiceArmed);   // no wake loop, no push-to-talk: the mic is closed
        }
        finally
        {
            shell.StopVoiceInput();
            shell.RequestExit();
            (CoreEntitlement.HasPremiumProvider, CoreEntitlement.IsFreeTodayProvider, CoreSpeech.IsAvailableProvider) = old;
            (s.MicConsentGiven, s.SpeechWakeWordEnabled, s.SpeechPushToTalkEnabled) = oldFlags;
        }
    });
}
