using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Packs;
using Newtonsoft.Json;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

// WPF MainWindow.Assets.cs:82-89, 105-294, 314-328: pack preview loading, URL disk cache and 1 s rotation timer.
public sealed class AssetsTabPacksCatalogTests
{
    [Fact]
    public Task StaticFallbackPreviewsPopulateBuiltInCardsAndHideNoPreview() => RunAsync(async (tab, _, _, _) =>
    {
        var cards = new[] { new PackCardViewModel { Id = "basic-bimbo-starter", Name = "Starter" }, new PackCardViewModel { Id = "enhanced-bimbodoll-video", Name = "Video" }, new PackCardViewModel { Id = "custom-empty", Name = "Empty" } };
        tab.PacksSection.IsVisible = true; tab.PackCardsItemsControl.ItemsSource = cards;
        var win = Host(tab);
        try
        {
            await tab.LoadPackPreviewsAsync(cards); Pump(win);
            Assert.NotNull(cards[0].PreviewImage); Assert.False(cards[0].HasPreviewImages); Assert.True(cards[0].HasAnyPreview);
            Assert.NotNull(cards[1].PreviewImage); Assert.Null(cards[2].PreviewImage); Assert.False(cards[2].HasAnyPreview);
            var imgs = tab.PackCardsItemsControl.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("packCard")).GetVisualDescendants().OfType<Image>().ToArray();
            Assert.False(imgs[0].IsVisible); Assert.True(imgs[1].IsVisible); Assert.Same(cards[0].PreviewImage, imgs[1].Source);
        }
        finally { win.Close(); }
    });

    [Fact]
    public Task InstalledPackPreviewsDecodeRotateEverySecondAndStopWhenHidden() => RunAsync(async (tab, root, store, svc) =>
    {
        WritePack(root, "pack-local", ("a.png", Png(SKColors.HotPink)), ("b.png", Png(SKColors.DeepSkyBlue)));
        store.Rescan();
        var card = new PackCardViewModel { Id = "pack-local", Name = "Local", IsDownloaded = true };
        tab.PacksSection.IsVisible = true; tab.PackCardsItemsControl.ItemsSource = new[] { card };
        var win = Host(tab);
        try
        {
            await tab.LoadPackPreviewsAsync(new[] { card }, svc); Pump(win);
            Assert.Equal(2, card.PreviewImages.Count);
            var first = card.CurrentPreviewImage; Assert.NotNull(first);
            var rotating = tab.PackCardsItemsControl.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("packCard")).GetVisualDescendants().OfType<Image>().First();
            Assert.True(rotating.IsVisible); Assert.Same(first, rotating.Source);
            Assert.Equal(TimeSpan.FromSeconds(1), tab.PackPreviewTimer!.Interval); Assert.True(tab.PackPreviewTimer.IsEnabled);
            tab.TickPackPreviewRotation(); Pump(win);
            Assert.NotSame(first, card.CurrentPreviewImage); Assert.Same(card.CurrentPreviewImage, rotating.Source);
            tab.TickPackPreviewRotation(); Assert.Same(first, card.CurrentPreviewImage);
            tab.IsVisible = false; Assert.False(tab.PackPreviewTimer?.IsEnabled ?? false);
            tab.IsVisible = true; Assert.True(tab.PackPreviewTimer?.IsEnabled ?? false);
        }
        finally { win.Close(); }
        Assert.False(tab.PackPreviewTimer?.IsEnabled ?? false);
    });

    [Fact]
    public Task UrlPreviewsCacheOnDiskWithSniffedExtensionSkipFailuresAndReuseCache() => RunAsync(async (tab, root, store, _) =>
    {
        var calls = 0;
        using var http = new HttpClient(new StubHandler(r => { Interlocked.Increment(ref calls); return r.RequestUri!.AbsoluteUri switch { "https://cdn.test/p/a1b2c3" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Png(SKColors.Magenta)) }, "https://cdn.test/p/d4e5f6" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Png(SKColors.LimeGreen)) }, _ => new HttpResponseMessage(HttpStatusCode.NotFound) }; }));
        var cacheDir = Path.Combine(root, "pack-previews");
        var svc = new ContentPackService(store, http: http, baseUrl: () => "https://proxy.test", previewCacheRoot: () => cacheDir);
        var urls = new List<string> { "https://cdn.test/p/a1b2c3", "https://cdn.test/p/missing", "https://cdn.test/p/d4e5f6" };
        var c1 = new PackCardViewModel { Id = "remote-pack", PreviewUrls = urls };
        await tab.LoadPackPreviewsAsync(new[] { c1 }, svc);
        Assert.Equal(2, c1.PreviewImages.Count); Assert.Equal(3, calls);
        Assert.True(File.Exists(Path.Combine(cacheDir, "remote-pack", "a1b2c3.png")));
        Assert.True(File.Exists(Path.Combine(cacheDir, "remote-pack", "d4e5f6.png")));
        var c2 = new PackCardViewModel { Id = "remote-pack", PreviewUrls = urls };
        await tab.LoadPackPreviewsAsync(new[] { c2 }, svc);
        Assert.Equal(2, c2.PreviewImages.Count); Assert.Equal(4, calls);
    });

    [Fact]
    public Task PackDownloadCompletedLoadsDecryptedPreviewsForNewlyInstalledPack() => RunAsync(async (tab, root, _, svc) =>
    {
        var card = new PackCardViewModel { Id = "fresh-zip", Name = "Fresh", IsDownloading = true };
        await tab.LoadPackPreviewsAsync(new[] { card }, svc);
        Assert.False(card.HasPreviewImages);
        var zip = Path.Combine(root, "fresh.zip");
        using (var ms = new MemoryStream()) { using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true)) { using (var s = z.CreateEntry("images/1.png").Open()) s.Write(Png(SKColors.Coral)); using (var s = z.CreateEntry("images/2.png").Open()) s.Write(Png(SKColors.Cyan)); } File.WriteAllBytes(zip, ms.ToArray()); }
        await svc.InstallPackFromLocalZipAsync(new ContentPack { Id = "fresh-zip", Name = "Fresh" }, zip);
        Dispatcher.UIThread.RunJobs(); await tab.PostInstallPreviewLoads; Dispatcher.UIThread.RunJobs();
        Assert.True(card.IsDownloaded); Assert.False(card.IsDownloading); Assert.Equal(2, card.PreviewImages.Count); Assert.NotNull(card.CurrentPreviewImage);
    });

    [Fact]
    public Task StaleLoadDiscardsItsPreviewsWhenANewerLoadStarts() => RunAsync(async (tab, root, store, svc) =>
    {
        WritePack(root, "pack-stale", ("a.png", Png(SKColors.Gold)));
        store.Rescan();
        var stale = new PackCardViewModel { Id = "pack-stale", IsDownloaded = true };
        var staleLoad = tab.LoadPackPreviewsAsync(new[] { stale }, svc);
        // The decode finishes off the UI thread and queues its apply; holding the UI thread lets the newer load bump the generation first.
        Thread.Sleep(500);
        await tab.LoadPackPreviewsAsync(Array.Empty<PackCardViewModel>(), svc);
        await staleLoad; Dispatcher.UIThread.RunJobs();
        Assert.False(stale.HasPreviewImages);
    });

    private static Task RunAsync(Func<AssetsTabView, string, ContentPackStore, ContentPackService, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        LocalizationManager.Instance.SetLanguage("en");
        var root = Directory.CreateTempSubdirectory("ccp-pack-prev-").FullName;
        var (oldAssets, oldSettings, oldStore, oldSvc, settings) = (CorePaths.EffectiveAssetsProvider, CoreSettings.ServiceProvider, ContentPackStore.Current, ContentPackService.Current, new SettingsService(Path.Combine(root, "settings.json")));
        try
        {
            CorePaths.EffectiveAssetsProvider = () => root; CoreSettings.ServiceProvider = () => settings;
            var store = new ContentPackStore(() => root, () => settings.Current, () => { });
            var svc = new ContentPackService(store, baseUrl: () => null, settings: () => settings.Current, save: () => { }, previewCacheRoot: () => Path.Combine(root, "pack-previews"));
            ContentPackStore.Current = store; ContentPackService.Current = svc;
            var tab = new AssetsTabView();
            await body(tab, root, store, svc);
            tab.StopPackPreviewRotation();
        }
        finally { settings.SealForReset(); ContentPackStore.Current = oldStore; ContentPackService.Current = oldSvc; CorePaths.EffectiveAssetsProvider = oldAssets; CoreSettings.ServiceProvider = oldSettings; try { Directory.Delete(root, true); } catch { } }
    });

    private static Window Host(Control content) { var w = new Window { Width = 800, Height = 600, Content = content }; w.Show(); Pump(w); return w; }
    private static void Pump(Window w) { Dispatcher.UIThread.RunJobs(); w.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    private static byte[] Png(SKColor c) { using var b = new SKBitmap(8, 8); b.Erase(c); using var d = b.Encode(SKEncodedImageFormat.Png, 100); return d.ToArray(); }
    private static void WritePack(string assets, string id, params (string Name, byte[] Bytes)[] files)
    {
        var guid = Guid.NewGuid().ToString("N"); var dir = Path.Combine(assets, ".packs", guid); Directory.CreateDirectory(Path.Combine(dir, "content"));
        var entries = files.Select(f => { var obf = Guid.NewGuid().ToString("N") + ".enc"; File.WriteAllBytes(Path.Combine(dir, "content", obf), PackEncryptionService.Encrypt(f.Bytes)); return new PackFileEntry { OriginalName = f.Name, ObfuscatedName = obf, FileType = "image", Extension = ".png" }; }).ToList();
        PackEncryptionService.SaveEncryptedManifest(JsonConvert.SerializeObject(new InstalledPackManifest { PackId = id, PackGuid = guid, PackName = id, Files = entries }), Path.Combine(dir, ContentPackStore.ManifestFileName));
    }
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> fn) : HttpMessageHandler { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => Task.FromResult(fn(r)); }
}
