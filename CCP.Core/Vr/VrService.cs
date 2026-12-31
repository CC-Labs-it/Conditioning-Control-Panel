// Moved to CCP.Core on the port line (lane zvr, 2026-12-11) from ConditioningControlPanel/Services/Vr: both heads
// share it. App.* locators became Core seams (Serilog Log, CoreSettings, CorePaths, CoreAccount, LockdownService.Current).
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace ConditioningControlPanel.Services.Vr
{
    /// <summary>
    /// The VR remote on this PC (App.Vr): sends what to open to the player's headset, pairs a headset
    /// by the code it shows, watches the headset's heartbeat, and stops the headset for panic and
    /// Lockdown. The headset page lives on app.cclabs.app; this app never serves it.
    ///
    /// <para>Every VR mode is Prime only (owner, 2026-12-10). The server judges that on every call;
    /// this class only refuses locally where a call would be pointless (no account, Lockdown).</para>
    ///
    /// <para>Safety defaults the director set until the owner answers (handback names them): desktop
    /// panic ends the headset session and the headset's own exit stays local; VR cannot start during
    /// Lockdown and a running headset session is stopped when Lockdown starts.</para>
    /// </summary>
    public sealed partial class VrService
    {
        /// <summary>How long a heartbeat answer counts as current for the panic registry.</summary>
        public static readonly TimeSpan HeadsetFresh = TimeSpan.FromSeconds(30);
        public static readonly TimeSpan PollGap = TimeSpan.FromSeconds(4);

        public VrRemoteClient Client { get; }
        public VrIndexService Index { get; }

        /// <summary>The home bridge on this PC: it runs whenever the app is open, signed in with Prime and a headset is
        /// paired (BRIEF-VRFIRST, VrService.Bridge.cs). Null in tests and before startup wires it.</summary>
        public VrBridgeHost? Bridge { get; set; }

        private VrHeadset _headset = VrHeadset.Unknown;
        private DateTime _headsetReadUtc = DateTime.MinValue;
        private bool _sentThisRun;
        private DateTime _watchUntilUtc = DateTime.MinValue;
        private int _watching;

        /// <summary>The headset as last heard (raised on a worker thread: marshal before touching UI).</summary>
        public event Action<VrHeadset>? HeadsetChanged;

        public VrService(VrRemoteClient client, VrIndexService index)
        {
            Client = client;
            Index = index;
        }

        /// <summary>The app's VR remote for Core readers (the bridge sources' thumbnail read); each head sets it once
        /// at startup beside its own App.Vr. Null in tests and before startup.</summary>
        public static VrService? Current { get; set; }

        public static VrService CreateDefault() =>
            new(new VrRemoteClient(), new VrIndexService(Path.Combine(CorePaths.UserData, "vr", "index.json")));

        /// <summary>Hooks Lockdown: a headset session ends when Lockdown starts. Called once from App.</summary>
        public void Attach(LockdownService? lockdown)
        {
            if (lockdown == null) return;
            lockdown.LockdownActivated += () => StopFor(VrWire.StopLockdown);
            // The bridge comes back by itself once Lockdown ends (it was only held down by it).
            lockdown.LockdownDeactivated += () => _ = EvaluateBridgeAsync();
        }

        // ---- reads ----

        public VrHeadset Headset => _headset;

        /// <summary>Prime, the same bar as every Prime door (TierGate.RequiresLab, whitelist included).</summary>
        public static bool IsPrime => CoreAccount.HasLabAccess;

        public static bool LockdownOn => LockdownService.Current?.IsActive == true;

        /// <summary>True while a fresh heartbeat says the headset is inside a VR session: the panic
        /// registry's "vr" surface reads this.</summary>
        public bool HeadsetInside =>
            _headset.State == VrHeadsetState.Inside && DateTime.UtcNow - _headsetReadUtc < HeadsetFresh;

        /// <summary>The page is on screen: the heartbeat is polled while it is.</summary>
        public bool PageVisible { get; set; }

        // ---- send ----

        /// <summary>Sends one intent. Refused here during Lockdown and with no account; the server
        /// answers everything else (Prime, the track's VR).</summary>
        public async Task<VrResult> SendAsync(VrIntent intent, CancellationToken ct = default)
        {
            if (LockdownOn) return new VrResult(VrOutcome.Lockdown);
            // A press on this PC is the player's own act after a panic: the bridge may open again.
            ReleasePanicHold();
            intent = await WithBridgeAsync(intent, ct).ConfigureAwait(false);
            var result = await Client.SendIntentAsync(intent, ct).ConfigureAwait(false);
            if (!result.Ok)
            {
                // No account or no Prime: nothing may read from this PC, so the bridge closes again.
                if (result.Outcome is VrOutcome.SignedOut or VrOutcome.NotPrime) StopBridge("refused");
                return result;
            }

            _sentThisRun = true;
            Log.Information("[VR] sent {Mode} (gentle {Gentle})", VrWire.ModeWord(intent.Mode), intent.Gentle);
            var state = VrHeadset.ParseState(result.Body?["headset"]?.ToString());
            SetHeadset(_headset with { Paired = _headset.Paired || state != VrHeadsetState.None, State = state });
            KeepWatching(TimeSpan.FromMinutes(3));
            return result;
        }

        /// <summary>Signs the headset showing <paramref name="typed"/> in to this account.</summary>
        public async Task<VrResult> ClaimAsync(string? typed, CancellationToken ct = default)
        {
            var code = VrWire.NormalizeCode(typed);
            if (code == null) return new VrResult(VrOutcome.WrongCode);
            var result = await Client.ClaimAsync(code, ct).ConfigureAwait(false);
            if (result.Ok)
            {
                Log.Information("[VR] headset paired");
                SetHeadset(_headset with { Paired = true });
                KeepWatching(TimeSpan.FromMinutes(2));
            }
            return result;
        }

        /// <summary>The VR page's Unpair (BRIEF-SIMPLE): POST /api/vr/unpair signs this account's headset out, then the
        /// bridge closes (the website hears <c>bridge: null</c>) and the page asks for a code again. Allowed during
        /// Lockdown and below Prime: it only ever takes access away.</summary>
        public async Task<VrResult> UnpairAsync(CancellationToken ct = default)
        {
            var result = await Client.UnpairAsync(ct).ConfigureAwait(false);
            if (!result.Ok) return result;
            Log.Information("[VR] headset unpaired");
            StopBridge("unpair");
            SetHeadset(VrHeadset.Unknown);
            return result;
        }

        // ---- stop ----

        /// <summary>
        /// The panic registry's close for "vr", and the Lockdown hook. Never blocks the caller: the stop
        /// goes out on a worker. Sent only when this PC has a reason to think a headset is about (an
        /// intent sent this run, or a paired or live heartbeat), so a panic press on a PC with no
        /// headset costs no call.
        /// </summary>
        public void StopFor(string reason)
        {
            // The bridge closes on every stop, whether or not a call to the server is worth it. After a panic it
            // stays closed until the player opens the VR page or presses Play or Watch on this PC.
            if (reason == VrWire.StopPanic) PanicHeld = true;
            StopBridge(reason);
            if (!ShouldSendStop(_sentThisRun, _headset)) return;
            SetHeadset(_headset with { State = VrHeadsetState.None, Where = null });
            _ = Task.Run(async () =>
            {
                try
                {
                    var r = await Client.StopAsync(reason).ConfigureAwait(false);
                    Log.Information("[VR] stop ({Reason}) sent: {Outcome}", reason, r.Outcome);
                }
                catch (Exception ex) { Log.Information("[VR] stop ({Reason}) failed: {Kind}", reason, ex.GetType().Name); }
            });
        }

        /// <summary>The VR page's Stop button: the headset leaves what it plays (POST /api/vr/stop, reason user). The
        /// bridge keeps running, so the next pick in the headset plays at once.</summary>
        public void StopUser()
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var r = await Client.StopAsync(VrWire.StopUser).ConfigureAwait(false);
                    Log.Information("[VR] stop (user) sent: {Outcome}", r.Outcome);
                }
                catch (Exception ex) { Log.Information("[VR] stop (user) failed: {Kind}", ex.GetType().Name); }
            });
        }

        /// <summary>Sign-out: the bridge closes (and says so to the website while the account is still known)
        /// before the account's data is cleared (WPF MainWindow.ClearAccountData, Avalonia the sign-out path).</summary>
        public void SignedOut() => StopBridge("sign-out");

        /// <summary>App exit: the bridge closes and is waited for, briefly (App.OnExit).</summary>
        public void Shutdown() => ShutdownBridge(TimeSpan.FromSeconds(2));

        /// <summary>The intent with the running bridge's address and token, starting the bridge first when
        /// an account is signed in. A bridge that cannot start leaves the intent as it was.</summary>
        internal async Task<VrIntent> WithBridgeAsync(VrIntent intent, CancellationToken ct)
        {
            if (Bridge == null || !Client.HasCredential) return intent;
            var link = await Bridge.EnsureStartedAsync(ct).ConfigureAwait(false);
            if (link != null) await PostBridgeIfNewAsync(link).ConfigureAwait(false);
            return link == null ? intent : intent with { Bridge = link };
        }

        /// <summary>Pure: whether a stop is worth a call.</summary>
        public static bool ShouldSendStop(bool sentThisRun, VrHeadset headset) =>
            sentThisRun || headset.Paired || headset.State != VrHeadsetState.None;

        // ---- the heartbeat ----

        public async Task<VrHeadset> RefreshHeadsetAsync(CancellationToken ct = default)
        {
            var r = await Client.HeadsetAsync(ct).ConfigureAwait(false);
            if (r.Ok) SetHeadset(VrHeadset.Parse(r.Body));
            return _headset;
        }

        /// <summary>Polls the heartbeat for at least <paramref name="span"/>, longer while the page is
        /// up or the headset is inside. One loop at a time.</summary>
        public void KeepWatching(TimeSpan span)
        {
            var until = DateTime.UtcNow + span;
            if (until > _watchUntilUtc) _watchUntilUtc = until;
            if (Interlocked.Exchange(ref _watching, 1) == 1) return;
            _ = Task.Run(WatchLoopAsync);
        }

        private async Task WatchLoopAsync()
        {
            try
            {
                while (PageVisible || DateTime.UtcNow < _watchUntilUtc)
                {
                    if (!Client.HasCredential) break;
                    var h = await RefreshHeadsetAsync().ConfigureAwait(false);
                    if (h.State == VrHeadsetState.Inside)
                    {
                        var more = DateTime.UtcNow + TimeSpan.FromMinutes(1);
                        if (more > _watchUntilUtc) _watchUntilUtc = more;
                    }
                    await Task.Delay(PollGap).ConfigureAwait(false);
                }
            }
            catch (Exception ex) { Log.Debug("[VR] watch loop ended: {E}", ex.Message); }
            finally { Interlocked.Exchange(ref _watching, 0); }
        }

        private void SetHeadset(VrHeadset next)
        {
            _headsetReadUtc = DateTime.UtcNow;
            var changed = next != _headset;
            var pairedFlip = next.Paired != _headset.Paired;
            _headset = next;
            if (!changed) return;
            // Paired or unpaired: the bridge opens or closes with it.
            if (pairedFlip) _ = EvaluateBridgeAsync();
            try { HeadsetChanged?.Invoke(next); }
            catch (Exception ex) { Log.Debug("[VR] HeadsetChanged handler threw: {E}", ex.Message); }
        }

        // ---- the remembered choices ----

        /// <summary>The niche to send: the player's pick, else the active mod's (VrWire.NicheForMod).</summary>
        public static string CurrentNiche()
        {
            var s = CoreSettings.HasProvider ? CoreSettings.Current : null;
            return VrWire.NormalizeNiche(s?.VrNiche) ?? VrWire.NicheForMod(s?.ActiveModId);
        }

        public static bool Gentle => Safety.GentleVisuals.On;

        public static VrIntent DriftIntent() => VrIntent.Drift(CurrentNiche(), Gentle);

        public static VrIntent SessionIntent(string ht, string? title = null) =>
            VrIntent.Session(ht, CoreSettings.HasProvider ? CoreSettings.Current.VrShow : null, CurrentNiche(), Gentle, title);

        public static VrIntent PlayIntent(string ht, string? title = null) =>
            VrIntent.PlayLevel(ht, CoreSettings.HasProvider ? CoreSettings.Current.VrDifficulty : null, CurrentNiche(), Gentle, title);

        /// <summary>True once the headset state has been read from the server this run.</summary>
        public bool HeadsetKnown => _headsetReadUtc != DateTime.MinValue;

        /// <summary>What the browser nudge queues for a catalogue video (BRIEF-VRFIRST): its session, plain, when the track
        /// has one, else its level at medium. The headset opens it next, and switches to it when it is inside.</summary>
        public static VrIntent? QueueIntentFor(VrIndexEntry? entry)
        {
            if (entry == null) return null;
            if (entry.Caps.Session) return VrIntent.Session(entry.Ht, VrWire.ShowPlain, CurrentNiche(), Gentle, entry.Title);
            if (entry.Caps.Play) return VrIntent.PlayLevel(entry.Ht, VrWire.Medium, CurrentNiche(), Gentle, entry.Title);
            return null;
        }

        /// <summary>The browser nudge's "See it in VR": see QueueIntentFor.</summary>
        public static VrIntent? BestIntentFor(VrIndexEntry? entry) => QueueIntentFor(entry);

        /// <summary>The VR page's Play (BRIEF-SIMPLE): the video's level at medium; null when it has no level.</summary>
        public static VrIntent? PlayIntentFor(VrIndexEntry? entry) =>
            entry?.Caps.Play == true ? VrIntent.PlayLevel(entry.Ht, VrWire.Medium, CurrentNiche(), Gentle, entry.Title) : null;

        /// <summary>The VR page's Watch (BRIEF-SIMPLE): the video's session, with the Deeper show when the video has one
        /// and plain otherwise; null when it has no session.</summary>
        public static VrIntent? WatchIntentFor(VrIndexEntry? entry) =>
            entry?.Caps.Session == true
                ? VrIntent.Session(entry.Ht, entry.Caps.Show ? VrWire.ShowDeeper : VrWire.ShowPlain, CurrentNiche(), Gentle, entry.Title)
                : null;
    }
}
