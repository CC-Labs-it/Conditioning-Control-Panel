// NOT PORTED from ConditioningControlPanel/MainWindow/MainWindow.SessionIO.cs (2212 lines).
// Sorted member by member against the fifteen Core seams. SessionBtn_Edit and
// BtnCreateSession_Click are restored in PresetsTabView (EditSession / BtnCreateSession_Click) over
// Core SessionManager + SessionFileService; the rest is below.
//
// FIRST: the session rack pill (WPF MainWindow.SessionIO.cs:432-435) is live in PresetsTabView's
// rack row builder, over CreateCatalogueStatusBadge (MainShellWindow.CatalogueStatus.cs).
//
// SECOND: Services.SessionManager, SessionFileService and AssetImportService are now in Core
// (CCP.Core/Services/Session, CCP.Core/Services/Content). SessionManager owns AllSessions, the
// reload and add/remove events, DeleteSession's refusal to touch a built-in, and the disk sync;
// every member below either reads it or repaints something it changed. Models.Session IS in Core,
// which is why the FILTER half looks portable - see the next paragraph for why it is still out.
//
//   The rack - RepaintSessionRack, EnumerateRackSessions, BuildSessionRackRow, MakeRackMeta,
//   MakeRackPill, AttachRoundedClip, CreateSessionActionButton, CreateSessionDeleteButton,
//   CreateSessionRowButton, SelectSession, RefreshSessionRackSelection, HasSessionRackRow,
//   GenerateSessionTimelineDescription, RevealSessionInLibrary. The host panel for these rows
//   already exists on this head (Views/Tabs/PresetsTabView.axaml:653 - "ONE panel.
//   RepaintSessionRack clears and refills it"), so this is a real, bounded next layer.
//
//   The rack toolbar - EnsureSessionRackToolbar, RackSourceChip_Changed, RackDifficultyChip_Changed,
//   CmbRackSort_SelectionChanged, TxtRackSearch_TextChanged, ClearSessionRackFilters,
//   UpdateRackToolbarCounts, RackSourceLabel, RackSourceChipLabel, RackDifficultyLabel, the four
//   RackSource* constants and the six filter fields.
//
//   RackAccepts, SortRackSessions and RackFileStamp now live in Core's shared SessionRackQuery and
//   are consumed by PresetsTabView for its mounted available-only rack. The remaining WPF builder
//   and lifecycle stay here as execution/CRUD/import work; this note does not claim those actions
//   are restored on the Avalonia head.
//
//   Session lifecycle - InitializeSessionManager, OnSessionsReloaded, OnSessionAdded,
//   OnSessionRemoved, RegisterExternallySavedSession, SyncCustomSessionsFromDisk, GetSessionById,
//   SessionBtn_Share, SessionContextMenu_Export. RESTORED in PresetsTabView (session-io):
//   SessionBtn_Export, BtnExportSession_Click, ExportSessionToFile, SessionBtn_Delete and
//   HandleSessionDrop (a .session.json / .preset.json dropped on the Sessions tab).
//   SessionBtn_Share also needs the catalogue client (App.Catalogue) and the WRITE half of
//   MainShellWindow.CatalogueSubmissions.cs, which is out for its head-only SubmissionResult type.
//
//   Drag and drop - PORTED below: Window_DragEnter/Over/Leave/Drop, ImportDroppedFilesAsync,
//   UpdateDropOverlay, HandleAssetDropAsync, over Core DropRules (the DetectDropType lift both
//   heads call). Session/preset drops go to PresetsTabView; .ccpmod to HandleModDropAsync
//   (MainShellWindow.ModCatalogue.cs). Play/Edit reuse Deeper; enhancements use MainShellWindow.DeeperImport.cs.
//
//   The camera shortcut (global hotkey, in-window chord, capture dialog rebind, both labels) lives in
//   MainShellWindow.CameraHotkey.cs. ToggleCameraCommand, OpenAvatarChat_Executed and _cameraCommandBound
//   are WPF RoutedUICommand plumbing with no twin here.
//
//   RefreshImagesList / RefreshVideosList - the assets tab's lists, blocked with the asset tree in
//   MainShellWindow.Assets.cs.
//
// Checked and NOT the blocker: CoreSession. It answers the RUNNING session (start, stop, current
// state); this file is the session LIBRARY - files on disk, the rack that lists them, import and
// export. They share the word and nothing else.
//
// No member of this partial is referenced from MainShellWindow.axaml.

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        /// <summary>WPF MainWindow.DeeperTab.cs:610-616, 662-669: the Player and Editor launch
        /// failures each name their window, the exception type and its message.</summary>
        internal static (string Title, string Message) DroppedMediaError(bool play, Exception ex) =>
            (Loc.Get(play ? "media_drop_player_error_title" : "media_drop_editor_error_title"),
             Loc.GetF(play ? "media_drop_player_error_fmt" : "media_drop_editor_error_fmt", ex.GetType().Name, ex.Message));

        private AssetImportService? _assetImportService;
        internal readonly DropImportGate _dropImport = new();

        private void SayDropImportBusy()
        {
            if (_dropImport.ShouldSayBusy(DateTime.UtcNow))
                App.Notifications.Show(Loc.Get("drop_import_refused"), Helpers.NotificationType.Info);
        }

        internal void ShowDropImportProgress(ImportProgress? progress)
        {
            if (Named<StackPanel>("DropOverlayPrompt") is { } prompt) prompt.IsVisible = false;
            if (Named<StackPanel>("DropImportProgress") is { } card) card.IsVisible = true;
            if (Named<ProgressBar>("DropImportBar") is { } bar)
            {
                bar.IsIndeterminate = ImportProgressText.IsIndeterminate(progress);
                if (!bar.IsIndeterminate) bar.Value = ImportProgressText.Percent(progress);
            }
            if (Named<TextBlock>("DropImportCount") is { } count)
                count.Text = ImportProgressText.CountLine(progress, (c, t, f) => $"{c} / {t} - {f}");
            SetDropOverlay(true);
        }

        internal void HideDropImportProgress()
        {
            if (Named<StackPanel>("DropOverlayPrompt") is { } prompt) prompt.IsVisible = true;
            if (Named<StackPanel>("DropImportProgress") is { } card) card.IsVisible = false;
            if (Named<ProgressBar>("DropImportBar") is { } bar) bar.IsIndeterminate = true;
            if (Named<TextBlock>("DropImportCount") is { } count) count.Text = "";
            SetDropOverlay(false);
        }

        internal static string[] DroppedPaths(DragEventArgs e) =>
            e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray()
            ?? Array.Empty<string>();

        private void SetDropOverlay(bool visible)
        {
            if (Named<Border>("GlobalDropOverlay") is { } overlay) overlay.IsVisible = visible;
            if (visible)
            {
                if (LeashBrowser is { } browser) browser.IsVisible = false;
            }
            else RestoreBrowser();
        }

        /// <summary>WPF Window_DragEnter (SessionIO.cs:1072): an unrecognised drop is accepted
        /// with no overlay (the drop explains itself in a toast).</summary>
        private void Window_DragEnter(object? sender, DragEventArgs e)
        {
            if (_dropImport.Busy)
            {
                e.DragEffects = DragDropEffects.None;
                SayDropImportBusy();
                e.Handled = true;
                return;
            }
            var files = DroppedPaths(e);
            var dropType = DropRules.Detect(files);
            e.DragEffects = dropType == DropType.None ? DragDropEffects.None : DragDropEffects.Copy;
            if (dropType is not DropType.None and not DropType.Unrecognised)
            {
                UpdateDropOverlay(dropType, files);
                SetDropOverlay(true);
            }
            e.Handled = true;
        }

        private void Window_DragOver(object? sender, DragEventArgs e)
        {
            e.DragEffects = _dropImport.Busy || DropRules.Detect(DroppedPaths(e)) == DropType.None ? DragDropEffects.None : DragDropEffects.Copy;
            e.Handled = true;
        }

        private void Window_DragLeave(object? sender, RoutedEventArgs e) { if (!_dropImport.Busy) SetDropOverlay(false); }

        private async void Window_Drop(object? sender, DragEventArgs e)
        {
            if (_dropImport.Busy) { e.Handled = true; SayDropImportBusy(); return; }
            SetDropOverlay(false);
            if (e.Handled) return;   // the Sessions tab already imported it
            e.Handled = true;
            await ImportDroppedFilesAsync(DroppedPaths(e));
        }

        /// <summary>WPF ImportDroppedFilesAsync (SessionIO.cs:1470): the one door for a file drop.</summary>
        internal async Task ImportDroppedFilesAsync(string[]? files)
        {
            if (files == null || files.Length == 0) return;
            if (_dropImport.Busy) { SayDropImportBusy(); return; }

            // WPF MainWindow.SessionIO.cs:1474-1484, Presets.cs:822-925.
            if (files.Length == 1 && File.Exists(files[0]) && DropRules.IsDeeperPlayableMedia(files[0]))
            {
                var choice = await new Dialogs.MediaDropDialog(files[0]).ShowDialogSafe<Dialogs.MediaDropChoice>(this);
                try
                {
                    switch (choice)
                    {
                        case Dialogs.MediaDropChoice.Play:
                            ShowOrActivateDeeperPlayer().OpenLocalMediaFile(files[0]);
                            break;
                        case Dialogs.MediaDropChoice.Edit:
                            // WPF MainWindow.DeeperTab.cs:649-660: blank project, no saved file path.
                            var type = DropRules.AssetVideoExtensions.Contains(Path.GetExtension(files[0])) ? ConditioningControlPanel.Models.Deeper.MediaTypes.Video : ConditioningControlPanel.Models.Deeper.MediaTypes.Audio;
                            OpenDeeperEditor(new ConditioningControlPanel.Models.Deeper.Enhancement { MediaType = type, MediaSource = files[0] }, null);
                            break;
                        case Dialogs.MediaDropChoice.Library:
                            await HandleAssetDropAsync(files);
                            break;
                    }
                }
                catch (Exception ex)
                {
                    // WPF MainWindow.DeeperTab.cs:610-616, 662-669: report launch failures.
                    Log.Error(ex, "Failed to open dropped media in Deeper");
                    var error = DroppedMediaError(choice == Dialogs.MediaDropChoice.Play, ex);
                    await Dialogs.MessageDialog.ShowAsync(this, error.Title, error.Message, Dialogs.MessageIcon.Error);   // WPF OK + Error
                }
                return;
            }

            switch (DropRules.Detect(files))
            {
                case DropType.Session:
                    Named<Tabs.PresetsTabView>("PresetsTab")?.HandleSessionDrop(files[0]);
                    break;
                case DropType.Preset:
                    Named<Tabs.PresetsTabView>("PresetsTab")?.HandlePresetDrop(files[0]);
                    break;
                case DropType.Enhancement:
                    ImportEnhancementFiles(files);
                    break;
                case DropType.Mod:
                    await HandleModDropAsync(files[0]);
                    break;
                case DropType.Assets:
                case DropType.Zip:
                case DropType.Folder:
                    await HandleAssetDropAsync(files);
                    break;
                case DropType.Unrecognised:
                    App.Notifications.Show(Loc.Get("drop_not_recognised"), Helpers.NotificationType.Info);
                    break;
            }
        }

        /// <summary>WPF UpdateDropOverlay (SessionIO.cs:1621), same icons, keys and subtitles.</summary>
        private void UpdateDropOverlay(DropType dropType, string[] files)
        {
            if (Named<TextBlock>("DropOverlayIcon") is not { } icon
                || Named<TextBlock>("DropOverlayTitle") is not { } title
                || Named<TextBlock>("DropOverlaySubtitle") is not { } subtitle) return;

            var first = Path.GetFileName(files[0]);
            (icon.Text, title.Text, subtitle.Text) = dropType switch
            {
                DropType.Session => ("📋", Loc.Get("label_drop_to_import_session"), first),
                DropType.Preset => ("🎛️", Loc.Get("label_drop_to_import_preset"), first),
                DropType.Enhancement => ("🌊", Loc.Get("label_drop_to_import_enhancement"),
                    files.Length == 1 ? first : $"{files.Length} enhancements"),
                DropType.Mod => ("🧩", Loc.Get("label_drop_to_install_mod"), first),
                DropType.Zip => ("📦", Loc.Get("label_drop_to_extract_assets"), ZipSubtitle(files)),
                DropType.Folder => ("📁", Loc.Get("label_drop_to_import_folder"), "Scan for images & videos"),
                DropType.Assets => ("🖼️", Loc.Get("label_drop_to_import_assets"),
                    files.Length == 1 ? first : $"{files.Length} files"),
                _ => (icon.Text, title.Text, subtitle.Text),
            };
        }

        private static string ZipSubtitle(string[] files)
        {
            var zips = files.Where(f => f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)).ToArray();
            return zips.Length == 1 ? Path.GetFileName(zips[0]) : $"{zips.Length} ZIP files";
        }

        /// <summary>WPF HandleAssetDropAsync (SessionIO.cs:1707): Core AssetImportService copies
        /// (never moves) into the assets folder, then the Assets tab and the summary.</summary>
        private async Task HandleAssetDropAsync(string[] paths)
        {
            try
            {
                _assetImportService ??= new AssetImportService();
                var run = _dropImport.Begin();
                ShowDropImportProgress(null);
                var progress = new Progress<ImportProgress>(p => { if (_dropImport.Accepts(run)) ShowDropImportProgress(p); });
                ImportResult result;
                try
                {
                    result = await Task.Run(() => _assetImportService.ImportAsync(paths, progress));
                }
                finally
                {
                    _dropImport.End(run);
                    HideDropImportProgress();
                }
                // WPF MainWindow.SessionIO.cs:1814-1818 (RefreshVideosPath): the dealt video queue
                // must see the new files. Pack decrypts stay: a clip may be playing (WPF does not sweep here).
                if (result.VideosImported > 0) Overlays.MandatoryVideoOverlay.Instance.Scheduler.RefreshVideosPath();
                ShowTab("assets");
                Log.Information("Asset import complete: {Summary}", result.GetSummary());
                await Dialogs.MessageDialog.ShowAsync(this, Loc.Get("title_import_complete"), result.GetSummary(),
                    result.TotalImported > 0 ? Dialogs.MessageIcon.Information : Dialogs.MessageIcon.Warning);   // WPF MainWindow.SessionIO.cs:1703
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Asset import failed");
                await Dialogs.MessageDialog.ShowAsync(this, Loc.Get("title_import_error"), Loc.GetF("msg_import_failed_0", ex.Message), Dialogs.MessageIcon.Error);
            }
        }
    }
}
