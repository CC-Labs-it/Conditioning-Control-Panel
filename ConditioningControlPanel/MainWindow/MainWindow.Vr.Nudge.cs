using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Vr;

namespace ConditioningControlPanel
{
    /// <summary>
    /// "See it in VR": the quiet second action on the in-app browser's catalogue toast, and the
    /// picker's "Send to headset". Never a second toast and never a sound (VrNudgeRules); a click
    /// sends at once to a paired headset and otherwise opens the VR page.
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>The VR row for a catalogue lookup: the entries' own "vr" field first, then the day's index.</summary>
        internal static VrIndexEntry? VrEntryFor(string? videoId, IReadOnlyList<CatalogueEntry>? entries)
        {
            if (string.IsNullOrEmpty(videoId)) return null;
            var withVr = entries?.FirstOrDefault(e => e.Vr != null);
            if (withVr != null) return new VrIndexEntry(videoId, withVr.Vr!, withVr.Title, withVr.ThumbnailPath);
            return App.Vr?.Index.Find(videoId);
        }

        /// <summary>Before the toast: read the headset once this run (at most 3 s), so a paired account is
        /// not counted against the unpaired allowance. Only for Prime accounts on a video with VR.</summary>
        private static async Task WarmVrHeadsetAsync(string url, IReadOnlyList<CatalogueEntry> entries)
        {
            var vr = App.Vr;
            if (vr == null || vr.HeadsetKnown || !VrService.IsPrime || !vr.Client.HasCredential) return;
            if (VrEntryFor(Helpers.HtUrlHelper.TryExtractHtVideoId(url), entries) == null) return;
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await vr.RefreshHeadsetAsync(cts.Token).ConfigureAwait(true);
            }
            catch (Exception ex) { App.Logger?.Debug("[VR] headset read before toast: {E}", ex.Message); }
        }

        /// <summary>The toast's secondary action, or (null, null) when VrNudgeRules says no. Showing it
        /// spends one of the unpaired allowance when no headset is paired.</summary>
        private (string? Label, Action? Action) VrToastAction(string? videoId, IReadOnlyList<CatalogueEntry> entries,
            Func<bool> stillHere)
        {
            var vr = App.Vr;
            var s = App.Settings?.Current;
            var entry = VrEntryFor(videoId, entries);
            if (vr == null || s == null || entry == null) return (null, null);

            var paired = vr.Headset.Paired;
            var now = DateTime.UtcNow;
            var allowed = VrNudgeRules.MayOffer(new VrNudgeRules.Inputs(
                HasVr: true, NudgeOn: s.VrNudgeOn, ShowRunning: MotionFx.ShowRunning,
                Lockdown: VrService.LockdownOn, Paired: paired,
                ShownCount: s.VrNudgeShownCount, LastShownUtc: s.VrNudgeLastShownUtc, NowUtc: now));
            if (!allowed) return (null, null);

            if (VrNudgeRules.CountsAgainstAllowance(paired))
            {
                s.VrNudgeShownCount++;
                s.VrNudgeLastShownUtc = now;
                try { App.Settings?.Save(); } catch { }
            }

            return (Loc.Get("vr_toast_action"), () =>
            {
                if (!stillHere()) return;
                SendOrOpenVr(entry);
            });
        }

        /// <summary>One click: straight to a paired headset, else the VR page.</summary>
        private void SendOrOpenVr(VrIndexEntry entry)
        {
            var vr = App.Vr;
            var click = VrNudgeRules.OnClick(vr?.Headset.Paired == true, VrService.IsPrime, VrService.LockdownOn);
            var intent = VrService.BestIntentFor(entry);
            if (click == VrNudgeRules.ClickResult.SendNow && intent != null)
                _ = SendToHeadsetAsync(intent);
            else
                ShowTab(VrWire.PanelTabKey);
        }

        /// <summary>The picker's "Send to headset" on a row with VR.</summary>
        private void SendCatalogueEntryToHeadset(CatalogueEntry entry, string? videoId)
        {
            var id = videoId ?? Helpers.HtUrlHelper.TryExtractHtVideoId(entry.HtUrl);
            if (string.IsNullOrEmpty(id) || entry.Vr == null) return;
            SendOrOpenVr(new VrIndexEntry(id, entry.Vr, entry.Title, entry.ThumbnailPath));
        }
    }
}
