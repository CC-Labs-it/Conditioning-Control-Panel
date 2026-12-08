// PORTED from ConditioningControlPanel/MainWindow/MainWindow.DeeperPlayView.cs.
// One tab, two layouts: every ShowTab("deeper") lands on the play-only view (file picker,
// read-only effect heat strip, one-click Play button). Full editor layout (library tools,
// editor, import, catalogue, publishing, webcam setup) is reached via ShowDeeperEditorLayout:
// the play view's editor link, the Home mosaic's DEEPER EDITOR tile, the tutorial and the
// catalogue flows that reveal library rows.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Deeper;
using ConditioningControlPanel.Services.Safety;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        /// <summary>Test seam for the play-only Browse file picker (mirrors DeeperImportPicker).</summary>
        internal static Func<MainShellWindow, Task<string?>> DeeperPlayBrowsePicker = PickDeeperPlayFileAsync;

        /// <summary>Set by <see cref="ShowDeeperEditorLayout"/> for the very next show only.</summary>
        private bool _deeperFullLayoutRequested;

        /// <summary>True while the tab shows the play-only view.</summary>
        internal bool DeeperPlayOnly { get; private set; } = true;

        /// <summary>The file the play view will play (a library entry or a browsed file).</summary>
        private string? _deeperPlayPath;

        /// <summary>A browsed file outside the library, kept at the top of the picker.</summary>
        private EnhancementLibraryEntry? _deeperPlayBrowsedEntry;

        private bool _deeperPlayPickerFilling;
        private bool _deeperPlayBrowseInFlight;

        /// <summary>Open the Deeper tab on its FULL layout (library, editor, import, publishing).</summary>
        internal void ShowDeeperEditorLayout()
        {
            _deeperFullLayoutRequested = true;
            ShowTab("deeper");
            // ShowTab may have refused (an unknown state, a redirect); never leave the flag armed
            // for some later, unrelated door.
            _deeperFullLayoutRequested = false;
        }

        /// <summary>Called from ShowTab's "deeper" case: which layout this visit gets.</summary>
        private void ApplyDeeperLayoutForVisit()
        {
            SetDeeperPlayOnly(!_deeperFullLayoutRequested);
            _deeperFullLayoutRequested = false;
        }

        internal void SetDeeperPlayOnly(bool playOnly)
        {
            DeeperPlayOnly = playOnly;
            var tab = Named<DeeperTabView>("DeeperTab");
            if (tab == null) return;
            try
            {
                tab.DeeperPlayView.IsVisible = playOnly;
                tab.DeeperFullBody.IsVisible = !playOnly;
                // The hero keeps its title; its tools (tutorial, import, new enhancement) are
                // editor work and leave with the full layout.
                tab.DeeperHeroActions.IsVisible = !playOnly;
                tab.BtnDeeperBackToPlayView.IsVisible = !playOnly;
                if (playOnly) RefreshDeeperPlayView();
            }
            catch (Exception ex) { Log.Debug(ex, "Deeper play view toggle failed"); }
        }

        internal void BtnDeeperOpenFullLayout_Click(object? sender, RoutedEventArgs e) => SetDeeperPlayOnly(false);

        internal void BtnDeeperBackToPlayView_Click(object? sender, RoutedEventArgs e) => SetDeeperPlayOnly(true);

        /// <summary>
        /// Refill the picker from the library scan the hub already holds (newest first) and
        /// keep the current choice when it still exists. Cheap: no disk scan of its own.
        /// </summary>
        internal void RefreshDeeperPlayView()
        {
            var tab = Named<DeeperTabView>("DeeperTab");
            if (tab == null || !DeeperPlayOnly) return;

            var all = DeeperModel?.AllEntries ?? Array.Empty<EnhancementLibraryEntry>();
            if (_deeperPlayBrowsedEntry != null && all.Any(x => DeeperTabViewModel.PathsEqual(x.FilePath, _deeperPlayBrowsedEntry.FilePath)))
                _deeperPlayBrowsedEntry = null;

            var entries = new List<EnhancementLibraryEntry>();
            if (_deeperPlayBrowsedEntry != null) entries.Add(_deeperPlayBrowsedEntry);
            entries.AddRange(all.OrderByDescending(x => x.LastModified));

            var keep = _deeperPlayPath;
            _deeperPlayPickerFilling = true;
            try
            {
                tab.CmbDeeperPlayFile.ItemsSource = entries;
                var pick = entries.FirstOrDefault(x => DeeperTabViewModel.PathsEqual(x.FilePath, keep)) ?? entries.FirstOrDefault();
                tab.CmbDeeperPlayFile.SelectedItem = pick;
                _deeperPlayPath = pick?.FilePath;
            }
            finally { _deeperPlayPickerFilling = false; }

            tab.TxtDeeperPlayEmpty.IsVisible = entries.Count == 0;
            tab.BtnDeeperPlayStart.IsEnabled = !string.IsNullOrEmpty(_deeperPlayPath);
            UpdateDeeperPlayDetails(tab.CmbDeeperPlayFile.SelectedItem as EnhancementLibraryEntry);
        }

        internal void CmbDeeperPlayFile_SelectionChanged(object? sender, global::Avalonia.Controls.SelectionChangedEventArgs e)
        {
            if (_deeperPlayPickerFilling) return;
            var tab = Named<DeeperTabView>("DeeperTab");
            var entry = tab?.CmbDeeperPlayFile.SelectedItem as EnhancementLibraryEntry;
            _deeperPlayPath = entry?.FilePath;
            if (tab != null) tab.BtnDeeperPlayStart.IsEnabled = entry != null;
            UpdateDeeperPlayDetails(entry);
        }

        /// <summary>The meta line and the heat map for the chosen file. Reads the file, never writes it.</summary>
        private void UpdateDeeperPlayDetails(EnhancementLibraryEntry? entry)
        {
            var tab = Named<DeeperTabView>("DeeperTab");
            if (tab == null) return;
            if (entry == null)
            {
                tab.TxtDeeperPlayMeta.Text = "";
                tab.TxtDeeperPlayHeatSpan.Text = "";
                tab.DeeperPlayHeat.Values = null;
                return;
            }

            Models.Deeper.Enhancement? enh = null;
            try { enh = EnhancementSerializer.LoadFromFile(entry.FilePath); }
            catch (Exception ex) { Log.Debug("Deeper play view: could not read {File}: {Error}", Path.GetFileName(entry.FilePath), ex.Message); }

            var duration = EffectHeatMap.ResolveDuration(enh, entry.DurationSeconds);
            tab.DeeperPlayHeat.Values = EffectHeatMap.Compute(enh, duration, 120);
            tab.TxtDeeperPlayHeatSpan.Text = duration > 0 ? FormatDeeperPlayTime(duration) : "";

            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(entry.Creator)) parts.Add(entry.Creator);
            parts.Add(string.Equals(entry.MediaType, Models.Deeper.MediaTypes.Audio, StringComparison.OrdinalIgnoreCase)
                ? Loc.Get("deeper_playview_type_audio")
                : Loc.Get("deeper_playview_type_video"));
            if (enh == null) parts.Add(Loc.Get("deeper_playview_unreadable"));
            tab.TxtDeeperPlayMeta.Text = string.Join("  ·  ", parts);
        }

        private static string FormatDeeperPlayTime(double seconds)
        {
            var t = TimeSpan.FromSeconds(Math.Round(seconds));
            return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
        }

        private static async Task<string?> PickDeeperPlayFileAsync(MainShellWindow owner)
        {
            var folder = CoreSettings.Current.DeeperLastDirectory;
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) folder = DeeperLocalLibrary.DefaultFolder;
            var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Loc.Get("deeper_playview_browse_title"),
                AllowMultiple = false,
                SuggestedStartLocation = await owner.StorageProvider.TryGetFolderFromPathAsync(folder),
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("Deeper enhancements") { Patterns = new[] { "*.ccpenh.json" } },
                    FilePickerFileTypes.All,
                },
            });
            return files.Select(f => f.TryGetLocalPath()).FirstOrDefault(p => !string.IsNullOrEmpty(p));
        }

        internal async void BtnDeeperPlayBrowse_Click(object? sender, RoutedEventArgs e)
        {
            if (_deeperPlayBrowseInFlight || _windowClosed || _deeperHubClosed || PlatformImpl == null) return;
            try
            {
                _deeperPlayBrowseInFlight = true;
                var panicBefore = PanicAftermath.PanicCount;
                var path = await DeeperPlayBrowsePicker(this);
                if (string.IsNullOrEmpty(path) || _windowClosed || _deeperHubClosed
                    || PlatformImpl == null || PanicAftermath.PanicCount != panicBefore) return;

                var all = DeeperModel?.AllEntries ?? Array.Empty<EnhancementLibraryEntry>();
                var inLibrary = all.FirstOrDefault(x => DeeperTabViewModel.PathsEqual(x.FilePath, path));
                if (inLibrary == null)
                {
                    // Played where it is: the play view never imports or copies (that is editor work).
                    string name = Path.GetFileName(path);
                    string creator = "", mediaType = Models.Deeper.MediaTypes.Video;
                    try
                    {
                        var enh = EnhancementSerializer.LoadFromFile(path);
                        if (!string.IsNullOrWhiteSpace(enh.Metadata?.Name)) name = enh.Metadata!.Name;
                        creator = enh.Metadata?.Creator ?? "";
                        mediaType = enh.MediaType;
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "Deeper play view: browsed file is not an enhancement");
                        ShowDeeperWarningDialog(ex.Message);
                        return;
                    }
                    _deeperPlayBrowsedEntry = new EnhancementLibraryEntry
                    {
                        FilePath = path,
                        Name = name,
                        Creator = creator,
                        MediaType = mediaType,
                        LastModified = DateTime.Now,
                    };
                }
                _deeperPlayPath = path;
                RefreshDeeperPlayView();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Deeper play view: browse picker failed");
            }
            finally
            {
                _deeperPlayBrowseInFlight = false;
            }
        }

        /// <summary>The one-click button: load the chosen file, maximise the player, start playback.</summary>
        internal void BtnDeeperPlayStart_Click(object? sender, RoutedEventArgs e)
        {
            if (_windowClosed || _deeperHubClosed || PlatformImpl == null) return;
            var path = _deeperPlayPath;
            if (string.IsNullOrEmpty(path)) return;
            if (!File.Exists(path))
            {
                if (_deeperPlayBrowsedEntry != null && DeeperTabViewModel.PathsEqual(_deeperPlayBrowsedEntry.FilePath, path))
                    _deeperPlayBrowsedEntry = null;
                ReloadDeeperLibraryFromDisk();
                return;
            }
            try { CoreBark.NotifyUiAction("deeper_player"); }
            catch (Exception ex) { Log.Debug(ex, "Deeper play view bark failed"); }
            try
            {
                // Same rule as the library row's play button: a player that already holds this
                // file is not reloaded (that would restart it from the top), only shown and started.
                bool alreadyLoaded = _deeperPlayer != null
                                     && DeeperTabViewModel.PathsEqual(_deeperPlayer.LoadedFilePath, path);
                var player = ShowOrActivateDeeperPlayer();
                if (!alreadyLoaded) player.LoadEnhancementFile(path);
                player.MaximizeAndPlayWhenReady(path);
            }
            catch (Exception ex)
            {
                ReportDeeperOpenError(ex, "Player");
            }
        }
    }
}
