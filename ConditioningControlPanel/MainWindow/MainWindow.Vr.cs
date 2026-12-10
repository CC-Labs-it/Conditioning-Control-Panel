using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Vr;
using ConditioningControlPanel.Views.Tabs;

namespace ConditioningControlPanel
{
    /// <summary>
    /// The VR page's wiring (tab key "vr", a lane-registered page owned by the Play section), VR first (owner go
    /// 2026-12-10, C:/wt-vr-kit/ccp/BRIEF-VRFIRST.md) and simple (BRIEF-SIMPLE): the player picks in the headset or
    /// in the page's one dropdown. Not paired, the page asks for the headset's code; paired, it says the headset is
    /// ready, offers Unpair, and lists every catalogue video with VR with Play and Watch; while something plays, one
    /// card shows it. Its doors: the VR card on the Play wall, the Premium shelf entry, the
    /// launcher's VR tile, the Ctrl+K row, and "See it in VR" on the in-app browser's catalogue toast.
    /// </summary>
    public partial class MainWindow
    {
        internal const string VrTabKey = VrWire.PanelTabKey;

        private VrTabView? _vrView;

        partial void RegisterVrTab()
        {
            RegisterNavTab(new NavTabHost("vr", () =>
            {
                var view = new VrTabView();
                view.SendRequested += intent => _ = SendToHeadsetAsync(intent);
                view.PairRequested += code => _ = PairHeadsetAsync(code);
                view.UnpairRequested += () => _ = UnpairHeadsetAsync();
                view.PrimeRequested += () => ShowVaultGate(null, 2);
                view.StopRequested += OnVrStopPressed;
                _vrView = view;
                return view;
            }, OnShown: _ => OnVrPageShown(), OnHidden: _ => OnVrPageHidden()));
        }

        private void OnVrPageShown()
        {
            var vr = App.Vr;
            if (_vrView == null) return;
            _vrView.Paint(VrService.IsPrime, VrService.LockdownOn);
            if (vr == null) return;
            // Opening this page is the player's own act on this PC: a panic's hold on the bridge ends here.
            vr.ReleasePanicHold();
            _vrView.ShowVideos(vr.Index.Entries);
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
                catch (Exception ex) { App.Logger?.Debug("[VR] page refresh: {E}", ex.Message); }
            });
        }

        private void OnVrPageHidden()
        {
            if (App.Vr is { } vr) vr.PageVisible = false;
        }

        private void OnVrHeadsetChanged(VrHeadset h) =>
            Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
            {
                PaintVrStatus();
                ObserveVr();
            }));

        private void OnVrIndexChanged() =>
            Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
            {
                if (_vrView == null || App.Vr == null) return;
                _vrView.ShowVideos(App.Vr.Index.Entries);
                RefreshVrPlaying();
            }));

        /// <summary>The status card: the code box until a headset is paired, then one line.</summary>
        private void PaintVrStatus()
        {
            var vr = App.Vr;
            if (_vrView == null || vr == null) return;
            var h = vr.Headset;
            var (key, problem) = VrStatusLine(h, VrService.LockdownOn, VrService.IsPrime, BridgeFailureKey(vr.Bridge));
            _vrView.ShowStatus(h.Paired, Loc.Get(key), h.State != VrHeadsetState.None, problem);
        }

        /// <summary>Pure: the status line's key and whether it reports a problem. Lockdown first, then a bridge that
        /// could not open on this PC (Prime and paired only), then the headset off or ready.</summary>
        internal static (string Key, bool Problem) VrStatusLine(VrHeadset h, bool lockdown, bool prime, string? bridgeFailureKey)
        {
            if (lockdown) return ("vr_err_lockdown", true);
            if (prime && h.Paired && bridgeFailureKey != null) return (bridgeFailureKey, true);
            return (h.State == VrHeadsetState.None ? "vr_ready_off" : "vr_ready", false);
        }

        /// <summary>The one send path: Play and Watch on the page, the catalogue toast and the picker all come here.</summary>
        internal Task SendToHeadsetAsync(VrIntent intent) => PressVrSendAsync(intent);

        private async Task PairHeadsetAsync(string typed)
        {
            var vr = App.Vr;
            if (vr == null || _vrView == null) return;
            var result = await vr.ClaimAsync(typed).ConfigureAwait(true);
            if (result.Ok)
            {
                _vrView.ClearCode();
                _vrView.ShowResult(Loc.Get("vr_pair_ok"), ok: true);
                PaintVrStatus();
            }
            else
            {
                _vrView.ShowResult(result.Outcome == VrOutcome.WrongCode ? Loc.Get("vr_pair_wrong") : RefusalLine(result.Outcome), ok: false);
            }
        }

        /// <summary>Unpair: the website signs the headset out, the bridge closes (MainWindow.Vr.Bridge.cs ends what
        /// played through it) and the page shows the code box again with one line that says so.</summary>
        private async Task UnpairHeadsetAsync()
        {
            var vr = App.Vr;
            if (vr == null || _vrView == null) return;
            var result = await vr.UnpairAsync().ConfigureAwait(true);
            if (result.Ok)
            {
                EndVrPlaying();
                _vrView.ShowResult(Loc.Get("vr_unpair_ok"), ok: true);
            }
            else _vrView.ShowResult(RefusalLine(result.Outcome), ok: false);
        }

        internal static string? BridgeFailureKey(VrBridgeHost? bridge) => bridge?.LastFailure switch
        {
            VrBridgeFailure.NoLanAddress => "vr_bridge_no_lan",
            VrBridgeFailure.Other => "vr_bridge_failed",
            _ => null,
        };

        private static string RefusalLine(VrOutcome outcome) => Loc.Get(outcome switch
        {
            VrOutcome.SignedOut => "vr_err_signed_out",
            VrOutcome.NotPrime => "vr_err_not_prime",
            VrOutcome.Closed => "vr_err_closed",
            VrOutcome.RateLimited => "vr_err_rate",
            VrOutcome.NoVr => "vr_err_no_vr",
            VrOutcome.Lockdown => "vr_err_lockdown",
            VrOutcome.WrongCode => "vr_pair_wrong",
            _ => "vr_err_network",
        });
    }
}
