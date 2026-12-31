using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;

namespace CCP.Core.Vr
{
    /// <summary>The bridge's network edges: which address it listens on, and the public-address rule upstream.</summary>
    internal static class VrBridgeNet
    {
        private static readonly string[] VirtualMarkers =
        {
            "vethernet", "hyper-v", "virtual", "vmware", "virtualbox", "wsl", "docker", "tap-", "tailscale",
            "zerotier", "loopback", "vpn", "wireguard",
        };

        /// <summary>The PC's private IPv4 addresses, the best first: an interface that is up, not virtual by its name,
        /// with an IPv4 default gateway wins (the home router's network is the one the headset is on).</summary>
        public static IReadOnlyList<IPAddress> LanAddresses()
        {
            var scored = new List<(IPAddress Ip, int Score)>();
            NetworkInterface[] nics;
            try { nics = NetworkInterface.GetAllNetworkInterfaces(); }
            catch { return Array.Empty<IPAddress>(); }
            foreach (var nic in nics)
            {
                try
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                    var props = nic.GetIPProperties();
                    int score = 0;
                    foreach (var g in props.GatewayAddresses)
                        if (g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)) { score += 10; break; }
                    var label = (nic.Name + " " + nic.Description).ToLowerInvariant();
                    if (Array.Exists(VirtualMarkers, m => label.Contains(m))) score -= 20;
                    if (nic.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211) score += 2;
                    foreach (var u in props.UnicastAddresses)
                        if (VrBridgeRules.IsPrivateLanV4(u.Address)) scored.Add((u.Address, score));
                }
                catch { /* an interface that cannot be read is skipped */ }
            }
            return scored.OrderByDescending(x => x.Score).Select(x => x.Ip).Distinct().ToList();
        }

        /// <summary>serve-cut's publicLookup and VideoDownloader.ConnectToPublicAddressAsync: the name is resolved and
        /// the connection is made only when every address it gives is public; those same addresses are connected to.</summary>
        public static async ValueTask<Stream> ConnectPublicAsync(DnsEndPoint endPoint, CancellationToken ct)
        {
            // No default proxy on this client (UseProxy = false below), so the CCP_USERDATA_DIR sandbox is kept here,
            // before any DNS lookup: the upstream only ever reaches public addresses, so a sandbox refuses all of it.
            if (ConditioningControlPanel.Services.SandboxNet.Active) throw new HttpRequestException("refused: sandbox");
            var host = endPoint.Host.Trim('[', ']');
            IPAddress[] addresses = IPAddress.TryParse(host, out var literal)
                ? new[] { literal }
                : await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
            if (addresses.Length == 0) throw new HttpRequestException("refused: no address");
            foreach (var a in addresses)
                if (VrBridgeRules.IsBlockedAddress(a)) throw new HttpRequestException("refused: not a public address");
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(addresses, endPoint.Port, ct).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        /// <summary>The upstream client: no redirects followed by itself (the bridge follows at most three, on allowed
        /// hosts only), no cookies, no proxy, no decompression, the public-address connect.</summary>
        public static HttpMessageHandler UpstreamHandler() => new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false, // SandboxNet: ConnectPublicAsync refuses every upstream connect in a sandbox
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectCallback = (ctx, ct) => ConnectPublicAsync(ctx.DnsEndPoint, ct),
        };
    }
}
