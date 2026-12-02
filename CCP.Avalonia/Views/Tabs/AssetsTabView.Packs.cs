using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Packs;
using Serilog;
using PackService = ConditioningControlPanel.Services.Packs.ContentPackService;

namespace ConditioningControlPanel.Avalonia.Views.Tabs;

// Adapted from parity/trunk b1423f1eab655953a434b180d00f25537069cb42 to the existing browser.
public partial class AssetsTabView
{
    private PackService? _packService;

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
            var name = ConditioningControlPanel.Services.Packs.ContentPackService.Current?.GetBuiltInPacks()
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

    // Dormant Content Packs strip (WPF MainWindow.Assets.cs:50-73,92-104,161-178,296-385,405-413,459,2157-2188).
    private AssetsTabViewModel PacksVm => (AssetsTabViewModel)DataContext!;
    private static void RunOnUi(Action action) { if (Dispatcher.UIThread.CheckAccess()) action(); else Dispatcher.UIThread.Post(action); }
    private void ReloadAfterPackChange() { RefreshAssetTree(); InvalidateAssetPoolsAfterSelectionChange(); }
    private void InitializePacks()
    {
        ReplacePacks(PackService.Current?.GetBuiltInPacks() ?? PackService.CreateBuiltInPacks());
        PacksScrollViewer.AddHandler(InputElement.PointerWheelChangedEvent, PacksScrollViewer_PointerWheelChanged, RoutingStrategies.Tunnel);
        AttachedToVisualTree += (_, _) => BindPackService(PackService.Current);
        DetachedFromVisualTree += (_, _) => BindPackService(null);
    }
    private void ReplacePacks(IEnumerable<ContentPack> packs)
    {
        PacksVm.Packs.Clear();
        foreach (var pack in packs) PacksVm.Packs.Add(new PackCardViewModel(pack));
        PackCardsItemsControl.ItemsSource = PacksVm.Packs;
    }
    private void PacksScrollViewer_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (sender is not ScrollViewer sv || e.Delta.Y == 0) return;
        sv.Offset = sv.Offset.WithX(Math.Clamp(sv.Offset.X - e.Delta.Y * 120, 0, Math.Max(0, sv.Extent.Width - sv.Viewport.Width)));
        e.Handled = true;
    }
    internal async Task RefreshPacksAsync()
    {
        try
        {
            var svc = PackService.Current;
            var packs = svc != null ? await svc.GetAvailablePacksAsync() : PackService.CreateBuiltInPacks();
            if (VisualRoot == null) return;
            ReplacePacks(packs);
            PacksScrollViewer?.InvalidateMeasure();
            PacksScrollViewer?.UpdateLayout();
            BindPackService(svc);
        }
        catch (Exception ex) { Log.Warning(ex, "Failed to refresh packs"); }
    }
    private void BindPackService(PackService? svc)
    {
        if (ReferenceEquals(_packService, svc)) return;
        TogglePackEvents(_packService, false);
        TogglePackEvents(_packService = svc, true);
    }
    private void TogglePackEvents(PackService? svc, bool on)
    {
        if (svc == null) return;
        if (on) { svc.PackDownloadProgress += OnPackDownloadProgress; svc.PackDownloadCompleted += OnPackDownloadCompleted; svc.AuthenticationRequired += OnPackAuthenticationRequired; svc.RateLimitExceeded += OnPackRateLimitExceeded; }
        else { svc.PackDownloadProgress -= OnPackDownloadProgress; svc.PackDownloadCompleted -= OnPackDownloadCompleted; svc.AuthenticationRequired -= OnPackAuthenticationRequired; svc.RateLimitExceeded -= OnPackRateLimitExceeded; }
    }
    private void OnPackDownloadProgress(object? sender, (ContentPack Pack, int Progress) e) => RunOnUi(() => e.Pack.DownloadProgress = e.Progress);
    private void OnPackDownloadCompleted(object? sender, ContentPack pack) => Dispatcher.UIThread.Post(async () =>
    {
        if (VisualRoot == null) return;
        try { pack.IsDownloaded = true; pack.IsDownloading = false; RefreshAssetTree(); await RefreshPacksAsync(); }
        catch (Exception ex) { Log.Warning(ex, "Pack download completion refresh failed"); }
    });
    private void OnPackAuthenticationRequired(object? sender, string message) => RunOnUi(() => { if (VisualRoot == null) return; _ = !string.IsNullOrEmpty(CoreAccount.UnifiedUserId)
        ? Inform(Loc.Get("title_authentication_required"), message)
        : Inform(Loc.Get("title_login_required"), Loc.GetF("msg_0_n_nplease_log_in_from_the_settings_tab", message)); });
    private void OnPackRateLimitExceeded(object? sender, (ContentPack Pack, string Message, DateTime ResetTime) e) => RunOnUi(() =>
    {
        if (VisualRoot == null) return;
        e.Pack.IsDownloading = false;
        var left = e.ResetTime - DateTime.UtcNow;
        var wait = left.TotalHours > 1 ? Loc.GetF("label_0_hours", (int)left.TotalHours) : Loc.GetF("label_0_minutes", (int)left.TotalMinutes);
        _ = Inform(Loc.Get("title_download_limit_reached"), Loc.GetF("msg_download_limit_reached_0_1", e.Message, wait));
    });
    private void BtnRefreshPacks_Click(object? sender, RoutedEventArgs e) => _ = RefreshPacksAsync();
    private async void BtnCreatorDiscord_Click(object? sender, RoutedEventArgs e)
    {
        try { await Platform.ExternalOpener.OpenAsync(TopLevel.GetTopLevel(this), DiscordLinks.Invite); }
        catch (Exception ex) { Log.Warning(ex, "Failed to open Discord link"); }
    }
    private async void BtnDeleteDownloadedPacks_Click(object? sender, RoutedEventArgs e)
    {
        var installed = S.InstalledPackIds;
        if (installed == null || installed.Count == 0) { await Inform(Loc.Get("title_delete_downloaded_packs"), Loc.Get("msg_no_downloaded_packs_to_delete")); return; }
        if (!await Confirm(Loc.Get("title_delete_downloaded_packs"), Loc.GetF("msg_delete_downloaded_packs_confirm_0", installed.Count))) return;
        var store = ContentPackStore.Current;
        foreach (var id in installed.ToList()) store?.UninstallPack(id);
        foreach (var c in PacksVm.Packs) { c.Pack.IsDownloaded = store?.IsPackInstalled(c.Pack.Id) ?? false; c.Pack.IsActive = store?.IsPackActive(c.Pack.Id) ?? false; }
        ReloadAfterPackChange();
        await Inform(Loc.Get("btn_done"), Loc.Get("msg_all_downloaded_packs_have_been_deleted_nyour"));
    }
    private async void BtnPackDownload_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: PackCardViewModel card }) return;
        var pack = card.Pack;
        if (pack.IsDownloaded)
        {
            var size = pack.SizeBytes > 0 ? $"{pack.SizeBytes / (1024.0 * 1024 * 1024):F1} GB" : "";
            if (!await Confirm(Loc.Get("title_uninstall_content_pack"), Loc.GetF("msg_uninstall_content_pack", pack.Name, size))) return;
            try
            {
                ContentPackStore.Current?.UninstallPack(pack.Id);
                pack.IsDownloaded = false;
                pack.IsActive = false;
                ReloadAfterPackChange();
                await Inform(Loc.Get("title_uninstalled"), Loc.GetF("msg_0_has_been_uninstalled", pack.Name));
            }
            catch (Exception ex) { Log.Error(ex, "Failed to uninstall pack: {Name}", pack.Name); await Inform(Loc.Get("title_error"), Loc.GetF("msg_failed_to_uninstall_pack_0", ex.Message)); }
            return;
        }
        if (pack.IsExternal)
        {
            try
            {
                var url = pack.ExternalUrl ?? await PackService.Current!.GetExternalPackDownloadUrlAsync(pack.Id);
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
                    await Platform.ExternalOpener.OpenAsync(TopLevel.GetTopLevel(this), url);
            }
            catch (Exception ex) { Log.Error(ex, "Failed to get external pack URL for {PackId}", pack.Id); await Inform(Loc.Get("title_error"), Loc.GetF("msg_failed_to_get_download_link_0", ex.Message)); }
            return;
        }
        var installSize = pack.SizeBytes > 0 ? $" ({pack.SizeBytes / (1024.0 * 1024):F0} MB)" : "";
        if (!await Confirm(Loc.Get("title_install_content_pack"), Loc.GetF("msg_install_content_pack", pack.Name, installSize))) return;
        pack.IsDownloading = true;
        try
        {
            await PackService.Current!.InstallPackAsync(pack, new Progress<int>(p => pack.DownloadProgress = p));
            ContentPackStore.Current?.ActivatePack(pack.Id);
            pack.IsActive = true;
            ReloadAfterPackChange();
            await Inform(Loc.Get("title_success"), Loc.GetF("msg_0_installed_successfully", pack.Name));
        }
        catch (UnauthorizedAccessException) { Log.Debug("Pack install cancelled, authentication required"); }
        catch (PackRateLimitException) { Log.Debug("Pack install cancelled, rate limit exceeded"); }
        catch (Exception ex) { Log.Error(ex, "Failed to install pack: {Name}", pack.Name); await Inform(Loc.Get("title_error"), Loc.GetF("msg_installation_failed_0", ex.Message)); }
        finally { pack.IsDownloading = false; pack.DownloadProgress = 0; }
    }
    private async void BtnPackActivate_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: PackCardViewModel card } || !card.Pack.IsDownloaded) return;
        var pack = card.Pack;
        try
        {
            if (pack.IsActive) { ContentPackStore.Current?.DeactivatePack(pack.Id); pack.IsActive = false; }
            else { ContentPackStore.Current?.ActivatePack(pack.Id); pack.IsActive = true; }
            ReloadAfterPackChange();
        }
        catch (Exception ex) { Log.Error(ex, "Failed to toggle pack activation: {Name}", pack.Name); await Inform(Loc.Get("title_error"), Loc.GetF("msg_failed_to_update_pack_0", ex.Message)); }
    }
}
