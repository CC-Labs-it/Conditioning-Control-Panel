using System;
using System.Threading.Tasks;
using System.Windows.Threading;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Vr;
using ConditioningControlPanel.Views.Tabs;

namespace ConditioningControlPanel
{
    /// <summary>
    /// What plays in the headset, on this PC (VR first, BRIEF-VRFIRST). Play or Watch on the VR page (or the browser
    /// nudge) queues that video for the headset, its level or its session, and the headset opens it next; its button reads
    /// Sending, then Sent, and a repeat press of the same pick sends nothing. A video the headset picks inside VR arrives
    /// through the bridge instead (MainWindow.Vr.Bridge.cs). Either way the VR page shows ONE playing card, the video's
    /// catalogue picture and title, one line of state, the video's HypnoTube page visible and muted, and Stop.
    /// </summary>
    public partial class MainWindow
    {
        private VrSendTracker? _vrTrack;
        private VrIntent? _vrQueued;
        private bool _vrInFlight;
        private DispatcherTimer? _vrTimer;
        private readonly VrNowPlaying _vrNow = new();

        /// <summary>How long after the send the video's page opens in the playing card, so the card is seen first.</summary>
        internal static readonly TimeSpan VrPageOpenDelay = TimeSpan.FromMilliseconds(1200);

        private async Task PressVrSendAsync(VrIntent intent)
        {
            if (App.Vr == null) return;
            var now = DateTime.UtcNow;
            switch (VrSendTracker.OnPress(_vrTrack, intent, now))
            {
                case VrPress.AlreadySending:
                case VrPress.AlreadySent:
                    // Its button already reads Sending or Sent and the playing card says what the headset does next.
                    _vrView?.BringPlayingIntoView();
                    return;
                case VrPress.ReplaceAfterFlight:
                    // The send in flight finishes first; this pick goes right after it and the card shows it now.
                    _vrQueued = intent;
                    _vrTrack = new VrSendTracker(intent, now);
                    RefreshVrPlaying();
                    return;
            }
            await RunVrSendAsync(intent, new VrSendTracker(intent, now)).ConfigureAwait(true);
        }

        private async Task RunVrSendAsync(VrIntent intent, VrSendTracker track)
        {
            var vr = App.Vr;
            if (vr == null) return;
            _vrTrack = track;
            _vrInFlight = true;
            // A send from this PC is the newest pick: an older pick made in the headset gives way to it.
            _vrNow.ForgetPick();
            RefreshVrPlaying();
            _vrView?.BringPlayingIntoView();
            try
            {
                var result = await vr.SendAsync(intent).ConfigureAwait(true);
                if (!ReferenceEquals(_vrTrack, track))
                {
                    // Replaced while in flight: the newer pick's send follows below and paints its own card.
                }
                else if (!result.Ok)
                {
                    track.OnAnswer(false, VrHeadsetState.None, null, DateTime.UtcNow);
                    _vrTrack = null;
                    RefreshVrPlaying();
                    var line = RefusalLine(result.Outcome);
                    if (_vrView != null && _vrView.IsVisible) _vrView.ShowResult(line, ok: false);
                    else App.Notifications?.Show(line, Services.NotificationType.Warning, TimeSpan.FromSeconds(6));
                    if (result.Outcome == VrOutcome.NotPrime) _vrView?.Paint(false, VrService.LockdownOn);
                }
                else
                {
                    _vrView?.ShowResult("", ok: true);
                    track.BridgeFailure = track.NeedsBridge ? vr.Bridge?.LastFailure ?? VrBridgeFailure.None : VrBridgeFailure.None;
                    track.OnAnswer(true, VrHeadset.ParseState(result.Body?["headset"]?.ToString()), vr.Bridge?.Counts, DateTime.UtcNow);
                    if (track.NeedsBridge && vr.Bridge?.Running == true && VrIntent.IsTrackId(intent.Track))
                        _ = OpenVrVideoAheadAsync(track, intent.Track!);
                    StartVrTimer();
                    PaintVrStatus();
                    RefreshVrPlaying();
                }
            }
            catch (Exception ex)
            {
                App.Logger?.Warning(ex, "[VR] send failed");
                if (ReferenceEquals(_vrTrack, track))
                {
                    _vrTrack = null;
                    RefreshVrPlaying();
                    _vrView?.ShowResult(Loc.Get("vr_err_network"), ok: false);
                }
            }
            finally { _vrInFlight = false; }

            if (_vrQueued is { } next)
            {
                _vrQueued = null;
                var queuedTrack = _vrTrack != null && _vrTrack.Key == VrSendTracker.KeyOf(next) && _vrTrack.Step == VrSendStep.Sending
                    ? _vrTrack
                    : new VrSendTracker(next, DateTime.UtcNow);
                await RunVrSendAsync(next, queuedTrack).ConfigureAwait(true);
            }
        }

        /// <summary>The video's HypnoTube page opens at SEND time in the playing card (visible and muted, through the
        /// same reader the headset's resolve uses) and the bridge holds the read, so the headset starts the video at once.</summary>
        private async Task OpenVrVideoAheadAsync(VrSendTracker track, string videoId)
        {
            var vr = App.Vr;
            if (vr?.Bridge == null) return;
            await Task.Delay(VrPageOpenDelay).ConfigureAwait(true);
            if (!ReferenceEquals(_vrTrack, track)) return;
            // A read of the previous pick's page gives way at once, so this pick's page loads now.
            if (_vrPageView?.VideoId != videoId) CancelVrResolve();
            var ok = await Task.Run(() => vr.Bridge.ResolveAheadAsync(videoId)).ConfigureAwait(true);
            App.Logger?.Information("[VR bridge] video page at send time: {Outcome}", ok ? "open" : "not read");
        }

        // ---- Stop ----

        /// <summary>The playing card's Stop: the headset leaves what it plays, the page closes, the bridge keeps running.</summary>
        private void OnVrStopPressed()
        {
            App.Vr?.StopUser();
            _vrNow.Stop(DateTime.UtcNow);
            _vrTrack = null;
            _vrQueued = null;
            CloseVrVideoPage();
            RefreshVrPlaying();
        }

        // ---- following what plays ----

        private void StartVrTimer()
        {
            if (_vrTimer == null)
            {
                _vrTimer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(1) };
                _vrTimer.Tick += (_, _) => ObserveVr();
            }
            _vrTimer.Start();
        }

        /// <summary>One reading of the heartbeat and the bridge's counts (the timer, and every heartbeat change).</summary>
        private void ObserveVr()
        {
            var vr = App.Vr;
            if (vr == null) return;
            var track = _vrTrack;
            if (track != null && !(_vrInFlight && track.Step == VrSendStep.Sending))
                track.Observe(vr.Headset, vr.Bridge?.Counts, DateTime.UtcNow);
            RefreshVrPlaying();
        }

        /// <summary>Decides the playing card from the send, the headset's own pick and the heartbeat, paints it, and keeps
        /// the video's page only while its video is the one the card shows.</summary>
        private void RefreshVrPlaying()
        {
            var vr = App.Vr;
            if (vr == null) return;
            var now = DateTime.UtcNow;
            var card = _vrNow.Update(_vrTrack, vr.Headset, vr.Bridge?.Counts, now);

            // A send that played and no longer shows is over (the headset left it, or moved to something else).
            if (_vrTrack is { } t && !t.Active(now) && (card == null || card.Track != t.Pick.Track || card.Mode != t.Pick.Mode))
                _vrTrack = null;

            var page = _vrPageView;
            if (page != null && !page.IsClosed && page.VideoId != null && !(card != null && card.HasVideo && card.Track == page.VideoId))
                CloseVrVideoPage();

            if (_vrView != null)
            {
                PaintVrPlaying(_vrView, card, vr.Index.Find);
                _vrView.MarkPick(_vrTrack?.Key, _vrTrack?.ButtonLabelKey(now));
            }

            if (card != null || _vrTrack != null)
            {
                // The heartbeat is polled while something plays, wherever the player is in the app.
                vr.KeepWatching(TimeSpan.FromSeconds(20));
                StartVrTimer();
            }
            else _vrTimer?.Stop();
        }

        /// <summary>The playing card, painted from a decision (the page and the render test share it).</summary>
        internal static void PaintVrPlaying(VrTabView page, VrPlayingCard? card, Func<string?, VrIndexEntry?> find)
        {
            if (card == null)
            {
                page.ShowPlaying(null, null, null, false);
                return;
            }
            var (title, picture) = VrPlayingLook(card, find);
            page.ShowPlaying(title, Loc.Get(VrPlayLineKey(card.Line)), picture, card.Line == VrPlayLine.Playing);
        }

        /// <summary>The card's title and picture: Drift and its still; a video by the pick's title or the catalogue's,
        /// with the catalogue thumbnail; a session or a level this PC never heard named by its kind.</summary>
        internal static (string Title, string? Picture) VrPlayingLook(VrPlayingCard card, Func<string?, VrIndexEntry?> find)
        {
            if (card.Mode == VrMode.Drift) return (Loc.Get("vr_drift_title"), VrTabView.DriftPicture);
            var entry = card.HasVideo ? find(card.Track) : null;
            var title = card.Title ?? VrIntent.CleanTitle(entry?.Title)
                        ?? (card.HasVideo ? "HypnoTube " + card.Track : Loc.Get(card.Mode == VrMode.Play ? "vr_level_title" : "vr_session_title"));
            return (title, entry?.Thumbnail);
        }

        internal static string VrPlayLineKey(VrPlayLine line) => line switch
        {
            VrPlayLine.WaitingOff => "vr_line_waiting_off",
            VrPlayLine.WaitingOn => "vr_line_waiting_on",
            VrPlayLine.Connecting => "vr_line_connecting",
            _ => "vr_line_playing",
        };

        /// <summary>The bridge stopped (panic, Lockdown, sign-out, unpair, a lost Prime, exit): what played through it is over.</summary>
        private void EndVrPlaying()
        {
            _vrTrack = null;
            _vrQueued = null;
            _vrNow.Clear();
            CloseVrVideoPage();
            RefreshVrPlaying();
            PaintVrStatus();
        }
    }
}
