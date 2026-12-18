// The 7.4.7 T&C save import, the T&C window's half (handoff-1216/safety-749/SAVE-IMPORT-PLAN.md). Platform/TcLegacySaveReader
// reads the old app's save into tc-747-save.json; this window seeds it into the page's own storage with a document-start
// script (Core TcLegacySave.SeedScript), installed before the held first navigation. The window never waits on the import
// longer than 20 s: T&C opens without the seed when the reader is still busy or anything fails. Windows only.
using System;
using System.IO;
using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services.Tc;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Games
{
    internal sealed partial class GameWindow
    {
        /// <summary>Test seams: the platform, the data folder and the reader the window waits on.</summary>
        internal static Func<bool> TcImportOnWindows { get; set; } = OperatingSystem.IsWindows;
        internal static Func<string> TcImportUserData { get; set; } = () => CorePaths.UserData;
        internal static Func<Task> TcImportReader { get; set; } = () => TcLegacySaveReader.EnsureStarted();

        /// <summary>The longest the first navigation waits for a reader that is still running.</summary>
        internal static TimeSpan TcImportWait { get; set; } = TcLegacySaveReader.Timeout;

        private bool _tcSeedInstalled, _tcSeedConfirmed;
        internal bool TcSeedInstalled => _tcSeedInstalled;

        /// <summary>From WireTc, before the native view: the seed is decided where the first navigation is held.</summary>
        private void WireTcImport()
        {
            if (!TcImportOnWindows()) return;
            Web.BeforeDocumentStartLimit = TcImportWait + TimeSpan.FromSeconds(1); // allow script installation after the read
            Web.BeforeDocumentStart = PrepareTcSeedAsync;
            Web.NavigationFinished += (url, ok) => _ = ConfirmTcSeedAsync(url, ok);
        }

        /// <summary>Waits at most <see cref="TcImportWait"/> for the reader, then installs the seed when the host file is there
        /// and the page has not confirmed it yet. Never throws; T&amp;C opens either way.</summary>
        internal async Task PrepareTcSeedAsync()
        {
            try
            {
                var userData = TcImportUserData();
                var state = TcLegacySaveReader.ReadState(userData);
                if (state.Stage is TcLegacySave.Stage.Done or TcLegacySave.Stage.None) return;
                if (!TcLegacySave.ShouldSeed(state, File.Exists(TcLegacySaveReader.HostPath(userData))))
                {
                    try { await TcImportReader().WaitAsync(TcImportWait); }
                    catch (TimeoutException) { Log.Information("TcImport: the read is still running, T&C opens without it"); return; }
                    state = TcLegacySaveReader.ReadState(userData);
                }
                var host = TcLegacySaveReader.HostPath(userData);
                if (_closing || PageUrl is not { } page || !TcLegacySave.ShouldSeed(state, File.Exists(host))) return;
                var keys = TcLegacySave.FromHostJson(await File.ReadAllTextAsync(host));
                if (keys == null) { Log.Warning("TcImport: the host file holds no save, no seed"); return; }
                Web.WindowsDocumentStartScript = TcLegacySave.SeedScript(keys, page.GetLeftPart(UriPartial.Authority));
                _tcSeedInstalled = true;
                Log.Information("TcImport: seed set for the T&C page ({Keys} keys)", keys.Count);
            }
            catch (Exception ex) { Log.Warning("TcImport: no seed ({E})", ex.GetType().Name); }
        }

        /// <summary>Only a subsequent document can confirm that the previous one's marker survived the reload.
        /// A power cut before the first write reaches disk leaves the host file available for another try.</summary>
        internal async Task ConfirmTcSeedAsync(Uri url, bool ok)
        {
            if (!ok || !_tcSeedInstalled || _tcSeedConfirmed || _closing || PageUrl == null || !SameOrigin(url, PageUrl)) return;
            try
            {
                if (TcLegacySave.ReadMarker(await Web.InvokeScriptAsync(TcLegacySave.MarkerProbeScript)) is not { } mark) return;
                _tcSeedConfirmed = true;
                TcLegacySaveReader.WriteState(TcImportUserData(), new(TcLegacySave.Stage.Done, 0));
                Log.Information("TcImport: the T&C page has the 7.4.7 save ({Mark})", mark);
            }
            catch (Exception ex) { Log.Debug("TcImport: marker read failed ({E})", ex.GetType().Name); }
        }
    }
}
