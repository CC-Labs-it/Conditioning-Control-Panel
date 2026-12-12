// Moved to CCP.Core on the port line (lane zvr, 2026-12-11) from ConditioningControlPanel/Services/Vr: both heads
// share it. App.* locators became Core seams (Serilog Log, CoreSettings, CorePaths, CoreAccount, LockdownService.Current).
using System;

namespace ConditioningControlPanel.Services.Vr
{
    /// <summary>The playing card's one line of state.</summary>
    public enum VrPlayLine
    {
        /// <summary>Queued from this PC, the headset is off: put it on and press Enter VR.</summary>
        WaitingOff,
        /// <summary>Queued from this PC, the headset page is open: the headset takes it next.</summary>
        WaitingOn,
        /// <summary>The headset reached this PC and the video has not flowed yet.</summary>
        Connecting,
        /// <summary>Playing in the headset.</summary>
        Playing,
    }

    /// <summary>What the VR page's playing card shows: the mode, the video (null for Drift, or a video this PC never
    /// heard named) and the line. The title is the pick's own when it carried one; the page looks up the rest.</summary>
    public sealed record VrPlayingCard(VrMode Mode, string? Track, string? Title, VrPlayLine Line)
    {
        public bool HasVideo => Mode != VrMode.Drift && VrIntent.IsTrackId(Track);
    }

    /// <summary>
    /// What plays in the headset, as this PC can tell (VR first, BRIEF-VRFIRST): a video queued from this PC (its
    /// VrSendTracker), a video the headset picked inside VR (the bridge was asked to resolve it with no send behind it),
    /// or Drift (the heartbeat's <c>where</c>). Pure: every reading and the clock are passed in.
    ///
    /// <para>Order, newest first: a send from this PC still on its way; a headset pick in its first seconds (the
    /// heartbeat lags behind the resolve); Drift inside the headset; a playing send or pick that still shows signs of
    /// life (the heartbeat inside a session or a level, or media bytes moving); a session or a level the heartbeat
    /// names with no video known here. After the Stop button the heartbeat's lag is not read as playing.</para>
    /// </summary>
    public sealed class VrNowPlaying
    {
        /// <summary>A headset pick shows this long before the heartbeat has to agree.</summary>
        public static readonly TimeSpan PickGrace = TimeSpan.FromSeconds(30);
        /// <summary>A playing video with no sign of life for this long has ended.</summary>
        public static readonly TimeSpan EndAfter = TimeSpan.FromSeconds(30);
        /// <summary>After the Stop button, this long of heartbeat lag is not read as playing.</summary>
        public static readonly TimeSpan StopQuiet = TimeSpan.FromSeconds(15);

        private string? _pickTrack;
        private string? _pickTitle;
        private DateTime _pickUtc;
        private VrBridgeCounts? _pickBase;
        private DateTime _lastAliveUtc = DateTime.MinValue;
        private long _lastBytes = -1;
        private DateTime _stoppedUtc = DateTime.MinValue;

        /// <summary>The video the headset picked inside VR, while it counts as playing.</summary>
        public string? HeadsetTrack => _pickTrack;

        /// <summary>The headset asked the bridge for a video no send from this PC named: it picked it inside VR.</summary>
        public void OnHeadsetPick(string track, string? title, VrBridgeCounts? counts, DateTime nowUtc)
        {
            _pickTrack = track;
            _pickTitle = VrIntent.CleanTitle(title);
            _pickUtc = nowUtc;
            _pickBase = counts;
            _lastAliveUtc = nowUtc;
            _stoppedUtc = DateTime.MinValue;
        }

        /// <summary>The Stop button: the pick ends and the heartbeat's lag is ignored for a moment.</summary>
        public void Stop(DateTime nowUtc)
        {
            _pickTrack = null;
            _stoppedUtc = nowUtc;
        }

        /// <summary>A new send from this PC: an older headset pick gives way to it.</summary>
        public void ForgetPick() => _pickTrack = null;

        /// <summary>Everything ends (the bridge stopped: panic, Lockdown, sign-out, unpair).</summary>
        public void Clear()
        {
            _pickTrack = null;
            _stoppedUtc = DateTime.MinValue;
            _lastAliveUtc = DateTime.MinValue;
        }

        /// <summary>One reading: the card to show now, or null for none.</summary>
        public VrPlayingCard? Update(VrSendTracker? track, VrHeadset h, VrBridgeCounts? counts, DateTime nowUtc)
        {
            var bytes = counts?.MediaBytes ?? -1;
            var bytesMoved = _lastBytes >= 0 && bytes > _lastBytes;
            _lastBytes = bytes;
            var insideVideo = h.State == VrHeadsetState.Inside && h.Where is VrMode.Session or VrMode.Play;
            if (insideVideo || bytesMoved) _lastAliveUtc = nowUtc;
            var alive = nowUtc - _lastAliveUtc < EndAfter;

            // A send from this PC still on its way: the newest intent, the headset takes it next.
            if (track != null && track.Active(nowUtc))
            {
                var line = track.Step >= VrSendStep.Connected ? VrPlayLine.Connecting
                    : h.State == VrHeadsetState.None ? VrPlayLine.WaitingOff : VrPlayLine.WaitingOn;
                return new VrPlayingCard(track.Pick.Mode, track.Pick.Track, VrIntent.CleanTitle(track.Pick.Title), line);
            }

            // A headset pick in its first seconds: the resolve arrives before the heartbeat says so.
            if (_pickTrack != null && nowUtc - _pickUtc < PickGrace) return PickCard(h, counts);

            if (nowUtc - _stoppedUtc < StopQuiet) return null;

            if (h.State == VrHeadsetState.Inside && h.Where == VrMode.Drift)
            {
                _pickTrack = null;
                return new VrPlayingCard(VrMode.Drift, null, null, VrPlayLine.Playing);
            }

            if (track != null && !track.Failed && track.Step == VrSendStep.Playing && alive)
                return new VrPlayingCard(track.Pick.Mode, track.Pick.Track, VrIntent.CleanTitle(track.Pick.Title), VrPlayLine.Playing);

            if (_pickTrack != null)
            {
                if (alive) return PickCard(h, counts);
                _pickTrack = null;
            }

            if (insideVideo) return new VrPlayingCard(h.Where!.Value, null, null, VrPlayLine.Playing);
            return null;
        }

        private VrPlayingCard PickCard(VrHeadset h, VrBridgeCounts? counts)
        {
            var mode = h.Where is VrMode.Session or VrMode.Play ? h.Where.Value : VrMode.Session;
            var flowed = counts is { } c && _pickBase is { } b ? c.Since(b).MediaBytes : counts?.MediaBytes ?? 0;
            var playing = (h.State == VrHeadsetState.Inside && h.Where is VrMode.Session or VrMode.Play && flowed > 0)
                          || flowed >= VrSendTracker.PlayingBytes;
            return new VrPlayingCard(mode, _pickTrack, _pickTitle, playing ? VrPlayLine.Playing : VrPlayLine.Connecting);
        }
    }
}
