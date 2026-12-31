using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace ConditioningControlPanel.Services;

/// Authenticated requests may never be replayed at a different origin.
/// Public media and signed downloads keep the framework redirect behavior.
public sealed class AccountTransport : HttpMessageHandler
{
    private readonly HttpMessageInvoker _public = new(new HttpClientHandler());
    private readonly HttpMessageInvoker _private = new(PrivateHandler());
    internal static HttpClientHandler PrivateHandler() => new() { AllowAutoRedirect = false };

    internal static bool Protected(HttpRequestMessage request) =>
        request.Headers.Authorization != null || request.Headers.Contains("X-Auth-Token") ||
        request.Headers.Contains("X-CCP-Auth-Token") || request.Headers.Contains("X-CCP-Signature") ||
        request.Headers.Contains("X-Bug-Signature") || request.Headers.Contains("X-Caller-Unified-Id") ||
        request.Headers.Contains("X-CCP-Unified-Id");

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
        (Protected(request) ? _private : _public).SendAsync(request, ct);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _private.Dispose();
            _public.Dispose();
        }
        base.Dispose(disposing);
    }
}
