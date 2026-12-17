using System;
using System.Net.Http;
using System.Threading.Tasks;

namespace ConditioningControlPanel.Services.Friends;

/// <summary>Only the friends route on the configured proxy accepts account credentials.
/// Disable redirects: a redirect must not forward the custom auth header or the viewer id.</summary>
public static class FriendAvatar
{
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    }) { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 8 * 1024 * 1024 };

    internal static HttpRequestMessage Request(string path, string? proxy, (string UnifiedId, string Token)? identity)
    {
        if (string.IsNullOrEmpty(proxy)) throw new InvalidOperationException("Friends unavailable");
        if (!path.StartsWith('/'))
        {
            if (!Uri.TryCreate(path, UriKind.Absolute, out var remote) || remote.Scheme != Uri.UriSchemeHttps)
                throw new ArgumentException("Expected HTTPS", nameof(path));
            return new HttpRequestMessage(HttpMethod.Get, remote);
        }

        if (path.StartsWith("//", StringComparison.Ordinal) || path.Contains((char)92))
            throw new ArgumentException("Expected proxy path", nameof(path));
        var origin = new Uri(proxy, UriKind.Absolute);
        var target = new Uri(origin, path);
        if ((origin.Scheme != Uri.UriSchemeHttps && !(origin.IsLoopback && origin.Scheme == Uri.UriSchemeHttp))
            || target.GetLeftPart(UriPartial.Authority) != origin.GetLeftPart(UriPartial.Authority))
            throw new ArgumentException("Expected same-origin picture", nameof(path));
        if (!target.AbsolutePath.StartsWith("/v2/friends/avatar/", StringComparison.Ordinal))
            return new HttpRequestMessage(HttpMethod.Get, target);
        if (identity is not { } viewer) throw new InvalidOperationException("Signed out");
        var builder = new UriBuilder(target) { Query = "unified_id=" + Uri.EscapeDataString(viewer.UnifiedId), Fragment = "" };
        var req = new HttpRequestMessage(HttpMethod.Get, builder.Uri);
        req.Headers.Add("X-Auth-Token", viewer.Token);
        return req;
    }

    public static async Task<byte[]> FetchAsync(string path, string? proxy, Func<(string UnifiedId, string Token)?> identity)
    {
        var viewer = identity();
        using var request = Request(path, proxy, viewer);
        using var response = await Http.SendAsync(request).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var data = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
        if (identity()?.UnifiedId != viewer?.UnifiedId) throw new OperationCanceledException("Account changed");
        return data;
    }
}
