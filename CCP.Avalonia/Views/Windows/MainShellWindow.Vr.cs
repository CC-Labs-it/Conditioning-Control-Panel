using System;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Vr;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    /// <summary>
    /// WPF MainWindow/MainWindow.Vr.cs (feat/vr-bridge-hook b377ba3db7): the VR page's wiring (tab key "vr", hidden,
    /// owned by the Play section). Not paired, the page asks for the headset's code; paired, it says the headset is
    /// ready, offers Unpair, and lists every catalogue video with VR with Play and Watch; while something plays, one card
    /// shows it. Its doors: the VR card on the Play wall, the Premium shelf entry, the launcher's VR tile, the Ctrl+K row,
    /// and "See it in VR" on the in-app browser's catalogue toast. Every VR mode is Prime (VrService.IsPrime =
    /// CoreAccount.HasLabAccess); the server refuses anything else and the page shows the Prime card.
    /// </summary>
    public partial class MainShellWindow
    {
        internal const string VrTabKey = VrWire.PanelTabKey;

        private bool _vrWired;

        /// <summary>The VR page (always in the shell, collapsed until shown), wired on first use.</summary>
        private VrTabView? VrView
        {
            get
            {
                var view = Named<VrTabView>("VrTab");
                if (view != null && !_vrWired)
                {
                    _vrWired = true;
                    view.SendRequested += intent => _ = SendToHeadsetAsync(intent);
                    view.PairRequested += code => _ = PairHeadsetAsync(code);
                    view.UnpairRequested += () => _ = UnpairHeadsetAsync();
                    view.PrimeRequested += () => ShowVaultGate(null, 2);
                    view.StopRequested += OnVrStopPressed;
                    view.ShownChanged += shown => { if (!shown && App.Vr is { } vr) vr.PageVisible = false; };
                }
                return view;
            }
        }

        /// <summary>ShowTab("vr") lands here (OnTabShown), on every visit.</summary>
        internal void OnVrPageShown()
        {
            var view = VrView;
            if (view == null) return;
            view.Paint(VrService.IsPrime, VrService.LockdownOn);
            var vr = App.Vr;
            if (vr == null) return;
            // Opening this page is the player's own act on this PC: a panic's hold on the bridge ends here.
            vr.ReleasePanicHold();
            view.ShowVideos(vr.Index.Entries);
            PaintVrStatus();
            RefreshVrPlaying();
            vr.HeadsetChanged -= OnVrHeadsetChanged;
            vr.HeadsetChanged += OnVrHeadsetChanged;
            vr.Index.Changed -= OnVrIndexChanged;
            vr.Index.Changed += OnVrIndexChanged;
            if (VrService.IsPrime && vr.Client.HasCredential)
            {
                vr.PageVisible = true;
                vr.KeepWatching(TimeSpan.FromSeconds(20));
                _ = vr.EvaluateBridgeAsync();
            }
            _ = Task.Run(async () =>
            {
                try
                {
                    await vr.Index.RefreshAsync().ConfigureAwait(false);
                    await vr.Index.FillTitlesAsync(VrIndexService.LookupTitleAsync).ConfigureAwait(false);
                }
                catch (Exception ex) { Log.Debug("[VR] page refresh: {E}", ex.Message); }
            });
        }

        private void OnVrHeadsetChanged(VrHeadset h) =>
            Dispatcher.UIThread.Post(() =>
            {
                PaintVrStatus();
                ObserveVr();
            });

        private void OnVrIndexChanged() =>
            Dispatcher.UIThread.Post(() =>
            {
                if (VrView is not { } view || App.Vr == null) return;
                view.ShowVideos(App.Vr.Index.Entries);
                RefreshVrPlaying();
            });

        /// <summary>The status card: the code box until a headset is paired, then one line.</summary>
        private void PaintVrStatus()
        {
            var vr = App.Vr;
            if (VrView is not { } view || vr == null) return;
            var h = vr.Headset;
            var (key, problem) = VrPageRules.StatusLine(h, VrService.LockdownOn, VrService.IsPrime,
                VrPageRules.BridgeFailureKey(vr.Bridge?.LastFailure));
            view.ShowStatus(h.Paired, Loc.Get(key), h.State != VrHeadsetState.None, problem);
        }

        /// <summary>The one send path: Play and Watch on the page, the catalogue toast and the picker all come here.</summary>
        internal Task SendToHeadsetAsync(VrIntent intent) => PressVrSendAsync(intent);

        private async Task PairHeadsetAsync(string typed)
        {
            var vr = App.Vr;
            if (vr == null || VrView is not { } view) return;
            var result = await vr.ClaimAsync(typed);
            if (result.Ok)
            {
                view.ClearCode();
                view.ShowResult(Loc.Get("vr_pair_ok"), ok: true);
                PaintVrStatus();
            }
            else view.ShowResult(Loc.Get(result.Outcome == VrOutcome.WrongCode ? "vr_pair_wrong" : VrPageRules.RefusalKey(result.Outcome)), ok: false);
        }

        /// <summary>Unpair: the website signs the headset out, the bridge closes (MainShellWindow.Vr.Bridge.cs ends what
        /// played through it) and the page shows the code box again with one line that says so.</summary>
        private async Task UnpairHeadsetAsync()
        {
            var vr = App.Vr;
            if (vr == null || VrView is not { } view) return;
            var result = await vr.UnpairAsync();
            if (result.Ok)
            {
                EndVrPlaying();
                view.ShowResult(Loc.Get("vr_unpair_ok"), ok: true);
            }
            else view.ShowResult(Loc.Get(VrPageRules.RefusalKey(result.Outcome)), ok: false);
        }
    }
}
