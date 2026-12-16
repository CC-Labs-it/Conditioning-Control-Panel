using ConditioningControlPanel.Services.Content;
using Newtonsoft.Json.Linq;

namespace ConditioningControlPanel.Services.Tc;

/// <summary>
/// <c>init.caps.media</c> (owner 2026-12-01, 7.4.3; game side <c>fuzz/ui/media-base.js</c>, CONTRACT.md 3.1): T&amp;C 1.0's
/// new lo-fi tracks and its second podcast season are NOT in the installer; the game plays them from the media host
/// (<see cref="MediaHost"/>). The game tries a shipped file first, so the installed tracks and the first season never
/// touch the network. Offline Mode sends <c>media: {}</c>: no remote fetch, the game skips a lo-fi track it cannot play
/// and keeps the shipped podcast season. Our own music, like the radio and the Expo pack, so Offline Mode is the one
/// switch (not the Scrolller consent, which is about other people's pictures). Pure: no I/O, no App statics.
/// </summary>
internal static class TcRemoteMediaRules
{
    public static JObject Cap(bool offlineMode) => offlineMode
        ? new JObject()
        : new JObject { ["lofi"] = MediaHost.TcLofi, ["podcast"] = MediaHost.TcPodcast };
}
