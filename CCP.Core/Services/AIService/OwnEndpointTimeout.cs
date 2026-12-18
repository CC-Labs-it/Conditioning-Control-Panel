using System;
using System.Net;
using System.Net.Sockets;

namespace ConditioningControlPanel.Services.AIService
{
    /// <summary>
    /// Row B68 (#1661): how long the own-key AI client waits for one answer. A model on the member's own PC or home
    /// network can take minutes on a slow machine, so it gets the built-in local client's 5 minutes
    /// (<c>LocalAiService</c>); a hosted endpoint keeps 60 seconds. Only a literal loopback or private ADDRESS counts,
    /// plus the name <c>localhost</c>: any other host name (even one that reads like "192.168.1.5.example.com" or
    /// "local-ai") is not resolved and is treated as hosted.
    /// </summary>
    internal static class OwnEndpointTimeout
    {
        public static readonly TimeSpan Hosted = TimeSpan.FromSeconds(60);
        public static readonly TimeSpan Local = TimeSpan.FromMinutes(5);

        public static TimeSpan For(Uri? endpoint) => IsLocal(endpoint) ? Local : Hosted;

        public static bool IsLocal(Uri? endpoint)
        {
            if (endpoint == null || !endpoint.IsAbsoluteUri) return false;
            var host = endpoint.Host.Trim('[', ']');
            if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;
            if (!IPAddress.TryParse(host, out var ip)) return false;
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (IPAddress.IsLoopback(ip)) return true;
            if (ip.AddressFamily == AddressFamily.InterNetworkV6)
                return ip.IsIPv6UniqueLocal || ip.IsIPv6LinkLocal;
            if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
            var b = ip.GetAddressBytes();
            return b[0] == 10
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254);
        }
    }
}
