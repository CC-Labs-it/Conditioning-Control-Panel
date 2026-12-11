// The VR page's pure decisions, shared by both heads (lane zvr, 2026-12-11). They lived as static members of the WPF
// MainWindow (MainWindow.Vr.cs, MainWindow.Vr.Send.cs, MainWindow.Vr.Nudge.cs); WPF keeps thin forwarders with the same
// names so its tests and callers are unchanged, and the Avalonia shell calls these directly.

using System;
using System.Collections.Generic;
using System.Linq;

namespace ConditioningControlPanel.Services.Vr
{
    public static class VrPanelRules
    {
        /// <summary>The status line's key and whether it reports a problem. Lockdown first, then a bridge that could not
        /// open on this PC (Prime and paired only), then the headset off or ready.</summary>
        public static (string Key, bool Problem) StatusLine(VrHeadset h, bool lockdown, bool prime, string? bridgeFailureKey)
        {
            if (lockdown) return ("vr_err_lockdown", true);
            if (prime && h.Paired && bridgeFailureKey != null) return (bridgeFailureKey, true);
            return (h.State == VrHeadsetState.None ? "vr_ready_off" : "vr_ready", false);
        }

        /// <summary>The line for a bridge that could not open on this PC, or null when it opened (or never tried).</summary>
        public static string? BridgeFailureKey(VrBridgeHost? bridge) => bridge?.LastFailure switch
        {
            VrBridgeFailure.NoLanAddress => "vr_bridge_no_lan",
            VrBridgeFailure.Other => "vr_bridge_failed",
            _ => null,
        };

        /// <summary>The line for a refused call.</summary>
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

        /// <summary>The playing card's line of state.</summary>
        public static string PlayLineKey(VrPlayLine line) => line switch
        {
            VrPlayLine.WaitingOff => "vr_line_waiting_off",
            VrPlayLine.WaitingOn => "vr_line_waiting_on",
            VrPlayLine.Connecting => "vr_line_connecting",
            _ => "vr_line_playing",
        };

        /// <summary>The card's title and picture: Drift and its still; a video by the pick's title or the catalogue's,
        /// with the catalogue thumbnail; a session or a level this PC never heard named by its kind.
        /// <paramref name="loc"/> is the head's string table, <paramref name="driftPicture"/> its own Drift still.</summary>
        public static (string Title, string? Picture) PlayingLook(VrPlayingCard card, Func<string?, VrIndexEntry?> find,
            Func<string, string> loc, string driftPicture)
        {
            if (card.Mode == VrMode.Drift) return (loc("vr_drift_title"), driftPicture);
            var entry = card.HasVideo ? find(card.Track) : null;
            var title = card.Title ?? VrIntent.CleanTitle(entry?.Title)
                        ?? (card.HasVideo ? "HypnoTube " + card.Track : loc(card.Mode == VrMode.Play ? "vr_level_title" : "vr_session_title"));
            return (title, entry?.Thumbnail);
        }

        /// <summary>The video's title as the page names it: the catalogue's, or its HypnoTube number.</summary>
        public static string TitleOf(VrIndexEntry v) => string.IsNullOrWhiteSpace(v.Title) ? "HypnoTube " + v.Ht : v.Title!;

        /// <summary>The VR row for a catalogue lookup: the entries' own "vr" field first, then the day's index.</summary>
        public static VrIndexEntry? EntryFor(string? videoId, IReadOnlyList<CatalogueEntry>? entries, VrIndexService? index)
        {
            if (string.IsNullOrEmpty(videoId)) return null;
            var withVr = entries?.FirstOrDefault(e => e.Vr != null);
            if (withVr != null) return new VrIndexEntry(videoId, withVr.Vr!, withVr.Title, withVr.ThumbnailPath);
            return index?.Find(videoId);
        }
    }
}
