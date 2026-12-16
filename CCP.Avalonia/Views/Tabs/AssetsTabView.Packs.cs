using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Packs;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Tabs;

// Adapted from parity/trunk b1423f1eab655953a434b180d00f25537069cb42 to the existing browser.
public partial class AssetsTabView
{
    // WPF MainWindow.Assets.cs:751-760: decrypted pack thumbnails are cached (LRU, 50 entries) so reopening a pack folder
    // does not decrypt every file again. UI thread only. Evicted bitmaps are left to the GC: one may still be on screen.
    // ponytail: WPF also caps the cache at 50 MB; at 100 px decode width 50 entries stay far below that.
    private const int MaxPackThumbs = 50;
    private static readonly Dictionary<string, (Bitmap Bmp, long Used)> PackThumbs = new();
    private static long _packThumbClock;

    private static string PackThumbKey(AssetThumbnailViewModel item) => $"{item.PackId}:{item.PackFile!.ObfuscatedName}";

    private static bool TryCachedPackThumb(AssetThumbnailViewModel item)
    {
        if (item.PackFile == null || !PackThumbs.TryGetValue(PackThumbKey(item), out var hit)) return false;
        PackThumbs[PackThumbKey(item)] = (hit.Bmp, ++_packThumbClock);
        item.Thumbnail = hit.Bmp;
        return true;
    }

    private static void CachePackThumb(AssetThumbnailViewModel item, Bitmap bmp)
    {
        while (PackThumbs.Count >= MaxPackThumbs)
            PackThumbs.Remove(PackThumbs.MinBy(p => p.Value.Used).Key);
        PackThumbs[PackThumbKey(item)] = (bmp, ++_packThumbClock);
    }


    private static bool IsPackLeaf(AssetTreeItem folder) =>
        folder.IsPackFolder && !string.IsNullOrEmpty(folder.PackId) && !string.IsNullOrEmpty(folder.PackFileType);

    private void AddContentPacksNode()
    {
        var store = ContentPackStore.Current;
        if (store == null) return;
        var root = new AssetTreeItem { Name = "Content Packs", IsPackFolder = true, IsExpanded = true };
        foreach (var id in store.GetActivePackIds())
        {
            // WPF BuildPackTree (MainWindow.Assets.cs:559-561): the built-in pack name, else the raw pack id.
            var name = ContentPackService.Current?.GetBuiltInPacks()
                .FirstOrDefault(p => p.Id == id)?.Name ?? id;
            var node = AssetPackTree.Build(id, name, store.GetPackFiles(id), S.DisabledAssetPaths);
            if (node == null) continue;
            node.Parent = root;
            root.Children.Add(node);
        }
        if (root.Children.Count == 0) return;
        root.FileCount = root.Children.Sum(n => n.FileCount);
        root.CheckedFileCount = root.Children.Sum(n => n.GetTotalCheckedFileCount());
        root.IsChecked = root.CheckedFileCount > 0;
        _assetTree.Add(root);
    }

    private bool TrySelectPackFolder(AssetTreeItem folder)
    {
        if (!IsPackLeaf(folder)) return false;
        _currentFolderFiles.Clear();
        var generation = ++_thumbGeneration;
        var store = ContentPackStore.Current;
        var files = store?.GetPackFiles(folder.PackId!, folder.PackFileType) ?? new List<PackFileEntry>();
        ShowEmpty(files.Count == 0 ? "label_no_files_in_this_pack_folder" : null);
        var loads = new List<Task>();
        if (store != null)
            foreach (var file in files.OrderBy(f => f.OriginalName))
            {
                var item = new AssetThumbnailViewModel(store, folder.PackId!, file)
                    { IsChecked = !S.DisabledAssetPaths.Contains(ContentPackStore.SelectionKey(folder.PackId!, file)) };
                _currentFolderFiles.Add(item);
                loads.Add(LoadThumbnailAsync(item, generation));
            }
        ThumbnailLoads = Task.WhenAll(loads);
        return true;
    }

    // ---- Dormant pack previews, URL disk cache and 1 s rotation timer (WPF MainWindow.Assets.cs:82-89, 105-294, 314-328) ----
    private static readonly Dictionary<string, Bitmap> StaticPackPreviews = new(StringComparer.Ordinal);
    private IReadOnlyList<PackCardViewModel> _packPreviewCards = Array.Empty<PackCardViewModel>();
    private DispatcherTimer? _packPreviewTimer;
    private ContentPackService? _packPreviewService;
    private CancellationTokenSource? _packPreviewCts;
    private int _packPreviewGen;
    internal DispatcherTimer? PackPreviewTimer => _packPreviewTimer;
    internal Task PostInstallPreviewLoads { get; private set; } = Task.CompletedTask;

    internal static IImage? ResolveStaticPackPreview(string? packId)
    {
        var file = packId switch { "basic-bimbo-starter" => "pack1.png", "enhanced-bimbodoll-video" => "pack2.png", _ => null };
        if (file == null) return null;
        lock (StaticPackPreviews)
        {
            if (StaticPackPreviews.TryGetValue(file, out var cached)) return cached;
            try
            {
                var uri = new Uri($"avares://CCP.Avalonia/Resources/{file}");
                if (!AssetLoader.Exists(uri)) return null;
                using var stream = AssetLoader.Open(uri);
                return StaticPackPreviews[file] = Bitmap.DecodeToWidth(stream, 240);
            }
            catch (Exception ex) { Log.Debug("Failed to load static pack preview {File}: {Error}", file, ex.Message); return null; }
        }
    }

    internal async Task LoadPackPreviewsAsync(IReadOnlyList<PackCardViewModel> cards, ContentPackService? service = null, CancellationToken ct = default)
    {
        var gen = Interlocked.Increment(ref _packPreviewGen);
        _packPreviewCts?.Cancel(); _packPreviewCts?.Dispose();
        _packPreviewCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = _packPreviewCts.Token;
        _packPreviewCards = cards;
        foreach (var card in cards)
            if (card.PreviewImage == null && ResolveStaticPackPreview(card.Id) is { } fallback) card.PreviewImage = fallback;
        var svc = service ?? ContentPackService.Current;
        BindPackPreviewService(svc);
        var loads = new List<Task>();
        if (svc != null)
            foreach (var card in cards)
            {
                if (card.IsDownloaded) loads.Add(ApplyDecodedPreviewsAsync(card, () => Task.FromResult(svc.GetPackPreviewBytes(card.Id, 10)), gen, token));
                else if (card.PreviewUrls.Count > 0) loads.Add(ApplyDecodedPreviewsAsync(card, () => svc.GetPreviewBytesFromUrlsAsync(card.Id, card.PreviewUrls, token), gen, token));
            }
        await Task.WhenAll(loads);
        if (gen == Volatile.Read(ref _packPreviewGen) && !token.IsCancellationRequested && IsVisible) StartPackPreviewRotation();
    }

    private async Task ApplyDecodedPreviewsAsync(PackCardViewModel card, Func<Task<List<byte[]>>> fetch, int gen, CancellationToken token)
    {
        try
        {
            var decoded = await Task.Run(async () =>
            {
                var images = new List<IImage>();
                foreach (var bytes in await fetch().ConfigureAwait(false) ?? new List<byte[]>())
                {
                    try { using var ms = new MemoryStream(bytes, writable: false); images.Add(Bitmap.DecodeToWidth(ms, 240)); }
                    catch (Exception ex) { Log.Debug("Failed to decode pack preview image: {Error}", ex.Message); }
                }
                return images;
            }, token).ConfigureAwait(false);
            if (decoded.Count == 0) return;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (gen != Volatile.Read(ref _packPreviewGen) || token.IsCancellationRequested) { foreach (var img in decoded) (img as IDisposable)?.Dispose(); return; }
                card.PreviewImages = decoded; card.CurrentPreviewIndex = 0;
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Debug("Failed to load preview images for {PackId}: {Error}", card.Id, ex.Message); }
    }

    internal void StartPackPreviewRotation()
    {
        _packPreviewTimer?.Stop();
        _packPreviewTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _packPreviewTimer.Tick += (_, _) => TickPackPreviewRotation();
        _packPreviewTimer.Start();
    }

    internal void StopPackPreviewRotation() { _packPreviewTimer?.Stop(); _packPreviewTimer = null; }
    private void ResumePackPreviewRotationIfLoaded() { if (_packPreviewTimer == null && _packPreviewCards.Any(p => p.HasPreviewImages)) StartPackPreviewRotation(); }
    internal void TickPackPreviewRotation() { try { foreach (var pack in _packPreviewCards.Where(p => p.HasPreviewImages)) pack.AdvancePreviewImage(); } catch (Exception ex) { Log.Debug("Error rotating pack previews: {Error}", ex.Message); } }

    private void BindPackPreviewService(ContentPackService? service)
    {
        if (ReferenceEquals(_packPreviewService, service)) return;
        if (_packPreviewService != null) _packPreviewService.PackDownloadCompleted -= OnPackDownloadCompleted;
        _packPreviewService = service;
        if (_packPreviewService != null) _packPreviewService.PackDownloadCompleted += OnPackDownloadCompleted;
    }

    private void OnPackDownloadCompleted(object? sender, ContentPack pack)
    {
        var gen = Volatile.Read(ref _packPreviewGen);
        var svc = sender as ContentPackService ?? _packPreviewService ?? ContentPackService.Current;
        Dispatcher.UIThread.Post(() =>
        {
            var card = _packPreviewCards.FirstOrDefault(p => string.Equals(p.Id, pack.Id, StringComparison.Ordinal));
            if (card == null || svc == null || gen != Volatile.Read(ref _packPreviewGen)) return;
            card.IsDownloaded = true; card.IsDownloading = false;
            var token = _packPreviewCts?.Token ?? CancellationToken.None;
            PostInstallPreviewLoads = ApplyDecodedPreviewsAsync(card, () => Task.FromResult(svc.GetPackPreviewBytes(card.Id, 10)), gen, token)
                .ContinueWith(_ => Dispatcher.UIThread.Post(() => { if (gen == Volatile.Read(ref _packPreviewGen) && !token.IsCancellationRequested && IsVisible && _packPreviewTimer == null) StartPackPreviewRotation(); }), TaskScheduler.Default);
        });
    }

    private void StopPackPreviews() { Interlocked.Increment(ref _packPreviewGen); _packPreviewCts?.Cancel(); _packPreviewCts?.Dispose(); _packPreviewCts = null; StopPackPreviewRotation(); BindPackPreviewService(null); }
}
