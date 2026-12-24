// PARTIALLY PORTED from ConditioningControlPanel/MainWindow/MainWindow.DeeperTab.cs (1241 lines).
// Sorted member by member against the fifteen Core seams; the blanket "wired when the services
// move to Core" claim was wrong for the tab's own entry path, which is restored below.
//
// WHAT IS REAL HERE: the welcome card. WPF BtnDeeper_Click (MainWindow.DeeperTab.cs:39) has no
// caller since the Play card left, so HasSeenDeeperTab is never set there and the bounded "deeper"
// pulse re-arms each launch (WPF MainWindow.xaml.cs:3965-3967, here MainShellWindow.TabTransitions.cs:339);
// the dead handler itself is not carried. DismissDeeperWelcomeCard writes HasSeenDeeperWelcome and folds the card; the card's tour, demo,
// and dismiss buttons relay to it from DeeperTabView.axaml.cs through MainShellWindow.DeeperHub.cs.
//
// THE x:NAME HAZARD APPLIES TWICE HERE, and both hops go through FindControl for that reason.
// This window loads with AvaloniaXamlLoader.Load(this), so "DeeperTab" is reached with Named<T>.
// DeeperTabView loads the same way (DeeperTabView.axaml.cs:24), so its DeeperWelcomeCard field is
// permanently null even though the .axaml marks it x:FieldModifier="internal" - that modifier
// invites exactly the write that would silently do nothing. FindControl on the view reads its own
// name scope and is the only form that works.
//
// NOT BLOCKED, MOVED: ChkEnableDeeper_Changed. The Deeper master switch is now owned by
// Views/Controls/AppSettings/GeneralSettingsSection.axaml.cs:142, which persists EnableDeeper and
// guards its own programmatic sets. It is not this partial's job any more; a second copy here
// would be a second writer for one setting.
//
// LIBRARY ACTIONS (open, play, delete, folder, demo, tutorial) are in MainShellWindow.DeeperHub.cs.
// Import picker/drop and promotion are in MainShellWindow.DeeperImport.cs.
// Shell entry points, import and watcher: MainShellWindow.DeeperImport.cs / DeeperHub.cs.
// Tour: DeeperHub.cs. First-visit pulse: TabTransitions.cs.
// Browser discovery and match (WPF OnDeeperBrowserBound/Unbound, the badge and the once-per-page webcam
// prompt, MainWindow.DeeperTab.cs:175-355 over App.DeeperBrowserDiscovery) are ported in
// Views/Tabs/SettingsTabView.BrowserDiscovery.cs (BrowserDiscoveryTests); the startup nudge is
// MainShellWindow.VideoEnhanceNudge.cs.
// WPF references: MainWindow.DeeperTab.cs:120,137,604-689,704-826.
//
// NOT BLOCKED, RESTORED: BtnDeeperNewEnhancement_Click. It used to be listed on the line above with
// the other library relays and that was wrong - the only thing it takes from EnhancementLibrary is
// CreateBlank, which is a three-line construction of Core types
// (CCP.Core/Services/Deeper/EnhancementLibrary.cs:400), and both windows it needs
// are already on this head (Views/Deeper/NewEnhancementDialog, Views/Deeper/DeeperEditorWindow).

using System;
using Avalonia.Controls;
using ConditioningControlPanel.Helpers;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        /// <summary>
        /// The Deeper master switch's shell half (WPF MainWindow.Settings.cs:119 on load,
        /// MainWindow.DeeperTab.cs:132 on toggle): turning it off while Deeper is the open tab falls
        /// back to Settings. The rail entry it used to hide left with the section rail (cd426fe36).
        /// </summary>
        internal void ApplyEnableDeeper()
        {
            var enabled = CoreSettings.Current.EnableDeeper;
            if (!enabled && NamedIfCreated<Control>("DeeperTab") is { IsVisible: true }) ShowTab("settings");
        }

        /// <summary>Show the welcome card when the tutorial opens and it has not been dismissed.</summary>
        private void UpdateDeeperWelcomeCardVisibility()
        {
            try
            {
                var card = NamedIfCreated<Tabs.DeeperTabView>("DeeperTab")?.FindControl<Border>("DeeperWelcomeCard");
                if (card is null) return;
                card.IsVisible = !CoreSettings.Current.HasSeenDeeperWelcome;
            }
            catch (Exception ex)
            {
                Log.Debug("UpdateDeeperWelcomeCardVisibility failed: {Error}", ex.Message);
            }
        }

        /// <summary>
        /// "New enhancement": ask for a media type and a source, then open the editor on a blank
        /// project. WPF (MainWindow.DeeperTab.cs:194) sends the dialog's answer through
        /// <c>App.EnhancementLibrary.CreateBlank</c>; that method builds an <c>Enhancement</c> and
        /// nothing else (CCP.Core/Services/Deeper/EnhancementLibrary.cs:400), so it is inlined here rather
        /// than holding the door shut on a service move. Everything the editor then does with the
        /// project - the timeline, validation, save, the recent-files write - is already ported
        /// (Views/Deeper/DeeperEditorWindow.axaml.cs and its inlined file-ops region).
        ///
        /// <para>The "deeper_new" bark fires first, where WPF fires it, through
        /// <see cref="CoreBark"/>. The editor goes through OpenDeeperEditor, whose Closed handler
        /// refreshes the hub list as WPF's does.</para>
        /// </summary>
        internal async void BtnDeeperNewEnhancement_Click(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e)
        {
            try
            {
                CoreBark.NotifyUiAction("deeper_new");

                // ShowDialog throws on an owner that is not VISIBLE, and a shell minimised to the
                // tray is loaded but not visible.
                if (!IsVisible) return;

                var dialog = new Views.Deeper.NewEnhancementDialog();
                if (!await dialog.ShowDialogSafe<bool>(this)) return;

                // CreateBlank, inlined. Name is deliberately left empty: the editor's header falls
                // back to the localized "Untitled" until the user (or HT auto-fill) sets one.
                var enhancement = new Models.Deeper.Enhancement
                {
                    MediaType = dialog.SelectedMediaType,
                    MediaSource = dialog.SelectedSource,
                };
                OpenDeeperEditor(enhancement, null);   // closing it refreshes the hub list
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Deeper: opening the editor for a new enhancement failed");
            }
        }

        /// <summary>
        /// Folds the welcome card and remembers it. Internal because its three callers are the
        /// tour / demo / dismiss buttons on DeeperTabView, which relay into the shell as on WPF
        /// (DeeperTabView BtnDeeperWelcomeDismiss_Click; the tour and demo in MainShellWindow.DeeperHub.cs).
        /// </summary>
        internal void DismissDeeperWelcomeCard()
        {
            var s = CoreSettings.Current;
            if (!s.HasSeenDeeperWelcome)
            {
                s.HasSeenDeeperWelcome = true;
                CoreSettings.Save();
            }
            UpdateDeeperWelcomeCardVisibility();
        }

        // ============ the catalogue lookup (WPF MainWindow.DeeperTab.cs:1017-1204) ============
        // Fired from OnBrowserNavigationCompleted with the WebHost's live URL, as WPF fires on
        // WebView2's NavigationCompleted (MainWindow.Browser.cs:158).
        private System.Threading.CancellationTokenSource? _catalogueLookupCts;
        private string? _currentCatalogueHtVideoId;

        internal void TriggerCatalogueLookupForNavigation(string url)
        {
            try
            {
                if (!HtUrlHelper.IsEligibleHtUrl(url)) return;
                try { _catalogueLookupCts?.Cancel(); } catch { /* idempotent */ }
                _catalogueLookupCts?.Dispose();
                var cts = new System.Threading.CancellationTokenSource();
                _catalogueLookupCts = cts;
                _ = RunCatalogueLookupAsync(url, cts.Token);
            }
            catch (Exception ex) { Log.Warning(ex, "[Catalogue] TriggerCatalogueLookupForNavigation threw"); }
        }

        internal async System.Threading.Tasks.Task RunCatalogueLookupAsync(string url, System.Threading.CancellationToken ct)
        {
            LookupResult result;
            try { result = await App.CatalogueLookup.LookupForUrlAsync(url, ct); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { Log.Warning(ex, "[Catalogue] Lookup threw unexpectedly"); return; }
            if (ct.IsCancellationRequested) return;
            // None / InvalidUrl / NetworkError: silent by design.
            if (result is LookupResult.Success s)
            {
                // A video with VR: read the headset once first, so the toast knows if one is paired.
                await WarmVrHeadsetAsync(url, s.Entries);
                if (ct.IsCancellationRequested) return;
                ShowCatalogueLookupToast(url, s.Entries);
            }
        }

        private void ShowCatalogueLookupToast(string url, System.Collections.Generic.List<CatalogueEntry> entries)
        {
            if (entries == null || entries.Count == 0) return;
            var videoId = HtUrlHelper.TryExtractHtVideoId(url);
            _currentCatalogueHtVideoId = videoId;
            var one = entries.Count == 1;
            // "See it in VR": a quiet second action on this same toast, never a toast of its own.
            var (vrLabel, vrAction) = VrToastAction(videoId, entries,
                () => string.Equals(_currentCatalogueHtVideoId, videoId, StringComparison.Ordinal));
            App.Notifications.Show(
                one ? Loc.Get("catalogue_lookup_toast_one") : string.Format(Loc.Get("catalogue_lookup_toast_many_fmt"), entries.Count),
                Helpers.NotificationType.Info, TimeSpan.FromSeconds(10),
                Loc.Get(one ? "catalogue_lookup_action_use_one" : "catalogue_lookup_action_pick_one"),
                () =>
                {
                    // Stale-toast guard: the user navigated away before clicking.
                    if (!string.Equals(_currentCatalogueHtVideoId, videoId, StringComparison.Ordinal))
                    {
                        Log.Information("[Catalogue] Toast action ignored (user navigated away)");
                        return;
                    }
                    if (one) _ = DownloadAndOpenCatalogueEntryAsync(entries[0]);
                    else OpenCataloguePickerDialog(entries, videoId);
                },
                vrLabel, vrAction);
        }

        private async void OpenCataloguePickerDialog(System.Collections.Generic.List<CatalogueEntry> entries, string? videoId)
        {
            try
            {
                var dlg = new Dialogs.CataloguePickerDialog(entries, videoId);
                await dlg.ShowDialogSafe<bool>(this);
                if (dlg.HeadsetEntry != null) SendCatalogueEntryToHeadset(dlg.HeadsetEntry, videoId);
                else if (dlg.SelectedEntry != null) await DownloadAndOpenCatalogueEntryAsync(dlg.SelectedEntry);
            }
            catch (Exception ex) { Log.Warning(ex, "[Catalogue] Picker dialog threw"); }
        }

        internal async System.Threading.Tasks.Task<DownloadResult> DownloadAndOpenCatalogueEntryAsync(CatalogueEntry entry)
        {
            DownloadResult result;
            try { result = await App.CatalogueLookup.DownloadAndOpenAsync(entry, default); }
            catch (Exception ex)
            {
                Log.Warning(ex, "[Catalogue] Download flow threw");
                result = new DownloadResult.NetworkError();
            }
            var n = App.Notifications;
            switch (result)
            {
                case DownloadResult.Success:
                    n.Show(string.Format(Loc.Get("catalogue_lookup_toast_loaded_fmt"), entry.Title), Helpers.NotificationType.Info, TimeSpan.FromSeconds(6));
                    break;
                case DownloadResult.NetworkError { Gone: true }:
                    n.Show(Loc.Get("catpage_failed_gone"), Helpers.NotificationType.Warning, TimeSpan.FromSeconds(8));
                    break;
                case DownloadResult.NetworkError:
                    n.Show(Loc.Get("catalogue_lookup_toast_download_failed"), Helpers.NotificationType.Error, TimeSpan.FromSeconds(8));
                    break;
                case DownloadResult.InvalidFile:
                    n.Show(Loc.Get("catalogue_lookup_toast_invalid_file"), Helpers.NotificationType.Error, TimeSpan.FromSeconds(8));
                    break;
                case DownloadResult.SaveError:
                    n.Show(Loc.Get("catalogue_lookup_toast_save_failed"), Helpers.NotificationType.Error, TimeSpan.FromSeconds(8));
                    break;
                case DownloadResult.OpenError oe:
                    n.Show(string.Format(Loc.Get("catalogue_lookup_toast_open_failed_fmt"), oe.LocalFilename),
                        Helpers.NotificationType.Warning, TimeSpan.FromSeconds(10),
                        Loc.Get("catalogue_lookup_action_open_library"), () => ShowDeeperEditorLayout());
                    break;
            }
            return result;
        }

        /// <summary>WPF's opener (MainWindow.xaml.cs:674): a downloaded enhancement auto-plays in
        /// the player, tagged "catalogue". False on a parse failure -> the OpenError toast.</summary>
        private bool OpenCatalogueEnhancement(string path)
        {
            try
            {
                var enhancement = ConditioningControlPanel.Services.Deeper.EnhancementSerializer.LoadFromFile(path);
                // Preview bug 7: the offer came from the video playing in the Home browser, and the Deeper
                // player now plays its own copy, so the browser's copy pauses (playhead kept, nothing latched).
                PauseBrowserMediaForDeeperPlayer();
                ShowOrActivateDeeperPlayer().LoadEnhancementFromMemory(enhancement, "catalogue");
                return true;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[Catalogue] Player open failed for {Path}", path);
                return false;
            }
        }

        /// <summary>The same one-off pause as the page's own pause button (the WPF-shared
        /// <see cref="ConditioningControlPanel.Services.BrowserMediaPlaybackScript"/>): no mute and no Workshop pause
        /// latched, so pressing play on the page later plays it again.</summary>
        private void PauseBrowserMediaForDeeperPlayer()
        {
            if (BrowserView is not { HasEngine: true } host) return;
            Log.Information("[Catalogue] Home browser video paused: the Deeper player takes over");
            _ = host.InvokeScriptAsync(ConditioningControlPanel.Services.BrowserMediaPlaybackScript.ForPaused(true));
        }
    }
}
