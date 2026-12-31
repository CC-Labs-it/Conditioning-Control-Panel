using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Companion.Asks;
using ConditioningControlPanel.Services.Safety;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>Audit c19 item 10: the ask service's "say" line reaches the tube only while the tube is on screen
/// (WPF App.xaml.cs:815-819 checks avatar.IsVisible), so a hidden tube never logs a line nobody saw in her chat.</summary>
public sealed class CompanionAskSurfaceTests
{
    [Fact]
    public Task SayLineSkipsAHiddenTube() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        PanicAftermath.EndQuiet();
        CoreSettings.Current.AvatarEnabled = true;
        var saved = (CompanionAskService.BrainProvider, CompanionAskService.ShowCardSurface, CompanionAskService.SaySurface,
            CompanionAskService.BusyProvider, CompanionAskService.SessionOptions, CompanionAskService.StartSession,
            CompanionAskService.OpenLink, ConditioningControlPanel.Services.Companion.ConversationDelivery.AskCardsShown,
            ConditioningControlPanel.Services.Companion.Brain.PromptAssembler.NoticeSurface);
        var tube = new AvatarTubeWindow(null);
        try
        {
            AvatarTubeWindow.TestLive = tube;
            AvApp.SeedCompanionTubeSeams();
            var say = Assert.IsType<System.Action<string>>(CompanionAskService.SaySurface);

            // Tube built but not shown: the line never reaches the tube, so it is not logged in her chat either.
            say("how was that?");
            Dispatcher.UIThread.RunJobs();
            Assert.False(tube.HasBubbleUp);
            Assert.DoesNotContain(tube.ChatHistory, m => !m.IsUser && m.Text == "how was that?");

            tube.Show();
            Dispatcher.UIThread.RunJobs();
            say("how was that?");
            Dispatcher.UIThread.RunJobs();
            Assert.True(tube.HasBubbleUp);
            Assert.Contains(tube.ChatHistory, m => !m.IsUser && m.Text == "how was that?");
        }
        finally
        {
            CompanionAskService.Instance.Stop();
            (CompanionAskService.BrainProvider, CompanionAskService.ShowCardSurface, CompanionAskService.SaySurface,
             CompanionAskService.BusyProvider, CompanionAskService.SessionOptions, CompanionAskService.StartSession,
             CompanionAskService.OpenLink, ConditioningControlPanel.Services.Companion.ConversationDelivery.AskCardsShown,
             ConditioningControlPanel.Services.Companion.Brain.PromptAssembler.NoticeSurface) = saved;
            AvatarTubeWindow.TestLive = null;
            tube.Close();
            PanicAftermath.EndQuiet();
            CoreSettings.ServiceProvider = null;
        }
        return Task.CompletedTask;
    });
}
