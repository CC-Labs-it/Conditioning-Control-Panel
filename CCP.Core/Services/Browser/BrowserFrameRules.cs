using System;
using System.Text.Json;

namespace ConditioningControlPanel.Services.Browser;

public static class BrowserFrameRules
{
    public static bool IsAllowedFromFrame(string? message)
    {
        if (string.IsNullOrEmpty(message) || message.Length > 64 * 1024) return false;
        try
        {
            using var doc = JsonDocument.Parse(message);
            var root = doc.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("type", out var type)
                && type.ValueKind == JsonValueKind.String
                && type.GetString() == "ccpMedia";
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static bool IsNavigablePopupUri(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri)) return false;
        if (!Uri.TryCreate(uri.Trim(), UriKind.Absolute, out var parsed)) return false;
        return parsed.Scheme == Uri.UriSchemeHttps || parsed.Scheme == Uri.UriSchemeHttp;
    }
}
