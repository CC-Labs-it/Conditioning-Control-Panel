using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Packs;
using Xunit;
namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class AssetsTabPacksCatalogTests
{
    [Fact]
    public Task SplitterRowWheelAndCreatorDiscordCtaWork() => RunAsync(async (win, tab, _, _, _) =>
    {
        Assert.True(tab.MediaLayout.RowDefinitions[3].Height.IsAuto);
        tab.PacksSection.IsVisible = true;
        win.Width = 340; win.UpdateLayout(); Dispatcher.UIThread.RunJobs(); win.UpdateLayout();
        var wheel = new PointerWheelEventArgs(tab.PacksScrollViewer, new Pointer(1, PointerType.Mouse, true), win, new Point(10, 10), 0, default, KeyModifiers.None, new Vector(0, -1));
        tab.PacksScrollViewer.RaiseEvent(wheel); Dispatcher.UIThread.RunJobs();
        Assert.True(wheel.Handled); Assert.True(tab.PacksScrollViewer.Offset.X > 0);
        var sink = new HostSink(); var oldLog = Serilog.Log.Logger;
        Serilog.Log.Logger = new Serilog.LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        try { tab.BtnCreatorDiscord.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await WaitAsync(() => sink.Hosts.Contains(new Uri(DiscordLinks.Invite).Host)); }
        finally { Serilog.Log.Logger = oldLog; }
    });

    [Fact]
    public Task DownloadClickConfirmsAndUninstalls() => RunAsync(async (win, tab, store, handler, seed) =>
    {
        seed("alpha-pack");
        tab.PacksSection.IsVisible = true;
        await tab.RefreshPacksAsync();
        win.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        var card = ((IEnumerable<PackCardViewModel>)tab.PackCardsItemsControl.ItemsSource!).First();
        var button = tab.PackCardsItemsControl.GetVisualDescendants().OfType<Border>()
            .First(b => b.Classes.Contains("packCard") && b.DataContext == card).GetVisualDescendants().OfType<Button>().First();
        var confirms = 0;
        tab.Confirm = (_, _) => { confirms++; return Task.FromResult(confirms > 1); };
        tab.Inform = (_, _) => Task.CompletedTask;
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(store.IsPackInstalled(card.Pack.Id));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitAsync(() => !store.IsPackInstalled(card.Pack.Id));
        Assert.Equal(2, confirms);
        Assert.False(card.Pack.IsDownloaded);
        Assert.False(card.Pack.IsActive);
    });

    [Fact]
    public Task DownloadClickRejectsNonHttpsAndKeepsAuthHandler() => RunAsync(async (win, tab, store, handler, seed) =>
    {
        var informs = new List<string>();
        tab.Inform = (title, _) => { informs.Add(title); return Task.CompletedTask; };
        tab.Confirm = (_, _) => Task.FromResult(true);
        tab.PacksSection.IsVisible = true;
        await tab.RefreshPacksAsync();
        win.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        var cards = ((IEnumerable<PackCardViewModel>)tab.PackCardsItemsControl.ItemsSource!).ToArray();
        Button ButtonFor(PackCardViewModel card) => tab.PackCardsItemsControl.GetVisualDescendants().OfType<Border>()
            .First(b => b.Classes.Contains("packCard") && b.DataContext == card).GetVisualDescendants().OfType<Button>().First();
        // The test sandbox refuses every open and logs the host, so a logged host proves the click reached the opener.
        var sink = new HostSink(); var oldLog = Serilog.Log.Logger;
        Serilog.Log.Logger = new Serilog.LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        try
        {
            cards[1].Pack.ExternalUrl = "http://plain.example.org/pack";
            ButtonFor(cards[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            cards[1].Pack.ExternalUrl = "https://secure.example.org/pack";
            ButtonFor(cards[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitAsync(() => sink.Hosts.Contains("secure.example.org"));
            Assert.DoesNotContain("plain.example.org", sink.Hosts);
            handler.Mode = 401; CoreAccount.UnifiedUserId = null;
            ButtonFor(cards[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitAsync(() => informs.Contains(Loc.Get("title_login_required")));
            Assert.False(cards[0].Pack.IsDownloading);
            Assert.DoesNotContain(Loc.Get("title_error"), informs);
        }
        finally { Serilog.Log.Logger = oldLog; }
    });

    [Fact]
    public Task RefreshActivateDeleteAllAndServiceEventsWork() => RunAsync(async (win, tab, store, handler, seed) =>
    {
        var informs = new List<(string Title, string Msg)>();
        tab.Confirm = (_, _) => Task.FromResult(true);
        tab.Inform = (t, m) => { informs.Add((t, m)); return Task.CompletedTask; };
        tab.PacksSection.IsVisible = true;
        tab.BtnDeleteDownloadedPacks.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitAsync(() => informs.Any(i => i.Msg == Loc.Get("msg_no_downloaded_packs_to_delete")));
        seed("alpha-pack");
        tab.BtnRefreshPacks.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        IReadOnlyList<PackCardViewModel> cards = Array.Empty<PackCardViewModel>();
        await WaitAsync(() => { win.UpdateLayout(); cards = (tab.PackCardsItemsControl.ItemsSource as IEnumerable<PackCardViewModel>)?.ToArray() ?? Array.Empty<PackCardViewModel>(); return cards.Count == 2 && tab.PackCardsItemsControl.GetVisualDescendants().OfType<Border>().Count(b => b.Classes.Contains("packCard")) == 2 && cards[0].Name == "Alpha Pack"; });
        Assert.Equal(new[] { "Alpha Pack", "Ext Pack" }, cards.Select(c => c.Name).ToArray());
        Assert.True(cards[0].IsDownloaded);
        var activateBtn = tab.PackCardsItemsControl.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("packCard") && b.DataContext is PackCardViewModel { Name: "Alpha Pack" }).GetVisualDescendants().OfType<Button>().ElementAt(1);
        activateBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitAsync(() => !store.IsPackActive("alpha-pack") && tab.AssetTree.All(n => !n.IsPackFolder));
        activateBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitAsync(() => store.IsPackActive("alpha-pack") && tab.AssetTree.Any(n => n.IsPackFolder));
        informs.Clear(); tab.BtnDeleteDownloadedPacks.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitAsync(() => !store.IsPackInstalled("alpha-pack") && informs.Any(i => i.Msg == Loc.Get("msg_all_downloaded_packs_have_been_deleted_nyour")));
        Assert.False(cards[0].IsDownloaded);
        var ct = TestContext.Current.CancellationToken;
        informs.Clear(); handler.Mode = 401; CoreAccount.UnifiedUserId = null;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ContentPackService.Current!.InstallPackAsync(new ContentPack { Id = "alpha-pack", Name = "Alpha Pack" }, ct: ct));
        await WaitAsync(() => informs.Any(i => i.Title == Loc.Get("title_login_required")));
        informs.Clear(); CoreAccount.UnifiedUserId = "u-1";
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ContentPackService.Current!.InstallPackAsync(new ContentPack { Id = "alpha-pack", Name = "Alpha Pack" }, ct: ct));
        await WaitAsync(() => informs.Any(i => i.Title == Loc.Get("title_authentication_required")));
        informs.Clear(); handler.Mode = 429;
        var rl = new ContentPack { Id = "alpha-pack", Name = "Alpha Pack", IsDownloading = true };
        await Assert.ThrowsAsync<PackRateLimitException>(() => ContentPackService.Current!.InstallPackAsync(rl, ct: ct));
        await WaitAsync(() => !rl.IsDownloading && informs.Any(i => i.Title == Loc.Get("title_download_limit_reached")));
        informs.Clear(); handler.ManifestGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var svc = ContentPackService.Current!;
        Assert.Equal(4, PackHandlersOn(svc, tab));
        var inflight = tab.RefreshPacksAsync();
        win.Close(); Dispatcher.UIThread.RunJobs();
        handler.ManifestGate.TrySetResult(); await inflight; Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, PackHandlersOn(svc, tab));
        win.Content = null; var win2 = new Window { Content = tab }; win2.Show(); Dispatcher.UIThread.RunJobs();
        Assert.Equal(4, PackHandlersOn(svc, tab));
        win2.Close(); Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, PackHandlersOn(svc, tab));
        _ = new AssetsTabView { Inform = (t, m) => { informs.Add((t, m)); return Task.CompletedTask; } };
        handler.Mode = 401;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ContentPackService.Current!.InstallPackAsync(new ContentPack { Id = "alpha-pack", Name = "Alpha Pack" }, ct: ct));
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(informs);
    });

    // Counts the tab's handlers on the static service's four strip events (field-like event backing fields).
    private static int PackHandlersOn(ContentPackService svc, AssetsTabView tab) => new[] { "PackDownloadProgress", "PackDownloadCompleted", "AuthenticationRequired", "RateLimitExceeded" }
        .Sum(n => (typeof(ContentPackService).GetField(n, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(svc) as Delegate)?.GetInvocationList().Count(d => d.Target == tab) ?? 0);
    private static async Task WaitAsync(Func<bool> ok) { for (var i = 0; i < 120 && !ok(); i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); } Assert.True(ok()); }
    private static Task RunAsync(Func<Window, AssetsTabView, ContentPackStore, FakePackHandler, Action<string>, Task> body) => CCP.Avalonia.Testing.AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null) global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia().UseHeadless(new global::Avalonia.Headless.AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        LocalizationManager.Instance.SetLanguage("en");
        var root = Directory.CreateTempSubdirectory("ccp-packs-cat-").FullName;
        var assets = Path.Combine(root, "assets"); Directory.CreateDirectory(Path.Combine(assets, "images"));
        var (oldAssets, oldSettings, oldStore, oldSvc, oldUid) = (CorePaths.EffectiveAssetsProvider, CoreSettings.ServiceProvider, ContentPackStore.Current, ContentPackService.Current, CoreAccount.UnifiedUserId);
        var settingsSvc = new SettingsService(); CoreSettings.ServiceProvider = () => settingsSvc; CorePaths.EffectiveAssetsProvider = () => assets;
        var store = new ContentPackStore(() => assets, () => settingsSvc.Current, () => { }, tempDir: () => Path.Combine(assets, ".temp"));
        var handler = new FakePackHandler(); ContentPackStore.Current = store;
        ContentPackService.Current = new ContentPackService(store, new HttpClient(handler), () => "http://127.0.0.1:9", () => settingsSvc.Current, () => { }, patreonToken: () => "pat-tok");
        var tab = new AssetsTabView(); var win = new Window { Width = 1100, Height = 800, Content = tab }; win.Show(); Dispatcher.UIThread.RunJobs();
        void Seed(string id) { var g = Guid.NewGuid().ToString("N"); var dir = Path.Combine(assets, ".packs", g); Directory.CreateDirectory(Path.Combine(dir, "content")); File.WriteAllBytes(Path.Combine(dir, "content", "f.enc"), PackEncryptionService.Encrypt(new byte[] { 1, 2, 3 })); PackEncryptionService.SaveEncryptedManifest(Newtonsoft.Json.JsonConvert.SerializeObject(new InstalledPackManifest { PackId = id, PackGuid = g, PackName = "Alpha Pack", Files = new() { new() { OriginalName = "a.png", ObfuscatedName = "f.enc", FileType = "image", Extension = ".png" } } }), Path.Combine(dir, ContentPackStore.ManifestFileName)); store.Rescan(); }
        try { await body(win, tab, store, handler, Seed); }
        finally { win.Close(); settingsSvc.SealForReset(); (ContentPackStore.Current, ContentPackService.Current, CoreSettings.ServiceProvider, CorePaths.EffectiveAssetsProvider, CoreAccount.UnifiedUserId) = (oldStore, oldSvc, oldSettings, oldAssets, oldUid); try { Directory.Delete(root, true); } catch { } }
    });

    private sealed class FakePackHandler : HttpMessageHandler
    {
        public int Mode { get; set; } = 200;
        public TaskCompletionSource? ManifestGate { get; set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, System.Threading.CancellationToken ct)
        {
            if (req.RequestUri!.AbsolutePath == "/packs/manifest" && ManifestGate != null) await ManifestGate.Task.ConfigureAwait(false);
            return req.RequestUri.AbsolutePath switch
            {
                "/packs/manifest" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"version":"1.0","packs":[{"id":"alpha-pack","name":"Alpha Pack","description":"Desc","imageCount":1,"videoCount":0,"sizeBytes":1200},{"id":"ext-pack","name":"Ext Pack","description":"Ext","isExternal":true,"sizeBytes":2048}]}""", System.Text.Encoding.UTF8, "application/json") },
                "/pack/download-url" when Mode == 401 => new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("{}") },
                "/pack/download-url" when Mode == 429 => new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("""{"message":"Limit hit","resetTime":"2099-01-01T00:00:00Z"}""") },
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        }
    }
    private sealed class HostSink : Serilog.Core.ILogEventSink { public List<string> Hosts { get; } = new(); public void Emit(Serilog.Events.LogEvent e) { if (e.Properties.TryGetValue("Host", out var v) && v is Serilog.Events.ScalarValue { Value: string h }) Hosts.Add(h); } }
}
