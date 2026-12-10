using System.Threading;

namespace CCP.Core.Vr
{
    /// <summary>The bridge's counts. Counts only: never an address, a path, a title or a token.</summary>
    public sealed class VrBridgeStats
    {
        internal long connections, tlsFailures, requests, unauthorized, refused, notFound, resolves, resolveFailures,
            mediaRequests, mediaBytes, posterRequests, posterBytes, upstreamErrors, upstreamRetries, manifests,
            ownRequests, ownBytes, phrases, fypStats, hellos, accepts, posterFetches;

        public long Connections => Interlocked.Read(ref connections);
        public long TlsFailures => Interlocked.Read(ref tlsFailures);
        public long Requests => Interlocked.Read(ref requests);
        public long Unauthorized => Interlocked.Read(ref unauthorized);
        public long Refused => Interlocked.Read(ref refused);
        public long NotFound => Interlocked.Read(ref notFound);
        public long Resolves => Interlocked.Read(ref resolves);
        public long ResolveFailures => Interlocked.Read(ref resolveFailures);
        public long MediaRequests => Interlocked.Read(ref mediaRequests);
        public long MediaBytes => Interlocked.Read(ref mediaBytes);
        public long PosterRequests => Interlocked.Read(ref posterRequests);
        public long PosterBytes => Interlocked.Read(ref posterBytes);
        /// <summary>Lane POSTER: thumbnails fetched from their host (the rest came from memory); never a page read.</summary>
        public long PosterFetches => Interlocked.Read(ref posterFetches);
        public long UpstreamErrors => Interlocked.Read(ref upstreamErrors);
        public long UpstreamRetries => Interlocked.Read(ref upstreamRetries);
        public long Manifests => Interlocked.Read(ref manifests);
        public long OwnRequests => Interlocked.Read(ref ownRequests);
        public long OwnBytes => Interlocked.Read(ref ownBytes);
        public long Phrases => Interlocked.Read(ref phrases);
        public long FypStats => Interlocked.Read(ref fypStats);
        /// <summary>Authorised /__bridge/hello answers: the headset page reached this PC (lane PCUX: the PC's checklist).</summary>
        public long Hellos => Interlocked.Read(ref hellos);
        /// <summary>Accept pages served: the headset trusted this PC's certificate (lane PCUX).</summary>
        public long Accepts => Interlocked.Read(ref accepts);

        public override string ToString()
            => $"connections {Connections} (tls failures {TlsFailures}), requests {Requests}, unauthorized {Unauthorized}, "
             + $"refused {Refused}, not found {NotFound}, resolves {Resolves} (failed {ResolveFailures}), "
             + $"media {MediaRequests} ({MediaBytes} bytes), posters {PosterRequests} ({PosterBytes} bytes, {PosterFetches} fetched), "
             + $"upstream errors {UpstreamErrors}, retries {UpstreamRetries}, manifests {Manifests}, "
             + $"own files {OwnRequests} ({OwnBytes} bytes), phrases {Phrases}, fyp stats {FypStats}, hellos {Hellos}, accepts {Accepts}";
    }
}
