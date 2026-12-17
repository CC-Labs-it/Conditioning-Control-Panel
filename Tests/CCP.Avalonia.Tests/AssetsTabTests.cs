using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using IconKind = FluentIcons.Common.Symbol;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls;
using ScrolllerCreditLine = ConditioningControlPanel.Avalonia.Controls.ScrolllerCreditLine;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Newtonsoft.Json;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF MainWindow.Assets.cs (asset browser + presets) and MainWindow.AssetsFx.cs on the
/// Avalonia Assets tab, entered through the shell's Library door like a user.</summary>
public sealed class AssetsTabTests
{
    // WPF MainWindow.Assets.cs:910-948: videos load too; failures leave a usable placeholder.
    [Fact]
    public Task VideoThumbnailsLoadAndAStaleFolderCannotReceiveTheirResult() => RunThumbnails(async (tab, s) =>
    {
        var pending = new TaskCompletionSource<global::Avalonia.Media.Imaging.Bitmap?>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        tab.LoadVideoThumbnail = path =>
        {
            if (System.Threading.Interlocked.Increment(ref calls) == 2) started.TrySetResult();
            return pending.Task;
        };
        tab.AssetTreeView.SelectedItem = tab.AssetTree.Single(n => n.Name == "videos");
        var loads = tab.ThumbnailLoads;
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var videos = tab.CurrentFolderFiles.ToArray();
        Assert.All(videos, v => Assert.True(v.IsLoadingThumbnail));
        tab.AssetTreeView.SelectedItem = tab.AssetTree.Single(n => n.Name == "images");
        var bmp = new global::Avalonia.Media.Imaging.Bitmap(Path.Combine(ConditioningControlPanel.CorePaths.EffectiveAssets, "images", "a.png"));
        pending.SetResult(bmp);
        await loads;
        Assert.All(videos, v => { Assert.Null(v.Thumbnail); Assert.False(v.IsLoadingThumbnail); });
        await tab.ThumbnailLoads;
        tab.LoadVideoThumbnail = path => Task.FromResult<global::Avalonia.Media.Imaging.Bitmap?>(
            new global::Avalonia.Media.Imaging.Bitmap(Path.Combine(ConditioningControlPanel.CorePaths.EffectiveAssets, "images", "a.png")));
        tab.AssetTreeView.SelectedItem = tab.AssetTree.Single(n => n.Name == "videos");
        await tab.ThumbnailLoads;
        Assert.All(tab.CurrentFolderFiles, v => { Assert.NotNull(v.Thumbnail); Assert.False(v.IsLoadingThumbnail); });
        tab.AssetTreeView.SelectedItem = tab.AssetTree.Single(n => n.Name == "images");
        await tab.ThumbnailLoads;
        tab.LoadVideoThumbnail = _ => throw new InvalidDataException();
        tab.AssetTreeView.SelectedItem = tab.AssetTree.Single(n => n.Name == "videos");
        await tab.ThumbnailLoads;
        Assert.All(tab.CurrentFolderFiles, v => { Assert.Null(v.Thumbnail); Assert.False(v.IsLoadingThumbnail); });
    });

    // WPF MainWindow.Assets.cs:799-807: decrypt for the thumbnail, then remove the temporary video.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task PackVideoThumbnailAlwaysDeletesItsDecryptedTemporaryFile(bool fail) => RunThumbnails(async (tab, s) =>
    {
        var oldStore = ContentPackStore.Current;
        var assets = ConditioningControlPanel.CorePaths.EffectiveAssets;
        var guid = Guid.NewGuid().ToString("N");
        var dir = Path.Combine(assets, ".packs", guid);
        Directory.CreateDirectory(Path.Combine(dir, "content"));
        var bytes = new byte[] { 1, 2, 3, 4 };
        File.WriteAllBytes(Path.Combine(dir, "content", "video.enc"), PackEncryptionService.Encrypt(bytes));
        var manifest = new InstalledPackManifest
        {
            PackId = guid, PackGuid = guid, PackName = "Thumbnail pack",
            Files = new List<PackFileEntry> { new() { OriginalName = "v.mp4", ObfuscatedName = "video.enc", FileType = "video", Extension = ".mp4" } }
        };
        PackEncryptionService.SaveEncryptedManifest(JsonConvert.SerializeObject(manifest), Path.Combine(dir, ContentPackStore.ManifestFileName));
        ContentPackStore.Current = new ContentPackStore(() => assets, () => s, () => { });
        string? extracted = null;
        var decrypted = false;
        tab.LoadVideoThumbnail = path =>
        {
            extracted = path;
            decrypted = File.ReadAllBytes(path).SequenceEqual(bytes);
            if (fail) throw new InvalidDataException();
            return Task.FromResult<global::Avalonia.Media.Imaging.Bitmap?>(new global::Avalonia.Media.Imaging.Bitmap(Path.Combine(assets, "images", "a.png")));
        };
        try
        {
            tab.RefreshAssetTree();
            tab.AssetTreeView.SelectedItem = tab.AssetTree.Single(n => n.IsPackFolder).Children.Single().Children.Single();
            await tab.ThumbnailLoads;
            Assert.NotNull(extracted);
            Assert.True(decrypted);
            Assert.False(File.Exists(extracted));
            var video = Assert.Single(tab.CurrentFolderFiles);
            Assert.Equal(!fail, video.Thumbnail != null);
            Assert.False(video.IsLoadingThumbnail);
        }
        finally { ContentPackStore.Current = oldStore; }
    });

    // No shell or layout is needed to exercise a real TreeView selection. This also keeps
    // thumbnail fail-proofs usable on Linux images without the shell's Segoe UI Black face.
    private static Task RunThumbnails(Func<AssetsTabView, AppSettings, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        LocalizationManager.Instance.SetLanguage("en");
        var root = Directory.CreateTempSubdirectory("ccp-video-thumbs-").FullName;
        var provider = ConditioningControlPanel.CorePaths.EffectiveAssetsProvider;
        var settings = ConditioningControlPanel.CoreSettings.ServiceProvider;
        var service = new SettingsService();
        try
        {
            ConditioningControlPanel.CorePaths.EffectiveAssetsProvider = () => root;
            ConditioningControlPanel.CoreSettings.ServiceProvider = () => service;
            service.Current.DisabledAssetPaths.Clear();
            service.Current.DisabledAssetFolders.Clear();
            Png(Path.Combine(root, "images", "a.png"));
            Directory.CreateDirectory(Path.Combine(root, "videos"));
            File.WriteAllBytes(Path.Combine(root, "videos", "v.mp4"), new byte[16]);
            File.WriteAllBytes(Path.Combine(root, "videos", "w.mp4"), new byte[16]);
            var tab = new AssetsTabView();
            tab.OnTabShown();
            await body(tab, service.Current);
            await tab.ThumbnailLoads;
        }
        finally
        {
            service.SealForReset();
            ConditioningControlPanel.CorePaths.EffectiveAssetsProvider = provider;
            ConditioningControlPanel.CoreSettings.ServiceProvider = settings;
            try { Directory.Delete(root, true); } catch { }
        }
    });

    // WPF Resources/Theme/MainWindow.xaml:502-522 and Views/Tabs/AssetsTabView.xaml:793.
    [Fact]
    public Task FolderTreeUsesPixelScrollChromeAndStillSelectsFolders() => Run(async (shell, tab, s) =>
    {
        var tree = tab.AssetTreeView;
        tree.Height = 140;
        tree.Padding = new Thickness(7);
        tree.ItemsSource = Enumerable.Range(0, 40).Select(i => new AssetTreeItem
        {
            Name = new string('x', 100) + i,
            FullPath = Path.Combine(ConditioningControlPanel.CorePaths.EffectiveAssets, "images")
        }).ToArray();
        shell.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        var scroll = tree.GetVisualDescendants().OfType<ScrollViewer>()
            .Single(v => v.Name == "PART_ScrollViewer");
        Assert.False(scroll.Focusable);
        Assert.Equal(tree.Padding, scroll.Padding);
        Assert.Equal(ScrollBarVisibility.Auto, scroll.HorizontalScrollBarVisibility);
        Assert.Equal(ScrollBarVisibility.Auto, scroll.VerticalScrollBarVisibility);
        Assert.True(scroll.Extent.Width > scroll.Viewport.Width);
        Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
        // Fractional offsets prove pixel scrolling, rather than item-at-a-time scrolling.
        scroll.Offset = new Vector(10.5, 12.5);
        shell.UpdateLayout();
        Assert.Equal(new Vector(10.5, 12.5), scroll.Offset);
        var bar = scroll.GetVisualDescendants().OfType<ScrollBar>()
            .Single(b => b.Orientation == global::Avalonia.Layout.Orientation.Vertical);
        Assert.True(bar.IsVisible);
        AssertWpfTreeScrollBar(bar);
        scroll.Offset = default;
        shell.UpdateLayout();
        var row = tree.GetVisualDescendants().OfType<TreeViewItem>().First();
        var label = row.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text!.StartsWith("xxx"));
        var point = label.TranslatePoint(new Point(5, 5), shell)!.Value;
        shell.MouseDown(point, MouseButton.Left);
        shell.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(row.DataContext, tree.SelectedItem);
        await Task.CompletedTask;
    });

    [Fact]
    public Task ActivePackFoldersExposeEncryptedImagesAndPersistSelection() => Run(async (shell, tab, s) =>
    {
        var oldStore = ContentPackStore.Current;
        var assets = ConditioningControlPanel.CorePaths.EffectiveAssets;
        var dir = Path.Combine(assets, ".packs", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        Directory.CreateDirectory(Path.Combine(dir, "content"));
        var manifest = new InstalledPackManifest { PackId = "test-pack", PackGuid = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", PackName = "Test Pack" };
        foreach (var (name, type) in new[] { ("a.png", "image"), ("b.png", "image"), ("clip.mp4", "video") })
        {
            var obfuscated = name + ".enc";
            manifest.Files.Add(new PackFileEntry { OriginalName = name, ObfuscatedName = obfuscated, FileType = type, Extension = Path.GetExtension(name) });
            var bytes = type == "image" ? File.ReadAllBytes(Path.Combine(assets, "images", "a.png")) : new byte[16];
            File.WriteAllBytes(Path.Combine(dir, "content", obfuscated), PackEncryptionService.Encrypt(bytes));
        }
        PackEncryptionService.SaveEncryptedManifest(JsonConvert.SerializeObject(manifest), Path.Combine(dir, ContentPackStore.ManifestFileName));
        ContentPackStore.Current = new ContentPackStore(() => assets, () => s, () => { });
        try
        {
            shell.ShowTab("settings");
            shell.ShowTab("assets");
            var packs = tab.AssetTree.Single(n => n.IsPackFolder);
            var pack = Assert.Single(packs.Children);
            Assert.Equal("test-pack", pack.Name); // WPF BuildPackTree: not built in -> raw pack id, not the manifest name
            Assert.Equal(new[] { "images", "videos" }, pack.Children.Select(n => n.Name));
            Assert.Equal(Loc.GetF("label_0_images_1_videos_active", 5, 3), tab.TxtAssetCounts.Text);
            var images = pack.Children.Single(n => n.PackFileType == "image");
            tab.AssetTreeView.SelectedItem = images;
            await tab.ThumbnailLoads;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { "a.png", "b.png" }, tab.CurrentFolderFiles.Select(f => f.Name));
            Assert.All(tab.CurrentFolderFiles, f => Assert.NotNull(f.Thumbnail));
            Assert.False(Directory.Exists(Path.Combine(assets, ".temp"))); // thumbnail decrypts stay in memory
            var firstThumbs = tab.CurrentFolderFiles.Select(f => f.Thumbnail).ToList();
            var packGlyphs = await Realized(shell, () => tab.AssetTreeView.GetVisualDescendants().OfType<IconGlyph>()
                .Where(g => g.DataContext == packs && g.IsVisible).ToList() is { Count: > 0 } l ? l : null);
            Assert.Equal(IconKind.Box, Assert.Single(packGlyphs).Kind); // WPF names the root with a package emoji
            // Preview bug 24: WPF draws a solid 14 px folder emoji beside 12 px names; the thin 14 px outline read as out of
            // step with the text, so the tree's folder and pack glyphs are the filled art at 16 (about 14 px of drawing).
            var treeGlyphs = tab.AssetTreeView.GetVisualDescendants().OfType<IconGlyph>().Where(g => g.IsVisible).ToList();
            Assert.NotEmpty(treeGlyphs);
            Assert.All(treeGlyphs, g => { Assert.Equal(FluentIcons.Common.IconVariant.Filled, g.Variant); Assert.Equal(16, g.Size); });
            tab.OpenAssetPreview(tab.CurrentFolderFiles[0]);
            var preview = Assert.Single(shell.OwnedWindows.OfType<MiniPlayerWindow>());
            var extracted = Assert.Single(Directory.GetFiles(Path.Combine(assets, ".temp")));
            Assert.EndsWith(".png", extracted);
            preview.Close();
            Assert.False(File.Exists(extracted));
            var create = tab.CreateAssetPreview;
            tab.CreateAssetPreview = () => throw new InvalidOperationException("preview constructor failed");
            try
            {
                tab.OpenAssetPreview(tab.CurrentFolderFiles[0]);
                Assert.Empty(Directory.GetFiles(Path.Combine(assets, ".temp")));
            }
            finally { tab.CreateAssetPreview = create; }
            var cb = await Realized(shell, () => tab.ThumbnailsItemsControl.GetVisualDescendants().OfType<CheckBox>().FirstOrDefault());
            PressSpace(shell, cb);
            Assert.Contains("pack:test-pack/a.png", s.DisabledAssetPaths);
            Assert.Single(ContentPackStore.Current.GetAllActivePackImages());
            tab.BtnDeselectAllAssets.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Empty(ContentPackStore.Current.GetAllActivePackImages());
            Assert.DoesNotContain("", s.DisabledAssetFolders);
            Assert.Equal(Loc.GetF("label_0_images_1_videos_active", 3, 3), tab.TxtAssetCounts.Text);
            tab.AskText = (_, _, _) => Task.FromResult<string?>("Pack selection");
            tab.Inform = (_, _, _) => Task.CompletedTask;
            tab.BtnSaveAssetPreset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Pump(() => s.AssetPresets.Any(p => p.Name == "Pack selection"));
            tab.InitializeAssetPresets();
            var preset = s.AssetPresets.Single(p => p.Name == "Pack selection");
            Assert.Equal(3, preset.EnabledImageCount);
            Assert.Equal(3, preset.EnabledVideoCount);
            tab.RefreshAssetTree();
            Assert.Equal("image", ((AssetTreeItem)tab.AssetTreeView.SelectedItem!).PackFileType);
            await tab.ThumbnailLoads;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(firstThumbs, tab.CurrentFolderFiles.Select(f => f.Thumbnail)); // WPF LRU cache: no second decrypt
            Assert.All(tab.CurrentFolderFiles, f => Assert.False(f.IsChecked));
            tab.BtnSelectAllAssets.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(2, ContentPackStore.Current.GetAllActivePackImages().Count);

            // Panic closes an open pack preview and its decrypted temp goes with it (P06; WPF left it open).
            tab.OpenAssetPreview(tab.CurrentFolderFiles[0]);
            var panicked = shell.OwnedWindows.OfType<MiniPlayerWindow>().Single(w => w.IsVisible);
            Assert.Single(Directory.GetFiles(Path.Combine(assets, ".temp")));
            PanicSurfaces.StopAll("asset-preview-test", shell);
            Assert.False(panicked.IsVisible);
            Assert.Empty(Directory.GetFiles(Path.Combine(assets, ".temp")));
        }
        finally { ContentPackStore.Current = oldStore; }
    });

    [Fact]
    public Task PackFilesSortByNameVideoFolderCheckFeedsThePoolAndDeactivateHidesThePack() => Run(async (shell, tab, s) =>
    {
        var oldStore = ContentPackStore.Current;
        var assets = ConditioningControlPanel.CorePaths.EffectiveAssets;
        var guid = Guid.NewGuid().ToString("N");
        var dir = Path.Combine(assets, ".packs", guid);
        Directory.CreateDirectory(Path.Combine(dir, "content"));
        File.WriteAllBytes(Path.Combine(dir, "content", "video.enc"), PackEncryptionService.Encrypt(new byte[16]));
        var manifest = new InstalledPackManifest
        {
            PackId = "library-pack", PackGuid = guid, PackName = "Library pack",
            Files = new List<PackFileEntry>   // manifest order is NOT name order
            {
                new() { OriginalName = "v.mp4", ObfuscatedName = "video.enc", FileType = "video", Extension = ".mp4" },
                new() { OriginalName = "u.mp4", ObfuscatedName = "video.enc", FileType = "video", Extension = ".mp4" }
            }
        };
        PackEncryptionService.SaveEncryptedManifest(JsonConvert.SerializeObject(manifest), Path.Combine(dir, ContentPackStore.ManifestFileName));
        var store = new ContentPackStore(() => assets, () => s, () => { });
        ContentPackStore.Current = store;
        try
        {
            tab.OnTabShown();
            var pack = Assert.Single(tab.AssetTree.Single(n => n.IsPackFolder).Children);
            pack.IsExpanded = true;
            var videos = Assert.Single(pack.Children);
            Assert.Equal(ContentPackStore.VideoType, videos.PackFileType);
            tab.AssetTreeView.SelectedItem = videos;
            await tab.ThumbnailLoads;
            // WPF MainWindow.Assets.cs:724 sorts pack files by OriginalName, not manifest order.
            Assert.Equal(new[] { "u.mp4", "v.mp4" }, tab.CurrentFolderFiles.Select(f => f.Name));
            Assert.Equal(2, store.GetAllActivePackVideos().Count);
            // A real Space on the videos folder's checkbox empties the encrypted video pool.
            var cb = await Realized(shell, () => tab.AssetTreeView.GetVisualDescendants().OfType<CheckBox>()
                .FirstOrDefault(c => c.DataContext == videos));
            PressSpace(shell, cb);
            Assert.Empty(store.GetAllActivePackVideos());
            Assert.Contains("pack:library-pack/v.mp4", s.DisabledAssetPaths);
            // Deactivating hides the pack from the Library but keeps it installed (WPF BuildPackTree reads active ids only).
            store.DeactivatePack("library-pack");
            tab.RefreshAssetTree();
            Assert.DoesNotContain(tab.AssetTree, n => n.IsPackFolder);
            Assert.True(store.IsPackInstalled("library-pack"));
        }
        finally { ContentPackStore.Current = oldStore; }
    });

    [Fact]
    public Task DoorBuildsTreeAndSpaceOnAFolderCheckboxDisablesItsFiles() => Run(async (shell, tab, s) =>
    {
        var images = tab.AssetTree.Single(n => n.Name == "images");
        Assert.Equal(new[] { "images", "videos" }, tab.AssetTree.Select(n => n.Name));
        Assert.Equal(2, images.FileCount);
        Assert.Equal(Loc.GetF("label_0_images_1_videos_active", 3, 2), tab.TxtAssetCounts.Text);

        var cb = await Realized(shell, () => tab.AssetTreeView.GetVisualDescendants().OfType<CheckBox>()
            .FirstOrDefault(c => c.DataContext == images));
        PressSpace(shell, cb);

        Assert.Contains("images/a.png", s.DisabledAssetPaths);
        Assert.Contains("images/sub/c.png", s.DisabledAssetPaths);
        Assert.Contains("images", s.DisabledAssetFolders);
        Assert.False(images.Children.Single().IsChecked);
        Assert.Equal(Loc.GetF("label_0_images_1_videos_active", 0, 2), tab.TxtAssetCounts.Text);
    });

    [Fact]
    public Task SelectingAFolderShowsDecodedThumbnailsAndAThumbnailToggleUnchecksTheFolder() => Run(async (shell, tab, s) =>
    {
        var sub = tab.AssetTree.Single(n => n.Name == "images").Children.Single();
        tab.AssetTreeView.SelectedItem = sub;
        Assert.Single(tab.CurrentFolderFiles);
        await tab.ThumbnailLoads;
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(tab.CurrentFolderFiles[0].Thumbnail);

        var cb = await Realized(shell, () => tab.ThumbnailsItemsControl.GetVisualDescendants().OfType<CheckBox>().FirstOrDefault());
        PressSpace(shell, cb);
        Assert.Contains("images/sub/c.png", s.DisabledAssetPaths);
        Assert.False(sub.IsChecked);

        tab.BtnSelectAllAssets.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.DoesNotContain("images/sub/c.png", s.DisabledAssetPaths);
        Assert.True(tab.CurrentFolderFiles[0].IsChecked);
    });

    [Fact]
    public Task PresetsSaveSwitchRefuseDefaultAndDelete() => Run(async (shell, tab, s) =>
    {
        var told = new List<string>();
        tab.AskText = (_, _, def) => Task.FromResult<string?>("Mine");
        tab.Inform = (title, _, _) => { told.Add(title); return Task.CompletedTask; };
        tab.Confirm = (_, _, _) => Task.FromResult(true);
        tab.ConfirmDelete = (_, _, _) => Task.FromResult(true);
        var resets = 0;
        var oldReset = AssetPresetService.OnlineChannelsReset;
        AssetPresetService.OnlineChannelsReset = () => resets++;
        try
        {
            // Everything off, saved as "Mine".
            tab.SelectFolder(tab.AssetTree.Single(n => n.Name == "images"));
            tab.BtnDeselectAllAssets.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            tab.BtnSaveAssetPreset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Pump(() => s.AssetPresets.Any(p => p.Name == "Mine"));
            var mine = s.AssetPresets.Single(p => p.Name == "Mine");
            Assert.Contains("images/a.png", mine.DisabledAssetPaths);
            Assert.Same(mine, tab.CmbAssetPresets.SelectedItem);
            mine.OnlineNiches = new List<string> { "niche-from-preset" };

            // The combo switches the live selection, and the online half re-deals the channels.
            tab.CmbAssetPresets.SelectedItem = s.AssetPresets.Single(p => p.IsDefault);
            Assert.Empty(s.DisabledAssetPaths);
            tab.CmbAssetPresets.SelectedItem = mine;
            Assert.Contains("images/a.png", s.DisabledAssetPaths);
            Assert.Equal(1, resets);

            // The default row refuses Update and Delete.
            tab.CmbAssetPresets.SelectedItem = s.AssetPresets.Single(p => p.IsDefault);
            tab.BtnUpdateAssetPreset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            tab.BtnDeleteAssetPreset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Pump(() => told.Count >= 3);
            Assert.Equal(new[] { Loc.Get("title_preset_saved"), Loc.Get("title_cannot_update_default"), Loc.Get("title_cannot_delete_default") }, told);

            tab.CmbAssetPresets.SelectedItem = mine;
            tab.BtnDeleteAssetPreset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Pump(() => s.AssetPresets.All(p => p.Name != "Mine"));
            Assert.Equal(s.AssetPresets.Single(p => p.IsDefault).Id, s.CurrentAssetPresetId);
        }
        finally { AssetPresetService.OnlineChannelsReset = oldReset; }
    });

    [Fact]
    public Task HoveringATreeRowNudgesIt() => Run(async (shell, tab, s) =>
    {
        var cb = await Realized(shell, () => tab.AssetTreeView.GetVisualDescendants().OfType<CheckBox>().FirstOrDefault());
        var row = (Control)cb.GetVisualParent()!;
        shell.CompleteTabTransition(); // sample the row after its tab entrance has landed
        var on = cb.TranslatePoint(new Point(cb.Bounds.Width / 2, cb.Bounds.Height / 2), shell)!.Value;
        void Hover(Point p)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();   // hit testing reads the last rendered frame
            shell.MouseMove(p, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
        }

        // Motion on: a 130 ms slide on X toward 3 px (WPF AssetTreeRowNudgeMs / Px).
        Hover(on);
        var slide = Assert.IsType<TranslateTransform>(row.RenderTransform);
        var t = Assert.IsType<DoubleTransition>(Assert.Single(slide.Transitions!));
        Assert.Equal(TranslateTransform.XProperty, t.Property);
        Assert.Equal(TimeSpan.FromMilliseconds(130), t.Duration);
        Assert.InRange(slide.X, 0.0001, 3.0);
        Hover(new Point(1, 1));

        // Motion off: the same nudge lands at once, and leaving puts it back.
        var old = s.MotionLevel;
        s.MotionLevel = MotionLevel.Off;
        try
        {
            Hover(on);
            Assert.Null(slide.Transitions);
            Assert.Equal(3.0, slide.X);
            Hover(new Point(1, 1));
            Assert.Equal(0.0, slide.X);
        }
        finally { s.MotionLevel = old; }
    });

    [Fact]
    public Task MediaLogPulsesOnEntryWhenTheLogGrewAndStopsWhenTheTabHides() => Run(async (shell, tab, s) =>
    {
        var old = global::ConditioningControlPanel.Avalonia.App.MediaHistory;
        var dir = Directory.CreateTempSubdirectory("ccp-assets-log-").FullName;
        var history = new MediaHistoryService(Path.Combine(dir, "media_history.json"));
        global::ConditioningControlPanel.Avalonia.App.MediaHistory = history;
        try
        {
            shell.ShowTab("settings");
            shell.ShowTab("assets");
            Assert.False(tab.MediaLogPulsing);                  // nothing logged since last opened

            history.RecordImages(new[] { "/x/a.png" });
            shell.ShowTab("settings");
            // Freshen the shared animation clock (a running section crossfade would hand the
            // pulse the whole real-time gap since its last tick as one frame).
            global::Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            shell.ShowTab("assets");
            Dispatcher.UIThread.RunJobs();
            Assert.True(tab.MediaLogPulsing);

            shell.ShowTab("settings");
            Dispatcher.UIThread.RunJobs();
            Assert.False(tab.MediaLogPulsing);
            Assert.Equal(1.0, tab.BtnMediaLog.Opacity);
        }
        finally
        {
            global::ConditioningControlPanel.Avalonia.App.MediaHistory = old;
            history.Dispose();
            try { Directory.Delete(dir, true); } catch { }
        }
        await Task.CompletedTask;
    });

    [Fact]
    public Task LibraryMediaLogMarksHistorySeenAndStopsPulse() => Run(async (shell, tab, s) =>
    {
        var old = global::ConditioningControlPanel.Avalonia.App.MediaHistory;
        var dir = Directory.CreateTempSubdirectory("ccp-assets-log-").FullName;
        var history = new MediaHistoryService(Path.Combine(dir, "media_history.json"));
        global::ConditioningControlPanel.Avalonia.App.MediaHistory = history;
        try
        {
            history.RecordImages(new[] { "/x/a.png" });
            shell.ShowTab("settings");
            global::Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            shell.ShowTab("assets");
            Dispatcher.UIThread.RunJobs();
            Assert.True(tab.MediaLogPulsing);
            shell.OpenNavSection("library");
            shell.PageStrip!.PillFor("medialog")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(shell.OwnedWindows, w => w is MediaHistoryWindow);
            Assert.False(tab.MediaLogPulsing);
            Assert.Equal(1.0, tab.BtnMediaLog.Opacity);
            shell.ShowTab("settings");
            shell.ShowTab("assets");
            Assert.False(tab.MediaLogPulsing);
            history.RecordImages(new[] { "/x/b.png" });
            shell.ShowTab("settings");
            global::Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            shell.ShowTab("assets");
            Assert.True(tab.MediaLogPulsing);
        }
        finally
        {
            foreach (var w in shell.OwnedWindows.ToArray()) w.Close();
            global::ConditioningControlPanel.Avalonia.App.MediaHistory = old;
            history.Dispose();
            try { Directory.Delete(dir, true); } catch { }
        }
        await Task.CompletedTask;
    });

    [Fact]
    public Task UntickingVideosDropsTheDealtVideoAndBubbleQueues() => Run(async (shell, tab, s) =>
    {
        var overlay = global::ConditioningControlPanel.Avalonia.Views.Overlays.MandatoryVideoOverlay.Instance;
        var bubbles = BubbleCountHost.Instance;
        var (oldVideo, oldBubbles) = (overlay.Scheduler, bubbles.Scheduler);
        // Scan the fixture synchronously so a cold async buffer cannot masquerade as an empty queue.
        overlay.Scheduler = new MandatoryVideoScheduler(overlay, library: MandatoryVideoScheduler.LocalLibrary);
        bubbles.Scheduler = new BubbleCountScheduler(bubbles, library: BubbleCountScheduler.LocalLibrary);
        try
        {
            // Both deal a two-clip queue and play one; one clip is left queued.
            Assert.NotNull(overlay.Scheduler.PickNext());
            Assert.NotNull(bubbles.Scheduler.PickNext());

            var videos = tab.AssetTree.Single(n => n.Name == "videos");
            var cb = await Realized(shell, () => tab.AssetTreeView.GetVisualDescendants().OfType<CheckBox>()
                .FirstOrDefault(c => c.DataContext == videos));
            PressSpace(shell, cb);
            Assert.Contains("videos/v.mp4", s.DisabledAssetPaths);

            // WPF #130: the very next pick honours the untick instead of draining the old queue.
            Assert.Null(overlay.Scheduler.PickNext());
            Assert.Null(bubbles.Scheduler.PickNext());
        }
        finally
        {
            overlay.Scheduler = oldVideo;
            bubbles.Scheduler = oldBubbles;
        }
    });

    // WPF MainWindow.Assets.cs:1573,1597,1705,1748,2447: a source switch, Save As, Update and a
    // launcher preset switch each drop the dealt queues; the launcher switch also moves the combo
    // and re-plans the transfer cache.
    [Fact]
    public Task SourceSwitchAndPresetWritesDropTheDealtQueues() => Run(async (shell, tab, s) =>
    {
        var overlay = global::ConditioningControlPanel.Avalonia.Views.Overlays.MandatoryVideoOverlay.Instance;
        var oldVideo = overlay.Scheduler;
        tab.AskText = (_, _, _) => Task.FromResult<string?>("Mine");
        var told = 0;
        tab.Inform = (_, _, _) => { told++; return Task.CompletedTask; };
        tab.Confirm = (_, _, _) => Task.FromResult(true);
        AssetsTabView.ConsentOverride = (_, _) => Task.FromResult(true);
        // Deal two clips, play one, then disable both behind the panel's back: only a reload empties the queue.
        void Dropped()
        {
            s.DisabledAssetPaths.Clear();
            overlay.Scheduler = new MandatoryVideoScheduler(overlay, library: MandatoryVideoScheduler.LocalLibrary);
            Assert.NotNull(overlay.Scheduler.PickNext());
            s.DisabledAssetPaths.Add("videos/v.mp4");
            s.DisabledAssetPaths.Add("videos/w.mp4");
        }
        try
        {
            s.MediaSource = "local";
            tab.RefreshRemoteMediaPicker();
            Dropped();
            tab.FindControl<WrapPanel>("RemoteSourceChips")!.Children.OfType<ToggleButton>().Single(c => (string?)c.Tag == "online").IsChecked = true;
            await Pump(() => s.MediaSource == "online");
            Assert.Null(overlay.Scheduler.PickNext());
            s.MediaSource = "local";   // the rest stays offline

            Dropped();
            tab.BtnSaveAssetPreset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Pump(() => told == 1);
            Assert.Null(overlay.Scheduler.PickNext());

            Dropped();
            tab.BtnUpdateAssetPreset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Pump(() => told == 2);
            Assert.Null(overlay.Scheduler.PickNext());

            var def = s.AssetPresets.Single(p => p.IsDefault);
            Assert.True(shell.ApplyAssetPresetFromLauncher(def.Id));
            Assert.Same(def, tab.CmbAssetPresets.SelectedItem);
            Assert.Equal(def.Id, s.LastSeenAssetPresetId);
        }
        finally
        {
            overlay.Scheduler = oldVideo;
            AssetsTabView.ConsentOverride = null;
            s.MediaSource = "local";
        }
    });

    [Fact]
    public Task RefreshKeepsTheOpenFolderAndItsThumbnails() => Run(async (shell, tab, s) =>
    {
        tab.Inform = (_, _, _) => Task.CompletedTask;
        var sub = tab.AssetTree.Single(n => n.Name == "images").Children.Single();
        tab.AssetTreeView.SelectedItem = sub;
        tab.BtnRefreshAssets.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Single(tab.CurrentFolderFiles);
        Assert.Same(tab.AssetTreeView.SelectedItem, tab.AssetTree.Single(n => n.Name == "images").Children.Single());
        Assert.False(tab.TxtThumbnailsEmpty.IsVisible);

        tab.BtnDeselectAllAssets.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Contains("images/sub/c.png", s.DisabledAssetPaths);
        Assert.DoesNotContain("images/a.png", s.DisabledAssetPaths);
        await tab.ThumbnailLoads;
    });

    /// <summary>WPF AssetsTabView.xaml:454-461 + ScrolllerCredit.OpenHome: the online source's credit line links
    /// scrolller.com, and the link is refused under Strict Lock.</summary>
    [Fact]
    public Task ScrolllerCreditLineLinksScrolllerOutsideEveryLock() => Run((shell, tab, s) =>
    {
        var line = tab.FindControl<ScrolllerCreditLine>("TxtScrolllerCredit")!;
        Assert.Equal("Media from Scrolller", ((TextBlock)line.Link.Content!).Text);
        Assert.Contains(Loc.Get("label_online_media_credit"), line.Inlines!.OfType<global::Avalonia.Controls.Documents.Run>().Select(r => r.Text));
        var opened = new List<string>();
        var old = ScrolllerCreditLine.Opener;
        ScrolllerCreditLine.Opener = url => { opened.Add(url); return true; };
        try
        {
            s.StrictLockEnabled = true;
            line.Link.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Empty(opened);                                  // a browser over Strict Lock is a way out
            s.StrictLockEnabled = false;
            line.Link.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(new[] { "https://scrolller.com" }, opened);
        }
        finally { ScrolllerCreditLine.Opener = old; s.StrictLockEnabled = false; }
        return Task.CompletedTask;
    });

    [Fact]
    public Task PackCardHoverMovesOneSheenAndLeavingStopsItsClock() => Run(async (shell, tab, s) =>
    {
        // WPF deliberately ships the pack strip collapsed; expose its existing template for the
        // dormant hover path, without enabling a product feature or installing any pack.
        tab.PacksSection.IsVisible = true;
        var cards = await Realized(shell, () =>
        {
            var found = tab.PackCardsItemsControl.GetVisualDescendants().OfType<Border>()
                .Where(c => c.Classes.Contains("packCard")).ToArray();
            return found.Length >= 2 ? found : null;
        });
        var layer = AdornerLayer.GetAdornerLayer(cards[0])!;
        HoverPack(shell, cards[0], true);
        var first = Assert.Single(layer.Children.OfType<CardSheenAdorner>());
        Assert.True(first.IsTicking);
        HoverPack(shell, cards[0], true);
        Assert.Same(first, Assert.Single(layer.Children.OfType<CardSheenAdorner>()));
        HoverPack(shell, cards[1], true);
        var second = Assert.Single(layer.Children.OfType<CardSheenAdorner>());
        Assert.NotSame(first, second);
        Assert.False(first.IsTicking);
        // A late leave from the previous card must not clear the new card's sheen.
        HoverPack(shell, cards[0], false);
        Assert.Same(second, Assert.Single(layer.Children.OfType<CardSheenAdorner>()));
        HoverPack(shell, cards[1], false);
        Assert.Empty(layer.Children.OfType<CardSheenAdorner>());
        Assert.False(second.IsTicking);
    });

    [Fact]
    public Task PackCardSheenFollowsARealPointerMove() => Run(async (shell, tab, s) =>
    {
        // Same path as above, but through headless mouse input and the shell's hit testing.
        tab.PacksSection.IsVisible = true;
        var cards = await Realized(shell, () =>
        {
            var found = tab.PackCardsItemsControl.GetVisualDescendants().OfType<Border>()
                .Where(c => c.Classes.Contains("packCard")).ToArray();
            return found.Length >= 2 ? found : null;
        });
        cards[0].BringIntoView();
        shell.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        var layer = AdornerLayer.GetAdornerLayer(cards[0])!;
        Point Centre(Control c) => c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), shell)!.Value;
        void Move(Point p)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();   // hit testing reads the last rendered frame
            shell.MouseMove(p, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
        }

        Move(Centre(cards[0]));
        var first = Assert.Single(layer.Children.OfType<CardSheenAdorner>());
        Assert.Same(cards[0], AdornerLayer.GetAdornedElement(first));
        Move(Centre(cards[1]));
        var second = Assert.Single(layer.Children.OfType<CardSheenAdorner>());
        Assert.NotSame(first, second);
        Assert.False(first.IsTicking);
        Move(new Point(1, 1));
        Assert.Empty(layer.Children.OfType<CardSheenAdorner>());
        Assert.False(second.IsTicking);
    });

    [Fact]
    public Task PackCardSheenDetachesWhenTheStripOrTabHidesAndMotionOffRefusesIt() => Run(async (shell, tab, s) =>
    {
        tab.PacksSection.IsVisible = true;
        var card = await Realized(shell, () => tab.PackCardsItemsControl.GetVisualDescendants()
            .OfType<Border>().FirstOrDefault(c => c.Classes.Contains("packCard")));
        var layer = AdornerLayer.GetAdornerLayer(card)!;
        HoverPack(shell, card, true);
        var sheen = Assert.Single(layer.Children.OfType<CardSheenAdorner>());
        tab.PacksSection.IsVisible = false;
        Assert.Empty(layer.Children.OfType<CardSheenAdorner>());
        Assert.False(sheen.IsTicking);
        HoverPack(shell, card, true);
        Assert.Empty(layer.Children.OfType<CardSheenAdorner>());
        tab.PacksSection.IsVisible = true;
        s.MotionLevel = MotionLevel.Off;
        HoverPack(shell, card, true);
        Assert.Empty(layer.Children.OfType<CardSheenAdorner>());
        s.MotionLevel = MotionLevel.Full;
        HoverPack(shell, card, true);
        sheen = Assert.Single(layer.Children.OfType<CardSheenAdorner>());
        tab.IsVisible = false;
        Assert.Empty(layer.Children.OfType<CardSheenAdorner>());
        Assert.False(sheen.IsTicking);
    });

    [Fact]
    public Task RebuildingPackCardsRemovesTheDetachedCardsSheen() => Run(async (shell, tab, s) =>
    {
        tab.PacksSection.IsVisible = true;
        var card = await Realized(shell, () => tab.PackCardsItemsControl.GetVisualDescendants()
            .OfType<Border>().FirstOrDefault(c => c.Classes.Contains("packCard")));
        var layer = AdornerLayer.GetAdornerLayer(card)!;
        HoverPack(shell, card, true);
        var sheen = Assert.Single(layer.Children.OfType<CardSheenAdorner>());
        tab.PackCardsItemsControl.ItemsSource = Array.Empty<PackCardViewModel>();
        shell.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(layer.Children.OfType<CardSheenAdorner>());
        Assert.False(sheen.IsTicking);
    });

    [Fact]
    public Task UnloadingTheTabStopsThePackCardSheenClock() => Run(async (shell, tab, s) =>
    {
        tab.PacksSection.IsVisible = true;
        var card = await Realized(shell, () => tab.PackCardsItemsControl.GetVisualDescendants()
            .OfType<Border>().FirstOrDefault(c => c.Classes.Contains("packCard")));
        var layer = AdornerLayer.GetAdornerLayer(card)!;
        HoverPack(shell, card, true);
        var sheen = Assert.Single(layer.Children.OfType<CardSheenAdorner>());
        var content = shell.Content;
        shell.Content = null;
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(layer.Children.OfType<CardSheenAdorner>());
        Assert.False(sheen.IsTicking);
        shell.Content = content;
    });

    [Fact]
    public Task DoubleClickingAThumbnailOpensItInTheMiniPlayer() => Run(async (shell, tab, s) =>
    {
        var sub = tab.AssetTree.Single(n => n.Name == "images").Children.Single();
        tab.AssetTreeView.SelectedItem = sub;
        await tab.ThumbnailLoads;
        var tile = await Thumbnail(shell, tab);
        var at = tile.TranslatePoint(new Point(50, 30), shell)!.Value;

        // WPF ThumbnailItem_Click: the first click toggles, the second (ClickCount 2) previews. The
        // headless platform never counts a double click, so the second press carries its count.
        shell.MouseDown(at, MouseButton.Left);
        shell.MouseUp(at, MouseButton.Left);
        Assert.Null(tab.LastPreview);
        var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        tile.RaiseEvent(new PointerPressedEventArgs(tile, pointer, shell, at, 0,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
            KeyModifiers.None, 2));
        Dispatcher.UIThread.RunJobs();

        var preview = Assert.IsType<MiniPlayerWindow>(tab.LastPreview);
        Assert.Same(shell, preview.Owner);
        Assert.True(preview.IsVisible);
        var image = preview.FindControl<Image>("ImagePreview")!;
        Assert.True(image.IsVisible);
        Assert.NotNull(image.Source);
        Assert.Contains("images/sub/c.png", s.DisabledAssetPaths);   // one toggle, not two
    });

    [Fact]
    public Task ContextMenuPreviewOpensAndClosingReactivatesTheShellOnlyWhileWeOwnTheForeground() => Run(async (shell, tab, s) =>
    {
        var oldInFront = AssetsTabView.AppInFront;
        try
        {
            var sub = tab.AssetTree.Single(n => n.Name == "images").Children.Single();
            tab.AssetTreeView.SelectedItem = sub;
            await tab.ThumbnailLoads;
            var tile = await Thumbnail(shell, tab);

            foreach (var inFront in new[] { true, false })
            {
                AssetsTabView.AppInFront = () => inFront;
                tile.ContextMenu!.Open(tile);
                Dispatcher.UIThread.RunJobs();
                Assert.Same(Application.Current!.FindResource("InputContextMenuTheme"), tile.ContextMenu.Theme);
                var divider = tile.ContextMenu.Items.OfType<Separator>().Single();
                Assert.Same(Application.Current.FindResource("InputSeparatorTheme"), divider.Theme);
                Assert.Equal(new Thickness(6, 4), divider.Margin);
                var item = tile.ContextMenu.Items.OfType<MenuItem>().First();
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                tile.ContextMenu.Close();
                Dispatcher.UIThread.RunJobs();

                var preview = Assert.IsType<MiniPlayerWindow>(tab.LastPreview);
                Assert.True(preview.IsVisible);
                Assert.True(preview.FindControl<Image>("ImagePreview")!.IsVisible);
                Assert.DoesNotContain("images/sub/c.png", s.DisabledAssetPaths);   // Preview never toggles

                var activations = 0;
                void Count(object? o, EventArgs e) => activations++;
                shell.Activated += Count;
                preview.Close();
                Dispatcher.UIThread.RunJobs();
                shell.Activated -= Count;
                Assert.Equal(inFront ? 1 : 0, activations);
            }
        }
        finally { AssetsTabView.AppInFront = oldInFront; }
    });

    [Fact]
    public Task ContextMenuRevealsSelectedFile() => Run(async (shell, tab, s) =>
    {
        tab.AssetTreeView.SelectedItem = tab.AssetTree.Single(n => n.Name == "images").Children.Single();
        await tab.ThumbnailLoads;
        var tile = await Thumbnail(shell, tab);
        var old = ConditioningControlPanel.Avalonia.Platform.ExternalOpener.SelectInFileManager;
        string? selected = null;
        try
        {
            ConditioningControlPanel.Avalonia.Platform.ExternalOpener.SelectInFileManager = path => { selected = path; return true; };
            tile.ContextMenu!.Open(tile);
            Dispatcher.UIThread.RunJobs();
            tile.ContextMenu.Items.OfType<MenuItem>().Last().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(Path.GetFullPath(tab.CurrentFolderFiles[0].FullPath), selected);
        }
        finally
        {
            tile.ContextMenu?.Close();
            ConditioningControlPanel.Avalonia.Platform.ExternalOpener.SelectInFileManager = old;
        }
    });

    // ---- harness ----------------------------------------------------------------------

    private static void HoverPack(Window shell, Control card, bool on) => card.RaiseEvent(
        new PointerEventArgs(on ? InputElement.PointerEnteredEvent : InputElement.PointerExitedEvent,
            card, new global::Avalonia.Input.Pointer(1, PointerType.Mouse, true), shell, default,
            0, PointerPointProperties.None, KeyModifiers.None));

    private static Task<Border> Thumbnail(Window shell, AssetsTabView tab) => Realized(shell, () =>
        tab.ThumbnailsItemsControl.GetVisualDescendants().OfType<Border>()
            .FirstOrDefault(b => b.ContextMenu != null && b.DataContext == tab.CurrentFolderFiles[0]));

    private static void PressSpace(Window shell, Control target)
    {
        target.Focus();
        shell.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        shell.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task<T> Realized<T>(Window shell, Func<T?> probe) where T : class
    {
        for (var i = 0; i < 50; i++)
        {
            Dispatcher.UIThread.RunJobs();
            shell.UpdateLayout();
            if (probe() is { } hit) return hit;
            await Task.Yield();
        }
        throw new InvalidOperationException("control never realized");
    }

    private static async Task Pump(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++) { Dispatcher.UIThread.RunJobs(); await Task.Yield(); }
        Assert.True(done());
    }

    // Audit e12 item 3, WPF AssetsTabView.xaml:799-831: the tree's own 14 px bar, a #403949 track at half opacity
    // (radius 7, 2 px inset), an always-pink thumb (radius 6, 2 px inset), no line or page buttons.
    private static void AssertWpfTreeScrollBar(ScrollBar bar)
    {
        Assert.Equal(14, bar.Bounds.Width, 1);
        var track = bar.GetVisualDescendants().OfType<Border>().First();
        Assert.Equal(Color.Parse("#403949"), ((ISolidColorBrush)track.Background!).Color);
        Assert.Equal(0.5, track.Opacity);
        Assert.Equal(new CornerRadius(7), track.CornerRadius);
        Assert.Equal(new Thickness(2), track.Margin);
        Assert.Empty(bar.GetVisualDescendants().OfType<RepeatButton>());
        var thumb = bar.GetVisualDescendants().OfType<Thumb>().Single();
        var face = thumb.GetVisualDescendants().OfType<Border>().First();
        Assert.True(Application.Current!.TryGetResource("PinkBrush", null, out var pink));
        Assert.Equal(((ISolidColorBrush)pink!).Color, ((ISolidColorBrush)face.Background!).Color);
        Assert.Equal(new CornerRadius(6), face.CornerRadius);
        Assert.Equal(new Thickness(2), face.Margin);
        ((IPseudoClasses)thumb.Classes).Set(":pointerover", true);
        ((IPseudoClasses)thumb.Classes).Set(":pressed", true);
        Assert.Equal(((ISolidColorBrush)pink).Color, ((ISolidColorBrush)face.Background!).Color);   // no hover look
        ((IPseudoClasses)thumb.Classes).Set(":pointerover", false);
        ((IPseudoClasses)thumb.Classes).Set(":pressed", false);
    }

    // Audit e12 items 3 and 5, with a still: the tree's scrollbars and WPF's icon sizes (folder 14, video 36), over
    // real Scrolller pictures from the local kit when a still is asked for.
    [Fact]
    public Task TreeScrollBarsAndIconSizesAreWpfs() => Run(async (shell, tab, s) =>
    {
        var assets = ConditioningControlPanel.CorePaths.EffectiveAssets;
        var kit = "C:/tc-ad/pics/2026-11-26/stills";
        var real = Directory.Exists(kit) ? Directory.GetFiles(kit).Where(f => f.EndsWith(".jpg") || f.EndsWith(".png")).Take(6).ToArray() : Array.Empty<string>();
        for (int i = 0; i < 30; i++)
        {
            var dir = Path.Combine(assets, "images", $"niche-{i:00}");
            Directory.CreateDirectory(dir);
            if (real.Length > 0) File.Copy(real[i % real.Length], Path.Combine(dir, Path.GetFileName(real[i % real.Length])));
            else Png(Path.Combine(dir, "p.png"));
        }
        foreach (var f in real) File.Copy(f, Path.Combine(assets, "images", Path.GetFileName(f)), true);
        tab.RefreshAssetTree();
        foreach (var n in tab.AssetTree) n.IsExpanded = true;
        shell.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var tree = tab.AssetTreeView;
        var bar = tree.GetVisualDescendants().OfType<ScrollBar>().Single(b => b.Orientation == global::Avalonia.Layout.Orientation.Vertical);
        Assert.True(bar.IsVisible);
        AssertWpfTreeScrollBar(bar);
        var folder = tree.GetVisualDescendants().OfType<IconGlyph>().First(g => g.Kind == IconKind.Folder);
        Assert.Equal(16, folder.Size);   // preview bug 24: the Fluent art at 16 draws about the 14 px box of WPF's emoji image

        tab.AssetTreeView.SelectedItem = tab.AssetTree.Single(n => n.Name == "images");
        await tab.ThumbnailLoads;
        shell.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        SaveStill(shell, "assets-tree-scrollbar-pictures.png");

        tab.LoadVideoThumbnail = _ => Task.FromResult<global::Avalonia.Media.Imaging.Bitmap?>(null);
        tab.AssetTreeView.SelectedItem = tab.AssetTree.Single(n => n.Name == "videos");
        await tab.ThumbnailLoads;
        shell.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        var video = tab.ThumbnailsItemsControl.GetVisualDescendants().OfType<IconGlyph>().First(g => g.Kind == IconKind.Video);
        Assert.Equal(36, video.Size);
        SaveStill(shell, "assets-video-placeholder.png");
    });

    // Audit e12 item 4, WPF MainWindow.AssetsFx.cs:198-203: 1.0 to 0.45 in 0.45 s, sine ease-in-out, auto-reversed,
    // three beats: each half of a dip eased on its own.
    [Fact]
    public void MediaLogPulseEasesEachHalfOfTheDipAsWpf()
    {
        var a = AssetsTabView.MediaLogPulseAnimation();
        Assert.Equal(TimeSpan.FromSeconds(0.45), a.Duration);
        Assert.Equal(new IterationCount(6), a.IterationCount);
        Assert.Equal(PlaybackDirection.Alternate, a.PlaybackDirection);
        Assert.IsType<global::Avalonia.Animation.Easings.SineEaseInOut>(a.Easing);
        Assert.Equal(2, a.Children.Count);
        Assert.Equal(1.0, (double)((global::Avalonia.Styling.Setter)a.Children[0].Setters[0]).Value!);
        Assert.Equal(0.45, (double)((global::Avalonia.Styling.Setter)a.Children[1].Setters[0]).Value!);
        Assert.Equal(1.0, a.Children[1].Cue.CueValue);
    }

    private static void SaveStill(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        HeadlessRendering.RenderLiveTree(window);
        using var frame = window.CaptureRenderedFrame();
        frame?.Save(Path.Combine(dir, name));
    }

    private static void Png(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var bmp = new SkiaSharp.SKBitmap(8, 8);
        bmp.Erase(SkiaSharp.SKColors.HotPink);
        using var data = bmp.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
    }

    private static Task Run(Func<MainShellWindow, AssetsTabView, AppSettings, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        LocalizationManager.Instance.SetLanguage("en");
        var root = Directory.CreateTempSubdirectory("ccp-assets-tab-").FullName;
        var assets = Path.Combine(root, "assets");
        Png(Path.Combine(assets, "images", "a.png"));
        Png(Path.Combine(assets, "images", "b.png"));
        Png(Path.Combine(assets, "images", "sub", "c.png"));
        Directory.CreateDirectory(Path.Combine(assets, "videos"));
        File.WriteAllBytes(Path.Combine(assets, "videos", "v.mp4"), new byte[16]);
        File.WriteAllBytes(Path.Combine(assets, "videos", "w.mp4"), new byte[16]);
        var provider = ConditioningControlPanel.CorePaths.EffectiveAssetsProvider;
        var oldSettings = ConditioningControlPanel.CoreSettings.ServiceProvider;
        var svc = new SettingsService();
        ConditioningControlPanel.CoreSettings.ServiceProvider = () => svc;
        ConditioningControlPanel.CorePaths.EffectiveAssetsProvider = () => assets;
        svc.Current.DisabledAssetPaths.Clear();
        svc.Current.DisabledAssetFolders.Clear();
        svc.Current.AssetPresets.Clear();
        svc.Current.CurrentAssetPresetId = null;
        var shell = new MainShellWindow();
        shell.Show();
        try
        {
            shell.OpenNavSection("library");
            Dispatcher.UIThread.RunJobs();
            shell.PageStrip!.PillFor("assets")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            var tab = shell.Named<AssetsTabView>("AssetsTab")!;
            Assert.True(tab.IsVisible);
            await body(shell, tab, svc.Current);
        }
        finally
        {
            foreach (var w in shell.OwnedWindows.ToArray()) w.Close();
            shell.Close();
            svc.SealForReset();
            ConditioningControlPanel.CoreSettings.ServiceProvider = oldSettings;
            ConditioningControlPanel.CorePaths.EffectiveAssetsProvider = provider;
            try { Directory.Delete(root, true); } catch { }
        }
    });
}
