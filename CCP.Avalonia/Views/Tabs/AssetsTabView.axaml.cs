using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Content;
using ConditioningControlPanel.Services.Packs;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Tabs
{
    /// <summary>
    /// PORTED from ConditioningControlPanel/Views/Tabs/AssetsTabView.xaml.cs and the asset-browser,
    /// preset and FX halves of MainWindow/MainWindow.Assets.cs + MainWindow.AssetsFx.cs. The WPF
    /// code-behind forwards every handler to MainWindow; here the tab owns them, and the shell calls
    /// <see cref="OnTabShown"/> where WPF's ShowTab("assets") ran RefreshAssetTree +
    /// InitializeAssetPresets (MainWindow.TabNavigation.cs:433-438).
    ///
    /// The remote media picker is ported in AssetsTabView.MediaPicker.cs.
    ///
    /// ponytail: not on this head yet - pack cards (the section is hidden in WPF too), BtnCreatorDiscord /
    /// PacksScrollViewer wheel-to-pan. Pack-card hover FX is wired on the existing dormant template.
    /// </summary>
    public partial class AssetsTabView : UserControl
    {
        // MainWindow.Assets.cs:635 (tree/thumbnail scan) and :1985 (the narrower count lists).
        internal static readonly string[] MediaExtensions = { ".png", ".jpg", ".jpeg", ".jpe", ".jfif", ".gif", ".webp", ".bmp", ".tif", ".tiff", ".heic", ".avif", ".mp4", ".avi", ".mkv", ".mov", ".wmv", ".webm" };
        private static readonly string[] CountImageExtensions = { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp" };
        private static readonly string[] CountVideoExtensions = { ".mp4", ".avi", ".mkv", ".mov", ".wmv", ".webm" };

        private readonly ObservableCollection<AssetTreeItem> _assetTree = new();
        private readonly List<AssetThumbnailViewModel> _currentFolderFiles = new();
        private readonly SemaphoreSlim _thumbGate = new(4);
        private static readonly ConditionalWeakTable<AssetTreeItem, CachedFolderCounts> s_cachedCounts = new();
        private AssetTreeItem? _selectedFolder;
        private bool _isLoadingPreset;
        private int _thumbGeneration;
        private long _coverGeneration;
        private int _mediaLogSeenCount;
        private CancellationTokenSource? _mediaLogPulse;
        private CancellationTokenSource? _scanCts;
        private long _scanGeneration;
        private long _selectionEpoch;
        private bool _closed;
        private bool _isTabVisible = true;
        private TopLevel? _hookedTopLevel;
        private string? _lastScannedAssetsPath;
        private DiskInventory? _cachedInventory;
        private IReadOnlyList<PackInventoryEntry> _cachedPacks = Array.Empty<PackInventoryEntry>();

        /// <summary>Every thumbnail decode started by the last folder load (tests await it).</summary>
        internal Task ThumbnailLoads { get; private set; } = Task.CompletedTask;
        /// <summary>The active background library scan (tests await it).</summary>
        internal Task AssetScan { get; private set; } = Task.CompletedTask;
        internal Func<string, Task<Bitmap?>> LoadVideoThumbnail = Platform.VideoThumbnail.LoadForAssetsAsync;
        internal bool MediaLogPulsing => _mediaLogPulse is { IsCancellationRequested: false };
        internal IReadOnlyList<AssetTreeItem> AssetTree => _assetTree;
        internal IReadOnlyList<AssetThumbnailViewModel> CurrentFolderFiles => _currentFolderFiles;
        internal bool IsScanCancelled => _scanCts == null || _scanCts.IsCancellationRequested;

        // The WPF MessageBox / input-window calls, as seams: (title, prompt, default) -> text or null;
        // (title, message) -> yes; (title, message) -> shown.
        internal Func<string, string, string, Task<string?>> AskText;
        internal Func<string, string, MessageIcon, Task<bool>> Confirm;   // WPF MessageBoxButton.YesNo + its icon
        internal Func<string, string, MessageIcon, Task<bool>> ConfirmDelete;   // the same, guarded: No is the default
        internal Func<string, string, MessageIcon, Task> Inform;   // WPF MessageBoxButton.OK + its icon

        public AssetsTabView()
        {
            // InitializeComponent, not AvaloniaXamlLoader.Load: Load leaves every generated x:Name
            // field null (CLAUDE.md trap 7).
            InitializeComponent();
            DataContext = new AssetsTabViewModel();
            InitializeWall();   // AssetsTabView.Wall.cs
            // WPF MainWindow.Assets.cs:1560-1631: its own small accent window, not the generic InputDialog
            // (the prompt is that window's fixed English line, so the prompt argument is not shown).
            AskText = async (title, _, def) =>
            {
                var dlg = new AssetPresetNameDialog(title, def);
                return await dlg.ShowDialogSafe<bool?>(TopLevel.GetTopLevel(this) as Window) == true ? dlg.ResultText : null;
            };
            Confirm = (title, msg, icon) => MessageDialog.AskYesNoAsync((TopLevel.GetTopLevel(this) as Window)!, title, msg, icon);
            ConfirmDelete = (title, msg, icon) => MessageDialog.AskConsentAsync(TopLevel.GetTopLevel(this) as Window, title, msg, icon);
            Inform = (title, msg, icon) => MessageDialog.ShowAsync((TopLevel.GetTopLevel(this) as Window)!, title, msg, icon);
            IsVisibleChanged(this);
            InitializePackCardFx();
            AttachedToVisualTree += OnAttachedToVisualTree;
            DetachedFromVisualTree += OnDetachedFromVisualTree;
            Unloaded += (_, _) =>
            {
                StopPackPreviews();
                CancelBackgroundWork(closing: false);
            };
            BtnPickAssetsFolder.Click += BtnPickAssetsFolder_Click;
            InitializeRemoteMediaPicker();   // AssetsTabView.MediaPicker.cs; re-syncs on every show
        }

        private static void IsVisibleChanged(AssetsTabView view)
            => view.PropertyChanged += (_, e) =>
            {
                // MainWindow.AssetsFx.cs:OnAssetsTabVisibilityChanged: hidden stops the motion.
                if (e.Property == IsVisibleProperty)
                {
                    Volatile.Write(ref view._isTabVisible, view.IsVisible);
                    if (!view.IsVisible)
                    {
                        view.StopMediaLogPulse(resetOpacity: true);
                        view.DetachPackCardSheen();
                        view.StopPackPreviewRotation();
                        view.CancelBackgroundWork(closing: false);
                    }
                    else
                    {
                        view.PaintAssetsFolder();
                        view.ResumePackPreviewRotationIfLoaded();
                    }
                }
            };

        private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
        {
            Volatile.Write(ref _isTabVisible, IsVisible);
            HookTopLevelClosed();
        }

        private void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e) => UnhookTopLevelClosed();

        private bool IsTopLevelClosed => _closed || TopLevel.GetTopLevel(this) is { PlatformImpl: null };

        private void HookTopLevelClosed()
        {
            var top = TopLevel.GetTopLevel(this);
            if (top == null) return;
            if (top.PlatformImpl == null)
            {
                _closed = true;
                UnhookTopLevelClosed();
                CancelBackgroundWork(closing: true);
                return;
            }
            if (ReferenceEquals(_hookedTopLevel, top)) return;
            UnhookTopLevelClosed();
            _hookedTopLevel = top;
            _hookedTopLevel.Closed += OnTopLevelClosed;
        }

        private void UnhookTopLevelClosed()
        {
            if (_hookedTopLevel == null) return;
            _hookedTopLevel.Closed -= OnTopLevelClosed;
            _hookedTopLevel = null;
        }

        private void OnTopLevelClosed(object? sender, EventArgs e)
        {
            _closed = true;
            UnhookTopLevelClosed();
            StopPackPreviews();
            StopMediaLogPulse(resetOpacity: false);
            CancelBackgroundWork(closing: true);
        }

        private void CancelBackgroundWork(bool closing)
        {
            CancelAssetScan();
            CancelWallWork(closing);
        }

        private void CancelAssetScan()
        {
            Interlocked.Increment(ref _scanGeneration);
            var prev = _scanCts;
            _scanCts = null;
            if (prev == null) return;
            try { prev.Cancel(); } catch { }
            prev.Dispose();
        }

        // ---- LIBRARY > FOLDERS (WPF AssetsTabView.xaml.cs:25-68, nav rework 7e50c9381) ----------

        internal bool IsFoldersZoneFocused { get; private set; }

        /// <summary>Visually distinguishes Library > Folders from Library > Assets on the shared page.</summary>
        internal void SetZoneFocus(string? zone)
        {
            bool focused = string.Equals((zone ?? "").Trim(), "folders", StringComparison.OrdinalIgnoreCase);
            IsFoldersZoneFocused = focused;
            ZoneFolders.Classes.Set("folders-focused", focused);
            AssetBrowserSection.Classes.Set("folders-focused", focused);
        }

        /// <summary>"folders": paints the current folder, highlights the folders chip and browser section,
        /// brings them into view after layout, focuses the first folder card, and glows the chip and preset picker
        /// once (NavGlow gates motion). "assets" clears the folders highlight.</summary>
        internal void ScrollToZone(string zone)
        {
            var trimmed = (zone ?? "").Trim();
            if (string.Equals(trimmed, "assets", StringComparison.OrdinalIgnoreCase))
            {
                SetZoneFocus(null);
                return;
            }
            if (!string.Equals(trimmed, "folders", StringComparison.OrdinalIgnoreCase)) return;
            SetZoneFocus("folders");
            PaintAssetsFolder();
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    TopLevel.GetTopLevel(this)?.UpdateLayout();
                    AssetBrowserSection.BringIntoView();
                    ZoneFolders.BringIntoView();
                    var sage = Views.Controls.NavStripRules.Accent(Services.UI.NavSections.Library);
                    NavGlow.Once(ZoneFolders, sage, why: "library.folders");
                    NavGlow.Once(CmbAssetPresets, sage, why: "library.presets");
                    FolderWall.FocusItem(0);
                }
                catch (Exception ex) { Log.Debug("Assets ScrollToZone: {E}", ex.Message); }
            }, DispatcherPriority.Loaded);
        }

        /// <summary>The folder the app reads today, as one line; the full path is the tooltip.</summary>
        internal void PaintAssetsFolder()
        {
            var path = CorePaths.EffectiveAssets ?? "";
            TxtAssetsFolderPath.Text = path;
            ToolTip.SetTip(TxtAssetsFolderPath, string.IsNullOrEmpty(path) ? null : path);
        }

        private async void BtnPickAssetsFolder_Click(object? sender, RoutedEventArgs e)
        {
            BtnPickAssetsFolder.IsEnabled = false;
            try
            {
                if (TopLevel.GetTopLevel(this) is Windows.MainShellWindow mw) await mw.RequestPickAssetsFolder();
                PaintAssetsFolder();
            }
            catch (Exception ex) { Log.Debug("BtnPickAssetsFolder: {E}", ex.Message); }
            finally { BtnPickAssetsFolder.IsEnabled = true; }
        }

        /// <summary>WPF ShowTab("assets"): RefreshAssetTree, InitializeAssetPresets, then the
        /// AssetsFx entrance (the Media Log pulse when entries arrived since it was last opened).</summary>
        internal void OnTabShown()
        {
            RefreshAssetTree();
            InitializeAssetPresets();
            PulseMediaLogIfUnseen();
        }

        private static AppSettings S => CoreSettings.Current;
        private static string Rel(string file) => Rel(CorePaths.EffectiveAssets, file);
        private static string Rel(string assetsPath, string file) => Path.GetRelativePath(assetsPath, file).Replace('\\', '/');
        private static bool IsMedia(string f) => MediaExtensions.Contains(Path.GetExtension(f).ToLowerInvariant());

        private static List<string> MediaFiles(string dir)
        {
            try { return Directory.GetFiles(dir).Where(IsMedia).ToList(); }
            catch (Exception ex) when (ex is DirectoryNotFoundException or UnauthorizedAccessException or IOException) { return new List<string>(); }
        }

        // ---- Tree (MainWindow.Assets.cs:461-772) -------------------------------------------

        private sealed class CachedFolderCounts
        {
            public int AllImages;
            public int AllVideos;
            public int CheckedImages;
            public int CheckedVideos;
            public string[] RelativeMediaPaths = Array.Empty<string>();
            public int[] FileKind = Array.Empty<int>(); // 0 = media-only, 1 = count-image, 2 = count-video
        }

        private sealed record ScannedFile(string RelativePath, int Kind);

        private sealed record ScannedFolder(
            string FullPath,
            string Name,
            List<ScannedFile> Files,
            List<ScannedFolder> Children);

        private sealed record DiskInventory(
            string AssetsPath,
            ScannedFolder? ImagesRoot,
            ScannedFolder? VideosRoot,
            List<string> AllRelativePaths);

        private sealed record PackInventoryEntry(string PackId, string DisplayName, List<PackFileEntry> Files);

        private sealed record PresetScanResult(string Id, List<string> AddedDisabledPaths, int Images, int Videos);

        private sealed record ScanOutput(
            DiskInventory Inventory,
            List<PackInventoryEntry> Packs,
            List<AssetTreeItem> Nodes,
            List<string> ExpandedActivePaths,
            int AllImages,
            int AllVideos,
            List<PresetScanResult> Presets);

        internal void RefreshAssetTree()
        {
            if (IsTopLevelClosed) return;
            HookTopLevelClosed();
            if (_closed) return;

            // :467 one-time heal for extensionless media; the tree it just built predates the renames.
            AssetExtensionRepair.RunOnceInBackground(_ => Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    // WPF MainWindow.Assets.cs:477: a tab torn down before the repair finished is left alone.
                    if (!IsLoaded || VisualRoot == null || IsTopLevelClosed) return;
                    // WPF reloaded Flash/Video/BubbleCount here: the dealt queues predate the renames.
                    InvalidateAssetPoolsAfterSelectionChange();
                    RefreshAssetTree();
                }
                catch (Exception ex) { Log.Warning("AssetExtensionRepair: post-repair refresh failed: {Error}", ex.Message); }
            }));

            var assetsPath = CorePaths.EffectiveAssets;
            if (!string.Equals(_lastScannedAssetsPath, assetsPath, StringComparison.Ordinal))
            {
                _cachedInventory = null;
                _cachedPacks = Array.Empty<PackInventoryEntry>();
                _assetTree.Clear();
                ClearFiles();
            }
            else if (_cachedInventory != null && _assetTree.Count > 0)
            {
                // Paint prior cached tree/counts immediately on the UI thread while the fresh background scan runs.
                if (AssetFolderExclusion.Expand(S.DisabledAssetPaths, S.DisabledAssetFolders, _cachedInventory.AllRelativePaths) > 0)
                    InvalidateAssetPoolsAfterSelectionChange();
                ApplySelectionToCachedNodes(_assetTree, S.DisabledAssetPaths);
                UpdateAssetCounts();
                RepaintCards();
                RefreshThumbnailCheckboxes();
            }

            CancelAssetScan();
            var cts = new CancellationTokenSource();
            _scanCts = cts;
            long gen = Volatile.Read(ref _scanGeneration);
            long selectionEpoch = _selectionEpoch;

            var disabledSnapshot = new HashSet<string>(S.DisabledAssetPaths, StringComparer.OrdinalIgnoreCase);
            var disabledFoldersSnapshot = S.DisabledAssetFolders.ToArray();
            var packStore = ContentPackStore.Current;
            var builtInPacks = ContentPackService.Current?.GetBuiltInPacks();
            var presetSnapshots = S.AssetPresets
                .Where(p => !p.IsDefault)
                .Select(p => (
                    p.Id,
                    DisabledPaths: new HashSet<string>(p.DisabledAssetPaths ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase),
                    DisabledFolders: (p.DisabledAssetFolders ?? new HashSet<string>()).ToArray()))
                .ToList();

            AssetScan = RunAssetScanAsync(
                assetsPath,
                disabledSnapshot,
                disabledFoldersSnapshot,
                packStore,
                builtInPacks,
                presetSnapshots,
                selectionEpoch,
                cts.Token,
                gen);
        }

        private async Task RunAssetScanAsync(
            string assetsPath,
            HashSet<string> disabledSnapshot,
            string[] disabledFoldersSnapshot,
            ContentPackStore? packStore,
            IReadOnlyList<ContentPack>? builtInPacks,
            List<(string Id, HashSet<string> DisabledPaths, string[] DisabledFolders)> presetSnapshots,
            long selectionEpoch,
            CancellationToken ct,
            long gen)
        {
            try
            {
                var output = await Task.Run(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    var inventory = BuildDiskInventory(assetsPath, ct);

                    var expandedActive = new List<string>();
                    if (disabledFoldersSnapshot.Length > 0)
                    {
                        foreach (var rel in inventory.AllRelativePaths)
                        {
                            var norm = AssetFolderExclusion.Norm(rel);
                            if (AssetFolderExclusion.IsUnderAny(norm, disabledFoldersSnapshot) && disabledSnapshot.Add(norm))
                                expandedActive.Add(norm);
                        }
                    }

                    var packs = new List<PackInventoryEntry>();
                    if (packStore != null)
                    {
                        foreach (var id in packStore.GetActivePackIds())
                        {
                            ct.ThrowIfCancellationRequested();
                            var name = builtInPacks?.FirstOrDefault(p => p.Id == id)?.Name ?? id;
                            packs.Add(new PackInventoryEntry(id, name, packStore.GetPackFiles(id)));
                        }
                    }

                    var nodes = new List<AssetTreeItem>();
                    int allImages = 0, allVideos = 0;
                    foreach (var rootFolder in new[] { inventory.ImagesRoot, inventory.VideosRoot })
                    {
                        if (rootFolder == null) continue;
                        var (node, img, vid) = BuildTreeFromScannedFolder(rootFolder, disabledSnapshot);
                        node.IsExpanded = true;
                        nodes.Add(node);
                        allImages += img;
                        allVideos += vid;
                    }

                    if (packs.Count > 0)
                    {
                        var (packRoot, packImages, packVideos) = BuildPackRootNode(packs, disabledSnapshot);
                        if (packRoot != null)
                        {
                            nodes.Add(packRoot);
                            allImages += packImages;
                            allVideos += packVideos;
                        }
                    }

                    var presets = ComputePresetsFromInventory(inventory, packs, presetSnapshots, ct);
                    return new ScanOutput(inventory, packs, nodes, expandedActive, allImages, allVideos, presets);
                }, ct).ConfigureAwait(false);

                if (ct.IsCancellationRequested || gen != Volatile.Read(ref _scanGeneration) || _closed) return;

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (ct.IsCancellationRequested || gen != Volatile.Read(ref _scanGeneration) || IsTopLevelClosed) return;

                    var openFolder = _selectedFolder;
                    var openPath = openFolder?.FullPath;

                    var expandedCount = 0;
                    if (_selectionEpoch != selectionEpoch)
                    {
                        expandedCount += AssetFolderExclusion.Expand(S.DisabledAssetPaths, S.DisabledAssetFolders, output.Inventory.AllRelativePaths);
                        ApplySelectionToCachedNodes(output.Nodes, S.DisabledAssetPaths);
                    }
                    else
                    {
                        foreach (var path in output.ExpandedActivePaths)
                            if (S.DisabledAssetPaths.Add(path)) expandedCount++;
                    }
                    if (expandedCount > 0) InvalidateAssetPoolsAfterSelectionChange();

                    _cachedInventory = output.Inventory;
                    _cachedPacks = output.Packs;
                    _lastScannedAssetsPath = output.Inventory.AssetsPath;

                    _assetTree.Clear();
                    foreach (var node in output.Nodes) _assetTree.Add(node);

                    var presets = S.AssetPresets;
                    if (!presets.Any(p => p.IsDefault)) presets.Insert(0, AssetPreset.CreateDefault());
                    if (presets.FirstOrDefault(p => p.IsDefault) is { } def)
                    {
                        def.EnabledImageCount = output.AllImages;
                        def.EnabledVideoCount = output.AllVideos;
                    }
                    foreach (var pr in output.Presets)
                    {
                        var target = presets.FirstOrDefault(p => p.Id == pr.Id);
                        if (target == null) continue;
                        if (pr.AddedDisabledPaths.Count > 0)
                        {
                            target.DisabledAssetPaths ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            foreach (var path in pr.AddedDisabledPaths) target.DisabledAssetPaths.Add(path);
                        }
                        if (target.EnabledImageCount != pr.Images) target.EnabledImageCount = pr.Images;
                        if (target.EnabledVideoCount != pr.Videos) target.EnabledVideoCount = pr.Videos;
                    }
                    RefreshAssetPresetsComboBox();

                    UpdateAssetCounts();
                    AssetTreeItem? reopen = null;
                    if (openFolder is { IsPackFolder: true })
                        reopen = Everything(_assetTree).FirstOrDefault(n => n.IsPackFolder && KeyOf(n) == KeyOf(openFolder));
                    else if (!string.IsNullOrEmpty(openPath)) reopen = Find(_assetTree, openPath);
                    if (reopen != null) SelectFolder(reopen);
                    else GoHome();

                    if (IsFoldersZoneFocused && IsLoaded && IsVisible && !IsTopLevelClosed)
                    {
                        TopLevel.GetTopLevel(this)?.UpdateLayout();
                        FolderWall.FocusItem(0);
                    }
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log.Warning("Asset scan failed: {Error}", ex.Message); }
        }

        private static DiskInventory BuildDiskInventory(string assetsPath, CancellationToken ct)
        {
            var allRelPaths = new List<string>();
            ScannedFolder? ScanDir(string dir, string name)
            {
                ct.ThrowIfCancellationRequested();
                var files = new List<ScannedFile>();
                foreach (var file in MediaFiles(dir))
                {
                    var rel = Rel(assetsPath, file);
                    var ext = Path.GetExtension(file).ToLowerInvariant();
                    var kind = CountImageExtensions.Contains(ext) ? 1 : CountVideoExtensions.Contains(ext) ? 2 : 0;
                    files.Add(new ScannedFile(rel, kind));
                    allRelPaths.Add(rel);
                }

                string[] subDirs;
                try { subDirs = Directory.GetDirectories(dir); }
                catch (Exception ex) when (ex is DirectoryNotFoundException or UnauthorizedAccessException or IOException) { subDirs = Array.Empty<string>(); }
                // Windows lists folders by name; Linux gives them in the disk's own order.
                Array.Sort(subDirs, StringComparer.OrdinalIgnoreCase);

                var children = new List<ScannedFolder>(subDirs.Length);
                foreach (var sub in subDirs)
                    if (ScanDir(sub, Path.GetFileName(sub)) is { } child) children.Add(child);

                return new ScannedFolder(dir, name, files, children);
            }

            ScannedFolder? imagesRoot = null, videosRoot = null;
            var imgDir = Path.Combine(assetsPath, "images");
            if (Directory.Exists(imgDir)) imagesRoot = ScanDir(imgDir, "images");
            var vidDir = Path.Combine(assetsPath, "videos");
            if (Directory.Exists(vidDir)) videosRoot = ScanDir(vidDir, "videos");
            return new DiskInventory(assetsPath, imagesRoot, videosRoot, allRelPaths);
        }

        private static (AssetTreeItem Node, int AllImages, int AllVideos) BuildTreeFromScannedFolder(
            ScannedFolder folder,
            HashSet<string> disabledPaths)
        {
            var node = new AssetTreeItem { Name = folder.Name, FullPath = folder.FullPath, IsChecked = true };
            var rels = new string[folder.Files.Count];
            var kinds = new int[folder.Files.Count];
            int allImg = 0, allVid = 0, chkImg = 0, chkVid = 0, chkFiles = 0;

            for (int i = 0; i < folder.Files.Count; i++)
            {
                var f = folder.Files[i];
                rels[i] = f.RelativePath;
                kinds[i] = f.Kind;
                bool enabled = !disabledPaths.Contains(f.RelativePath);
                if (enabled) chkFiles++;
                if (f.Kind == 1) { allImg++; if (enabled) chkImg++; }
                else if (f.Kind == 2) { allVid++; if (enabled) chkVid++; }
            }

            node.FileCount = folder.Files.Count;
            node.CheckedFileCount = chkFiles;
            s_cachedCounts.AddOrUpdate(node, new CachedFolderCounts
            {
                AllImages = allImg,
                AllVideos = allVid,
                CheckedImages = chkImg,
                CheckedVideos = chkVid,
                RelativeMediaPaths = rels,
                FileKind = kinds,
            });

            int totalImg = allImg, totalVid = allVid;
            foreach (var childFolder in folder.Children)
            {
                var (childNode, ci, cv) = BuildTreeFromScannedFolder(childFolder, disabledPaths);
                childNode.Parent = node;
                node.Children.Add(childNode);
                totalImg += ci;
                totalVid += cv;
            }
            node.UpdateCheckState();
            return (node, totalImg, totalVid);
        }

        private static (AssetTreeItem? Root, int AllImages, int AllVideos) BuildPackRootNode(
            IReadOnlyList<PackInventoryEntry> packs,
            HashSet<string> disabledPaths)
        {
            var root = new AssetTreeItem { Name = "Content Packs", IsPackFolder = true, IsExpanded = true };
            int allImg = 0, allVid = 0;
            foreach (var pack in packs)
            {
                var node = AssetPackTree.Build(pack.PackId, pack.DisplayName, pack.Files, disabledPaths);
                if (node == null) continue;
                node.Parent = root;
                root.Children.Add(node);
                foreach (var leaf in node.Children)
                {
                    var type = leaf.PackFileType;
                    var isImg = type == ContentPackStore.ImageType;
                    var typed = pack.Files.Where(f => f.FileType == type).ToList();
                    var keys = typed.Select(f => ContentPackStore.SelectionKey(pack.PackId, f)).ToArray();
                    var kinds = Enumerable.Repeat(isImg ? 1 : 2, keys.Length).ToArray();
                    var counts = new CachedFolderCounts
                    {
                        AllImages = isImg ? leaf.FileCount : 0,
                        AllVideos = isImg ? 0 : leaf.FileCount,
                        CheckedImages = isImg ? leaf.CheckedFileCount : 0,
                        CheckedVideos = isImg ? 0 : leaf.CheckedFileCount,
                        RelativeMediaPaths = keys,
                        FileKind = kinds,
                    };
                    s_cachedCounts.AddOrUpdate(leaf, counts);
                    if (isImg) allImg += leaf.FileCount;
                    else allVid += leaf.FileCount;
                }
            }
            if (root.Children.Count == 0) return (null, 0, 0);
            root.FileCount = root.Children.Sum(n => n.FileCount);
            root.CheckedFileCount = root.Children.Sum(n => n.GetTotalCheckedFileCount());
            root.IsChecked = root.CheckedFileCount > 0;
            return (root, allImg, allVid);
        }

        private static List<PresetScanResult> ComputePresetsFromInventory(
            DiskInventory inventory,
            IReadOnlyList<PackInventoryEntry> packs,
            List<(string Id, HashSet<string> DisabledPaths, string[] DisabledFolders)> presetSnapshots,
            CancellationToken ct)
        {
            var results = new List<PresetScanResult>(presetSnapshots.Count);
            foreach (var preset in presetSnapshots)
            {
                ct.ThrowIfCancellationRequested();
                var added = new List<string>();
                if (preset.DisabledFolders.Length > 0)
                {
                    foreach (var rel in inventory.AllRelativePaths)
                    {
                        var norm = AssetFolderExclusion.Norm(rel);
                        if (AssetFolderExclusion.IsUnderAny(norm, preset.DisabledFolders) && preset.DisabledPaths.Add(norm))
                            added.Add(norm);
                    }
                }

                int images = 0, videos = 0;
                CountScannedFolder(inventory.ImagesRoot, preset.DisabledPaths, ref images, ref videos);
                CountScannedFolder(inventory.VideosRoot, preset.DisabledPaths, ref images, ref videos);
                foreach (var pack in packs)
                {
                    foreach (var file in pack.Files)
                    {
                        if (preset.DisabledPaths.Contains(ContentPackStore.SelectionKey(pack.PackId, file))) continue;
                        if (file.FileType == ContentPackStore.ImageType) images++;
                        else if (file.FileType == ContentPackStore.VideoType) videos++;
                    }
                }
                results.Add(new PresetScanResult(preset.Id, added, images, videos));
            }
            return results;
        }

        private static void CountScannedFolder(ScannedFolder? folder, HashSet<string> disabledPaths, ref int images, ref int videos)
        {
            if (folder == null) return;
            foreach (var f in folder.Files)
            {
                if (disabledPaths.Contains(f.RelativePath)) continue;
                if (f.Kind == 1) images++;
                else if (f.Kind == 2) videos++;
            }
            foreach (var child in folder.Children) CountScannedFolder(child, disabledPaths, ref images, ref videos);
        }

        private static void ApplySelectionToCachedNodes(IEnumerable<AssetTreeItem> nodes, ISet<string> disabledPaths)
        {
            foreach (var node in nodes)
            {
                if (s_cachedCounts.TryGetValue(node, out var counts))
                {
                    int chkFiles = 0, chkImg = 0, chkVid = 0;
                    for (int i = 0; i < counts.RelativeMediaPaths.Length; i++)
                    {
                        if (disabledPaths.Contains(counts.RelativeMediaPaths[i])) continue;
                        chkFiles++;
                        if (counts.FileKind[i] == 1) chkImg++;
                        else if (counts.FileKind[i] == 2) chkVid++;
                    }
                    node.CheckedFileCount = chkFiles;
                    counts.CheckedImages = chkImg;
                    counts.CheckedVideos = chkVid;
                }
                ApplySelectionToCachedNodes(node.Children, disabledPaths);
                if (node.IsPackRoot)
                {
                    node.CheckedFileCount = node.Children.Sum(c => c.GetTotalCheckedFileCount());
                    node.IsChecked = node.CheckedFileCount > 0;
                }
                else if (node.IsPackFolder && node.PackFileType == null)
                {
                    node.IsChecked = node.Children.Any(c => c.IsChecked);
                }
                else
                {
                    node.UpdateCheckState();
                }
            }
        }

        private static AssetTreeItem? Find(IEnumerable<AssetTreeItem> nodes, string path)
        {
            foreach (var n in nodes)
            {
                if (string.Equals(n.FullPath, path, StringComparison.Ordinal)) return n;
                if (Find(n.Children, path) is { } hit) return hit;
            }
            return null;
        }

        /// <summary>Shows a folder: its folders as cards, then its own pictures and videos.</summary>
        internal void SelectFolder(AssetTreeItem folder)
        {
            _selectedFolder = folder;
            ClearFiles();
            ShowEmpty(null);
            if (!TrySelectPackFolder(folder) && !string.IsNullOrEmpty(folder.FullPath)) LoadFolderThumbnails(folder.FullPath);
            RecalculateFolderCheckState(folder);
            if (folder.Children.Count > 0) ShowEmpty(null);   // its folders are there to see
            ShowPlace();
        }

        private static void RecalculateFolderCheckState(AssetTreeItem folder)
        {
            if (s_cachedCounts.TryGetValue(folder, out var counts))
            {
                int chkFiles = 0, chkImg = 0, chkVid = 0;
                for (int i = 0; i < counts.RelativeMediaPaths.Length; i++)
                {
                    if (S.DisabledAssetPaths.Contains(counts.RelativeMediaPaths[i])) continue;
                    chkFiles++;
                    if (counts.FileKind[i] == 1) chkImg++;
                    else if (counts.FileKind[i] == 2) chkVid++;
                }
                folder.CheckedFileCount = chkFiles;
                counts.CheckedImages = chkImg;
                counts.CheckedVideos = chkVid;
            }
            else if (IsPackLeaf(folder))
            {
                var files = ContentPackStore.Current?.GetPackFiles(folder.PackId!, folder.PackFileType) ?? new List<PackFileEntry>();
                folder.CheckedFileCount = files.Count(f => !S.DisabledAssetPaths.Contains(ContentPackStore.SelectionKey(folder.PackId!, f)));
            }
            else if (!string.IsNullOrEmpty(folder.FullPath) && Directory.Exists(folder.FullPath))
                folder.CheckedFileCount = MediaFiles(folder.FullPath).Count(f => !S.DisabledAssetPaths.Contains(Rel(f)));
            foreach (var child in folder.Children) RecalculateFolderCheckState(child);
            folder.UpdateCheckState();
        }

        private void ShowEmpty(string? key)
        {
            TxtThumbnailsEmpty.IsVisible = key != null;
            if (key != null) TxtThumbnailsEmpty.Text = Loc.Get(key);
        }

        private void LoadFolderThumbnails(string folderPath)
        {
            if (!Directory.Exists(folderPath)) { ShowEmpty("label_folder_does_not_exist"); return; }
            var files = MediaFiles(folderPath).OrderBy(Path.GetFileName).ToList();
            if (files.Count == 0) { ShowEmpty("label_no_media_files_in_this_folder"); return; }
            ShowFiles(files.Select(file =>
            {
                var rel = Rel(file);
                return new AssetThumbnailViewModel(file, rel) { IsChecked = !S.DisabledAssetPaths.Contains(rel) };
            }));
        }

        // ---- Checks (MainWindow.Assets.cs:1018-1404) ---------------------------------------

        /// <summary>A folder's switch: the files in it and in every folder inside it, and whether files added later follow.
        /// Click, not IsCheckedChanged, calls it (AssetsTabView.Wall.cs): only a member's own toggle writes the disabled
        /// set, never a repaint (WPF's re-entrancy flag).</summary>
        internal void SetFolderEnabled(AssetTreeItem folder, bool enabled) => SetFoldersEnabled(new[] { folder }, enabled);

        private void SetFoldersEnabled(IEnumerable<AssetTreeItem> folders, bool enabled)
        {
            _selectionEpoch++;
            foreach (var folder in folders)
            {
                UpdateFolderFilesCheckState(folder, enabled);
                MarkFolderExclusion(folder, enabled);
                folder.SetCheckedRecursive(enabled);
                SetCachedCountsEnabledRecursive(folder, enabled);
                folder.Parent?.UpdateCheckStateFromChildren();
            }
            RefreshThumbnailCheckboxes();
            UpdateAssetCounts();
            RepaintCards();
            InvalidateAssetPoolsAfterSelectionChange();
        }

        private static void SetCachedCountsEnabledRecursive(AssetTreeItem folder, bool enabled)
        {
            if (s_cachedCounts.TryGetValue(folder, out var counts))
            {
                counts.CheckedImages = enabled ? counts.AllImages : 0;
                counts.CheckedVideos = enabled ? counts.AllVideos : 0;
            }
            foreach (var child in folder.Children) SetCachedCountsEnabledRecursive(child, enabled);
        }

        private static void MarkFolderExclusion(AssetTreeItem folder, bool isChecked)
        {
            if (folder.IsPackFolder || string.IsNullOrEmpty(folder.FullPath)) return;
            AssetFolderExclusion.MarkFolder(S.DisabledAssetFolders, Path.GetRelativePath(CorePaths.EffectiveAssets, folder.FullPath), isChecked);
        }

        private static void UpdateFolderFilesCheckState(AssetTreeItem folder, bool isChecked)
        {
            if (s_cachedCounts.TryGetValue(folder, out var counts))
            {
                foreach (var rel in counts.RelativeMediaPaths)
                {
                    if (isChecked) S.DisabledAssetPaths.Remove(rel);
                    else S.DisabledAssetPaths.Add(rel);
                }
            }
            else if (IsPackLeaf(folder))
                foreach (var file in ContentPackStore.Current?.GetPackFiles(folder.PackId!, folder.PackFileType) ?? new List<PackFileEntry>())
                {
                    var key = ContentPackStore.SelectionKey(folder.PackId!, file);
                    if (isChecked) S.DisabledAssetPaths.Remove(key);
                    else S.DisabledAssetPaths.Add(key);
                }
            else if (Directory.Exists(folder.FullPath))
                foreach (var file in MediaFiles(folder.FullPath))
                {
                    if (isChecked) S.DisabledAssetPaths.Remove(Rel(file));
                    else S.DisabledAssetPaths.Add(Rel(file));
                }
            foreach (var child in folder.Children) UpdateFolderFilesCheckState(child, isChecked);
        }

        private void RefreshThumbnailCheckboxes()
        {
            foreach (var item in _currentFolderFiles) item.IsChecked = !S.DisabledAssetPaths.Contains(item.RelativePath);
        }

        private void ThumbnailCheckBox_Click(object? sender, RoutedEventArgs e)
        {
            if (sender is Control { DataContext: AssetThumbnailViewModel file }) UpdateFileCheckState(file);
        }

        /// <summary>WPF ThumbnailItem_Click: double-click previews, single click toggles.</summary>
        private void ThumbnailItem_PointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (sender is not Control { DataContext: AssetThumbnailViewModel file } c) return;
            if (!e.GetCurrentPoint(c).Properties.IsLeftButtonPressed) return;
            if (e.ClickCount == 2) { ToggleFile(file); OpenAssetPreview(file); e.Handled = true; return; }   // the first press had switched it
            ToggleFile(file);
        }

        internal void ToggleFile(AssetThumbnailViewModel file)
        {
            file.IsChecked = !file.IsChecked;
            UpdateFileCheckState(file);
        }

        internal void UpdateFileCheckState(AssetThumbnailViewModel file)
        {
            _selectionEpoch++;
            if (file.IsChecked)
            {
                S.DisabledAssetPaths.Remove(file.RelativePath);
                if (file.PackFile == null) AssetFolderExclusion.FileEnabled(S.DisabledAssetFolders, file.RelativePath);
            }
            else S.DisabledAssetPaths.Add(file.RelativePath);
            InvalidateAssetPoolsAfterSelectionChange();
            if (_selectedFolder != null)
            {
                int checkedCount = 0, checkedImg = 0, checkedVid = 0;
                foreach (var f in _currentFolderFiles)
                {
                    if (!f.IsChecked) continue;
                    checkedCount++;
                    if (f.PackFile != null)
                    {
                        if (f.PackFile.FileType == ContentPackStore.ImageType) checkedImg++;
                        else if (f.PackFile.FileType == ContentPackStore.VideoType) checkedVid++;
                    }
                    else
                    {
                        var ext = Path.GetExtension(f.Name).ToLowerInvariant();
                        if (CountImageExtensions.Contains(ext)) checkedImg++;
                        else if (CountVideoExtensions.Contains(ext)) checkedVid++;
                    }
                }
                _selectedFolder.CheckedFileCount = checkedCount;
                if (s_cachedCounts.TryGetValue(_selectedFolder, out var counts))
                {
                    counts.CheckedImages = checkedImg;
                    counts.CheckedVideos = checkedVid;
                }
                _selectedFolder.UpdateCheckState();
            }
            UpdateAssetCounts();
            RepaintCards();
        }

        private void ThumbnailItem_Preview_Click(object? sender, RoutedEventArgs e)
        {
            if (sender is Control { DataContext: AssetThumbnailViewModel file }) OpenAssetPreview(file);
        }

        private void ThumbnailItem_OpenInExplorer_Click(object? sender, RoutedEventArgs e)
        {
            if (sender is Control { DataContext: AssetThumbnailViewModel file } && file.PackFile == null)
                Platform.ExternalOpener.Reveal(file.FullPath);
        }

        internal Func<Windows.MiniPlayerWindow> CreateAssetPreview = () => new();

        internal void OpenAssetPreview(AssetThumbnailViewModel file)
        {
            string? extracted = null;
            Windows.MiniPlayerWindow? win = null;
            try
            {
                var path = file.PackFile == null ? file.FullPath : file.PackStore?.GetPackFileTempPath(file.PackId!, file.PackFile);
                extracted = file.PackFile != null ? path : null;
                if (!File.Exists(path)) { Log.Warning("File not found for preview: {File}", path); return; }
                win = CreateAssetPreview();
                if (file.PackFile != null) win.Closed += (_, _) => file.PackStore?.DeleteTempFile(path!);
                win.LoadFile(path!);
                if (TopLevel.GetTopLevel(this) is Window owner)
                {
                    // WPF previewWindow.Closed: re-activate the main window, but only while our process
                    // still owns the foreground (never steal it back from another app).
                    var inFront = false;
                    win.Closing += (_, _) => inFront = AppInFront();
                    win.Closed += (_, _) => { if (inFront) owner.Activate(); };
                    win.Show(owner);
                }
                else win.Show();
                LastPreview = win;
                extracted = null; // Closed owns the temporary file after the window is shown.
            }
            catch (Exception ex)
            {
                win?.Close();
                Log.Error(ex, "Failed to open asset preview for {File}", file.Name);
            }
            finally { if (extracted != null) file.PackStore?.DeleteTempFile(extracted); }
        }

        /// <summary>The last preview opened (tests drive it).</summary>
        internal Windows.MiniPlayerWindow? LastPreview { get; private set; }

        /// <summary>WPF GetForegroundWindow + GetWindowThreadProcessId == our pid. Read as the preview closes
        /// (ponytail: WPF reads it after Closed; at Closing the foreground is the same window or another
        /// app's). Off Windows there is no portable foreground query: one of our windows being active
        /// is the same answer. No foreground window at all counts as ours, as in WPF. Tests swap it.</summary>
        internal static Func<bool> AppInFront = () => OperatingSystem.IsWindows()
            ? Platform.EscapeClaim.CcpInFront(noForegroundCounts: true)
            : Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d && d.Windows.Any(w => w.IsActive);

        /// <summary>WPF InvalidateAssetPoolsAfterSelectionChange (MainWindow.Assets.cs:1318, #130). Flash
        /// lists the disk per burst here (FlashOverlay.LoadPictures), so it has no cache to drop; the
        /// mandatory-video and bubble-count schedulers deal from a queue refilled only when empty, so
        /// it is dropped or an unticked clip keeps playing. DisabledAssetPaths is mutated in place, so
        /// nothing autosaves: the explicit (debounced) save keeps the toggle across a restart.</summary>
        internal static void InvalidateAssetPoolsAfterSelectionChange()
        {
            Overlays.FlashOverlay.ReloadAssets();
            Overlays.MandatoryVideoOverlay.Instance.Scheduler.ReloadAssets();
            Windows.BubbleCountHost.Instance.Scheduler.ReloadAssets();
            CoreSettings.Save();
        }

        // All on, All off: the open folder only. For the whole library one press would wipe every tick made by hand, so
        // both are away at home (ShowPlace); there each folder has its own switch.
        private void BtnSelectAllAssets_Click(object? sender, RoutedEventArgs e) => SetFoldersEnabled(Here(), true);

        private void BtnDeselectAllAssets_Click(object? sender, RoutedEventArgs e) => SetFoldersEnabled(Here(), false);

        private IEnumerable<AssetTreeItem> Here() => _selectedFolder != null ? new[] { _selectedFolder } : Array.Empty<AssetTreeItem>();

        /// <summary>WPF MainWindow.UiUpdates.cs:2391-2400: rescan every asset consumer so newly
        /// added/removed files are picked up without a restart, then rebuild the tree and confirm.</summary>
        private async void BtnRefreshAssets_Click(object? sender, RoutedEventArgs e)
        {
            Overlays.FlashOverlay.ReloadAssets();
            Overlays.MandatoryVideoOverlay.Instance.Scheduler.RefreshVideosPath();
            Windows.BubbleCountHost.Instance.Scheduler.RefreshVideosPath();
            RefreshAssetTree();
            var scan = AssetScan;
            var scanCts = _scanCts;
            await scan;
            if (IsTopLevelClosed || !IsVisible || !ReferenceEquals(scan, AssetScan) || scanCts?.IsCancellationRequested == true)
                return;
            await Inform(Loc.Get("title_success"), Loc.Get("msg_assets_refreshed"), MessageIcon.None);
        }

        private async void BtnGetPacks_Click(object? sender, RoutedEventArgs e)
            => await Platform.ExternalOpener.OpenAsync(TopLevel.GetTopLevel(this), DiscordLinks.PackCatalogue);

        private (int Images, int Videos) _activeNow;

        private void UpdateAssetCounts()
        {
            var (images, videos) = _activeNow = ActiveCounts(_assetTree);
            TxtAssetCounts.Text = Loc.GetF("label_0_images_1_videos_active", images, videos);
            PaintSourceLines();
        }

        /// <summary>CountAssetsRecursive's active half (MainWindow.Assets.cs:1983).</summary>
        internal static (int Images, int Videos) ActiveCounts(IEnumerable<AssetTreeItem> items, bool all = false)
        {
            int images = 0, videos = 0;
            foreach (var folder in items)
            {
                if (s_cachedCounts.TryGetValue(folder, out var counts))
                {
                    images += all ? counts.AllImages : counts.CheckedImages;
                    videos += all ? counts.AllVideos : counts.CheckedVideos;
                }
                else if (IsPackLeaf(folder))
                {
                    var files = ContentPackStore.Current?.GetPackFiles(folder.PackId!, folder.PackFileType) ?? new List<PackFileEntry>();
                    var count = files.Count(f => all || !S.DisabledAssetPaths.Contains(ContentPackStore.SelectionKey(folder.PackId!, f)));
                    if (folder.PackFileType == ContentPackStore.ImageType) images += count;
                    else videos += count;
                }
                else if (Directory.Exists(folder.FullPath))
                {
                    string[] files;
                    try { files = Directory.GetFiles(folder.FullPath); } catch { files = Array.Empty<string>(); }
                    foreach (var file in files)
                    {
                        if (!all && S.DisabledAssetPaths.Contains(Rel(file))) continue;
                        var ext = Path.GetExtension(file).ToLowerInvariant();
                        if (CountImageExtensions.Contains(ext)) images++;
                        if (CountVideoExtensions.Contains(ext)) videos++;
                    }
                }
                var (ci, cv) = ActiveCounts(folder.Children, all);
                images += ci; videos += cv;
            }
            return (images, videos);
        }

        // ---- Presets (MainWindow.Assets.cs:1406-1817) ---------------------------------------

        internal void InitializeAssetPresets()
        {
            var presets = S.AssetPresets;
            if (!presets.Any(p => p.IsDefault)) presets.Insert(0, AssetPreset.CreateDefault());
            if (presets.FirstOrDefault(p => p.IsDefault) is { } def && _assetTree.Count > 0)
                (def.EnabledImageCount, def.EnabledVideoCount) = ActiveCounts(_assetTree, all: true);
            RefreshAssetPresetsComboBox();
            if (_cachedInventory != null && string.Equals(_cachedInventory.AssetsPath, CorePaths.EffectiveAssets, StringComparison.Ordinal))
            {
                var snapshots = presets.Where(p => !p.IsDefault)
                    .Select(p => (
                        p.Id,
                        DisabledPaths: new HashSet<string>(p.DisabledAssetPaths ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase),
                        DisabledFolders: (p.DisabledAssetFolders ?? new HashSet<string>()).ToArray()))
                    .ToList();
                foreach (var pr in ComputePresetsFromInventory(_cachedInventory, _cachedPacks, snapshots, CancellationToken.None))
                {
                    var target = presets.FirstOrDefault(p => p.Id == pr.Id);
                    if (target == null) continue;
                    if (pr.AddedDisabledPaths.Count > 0)
                    {
                        target.DisabledAssetPaths ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var path in pr.AddedDisabledPaths) target.DisabledAssetPaths.Add(path);
                    }
                    if (target.EnabledImageCount != pr.Images) target.EnabledImageCount = pr.Images;
                    if (target.EnabledVideoCount != pr.Videos) target.EnabledVideoCount = pr.Videos;
                }
            }
            // WPF MainWindow.Assets.cs:1438: the media-source picker re-syncs on every visit here.
            InitializeRemoteMediaPicker();
        }

        internal void RefreshAssetPresetsComboBox()
        {
            _isLoadingPreset = true;
            try
            {
                CmbAssetPresets.ItemsSource = null;
                CmbAssetPresets.ItemsSource = S.AssetPresets;
                CmbAssetPresets.SelectedItem = AssetPresetService.Find(S.AssetPresets, S.CurrentAssetPresetId)
                    ?? S.AssetPresets.FirstOrDefault(p => p.IsDefault);
            }
            finally { _isLoadingPreset = false; }
        }

        private void CmbAssetPresets_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_isLoadingPreset || CmbAssetPresets.SelectedItem is not AssetPreset preset) return;
            ApplyAssetPresetAndRepaint(preset.Id);
        }

        internal void ApplyAssetPresetAndRepaint(string presetId)
        {
            var preset = AssetPresetService.Apply(S, presetId);
            if (preset == null) return;
            _selectionEpoch++;
            RefreshAssetTree();
            RefreshThumbnailCheckboxes();
            // WPF MainWindow.Assets.cs:1592: a preset can carry its own niches and media source (#1142).
            RefreshRemoteMediaPicker();
            InvalidateAssetPoolsAfterSelectionChange();
            // WPF MainWindow.Assets.cs:1597: the Goon Game transfer cache re-plans against the new pool.
            try { ConditioningControlPanel.Services.Transfer.TransferCompressionService.Instance.OnPresetChanged(preset.Id); }
            catch (Exception ex) { Log.Debug("Transfer cache preset hook: {E}", ex.Message); }
            Log.Information("Loaded asset preset: {Name}", preset.Name);
        }

        internal async Task SaveAssetPresetAsync()
        {
            var (images, videos) = ActiveCounts(_assetTree);
            var name = await AskText(Loc.Get("title_save_asset_preset"), AssetPresetNameDialog.Prompt,
                Loc.GetF("label_asset_preset_default_0", S.AssetPresets.Count));
            if (string.IsNullOrWhiteSpace(name)) return;
            var disabled = S.DisabledAssetPaths.Count;
            var preset = AssetPreset.FromCurrentSettings(name.Trim(), images, videos);
            S.AssetPresets.Add(preset);
            S.CurrentAssetPresetId = preset.Id;
            CoreSettings.Save();
            RefreshAssetPresetsComboBox();
            InvalidateAssetPoolsAfterSelectionChange();   // WPF MainWindow.Assets.cs:1705,1748
            await Inform(Loc.Get("title_preset_saved"), Loc.GetF("msg_asset_preset_saved_0", preset.Name, images, videos, disabled), MessageIcon.Information);
        }

        internal async Task UpdateAssetPresetAsync()
        {
            if (CmbAssetPresets.SelectedItem is not AssetPreset preset)
            { await Inform(Loc.Get("title_no_preset_selected"), Loc.Get("msg_please_select_a_preset_to_update"), MessageIcon.Warning); return; }
            if (preset.IsDefault)
            { await Inform(Loc.Get("title_cannot_update_default"), Loc.Get("msg_cannot_update_the_default_all_assets_preset_n"), MessageIcon.Warning); return; }
            if (!await Confirm(Loc.Get("title_update_preset"), Loc.GetF("msg_update_asset_preset_confirm_0", preset.Name), MessageIcon.Question)) return;
            var (images, videos) = ActiveCounts(_assetTree);
            var disabled = S.DisabledAssetPaths.Count;
            preset.UpdateFromCurrentSettings(images, videos);
            CoreSettings.Save();
            RefreshAssetPresetsComboBox();
            InvalidateAssetPoolsAfterSelectionChange();   // WPF MainWindow.Assets.cs:1705,1748
            await Inform(Loc.Get("title_preset_updated"), Loc.GetF("msg_asset_preset_updated_0", preset.Name, images, videos, disabled), MessageIcon.Information);
        }

        internal async Task DeleteAssetPresetAsync()
        {
            if (CmbAssetPresets.SelectedItem is not AssetPreset preset)
            { await Inform(Loc.Get("title_no_preset_selected"), Loc.Get("msg_please_select_a_preset_to_delete"), MessageIcon.Warning); return; }
            if (preset.IsDefault)
            { await Inform(Loc.Get("title_cannot_delete_default"), Loc.Get("msg_cannot_delete_the_default_all_assets_preset"), MessageIcon.Warning); return; }
            if (!await ConfirmDelete(Loc.Get("title_delete_preset"), Loc.GetF("msg_delete_preset_confirm_0", preset.Name), MessageIcon.Warning)) return;
            S.AssetPresets.Remove(preset);
            S.CurrentAssetPresetId = S.AssetPresets.FirstOrDefault(p => p.IsDefault)?.Id;
            CoreSettings.Save();
            RefreshAssetPresetsComboBox();
        }

        private async void BtnSaveAssetPreset_Click(object? sender, RoutedEventArgs e) => await SaveAssetPresetAsync();
        private async void BtnUpdateAssetPreset_Click(object? sender, RoutedEventArgs e) => await UpdateAssetPresetAsync();
        private async void BtnDeleteAssetPreset_Click(object? sender, RoutedEventArgs e) => await DeleteAssetPresetAsync();

        // ---- FX (MainWindow.AssetsFx.cs) -----------------------------------------------------

        /// <summary>AssetsFx PulseMediaLogIfUnseen: three 0.45 s dips to 0.45 opacity and back,
        /// only when the log grew since it was last opened. Finite; stopped on hide or click.</summary>
        private void PulseMediaLogIfUnseen()
        {
            if ((App.MediaHistory?.Count ?? 0) <= _mediaLogSeenCount || !MotionAllowed() || MediaLogPulsing) return;
            var cts = new CancellationTokenSource();
            _mediaLogPulse = cts;
            _ = MediaLogPulseAnimation().RunAsync(BtnMediaLog, cts.Token).ContinueWith(_ =>
            {
                if (ReferenceEquals(_mediaLogPulse, cts)) _mediaLogPulse = null;
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        /// <summary>WPF MainWindow.AssetsFx.cs:198-203: 1.0 to 0.45 over 0.45 s with a sine ease-in-out, auto-reversed,
        /// three beats, so each half of a dip is eased on its own (six alternating 0.45 s runs).</summary>
        internal static Animation MediaLogPulseAnimation() => new()
        {
            Duration = TimeSpan.FromSeconds(0.45),
            IterationCount = new IterationCount(6),
            PlaybackDirection = PlaybackDirection.Alternate,
            Easing = new SineEaseInOut(),
            Children =
            {
                new KeyFrame { Cue = new Cue(0), Setters = { new Setter(OpacityProperty, 1.0) } },
                new KeyFrame { Cue = new Cue(1), Setters = { new Setter(OpacityProperty, 0.45) } },
            },
        };

        private void StopMediaLogPulse(bool resetOpacity)
        {
            _mediaLogPulse?.Cancel();
            _mediaLogPulse = null;
            if (resetOpacity) BtnMediaLog.Opacity = 1.0;
        }

        /// <summary>
        /// The Media Log. The one WPF handler in this file that is not a forward - it builds the
        /// window itself - and the window is ported. Non-modal and owned, exactly as on WPF; an
        /// owner is only set when there is a real TopLevel, because the render harness hosts this
        /// view without a Window.
        /// </summary>
        private void BtnMediaLog_Click(object? sender, RoutedEventArgs e) => OpenMediaLog();

        internal void OpenMediaLog()
        {
            try
            {
                // AssetsFx MediaLogButton_Clicked: opening the log marks it seen and ends the pulse.
                _mediaLogSeenCount = App.MediaHistory?.Count ?? 0;
                StopMediaLogPulse(resetOpacity: true);
                var win = new Views.Windows.MediaHistoryWindow();
                if (TopLevel.GetTopLevel(this) is Window owner) win.Show(owner);
                else win.Show();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to open Media Log window");
            }
        }

        /// <summary>
        /// Opens the assets folder. WPF's MainWindow.Assets.cs:41 creates images/ and videos/ under
        /// App.EffectiveAssetsPath and hands the path to explorer.exe; CorePaths.EffectiveAssets is
        /// that path on this head and the Launcher is the portable shell open.
        ///
        /// <para>The "open_assets" bark fires first, exactly where WPF fires it, through
        /// <see cref="CoreBark"/>, which Platform/BarkHead.cs seeds on this head (CoreBark.UiAction).</para>
        /// </summary>
        private async void BtnOpenAssetsFolder_Click(object? sender, RoutedEventArgs e)
        {
            try
            {
                CoreBark.NotifyUiAction("open_assets");
                var assets = CorePaths.EffectiveAssets;
                Directory.CreateDirectory(Path.Combine(assets, "images"));
                Directory.CreateDirectory(Path.Combine(assets, "videos"));
                await Platform.ExternalOpener.OpenAsync(TopLevel.GetTopLevel(this), assets);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to open the assets folder");
            }
        }
    }

    /// <summary>
    /// The hidden packs strip's placeholder cards (no pack cards are built from the seeded ContentPackService; the
    /// section is IsVisible="False" in WPF too). The asset browser and presets are filled from
    /// code-behind, not from here.
    /// </summary>
    public sealed class AssetsTabViewModel
    {
        public IReadOnlyList<PackCardViewModel> Packs { get; } = new[]
        {
            new PackCardViewModel { Name = "Starter Pack", Description = "A small first-run set: soft imagery and two short loops.", SizeDisplay = "42 MB", ImageCount = 120, VideoCount = 4, IsDownloaded = true },
            new PackCardViewModel { Name = "Deep Focus", Description = "Slow spirals and long-form video for extended sessions.", SizeDisplay = "310 MB", ImageCount = 640, VideoCount = 22 },
            new PackCardViewModel { Name = "Community Mix", Description = "Hosted off-site; download it yourself and drop it in.", SizeDisplay = "1.2 GB", ImageCount = 2100, VideoCount = 90, IsExternal = true },
        };
    }

    /// <summary>One card in the (hidden) content-packs strip.</summary>
    public sealed class PackCardViewModel : INotifyPropertyChanged
    {
        private bool _isDownloaded, _isDownloading;
        private IImage? _previewImage;
        private IReadOnlyList<IImage> _previewImages = Array.Empty<IImage>();
        private int _currentPreviewIndex;

        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public string SizeDisplay { get; set; } = "";
        public int ImageCount { get; set; }
        public int VideoCount { get; set; }
        public bool IsDownloaded { get => _isDownloaded; set { if (_isDownloaded == value) return; _isDownloaded = value; Raise(nameof(IsDownloaded)); Raise(nameof(ShowExternalButtons)); Raise(nameof(DownloadButtonText)); } }
        public bool IsExternal { get; set; }
        public bool IsDownloading { get => _isDownloading; set { if (_isDownloading == value) return; _isDownloading = value; Raise(nameof(IsDownloading)); Raise(nameof(IsNotDownloading)); } }
        public double DownloadProgress { get; set; }
        public List<string> PreviewUrls { get; set; } = new();

        /// <summary>WPF used a MultiBinding with StringFormat "{0} images, {1} videos"; Avalonia has
        /// no MultiBinding StringFormat, and the string was hardcoded English there too.</summary>
        public string CountsDisplay => $"{ImageCount} images, {VideoCount} videos";

        public bool ShowExternalButtons => IsExternal && !IsDownloaded;
        public bool IsNotDownloading => !IsDownloading;
        public string DownloadButtonText => IsDownloaded ? "Uninstall" : "Install";
        public string ActivateButtonText => "Deactivate";

        // WPF Models/ContentPack.cs:19-56: dynamic previews override static fallback.
        public IImage? PreviewImage { get => _previewImage; set { if (ReferenceEquals(_previewImage, value)) return; _previewImage = value; Raise(nameof(PreviewImage)); Raise(nameof(HasAnyPreview)); } }
        public IReadOnlyList<IImage> PreviewImages { get => _previewImages; set { _previewImages = value ?? Array.Empty<IImage>(); _currentPreviewIndex = 0; Raise(nameof(PreviewImages)); Raise(nameof(CurrentPreviewIndex)); Raise(nameof(CurrentPreviewImage)); Raise(nameof(HasPreviewImages)); Raise(nameof(HasAnyPreview)); } }
        public int CurrentPreviewIndex { get => _currentPreviewIndex; set { if (_currentPreviewIndex == value) return; _currentPreviewIndex = value; Raise(nameof(CurrentPreviewIndex)); Raise(nameof(CurrentPreviewImage)); } }
        public IImage? CurrentPreviewImage => _previewImages.Count > 0 && _currentPreviewIndex >= 0 && _currentPreviewIndex < _previewImages.Count ? _previewImages[_currentPreviewIndex] : null;
        public bool HasPreviewImages => _previewImages.Count > 0;
        public bool HasAnyPreview => _previewImages.Count > 0 || _previewImage != null;
        public void AdvancePreviewImage() { if (_previewImages.Count > 0) CurrentPreviewIndex = (_currentPreviewIndex + 1) % _previewImages.Count; }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>One tile in the thumbnail grid (WPF Models/AssetFileItem, with an Avalonia bitmap).</summary>
    public sealed class AssetThumbnailViewModel : INotifyPropertyChanged
    {
        internal static readonly string[] VideoExtensions = { ".mp4", ".avi", ".mkv", ".mov", ".wmv", ".webm", ".m4v", ".flv" };
        private bool _isChecked;
        private bool _isLoadingThumbnail;
        private IImage? _thumbnail;

        public AssetThumbnailViewModel(string fullPath, string relativePath)
        {
            FullPath = fullPath;
            RelativePath = relativePath;
            Name = Path.GetFileName(fullPath);
            IsVideo = VideoExtensions.Contains(Path.GetExtension(fullPath).ToLowerInvariant());
        }

        public AssetThumbnailViewModel(ContentPackStore store, string packId, PackFileEntry file)
        {
            FullPath = "";
            RelativePath = ContentPackStore.SelectionKey(packId, file);
            Name = file.OriginalName;
            IsVideo = file.FileType == ContentPackStore.VideoType;
            PackStore = store;
            PackId = packId;
            PackFile = file;
        }

        internal ContentPackStore? PackStore { get; }
        internal string? PackId { get; }
        internal PackFileEntry? PackFile { get; }
        public string FullPath { get; }
        public string RelativePath { get; }
        public string Name { get; }
        public bool IsVideo { get; }
        public bool IsChecked { get => _isChecked; set => Set(ref _isChecked, value); }
        public bool IsLoadingThumbnail { get => _isLoadingThumbnail; set => Set(ref _isLoadingThumbnail, value); }
        public IImage? Thumbnail { get => _thumbnail; set => Set(ref _thumbnail, value); }

        /// <summary>Near the window, or among the first of an opened folder. Read by the loaders off the UI thread.</summary>
        internal bool Wanted { get => Volatile.Read(ref _wanted); set => Volatile.Write(ref _wanted, value); }
        private bool _wanted;
        /// <summary>The file gave no picture: its tile keeps the placeholder.</summary>
        internal bool Failed { get; set; }

        /// <summary>Lets the picture go; the tile asks again when it comes back. A pack's picture belongs to the pack cache.</summary>
        internal void Drop()
        {
            var old = Thumbnail;
            Thumbnail = null;
            if (PackFile == null) (old as IDisposable)?.Dispose();
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}
