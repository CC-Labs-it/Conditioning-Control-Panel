using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Data;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel.Services.Deeper;
using ConditioningControlPanel.Services.Webcam;
using DeeperFilter = ConditioningControlPanel.Services.Deeper.EnhancementLibraryFilter;

namespace ConditioningControlPanel.Avalonia.Views.Tabs
{
    /// <summary>
    /// PORTED from ConditioningControlPanel/Views/Tabs/DeeperTabView.xaml.cs.
    ///
    /// The WPF code-behind is a pure relay: every handler is
    /// <c>if (Window.GetWindow(this) is MainWindow mw) mw.&lt;same name&gt;(...)</c>, plus the
    /// mod-aware feature art and the FX lifecycle hook. Library rows, the welcome card, player,
    /// folder and catalogue relay to MainShellWindow.DeeperHub.cs; the webcam card shares Blink
    /// Trainer handlers as WPF does. Import and tutorial delegate to the shared library and tour engine. The FEATURE ART is real: Helpers.ModArt.TryLoad plus CoreMods.ModChanged is the same
    /// answer WPF's ModResourceResolver gives, and Assets/features/deeper.png is linked here.
    /// </summary>
    public partial class DeeperTabView : UserControl
    {
        public DeeperTabView()
        {
            // InitializeComponent, NOT AvaloniaXamlLoader.Load: the loader does not assign the
            // generated x:Name fields, so DeeperHeroArt/DeeperSideArt would be permanently null
            // and ApplyFeatureArt would be a silent no-op (CLAUDE.md porting trap 7).
            InitializeComponent();
            DataContext = new DeeperTabViewModel();
            ApplyFeatureArt();
            AddHandler(KeyDownEvent, DeeperTab_KeyDown, RoutingStrategies.Tunnel);   // WPF PreviewKeyDown
            PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty && IsVisible) RefreshWebcamColumn(); };
        }

        private TopLevel? _hookedTopLevel;
        private AppSettings? _hookedSettings;
        private bool _subscriptionsHooked;

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            if (!_subscriptionsHooked)
            {
                Platform.WebcamTracker.Instance.StateChanged += RefreshWebcamStatus;
                CoreMods.ModChanged += OnModChanged;
                _hookedSettings = CoreSettings.Current;
                _hookedSettings.PropertyChanged += OnWebcamSettingsChanged;
                Platform.WebcamTracker.Instance.StateChanged += RefreshWebcamColumn;
                _subscriptionsHooked = true;
            }
            if (TopLevel.GetTopLevel(this) is { } top && !ReferenceEquals(_hookedTopLevel, top))
            {
                if (_hookedTopLevel != null) _hookedTopLevel.Closed -= OnHostTopLevelClosed;
                _hookedTopLevel = top;
                _hookedTopLevel.Closed += OnHostTopLevelClosed;
            }
            RefreshWebcamStatus();
            RefreshWebcamColumn();
            ApplyFeatureArt();
            if (Owner is { } shell) shell.InitializeDeeperHub();
            else ViewModel?.ReloadLibrary(probeDurations: IsVisible);
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            CleanupSubscriptionsAndTimers();
            base.OnDetachedFromVisualTree(e);
        }

        private void OnHostTopLevelClosed(object? sender, EventArgs e) => CleanupSubscriptionsAndTimers();

        private void CleanupSubscriptionsAndTimers()
        {
            FinishImportReveal();
            _searchDebounce?.Stop();
            if (_hookedTopLevel != null)
            {
                _hookedTopLevel.Closed -= OnHostTopLevelClosed;
                _hookedTopLevel = null;
            }
            if (_subscriptionsHooked)
            {
                Platform.WebcamTracker.Instance.StateChanged -= RefreshWebcamStatus;
                CoreMods.ModChanged -= OnModChanged;
                if (_hookedSettings != null)
                {
                    _hookedSettings.PropertyChanged -= OnWebcamSettingsChanged;
                    _hookedSettings = null;
                }
                Platform.WebcamTracker.Instance.StateChanged -= RefreshWebcamColumn;
                _subscriptionsHooked = false;
            }
        }

        internal void RefreshWebcamStatus()
        {
            if (TopLevel.GetTopLevel(this) is { PlatformImpl: null }) return;
            Helpers.WebcamStatusPresentation.Paint(this,
                "WebcamStatusChipDeeperDot", "TxtWebcamStatusChipDeeper", Platform.WebcamTracker.Instance.State);
        }

        /// <summary>ModChanged can be raised off the UI thread, so the repaint is marshalled.</summary>
        private void OnModChanged(object? sender, ModPackage mod) =>
            Dispatcher.UIThread.Post(() =>
            {
                if (!_subscriptionsHooked || TopLevel.GetTopLevel(this) is { PlatformImpl: null }) return;
                ApplyFeatureArt();
            });

        /// <summary>
        /// The two deeper.png plates, mod override first - the split of WPF's ModResourceResolver
        /// repaint across the seam. A null answer leaves the authored wash, glyph and scrim, which
        /// is what the resolver's own null path does.
        /// </summary>
        private void ApplyFeatureArt()
        {
            var art = Helpers.ModArt.TryLoad("features/deeper.png");
            if (art == null) return;

            DeeperHeroArt.Background = new ImageBrush(art)
            {
                Stretch = Stretch.UniformToFill,
                AlignmentX = AlignmentX.Right,
            };
            DeeperSideArt.Background = new ImageBrush(art) { Stretch = Stretch.UniformToFill };
            DeeperHeroWash.IsVisible = false; // WPF DeeperTabView.xaml:336: the art alone, no wash under it
        }

        // WPF's IsVisibleChanged -> OnDeeperTabVisibilityChanged is the shell's SwitchTabFx here.

        /// <summary>WPF's <c>Window.GetWindow(this) as MainWindow</c>, written the way every other
        /// ported tab writes it (PlayTabView.axaml.cs:56).</summary>
        private MainShellWindow? Owner => TopLevel.GetTopLevel(this) as MainShellWindow;

        private DeeperTabViewModel? ViewModel => DataContext as DeeperTabViewModel;

        /// <summary>WPF RefreshDeeperWebcamColumn: both launchers show the same camera state.</summary>
        internal void RefreshWebcamColumn()
        {
            if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(RefreshWebcamColumn); return; }
            if (ViewModel == null || TopLevel.GetTopLevel(this) is { PlatformImpl: null }) return;
            ViewModel.RefreshWebcamColumn();
            bool consented = WebcamConsent.IsCurrent(CoreSettings.Current);
            DeeperWebcamConsentCard.Background = new SolidColorBrush(consented
                ? Color.FromArgb(0x1A, 0x4A, 0xDE, 0x80) : Color.FromArgb(0x1A, 0xFF, 0xD0, 0x80));
            DeeperWebcamConsentCard.BorderBrush = new SolidColorBrush(consented
                ? Color.FromRgb(0x4A, 0xDE, 0x80) : Color.FromRgb(0xFF, 0xD0, 0x80));
            BtnDeeperWebcamStartStopTracker.Content = Platform.WebcamTracker.Instance.IsRunning ? "Stop tracker" : "Start tracker";
        }


        private static EnhancementLibraryEntry? EntryOf(object? sender) =>
            ((sender as Control)?.DataContext as DeeperLibraryRowVm)?.Entry;

        private void DeeperRow_MouseEnter(object? sender, PointerEventArgs e) => Owner?.OnDeeperRowHover(sender as Control, true);
        private void DeeperRow_MouseLeave(object? sender, PointerEventArgs e) => Owner?.OnDeeperRowHover(sender as Control, false);

        /// <summary>WPF DeeperRow_Click (MainWindow.DeeperHub.cs:537): one left click selects the row
        /// AND opens it in the editor; the right button belongs to the context menu.</summary>
        private void DeeperRow_Click(object? sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton != MouseButton.Left || EntryOf(sender) is not { } entry) return;
            ViewModel?.Select(entry.FilePath);
            this.FindControl<ItemsControl>("DeeperLibraryList")?.Focus();
            Owner?.OpenDeeperFile(entry.FilePath);
        }

        private void DeeperRowMenuOpen_Click(object? sender, RoutedEventArgs e)
        {
            if (EntryOf(sender) is { } entry) Owner?.OpenDeeperFile(entry.FilePath);
        }

        private void DeeperRowMenuReveal_Click(object? sender, RoutedEventArgs e)
        {
            if (EntryOf(sender) is { } entry) MainShellWindow.RevealDeeperFile(entry.FilePath);
        }

        private async void DeeperRowMenuCopyPath_Click(object? sender, RoutedEventArgs e)
        {
            if (EntryOf(sender) is not { } entry || TopLevel.GetTopLevel(this)?.Clipboard is not { } clip) return;
            try { await clip.SetTextAsync(DeeperTabViewModel.FullPath(entry.FilePath)); }
            catch (Exception ex) { Serilog.Log.Debug("Deeper: copy path failed: {Error}", ex.Message); }
        }

        /// <summary>WPF DeeperLibraryList_PreviewKeyDown: Enter opens, Delete deletes, Up/Down move.</summary>
        private void DeeperLibraryList_KeyDown(object? sender, KeyEventArgs e)
        {
            if (ViewModel is not { } model) return;
            switch (e.Key)
            {
                case Key.Enter when model.SelectedEntry is { } open:
                    Owner?.OpenDeeperFile(open.FilePath); e.Handled = true; break;
                case Key.Delete when model.SelectedEntry is { } gone:
                    Owner?.DeleteDeeperLibraryEntry(gone); e.Handled = true; break;
                case Key.Up: ScrollToRow(model.MoveSelection(-1)); e.Handled = true; break;
                case Key.Down: ScrollToRow(model.MoveSelection(+1)); e.Handled = true; break;
            }
        }

        private DispatcherTimer? _revealTimer;

        /// <summary>WPF RevealDeeperLibraryRow: scroll to the existing filtered row and flash
        /// it for 1.8 seconds. A rescan preserves the highlight until the timer ends.</summary>
        internal void RevealLibraryRow(string path)
        {
            if (ViewModel is not { } model || !model.FilteredEntries.Any(r => DeeperTabViewModel.PathsEqual(r.Entry.FilePath, path))) return;
            _revealTimer?.Stop();
            var index = model.Highlight(path);
            Dispatcher.UIThread.Post(() => ScrollToRow(index), DispatcherPriority.Loaded);
            _revealTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1800) };
            _revealTimer.Tick += (_, _) => FinishImportReveal();
            _revealTimer.Start();
        }

        internal void FinishImportReveal() { _revealTimer?.Stop(); ViewModel?.Highlight(null); }

        private void ScrollToRow(int index)
        {
            if (index >= 0) this.FindControl<ItemsControl>("DeeperLibraryList")?.ContainerFromIndex(index)?.BringIntoView();
        }

        /// <summary>WPF DeeperTab_PreviewKeyDown: Ctrl+F anywhere on the tab focuses the search box.</summary>
        private void DeeperTab_KeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key != Key.F || !e.KeyModifiers.HasFlag(KeyModifiers.Control)
                || !DeeperFullBody.IsVisible || TxtDeeperSearch is not { } box) return;
            box.Focus();
            box.SelectAll();
            e.Handled = true;
        }

        private void BtnDeeperCatalogue_Click(object? sender, RoutedEventArgs e)
            => _ = Platform.ExternalOpener.OpenAsync(TopLevel.GetTopLevel(this), MainShellWindow.DeeperCatalogueUrl);
        private void BtnDeeperImport_Click(object? sender, RoutedEventArgs e) => Owner?.BtnDeeperImport_Click();
        private void BtnDeeperNewEnhancement_Click(object? sender, RoutedEventArgs e)
            => Owner?.BtnDeeperNewEnhancement_Click(sender, e);
        private void BtnDeeperOpenLibraryFolder_Click(object? sender, RoutedEventArgs e) => Owner?.OpenDeeperLibraryFolder();
        private void BtnDeeperOpenPlayer_Click(object? sender, RoutedEventArgs e) => Owner?.BtnDeeperOpenPlayer_Click();
        // ---- Play-only view (MainShellWindow.DeeperPlayView.cs) ----
        private void CmbDeeperPlayFile_SelectionChanged(object? sender, SelectionChangedEventArgs e) => Owner?.CmbDeeperPlayFile_SelectionChanged(sender, e);
        private void BtnDeeperPlayBrowse_Click(object? sender, RoutedEventArgs e) => Owner?.BtnDeeperPlayBrowse_Click(sender, e);
        private void BtnDeeperPlayStart_Click(object? sender, RoutedEventArgs e) => Owner?.BtnDeeperPlayStart_Click(sender, e);
        private void BtnDeeperOpenFullLayout_Click(object? sender, RoutedEventArgs e) => Owner?.BtnDeeperOpenFullLayout_Click(sender, e);
        private void BtnDeeperBackToPlayView_Click(object? sender, RoutedEventArgs e) => Owner?.BtnDeeperBackToPlayView_Click(sender, e);
        private void BtnDeeperTutorial_Click(object? sender, RoutedEventArgs e) => Owner?.StartDeeperTabTutorial();
        // WPF MainWindow.BlinkTrainer.cs:1410: both setup cards use the same handlers.
        private BlinkTrainerTabView? WebcamActions => Owner?.Named<BlinkTrainerTabView>("BlinkTrainerTab");
        private void BtnDeeperWebcamCalibrate_Click(object? sender, RoutedEventArgs e)
            => WebcamActions?.BtnBlinkTrainerCalibrate_Click(sender, e);
        private void BtnDeeperWebcamManageConsent_Click(object? sender, RoutedEventArgs e)
            => WebcamActions?.BtnBlinkTrainerManageConsent_Click(sender, e);
        private void BtnDeeperWebcamQuickRecal_Click(object? sender, RoutedEventArgs e)
            => WebcamActions?.BtnBlinkTrainerQuickRecal_Click(sender, e);
        private void BtnDeeperWebcamRevokeConsent_Click(object? sender, RoutedEventArgs e)
            => WebcamActions?.BtnBlinkTrainerRevokeConsent_Click(sender, e);
        private void BtnDeeperWebcamStartStopTracker_Click(object? sender, RoutedEventArgs e)
            => WebcamActions?.BtnBlinkTrainerStartStopTracker_Click(sender, e);

        private void OnWebcamSettingsChanged(object? sender, PropertyChangedEventArgs e)
        {
            // One revoke sets ~6 Webcam* settings; coalesce them into a single refresh.
            if (e.PropertyName?.StartsWith("Webcam", StringComparison.Ordinal) == true && !_webcamRefreshQueued)
            {
                _webcamRefreshQueued = true;
                Dispatcher.UIThread.Post(() =>
                {
                    _webcamRefreshQueued = false;
                    if (!_subscriptionsHooked || TopLevel.GetTopLevel(this) is { PlatformImpl: null }) return;
                    RefreshWebcamColumn();
                });
            }
        }
        private bool _webcamRefreshQueued;
        private void BtnDeeperWelcomeDismiss_Click(object? sender, RoutedEventArgs e) => Owner?.DismissDeeperWelcomeCard();
        private void BtnDeeperWelcomeDemo_Click(object? sender, RoutedEventArgs e) => Owner?.BtnDeeperWelcomeDemo_Click();
        private void BtnDeeperWelcomeTour_Click(object? sender, RoutedEventArgs e) => Owner?.BtnDeeperWelcomeTour_Click();
        private void BtnOpenDeviceSettings_Click(object? sender, RoutedEventArgs e)
            => Owner?.OpenDeviceSettings();

        private void DeeperPillAll_Click(object? sender, RoutedEventArgs e)
        {
            ViewModel?.SetMediaType(DeeperFilter.MediaTypeFilter.All);
            RefreshPills();
        }

        private void DeeperPillAudio_Click(object? sender, RoutedEventArgs e)
        {
            ViewModel?.SetMediaType(DeeperFilter.MediaTypeFilter.Audio);
            RefreshPills();
        }

        private void DeeperPillVideo_Click(object? sender, RoutedEventArgs e)
        {
            ViewModel?.SetMediaType(DeeperFilter.MediaTypeFilter.Video);
            RefreshPills();
        }

        private void DeeperPillHaptics_Click(object? sender, RoutedEventArgs e)
        {
            ViewModel?.ToggleHaptics();
            RefreshPills();
        }

        private void DeeperPillWebcam_Click(object? sender, RoutedEventArgs e)
        {
            ViewModel?.ToggleWebcam();
            RefreshPills();
        }

        private void RefreshPills()
        {
            if (ViewModel is not { } model) return;
            BtnDeeperPillAll.IsChecked = model.MediaType == DeeperFilter.MediaTypeFilter.All;
            BtnDeeperPillVideo.IsChecked = model.MediaType == DeeperFilter.MediaTypeFilter.Video;
            BtnDeeperPillAudio.IsChecked = model.MediaType == DeeperFilter.MediaTypeFilter.Audio;
            BtnDeeperPillHaptics.IsChecked = model.Haptics;
            BtnDeeperPillWebcam.IsChecked = model.Webcam;
        }

        private void DeeperRowDelete_Click(object? sender, RoutedEventArgs e)
        {
            if (EntryOf(sender) is not { } entry) return;
            e.Handled = true;
            Owner?.DeleteDeeperLibraryEntry(entry);
        }

        private void DeeperRowPlay_Click(object? sender, RoutedEventArgs e)
        {
            if (EntryOf(sender) is not { } entry) return;
            e.Handled = true;
            Owner?.PlayDeeperLibraryEntry(entry.FilePath);
        }
        // WPF MainWindow.DeeperHub.cs:704.
        private void DeeperRowSubmit_Click(object? sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.DataContext is not DeeperLibraryRowVm row || Owner is not { } shell) return;
            e.Handled = true;
            _ = shell.SubmitDeeperLibraryEntryAsync(row.Entry);
        }
        // WPF MainWindow.DeeperHub.cs:147-148, MainWindow.DeeperHub.cs:417-433.
        private global::Avalonia.Threading.DispatcherTimer? _searchDebounce;
        private void DeeperSearch_TextChanged(object? sender, TextChangedEventArgs e)
        {
            var text = sender is TextBox box ? box.Text : TxtDeeperSearch?.Text;
            _searchDebounce ??= new global::Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            _searchDebounce.Stop();
            ViewModel?.StageSearch(text);
            _searchDebounce.Tick -= ApplySearch;
            _searchDebounce.Tick += ApplySearch;
            _searchDebounce.Start();
        }

        /// <summary>Test seam: the pending 150 ms debounce fires now (WPF search debounce).</summary>
        internal bool FlushSearchDebounce()
        {
            if (_searchDebounce is not { IsEnabled: true } t || t.Interval != TimeSpan.FromMilliseconds(150)) return false;
            ApplySearch(null, EventArgs.Empty);
            return true;
        }

        private void ApplySearch(object? sender, EventArgs e)
        {
            _searchDebounce?.Stop();
            ViewModel?.Refresh();
        }

        private void DeeperSort_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (sender is ComboBox combo && combo.SelectedItem is ComboBoxItem item && item.Tag is string tag)
            {
                ViewModel?.SetSort(tag);
                RefreshSortDirection();
            }
        }

        private void DeeperSortDir_Click(object? sender, RoutedEventArgs e)
        {
            ViewModel?.ToggleSortDirection();
            RefreshSortDirection();
        }

        private void RefreshSortDirection()
        {
            if (ViewModel is { } model && DeeperSortDirGlyph is { } glyph)
                glyph.Kind = model.SortDirectionGlyph;
        }
    }

    /// <summary>Read-only local library state for the hub. The shell asks this model to reload;
    /// all file parsing and filtering is shared in <see cref="DeeperLocalLibrary"/>.</summary>
    public sealed class DeeperTabViewModel : INotifyPropertyChanged
    {
        private readonly List<EnhancementLibraryEntry> _allEntries = new();
        private string _search = "";
        private DeeperFilter.MediaTypeFilter _mediaType;
        private bool _haptics;
        private bool _webcam;
        private DeeperFilter.SortMode _sort = DeeperFilter.SortMode.Recent;
        private bool _descending = DeeperFilter.DefaultDescending(DeeperFilter.SortMode.Recent);

        // The shell/visual-tree attach owns the first scan. Keeping construction cheap prevents
        // the first show from enumerating the folder twice (the standalone renderer still scans
        // from OnAttachedToVisualTree when it has no shell owner).
        public DeeperTabViewModel() { }

        public event PropertyChangedEventHandler? PropertyChanged;
        internal IReadOnlyList<EnhancementLibraryEntry> AllEntries => _allEntries;
        public ObservableCollection<DeeperLibraryRowVm> FilteredEntries { get; } = new();
        public DeeperFilter.MediaTypeFilter MediaType => _mediaType;
        public bool Haptics => _haptics;
        public bool Webcam => _webcam;
        // WPF MainWindow.DeeperHub.cs:383-403 + EnhancementLibrary.ScanLibrary: a scan that fails logs and lists what
        // it read, so an unreadable folder reads as the plain empty library (the import toast names it, :772).
        public bool ShowLibraryEmpty => FilteredEntries.Count == 0;
        // WPF MainWindow.DeeperHub.cs:383-403: no actions for filtered-out files.
        public bool ShowLibraryEmptyActions => _allEntries.Count == 0;
        public string LibraryEmptyText => Loc.Get(_allEntries.Count == 0 ? "deeper_library_empty" : "deeper_hub_empty_filtered");
        public string LibraryCountText => FilteredEntries.Count == _allEntries.Count
            ? Loc.GetF("deeper_library_count_fmt", _allEntries.Count)
            : Loc.GetF("deeper_library_count_shown_fmt", _allEntries.Count, FilteredEntries.Count);
        public int PillAllCount => CurrentPillCounts.All;
        public int PillVideoCount => CurrentPillCounts.Video;
        public int PillAudioCount => CurrentPillCounts.Audio;
        public int PillHapticsCount => CurrentPillCounts.Haptics;
        public int PillWebcamCount => CurrentPillCounts.Webcam;
        public IconKind SortDirectionGlyph => _descending ? IconKind.ChevronDown : IconKind.ChevronUp;

        private DeeperFilter.Criteria CurrentCriteria()
            => new((_search ?? "").Trim(), _mediaType, _haptics, _webcam);

        private DeeperFilter.PillCounts CurrentPillCounts
            => DeeperFilter.CountPills(_allEntries, CurrentCriteria());

        public void ReloadLibrary(bool probeDurations = false)
        {
            var result = DeeperLocalLibrary.Scan();
            _allEntries.Clear();
            // A row in its undo grace period stays hidden although the file is still on disk
            // (WPF MainWindow.DeeperHub.cs:733).
            _allEntries.AddRange(result.Entries.Where(e => !PendingDeletes.ContainsKey(FullPath(e.FilePath))));
            ApplyFilter();
            // WPF MainWindow.TabNavigation.cs:480 and MainWindow.DeeperHub.cs:741: only a
            // visible door starts parsing. Hidden attachment/imports still rebuild the index.
            if (probeDurations && !_probingDurations) DurationBackfill = ProbeDurationsAsync();
        }

        /// <summary>The running duration backfill, so tests await it instead of sleeping.</summary>
        internal System.Threading.Tasks.Task DurationBackfill { get; private set; } = System.Threading.Tasks.Task.CompletedTask;

        // WPF MainWindow.DeeperHub.cs:814-859: local, sequential, once per source, batches of five.
        private bool _probingDurations;
        private readonly HashSet<string> _durationTried = new(StringComparer.OrdinalIgnoreCase);
        internal static Func<string, System.Threading.Tasks.Task<double?>> DurationProbe = ProbeLocalDurationAsync;

        private static async System.Threading.Tasks.Task<double?> ProbeLocalDurationAsync(string path)
        {
            // ponytail: LibVLC parse-only handles both media types on every OS; no playback/device is opened.
            return await System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    Serilog.Log.Debug("Deeper duration probe: {File}", System.IO.Path.GetFileName(path));
                    var vlc = Platform.LibVlcAudio.Shared;
                    if (vlc == null) return (double?)null;
                    using var media = new LibVLCSharp.Shared.Media(vlc, path, LibVLCSharp.Shared.FromType.FromPath);
                    var status = await Platform.LibVlcAudio.ParseAsync(media, LibVLCSharp.Shared.MediaParseOptions.ParseLocal, 5000);
                    return status == LibVLCSharp.Shared.MediaParsedStatus.Done && media.Duration > 0
                        ? media.Duration / 1000.0 : (double?)null;
                }
                catch (Exception ex) { Serilog.Log.Debug(ex, "Deeper duration probe failed"); return null; }
            });
        }

        internal async System.Threading.Tasks.Task ProbeDurationsAsync()
        {
            if (_probingDurations) return;
            _probingDurations = true;
            try
            {
                while (true)
                {
                    var pending = _allEntries.Where(e => e.DurationSeconds <= 0
                        && !_durationTried.Contains(e.MediaSource) && MediaDurationCache.IsProbeable(e.MediaSource))
                        .Select(e => e.MediaSource).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    if (pending.Count == 0) break;
                    var found = 0;
                    foreach (var source in pending)
                    {
                        _durationTried.Add(source);
                        double? seconds = MediaDurationCache.TryGetCached(source, out var cached)
                            ? cached : await DurationProbe(source);
                        if (seconds is not > 0 || !double.IsFinite(seconds.Value)) continue;
                        MediaDurationCache.Remember(source, seconds.Value);
                        foreach (var entry in _allEntries.Where(e => e.DurationSeconds <= 0
                            && string.Equals(e.MediaSource, source, StringComparison.OrdinalIgnoreCase)))
                            entry.DurationSeconds = seconds.Value;
                        if (++found % 5 == 0) ApplyFilter();
                    }
                    if (found % 5 != 0) ApplyFilter();
                }
            }
            catch (Exception ex) { Serilog.Log.Debug(ex, "Deeper duration backfill failed"); }
            finally { _probingDurations = false; }
        }

        /// <summary>Full path -> start timestamp of a delete waiting out its undo grace (the shell
        /// owns the clock and the commit).</summary>
        internal Dictionary<string, long> PendingDeletes { get; } = new(StringComparer.OrdinalIgnoreCase);

        private string? _highlightedPath;
        internal int Highlight(string? path)
        {
            _highlightedPath = path;
            var index = -1;
            for (var i = 0; i < FilteredEntries.Count; i++)
            {
                FilteredEntries[i].IsHighlighted = PathsEqual(FilteredEntries[i].Entry.FilePath, path);
                if (FilteredEntries[i].IsHighlighted) index = i;
            }
            return index;
        }

        private string? _selectedPath;

        /// <summary>Rebuilds the rows without a rescan - a submission badge changed.</summary>
        public void Refresh() => ApplyFilter();

        // WPF MainWindow.DeeperSubmissions.cs:162-164: search the full library, even hidden rows.
        internal EnhancementLibraryEntry? FindEntry(string path) =>
            _allEntries.FirstOrDefault(entry => PathsEqual(entry.FilePath, path));

        internal EnhancementLibraryEntry? SelectedEntry => FilteredEntries.FirstOrDefault(r => r.IsSelected)?.Entry;

        /// <summary>WPF SelectDeeperRow (MainWindow.DeeperHub.cs:673). Returns the row index or -1.</summary>
        internal int Select(string? path)
        {
            _selectedPath = path;
            var index = -1;
            for (var i = 0; i < FilteredEntries.Count; i++)
            {
                FilteredEntries[i].IsSelected = PathsEqual(FilteredEntries[i].Entry.FilePath, path);
                if (FilteredEntries[i].IsSelected) index = i;
            }
            return index;
        }

        /// <summary>WPF MoveDeeperSelection: Up/Down from nothing lands on the first/last row.</summary>
        internal int MoveSelection(int delta)
        {
            if (FilteredEntries.Count == 0) return -1;
            var cur = -1;
            for (var i = 0; i < FilteredEntries.Count; i++) if (FilteredEntries[i].IsSelected) cur = i;
            var next = cur < 0 ? (delta > 0 ? 0 : FilteredEntries.Count - 1)
                               : Math.Clamp(cur + delta, 0, FilteredEntries.Count - 1);
            return Select(FilteredEntries[next].Entry.FilePath);
        }

        internal static string FullPath(string path)
        {
            try { return Path.GetFullPath(path); } catch { return path; }
        }

        internal static bool PathsEqual(string? a, string? b) =>
            !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b)
            && string.Equals(FullPath(a), FullPath(b), StringComparison.OrdinalIgnoreCase);

        internal void StageSearch(string? search) => _search = search ?? "";

        public void SetSearch(string? search)
        {
            StageSearch(search);
            ApplyFilter();
        }

        public void SetMediaType(DeeperFilter.MediaTypeFilter type)
        {
            _mediaType = type;
            ApplyFilter();
        }

        public void ToggleHaptics()
        {
            _haptics = !_haptics;
            ApplyFilter();
        }

        public void ToggleWebcam()
        {
            _webcam = !_webcam;
            ApplyFilter();
        }

        public void SetSort(string tag)
        {
            _sort = tag switch
            {
                "name" => DeeperFilter.SortMode.Name,
                "creator" => DeeperFilter.SortMode.Creator,
                "duration" => DeeperFilter.SortMode.Duration,
                _ => DeeperFilter.SortMode.Recent,
            };
            _descending = DeeperFilter.DefaultDescending(_sort);
            ApplyFilter();
        }

        public void ToggleSortDirection()
        {
            _descending = !_descending;
            ApplyFilter();
        }

        private void ApplyFilter()
        {
            var criteria = CurrentCriteria();
            var rows = DeeperFilter.Sort(
                _allEntries.Where(entry => DeeperFilter.Matches(entry, criteria)), _sort, _descending);
            FilteredEntries.Clear();
            foreach (var entry in rows)
            {
                var row = BuildRow(entry);
                row.IsSelected = PathsEqual(entry.FilePath, _selectedPath);
                row.IsHighlighted = PathsEqual(entry.FilePath, _highlightedPath);
                FilteredEntries.Add(row);
            }
            Notify(nameof(LibraryCountText), nameof(ShowLibraryEmpty), nameof(ShowLibraryEmptyActions), nameof(LibraryEmptyText),
                nameof(PillAllCount), nameof(PillVideoCount), nameof(PillAudioCount),
                nameof(PillHapticsCount), nameof(PillWebcamCount),
                nameof(SortDirectionGlyph));
        }

        /// <summary>WPF MainWindow.DeeperHub.cs:203-221: an auto-tag chip reads its localised name ("Haptics", "Webcam") on
        /// its own house chip colour, in TextLight; an unknown tag keeps its id on the Deeper accent at 20 %. A missing
        /// key costs one chip's colour, never the row (WPF RowBrush).</summary>
        internal static DeeperAutoTagVm AutoTag(string tag)
        {
            var (glyph, key, bgKey) = tag switch
            {
                EnhancementAutoTagger.TagHaptics => (IconKind.PhoneVibrate, "deeper_library_autotag_haptics", "DeeperHubHapticsChipBgBrush"),
                EnhancementAutoTagger.TagWebcam => (IconKind.Camera, "deeper_library_autotag_webcam", "DeeperHubWebcamChipBgBrush"),
                _ => (IconKind.Circle, "", "DeeperAccentTransparent20Brush"),
            };
            return new DeeperAutoTagVm
            {
                Glyph = glyph,
                Label = string.IsNullOrEmpty(key) ? tag : Loc.Get(key),
                Background = RowBrush(bgKey, Brushes.Transparent),
                Foreground = RowBrush("TextLightBrush", Brushes.White),
            };
        }

        // ActualThemeVariant is a UI-thread property; a library reload off it (tests, a background refresh) looks the
        // brush up without a variant, which finds the same theme brushes (they live outside the theme dictionaries).
        private static IBrush RowBrush(string key, IBrush fallback) =>
            global::Avalonia.Application.Current is { } app
            && app.TryGetResource(key, Dispatcher.UIThread.CheckAccess() ? app.ActualThemeVariant : null, out var v) && v is IBrush b
                ? b : fallback;

        private static DeeperLibraryRowVm BuildRow(EnhancementLibraryEntry entry)
        {
            var isAudio = string.Equals(entry.MediaType, MediaTypes.Audio, StringComparison.OrdinalIgnoreCase);
            var tags = (entry.AutoTags ?? new List<string>()).Select(AutoTag).ToList();
            var source = DescribeSource(entry.MediaSource);
            // WPF MainWindow.DeeperHub.cs:225,262-266.
            var eligible = MainShellWindow.IsCatalogueEligible(entry);
            var hasAuth = !string.IsNullOrEmpty(CoreSettings.Current.AuthToken);
            var badge = ResolveSubmissionBadge(entry);
            return new DeeperLibraryRowVm
            {
                ShowSubmissionBadge = badge.Show,
                SubmissionBadgeGlyph = badge.Glyph,
                SubmissionBadgeLabel = badge.Label,
                SubmissionBadgeBg = badge.Bg,
                SubmissionBadgeFg = badge.Fg,
                SubmissionBadgeTooltip = badge.Tip,
                ShowSubmitButton = eligible,
                SubmitEnabled = eligible && hasAuth,
                SubmitTooltip = Loc.Get(hasAuth
                    ? "deeper_library_submit_tooltip"
                    : "deeper_library_submit_button_disabled_tooltip"),
                Entry = entry,
                Name = entry.Name,
                MediaTypeIcon = isAudio ? IconKind.MusicNote2 : IconKind.Video,
                // WPF MainWindow.DeeperHub.cs:199-201, 235: the theme's type-badge brushes (#40 alpha).
                MediaTypeBadgeBg = RowBrush(isAudio ? "DeeperHubAudioBadgeBgBrush" : "DeeperHubVideoBadgeBgBrush", Brushes.Transparent),
                CreatorDisplay = entry.Creator,
                ShowCreator = !string.IsNullOrEmpty(entry.Creator),
                // WPF MainWindow.DeeperHub.cs:248: the shared VR tag when the row's HypnoTube video has VR in the day's index.
                ShowVr = App.Vr?.Index.HasVr(entry.MediaSource) == true,
                MediaSourceGlyph = source.Glyph,
                MediaSourceLabel = source.Label,
                MediaSourceTooltip = source.Glyph == IconKind.Warning ? Loc.Get("deeper_hub_tip_media_missing") : source.Label,
                DurationDisplay = entry.DurationSeconds > 0 ? MediaDurationCache.Format(entry.DurationSeconds) : "",
                ShowDuration = entry.DurationSeconds > 0,
                // WPF MainWindow.DeeperHub.cs:273-294: the Deeper accent for a URL or a present file, TextMuted for a missing one.
                MediaSourceBrush = RowBrush(source.Exists ? "DeeperAccentBrush" : "TextMutedBrush", Brushes.Gray),
                ShowMediaSource = !string.IsNullOrEmpty(source.Label),
                TimestampDisplay = FormatRelativeTime(entry.LastModified),
                ShowTimestamp = entry.LastModified != default,
                Tags = tags,
                ShowTags = tags.Count > 0,
            };
        }

        // WPF MainWindow.DeeperHub.cs:299-347: the toast palette, translucent pill + solid text.
        private static readonly IBrush SubPublishedBg = new ImmutableSolidColorBrush(Color.Parse("#334CAF50"));
        private static readonly IBrush SubPendingBg = new ImmutableSolidColorBrush(Color.Parse("#33FFB347"));
        private static readonly IBrush SubRejectedBg = new ImmutableSolidColorBrush(Color.Parse("#33FF6B6B"));
        private static readonly IBrush SubPublishedFg = new ImmutableSolidColorBrush(Color.Parse("#7BE08A"));
        private static readonly IBrush SubPendingFg = new ImmutableSolidColorBrush(Color.Parse("#FFC97A"));
        private static readonly IBrush SubRejectedFg = new ImmutableSolidColorBrush(Color.Parse("#FF9B9B"));

        /// <summary>The row's catalogue-submission pill from AppSettings.DeeperSubmissions, keyed by
        /// canonical path; hidden when this file was never submitted.</summary>
        internal static (bool Show, IconKind Glyph, string Label, IBrush Bg, IBrush Fg, string Tip)
            ResolveSubmissionBadge(EnhancementLibraryEntry entry)
        {
            var subs = CoreSettings.Current.DeeperSubmissions;
            if (subs == null || !subs.TryGetValue(MainShellWindow.CanonicalCataloguePathKey(entry.FilePath), out var rec) || rec == null)
                return (false, IconKind.Info, "", Brushes.Transparent, Brushes.White, "");
            return (rec.Status ?? "").ToLowerInvariant() switch
            {
                "approved" or "published" => (true, IconKind.CheckmarkCircle, Loc.Get("deeper_submission_badge_published"),
                    SubPublishedBg, SubPublishedFg, Loc.Get("deeper_submission_badge_published_tip")),
                "rejected" => (true, IconKind.Warning, Loc.Get("deeper_submission_badge_rejected"),
                    SubRejectedBg, SubRejectedFg, Loc.Get("deeper_submission_badge_rejected_tip")),
                _ => (true, IconKind.HourglassHalf, Loc.Get("deeper_submission_badge_pending"),
                    SubPendingBg, SubPendingFg, Loc.Get("deeper_submission_badge_pending_tip")),
            };
        }

        private static (string Label, IconKind Glyph, bool Exists) DescribeSource(string source)
        {
            if (string.IsNullOrWhiteSpace(source)) return ("", IconKind.Info, false);
            if (Uri.TryCreate(source, UriKind.Absolute, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                return (uri.Host, IconKind.Globe, true);
            var name = Path.GetFileName(source);
            if (string.IsNullOrEmpty(name)) name = source;
            var exists = false;
            try { exists = File.Exists(source); } catch { }
            return (name, exists ? IconKind.Checkmark : IconKind.Warning, exists);
        }

        private static string FormatRelativeTime(DateTime when)
        {
            if (when == default) return "";
            var diff = DateTime.Now - when;
            if (diff.TotalMinutes < 1) return Loc.Get("deeper_hub_time_just_now");
            if (diff.TotalHours < 1) return Loc.GetF("deeper_hub_time_minutes_ago", (int)diff.TotalMinutes);
            if (diff.TotalDays < 1) return Loc.GetF("deeper_hub_time_hours_ago", (int)diff.TotalHours);
            if (diff.TotalDays < 7) return Loc.GetF("deeper_hub_time_days_ago", (int)diff.TotalDays);
            if (diff.TotalDays < 31) return Loc.GetF("deeper_hub_time_weeks_ago", (int)(diff.TotalDays / 7));
            if (diff.TotalDays < 365) return Loc.GetF("deeper_hub_time_months_ago", (int)(diff.TotalDays / 30));
            return Loc.GetF("deeper_hub_time_years_ago", (int)(diff.TotalDays / 365));
        }

        private void Notify(params string[] names)
        {
            foreach (var name in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        internal void RefreshWebcamColumn() => Notify(nameof(ConsentStatusText), nameof(ConsentButtonText),
            nameof(ShowRevokeConsent), nameof(CalibrationStatusText));

        private bool Consented => WebcamConsent.IsCurrent(CoreSettings.Current);
        public string ConsentStatusText => Loc.Get(Consented ? "blink_trainer_consent_granted" : "blink_trainer_consent_required");
        public string ConsentButtonText => Loc.Get(Consented ? "blink_trainer_consent_manage" : "blink_trainer_consent_grant");
        public bool ShowRevokeConsent => Consented;
        public string CalibrationStatusText
        {
            get
            {
                var cal = Platform.WebcamTracker.Instance.Calibration;
                return cal?.MonitorBounds?.DeviceName is { Length: > 0 } device
                    ? Loc.GetF("blink_trainer_calibration_calibrated_format", device)
                    : Loc.Get(cal == null ? "blink_trainer_calibration_none" : "blink_trainer_calibration_outdated");
            }
        }
    }

    /// <summary>
    /// The Avalonia twin of MainWindow.DeeperHub.cs's DeeperLibraryRowVm. Pre-computed strings +
    /// brushes so the DataTemplate stays pure-bind. Two shape changes, both forced: WPF's
    /// <c>Visibility</c> becomes <c>bool</c> (Avalonia binds IsVisible directly), and the two
    /// two-<c>Run</c> TextBlocks become one pre-joined string, since an Avalonia
    /// <c>Run</c> takes a literal rather than a binding. The shared Core Entry is carried on the
    /// row VM so future head action handlers can consume the same parsed record.
    /// </summary>
    public sealed class DeeperLibraryRowVm : INotifyPropertyChanged
    {
        private bool _isHighlighted;
        public bool IsHighlighted
        {
            get => _isHighlighted;
            set
            {
                if (_isHighlighted == value) return;
                _isHighlighted = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsHighlighted)));
            }
        }
        private bool _isSelected;
        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>Keyboard/click selection; the row template paints it (WPF DataTrigger IsSelected).</summary>
        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value) return;
                _isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }

        public EnhancementLibraryEntry Entry { get; init; } = new();
        public string Name { get; init; } = "";
        public IconKind MediaTypeIcon { get; init; } = IconKind.Video;
        public IBrush MediaTypeBadgeBg { get; init; } = Brushes.Transparent;
        public IBrush MediaTypeBadgeFg { get; init; } = Brushes.White;

        public string CreatorDisplay { get; init; } = "";
        public bool ShowCreator { get; init; }
        /// <summary>The shared VR tag: the row's HypnoTube video has VR in the day's index.</summary>
        public bool ShowVr { get; init; }

        public string MediaSourceLabel { get; init; } = "";
        public string MediaSourceTooltip { get; init; } = "";
        public string DurationDisplay { get; init; } = "";
        public bool ShowDuration { get; init; }
        public IconKind MediaSourceGlyph { get; init; } = IconKind.Info;
        public IBrush MediaSourceBrush { get; init; } = Brushes.Gray;
        public bool ShowMediaSource { get; init; }

        public string TimestampDisplay { get; init; } = "";
        public bool ShowTimestamp { get; init; }

        public List<DeeperAutoTagVm> Tags { get; init; } = new();
        public bool ShowTags { get; init; }

        public bool ShowSubmissionBadge { get; init; }
        public IconKind SubmissionBadgeGlyph { get; init; } = IconKind.Info;
        public string SubmissionBadgeLabel { get; init; } = "";
        public IBrush SubmissionBadgeBg { get; init; } = Brushes.Transparent;
        public IBrush SubmissionBadgeFg { get; init; } = Brushes.White;
        public string SubmissionBadgeTooltip { get; init; } = "";

        public bool ShowSubmitButton { get; init; }
        public bool SubmitEnabled { get; init; }
        public string SubmitTooltip { get; init; } = "";
    }

    public sealed class DeeperAutoTagVm
    {
        public IconKind Glyph { get; init; } = IconKind.Camera;
        public string Label { get; init; } = "";
        public IBrush Background { get; init; } = Brushes.Transparent;
        public IBrush Foreground { get; init; } = Brushes.White;
    }
}
