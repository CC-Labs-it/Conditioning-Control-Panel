using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Tabs
{
    /// <summary>
    /// Your own media as a wall (owner 2026-12-24: the page was "too shallow and uninviting"). Home shows every main folder
    /// as a card with a cover of its own pictures; a click opens the folder in place under a path line with a Back button,
    /// its folders first and then its pictures and videos. The folders, their switches and what they write are the asset
    /// tree's, unchanged: this file only shows them.
    /// </summary>
    public partial class AssetsTabView
    {
        /// <summary>Pictures are made this wide: a tile is up to 230 wide and the panel grows with its window.</summary>
        private const int PictureSide = 360, CoverSide = 300;
        /// <summary>Loaded at once when a folder opens; the rest load as their tiles come near.</summary>
        private const int FirstLook = 24;
        /// <summary>Pictures out of sight that stay loaded, so scrolling back is instant.</summary>
        private const int KeepPictures = 90, KeepCovers = 60;

        private readonly Dictionary<string, AssetFolderCard> _cards = new(StringComparer.Ordinal);
        private readonly LinkedList<AssetThumbnailViewModel> _keptPictures = new();
        private readonly LinkedList<AssetFolderCard> _keptCovers = new();
        private readonly Dictionary<string, double> _places = new(StringComparer.Ordinal);

        /// <summary>The folder that was opened from home.</summary>
        private string? _openedAtHome;

        /// <summary>The folder that is open; null at home.</summary>
        internal AssetTreeItem? OpenedFolder => _selectedFolder;
        internal IReadOnlyList<AssetFolderCard> FolderCards => FolderWall.Items.OfType<AssetFolderCard>().ToList();
        /// <summary>Every cover asked for so far (tests await it).</summary>
        internal Task CoverLoads { get; private set; } = Task.CompletedTask;

        private void InitializeWall()
        {
            FolderWall.Shown += item => ShowCover((AssetFolderCard)item);
            FolderWall.Gone += item => Keep(_keptCovers, (AssetFolderCard)item, KeepCovers, card => card.Drop());
            ThumbnailsItemsControl.Shown += item => ShowPicture((AssetThumbnailViewModel)item);
            ThumbnailsItemsControl.Gone += item =>
            {
                var picture = (AssetThumbnailViewModel)item;
                picture.Wanted = false;
                Keep(_keptPictures, picture, KeepPictures, p => p.Drop());
            };
            PathBar.RenderTransform = _pathSlide;
            // Home shows the main folders' own folders too: Back from one opened there returns home, not to a folder never visited.
            BtnFolderBack.Click += (_, _) => OpenFolder(_selectedFolder is { } open && KeyOf(open) != _openedAtHome ? open.Parent : null);
            PageScroll.ScrollChanged += (_, _) => HoldPathBar();
            AssetBrowserSection.SizeChanged += (_, _) => HoldPathBar();
            EmptyScene.Content = new Features.FeatureScene("media.own", 18) { Lit = true };
            TitleSign.Content = new Features.NeonChip("media", 46, 12, 5);
            AttachedToVisualTree += (_, _) => LocalizationManager.Instance.LanguageChanged += Reword;
            DetachedFromVisualTree += (_, _) => LocalizationManager.Instance.LanguageChanged -= Reword;
        }

        /// <summary>Texts set from code follow the language too.</summary>
        private void Reword(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
        {
            if (_closed) return;
            foreach (var card in _cards.Values) card.Repaint();
            PaintPath();
            UpdateAssetCounts();
            RefreshRemoteMediaPicker();
        });

        private void CancelWallWork(bool closing)
        {
            Interlocked.Increment(ref _thumbGeneration);
            Interlocked.Increment(ref _coverGeneration);
            foreach (var card in _cards.Values)
            {
                card.Turn++;
                if (closing) card.Drop();
            }
            if (closing)
            {
                _keptCovers.Clear();
                _keptPictures.Clear();
                foreach (var item in _currentFolderFiles) item.Drop();
            }
        }

        private static void Keep<T>(LinkedList<T> kept, T item, int most, Action<T> drop) where T : class
        {
            kept.Remove(item);
            kept.AddLast(item);
            while (kept.Count > most)
            {
                var oldest = kept.First!.Value;
                kept.RemoveFirst();
                drop(oldest);
            }
        }

        // ---- Folders --------------------------------------------------------------------------------

        private static string KeyOf(AssetTreeItem node) => !node.IsPackFolder ? node.FullPath : $"pack:{node.PackId}:{node.PackFileType}";

        /// <summary>What a member calls the folder: the two library folders by what they hold, any other by its own name.</summary>
        internal static string TitleOf(AssetTreeItem node) => node switch
        {
            { IsPackRoot: true } => Loc.Get("lib2_packs"),
            { PackFileType: ContentPackStore.ImageType } => Loc.Get("filter_images"),
            { PackFileType: ContentPackStore.VideoType } => Loc.Get("filter_videos"),
            { IsPackFolder: false, Parent: null, Name: "images" } => Loc.Get("lib2_all_images"),
            { IsPackFolder: false, Parent: null, Name: "videos" } => Loc.Get("lib2_all_videos"),
            _ => node.Name,
        };

        /// <summary>Files in the folder and everything inside it. A pack counts its files on its two halves only.</summary>
        internal static (int On, int All) Totals(AssetTreeItem node)
        {
            bool shell = node.IsPackFolder && !IsPackLeaf(node);
            int on = shell ? 0 : node.CheckedFileCount, all = shell ? 0 : node.FileCount;
            foreach (var child in node.Children)
            {
                var (o, a) = Totals(child);
                on += o; all += a;
            }
            return (on, all);
        }

        private AssetFolderCard CardOf(AssetTreeItem node)
        {
            var key = KeyOf(node);
            if (!_cards.TryGetValue(key, out var card)) _cards[key] = card = new AssetFolderCard();
            card.Node = node;
            card.Repaint();
            return card;
        }

        /// <summary>Puts the folders of the open place on the wall, the path line above it and the welcome in an empty library.</summary>
        private void ShowPlace()
        {
            var open = _selectedFolder;
            var nodes = open != null ? open.Children.ToList() : _assetTree.SelectMany(root => root.Children.Prepend(root)).ToList();
            bool empty = open == null && _assetTree.Sum(root => Totals(root).All) == 0;
            var stale = _cards.Keys.ToHashSet();
            foreach (var node in Everything(_assetTree)) stale.Remove(KeyOf(node));
            foreach (var key in stale)
            {
                _keptCovers.Remove(_cards[key]);
                _cards[key].Drop();
                _cards.Remove(key);
            }
            FolderWall.Items = empty ? Array.Empty<AssetFolderCard>() : nodes.Select(CardOf).ToList();
            FolderWall.IsVisible = !empty && nodes.Count > 0;
            EmptyLibrary.IsVisible = empty;
            PathBar.IsVisible = !empty;
            PresetRow.IsVisible = !empty;
            BtnSelectAllAssets.IsVisible = BtnDeselectAllAssets.IsVisible = open != null;
            BtnGetPacks.IsVisible = !empty;
            BtnEmptyScrolller.IsVisible = CoreSettings.Current?.MediaSource == MediaSrcLocal;
            TxtTileHint.IsVisible = _currentFolderFiles.Count > 0;
            PaintPath();
        }

        private static IEnumerable<AssetTreeItem> Everything(IEnumerable<AssetTreeItem> nodes) =>
            nodes.SelectMany(n => Everything(n.Children).Prepend(n));

        /// <summary>The path line: home, every folder on the way, the open one last and bold.</summary>
        private void PaintPath()
        {
            var way = new List<AssetTreeItem?> { null };
            for (var n = _selectedFolder; n != null; n = n.Parent) way.Insert(1, n);
            BtnFolderBack.IsVisible = _selectedFolder != null;
            PathCrumbs.Children.Clear();
            for (int i = 0; i < way.Count; i++)
            {
                var node = way[i];
                bool last = i == way.Count - 1;
                if (i > 0)
                    PathCrumbs.Children.Add(new IconGlyph { Kind = IconKind.ChevronRight, Size = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0), [!IconGlyph.ForegroundProperty] = Brush("TextMutedBrush") });
                var name = new TextBlock
                {
                    Text = node == null ? Loc.Get("lib2_yours_title") : TitleOf(node), FontSize = 16, MaxWidth = 320, TextTrimming = TextTrimming.CharacterEllipsis,
                    FontWeight = last ? FontWeight.Bold : FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                };
                if (last)
                {
                    name[!TextBlock.ForegroundProperty] = Brush("TextLightBrush");
                    name.Margin = new Thickness(6, 4);
                    PathCrumbs.Children.Add(name);
                    continue;
                }
                var crumb = new Button { Theme = this.FindResource("PathCrumb") as global::Avalonia.Styling.ControlTheme, Content = name };
                AutomationProperties.SetName(crumb, name.Text);
                crumb.Click += (_, _) => OpenFolder(node);
                PathCrumbs.Children.Add(crumb);
            }
            PaintPathCount();
        }

        private void PaintPathCount()
        {
            TxtFolderCount.IsVisible = _selectedFolder != null;
            if (_selectedFolder == null) return;
            var (on, all) = Totals(_selectedFolder);
            TxtFolderCount.Text = Loc.GetF("st4_studio_group_count", on, all);
        }

        private static global::Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension Brush(string key) => new(key);

        /// <summary>After any switch: every card's count, bar and switch, and the open folder's count.</summary>
        private void RepaintCards()
        {
            foreach (var card in _cards.Values) card.Repaint();
            PaintPathCount();
        }

        private void FolderCard_Click(object? sender, RoutedEventArgs e)
        {
            if (sender is Control { DataContext: AssetFolderCard card }) OpenFolder(card.Node);
        }

        private void FolderSwitch_Click(object? sender, RoutedEventArgs e)
        {
            if (sender is CheckBox { DataContext: AssetFolderCard card } box) SetFolderEnabled(card.Node, box.IsChecked == true);
        }

        /// <summary>Opens a folder in place, or home for null. Each place remembers how far down it was.</summary>
        internal void OpenFolder(AssetTreeItem? folder)
        {
            bool keyboard = BtnFolderBack.IsKeyboardFocusWithin || PathCrumbs.IsKeyboardFocusWithin || FolderWall.IsKeyboardFocusWithin;
            var from = _selectedFolder;
            bool back = from != null && (folder == null || Contains(folder, from));
            if (folder != null && !back)
                _openedAtHome = from == null ? KeyOf(folder) : _openedAtHome == KeyOf(folder) ? null : _openedAtHome;
            _places[from == null ? "" : KeyOf(from)] = PageScroll.Offset.Y;
            if (folder == null) GoHome();
            else SelectFolder(folder);
            if (TopLevel.GetTopLevel(this) is not { } top) return;
            top.UpdateLayout();
            // Going back returns to the same spot; going in shows the folder from its top.
            double head = PathBarTop();
            double to = back && _places.TryGetValue(folder == null ? "" : KeyOf(folder), out var before) ? before : Math.Min(PageScroll.Offset.Y, head);
            PageScroll.Offset = PageScroll.Offset.WithY(Math.Max(0, to));
            if (!keyboard) return;
            top.UpdateLayout();
            if (back) FolderWall.FocusItem(Math.Max(0, FolderCards.ToList().FindIndex(c => ReferenceEquals(c.Node, from))));
            else BtnFolderBack.Focus();
        }

        private static bool Contains(AssetTreeItem folder, AssetTreeItem child)
        {
            for (var n = child.Parent; n != null; n = n.Parent) if (ReferenceEquals(n, folder)) return true;
            return false;
        }

        private void GoHome()
        {
            _selectedFolder = null;
            ClearFiles();
            ShowEmpty(null);
            ShowPlace();
        }

        // The path line stays in reach: it travels with the page once its own place has scrolled away.
        private readonly TranslateTransform _pathSlide = new();

        private double PathBarTop() =>
            PathBar.TranslatePoint(default, (Visual)PageScroll.Content!) is { } at ? at.Y - _pathSlide.Y : 0;

        private void HoldPathBar()
        {
            if (!PathBar.IsVisible || PageScroll.Content is not Visual page) return;
            double top = PathBarTop(), foot = AssetTreeView.TranslatePoint(new Point(0, AssetTreeView.Bounds.Height), page)?.Y ?? top;
            double slide = Math.Clamp(PageScroll.Offset.Y - top, 0, Math.Max(0, foot - top - PathBar.Bounds.Height));
            if (Math.Abs(_pathSlide.Y - slide) > .01) _pathSlide.Y = slide;
            PathBar.Classes.Set("held", slide > 0);
        }

        /// <summary>A card lifts 3 px in 130 ms under the pointer.</summary>
        private void FolderCard_PointerEntered(object? sender, PointerEventArgs e) => Lift(sender as Panel, true);
        private void FolderCard_PointerExited(object? sender, PointerEventArgs e) => Lift(sender as Panel, false);

        internal static void Lift(Panel? card, bool on)
        {
            if (card?.Children.FirstOrDefault() is not { } face) return;
            if (face.RenderTransform is not TranslateTransform slide) face.RenderTransform = slide = new TranslateTransform();
            slide.Transitions = MotionAllowed()
                ? new Transitions { new DoubleTransition { Property = TranslateTransform.YProperty, Duration = TimeSpan.FromMilliseconds(130), Easing = new QuadraticEaseOut() } }
                : null;
            slide.Y = on ? -3.0 : 0;
        }

        // ---- Covers ---------------------------------------------------------------------------------

        private void ShowCover(AssetFolderCard card)
        {
            if (_closed || !Volatile.Read(ref _isTabVisible)) return;
            _keptCovers.Remove(card);
            CoverLoads = Task.WhenAll(CoverLoads, LoadCoverAsync(card));
        }

        private async Task LoadCoverAsync(AssetFolderCard card)
        {
            if (_closed || !Volatile.Read(ref _isTabVisible)) return;
            int turn = ++card.Turn;
            long coverGen = Volatile.Read(ref _coverGeneration);
            var node = card.Node;
            var fromPacks = node.IsPackFolder ? PackCover(node) : null;
            try
            {
                var (picks, stamp) = await Task.Run(() =>
                {
                    if (_closed || !Volatile.Read(ref _isTabVisible) || coverGen != Volatile.Read(ref _coverGeneration) || turn != Volatile.Read(ref card.Turn))
                        return (new List<PictureSource>(), string.Empty);
                    var chosen = fromPacks ?? DiskCover(node.FullPath);
                    return (chosen, string.Join("|", chosen.Select(p => p.Stamp)));
                });
                if (_closed || !Volatile.Read(ref _isTabVisible) || coverGen != Volatile.Read(ref _coverGeneration) || turn != card.Turn) return;
                if (stamp == card.Stamp && card.Pictures != null) return;
                var made = await Task.WhenAll(picks.Select(p => Task.Run(() =>
                    MakePictureAsync(p, CoverSide, () => !_closed && Volatile.Read(ref _isTabVisible) && coverGen == Volatile.Read(ref _coverGeneration) && turn == Volatile.Read(ref card.Turn)))));
                if (_closed || !Volatile.Read(ref _isTabVisible) || coverGen != Volatile.Read(ref _coverGeneration) || turn != card.Turn)
                {
                    foreach (var bmp in made) bmp?.Dispose();
                    return;
                }
                card.Show(made.OfType<Bitmap>().ToList(), stamp);
            }
            catch (Exception ex) { Log.Debug("Folder cover: {E}", ex.Message); }
        }

        /// <summary>One picture to draw: a file, or an encrypted entry of a pack.</summary>
        internal sealed record PictureSource(string? Path, bool Video, ContentPackStore? Store = null, string? PackId = null, PackFileEntry? Entry = null)
        {
            internal string Stamp
            {
                get
                {
                    if (Entry != null) return $"{PackId}:{Entry.ObfuscatedName}";
                    try { return $"{Path}:{File.GetLastWriteTimeUtc(Path!).Ticks}"; } catch { return Path ?? ""; }
                }
            }
        }

        /// <summary>Pictures only: a pack's video would have to be decrypted whole for one frame.</summary>
        private static List<PictureSource> PackCover(AssetTreeItem node)
        {
            var store = ContentPackStore.Current;
            if (store == null) return new List<PictureSource>();
            var packs = node.PackId != null ? new[] { node.PackId } : node.Children.Select(c => c.PackId!).ToArray();
            if (node.PackFileType == ContentPackStore.VideoType) return new List<PictureSource>();
            var each = packs.Select(id => store.GetPackFiles(id, ContentPackStore.ImageType).OrderBy(f => f.OriginalName)
                .Select(f => new PictureSource(null, false, store, id, f)).ToList()).ToList();
            return Deal(each);
        }

        /// <summary>Up to four files that show what is in the folder: its own first, then its folders' in turn, videos only without pictures.</summary>
        internal static List<PictureSource> DiskCover(string folder)
        {
            const int mostFolders = 60;
            var pictures = new List<List<PictureSource>>();
            var videos = new List<List<PictureSource>>();
            var next = new Queue<string>();
            next.Enqueue(folder);
            for (int seen = 0; next.Count > 0 && seen < mostFolders && pictures.Sum(p => p.Count) < 4; seen++)
            {
                var dir = next.Dequeue();
                var files = MediaFiles(dir).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).ToLookup(f => AssetThumbnailViewModel.VideoExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()));
                if (files[false].Any()) pictures.Add(files[false].Select(f => new PictureSource(f, false)).ToList());
                if (files[true].Any()) videos.Add(files[true].Select(f => new PictureSource(f, true)).ToList());
                try { foreach (var inner in Directory.GetDirectories(dir).Order(StringComparer.OrdinalIgnoreCase)) next.Enqueue(inner); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            return Deal(pictures.Count > 0 ? pictures : videos);
        }

        /// <summary>Four from the first group when it has them, spread over its whole length; otherwise the groups take turns.</summary>
        private static List<PictureSource> Deal(List<List<PictureSource>> groups)
        {
            groups = groups.Where(g => g.Count > 0).ToList();
            if (groups.Count == 0) return new List<PictureSource>();
            if (groups[0].Count >= 4) return Enumerable.Range(0, 4).Select(i => groups[0][i * groups[0].Count / 4]).ToList();
            var picked = new List<PictureSource>();
            for (int round = 0; picked.Count < 4 && groups.Any(g => g.Count > round); round++)
                picked.AddRange(groups.Where(g => g.Count > round).Select(g => g[round]).Take(4 - picked.Count));
            return picked;
        }

        // ---- Pictures -------------------------------------------------------------------------------

        private void ShowPicture(AssetThumbnailViewModel item)
        {
            if (_closed || !Volatile.Read(ref _isTabVisible)) return;
            _keptPictures.Remove(item);
            item.Wanted = true;
            if (item.Thumbnail != null || item.IsLoadingThumbnail || item.Failed) return;
            ThumbnailLoads = Task.WhenAll(ThumbnailLoads, LoadThumbnailAsync(item, Volatile.Read(ref _thumbGeneration)));
        }

        private void ClearFiles()
        {
            Interlocked.Increment(ref _thumbGeneration);
            ThumbnailsItemsControl.Items = Array.Empty<object>();
            _keptPictures.Clear();
            foreach (var old in _currentFolderFiles) old.Drop();
            _currentFolderFiles.Clear();
            ThumbnailsItemsControl.IsVisible = false;
        }

        /// <summary>Fills the wall with a folder's files; the first screenful loads at once.</summary>
        private void ShowFiles(IEnumerable<AssetThumbnailViewModel> files)
        {
            _currentFolderFiles.AddRange(files);
            var generation = Volatile.Read(ref _thumbGeneration);
            var loads = new List<Task>();
            if (!_closed && Volatile.Read(ref _isTabVisible))
            {
                foreach (var item in _currentFolderFiles.Take(FirstLook))
                {
                    item.Wanted = true;
                    loads.Add(LoadThumbnailAsync(item, generation));
                }
            }
            ThumbnailLoads = Task.WhenAll(loads);
            ThumbnailsItemsControl.IsVisible = _currentFolderFiles.Count > 0;
            ThumbnailsItemsControl.Items = _currentFolderFiles.ToArray();
        }

        /// <summary>Off the UI thread, four at a time; a folder switch drops the old folder's queued pictures, and a tile
        /// that scrolled away before its turn is skipped.</summary>
        private async Task LoadThumbnailAsync(AssetThumbnailViewModel item, int generation)
        {
            if (_closed || !Volatile.Read(ref _isTabVisible) || generation != Volatile.Read(ref _thumbGeneration)) return;
            if (TryCachedPackThumb(item)) return;
            item.IsLoadingThumbnail = true;
            bool skipped = false;
            Bitmap? bmp = null;
            try
            {
                var source = new PictureSource(item.FullPath, item.IsVideo, item.PackStore, item.PackId, item.PackFile);
                bmp = await Task.Run(() => MakePictureAsync(source, PictureSide, () =>
                {
                    skipped = _closed || !Volatile.Read(ref _isTabVisible) || generation != Volatile.Read(ref _thumbGeneration) || !item.Wanted;
                    return !skipped;
                }));
                if (_closed || !Volatile.Read(ref _isTabVisible) || generation != Volatile.Read(ref _thumbGeneration))
                {
                    if (item.PackFile == null) bmp?.Dispose();
                    bmp = null;
                    return;
                }
                if (bmp != null) await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (_closed || !Volatile.Read(ref _isTabVisible) || generation != Volatile.Read(ref _thumbGeneration))
                    {
                        if (item.PackFile == null) bmp.Dispose();
                        return;
                    }
                    if (item.PackFile != null) CachePackThumb(item, bmp);
                    item.Thumbnail = bmp;
                });
            }
            finally
            {
                if (_closed)
                {
                    item.IsLoadingThumbnail = false;
                }
                else
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        item.IsLoadingThumbnail = false;
                        if (_closed || generation != Volatile.Read(ref _thumbGeneration)) return;
                        item.Failed = !skipped && bmp == null;   // unreadable: not asked for again on every scroll
                        if (skipped && item.Wanted && Volatile.Read(ref _isTabVisible)) ShowPicture(item);      // it came back while its turn was being skipped
                    });
                }
            }
        }

        /// <summary>WPF MainWindow.Assets.cs:799-807, 921-937: the shell's picture for a video and for a file of your own
        /// (HEIC and AVIF too), a direct decode as the fallback, a pack's file decrypted in memory. Null leaves the placeholder.</summary>
        private async Task<Bitmap?> MakePictureAsync(PictureSource source, int side, Func<bool> wanted)
        {
            await _thumbGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!wanted()) return null;
                Bitmap? result;
                if (source.Video)
                {
                    var path = source.Entry != null ? source.Store?.GetPackFileTempPath(source.PackId!, source.Entry) : source.Path;
                    if (path == null) return null;
                    try { result = await LoadVideoThumbnail(path).ConfigureAwait(false); }
                    finally { if (source.Entry != null) source.Store?.DeleteTempFile(path); }
                }
                else if (source.Entry == null && OperatingSystem.IsWindows()
                    && Platform.ShellVideoThumbnail.Load(source.Path!, _ => null, side) is { } shell)
                {
                    result = shell;
                }
                else
                {
                    using Stream? file = source.Entry != null
                        ? source.Store?.GetPackFileStream(source.PackId!, source.Entry)
                        : File.OpenRead(source.Path!);
                    result = file == null ? null : Helpers.UprightBitmap.DecodeToWidth(file, side);
                }
                if (result != null && !wanted())
                {
                    result.Dispose();
                    return null;
                }
                return result;
            }
            catch { return null; }   // unreadable or unsupported: no picture, as WPF
            finally { _thumbGate.Release(); }
        }

        // ---- The welcome in an empty library --------------------------------------------------------

        private void BtnEmptyScrolller_Click(object? sender, RoutedEventArgs e)
        {
            // The same door as the button above, with the same question first.
            if (_sourceChips.FirstOrDefault(c => (string?)c.Tag == MediaSrcOnline) is { } chip) chip.IsChecked = true;
        }
    }

    /// <summary>One folder on the wall: its cover, name, count and switch, read from the folder's tree node.</summary>
    public sealed class AssetFolderCard : INotifyPropertyChanged
    {
        internal AssetTreeItem Node { get; set; } = null!;
        internal int Turn;
        internal string? Stamp { get; private set; }

        public string Title { get; private set; } = "";
        public string CountText { get; private set; } = "";
        /// <summary>Any file on, as the folder's check box has always meant; an empty folder keeps what was last chosen.</summary>
        public bool IsOn { get; private set; }
        public bool IsOff => !IsOn;
        public double Share { get; private set; }
        public IconKind Kind { get; private set; } = IconKind.Folder;
        public IReadOnlyList<IImage>? Pictures { get; private set; }
        public bool HasNoPictures => Pictures is not { Count: > 0 };

        internal void Repaint()
        {
            var (on, all) = AssetsTabView.Totals(Node);
            Title = AssetsTabView.TitleOf(Node);
            CountText = all == 0 ? Loc.Get("lib2_card_empty") : Loc.GetF("st4_studio_group_count", on, all);
            IsOn = all == 0 ? Node.IsChecked : on > 0;
            Share = all == 0 ? 0 : (double)on / all;
            Kind = Node.IsPackRoot || Node.IsPackFolder && Node.PackFileType == null ? IconKind.Box
                : Node.PackFileType == ContentPackStore.VideoType || Node is { IsPackFolder: false, Parent: null, Name: "videos" } ? IconKind.Video
                : Node.PackFileType == ContentPackStore.ImageType || Node is { IsPackFolder: false, Parent: null, Name: "images" } ? IconKind.Image
                : IconKind.Folder;
            // Every one is raised even when it did not change: the switch's own click already moved it.
            foreach (var name in new[] { nameof(Title), nameof(CountText), nameof(IsOn), nameof(IsOff), nameof(Share), nameof(Kind) }) Raise(name);
        }

        internal void Show(IReadOnlyList<Bitmap> pictures, string stamp)
        {
            var old = Pictures;
            Pictures = pictures;
            Stamp = stamp;
            Raise(nameof(Pictures));
            Raise(nameof(HasNoPictures));
            Free(old);
        }

        /// <summary>Lets the cover go; it is made again when the card comes back.</summary>
        internal void Drop()
        {
            Turn++;
            if (Pictures == null) return;
            var old = Pictures;
            Pictures = null;
            Stamp = null;
            Raise(nameof(Pictures));
            Raise(nameof(HasNoPictures));
            Free(old);
        }

        private static void Free(IReadOnlyList<IImage>? pictures)
        {
            foreach (var picture in pictures ?? Array.Empty<IImage>()) (picture as IDisposable)?.Dispose();
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
