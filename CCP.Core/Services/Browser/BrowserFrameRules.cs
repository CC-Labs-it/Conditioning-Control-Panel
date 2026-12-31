using System;
using System.Text.Json;

namespace ConditioningControlPanel.Services.Browser
{
    /// <summary>
    /// Pure rules for what the in-app browser trusts from content it does not control: messages
    /// posted by subframes (any iframe, ads included) and the target of a popup request.
    /// </summary>
    internal static class BrowserFrameRules
    {
        /// <summary>
        /// The only message a subframe may forward to the host: the always-on media reporter
        /// (a document-created script, so it also runs inside an iframe-hosted player). Every
        /// other host message (ccp_exit_fullscreen, fsExit, fsDenied, videoStarted, audioSync*)
        /// is posted by scripts the host runs in the top document only, so a frame sending one
        /// is a spoof. The message must be a JSON object whose "type" is exactly "ccpMedia".
        /// </summary>
        public static bool IsAllowedFromFrame(string? message)
        {
            if (string.IsNullOrEmpty(message) || message.Length > 64 * 1024) return false;
            try
            {
                using var doc = JsonDocument.Parse(message);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return false;
                return root.TryGetProperty("type", out var type)
                    && type.ValueKind == JsonValueKind.String
                    && type.GetString() == "ccpMedia";
            }
            catch (JsonException)
            {
                return false;
            }
        }

        /// <summary>
        /// A popup may only be opened in place when it is an absolute http or https address.
        /// Refuses file:, javascript:, data:, blob:, about:, ms-* and any other scheme, which
        /// would otherwise reach CoreWebView2.Navigate without the checks Navigate() applies.
        /// </summary>
        public static bool IsNavigablePopupUri(string? uri)
        {
            if (string.IsNullOrWhiteSpace(uri)) return false;
            if (!Uri.TryCreate(uri.Trim(), UriKind.Absolute, out var parsed)) return false;
            return parsed.Scheme == Uri.UriSchemeHttps || parsed.Scheme == Uri.UriSchemeHttp;
        }
    }
}
