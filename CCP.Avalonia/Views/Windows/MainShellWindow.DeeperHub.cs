// PORTED from ConditioningControlPanel/MainWindow/MainWindow.DeeperHub.cs (row actions, keyboard
// selection, reload) and the library half of MainWindow.DeeperTab.cs (OpenDeeperFile,
// OpenDeeperEditor, the player entry points, open folder, two-step delete with undo, the welcome
// card's demo/tour buttons). The index, filter and sort live in DeeperTabViewModel over Core
// DeeperLocalLibrary; this partial owns the windows, dialogs, timers and files.
//
// Import picker/drop and the shared batch live in MainShellWindow.DeeperImport.cs.
// Library lifecycle follows WPF App.xaml.cs:3418,6541 and MainWindow.DeeperTab.cs:677-689.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Deeper;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Deeper;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        /// <summary>WPF BtnDeeperCatalogue_Click (MainWindow.DeeperHub.cs:477).</summary>
        internal const string DeeperCatalogueUrl = "https://app.cclabs.app/catalogue";

        /// <summary>WPF DeeperDeleteGraceMs: the row is gone at once, the file after this.</summary>
        internal static readonly TimeSpan DeeperDeleteGrace = TimeSpan.FromMilliseconds(6000);
        internal static TimeProvider DeeperDeleteTime = TimeProvider.System;

        /// <summary>WPF ShowStyledDialog(title, msg, Delete, Cancel); tests answer it.</summary>
        internal static Func<Window, string, string, Task<bool>> DeeperConfirm = (owner, title, message) =>
            StyledConfirmAsync(owner, title, message);

        private static async Task<bool> StyledConfirmAsync(Window owner, string title, string message)
        {
            var dialog = new MessageDialog(title, message, showCancel: true, okText: Loc.Get("btn_delete"), cancelText: Loc.Get("btn_cancel"));
            dialog.UseStyledYesNoOrder();   // ShowStyledDialog: Delete before Cancel, no default button
            return await dialog.ShowDialogSafe<bool?>(owner) == true;
        }

        private readonly Dictionary<string, DeeperEditorWindow> _deeperOpenEditors = new(StringComparer.OrdinalIgnoreCase);
        private EnhancementPlayerWindow? _deeperPlayer;
        internal Func<EnhancementPlayerWindow>? DeeperPlayerFactory;   // test seam: an open failure
        private DispatcherTimer? _deeperDeleteTimer;

        private DeeperTabViewModel? DeeperModel => NamedIfCreated<DeeperTabView>("DeeperTab")?.DataContext as DeeperTabViewModel;

        /// <summary>Reloads the local index when the Deeper view is attached or the tab opens.</summary>
        private EnhancementLibrary? _deeperLibrary;
        private bool _deeperHubClosed;
        internal EnhancementLibrary? BrowserEnhancementLibrary { get { EnsureDeeperLibrary(); return _deeperLibrary; } }
        internal void InitializeDeeperHub()
        {
            if (_deeperHubClosed) return;
            EnsureDeeperLibrary();
            ReloadDeeperLibraryFromDisk();
        }

        /// <summary>Creates the watched library once, without a rescan (import reloads once itself).</summary>
        private void EnsureDeeperLibrary()
        {
            if (_deeperHubClosed) return;
            if (_deeperLibrary == null)
            {
                // The app's library (App.StartDeeperLibrary); a shell of its own only on the headless path.
                var shared = App.DeeperLibrary;
                _deeperLibrary = shared ?? new EnhancementLibrary();
                _deeperLibrary.LibraryChanged += OnDeeperLibraryChanged;
                Closed += (_, _) =>
                {
                    _deeperHubClosed = true;
                    _deeperLibrary.LibraryChanged -= OnDeeperLibraryChanged;
                    if (shared == null) _deeperLibrary.Dispose();
                };
            }
        }

        private void OnDeeperLibraryChanged(object? sender, EventArgs e)
            => Dispatcher.UIThread.Post(() => { if (!_deeperHubClosed && NamedIfCreated<DeeperTabView>("DeeperTab") is { IsVisible: true }) ReloadDeeperLibraryFromDisk(); });

        private void ReloadDeeperLibraryFromDisk()
        {
            if (_deeperHubClosed || _windowClosed) return;
            if (NamedIfCreated<DeeperTabView>("DeeperTab") is { DataContext: DeeperTabViewModel model } view)
            {
                model.ReloadLibrary(probeDurations: view.IsVisible);
                RefreshDeeperPlayView();
            }
        }

        /// <summary>WPF ApplyDeeperFilterAndSort after a submission record changed: repaint badges.</summary>
        internal void RefreshDeeperLibraryRows() => DeeperModel?.Refresh();

        /// <summary>WPF OpenDeeperFile (MainWindow.DeeperTab.cs:705-722): load, then the editor.</summary>
        internal void OpenDeeperFile(string path)
        {
            try
            {
                var enhancement = EnhancementSerializer.LoadFromFile(path);
                DeeperEditorWindow.TouchRecent(path);   // EnhancementLibrary.Open records it
                OpenDeeperEditor(enhancement, path);
            }
            catch (Exception ex)
            {
                if (ex is not EnhancementLoadException) Log.Warning(ex, "Failed to open Deeper file");
                ShowDeeperErrorDialog("Deeper", ex.Message, MessageIcon.Warning);   // WPF MainWindow.DeeperTab.cs:715,720 OK + Warning
            }
        }

        /// <summary>WPF OpenDeeperEditor: one editor per file (re-activated, not duplicated); closing
        /// it refreshes the hub list.</summary>
        private static readonly HashSet<MessageDialog> DeeperEditorErrors = new();

        internal static void CloseDeeperEditorErrors()
        {
            foreach (var dialog in DeeperEditorErrors.ToArray()) dialog.Close();
        }

        private void ShowDeeperErrorDialog(string title, string message, MessageIcon icon = MessageIcon.None)
        {
            var dialog = new MessageDialog(title, message, showCancel: false, icon: icon);
            DeeperEditorErrors.Add(dialog);
            dialog.Closed += (_, _) => DeeperEditorErrors.Remove(dialog);
            _ = dialog.ShowDialogSafe<bool?>(this);
        }

        internal void OpenDeeperEditor(Models.Deeper.Enhancement enhancement, string? filePath)
        {
            try
            {
                string? key = string.IsNullOrEmpty(filePath) ? null : DeeperTabViewModel.FullPath(filePath);
                if (key != null && _deeperOpenEditors.TryGetValue(key, out var existing))
                {
                    // WPF MainWindow.DeeperTab.cs:576-585: drop a closed (stale) handle and open a fresh editor.
                    if (existing is { IsVisible: true, PlatformImpl: not null })
                    {
                        if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
                        existing.Activate();
                        return;
                    }
                    _deeperOpenEditors.Remove(key);
                }
                var window = new DeeperEditorWindow(enhancement, filePath);
                if (key != null) _deeperOpenEditors[key] = window;
                window.Closed += (_, _) =>
                {
                    if (key != null && _deeperOpenEditors.TryGetValue(key, out var current) && ReferenceEquals(current, window))
                        _deeperOpenEditors.Remove(key);
                    ReloadDeeperLibraryFromDisk();
                };
                if (IsVisible) window.Show(this); else window.Show();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed to open Deeper editor");
                ShowDeeperWarningDialog(ex.Message);
            }
        }

        private void ShowDeeperWarningDialog(string message) => ShowDeeperErrorDialog("Deeper", message);

        /// <summary>WPF EnhancementPlayerWindow.ShowOrActivate: one player window, reused.</summary>
        internal EnhancementPlayerWindow ShowOrActivateDeeperPlayer()
        {
            if (_deeperPlayer is { } open)
            {
                if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
                open.Activate();
                return open;
            }
            var player = DeeperPlayerFactory?.Invoke() ?? new EnhancementPlayerWindow(null, null) { LibraryShell = new(this) };
            player.Closed += (_, _) => { if (ReferenceEquals(_deeperPlayer, player)) _deeperPlayer = null; };
            _deeperPlayer = player;
            if (IsVisible) player.Show(this); else player.Show();
            return player;
        }

        /// <summary>WPF BtnDeeperOpenPlayer_Click (MainWindow.DeeperTab.cs:202).</summary>
        internal void BtnDeeperOpenPlayer_Click()
        {
            CoreBark.NotifyUiAction("deeper_player");
            try { ShowOrActivateDeeperPlayer(); }
            catch (Exception ex) { ReportDeeperOpenError(ex, "Player"); }   // WPF MainWindow.DeeperTab.cs:158-168
        }

        /// <summary>WPF DeeperRowPlay_Click (MainWindow.DeeperHub.cs:577): a player that already has
        /// this file is only brought forward - reloading would restart playback from the top.</summary>
        internal void PlayDeeperLibraryEntry(string path)
        {
            try
            {
                var already = _deeperPlayer != null && DeeperTabViewModel.PathsEqual(_deeperPlayer.LoadedFilePath, path);
                var player = ShowOrActivateDeeperPlayer();
                if (!already) player.LoadEnhancementFile(path);
            }
            catch (Exception ex) { ReportDeeperOpenError(ex, "Player"); }
        }

        /// <summary>WPF BtnDeeperOpenLibraryFolder_Click (MainWindow.DeeperTab.cs:724): create it if needed, then the file manager.</summary>
        internal void OpenDeeperLibraryFolder()
        {
            var folder = _deeperLibrary?.LibraryFolder ?? DeeperLocalLibrary.DefaultFolder;
            if (string.IsNullOrEmpty(folder)) return;
            try
            {
                Directory.CreateDirectory(folder);
                if (!Platform.ExternalOpener.Open(folder, out var error))
                    throw new IOException(string.IsNullOrWhiteSpace(error) ? folder : error);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed to open Deeper library folder");
                ShowDeeperWarningDialog(ex.Message);
            }
        }

        /// <summary>WPF DeeperRowMenuReveal_Click (explorer /select). Linux file managers have no
        /// portable "select this file", so the containing folder opens.</summary>
        internal static void RevealDeeperFile(string path)
        {
            try
            {
                if (File.Exists(path)) Platform.ExternalOpener.Open(Path.GetDirectoryName(Path.GetFullPath(path)));
            }
            catch (Exception ex) { Log.Warning(ex, "Deeper: reveal in folder failed"); }
        }

        // ---- the welcome card (WPF MainWindow.DeeperTab.cs:71-118) ----

        internal void BtnDeeperWelcomeTour_Click()
        {
            CoreBark.NotifyUiAction("deeper_tour");
            DismissDeeperWelcomeCard();
            StartDeeperTabTutorial();
        }

        internal void StartDeeperTabTutorial()
        {
            ShowDeeperEditorLayout();
            UpdateDeeperWelcomeCardVisibility();
            CoreTutorial.Start("Deeper");
        }

        internal void BtnDeeperWelcomeDemo_Click()
        {
            DismissDeeperWelcomeCard();
            OpenDeeperBundledDemo();
        }

        /// <summary>WPF OpenDeeperBundledDemo (MainWindow.DeeperTab.cs:97-118): scan the active library
        /// by filename, so a moved library still finds it.</summary>
        private void OpenDeeperBundledDemo()
        {
            try
            {
                if (_deeperHubClosed) return;
                EnsureDeeperLibrary();
                if (_deeperLibrary is not { } library) return;
                var match = library.ScanLibrary().FirstOrDefault(e =>
                    string.Equals(Path.GetFileName(e.FilePath), "welcome.ccpenh.json", StringComparison.OrdinalIgnoreCase));
                if (match != null) { OpenDeeperFile(match.FilePath); return; }
                ShowDeeperErrorDialog(Loc.Get("deeper_dialog_title"), Loc.Get("deeper_demo_missing_text"));
            }
            catch (Exception ex) { Log.Debug("Open bundled Deeper demo failed: {Error}", ex.Message); }
        }

        // ---- two-step delete (WPF MainWindow.DeeperTab.cs:926-1020) ----

        /// <summary>Confirm, hide the row at once, recycle the file after the grace; the toast's
        /// Undo cancels it. Pending paths stay out of every rescan.</summary>
        internal async void DeleteDeeperLibraryEntry(EnhancementLibraryEntry entry)
        {
            try
            {
                var label = string.IsNullOrEmpty(entry.Name) ? Path.GetFileName(entry.FilePath) : entry.Name;
                if (!await DeeperConfirm(this, Loc.Get("deeper_library_delete_title"),
                        string.Format(Loc.Get("deeper_library_delete_confirm_fmt"), label))) return;
                if (DeeperModel is not { } model) return;

                var key = DeeperTabViewModel.FullPath(entry.FilePath);
                if (model.PendingDeletes.ContainsKey(key)) return;
                model.PendingDeletes[key] = DeeperDeleteTime.GetTimestamp();
                _deeperDeleteTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background,
                    (_, _) => CommitDueDeeperDeletes());
                _deeperDeleteTimer.Start();
                ReloadDeeperLibraryFromDisk();

                App.Notifications.Show(string.Format(Loc.Get("deeper_library_deleted_toast_fmt"), label),
                    Helpers.NotificationType.Info, DeeperDeleteGrace, Loc.Get("btn_undo"), () =>
                    {
                        if (!model.PendingDeletes.Remove(key)) return;
                        ReloadDeeperLibraryFromDisk();
                    });
            }
            catch (Exception ex) { Log.Warning(ex, "Deeper: delete failed"); }
        }

        /// <summary>The grace timer's tick: recycles every pending delete whose grace has run out.</summary>
        internal void CommitDueDeeperDeletes()
        {
            if (DeeperModel is not { } model) return;
            foreach (var (key, started) in model.PendingDeletes.ToList())
            {
                if (DeeperDeleteTime.GetElapsedTime(started) < DeeperDeleteGrace) continue;
                model.PendingDeletes.Remove(key);
                CommitDeeperDelete(key);
            }
            if (model.PendingDeletes.Count == 0) _deeperDeleteTimer?.Stop();
        }

        /// <summary>WPF: called on a real exit so a confirmed delete is not lost with the timer.</summary>
        private void CommitPendingDeeperDeletesOnExit()
        {
            _deeperDeleteTimer?.Stop();
            if (DeeperModel is not { } model || model.PendingDeletes.Count == 0) return;
            foreach (var key in model.PendingDeletes.Keys.ToList())
            {
                model.PendingDeletes.Remove(key);
                try { CommitDeeperDelete(key); } catch { }
            }
        }

        private void CommitDeeperDelete(string fullPath)
        {
            try
            {
                if (File.Exists(fullPath)) Platform.TrashBin.Move(fullPath);
                // The submission record is keyed by this path; a later file of the same name must
                // not inherit its badge.
                if (CoreSettings.Current.DeeperSubmissions.Remove(CanonicalCataloguePathKey(fullPath)))
                    CoreSettings.Save();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed to delete Deeper library entry");
                App.Notifications.Show(ex.Message, Helpers.NotificationType.Error);
            }
            ReloadDeeperLibraryFromDisk();
        }
    }
}
