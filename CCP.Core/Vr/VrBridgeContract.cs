using System.Net;
using System.Threading;

namespace CCP.Core.Vr
{
    // The CCP home bridge (BRIEF-BRIDGE, 2026-12-10): a small HTTPS server on the PC's private LAN address that the
    // headset page on app.cclabs.app reads by IP. It answers the kit servers' paths with the kit servers' JSON shapes
    // (C:/wt-vr-kit/deepcut/serve-cut.mjs, dome/serve-dome.mjs, dtrh/serve-dtrh.mjs) for the subset the brief names.
    // BCL only, so the folder cherry-picks onto the port line unchanged; each app supplies an IVrBridgeSources.

    /// <summary>What the app hands the bridge. Every member may be called from a thread-pool thread.</summary>
    public interface IVrBridgeSources
    {
        /// <summary>The host opens the video's real HypnoTube page VISIBLE and muted in its in-app browser, waits for
        /// the page's &lt;video&gt; source, pauses the page player, and answers what it read; null when it could not
        /// (timeout, no source).</summary>
        Task<VrVideoInfo?> ResolveVideoAsync(string videoId, CancellationToken ct);

        /// <summary>The app's media source and Scrolller consent, as the kit reads them.</summary>
        VrMediaSettings GetMediaSettings();

        /// <summary>The pictures folder (EffectiveAssetsPath), unticked files left out.</summary>
        IReadOnlyList<VrOwnFile> GetOwnFiles();

        /// <summary>The subliminal phrases switched on.</summary>
        IReadOnlyList<string> GetActivePhrases();

        /// <summary>The desktop FYP stats file text, or null.</summary>
        string? GetFypStatsJson();

        /// <summary>Lane POSTER: the catalogue thumbnail the app already knows for a HypnoTube id (the VR index's
        /// <c>thumbnail_url</c>, else the catalogue lookup on CCP's own server), as an https address; null when the app
        /// has none. Never opens or reads a HypnoTube page: a thumbnail is not a reason to load one. Added after the
        /// first release of this contract, so a host that does not answer it has no thumbnails (404).</summary>
        Task<Uri?> GetPosterUrlAsync(string videoId, CancellationToken ct) => Task.FromResult<Uri?>(null);
    }

    /// <summary>What the open page gave for one video. MediaUrl and PosterUrl must be https on hypnotube.com or one
    /// of its subdomains; anything else is refused at resolve.</summary>
    public sealed record VrVideoInfo(string Id, string Title, double DurationS, int Width, int Height, string Label,
                                     Uri MediaUrl, Uri? PosterUrl)
    {
        /// <summary>The page the address was read from (answered as <c>pageUrl</c>, as serve-cut does). Optional.</summary>
        public Uri? PageUrl { get; init; }
    }

    public sealed record VrMediaSettings(string Source /* "online" | "local" | "mixed" */, bool Consent, bool Offline);

    public enum VrOwnKind { Image, Video }

    public sealed record VrOwnFile(string FullPath, VrOwnKind Kind);

    /// <summary>
    /// DataDir keeps the bridge's certificate. AllowedOrigins are the page origins CORS answers (default
    /// https://app.cclabs.app when empty). BindAddress null = the PC's private LAN IPv4; an explicit one must be a
    /// private or loopback address (never Any, never public). UserAgent is the app's honest one, sent upstream.
    /// AppVersion is answered by /__bridge/hello (added by lane CORE; empty = the entry assembly's version).
    /// </summary>
    public sealed record VrBridgeOptions(string DataDir, IReadOnlyList<string> AllowedOrigins, int PreferredPort = 47820,
                                         IPAddress? BindAddress = null, string UserAgent = "", string AppVersion = "");
}
