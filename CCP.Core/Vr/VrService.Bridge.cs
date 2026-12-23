// Moved to CCP.Core on the port line (lane zvr, 2026-12-11) from ConditioningControlPanel/Services/Vr: both heads
// share it. App.* locators became Core seams (Serilog Log, CoreSettings, CorePaths, CoreAccount, LockdownService.Current).
using System;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace ConditioningControlPanel.Services.Vr
{
    /// <summary>
    /// The home bridge's lifecycle, VR first (owner go 2026-12-10, C:/wt-vr-kit/ccp/BRIEF-VRFIRST.md): the bridge runs
    /// whenever the CCP app is open, signed in with Prime and a headset is paired, not only after a send from this PC.
    /// While it runs, its address goes to the website (POST /api/vr/bridge) when it starts and every minute after, and the
    /// headset reads it from there, so a pick made inside VR finds this PC by itself. It stops (and the website is told
    /// <c>bridge: null</c>) on panic, Lockdown, sign-out, exit, unpair and a lost Prime.
    ///
    /// <para>After a panic the bridge stays closed until the player acts on this PC again (opens the VR page, or presses
    /// Play or Watch), so nothing reopens on its own right after the panic key. Lockdown holds it closed while it runs.
    /// Windows asks its private network question at the first start by itself; there is no card for it.</para>
    /// </summary>
    public sealed partial class VrService
    {
        /// <summary>How often the bridge's address is posted again while it runs, and the lifecycle re-checked.</summary>
        public static readonly TimeSpan BridgeBeat = TimeSpan.FromSeconds(60);

        /// <summary>The first check after startup, so a restored sign-in and the Prime read have landed.</summary>
        public static readonly TimeSpan BridgeFirstBeat = TimeSpan.FromSeconds(8);

        /// <summary>Prime as the lifecycle reads it (swappable for tests; the app's Prime bar by default).</summary>
        public Func<bool> PrimeProbe { get; set; } = () => IsPrime;

        /// <summary>Lockdown as the lifecycle reads it (swappable for tests).</summary>
        public Func<bool> LockdownProbe { get; set; } = () => LockdownOn;

        /// <summary>A panic closed the bridge and it waits for the player's next act on this PC.</summary>
        public bool PanicHeld { get; private set; }

        private Timer? _bridgeTimer;
        private int _bridgeTicking;
        private VrBridgeLink? _postedLink;

        /// <summary>Pure: whether the bridge should run.</summary>
        public static bool BridgeWanted(bool signedIn, bool prime, bool paired, bool lockdown, bool panicHeld) =>
            signedIn && prime && paired && !lockdown && !panicHeld;

        /// <summary>Starts the minute beat (App startup, once). Tests call <see cref="TickBridgeAsync"/> themselves.</summary>
        public void StartBridgeLife()
        {
            if (_bridgeTimer != null || Bridge == null) return;
            _bridgeTimer = new Timer(_ => _ = TickBridgeAsync(), null, BridgeFirstBeat, BridgeBeat);
        }

        /// <summary>The player acted on this PC (opened the VR page, pressed Play or Watch): a panic's hold ends.</summary>
        public void ReleasePanicHold()
        {
            if (!PanicHeld) return;
            PanicHeld = false;
            _ = EvaluateBridgeAsync();
        }

        /// <summary>One beat: reads the headset (paired or not) when the account could run the bridge, then opens or
        /// closes the bridge and posts its address again. One beat at a time; never throws.</summary>
        public async Task TickBridgeAsync()
        {
            if (Interlocked.Exchange(ref _bridgeTicking, 1) == 1) return;
            try
            {
                if (Bridge != null && Client.HasCredential && PrimeProbe() && !LockdownProbe())
                {
                    var h = await RefreshHeadsetAsync().ConfigureAwait(false);
                    // A headset in its lobby or inside VR is followed closely, so its picks show on this PC soon.
                    if (h.State != VrHeadsetState.None) KeepWatching(TimeSpan.FromSeconds(70));
                }
                await EvaluateBridgeAsync(repost: true).ConfigureAwait(false);
            }
            catch (Exception ex) { Log.Information("[VR bridge] beat failed: {Kind}", ex.GetType().Name); }
            finally { Interlocked.Exchange(ref _bridgeTicking, 0); }
        }

        /// <summary>Opens or closes the bridge for the account's state now. <paramref name="repost"/> posts a running
        /// bridge's address even when it did not change (the minute beat keeps the website's copy alive).</summary>
        public async Task EvaluateBridgeAsync(bool repost = false)
        {
            var bridge = Bridge;
            if (bridge == null) return;
            bool prime, lockdown;
            try { prime = PrimeProbe(); lockdown = LockdownProbe(); }
            catch { prime = false; lockdown = true; }
            var want = BridgeWanted(Client.HasCredential, prime, _headset.Paired, lockdown, PanicHeld);
            if (!want)
            {
                if (bridge.Running || _postedLink != null)
                    StopBridge(!Client.HasCredential ? "signed out" : lockdown ? "lockdown" : PanicHeld ? "panic" : !prime ? "not prime" : "unpaired");
                return;
            }
            try
            {
                var link = await bridge.EnsureStartedAsync().ConfigureAwait(false);
                if (link == null) return;
                if (repost) await PostBridgeAsync(link).ConfigureAwait(false);
                else await PostBridgeIfNewAsync(link).ConfigureAwait(false);
            }
            catch (Exception ex) { Log.Information("[VR bridge] evaluate failed: {Kind}", ex.GetType().Name); }
        }

        /// <summary>Closes the bridge and tells the website so, while the account is still known (the credential is
        /// read at once, before any wait). Never blocks the caller.</summary>
        internal void StopBridge(string why)
        {
            if (Interlocked.Exchange(ref _postedLink, null) != null) _ = PostQuietAsync(null);
            Bridge?.Stop(why);
        }

        /// <summary>App exit: the website hears <c>bridge: null</c> and the bridge closes, both waited for at most
        /// <paramref name="wait"/>.</summary>
        internal void ShutdownBridge(TimeSpan wait)
        {
            var started = DateTime.UtcNow;
            Task? post = Interlocked.Exchange(ref _postedLink, null) != null ? PostQuietAsync(null) : null;
            Bridge?.StopNow("exit", wait);
            if (post == null) return;
            var left = wait - (DateTime.UtcNow - started);
            try { post.Wait(left > TimeSpan.FromMilliseconds(300) ? left : TimeSpan.FromMilliseconds(300)); }
            catch (Exception ex) { Log.Information("[VR bridge] exit post failed: {Kind}", ex.GetType().Name); }
        }

        private Task PostBridgeIfNewAsync(VrBridgeLink link) =>
            Equals(Volatile.Read(ref _postedLink), link) ? Task.CompletedTask : PostBridgeAsync(link);

        private Task PostBridgeAsync(VrBridgeLink link)
        {
            Volatile.Write(ref _postedLink, link);
            return PostQuietAsync(link);
        }

        /// <summary>The post itself: counts and outcomes only in the log, never the address or the token.</summary>
        private async Task PostQuietAsync(VrBridgeLink? link)
        {
            try
            {
                var r = await Client.PostBridgeAsync(link).ConfigureAwait(false);
                if (!r.Ok) Log.Information("[VR bridge] address post ({What}): {Outcome}", link == null ? "stopped" : "running", r.Outcome);
            }
            catch (Exception ex) { Log.Information("[VR bridge] address post failed: {Kind}", ex.GetType().Name); }
        }
    }
}
