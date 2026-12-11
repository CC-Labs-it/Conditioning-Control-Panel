using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using Serilog;

namespace CCP.Core.Vr
{
    /// <summary>
    /// The CCP home bridge: HTTPS on the PC's private LAN address (never 0.0.0.0, never a public address), a fresh
    /// token per start, the kit servers' routes for the subset BRIEF-BRIDGE names. A small TcpListener + SslStream
    /// HTTP/1.1 server: keep-alive, Range, fixed-length answers, a request head cap, timeouts, at most
    /// <see cref="MaxConnections"/> connections. Start it with <see cref="StartAsync"/>, stop it with DisposeAsync.
    /// </summary>
    public sealed partial class VrBridge : IAsyncDisposable
    {
        public const int MaxConnections = 32;
        public const int PortTries = 10;
        internal static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);
        internal static readonly TimeSpan HeadTimeout = TimeSpan.FromSeconds(15);
        internal static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(30);

        private readonly VrBridgeOptions _options;
        private readonly IVrBridgeSources _sources;
        private readonly IReadOnlyList<string> _origins;
        private readonly TcpListener _listener;
        private readonly X509Certificate2 _cert;
        private readonly HttpClient _http;
        private readonly CancellationTokenSource _cts = new();
        private readonly ConcurrentDictionary<long, Stream> _open = new();
        private readonly byte[] _idKey = RandomNumberGenerator.GetBytes(32);
        private readonly string _version;
        private Task _acceptLoop = Task.CompletedTask;
        private long _nextConnection;
        private int _disposed;

        public Uri BaseUrl { get; }
        public string Token { get; }
        public VrBridgeStats Stats { get; } = new();

        /// <summary>The address and port the bridge listens on (added by lane CORE).</summary>
        public IPEndPoint EndPoint { get; }

        /// <summary>SHA-256 of the certificate, upper-case hex (added by lane CORE: a host may show or log it).</summary>
        public string CertificateSha256 { get; }

        internal X509Certificate2 Certificate => _cert;

        private VrBridge(VrBridgeOptions options, IVrBridgeSources sources, TcpListener listener, X509Certificate2 cert,
                         HttpMessageHandler upstream)
        {
            _options = options;
            _sources = sources;
            _origins = VrBridgeRules.NormaliseOrigins(options.AllowedOrigins);
            _listener = listener;
            _cert = cert;
            _http = new HttpClient(upstream, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
            EndPoint = (IPEndPoint)listener.LocalEndpoint;
            var host = EndPoint.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{EndPoint.Address}]" : EndPoint.Address.ToString();
            BaseUrl = new Uri($"https://{host}:{EndPoint.Port}/");
            Token = VrBridgeRules.NewToken();
            CertificateSha256 = Convert.ToHexString(SHA256.HashData(cert.RawData));
            _version = !string.IsNullOrWhiteSpace(options.AppVersion)
                ? options.AppVersion.Trim()
                : global::ConditioningControlPanel.CoreReleaseContent.AppVersion;   // the version the head seeds (core-guards Guard 1)
        }

        public static Task<VrBridge> StartAsync(VrBridgeOptions options, IVrBridgeSources sources, CancellationToken ct)
            => StartAsync(options, sources, ct, null);

        /// <summary>Tests pass their own upstream handler; the host and address rules still run before it.</summary>
        internal static async Task<VrBridge> StartAsync(VrBridgeOptions options, IVrBridgeSources sources, CancellationToken ct,
                                                        HttpMessageHandler? upstream)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (sources == null) throw new ArgumentNullException(nameof(sources));
            if (string.IsNullOrWhiteSpace(options.DataDir)) throw new ArgumentException("DataDir is required", nameof(options));
            if (options.PreferredPort < 0 || options.PreferredPort > 65535) throw new ArgumentOutOfRangeException(nameof(options));

            var lan = VrBridgeNet.LanAddresses();
            IPAddress bind;
            if (options.BindAddress != null)
            {
                if (!VrBridgeRules.IsAcceptableBind(options.BindAddress))
                    throw new ArgumentException("the bridge listens only on a private LAN or loopback address", nameof(options));
                bind = options.BindAddress;
            }
            else
            {
                bind = lan.Count > 0 ? lan[0] : throw new InvalidOperationException("no private LAN address on this PC");
            }

            var cert = await Task.Run(() => VrBridgeCert.LoadOrCreate(options.DataDir, bind, lan), ct).ConfigureAwait(false);
            TcpListener listener;
            try { listener = Listen(bind, options.PreferredPort); }
            catch { cert.Dispose(); throw; }

            var bridge = new VrBridge(options, sources, listener, cert, upstream ?? VrBridgeNet.UpstreamHandler());
            bridge._acceptLoop = Task.Run(bridge.AcceptLoopAsync);
            Log.Information("VR bridge: listening on port {Port}", bridge.EndPoint.Port);
            return bridge;
        }

        /// <summary>The preferred port, else the next free of <see cref="PortTries"/>, else one the system picks.</summary>
        private static TcpListener Listen(IPAddress bind, int preferred)
        {
            if (preferred > 0)
            {
                for (int p = preferred; p < preferred + PortTries && p <= 65535; p++)
                {
                    var l = new TcpListener(bind, p);
                    try { Exclusive(l); l.Start(); return l; }
                    catch (SocketException) { l.Stop(); }
                }
            }
            var any = new TcpListener(bind, 0);
            Exclusive(any);
            any.Start();
            return any;
        }

        private static void Exclusive(TcpListener l)
        {
            if (OperatingSystem.IsWindows()) l.ExclusiveAddressUse = true;
        }

        private async Task AcceptLoopAsync()
        {
            var ct = _cts.Token;
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
                catch { break; }
                if (_open.Count >= MaxConnections) { client.Dispose(); continue; }
                _ = Task.Run(() => ServeConnectionAsync(client));
            }
        }

        private async Task ServeConnectionAsync(TcpClient client)
        {
            long id = Interlocked.Increment(ref _nextConnection);
            using (client)
            {
                client.NoDelay = true;
                var ssl = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
                _open[id] = ssl;
                try
                {
                    if (_cts.IsCancellationRequested) return;
                    using (var hs = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token))
                    {
                        hs.CancelAfter(HandshakeTimeout);
                        try
                        {
                            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                            {
                                ServerCertificate = _cert,
                                ClientCertificateRequired = false,
                                EnabledSslProtocols = SslProtocols.None,          // the system's choice
                                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                            }, hs.Token).ConfigureAwait(false);
                        }
                        catch
                        {
                            Interlocked.Increment(ref Stats.tlsFailures);
                            return;
                        }
                    }
                    Interlocked.Increment(ref Stats.connections);
                    var http = new VrHttpConnection(ssl);
                    bool first = true;
                    while (!_cts.IsCancellationRequested)
                    {
                        VrHttpRequest? req;
                        using (var rt = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token))
                        {
                            rt.CancelAfter(first ? HeadTimeout : IdleTimeout);
                            try { req = await http.ReadRequestAsync(rt.Token).ConfigureAwait(false); }
                            catch (VrHttpError e)
                            {
                                try { await http.WriteHeadAsync(e.Status, NoStore(), 0, false, _cts.Token).ConfigureAwait(false); } catch { }
                                return;
                            }
                            catch { return; }
                        }
                        if (req == null) return;
                        first = false;
                        bool keep;
                        try { keep = await HandleAsync(http, req, _cts.Token).ConfigureAwait(false); }
                        catch { return; }
                        if (!keep) return;
                    }
                }
                finally
                {
                    _open.TryRemove(id, out _);
                    try { ssl.Dispose(); } catch { }
                }
            }
        }

        private static List<KeyValuePair<string, string>> NoStore() => new()
        {
            new("Cache-Control", "no-store"),
            new("X-Content-Type-Options", "nosniff"),
        };

        /// <summary>Stops listening, closes every open connection and pass-through, logs the counts.</summary>
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try { _cts.Cancel(); } catch { }
            try { _listener.Stop(); } catch { }
            foreach (var s in _open.Values) { try { s.Dispose(); } catch { } }
            try { await _acceptLoop.ConfigureAwait(false); } catch { }
            // connections notice the closed streams and leave; give them a moment before the client and key go
            for (int i = 0; i < 50 && !_open.IsEmpty; i++) await Task.Delay(20).ConfigureAwait(false);
            _http.Dispose();
            _cert.Dispose();   // _cts stays undisposed: a straggling connection may still read its token
            Log.Information("VR bridge: stopped; {Counts}", Stats.ToString());
        }
    }
}
