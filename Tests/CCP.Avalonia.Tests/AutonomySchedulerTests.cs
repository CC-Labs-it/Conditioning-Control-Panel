using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public class AutonomySchedulerTests
{
    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    public Task StartReconcilesVoiceModes(bool wake, bool stopBeforeDispatch, bool micConsent) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var s = CoreSettings.Current;
        s.AutonomyModeEnabled = s.AutonomyConsentGiven = true;
        s.MicConsentGiven = micConsent;
        s.SpeechWakeWordEnabled = wake;
        s.SpeechPushToTalkEnabled = !wake;
        CoreEntitlement.HasPremiumProvider = () => true;
        CoreSpeech.IsAvailableProvider = () => true;
        var shell = new MainShellWindow();
        try
        {
            shell.StopVoiceInput();
            Assert.False(shell.UserDrivenVoiceArmed);
            Assert.True(shell.Autonomy.Start(withTimer: false));
            if (stopBeforeDispatch) shell.Autonomy.Stop();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(!stopBeforeDispatch && micConsent, shell.UserDrivenVoiceArmed);
        }
        finally
        {
            shell.Autonomy.Stop();
            shell.RequestExit();
            s.AutonomyModeEnabled = s.AutonomyConsentGiven = s.MicConsentGiven = false;
            s.SpeechWakeWordEnabled = s.SpeechPushToTalkEnabled = false;
            CoreEntitlement.HasPremiumProvider = null;
            CoreSpeech.IsAvailableProvider = null;
        }
        return Task.CompletedTask;
    });
}
