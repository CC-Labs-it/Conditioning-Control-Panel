using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF Features/VideoFeatureControl.xaml.cs:539-553: Test while another interaction holds the
/// screen asks "Please Wait"; Yes frees the slot and plays now, No leaves everything as it was.</summary>
public sealed class VideoTestInteractionPromptTests
{
    private sealed class Host : IMandatoryVideoHost
    {
        public int FloatingLimit => 1; public int FloatingUp => 0;
        public void Show(string path, bool strict) { }
        public double CloseAll() => 0;
        public void ShowMessage(AttentionVerdict verdict, int ms, Action then) { }
    }

    [Theory]
    [InlineData("WebVideo", true)]
    [InlineData("WebVideo", false)]
    [InlineData("LockCard", true)]
    public async Task Test_behind_another_interaction_asks_and_Yes_resets_and_plays(string busy, bool yes)
    {
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            LocalizationManager.Instance.SetLanguage("en");
            var previous = CoreEngine.Video;
            var strict = CoreSettings.Current.StrictLockEnabled;
            CoreSettings.Current.StrictLockEnabled = false;
            var video = new MandatoryVideoScheduler(new Host(), library: () => new[] { "/test/video.mp4" })
            { DeferTrigger = LockCardWindow.DeferVideo };
            CoreEngine.Video = video;
            var card = new VideoFeatureControl();
            var window = new Window { Content = card };
            window.Show();
            try
            {
                if (busy == "LockCard") LockCardWindow.ShowOnAllMonitors("obey", 1, strictMode: false, isTest: true);
                else LockCardWindow.BeginWebVideoTakeover();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(busy, LockCardWindow.CurrentInteraction);
                card.FindControl<Button>("BtnTestVideo")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                var dialog = Assert.Single(window.OwnedWindows.OfType<MessageDialog>());
                Assert.Equal("Please Wait", dialog.Title);
                Assert.Equal($"Another interaction is in progress ({busy}).\n\nIf this seems stuck, click Yes to force reset and try again.",
                    dialog.FindControl<TextBlock>("TxtMessage")!.Text);
                dialog.FindControl<Button>(yes ? "BtnOk" : "BtnCancel")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await card.TestVideoRun;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(yes, video.IsPlaying);
                Assert.Equal(!yes && busy == "WebVideo", LockCardWindow.WebVideoClaimed);
                // WPF ForceReset frees the slot but leaves an open card up; the clip plays over it.
                Assert.Equal(busy == "LockCard" ? "LockCard" : yes ? "Video" : "WebVideo", LockCardWindow.CurrentInteraction);
            }
            finally
            {
                video.ForceCleanup();
                LockCardWindow.ForceCloseAll();
                LockCardWindow.ForceResetQueue();
                foreach (var w in window.OwnedWindows.ToArray()) w.Close();
                window.Close();
                CoreEngine.Video = previous;
                CoreSettings.Current.StrictLockEnabled = strict;
            }
        });
    }
}
