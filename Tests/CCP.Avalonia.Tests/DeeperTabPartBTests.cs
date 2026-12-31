using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel.Services.Deeper;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Row <c>shell-deeper-tab</c> Part B parity coverage:
/// library-folder failure reporting (WPF MainWindow.DeeperTab.cs:724) and
/// browser discovery webcam prompt Yes/No, per-URL dedupe, and panic/navigation close
/// (WPF MainWindow.DeeperTab.cs:175,325).
/// </summary>
public sealed class DeeperTabPartBTests
{
    private static void Setup() => AmbientBeatLoopsTests.Setup();

    private static void Click(Control host, string name)
    {
        host.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static string ButtonLabel(Button button) =>
        button.Content is TextBlock tb ? tb.Text ?? "" : button.Content?.ToString() ?? "";

    [Fact]
    public Task OpenLibraryFolderReportsCreateFailureAndPanicClosesDialog() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var folder = DeeperLocalLibrary.DefaultFolder;
        var backup = folder + ".folder-error-backup";
        var existed = Directory.Exists(folder);
        var oldShell = ExternalOpener.Shell;
        var launched = false;
        ExternalOpener.Shell = _ => { launched = true; return true; };
        if (existed) Directory.Move(folder, backup);
        MainShellWindow? shell = null;
        try
        {
            File.WriteAllText(folder, "blocks Directory.CreateDirectory");
            shell = new MainShellWindow();
            shell.Show();
            shell.ShowTab("deeper");
            var view = shell.Named<DeeperTabView>("DeeperTab")!;
            Click(view, "BtnDeeperOpenLibraryFolder");

            Assert.False(launched);
            var dialog = Assert.Single(shell.OwnedWindows.OfType<MessageDialog>());
            Assert.Equal("Deeper", dialog.Title);
            Assert.False(string.IsNullOrWhiteSpace(dialog.FindControl<TextBlock>("TxtMessage")!.Text));

            PanicSurfaces.All.Single(s => s.Id == "deeper-editor-error").Stop(shell);
            Dispatcher.UIThread.RunJobs();
            Assert.False(dialog.IsVisible);
        }
        finally
        {
            ExternalOpener.Shell = oldShell;
            if (shell != null)
            {
                foreach (var w in shell.OwnedWindows.ToArray()) w.Close();
                shell.Close();
            }
            if (File.Exists(folder)) File.Delete(folder);
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            if (existed) Directory.Move(backup, folder);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task OpenLibraryFolderReportsShellLaunchFailureWithExceptionMessage() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var oldShell = ExternalOpener.Shell;
        MainShellWindow? shell = null;
        try
        {
            ExternalOpener.Shell = _ => throw new InvalidOperationException("file manager unavailable");
            shell = new MainShellWindow();
            shell.Show();
            shell.ShowTab("deeper");
            var view = shell.Named<DeeperTabView>("DeeperTab")!;
            Click(view, "BtnDeeperOpenLibraryFolder");

            var dialog = Assert.Single(shell.OwnedWindows.OfType<MessageDialog>());
            Assert.Equal("Deeper", dialog.Title);
            Assert.Contains("file manager unavailable", dialog.FindControl<TextBlock>("TxtMessage")!.Text);
            dialog.Close();
        }
        finally
        {
            ExternalOpener.Shell = oldShell;
            if (shell != null)
            {
                foreach (var w in shell.OwnedWindows.ToArray()) w.Close();
                shell.Close();
            }
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task BrowserDiscoveryWebcamPromptUsesYesNoDedupesSameUrlAndResetsOnNewPage() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var s = CoreSettings.Current;
        var oldConsent = (s.WebcamConsentGiven, s.WebcamConsentVersion);
        s.WebcamConsentGiven = false;
        s.WebcamConsentVersion = "";
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            var tab = shell.FindControl<SettingsTabView>("SettingsTab")!;
            var web = tab.FindControl<WebHost>("BrowserWebHost")!;
            web.ScriptInvoker = _ => Task.FromResult<string?>("[\"ccp:https://example.org/webcam.json\"]");
            tab.BrowserDiscoveryDelay = _ => Task.CompletedTask;

            // Non-webcam enhancement binds without prompting.
            var url1 = new Uri("https://hypnotube.com/video/101");
            tab.BrowserDiscoveryFetch = (_, _) => Task.FromResult<Enhancement?>(new Enhancement
            {
                MediaSource = url1.ToString(),
                Metadata = new EnhancementMetadata { Name = "Plain", Creator = "test" }
            });
            await tab.DiscoverBrowserEnhancementAsync(url1);
            Assert.Empty(shell.OwnedWindows.OfType<MessageDialog>());

            // Webcam-needing enhancement shows Yes/No prompt; declining suppresses re-prompt on same-URL reload.
            static Enhancement MakeWebcamEnhancement(string url, string name) => new()
            {
                MediaSource = url,
                Metadata = new EnhancementMetadata
                {
                    Name = name,
                    Creator = "test",
                    AutoTags = new System.Collections.Generic.List<string> { EnhancementAutoTagger.TagWebcam }
                }
            };
            tab.BrowserDiscoveryFetch = (_, _) => Task.FromResult<Enhancement?>(MakeWebcamEnhancement(url1.ToString(), "Gaze 1"));

            var first = tab.DiscoverBrowserEnhancementAsync(url1);
            Dispatcher.UIThread.RunJobs();
            var dialog = Assert.Single(shell.OwnedWindows.OfType<MessageDialog>());
            Assert.Equal(Loc.Get("browser_webcam_prompt_title"), dialog.Title);
            Assert.Equal(Loc.Get("browser_webcam_prompt_body"), dialog.FindControl<TextBlock>("TxtMessage")!.Text);
            Assert.Equal(Loc.Get("btn_yes"), ButtonLabel(dialog.FindControl<Button>("BtnOk")!));
            Assert.Equal(Loc.Get("btn_no"), ButtonLabel(dialog.FindControl<Button>("BtnCancel")!));

            Click(dialog, "BtnCancel");
            await first.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(shell.OwnedWindows.OfType<WebcamConsentDialog>());

            // Reloading the exact same URL (even after NavigationStarting unbinds) does not re-prompt.
            web.OnNavigationStarted(null, new WebViewNavigationStartingEventArgs { Request = url1 });
            await tab.DiscoverBrowserEnhancementAsync(url1).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(shell.OwnedWindows.OfType<MessageDialog>());

            // Navigating to a different video URL clears the dedupe and prompts again; accepting opens the consent flow.
            var url2 = new Uri("https://hypnotube.com/video/202");
            tab.BrowserDiscoveryFetch = (_, _) => Task.FromResult<Enhancement?>(MakeWebcamEnhancement(url2.ToString(), "Gaze 2"));
            var second = tab.DiscoverBrowserEnhancementAsync(url2);
            Dispatcher.UIThread.RunJobs();
            var dialog2 = Assert.Single(shell.OwnedWindows.OfType<MessageDialog>());
            Click(dialog2, "BtnOk");
            await second.WaitAsync(TimeSpan.FromSeconds(5));
            Dispatcher.UIThread.RunJobs();

            var consent = Assert.Single(shell.OwnedWindows.OfType<WebcamConsentDialog>());
            consent.Close();
        }
        finally
        {
            foreach (var w in shell.OwnedWindows.ToArray()) w.Close();
            shell.Close();
            (s.WebcamConsentGiven, s.WebcamConsentVersion) = oldConsent;
            CoreEngine.Stop();
        }
    });

    [Fact]
    public Task BrowserDiscoveryWebcamPromptClosesOnPanicAndNavigationWithoutStartingWebcam() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var s = CoreSettings.Current;
        var oldConsent = (s.WebcamConsentGiven, s.WebcamConsentVersion);
        s.WebcamConsentGiven = false;
        s.WebcamConsentVersion = "";
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            var tab = shell.FindControl<SettingsTabView>("SettingsTab")!;
            var web = tab.FindControl<WebHost>("BrowserWebHost")!;
            var url = new Uri("https://hypnotube.com/video/303");
            web.ScriptInvoker = _ => Task.FromResult<string?>("[\"ccp:https://example.org/webcam-panic.json\"]");
            tab.BrowserDiscoveryDelay = _ => Task.CompletedTask;
            tab.BrowserDiscoveryFetch = (_, _) => Task.FromResult<Enhancement?>(new Enhancement
            {
                MediaSource = url.ToString(),
                Metadata = new EnhancementMetadata
                {
                    Name = "Gaze Panic",
                    Creator = "test",
                    AutoTags = new System.Collections.Generic.List<string> { EnhancementAutoTagger.TagWebcam }
                }
            });

            // Panic closes an open webcam prompt immediately and resets URL dedupe.
            var first = tab.DiscoverBrowserEnhancementAsync(url);
            Dispatcher.UIThread.RunJobs();
            var dialog = Assert.Single(shell.OwnedWindows.OfType<MessageDialog>());
            PanicSurfaces.All.Single(surface => surface.Id == "browser-discovery").Stop(shell);
            Dispatcher.UIThread.RunJobs();
            await first.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(dialog.IsVisible);
            Assert.Empty(shell.OwnedWindows.OfType<WebcamConsentDialog>());

            // A subsequent navigation clears the panic latch; because panic cleared dedupe, the same URL prompts again,
            // and navigating away while the prompt is open closes it cleanly without starting webcam.
            web.OnNavigationStarted(null, new WebViewNavigationStartingEventArgs { Request = url });
            var second = tab.DiscoverBrowserEnhancementAsync(url);
            Dispatcher.UIThread.RunJobs();
            var dialog2 = Assert.Single(shell.OwnedWindows.OfType<MessageDialog>());
            web.OnNavigationStarted(null, new WebViewNavigationStartingEventArgs { Request = new Uri("https://hypnotube.com/") });
            Dispatcher.UIThread.RunJobs();
            await second.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(dialog2.IsVisible);
            Assert.Empty(shell.OwnedWindows.OfType<WebcamConsentDialog>());
        }
        finally
        {
            foreach (var w in shell.OwnedWindows.ToArray()) w.Close();
            shell.Close();
            (s.WebcamConsentGiven, s.WebcamConsentVersion) = oldConsent;
            CoreEngine.Stop();
        }
    });
}
