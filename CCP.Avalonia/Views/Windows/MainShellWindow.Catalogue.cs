using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Deeper;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    /// <summary>
    /// The doors to Library &gt; Catalogue and what its cards do. Presets and sessions go through the import a dropped file
    /// takes, enhancements through the "for this video" download, so checks, limits and collisions are the same ones.
    /// </summary>
    public partial class MainShellWindow
    {
        /// <summary>The line of an item that was withdrawn after the list was read.</summary>
        internal const string CatalogueGone = "catpage_failed_gone";
        private readonly CatalogueAdded _catalogueAdded = new();

        /// <summary>Every door to the catalogue, on the kind that door is about.</summary>
        internal void OpenCataloguePage(CatalogueKind? kind = null)
        {
            if (kind is { } wanted) Named<Tabs.CatalogueTabView>("CatalogueTab")?.Choose(wanted);
            ShowTab("catalogue");
        }

        /// <summary>Where an item landed on this PC, or null when it was never added or has been deleted since.</summary>
        internal string? CataloguePlaceOf(CatalogueItem item) => _catalogueAdded.Find(item.Kind, item.Id, place =>
            item.Kind == CatalogueKind.Presets ? CoreSettings.Current.UserPresets.Any(p => p.Id == place) : File.Exists(place));

        /// <summary>Download and add. Null when it is in, else the language key of the line that says why not.</summary>
        internal async Task<string?> AddCatalogueItemAsync(CatalogueItem item)
        {
            if (_dropImport.Busy) { SayDropImportBusy(); return "drop_import_refused"; }
            if (item.Kind == CatalogueKind.Enhancements)
            {
                if (item.External || !App.CatalogueBrowse.SameHost(item.DownloadUrl)) return "catpage_failed_file";
                string file;
                switch (await DownloadAndOpenCatalogueEntryAsync(item.ToEntry()))
                {
                    case DownloadResult.Success done: file = done.LocalFilename; break;
                    case DownloadResult.OpenError kept: file = kept.LocalFilename; break;   // saved, and the toast says it did not open
                    case DownloadResult.NetworkError { Gone: true }: return CatalogueGone;
                    case DownloadResult.NetworkError: return "catpage_failed_download";
                    default: return "catpage_failed_file";
                }
                _catalogueAdded.Remember(item.Kind, item.Id, Path.Combine(DeeperLocalLibrary.DefaultFolder, file));
                return null;
            }

            var folder = Path.Combine(Path.GetTempPath(), "ccp-catalogue-" + Guid.NewGuid().ToString("N"));
            try
            {
                var (outcome, path) = await App.CatalogueBrowse.DownloadAsync(item, folder);
                if (outcome == CatalogueFetch.Gone) return CatalogueGone;
                if (outcome != CatalogueFetch.Saved || path == null)
                    return outcome == CatalogueFetch.Refused ? "catpage_failed_file" : "catpage_failed_download";
                if (_dropImport.Busy) { SayDropImportBusy(); return "drop_import_refused"; }   // one started while it downloaded
                if (Named<Tabs.PresetsTabView>("PresetsTab") is not { } presets) return "catpage_failed_file";
                var place = item.Kind == CatalogueKind.Presets ? presets.HandlePresetDrop(path)?.Id : presets.HandleSessionDrop(path)?.SourceFilePath;
                if (string.IsNullOrEmpty(place)) return "catpage_failed_file";
                _catalogueAdded.Remember(item.Kind, item.Id, place);
                return null;
            }
            finally
            {
                try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Debug("[Catalogue] Download folder stayed: {Error}", ex.Message); }
            }
        }

        /// <summary>Show an added preset or session on its page, or play an added enhancement. False when it is gone.</summary>
        internal bool OpenAddedCatalogueItem(CatalogueItem item)
        {
            if (CataloguePlaceOf(item) is not { } place) return false;
            if (item.Kind == CatalogueKind.Enhancements) { PlayDeeperLibraryEntry(place); return true; }
            if (Named<Tabs.PresetsTabView>("PresetsTab") is not { } presets) return false;
            ShowTab("presets");
            if (!(item.Kind == CatalogueKind.Presets ? presets.RevealPreset(place) : presets.RevealSessionFile(place)))
                Log.Information("[Catalogue] {Kind} {Id} is on this PC but not in the list on the page", item.Kind, item.Id);
            return true;
        }

        /// <summary>The browser, for a mod's own page and for the website. Null when it opened, else the language key of the
        /// line that says why not. A Lockdown keeps the browser shut.</summary>
        internal async Task<string?> OpenCatalogueLinkAsync(string url)
        {
            if (LockdownActive) return "tooltip_you_are_in_lockdown_mode_there_is_no_escape";
            return await ExternalOpener.OpenAsync(this, url) ? null : "catpage_failed_browser";
        }
    }
}
