using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Newtonsoft.Json;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Headless tests for shell-ui-updates: Assets Refresh consumer/queue rescan and
/// mod/language-aware surface refresh (WPF MainWindow.UiUpdates.cs).</summary>
public sealed class ShellUiUpdatesRefreshTests
{
    private static void SetupApp()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        LocalizationManager.Instance.SetLanguage("en");
    }

    private static void WritePng(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var bmp = new SkiaSharp.SKBitmap(8, 8);
        bmp.Erase(SkiaSharp.SKColors.HotPink);
        using var data = bmp.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
    }

    private static ContentPackStore CreateTestPack(string assetsRoot, AppSettings settings, string packId)
    {
        var dir = Path.Combine(assetsRoot, ".packs", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        Directory.CreateDirectory(Path.Combine(dir, "content"));
        var manifest = new InstalledPackManifest { PackId = packId, PackGuid = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", PackName = "Refresh Pack" };
        var pngBytes = File.ReadAllBytes(Path.Combine(assetsRoot, "images", "a.png"));
        foreach (var (name, type, payload) in new[]
        {
            ("p1.png", ContentPackStore.ImageType, pngBytes),
            ("p2.png", ContentPackStore.ImageType, pngBytes),
            ("pv1.mp4", ContentPackStore.VideoType, new byte[16]),
            ("pv2.mp4", ContentPackStore.VideoType, new byte[16]),
        })
        {
            var obf = name + ".enc";
            manifest.Files.Add(new PackFileEntry
            {
                OriginalName = name, ObfuscatedName = obf, FileType = type, Extension = Path.GetExtension(name)
            });
            File.WriteAllBytes(Path.Combine(dir, "content", obf), PackEncryptionService.Encrypt(payload));
        }
        PackEncryptionService.SaveEncryptedManifest(
            JsonConvert.SerializeObject(manifest),
            Path.Combine(dir, ContentPackStore.ManifestFileName));
        return new ContentPackStore(() => assetsRoot, () => settings, () => { });
    }

    [Fact]
    public Task AssetsRefreshResetsVideoAndFlashQueuesAndUpdatesTree() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        SetupApp();
        var root = Directory.CreateTempSubdirectory("ccp-assets-refresh-").FullName;
        var oldAssets = CorePaths.EffectiveAssetsProvider;
        var oldSettings = CoreSettings.ServiceProvider;
        var oldStore = ContentPackStore.Current;
        var oldVideoScheduler = MandatoryVideoOverlay.Instance.Scheduler;
        var oldBubbleScheduler = BubbleCountHost.Instance.Scheduler;
        var service = new SettingsService();
        try
        {
            CorePaths.EffectiveAssetsProvider = () => root;
            CoreSettings.ServiceProvider = () => service;
            var s = service.Current;
            s.DisabledAssetPaths.Clear();
            s.DisabledAssetFolders.Clear();
            s.MediaSource = "local";

            WritePng(Path.Combine(root, "images", "a.png"));
            WritePng(Path.Combine(root, "images", "b.png"));
            Directory.CreateDirectory(Path.Combine(root, "videos"));
            var oldVid1 = Path.Combine(root, "videos", "old1.mp4");
            var oldVid2 = Path.Combine(root, "videos", "old2.mp4");
            File.WriteAllBytes(oldVid1, new byte[16]);
            File.WriteAllBytes(oldVid2, new byte[16]);

            var store = CreateTestPack(root, s, "refresh-pack");
            ContentPackStore.Current = store;

            var videoPool = new PackMediaPool(ContentPackStore.VideoType, new Random(1), () => store);
            var bubblePool = new PackMediaPool(ContentPackStore.VideoType, new Random(1), () => store);
            var videoScheduler = new MandatoryVideoScheduler(MandatoryVideoOverlay.Instance, library: MandatoryVideoScheduler.LocalLibrary) { PackVideos = null };
            var bubbleScheduler = new BubbleCountScheduler(BubbleCountHost.Instance, library: BubbleCountScheduler.LocalLibrary) { PackVideos = null };
            MandatoryVideoOverlay.Instance.Scheduler = videoScheduler;
            BubbleCountHost.Instance.Scheduler = bubbleScheduler;

            // Prime both local video queues so one old clip remains buffered inside each scheduler.
            var firstVideo = videoScheduler.PickNext();
            var firstBubble = bubbleScheduler.PickNext();
            Assert.NotNull(firstVideo);
            Assert.NotNull(firstBubble);

            // Attach pack pools and decrypt one pack clip in each + one pack image in Flash.
            videoScheduler.PackVideos = videoPool;
            bubbleScheduler.PackVideos = bubblePool;
            var videoPackTemp = videoPool.TryDraw(localCount: 0, remaining: true);
            var bubblePackTemp = bubblePool.TryDraw(localCount: 0, remaining: true);
            var flashPackTemp = FlashOverlay.PackImages.TryDraw(localCount: 0);
            Assert.NotNull(videoPackTemp);
            Assert.NotNull(bubblePackTemp);
            Assert.NotNull(flashPackTemp);
            Assert.Equal(1, videoPool.TempCount);
            Assert.Equal(1, bubblePool.TempCount);
            Assert.True(FlashOverlay.PackImages.TempCount >= 1);

            // Prime Flash's local shuffle bag mid-cycle so Remaining > 0.
            lock (FlashOverlay.DiskBag) FlashOverlay.DiskBag.Reset();
            var initialImages = new[] { Path.Combine(root, "images", "a.png"), Path.Combine(root, "images", "b.png") };
            var shownImage = FlashOverlay.NextPath(initialImages);
            Assert.NotNull(shownImage);
            Assert.Equal(1, FlashOverlay.DiskBag.Remaining);

            var tab = new AssetsTabView();
            (string Title, string Message)? informed = null;
            tab.Inform = (title, message, _) => { informed = (title, message); return Task.CompletedTask; };
            tab.OnTabShown();
            await tab.AssetScan;

            // Mutate disk: remove both old videos, add one new video and one new image.
            File.Delete(oldVid1);
            File.Delete(oldVid2);
            var freshVid = Path.Combine(root, "videos", "fresh.mp4");
            File.WriteAllBytes(freshVid, new byte[16]);
            WritePng(Path.Combine(root, "images", "c.png"));

            // Click Assets Refresh through the real button seam.
            tab.BtnRefreshAssets.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await tab.AssetScan;
            Dispatcher.UIThread.RunJobs();
            await Task.Yield();

            // 1. Confirmation dialog & updated asset tree counts (3 local + 2 pack images; 1 local + 2 pack videos).
            Assert.NotNull(informed);
            Assert.Equal(Loc.Get("title_success"), informed!.Value.Title);
            Assert.Equal(Loc.Get("msg_assets_refreshed"), informed.Value.Message);
            Assert.Equal(Loc.GetF("label_0_images_1_videos_active", 5, 3), tab.TxtAssetCounts.Text);

            // 2. Local video queues were dropped (no stale deleted old1/old2 returned; fresh.mp4 picked).
            videoScheduler.PackVideos = null;
            bubbleScheduler.PackVideos = null;
            Assert.Equal(freshVid, videoScheduler.PickNext());
            Assert.Equal(freshVid, bubbleScheduler.PickNext());

            // 3. WPF RefreshVideosPath parity: VideoService keeps active decrypts; BubbleCount & Flash sweep temps.
            Assert.Equal(1, videoPool.TempCount);
            Assert.True(File.Exists(videoPackTemp));
            Assert.Equal(0, bubblePool.TempCount);
            Assert.False(File.Exists(bubblePackTemp));
            Assert.Equal(0, FlashOverlay.PackImages.TempCount);
            Assert.False(File.Exists(flashPackTemp));

            // 4. Flash keeps its shuffle cycle (WPF never resets DiskBag; ShuffleBag #627): the new
            //    c.png is dealt before the image already shown this cycle repeats.
            var refreshedImages = new[] { initialImages[0], initialImages[1], Path.Combine(root, "images", "c.png") };
            var nextTwo = new[] { FlashOverlay.NextPath(refreshedImages), FlashOverlay.NextPath(refreshedImages) };
            Assert.Contains(refreshedImages[2], nextTwo);
            Assert.DoesNotContain(shownImage, nextTwo);
        }
        finally
        {
            lock (FlashOverlay.DiskBag) FlashOverlay.DiskBag.Reset();
            FlashOverlay.PackImages.ResetShuffle();
            FlashOverlay.PackImages.CleanupTemps();
            MandatoryVideoOverlay.Instance.Scheduler = oldVideoScheduler;
            BubbleCountHost.Instance.Scheduler = oldBubbleScheduler;
            ContentPackStore.Current = oldStore;
            service.SealForReset();
            CorePaths.EffectiveAssetsProvider = oldAssets;
            CoreSettings.ServiceProvider = oldSettings;
            try { Directory.Delete(root, true); } catch { }
        }
    });

    [Fact]
    public void StudioRackRepaintsOnLanguageChangeAndAfterPaletteOnModChange() => AvaloniaTestDispatcher.Run(() =>
    {
        SetupApp();
        var oldSettings = CoreSettings.ServiceProvider;
        var oldLang = LocalizationManager.Instance.CurrentLanguage;
        var oldModAware = CoreMods.MakeModAwareProvider;
        // Top-level only: PinkBrush normally lives in a merged dictionary, so a missing top-level key is removed again.
        var resources = Application.Current!.Resources;
        var oldPink = resources.ContainsKey("PinkBrush") ? resources["PinkBrush"] : null;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        CoreMods.MakeModAwareProvider = text => text;
        service.Current.FlashEnabled = true;

        var rack = new StudioTabView();
        var host = new Window { Content = rack };
        EventHandler<ModPackage>? latePalette = null;
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();

            var flashRow = rack.FindControl<StackPanel>("RackList")!
                .Children.OfType<RadioButton>()
                .Single(r => string.Equals(r.Tag as string, "flash", StringComparison.Ordinal));
            var captions = ((Grid)flashRow.Content!).Children
                .SelectMany(c => global::Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(c))
                .OfType<TextBlock>()
                .Where(t => t.Text == "Flash Images")
                .ToList();
            var dots = ((Grid)flashRow.Content!).Children
                .SelectMany(c => global::Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(c))
                .OfType<global::Avalonia.Controls.Shapes.Ellipse>()
                .ToList();
            Assert.Equal(2, captions.Count);
            Assert.NotEmpty(dots);

            // 1. Language change repaints rack row captions and dot tooltip (WPF MainWindow.UiUpdates.cs:292-294).
            LocalizationManager.Instance.SetLanguage("de");
            Dispatcher.UIThread.RunJobs();
            Assert.All(captions, c => Assert.Equal("Flash-Bilder", c.Text));
            Assert.Equal("Gerade an", ToolTip.GetTip(flashRow));

            // 2. ModChanged repaints lit dots at Background priority AFTER a Normal-priority palette rewrite
            //    registered after StudioTabView attached (WPF ccp-bugs#1100, MainWindow.UiUpdates.cs:286-294).
            var newAccent = global::Avalonia.Media.Color.Parse("#22CC88");
            latePalette = (_, _) => Dispatcher.UIThread.Post(
                () => Application.Current!.Resources["PinkBrush"] = new global::Avalonia.Media.SolidColorBrush(newAccent),
                DispatcherPriority.Normal);
            CoreMods.ModChanged += latePalette;
            CoreMods.RaiseModChanged(null, new ModPackage(new ModManifest(), null, true));
            Dispatcher.UIThread.RunJobs();
            Assert.All(dots, d => Assert.Equal(newAccent,
                Assert.IsAssignableFrom<global::Avalonia.Media.ISolidColorBrush>(d.Fill).Color));

            // 3. Closing/detaching unsubscribes both LanguageChanged and ModChanged.
            CoreMods.ModChanged -= latePalette;
            latePalette = null;
            host.Close();
            Dispatcher.UIThread.RunJobs();
            LocalizationManager.Instance.SetLanguage("en");
            CoreMods.RaiseModChanged(null, new ModPackage(new ModManifest(), null, true));
            Dispatcher.UIThread.RunJobs();
            Assert.All(captions, c => Assert.Equal("Flash-Bilder", c.Text));
        }
        finally
        {
            if (latePalette != null) CoreMods.ModChanged -= latePalette;
            if (host.IsVisible) host.Close();
            if (oldPink != null) resources["PinkBrush"] = oldPink;
            else resources.Remove("PinkBrush");
            LocalizationManager.Instance.SetLanguage(oldLang);
            CoreMods.MakeModAwareProvider = oldModAware;
            service.SealForReset();
            CoreSettings.ServiceProvider = oldSettings;
            Dispatcher.UIThread.RunJobs();
        }
    });
}
