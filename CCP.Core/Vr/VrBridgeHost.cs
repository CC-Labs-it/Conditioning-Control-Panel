// Moved to CCP.Core on the port line (lane zvr, 2026-12-11) from ConditioningControlPanel/Services/Vr: both heads
// share it. App.* locators became Core seams (Serilog Log, CoreSettings, CorePaths, CoreAccount, LockdownService.Current).
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CCP.Core.Vr;
using Serilog;

namespace ConditioningControlPanel.Services.Vr
{
    // VrBridgeLink (the address and token of a running bridge) lives in CCP.Core/Vr/VrModels.cs with the intent.

    /// <summary>Why the last start failed: the VR page says it in one plain line.</summary>
    public enum VrBridgeFailure { None, NoLanAddress, Other }

    /// <summary>A started bridge, as the host sees it (the real one wraps CCP.Core.Vr.VrBridge).</summary>
    public interface IVrBridgeRun : IAsyncDisposable
    {
        Uri BaseUrl { get; }
        string Token { get; }
        /// <summary>The bridge's counts for the PC's checklist (lane PCUX); null when the run keeps none.</summary>
        VrBridgeCounts? Counts => null;
        /// <summary>Reads a video's page at send time and holds the answer for the headset (lane PCUX).</summary>
        Task<bool> ResolveAheadAsync(string videoId, CancellationToken ct) => Task.FromResult(false);
    }

    /// <summary>
    /// The home bridge in the app (VrService.Bridge, both heads): one start, one stop, one bridge at a time. WHEN it runs is
    /// VrService.Bridge.cs (BRIEF-VRFIRST): while the app is open, signed in with Prime and a headset is paired; it
    /// stops on panic (GameSurfaces "vr"), Lockdown, sign-out, exit, unpair and a lost Prime.
    ///
    /// <para>A start that fails is tried again on the next minute beat or the next send from this PC.</para>
    /// </summary>
    public sealed class VrBridgeHost
    {
        /// <summary>Origins the bridge answers CORS for (BRIEF-BRIDGE: the website's page only).</summary>
        public static readonly IReadOnlyList<string> SiteOrigins = new[] { "https://app.cclabs.app" };

        private readonly Func<CancellationToken, Task<IVrBridgeRun>> _start;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private IVrBridgeRun? _run;
        private int _stopEpoch;   // moves on every Stop: a start that was in flight across a stop is closed again

        /// <summary>Raised (on a worker) after the bridge stopped; the host restores what it changed.</summary>
        public event Action? Stopped;

        public VrBridgeHost(Func<CancellationToken, Task<IVrBridgeRun>> start)
        {
            _start = start ?? throw new ArgumentNullException(nameof(start));
        }

        /// <summary>The app's bridge: CCP.Core's VrBridge over <paramref name="sources"/>.</summary>
        public static VrBridgeHost CreateDefault(IVrBridgeSources sources) =>
            new(async ct => new CoreRun(await VrBridge.StartAsync(DefaultOptions(), sources, ct).ConfigureAwait(false)));

        public static VrBridgeOptions DefaultOptions() => new(
            DataDir: Path.Combine(CorePaths.UserData, "vr", "bridge"),
#if DEBUG
            AllowedOrigins: WithExtraOrigins(SiteOrigins, Environment.GetEnvironmentVariable("CCP_VR_EXTRA_ORIGINS")),
#else
            AllowedOrigins: SiteOrigins,
#endif
            UserAgent: Fyp.Online.ScrolllerSource.HonestUserAgent,
            AppVersion: CoreReleaseContent.AppVersion);

#if DEBUG
        /// <summary>DEBUG-only test switch (kit end-to-end run): env CCP_VR_EXTRA_ORIGINS, a comma list of https
        /// origins (the kit's page on the LAN), added after the site's. Anything that is not a bare https origin
        /// is dropped. A Release build answers the site's origin only.</summary>
        public static IReadOnlyList<string> WithExtraOrigins(IReadOnlyList<string> site, string? extra)
        {
            var list = new List<string>(site);
            foreach (var part in (extra ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!Uri.TryCreate(part, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) continue;
                if (!string.IsNullOrEmpty(u.UserInfo) || u.AbsolutePath != "/" || !string.IsNullOrEmpty(u.Query) || !string.IsNullOrEmpty(u.Fragment)) continue;
                var o = u.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
                if (!list.Contains(o)) list.Add(o);
            }
            return list;
        }
#endif

        public bool Running => Volatile.Read(ref _run) != null;

        /// <summary>The last start's failure (None after a good start). CCP.Core throws
        /// InvalidOperationException when the PC has no private LAN address.</summary>
        public VrBridgeFailure LastFailure { get; private set; }

        /// <summary>The running bridge's counts (lane PCUX: the checklist reads hello, accept, resolve and media bytes), or null.</summary>
        public VrBridgeCounts? Counts => Volatile.Read(ref _run)?.Counts;

        /// <summary>Lane PCUX: the video's HypnoTube page is opened and read at SEND time, and the bridge holds that read so
        /// the headset starts the video at once. False when no bridge runs or the page could not be read.</summary>
        public async Task<bool> ResolveAheadAsync(string videoId, CancellationToken ct = default)
        {
            var run = Volatile.Read(ref _run);
            if (run == null) return false;
            try { return await run.ResolveAheadAsync(videoId, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return false; }
            catch (Exception ex)
            {
                Log.Information("[VR bridge] resolve ahead failed: {Kind}", ex.GetType().Name);
                return false;
            }
        }

        /// <summary>The running bridge's link, or null.</summary>
        public VrBridgeLink? Link => _run is { } r ? new VrBridgeLink(r.BaseUrl, r.Token) : null;

        /// <summary>Starts the bridge when it is not running, and answers its link; null when the start
        /// failed (logged by kind only, never an address or the token).</summary>
        public async Task<VrBridgeLink?> EnsureStartedAsync(CancellationToken ct = default)
        {
            var epoch = Volatile.Read(ref _stopEpoch);
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (_run != null) return new VrBridgeLink(_run.BaseUrl, _run.Token);
                if (epoch != Volatile.Read(ref _stopEpoch)) return null;
                try
                {
                    var run = await _start(ct).ConfigureAwait(false);
                    if (epoch != Volatile.Read(ref _stopEpoch))
                    {
                        // A panic, Lockdown or sign-out came while the bridge was starting: it never opens.
                        await DisposeRunAsync(run, "stopped while starting").ConfigureAwait(false);
                        return null;
                    }
                    _run = run;
                    LastFailure = VrBridgeFailure.None;
                    Log.Information("[VR bridge] started");
                    return new VrBridgeLink(run.BaseUrl, run.Token);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    LastFailure = ex is InvalidOperationException ? VrBridgeFailure.NoLanAddress : VrBridgeFailure.Other;
                    Log.Warning("[VR bridge] start failed: {Kind}", ex.GetType().Name);
                    return null;
                }
            }
            finally { _gate.Release(); }
        }

        /// <summary>Stops the bridge if it runs. Never blocks the caller (panic, Lockdown, sign-out call
        /// this on the UI thread): the listener is closed on a worker.</summary>
        public void Stop(string why)
        {
            Interlocked.Increment(ref _stopEpoch);
            var run = Interlocked.Exchange(ref _run, null);
            if (run == null) return;
            _ = Task.Run(() => DisposeRunAsync(run, why));
        }

        /// <summary>App exit: stops the bridge and waits for it, at most <paramref name="wait"/>.</summary>
        public void StopNow(string why, TimeSpan wait)
        {
            Interlocked.Increment(ref _stopEpoch);
            var run = Interlocked.Exchange(ref _run, null);
            if (run == null) return;
            try { Task.Run(() => DisposeRunAsync(run, why)).Wait(wait); }
            catch (Exception ex) { Log.Debug("[VR bridge] stop on exit: {E}", ex.Message); }
        }

        private async Task DisposeRunAsync(IVrBridgeRun run, string why)
        {
            try { await run.DisposeAsync().ConfigureAwait(false); }
            catch (Exception ex) { Log.Information("[VR bridge] stop failed: {Kind}", ex.GetType().Name); }
            Log.Information("[VR bridge] stopped ({Why})", why);
            try { Stopped?.Invoke(); }
            catch (Exception ex) { Log.Debug("[VR bridge] Stopped handler threw: {E}", ex.Message); }
        }

        private sealed class CoreRun : IVrBridgeRun
        {
            private readonly VrBridge _bridge;
            public CoreRun(VrBridge bridge) { _bridge = bridge; }
            public Uri BaseUrl => _bridge.BaseUrl;
            public string Token => _bridge.Token;
            public VrBridgeCounts? Counts => VrBridgeCounts.From(_bridge.Stats);
            public Task<bool> ResolveAheadAsync(string videoId, CancellationToken ct) => _bridge.ResolveAheadAsync(videoId, ct);
            public ValueTask DisposeAsync() => _bridge.DisposeAsync();
        }
    }
}
