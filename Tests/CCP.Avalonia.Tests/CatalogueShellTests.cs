using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Deeper;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Deeper;
using Xunit;
using AppA = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>Catalogue U4 on the shell, over a fake handler (never the real server): the HT lookup ->
/// toast -> picker -> download -> player chain, and the /mine share-status poll -> pill.</summary>
public sealed class CatalogueShellTests
{
    private sealed class Fake : HttpMessageHandler
    {
        public readonly List<string> Seen = new();
        public Func<HttpRequestMessage, string> Respond = _ => "{}";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Seen.Add(r.RequestUri!.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(Respond(r), Encoding.UTF8, "application/json") });
        }
    }

    private static void Setup()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private static IEnumerable<string> Texts(Visual root) =>
        root.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "");

    [Fact]
    public async Task HtLookupToastsPicksDownloadsIntoTheLibraryAndOpensThePlayer()
    {
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            Setup();
            var lib = Directory.CreateTempSubdirectory("ccp-cat-lib-").FullName;
            var bundle = EnhancementSerializer.Save(new Enhancement());
            var fake = new Fake
            {
                Respond = r => r.RequestUri!.AbsolutePath == "/api/enhancements/by-ht-url"
                    ? "{\"enhancements\":[{\"id\":\"a\",\"title\":\"Alpha\",\"file_url\":\"http://127.0.0.1:9/a\"}," +
                      "{\"id\":\"b\",\"title\":\"Beta\",\"file_url\":\"http://127.0.0.1:9/b\"}]}"
                    : bundle,
            };
            var (oldLookup, oldClient) = (AppA.CatalogueLookup, AppA.Catalogue);
            AppA.CatalogueLookup = new CatalogueLookup(() => lib, "test", AppA.OnUiThread, fake);
            AppA.Catalogue = new CatalogueClient(() => null, () => null, "test", fake);   // startup poll never leaves the process
            var host = new StackPanel();
            AppA.Notifications.AttachHost(host);
            var shell = new MainShellWindow();   // registers the player opener
            shell.Show();
            try
            {
                await shell.RunCatalogueLookupAsync("https://hypnotube.com/video/123", default);
                Assert.StartsWith("https://app.cclabs.app/api/enhancements/by-ht-url?url=", fake.Seen.Single());
                Assert.Contains(string.Format(Loc.Get("catalogue_lookup_toast_many_fmt"), 2), Texts(host));

                // "Pick one" opens the picker over the shell.
                var action = host.GetVisualDescendants().OfType<Button>().Last(b => b.Name == "ToastAction");
                action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                var picker = shell.OwnedWindows.OfType<CataloguePickerDialog>().Single();
                picker.Close(false);

                await shell.DownloadAndOpenCatalogueEntryAsync(new CatalogueEntry("a", "Alpha", "", "c", null,
                    new List<string>(), null, 0, "", null, "http://127.0.0.1:9/a"));
                Assert.Equal("http://127.0.0.1:9/a", fake.Seen.Last());
                Assert.True(File.Exists(Path.Combine(lib, "Alpha" + DeeperLocalLibrary.FileSuffix)));
                Assert.Single(shell.OwnedWindows.OfType<EnhancementPlayerWindow>());
                Assert.Contains(string.Format(Loc.Get("catalogue_lookup_toast_loaded_fmt"), "Alpha"), Texts(host));
            }
            finally
            {
                foreach (var w in shell.OwnedWindows.ToArray()) w.Close();
                shell.Close();
                (AppA.CatalogueLookup, AppA.Catalogue) = (oldLookup, oldClient);
                Directory.Delete(lib, true);
            }
        });
    }

    /// <summary>Preview bug 7 (Mort, 11 December): the offer opened the enhancement in the Deeper player while the
    /// Home browser kept playing the same video, so two copies played at once. The browser's copy now pauses with the
    /// plain page pause (no mute, no Workshop pause latched) when the player takes over, and only then: an
    /// enhancement that cannot be opened leaves the browser playing.</summary>
    [Fact]
    public Task TheHomeBrowserVideoPausesWhenTheDeeperPlayerTakesOver() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var lib = Directory.CreateTempSubdirectory("ccp-cat-pause-").FullName;
        var body = EnhancementSerializer.Save(new Enhancement());
        var fake = new Fake { Respond = _ => body };
        var (oldLookup, oldClient) = (AppA.CatalogueLookup, AppA.Catalogue);
        AppA.CatalogueLookup = new CatalogueLookup(() => lib, "test", AppA.OnUiThread, fake);
        AppA.Catalogue = new CatalogueClient(() => null, () => null, "test", fake);
        var shell = new MainShellWindow();
        shell.Show();
        try
        {
            var web = shell.Named<SettingsTabView>("SettingsTab")!
                .FindControl<ConditioningControlPanel.Avalonia.Views.Controls.WebHost>("BrowserWebHost")!;
            var sent = new List<string>();
            web.ScriptInvoker = s => { sent.Add(s); return Task.FromResult<string?>("\"paused\""); };
            var pause = BrowserMediaPlaybackScript.ForPaused(true);

            body = "not an enhancement";
            await shell.DownloadAndOpenCatalogueEntryAsync(new CatalogueEntry("b", "Broken", "", "c", null,
                new List<string>(), null, 0, "", null, "http://127.0.0.1:9/b"));
            Assert.Empty(shell.OwnedWindows.OfType<EnhancementPlayerWindow>());
            Assert.DoesNotContain(pause, sent);

            body = EnhancementSerializer.Save(new Enhancement());
            await shell.DownloadAndOpenCatalogueEntryAsync(new CatalogueEntry("a", "Alpha", "", "c", null,
                new List<string>(), null, 0, "", null, "http://127.0.0.1:9/a"));
            Assert.Single(shell.OwnedWindows.OfType<EnhancementPlayerWindow>());
            Assert.Equal(1, sent.Count(s => s == pause));
            Assert.False(web.MediaPaused);   // a one-off pause: the Workshop's pause switch stays off
        }
        finally
        {
            foreach (var w in shell.OwnedWindows.ToArray()) w.Close();
            shell.Close();
            (AppA.CatalogueLookup, AppA.Catalogue) = (oldLookup, oldClient);
            Directory.Delete(lib, true);
        }
    });

    // WPF MainWindow.xaml.cs:642 and MainWindow.DeeperTab.cs:677: the library change reaches
    // the shell even when the reused player was opened while the shell was hidden.
    [Fact]
    public Task HiddenShellCataloguePlayerRefreshesVisibleLibrary() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var dir = Directory.CreateTempSubdirectory("ccp-hidden-catalogue-").FullName;
        var name = "unowned-" + Guid.NewGuid().ToString("N");
        var media = Path.Combine(dir, name + ".mp4");
        var promoted = Path.Combine(DeeperLocalLibrary.DefaultFolder, name + ".ccpenh.json");
        File.WriteAllBytes(media, new byte[] { 0, 0, 0, 8, (byte)'f', (byte)'t', (byte)'y', (byte)'p' });
        var embedded = new Enhancement { MediaType = MediaTypes.Video, MediaSource = media };
        embedded.Metadata.Name = name;
        Assert.True(EnhancementMediaBundler.Export(embedded, media, media).Success);

        var fake = new Fake { Respond = _ => EnhancementSerializer.Save(new Enhancement { MediaType = MediaTypes.Audio, MediaSource = "*" }) };
        var (oldLookup, oldClient) = (AppA.CatalogueLookup, AppA.Catalogue);
        AppA.CatalogueLookup = new CatalogueLookup(() => Path.Combine(dir, "catalogue"), "test", AppA.OnUiThread, fake);
        AppA.Catalogue = new CatalogueClient(() => null, () => null, "test", fake);
        var shell = new MainShellWindow();
        EnhancementPlayerWindow? player = null;
        try
        {
            shell.Show();
            shell.Hide();
            await shell.DownloadAndOpenCatalogueEntryAsync(new CatalogueEntry("a", "Alpha", "", "c", null,
                new List<string>(), null, 0, "", null, "http://127.0.0.1:9/a"));
            Assert.True(File.Exists(Path.Combine(dir, "catalogue", "Alpha.ccpenh.json")));
            player = Assert.IsType<EnhancementPlayerWindow>(typeof(MainShellWindow)
                .GetField("_deeperPlayer", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .GetValue(shell));
            Assert.Null(player.Owner);

            shell.Show();
            shell.ShowTab("deeper");
            var view = shell.Named<DeeperTabView>("DeeperTab")!;
            var vm = (DeeperTabViewModel)view.DataContext!;
            Assert.True(view.IsVisible);
            Assert.DoesNotContain(vm.FilteredEntries, r => DeeperTabViewModel.PathsEqual(r.Entry.FilePath, promoted));
            Assert.Null(MainShellWindow.Current);
            player.OpenLocalMediaFile(media);
            Dispatcher.UIThread.RunJobs(); // the shell library's LibraryChanged posts the reload (restack b208)
            Assert.True(File.Exists(promoted));
            Assert.Contains(vm.FilteredEntries, r => DeeperTabViewModel.PathsEqual(r.Entry.FilePath, promoted));
        }
        finally
        {
            player?.Close();
            shell.Close();
            (AppA.CatalogueLookup, AppA.Catalogue) = (oldLookup, oldClient);
            File.Delete(promoted);
            Directory.Delete(dir, true);
        }
    });

    /// <summary>The user path WPF has (MainWindow.Browser.cs:132-158): a site radio navigates the
    /// browser, and the lookup fires from the WebHost's NavigationCompleted with the LIVE url (here a
    /// video the user clicked into), not from the URL we asked for. Headless has no engine, so the
    /// test drives WebHost's completion seam.</summary>
    [Fact]
    public async Task SiteRadioNavigatesAndTheLiveUrlCompletionTriggersTheLookup()
    {
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            Setup();
            var fake = new Fake { Respond = _ => "{\"enhancements\":[]}" };
            var (oldLookup, oldClient) = (AppA.CatalogueLookup, AppA.Catalogue);
            var oldOffline = CoreSettings.Current.OfflineMode;
            CoreSettings.Current.OfflineMode = false;
            AppA.CatalogueLookup = new CatalogueLookup(() => Path.GetTempPath(), "test", AppA.OnUiThread, fake);
            AppA.Catalogue = new CatalogueClient(() => null, () => null, "test", fake);
            var shell = new MainShellWindow();
            shell.Show();
            try
            {
                var tab = shell.Named<ConditioningControlPanel.Avalonia.Views.Tabs.SettingsTabView>("SettingsTab")!;
                var web = tab.FindControl<ConditioningControlPanel.Avalonia.Views.Controls.WebHost>("BrowserWebHost")!;
                var hypno = tab.FindControl<RadioButton>("RbHypnoTube")!;
                hypno.IsChecked = true;
                hypno.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal("https://hypnotube.com/", web.Source?.ToString());
                Assert.Equal(1, web.NavigationRequests);
                // WPF #867: re-clicking the site you are on, and Reload, navigate again although the URL is equal.
                hypno.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                tab.FindControl<Button>("BtnReloadBrowser")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(3, web.NavigationRequests);

                // Asking for an HT video looks nothing up: only a completed navigation does.
                var video = new Uri("https://hypnotube.com/video/sleepy-123.html");
                Assert.True(shell.NavigateToUrlInBrowser(video.AbsoluteUri));
                for (var i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(5); }
                Assert.DoesNotContain(fake.Seen, u => u.Contains("by-ht-url"));

                web.OnNavigationCompleted(video);
                Assert.Equal(video, web.CurrentUrl);
                Assert.Equal(Loc.Get("label_connected_2"), tab.FindControl<TextBlock>("TxtBrowserStatus")!.Text);
                for (var i = 0; i < 200 && !fake.Seen.Any(u => u.Contains("by-ht-url")); i++)
                {
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(10);
                }
                var lookup = fake.Seen.Single(u => u.Contains("by-ht-url"));
                Assert.Contains(Uri.EscapeDataString(video.AbsoluteUri), lookup);
            }
            finally
            {
                shell.Close();
                (AppA.CatalogueLookup, AppA.Catalogue) = (oldLookup, oldClient);
                CoreSettings.Current.OfflineMode = oldOffline;
            }
        });
    }

    [Fact]
    public async Task MinePollMarksThePresetApprovedToastsOnceAndPaintsItsPill()
    {
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            Setup();
            var s = CoreSettings.Current;
            var preset = Preset.GetDefaultPresets()[0];
            var fake = new Fake
            {
                Respond = r => r.RequestUri!.AbsolutePath == "/api/auth/token-exchange"
                    ? $"{{\"access_token\":\"sb\",\"expires_at\":\"{DateTimeOffset.UtcNow.AddHours(1):O}\"}}"
                    : "{\"assets\":[{\"id\":\"c1\",\"status\":\"approved\"}]}",
            };
            var (oldClient, oldGet) = (AppA.Catalogue, CoreSecrets.RetrieveProvider);
            AppA.Catalogue = new CatalogueClient(() => "tok", () => "uid", "test", fake);
            // Repro of the order flake: an earlier test left a token in the secret store.
            CoreSecrets.RetrieveProvider = n => n == CoreSecrets.AuthToken ? "leaked" : null;
            s.CataloguePresetSubmissions[preset.Id] = new DeeperSubmissionRecord { CatalogueId = "c1", Status = "pending" };
            var host = new StackPanel();
            AppA.Notifications.AttachHost(host);
            var shell = new MainShellWindow();
            // Signed out at launch: the Opened startup poll, whose fake fetch completes synchronously,
            // must not approve the record before the pending pill is read.
            CoreSecrets.RetrieveProvider = _ => null;
            shell.Show();
            // After Show: the Opened startup poll must not race this test's poll.
            CoreSecrets.RetrieveProvider = n => n == CoreSecrets.AuthToken ? "tok" : null;
            try
            {
                var tab = shell.Named<ConditioningControlPanel.Avalonia.Views.Tabs.PresetsTabView>("PresetsTab")!;
                typeof(ConditioningControlPanel.Avalonia.Views.Tabs.PresetsTabView)
                    .GetMethod("SelectPreset", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                    .Invoke(tab, new object[] { preset });
                var pill = tab.FindControl<StackPanel>("PresetShareStatusHost")!;
                Assert.Contains("⏳ " + Loc.Get("catalogue_status_pending"), Texts(pill));

                await shell.CheckCatalogueSubmissionStatusesAsync(MainShellWindow.CatalogueKindPresets, force: true);
                Assert.Contains("https://app.cclabs.app/api/catalogue/presets/mine", fake.Seen);
                var rec = s.CataloguePresetSubmissions[preset.Id];
                Assert.Equal("approved", rec.Status);
                Assert.True(rec.AcceptedNotified);
                Assert.Contains("✅ " + Loc.Get("catalogue_status_approved"), Texts(pill));
                var toast = Loc.GetF("catalogue_submission_accepted_toast_fmt", preset.Id);
                Assert.Single(Texts(host), t => t == toast);
                // WPF accepted notifications persist until dismissed: no expiry timer.
                var accepted = host.Children.OfType<Border>().Single(b => Texts(b).Contains(toast));
                Assert.Null(accepted.Tag);

                // Nothing left open: the next forced poll makes no request and no second toast.
                var before = fake.Seen.Count;
                await shell.CheckCatalogueSubmissionStatusesAsync(MainShellWindow.CatalogueKindPresets, force: true);
                Assert.Equal(before, fake.Seen.Count);
                Assert.Single(Texts(host), t => t == toast);
                // WPF acceptance notices stay until answered, beyond this head's old 15-second expiry.
                var notice = host.Children.OfType<Border>()
                    .Single(b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == toast));
                Assert.Null(notice.Tag); // sticky: no expiry timer
                notice.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ToastDismiss")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Contains("catalogue_submission_accepted_c1", s.DismissedNotificationKeys);
                Assert.False(notice.IsHitTestVisible); // fading out
            }
            finally
            {
                AppA.Notifications.Dismiss("catalogue_submission_accepted_c1");
                s.DismissedNotificationKeys.Remove("catalogue_submission_accepted_c1");
                shell.Close();
                s.CataloguePresetSubmissions.Remove(preset.Id);
                AppA.Notifications.Dismiss("catalogue_submission_accepted_c1");
                (AppA.Catalogue, CoreSecrets.RetrieveProvider) = (oldClient, oldGet);
            }
        });
    }

    [Fact]
    public async Task DeeperMinePollToastsTheAcceptanceAsASticky()
    {
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            Setup();
            var s = CoreSettings.Current;
            const string key = "deeper-sticky-test/Alpha.deeper";
            var fake = new Fake
            {
                Respond = r => r.RequestUri!.AbsolutePath == "/api/auth/token-exchange"
                    ? $"{{\"access_token\":\"sb\",\"expires_at\":\"{DateTimeOffset.UtcNow.AddHours(1):O}\"}}"
                    : "{\"enhancements\":[{\"id\":\"d1\",\"status\":\"approved\"}]}",
            };
            var (oldClient, oldGet) = (AppA.Catalogue, CoreSecrets.RetrieveProvider);
            AppA.Catalogue = new CatalogueClient(() => "tok", () => "uid", "test", fake);
            s.DeeperSubmissions[key] = new DeeperSubmissionRecord { CatalogueId = "d1", Status = "pending" };
            var host = new StackPanel();
            AppA.Notifications.AttachHost(host);
            var shell = new MainShellWindow();
            CoreSecrets.RetrieveProvider = _ => null;
            shell.Show();
            CoreSecrets.RetrieveProvider = n => n == CoreSecrets.AuthToken ? "tok" : null;
            try
            {
                await shell.CheckDeeperSubmissionStatusesAsync(force: true);
                Assert.Contains("https://app.cclabs.app/api/enhancements/mine", fake.Seen);
                var toast = Loc.GetF("deeper_submission_accepted_toast_fmt", "Alpha");
                // WPF DeeperSubmissions.cs:169 is ShowSticky: no expiry timer.
                var accepted = host.Children.OfType<Border>().Single(b => Texts(b).Contains(toast));
                Assert.Null(accepted.Tag);
            }
            finally
            {
                shell.Close();
                s.DeeperSubmissions.Remove(key);
                AppA.Notifications.Dismiss("deeper_submission_accepted_d1");
                (AppA.Catalogue, CoreSecrets.RetrieveProvider) = (oldClient, oldGet);
            }
        });
    }
}
