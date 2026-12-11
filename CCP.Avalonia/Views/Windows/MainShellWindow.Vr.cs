// PORTED from WPF MainWindow/MainWindow.Vr.cs (7.4.7, lane zvr). The VR page's wiring (tab key "vr", a hidden Play-section
// tab, Core NavSections), VR first (owner go 2026-12-10, C:/wt-vr-kit/ccp/BRIEF-VRFIRST.md) and simple (BRIEF-SIMPLE): the
// player picks in the headset or in the page's one dropdown. Not paired, the page asks for the headset's code; paired, it
// says the headset is ready, offers Unpair, and lists every catalogue video with VR with Play and Watch; while something
// plays, one card shows it. Its doors: the VR card on the Play wall, the Premium shelf entry, the launcher's VR tile, the
// Ctrl+K row, and "See it in VR" on the in-app browser's catalogue toast. The decisions are Core's (VrService, VrPanelRules).

using System;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Vr;
using ConditioningControlPanel.Avalonia.Views.Tabs;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        internal const string VrTabKey = VrWire.PanelTabKey;

        private VrTabView? _vrViewWired;

        /// <summary>The VR page (x:Name VrTab), wired once on first reach.</summary>
        internal VrTabView? VrPage
        {
            get
            {
                var view = Named<VrTabView>("VrTab");
                if (view != null && !ReferenceEquals(view, _vrViewWired)) WireVrPage(view);
                return view;
            }
        }

        private void WireVrPage(VrTabView view)
        {
            _vrViewWired = view;
            view.SendRequested += intent => _ = SendToHeadsetAsync(intent);
            view.PairRequested += code => _ = PairHeadsetAsync(code);
            view.UnpairRequested += () => _ = UnpairHeadsetAsync();
            view.PrimeRequested += () => ShowVaultGate(null, 2);
            view.StopRequested += OnVrStopPressed;
            // WPF NavTabHost OnHidden: the heartbeat poll is for the page on screen.
            view.PropertyChanged += (_, e) =>
            {
                if (e.Property == global::Avalonia.Visual.IsVisibleProperty && !view.IsVisible) OnVrPageHidden();
            };
        }

        /// <summary>WPF OnVrPageShown (ShowTab("vr")).</summary>
        internal void OnVrPageShown()
        {
            var vr = App.Vr;
            var page = VrPage;
            if (page == null) return;
            page.Paint(VrService.IsPrime, VrService.LockdownOn);
            if (vr == null) return;
            // Opening this page is the player's own act on this PC: a panic's hold on the bridge ends here.
            vr.ReleasePanicHold();
            page.ShowVideos(vr.Index.Entries);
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
                catch (Exception ex) { Serilog.Log.Debug("[VR] page refresh: {E}", ex.Message); }
            });
        }

        private void OnVrPageHidden()
        {
            if (App.Vr is { } vr) vr.PageVisible = false;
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
                if (App.Vr == null || VrPage is not { } page) return;
                page.ShowVideos(App.Vr.Index.Entries);
                RefreshVrPlaying();
            });

        /// <summary>The status card: the code box until a headset is paired, then one line.</summary>
        private void PaintVrStatus()
        {
            var vr = App.Vr;
            if (vr == null || VrPage is not { } page) return;
            var h = vr.Headset;
            var (key, problem) = VrPanelRules.StatusLine(h, VrService.LockdownOn, VrService.IsPrime, VrPanelRules.BridgeFailureKey(vr.Bridge));
            page.ShowStatus(h.Paired, Loc.Get(key), h.State != VrHeadsetState.None, problem);
        }

        /// <summary>The one send path: Play and Watch on the page, the catalogue toast and the picker all come here.</summary>
        internal Task SendToHeadsetAsync(VrIntent intent) => PressVrSendAsync(intent);

        private async Task PairHeadsetAsync(string typed)
        {
            var vr = App.Vr;
            if (vr == null || VrPage is not { } page) return;
            var result = await vr.ClaimAsync(typed);
            if (result.Ok)
            {
                page.ClearCode();
                page.ShowResult(Loc.Get("vr_pair_ok"), ok: true);
                PaintVrStatus();
            }
            else
            {
                page.ShowResult(result.Outcome == VrOutcome.WrongCode ? Loc.Get("vr_pair_wrong") : RefusalLine(result.Outcome), ok: false);
            }
        }

        /// <summary>Unpair: the website signs the headset out, the bridge closes (MainShellWindow.Vr.Bridge.cs ends what
        /// played through it) and the page shows the code box again with one line that says so.</summary>
        private async Task UnpairHeadsetAsync()
        {
            var vr = App.Vr;
            if (vr == null || VrPage is not { } page) return;
            var result = await vr.UnpairAsync();
            if (result.Ok)
            {
                EndVrPlaying();
                page.ShowResult(Loc.Get("vr_unpair_ok"), ok: true);
            }
            else page.ShowResult(RefusalLine(result.Outcome), ok: false);
        }

        private static string RefusalLine(VrOutcome outcome) => Loc.Get(VrPanelRules.RefusalKey(outcome));
    }
}
