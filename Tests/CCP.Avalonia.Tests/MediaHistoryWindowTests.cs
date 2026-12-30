using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Fyp.Online;
using App = ConditioningControlPanel.Avalonia.App;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>win-media-history: the Media Log reads the real shared log (not placeholders), filters
/// audio, plans each preview like WPF, follows live entries and clears behind a confirm.</summary>
public sealed class MediaHistoryWindowTests
{
    [Fact]
    public Task MediaLog_shows_the_real_log_filters_previews_follows_and_clears() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var dir = Directory.CreateTempSubdirectory("ccp-mhw-").FullName;
        var png = Path.Combine(dir, "still.png");
        using (var rt = new RenderTargetBitmap(new PixelSize(8, 8))) rt.Save(png);
        File.WriteAllBytes(Path.Combine(dir, "drain.mp3"), new byte[] { 0xFF, 0xFB });   // present: a missing clip is "file not found" (WPF order)
        var history = new MediaHistoryService(Path.Combine(dir, "media_history.json"));
        var before = App.MediaHistory;
        MediaHistoryWindow? w = null;
        try
        {
            App.MediaHistory = history;
            history.RecordImages(new[] { png });
            history.RecordVideo(Path.Combine(dir, "gone.mp4"));
            history.RecordAudio(Path.Combine(dir, "drain.mp3"));
            history.RecordImages(new[] { "https://cdn.example.com/x.jpg" });

            w = new MediaHistoryWindow();
            w.Show();
            Dispatcher.UIThread.RunJobs();
            var list = w.FindControl<ListBox>("MediaList")!;
            MediaHistoryRow Row(int i) => (MediaHistoryRow)list.Items[i]!;
            string Text(string name) => w.FindControl<TextBlock>(name)!.Text ?? "";
            bool Shown(string name) => w.FindControl<Control>(name)!.IsVisible;
            void Click(string name) { w.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs(); }

            Assert.Equal(4, list.ItemCount);                                  // the log, newest first
            Assert.Equal("https://cdn.example.com/x.jpg", Row(0).Entry.FilePath);
            Assert.Equal(Loc.GetF("label_media_entry_count", 4), Text("TxtCount"));

            Click("BtnFilterAudio");
            Assert.Equal(1, list.ItemCount);
            Assert.Equal(MediaType.Audio, Row(0).Entry.Type);
            Assert.Equal(Loc.GetF("label_media_entry_count_filtered", 1, 4), Text("TxtCount"));
            list.SelectedIndex = 0;
            Assert.Equal(Loc.Get("label_media_audio_preview"), Text("PreviewMissing"));   // never decoded as a picture

            Click("BtnFilterAll");
            list.SelectedIndex = 0;                                          // online entry
            Assert.Equal(Loc.Get("label_media_streamed_only"), Text("PreviewMissing"));
            Assert.True(Shown("BtnPreviewCopyLink"));
            Assert.True(Shown("BtnPreviewOpenSource"));
            Assert.False(Shown("BtnPreviewOpenFolder"));
            Assert.False(Row(0).FolderButtonVisible);

            list.SelectedIndex = 2;                                          // a video whose file is gone
            Assert.Equal(Loc.Get("label_file_not_found"), Text("PreviewMissing"));
            Assert.False(Shown("BtnPreviewCopyLink"));
            Assert.True(Shown("BtnPreviewOpenFolder"));

            list.SelectedIndex = 3;                                          // the real still
            Assert.True(Shown("PreviewImage"));
            Assert.NotNull(w.FindControl<Image>("PreviewImage")!.Source);
            Assert.NotNull(Row(3).Thumb);
            Assert.Null(Row(2).Thumb);                                       // videos: glyph, no decode

            history.RecordVideo(Path.Combine(dir, "live.mp4"));              // a clip plays while open
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(5, list.ItemCount);
            Assert.EndsWith("live.mp4", Row(0).Entry.FilePath);

            Click("BtnClear");
            var dialog = Assert.Single(w.OwnedWindows.OfType<MessageDialog>());
            dialog.FindControl<Button>("BtnOk")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, history.Count);
            Assert.True(Shown("TxtEmpty"));
            Assert.False(Shown("MediaList"));

            w.Close();
            Dispatcher.UIThread.RunJobs();
            history.RecordAudio(Path.Combine(dir, "after.mp3"));              // a closed window no longer listens
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, list.ItemCount);
        }
        finally
        {
            w?.Close();
            App.MediaHistory = before;
            history.Dispose();
            Dispatcher.UIThread.RunJobs();
            Directory.Delete(dir, true);
        }
        return Task.CompletedTask;
    });

    /// <summary>Lane s10 item 4, WPF MediaHistoryWindow.xaml.cs:186-354 (ShowPreview with RemoteMediaCache.IsCached,
    /// ShowRemotePreview fetch false): an online still the device still holds previews at once, from that copy, with no
    /// fetch and whatever the consent (it reads only what is already here); a copy dropped since the pick (24 h, the
    /// Scrolller off switch, a purge) is the streamed-only card; a held copy that cannot be read is "no preview".</summary>
    [Fact]
    public Task MediaLog_previews_an_online_still_from_the_device_cache_without_a_fetch() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var dir = Directory.CreateTempSubdirectory("ccp-mhw-cache-").FullName;
        var png = Path.Combine(dir, "held.png");
        using (var rt = new RenderTargetBitmap(new PixelSize(8, 8))) rt.Save(png);
        var junk = Path.Combine(dir, "junk.jpg");
        File.WriteAllBytes(junk, new byte[] { 1, 2, 3 });
        const string held = "https://images.scrolller.com/held.jpg", unreadable = "https://images.scrolller.com/junk.jpg";
        var history = new MediaHistoryService(Path.Combine(dir, "media_history.json"));
        var s = ConditioningControlPanel.CoreSettings.Current;
        var (before, source, consent) = (App.MediaHistory, s.MediaSource, s.RemoteMediaConsented);
        var (fetch, cached, file) = (MediaHistoryWindow.FetchRemote, MediaHistoryWindow.RemoteCached, MediaHistoryWindow.RemoteCachedFile);
        var store = new System.Collections.Generic.Dictionary<string, string> { [held] = png, [unreadable] = junk };
        MediaHistoryWindow? w = null;
        try
        {
            MediaHistoryWindow.FetchRemote = (u, _) => throw new Xunit.Sdk.XunitException("a row click fetched " + u);
            MediaHistoryWindow.RemoteCached = u => store.ContainsKey(u);
            MediaHistoryWindow.RemoteCachedFile = u => store.TryGetValue(u, out var f) ? f : null;
            App.MediaHistory = history;
            history.RecordImages(new[] { unreadable });
            history.RecordImages(new[] { held });
            (s.MediaSource, s.RemoteMediaConsented) = ("mixed", false);

            w = new MediaHistoryWindow();
            w.Show();
            Dispatcher.UIThread.RunJobs();
            var list = w.FindControl<ListBox>("MediaList")!;
            bool Shown(string name) => w.FindControl<Control>(name)!.IsVisible;
            string Missing() => w.FindControl<TextBlock>("PreviewMissing")!.Text ?? "";
            void Settle(System.Func<bool> done)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (!done() && sw.Elapsed < System.TimeSpan.FromSeconds(10)) Dispatcher.UIThread.RunJobs();
            }

            list.SelectedIndex = 0;                                          // held: drawn at once, no consent needed, no fetch
            Settle(() => Shown("PreviewImage"));
            Assert.True(Shown("PreviewImage"));
            Assert.NotNull(w.FindControl<Image>("PreviewImage")!.Source);
            Assert.False(Shown("PreviewMissing"));
            Assert.False(Shown("BtnPreviewLoad"));
            Assert.True(Shown("BtnPreviewCopyLink"));                        // still an online row: link, never a folder
            Assert.False(Shown("BtnPreviewOpenFolder"));
            Assert.True(w.Credit.Shown);                                     // "via Scrolller"

            list.SelectedIndex = 1;                                          // held, but not readable
            Settle(() => Shown("PreviewMissing"));
            Assert.Equal(Loc.Get("label_no_preview"), Missing());
            Assert.False(Shown("BtnPreviewLoad"));                           // no consent: no fetch button even then

            store.Remove(held);                                              // expired or switched off since: streamed only
            list.SelectedIndex = 1;
            Settle(() => Shown("PreviewMissing"));
            list.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            Assert.False(Shown("PreviewImage"));
            Assert.Equal(Loc.Get("label_media_streamed_only"), Missing());

            // Picked while held, dropped before the draw: the re-ask finds nothing and it is the streamed-only card.
            MediaHistoryWindow.RemoteCached = _ => true;
            s.RemoteMediaConsented = true;
            list.SelectedIndex = 1;
            Settle(() => Missing() == Loc.Get("label_no_preview"));
            list.SelectedIndex = 0;
            Settle(() => Shown("PreviewMissing"));
            Assert.Equal(Loc.Get("label_media_streamed_only"), Missing());
            Assert.True(Shown("BtnPreviewLoad"));                            // the retry, now that consent allows one
        }
        finally
        {
            w?.Close();
            (MediaHistoryWindow.FetchRemote, MediaHistoryWindow.RemoteCached, MediaHistoryWindow.RemoteCachedFile) = (fetch, cached, file);
            (App.MediaHistory, s.MediaSource, s.RemoteMediaConsented) = (before, source, consent);
            history.Dispose();
            Dispatcher.UIThread.RunJobs();
            Directory.Delete(dir, true);
        }
        return Task.CompletedTask;
    });

    /// <summary>WPF ExplorerLauncher (the file selected; its folder when gone or when the desktop cannot
    /// select) and WPF Load preview (only with remote-media consent, only stills, retry after a failed draw).</summary>
    [Fact]
    public Task MediaLog_reveals_the_file_and_loads_an_online_still_only_with_consent() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var dir = Directory.CreateTempSubdirectory("ccp-mhw-").FullName;
        var png = Path.Combine(dir, "still.png");
        using (var rt = new RenderTargetBitmap(new PixelSize(8, 8))) rt.Save(png);
        var history = new MediaHistoryService(Path.Combine(dir, "media_history.json"));
        var s = ConditioningControlPanel.CoreSettings.Current;
        var (before, source, consent) = (App.MediaHistory, s.MediaSource, s.RemoteMediaConsented);
        var (shell, select, fetch) = (ExternalOpener.Shell, ExternalOpener.SelectInFileManager, MediaHistoryWindow.FetchRemote);
        var opened = new System.Collections.Generic.List<string>();
        var selected = new System.Collections.Generic.List<string>();
        var selects = true;
        byte[]? served = null;
        MediaHistoryWindow? w = null;
        try
        {
            MediaHistoryRemoteMemo.Clear();
            ExternalOpener.Shell = t => { opened.Add(t); return true; };
            ExternalOpener.SelectInFileManager = p => { selected.Add(p); return selects; };
            MediaHistoryWindow.FetchRemote = (_, _) => Task.FromResult(served);
            App.MediaHistory = history;
            history.RecordImages(new[] { png });
            history.RecordVideo(Path.Combine(dir, "gone.mp4"));
            history.RecordVideo("https://cdn.example.com/v.mp4");
            history.RecordImages(new[] { "https://cdn.example.com/x.jpg" });
            (s.MediaSource, s.RemoteMediaConsented) = ("mixed", false);

            w = new MediaHistoryWindow();
            w.Show();
            Dispatcher.UIThread.RunJobs();
            var list = w.FindControl<ListBox>("MediaList")!;
            bool Shown(string name) => w.FindControl<Control>(name)!.IsVisible;
            string Missing() => w.FindControl<TextBlock>("PreviewMissing")!.Text ?? "";
            void Click(string name) { w.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs(); }
            void Press()                                                     // the user's click; pumps until the off-thread decode lands
            {
                Click("BtnPreviewLoad");
                var sw = System.Diagnostics.Stopwatch.StartNew();           // P73: bounded by time, not turns
                while (Shown("PreviewMissing") && Missing() == Loc.Get("label_media_loading_preview") && sw.Elapsed < System.TimeSpan.FromSeconds(10))
                    Dispatcher.UIThread.RunJobs();
            }

            list.SelectedIndex = 3;                                          // the still on disk: selected, not just its folder
            Click("BtnPreviewOpenFolder");
            Assert.Equal(new[] { png }, selected);
            Assert.Empty(opened);
            selects = false;                                                 // no FileManager1 on this desktop
            Click("BtnPreviewOpenFolder");
            Assert.Equal(new[] { dir }, opened);
            list.SelectedIndex = 2;                                          // the clip is gone: its folder (#998)
            Click("BtnPreviewOpenFolder");
            Assert.Equal(2, selected.Count);
            Assert.Equal(new[] { dir, dir }, opened);

            list.SelectedIndex = 0;                                          // online still, no consent: no fetch button
            Assert.False(Shown("BtnPreviewLoad"));
            s.RemoteMediaConsented = true;
            list.SelectedIndex = 1;                                          // an online clip never gets one
            Assert.False(Shown("BtnPreviewLoad"));
            list.SelectedIndex = 0;
            Assert.True(Shown("BtnPreviewLoad"));
            Assert.Equal(Loc.Get("label_media_streamed_only"), Missing());

            served = null;                                                   // the fetch came back empty (WPF :311-336: no stream, no decode)
            Press();
            Assert.Equal(Loc.Get("label_no_preview"), Missing());
            Assert.True(Shown("BtnPreviewLoad"));

            served = new byte[] { 1, 2, 3 };                                  // bytes came, none readable
            Press();
            Assert.Equal(Loc.Get("label_no_preview"), Missing());
            Assert.True(Shown("BtnPreviewLoad"));                            // the retry is back

            served = File.ReadAllBytes(png);
            Press();
            Assert.True(Shown("PreviewImage"));
            Assert.NotNull(w.FindControl<Image>("PreviewImage")!.Source);
            Assert.False(Shown("PreviewMissing"));
            Assert.False(Shown("BtnPreviewLoad"));

            s.RemoteMediaConsented = false;                                  // consent withdrawn: the press is refused too
            MediaHistoryRemoteMemo.Clear();                                  // (the still the press above kept in memory)
            list.SelectedIndex = 1;
            list.SelectedIndex = 0;
            served = File.ReadAllBytes(png);
            Press();
            Assert.False(Shown("PreviewImage"));
        }
        finally
        {
            w?.Close();
            (ExternalOpener.Shell, ExternalOpener.SelectInFileManager, MediaHistoryWindow.FetchRemote) = (shell, select, fetch);
            MediaHistoryRemoteMemo.Clear();
            (App.MediaHistory, s.MediaSource, s.RemoteMediaConsented) = (before, source, consent);
            history.Dispose();
            Dispatcher.UIThread.RunJobs();
            Directory.Delete(dir, true);
        }
    });

    /// <summary>WPF MediaHistoryWindow.xaml.cs:194-197, 305-312 on RemoteMediaCache: a non-Scrolller still that Load preview
    /// fetched stays in the process's memory (24 h from the download), so a later row click, in a reopened window too,
    /// draws it with no fetch. A Scrolller still is never kept there: only the device cache holds it (audit c4 items 9-10).</summary>
    [Fact]
    public Task MediaLog_keeps_a_loaded_non_Scrolller_still_in_memory_for_later_row_clicks() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var dir = Directory.CreateTempSubdirectory("ccp-mhw-memo-").FullName;
        var png = Path.Combine(dir, "still.png");
        using (var rt = new RenderTargetBitmap(new PixelSize(8, 8))) rt.Save(png);
        const string other = "https://cdn.example.com/memo.jpg", scrolller = "https://images.scrolller.com/memo.jpg";
        var history = new MediaHistoryService(Path.Combine(dir, "media_history.json"));
        var s = ConditioningControlPanel.CoreSettings.Current;
        var (before, source, consent) = (App.MediaHistory, s.MediaSource, s.RemoteMediaConsented);
        var (fetch, cached, file, clock) = (MediaHistoryWindow.FetchRemote, MediaHistoryWindow.RemoteCached, MediaHistoryWindow.RemoteCachedFile, MediaHistoryRemoteMemo.UtcNow);
        var now = new System.DateTime(2026, 12, 9, 12, 0, 0, System.DateTimeKind.Utc);
        var fetches = new System.Collections.Generic.List<string>();
        MediaHistoryWindow? w = null;
        try
        {
            MediaHistoryRemoteMemo.Clear();
            MediaHistoryRemoteMemo.UtcNow = () => now;
            MediaHistoryWindow.FetchRemote = (u, _) => { fetches.Add(u); return Task.FromResult<byte[]?>(File.ReadAllBytes(png)); };
            MediaHistoryWindow.RemoteCached = _ => false;                    // the device cache holds nothing
            MediaHistoryWindow.RemoteCachedFile = _ => null;
            App.MediaHistory = history;
            history.RecordImages(new[] { scrolller });
            history.RecordImages(new[] { other });
            (s.MediaSource, s.RemoteMediaConsented) = ("mixed", true);

            bool Shown(string name) => w!.FindControl<Control>(name)!.IsVisible;
            void Settle(System.Func<bool> done)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (!done() && sw.Elapsed < System.TimeSpan.FromSeconds(10)) Dispatcher.UIThread.RunJobs();
            }
            ListBox Open()
            {
                w?.Close();
                w = new MediaHistoryWindow();
                w.Show();
                Dispatcher.UIThread.RunJobs();
                return w.FindControl<ListBox>("MediaList")!;
            }
            void Load()
            {
                w!.FindControl<Button>("BtnPreviewLoad")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Settle(() => Shown("PreviewImage"));
            }

            var list = Open();
            list.SelectedIndex = 0;                                          // the other host: streamed only, then loaded
            Assert.True(Shown("BtnPreviewLoad"));
            Load();
            list.SelectedIndex = 1;                                          // Scrolller: loaded through its own cache
            Load();
            Assert.Equal(new[] { other, scrolller }, fetches);

            list = Open();                                                   // a reopened window, clicks only
            list.SelectedIndex = 0;
            Settle(() => Shown("PreviewImage"));
            Assert.True(Shown("PreviewImage"));
            Assert.False(Shown("BtnPreviewLoad"));
            list.SelectedIndex = 1;                                          // the Scrolller still was not kept in memory
            Dispatcher.UIThread.RunJobs();
            Assert.False(Shown("PreviewImage"));
            Assert.True(Shown("BtnPreviewLoad"));
            Assert.Equal(2, fetches.Count);

            now = now.AddHours(24);                                          // a day after the download it is gone
            list.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            Assert.False(Shown("PreviewImage"));
            Assert.True(Shown("BtnPreviewLoad"));
        }
        finally
        {
            w?.Close();
            (MediaHistoryWindow.FetchRemote, MediaHistoryWindow.RemoteCached, MediaHistoryWindow.RemoteCachedFile, MediaHistoryRemoteMemo.UtcNow) = (fetch, cached, file, clock);
            MediaHistoryRemoteMemo.Clear();
            (App.MediaHistory, s.MediaSource, s.RemoteMediaConsented) = (before, source, consent);
            history.Dispose();
            Dispatcher.UIThread.RunJobs();
            Directory.Delete(dir, true);
        }
        return Task.CompletedTask;
    });

    /// <summary>WPF MediaHistoryWindow.xaml.cs:512 BrowserLauncher.OpenUrlOrPrompt (Helpers/BrowserLauncher.cs:62-82): with
    /// no browser to open, the link is copied and a box says so (audit c4 item 11: this head copied silently).</summary>
    [Fact]
    public Task MediaLog_open_source_with_no_browser_copies_the_link_and_says_so() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var dir = Directory.CreateTempSubdirectory("ccp-mhw-src-").FullName;
        var history = new MediaHistoryService(Path.Combine(dir, "media_history.json"));
        var before = App.MediaHistory;
        var old = (ExternalOpener.Shell, ExternalOpener.IsWindows, ExternalOpener.StartBrowserFallback);
        var opened = new System.Collections.Generic.List<Window>();
        using var hook = Window.WindowOpenedEvent.AddClassHandler<Window>((x, _) => opened.Add(x));
        MediaHistoryWindow? w = null;
        try
        {
            ExternalOpener.Shell = _ => false;
            ExternalOpener.IsWindows = () => true;
            ExternalOpener.StartBrowserFallback = _ => false;
            App.MediaHistory = history;
            history.RecordImages(new[] { "https://cdn.example.com/src.jpg" });
            w = new MediaHistoryWindow();
            w.Show();
            Dispatcher.UIThread.RunJobs();
            w.FindControl<ListBox>("MediaList")!.SelectedIndex = 0;
            w.FindControl<Button>("BtnPreviewOpenSource")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!opened.OfType<ConditioningControlPanel.Avalonia.Views.Dialogs.MessageDialog>().Any() && sw.Elapsed < System.TimeSpan.FromSeconds(5))
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10);
            }
            var box = Assert.Single(opened.OfType<ConditioningControlPanel.Avalonia.Views.Dialogs.MessageDialog>());
            Assert.Equal(Loc.Get("title_open_link_in_browser"), box.Title);
            Assert.Contains("https://cdn.example.com/src.jpg", box.FindControl<TextBlock>("TxtMessage")!.Text);
        }
        finally
        {
            foreach (var x in opened.ToArray()) x.Close();
            w?.Close();
            (ExternalOpener.Shell, ExternalOpener.IsWindows, ExternalOpener.StartBrowserFallback) = old;
            App.MediaHistory = before;
            history.Dispose();
            Dispatcher.UIThread.RunJobs();
            Directory.Delete(dir, true);
        }
    });

    [Fact]
    public async Task Online_still_fetch_follows_redirects_by_hand_and_stops_at_five_hops()
    {
        var hops = new System.Collections.Generic.List<string>();
        int redirects = 2;
        Task<System.Net.Http.HttpResponseMessage> Get(System.Uri u, System.Threading.CancellationToken _)
        {
            hops.Add(u.ToString());
            if (hops.Count <= redirects)
            {
                var r = new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.Found);
                r.Headers.Location = hops.Count == 1 ? new System.Uri("https://cdn2.example.com/a.jpg") : new System.Uri("/b.jpg", System.UriKind.Relative);
                return Task.FromResult(r);
            }
            return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new System.Net.Http.ByteArrayContent(new byte[] { 7, 8 }) });
        }
        var bytes = await MediaHistoryWindow.FetchFollowingRedirectsAsync(Get, "https://cdn.example.com/x.jpg", default);
        Assert.Equal(new byte[] { 7, 8 }, bytes);
        Assert.Equal(new[] { "https://cdn.example.com/x.jpg", "https://cdn2.example.com/a.jpg", "https://cdn2.example.com/b.jpg" }, hops);

        (hops, redirects) = (new(), 99);                                    // a redirect loop gives up, never spins
        Assert.Null(await MediaHistoryWindow.FetchFollowingRedirectsAsync(Get, "https://cdn.example.com/x.jpg", default));
        Assert.Equal(6, hops.Count);

        hops = new();                                                       // https -> http is refused, as .NET's auto-redirect does
        Task<System.Net.Http.HttpResponseMessage> Downgrade(System.Uri u, System.Threading.CancellationToken _)
        {
            hops.Add(u.ToString());
            var r = new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.Found);
            r.Headers.Location = new System.Uri("http://cdn.example.com/x.jpg");
            return Task.FromResult(r);
        }
        Assert.Null(await MediaHistoryWindow.FetchFollowingRedirectsAsync(Downgrade, "https://cdn.example.com/x.jpg", default));
        Assert.Single(hops);
    }

    /// <summary>R2-1 (port review 7.2): Load preview on a Scrolller row goes through the device cache (charged, off
    /// switch, consent), never a direct fetch; any other online still is fetched with the app's honest user-agent,
    /// never a browser's, and no scrolller.com Referer.</summary>
    [Fact]
    public async Task Online_preview_fetch_is_honest_and_never_fetches_Scrolller_directly()
    {
        var (get, consent) = (MediaHistoryWindow.DirectGet, ScrolllerDiskCache.RemoteConsent);
        try
        {
            var direct = new System.Collections.Generic.List<string>();
            MediaHistoryWindow.DirectGet = (u, _) =>
            {
                direct.Add(u.Host);
                return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new System.Net.Http.ByteArrayContent(new byte[] { 1 }) });
            };
            ScrolllerDiskCache.RemoteConsent = () => false;   // the cache refuses: nothing else may fetch it instead
            Assert.Null(await MediaHistoryWindow.FetchRemote("https://images.scrolller.com/a/b.jpg", default));
            Assert.Empty(direct);
            Assert.Equal(new byte[] { 1 }, await MediaHistoryWindow.FetchRemote("https://cdn.example.com/x.jpg", default));
            Assert.Equal(new[] { "cdn.example.com" }, direct);
        }
        finally { (MediaHistoryWindow.DirectGet, ScrolllerDiskCache.RemoteConsent) = (get, consent); }

        var src = SourceText("CCP.Avalonia", "Views", "Windows", "MediaHistoryWindow.axaml.cs");
        Assert.DoesNotContain("Chrome/", src);
        Assert.DoesNotContain("\"Referer\"", src);
        Assert.Contains("ScrolllerSource.HonestUserAgent", src);
    }

    private static string SourceText(params string[] parts)
    {
        var dir = new DirectoryInfo(System.AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "ConditioningControlPanel.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray()));
    }

    /// <summary>WPF MediaHistoryWindow.xaml.cs:35/192/394: "via Scrolller" sits on the preview of a Scrolller
    /// row, never on a local or other online row, and goes when nothing is selected.</summary>
    [Fact]
    public Task Scrolller_rows_carry_the_via_Scrolller_mark() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var dir = Directory.CreateTempSubdirectory("ccp-mhw-").FullName;
        var history = new MediaHistoryService(Path.Combine(dir, "media_history.json"));
        var before = App.MediaHistory;
        MediaHistoryWindow? w = null;
        try
        {
            App.MediaHistory = history;
            history.RecordImages(new[] { Path.Combine(dir, "local.png") });
            history.RecordImages(new[] { "https://cdn.example.com/x.jpg" });
            history.RecordImages(new[] { "https://images.scrolller.com/abc.jpg" });
            w = new MediaHistoryWindow();
            w.Show();
            Dispatcher.UIThread.RunJobs();
            var list = w.FindControl<ListBox>("MediaList")!;
            Assert.Same(w.FindControl<Image>("PreviewImage")!.Parent, w.Credit.Parent);   // on the preview, as WPF

            list.SelectedIndex = 0;                                          // the Scrolller picture (newest)
            Assert.True(w.Credit.Shown);
            list.SelectedIndex = 1;                                          // another site
            Assert.False(w.Credit.Shown);
            list.SelectedIndex = 0;
            list.SelectedIndex = 2;                                          // a local file
            Assert.False(w.Credit.Shown);
            list.SelectedIndex = 0;
            list.SelectedItem = null;
            Assert.False(w.Credit.Shown);
        }
        finally
        {
            w?.Close();
            App.MediaHistory = before;
            history.Dispose();
            Dispatcher.UIThread.RunJobs();
            Directory.Delete(dir, true);
        }
        return Task.CompletedTask;
    });

    /// <summary>WPF MediaHistoryWindow.xaml:232-237: the source line is a read-only box capped at 54 px that
    /// scrolls, so a long link that wraps past three lines can still be read to its end and selected.</summary>
    [Fact]
    public Task MediaLog_long_source_link_scrolls_inside_its_54px_box() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var dir = Directory.CreateTempSubdirectory("ccp-mhw-").FullName;
        var history = new MediaHistoryService(Path.Combine(dir, "media_history.json"));
        var before = App.MediaHistory;
        MediaHistoryWindow? w = null;
        try
        {
            App.MediaHistory = history;
            var url = "https://cdn.example.com/" + string.Concat(Enumerable.Repeat("a-very-long-path-segment/", 24)) + "x.jpg";
            // Evidence runs only: real pictures from the local kit sit under the link, so the list shows real thumbs.
            var evidence = System.Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR");
            var kit = @"C:\tc-ad\pics\2026-11-26\stills";
            if (!string.IsNullOrEmpty(evidence) && Directory.Exists(kit))
                history.RecordImages(Directory.GetFiles(kit, "*.jpg").Take(4).ToArray());
            history.RecordImages(new[] { url });
            w = new MediaHistoryWindow();
            w.Show();
            Dispatcher.UIThread.RunJobs();
            w.FindControl<ListBox>("MediaList")!.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            var path = w.FindControl<SelectableTextBlock>("PreviewPath")!;
            var scroll = Assert.IsType<ScrollViewer>(path.Parent);
            Assert.Equal(54, scroll.MaxHeight);
            Assert.Equal(global::Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, scroll.VerticalScrollBarVisibility);
            Assert.Contains("x.jpg", path.Text);
            w.UpdateLayout();
            Assert.True(scroll.Bounds.Height <= 54);
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height);   // the rest of the link is a scroll away
            if (!string.IsNullOrEmpty(evidence))
            {
                Directory.CreateDirectory(evidence);
                for (int i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); System.Threading.Thread.Sleep(50); }   // thumbs decode
                HeadlessRendering.RenderLiveTree(w);
                using var frame = w.CaptureRenderedFrame();
                frame?.Save(Path.Combine(evidence, "MediaLog-long-link.png"));
            }
        }
        finally
        {
            w?.Close();
            App.MediaHistory = before;
            history.Dispose();
            Dispatcher.UIThread.RunJobs();
            Directory.Delete(dir, true);
        }
        return Task.CompletedTask;
    });

    /// <summary>Preview bug 30 request: a web video the companion opened (Takeover, a chat pick) is a video row in
    /// the Media Log, named by its pool title or else its address, saying under the name that the companion played
    /// it, with the online preview card (copy link, open source) and no folder button.</summary>
    [Fact]
    public Task MediaLog_lists_the_web_videos_the_companion_opened_and_marks_them() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var dir = Directory.CreateTempSubdirectory("ccp-mhw-").FullName;
        var history = new MediaHistoryService(Path.Combine(dir, "media_history.json"));
        var before = App.MediaHistory;
        MediaHistoryWindow? w = null;
        const string pooled = "https://hypnotube.com/video/shs-plapping-to-bbc-132537.html";
        const string named = "https://hypnotube.com/video/whiteboi-relapse-132046.html";
        try
        {
            App.MediaHistory = history;
            history.RecordVideo(Path.Combine(dir, "own.mp4"));
            MainShellWindow.LogCompanionWebVideo(named, null);                // a chat pick: no pool here, so the address names it
            MainShellWindow.LogCompanionWebVideo(pooled, "SHS Plapping To BBC");   // Takeover passes the pool title

            w = new MediaHistoryWindow();
            w.Show();
            Dispatcher.UIThread.RunJobs();
            var list = w.FindControl<ListBox>("MediaList")!;
            MediaHistoryRow Row(int i) => (MediaHistoryRow)list.Items[i]!;
            string Text(string name) => w.FindControl<TextBlock>(name)!.Text ?? "";
            bool Shown(string name) => w.FindControl<Control>(name)!.IsVisible;
            void Click(string name) { w.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs(); }

            Assert.Equal(3, list.ItemCount);
            Assert.Equal("SHS Plapping To BBC", Row(0).DisplayName);
            Assert.Equal("Whiteboi Relapse", Row(1).DisplayName);
            var mark = " \u00B7 " + Loc.Get("media_log_by_companion");
            Assert.EndsWith(mark, Row(0).TimeText);
            Assert.EndsWith(mark, Row(1).TimeText);
            Assert.DoesNotContain(Loc.Get("media_log_by_companion"), Row(2).TimeText);
            Assert.Equal(Loc.Get("badge_video"), Row(0).TypeBadge);
            Assert.False(Row(0).FolderButtonVisible);

            list.SelectedIndex = 0;
            Assert.Equal(Loc.Get("label_media_streamed_only"), Text("PreviewMissing"));
            Assert.True(Shown("BtnPreviewCopyLink"));
            Assert.True(Shown("BtnPreviewOpenSource"));

            Click("BtnFilterVideos");
            Assert.Equal(3, list.ItemCount);
            Click("BtnFilterImages");
            Assert.Equal(0, list.ItemCount);
        }
        finally
        {
            w?.Close();
            App.MediaHistory = before;
            history.Dispose();
            Dispatcher.UIThread.RunJobs();
            Directory.Delete(dir, true);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task MediaLog_animates_animated_webp_while_keeping_static_webp_still() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        const string stillWebp = "UklGRjwAAABXRUJQVlA4IDAAAADQAQCdASoCAAIAAUAmJaACdLoB+AADsAD+8ut//NgVzXPv9//S4P0uD9Lg/9KQAAA=";
        const string animWebp = "UklGRsQAAABXRUJQVlA4WAoAAAACAAAAAQAAAQAAQU5JTQYAAAAAAAAAAABBTk1GSgAAAAAAAAAAAAEAAAEAAGQAAAJWUDggMgAAADABAJ0BKgIAAgABQCYloAADcAD+8ut///mwP/bz/wR6Af//0uD//pcH//S4P/SkAAAAQU5NRkYAAAAAAAAAAAABAAABAABkAAAAVlA4IC4AAAA0AQCdASoCAAIAAAAmJaAAA3AA/vtV4///S4P/+lwf/9Lg/9Lg//rV5Vesq6AA";
        var dir = Directory.CreateTempSubdirectory("ccp-mhw-webp-").FullName;
        var still = Path.Combine(dir, "still.webp");
        var anim = Path.Combine(dir, "anim.webp");
        System.IO.File.WriteAllBytes(still, System.Convert.FromBase64String(stillWebp));
        System.IO.File.WriteAllBytes(anim, System.Convert.FromBase64String(animWebp));
        var history = new MediaHistoryService(Path.Combine(dir, "media_history.json"));
        var before = App.MediaHistory;
        MediaHistoryWindow? w = null;
        try
        {
            App.MediaHistory = history;
            history.RecordImages(new[] { still, anim });
            w = new MediaHistoryWindow();
            w.Show();
            Dispatcher.UIThread.RunJobs();
            var list = w.FindControl<ListBox>("MediaList")!;

            list.SelectedIndex = 0; // newest: anim.webp
            await w.GifAnimationTask!;
            Assert.Equal(2, w.GifFrameCount);
            Assert.True(w.GifAnimating);

            list.SelectedIndex = 1; // still.webp
            await w.GifAnimationTask!;
            Assert.Equal(0, w.GifFrameCount);
            Assert.False(w.GifAnimating);
            Assert.NotNull(w.FindControl<Image>("PreviewImage")!.Source);
        }
        finally
        {
            w?.Close();
            App.MediaHistory = before;
            history.Dispose();
            Dispatcher.UIThread.RunJobs();
            Directory.Delete(dir, true);
        }
    });
}
