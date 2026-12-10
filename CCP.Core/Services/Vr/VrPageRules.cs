using System;
using ConditioningControlPanel.Localization;

namespace ConditioningControlPanel.Services.Vr
{
    /// <summary>
    /// The VR page's words, decided once for both heads (WPF MainWindow.Vr.cs and MainWindow.Vr.Send.cs keep the same
    /// rules as static helpers; the Avalonia head's MainShellWindow.Vr*.cs reads them from here). Pure: every reading is
    /// a parameter, and the only lookup is the loc table.
    /// </summary>
    public static class VrPageRules
    {
        /// <summary>The status line's key and whether it reports a problem. Lockdown first, then a bridge that could not
        /// open on this PC (Prime and paired only), then the headset off or ready.</summary>
        public static (string Key, bool Problem) StatusLine(VrHeadset h, bool lockdown, bool prime, string? bridgeFailureKey)
        {
            if (lockdown) return ("vr_err_lockdown", true);
            if (prime && h.Paired && bridgeFailureKey != null) return (bridgeFailureKey, true);
            return (h.State == VrHeadsetState.None ? "vr_ready_off" : "vr_ready", false);
        }

        /// <summary>The line for a bridge that could not open on this PC, or null when it runs (or never tried).</summary>
        public static string? BridgeFailureKey(VrBridgeFailure? failure) => failure switch
        {
            VrBridgeFailure.NoLanAddress => "vr_bridge_no_lan",
            VrBridgeFailure.Other => "vr_bridge_failed",
            _ => null,
        };

        /// <summary>The playing card's one line of state.</summary>
        public static string PlayLineKey(VrPlayLine line) => line switch
        {
            VrPlayLine.WaitingOff => "vr_line_waiting_off",
            VrPlayLine.WaitingOn => "vr_line_waiting_on",
            VrPlayLine.Connecting => "vr_line_connecting",
            _ => "vr_line_playing",
        };

        /// <summary>What a refused call says on the page (the refusal table of API.md, in the page's words).</summary>
        public static string RefusalKey(VrOutcome outcome) => outcome switch
        {
            VrOutcome.SignedOut => "vr_err_signed_out",
            VrOutcome.NotPrime => "vr_err_not_prime",
            VrOutcome.Closed => "vr_err_closed",
            VrOutcome.RateLimited => "vr_err_rate",
            VrOutcome.NoVr => "vr_err_no_vr",
            VrOutcome.Lockdown => "vr_err_lockdown",
            VrOutcome.WrongCode => "vr_pair_wrong",
            _ => "vr_err_network",
        };

        /// <summary>A video's title as the page names it: the catalogue's, or its HypnoTube number.</summary>
        public static string TitleOf(VrIndexEntry v) => string.IsNullOrWhiteSpace(v.Title) ? "HypnoTube " + v.Ht : v.Title!;

        /// <summary>The playing card's title and picture: Drift and its still (<paramref name="driftPicture"/>, the head's
        /// own address of the Hypnodrome picture); a video by the pick's title or the catalogue's, with the catalogue
        /// thumbnail; a session or a level this PC never heard named by its kind.</summary>
        public static (string Title, string? Picture) PlayingLook(VrPlayingCard card, Func<string?, VrIndexEntry?> find,
            string? driftPicture)
        {
            if (card.Mode == VrMode.Drift) return (Loc.Get("vr_drift_title"), driftPicture);
            var entry = card.HasVideo ? find(card.Track) : null;
            var title = card.Title ?? VrIntent.CleanTitle(entry?.Title)
                        ?? (card.HasVideo ? "HypnoTube " + card.Track : Loc.Get(card.Mode == VrMode.Play ? "vr_level_title" : "vr_session_title"));
            return (title, entry?.Thumbnail);
        }
    }
}
