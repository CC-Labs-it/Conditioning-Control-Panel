using Newtonsoft.Json.Linq;
namespace ConditioningControlPanel.Services.Race;
/// <summary>UTF-8 JSON objects, one per line, no stdout diagnostics. Page messages are unwrapped.
/// The shell runs under XWayland (--ozone-platform=x11) so every configured panic key reaches X11.
/// A non-x11 backend is refused unless the configured panic key is Escape.
/// Shell emits shell-loaded {displayBackend:"x11"|"wayland"} from the actual window backend after navigation, shell-focus {active}, shell-escape on non-repeat
/// keydown with a positive, increasing sequence per process (repeat deliveries keep the same sequence) and the
/// displayBackend of the window that took the key, shell-escape-up on its keyup (the leash hold-to-cut).
/// One panic source per race session, never both (LinuxRaceHost.X11Source): the X11 listener when it listens and the shell runs under X11, else the shell. Host sends launch {url} as the first stdin frame, then focus or existing Glassroad frames. EOF in either direction ends the race.
/// The rt-race-shell lane must implement this contract; it is absent from the base checkout.</summary>
public static class RaceShellProtocol
{
    public const string Loaded = "shell-loaded", Focus = "shell-focus", Escape = "shell-escape", EscapeUp = "shell-escape-up";
    /// <summary>Electron reported the page unresponsive: the watchdog waits as for a course build (WPF GlassroadHostService.cs:222).</summary>
    public const string Unresponsive = "shell-unresponsive";
    /// <summary>A new press of the shell's Escape (repeat deliveries keep their sequence), dropped when X11 is the panic source.</summary>
    public static bool AcceptEscape(ref long last, long sequence, bool x11Source)
        { if (sequence <= last) return false; last = sequence; return !x11Source; }
    public const int MaxLineLength = 64 * 1024;
    public static JObject Parse(string line)
    {
        if (line.Length > MaxLineLength) throw new System.FormatException("Race frame too large");
        return JObject.Parse(line);
    }

    /// <summary>The shell's media host, WPF's own (GlassroadOwnMediaRules.MediaOrigin): the shell serves
    /// <c>https://ccp.assets/&lt;rel&gt;</c> from the asset server's <c>/ccp.assets/&lt;rel&gt;</c> with the run's token
    /// (main.js), because the page there sits on <c>ccp-race://game</c> and the loopback origin is not its own.</summary>
    public const string MediaOrigin = "https://ccp.assets";
    private const string AssetsPath = "/ccp.assets/";

    /// <summary>A host frame as the shell's page must see it: every library or Scrolller copy url on the asset server
    /// (<paramref name="serverOrigin"/> + <c>/ccp.assets/</c>) moves to <see cref="MediaOrigin"/>, the init's own-media
    /// cap names that origin, and a Scrolller cap says it too (boot.js: rows off that one origin are refused, as on
    /// WPF). Nothing else changes; the frame is copied, never edited in place.</summary>
    public static JObject ToShell(JObject frame, string serverOrigin)
    {
        var copy = (JObject)frame.DeepClone();
        Rewrite(copy, serverOrigin.TrimEnd('/') + AssetsPath);
        if ((string?)copy["type"] == "init" && copy["caps"] is JObject caps)
        {
            if (caps["ownMedia"] is JObject own && own["mediaOrigin"] != null) own["mediaOrigin"] = MediaOrigin;
            if (caps["scrolller"] is JObject scrolller) scrolller["mediaOrigin"] = MediaOrigin;
        }
        return copy;
    }

    private static void Rewrite(JToken token, string assetsPrefix)
    {
        switch (token)
        {
            case JObject o: foreach (var p in o.Properties()) Rewrite(p.Value, assetsPrefix); break;
            case JArray a: foreach (var t in a) Rewrite(t, assetsPrefix); break;
            case JValue { Type: JTokenType.String } v when ((string)v!).StartsWith(assetsPrefix, System.StringComparison.Ordinal):
                v.Value = MediaOrigin + "/" + ((string)v!).Substring(assetsPrefix.Length);
                break;
        }
    }
}
