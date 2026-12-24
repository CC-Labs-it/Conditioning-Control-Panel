using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using System.Reflection;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Re-cut wire-feat-video-b: the Video card's mod-aware art plates, the Test button's error
/// dialog (WPF Features/VideoFeatureControl.xaml.cs:533,563-586).</summary>
public sealed class VideoFeatureLeftoverTests
{
    private static void EnsureApp()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia().WithInterFont()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    [Fact]
    public async Task A_Test_click_that_throws_tells_the_user()
    {
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            EnsureApp();
            ConditioningControlPanel.Localization.LocalizationManager.Instance.SetLanguage("en");
            var old = CoreEngine.Video;
            var scheduler = new MandatoryVideoScheduler(new Host(), library: () => throw new IOException("disk gone"));
            CoreEngine.Video = scheduler;
            var card = new VideoFeatureControl();
            var owner = new Window { Content = card };
            owner.Show();
            try
            {
                card.FindControl<Button>("BtnTestVideo")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                var dialog = Assert.Single(owner.OwnedWindows.OfType<MessageDialog>());
                Assert.Equal("Error", dialog.Title);
                Assert.Equal("Error triggering video: disk gone", dialog.FindControl<TextBlock>("TxtMessage")!.Text);
                dialog.FindControl<Button>("BtnOk")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await card.TestVideoRun;
            }
            finally { owner.Close(); CoreEngine.Video = old; }
        });
    }

    private static int Width(ImageBrush brush) => ((Bitmap)brush.Source!).PixelSize.Width;
    private static int Height(ImageBrush brush) => ((Bitmap)brush.Source!).PixelSize.Height;

    private static int ModChangedCount()
        => (typeof(CoreMods).GetField(nameof(CoreMods.ModChanged), BindingFlags.Static | BindingFlags.NonPublic)!
            .GetValue(null) as Delegate)?.GetInvocationList().Length ?? 0;

    private sealed class Host : IMandatoryVideoHost
    {
        public int FloatingLimit => 1; public int FloatingUp => 0;
        public void Show(string path, bool strict) { }
        public double CloseAll() => 0;
        public void ShowMessage(AttentionVerdict verdict, int ms, Action then) => then();
    }
}
