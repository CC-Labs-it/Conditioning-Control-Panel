// Moved to CCP.Core on the port line (lane zvr, 2026-12-11) from ConditioningControlPanel/Services/Vr: both heads
// share it. App.* locators became Core seams (Serilog Log, CoreSettings, CorePaths, CoreAccount, LockdownService.Current).
using System;
using CCP.Core.Vr;

namespace ConditioningControlPanel.Services.Vr
{
    /// <summary>The bridge's counts the PC reads (CCP.Core.Vr.VrBridgeStats, counts only).</summary>
    public readonly record struct VrBridgeCounts(long Connections, long TlsFailures, long Hellos, long Accepts,
                                                 long Resolves, long MediaRequests, long MediaBytes)
    {
        public static VrBridgeCounts From(VrBridgeStats s) =>
            new(s.Connections, s.TlsFailures, s.Hellos, s.Accepts, s.Resolves, s.MediaRequests, s.MediaBytes);

        /// <summary>What happened since <paramref name="b"/> (the counts at send time).</summary>
        public VrBridgeCounts Since(VrBridgeCounts b) => new(Connections - b.Connections, TlsFailures - b.TlsFailures,
            Hellos - b.Hellos, Accepts - b.Accepts, Resolves - b.Resolves, MediaRequests - b.MediaRequests, MediaBytes - b.MediaBytes);
    }

    /// <summary>A send's steps, in order. A later step passes every earlier one.</summary>
    public enum VrSendStep { Sending = 0, Sent = 1, PageOpen = 2, Connected = 3, Playing = 4 }

    /// <summary>What a press of Play or Watch does while another send is about (the repeat-press rule).</summary>
    public enum VrPress { Send, AlreadySending, AlreadySent, ReplaceAfterFlight }

    /// <summary>
    /// One video queued for the headset from this PC (Play or Watch on the VR page, or the browser nudge), followed
    /// until it plays. Three readings need no website change: the intent's answer, the headset heartbeat and the home
    /// bridge's own counts (hello, resolve, media bytes). Pure: the clock and every reading are passed in. The VR page
    /// shows it as the playing card (VrNowPlaying).
    /// </summary>
    public sealed class VrSendTracker
    {
        /// <summary>The server keeps an intent ten minutes (API.md): a send not taken up by then has run out.</summary>
        public static readonly TimeSpan Life = TimeSpan.FromMinutes(10);
        /// <summary>Media bytes past this many count as a playing video even before the heartbeat says so.</summary>
        public const long PlayingBytes = 1024 * 1024;

        private VrBridgeCounts? _baseline;

        public VrIntent Pick { get; }
        public string Key { get; }
        public DateTime StartedUtc { get; }
        public VrSendStep Step { get; private set; } = VrSendStep.Sending;
        /// <summary>The send was refused: the card closes and the status line says why.</summary>
        public bool Failed { get; private set; }
        /// <summary>Why the bridge could not open on this send (None when it runs or the mode needs none).</summary>
        public VrBridgeFailure BridgeFailure { get; set; }

        public VrSendTracker(VrIntent pick, DateTime nowUtc)
        {
            Pick = pick;
            Key = KeyOf(pick);
            StartedUtc = nowUtc;
        }

        /// <summary>A session or a level plays its video through the bridge; Drift needs only the headset page.</summary>
        public bool NeedsBridge => Pick.Mode != VrMode.Drift;

        /// <summary>Two presses are the same pick when they would send the same thing (mode, video, show or difficulty).</summary>
        public static string KeyOf(VrIntent i) => i.Mode switch
        {
            VrMode.Session => "session:" + i.Track + ":" + VrWire.NormalizeShow(i.Show),
            VrMode.Play => "play:" + i.Track + ":" + VrWire.NormalizeDifficulty(i.Difficulty),
            _ => "drift",
        };

        public bool Expired(DateTime nowUtc) => !Failed && Step < VrSendStep.Playing && nowUtc - StartedUtc > Life;

        /// <summary>Still on its way: not playing yet, not refused, not run out.</summary>
        public bool Active(DateTime nowUtc) => !Failed && Step < VrSendStep.Playing && !Expired(nowUtc);

        /// <summary>The intent's answer. <paramref name="stateAtSend"/> is the answer's "headset" word; the counts are the
        /// bridge's at send time, so only what happens after this send moves a step.</summary>
        public void OnAnswer(bool ok, VrHeadsetState stateAtSend, VrBridgeCounts? counts, DateTime nowUtc)
        {
            if (!ok) { Failed = true; return; }
            _baseline = counts;
            Move(stateAtSend != VrHeadsetState.None ? VrSendStep.PageOpen : VrSendStep.Sent);
        }

        /// <summary>One reading of the heartbeat and the bridge. True when the step moved.</summary>
        public bool Observe(VrHeadset headset, VrBridgeCounts? counts, DateTime nowUtc)
        {
            if (Failed || Step == VrSendStep.Sending) return false;
            var before = Step;
            var reached = Step;
            if (headset.State != VrHeadsetState.None) reached = Max(reached, VrSendStep.PageOpen);
            var insideHere = headset.State == VrHeadsetState.Inside && headset.Where == Pick.Mode;
            if (NeedsBridge)
            {
                if (counts is { } c)
                {
                    _baseline ??= c;
                    var d = c.Since(_baseline.Value);
                    if (d.Hellos > 0 || d.Accepts > 0 || d.Resolves > 0 || d.MediaRequests > 0)
                        reached = Max(reached, VrSendStep.Connected);
                    if (d.MediaBytes >= PlayingBytes || (d.MediaBytes > 0 && insideHere))
                        reached = VrSendStep.Playing;
                }
            }
            else if (insideHere)
            {
                reached = VrSendStep.Playing;
            }
            Move(reached);
            return before != Step;
        }

        private void Move(VrSendStep to)
        {
            if (to > Step) Step = to;
        }

        private static VrSendStep Max(VrSendStep a, VrSendStep b) => a >= b ? a : b;

        // ---- the repeat-press rule ----

        /// <summary>
        /// A press of <paramref name="pick"/> while <paramref name="current"/> is about. The same pick while it is on its
        /// way or waiting in the headset does nothing (its button already reads Sent); once it plays, a press sends it
        /// again. A different pick replaces the send: at once, or right after a send that is still in flight.
        /// </summary>
        public static VrPress OnPress(VrSendTracker? current, VrIntent pick, DateTime nowUtc)
        {
            if (current == null || current.Failed || current.Expired(nowUtc)) return VrPress.Send;
            var same = current.Key == KeyOf(pick);
            if (current.Step == VrSendStep.Sending) return same ? VrPress.AlreadySending : VrPress.ReplaceAfterFlight;
            if (!same || current.Step == VrSendStep.Playing) return VrPress.Send;
            return VrPress.AlreadySent;
        }

        /// <summary>The pressed button reads "Sending", then "Sent" until the pick plays (then its own label again,
        /// so a press after that sends it once more). Null puts every label back.</summary>
        public string? ButtonLabelKey(DateTime nowUtc)
        {
            if (!Active(nowUtc)) return null;
            return Step == VrSendStep.Sending ? "vr_btn_sending" : "vr_btn_sent";
        }
    }
}
