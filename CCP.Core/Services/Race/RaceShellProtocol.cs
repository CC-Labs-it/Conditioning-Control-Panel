using Newtonsoft.Json.Linq;
namespace ConditioningControlPanel.Services.Race;
/// <summary>The Linux Electron 3D game shell's pipe (Assets/web/glassroad-shell/main.js), shared by Racing Thoughts and
/// every heavy 3D game the head launches there. UTF-8 JSON objects, one per line, no stdout diagnostics. Page messages are unwrapped.
/// The shell runs under XWayland (--ozone-platform=x11) so every configured panic key reaches X11.
/// A non-x11 backend is refused unless the configured panic key is Escape.
/// Shell emits shell-loaded {displayBackend:"x11"|"wayland"} from the actual window backend after navigation, shell-focus {active}, shell-escape on non-repeat
/// keydown with a positive, increasing sequence per process (repeat deliveries keep the same sequence) and the
/// displayBackend of the window that took the key, shell-escape-up on its keyup (the leash hold-to-cut).
/// One panic source per session, never both (LinuxRaceHost.X11Source): the X11 listener when it listens and the shell runs under X11, else the shell.
/// Host sends launch {url, relay?} as the first stdin frame (url: a loopback game page with its run token; relay: the
/// Scrolller relay origin), then focus, shell-reload, shell-fullscreen, shell-close or the game's own frames. EOF in either direction ends the session.</summary>
public static class RaceShellProtocol
{
    public const string Loaded = "shell-loaded", Focus = "shell-focus", Escape = "shell-escape", EscapeUp = "shell-escape-up";
    /// <summary>Electron reported the page unresponsive: the watchdog waits as for a course build (WPF GlassroadHostService.cs:222).</summary>
    public const string Unresponsive = "shell-unresponsive";
    /// <summary>Host to shell: load the launch page again (the in-process WebHost.Navigate(PageUrl) reload).</summary>
    public const string Reload = "shell-reload";
    /// <summary>Host to shell: {on} puts the shell's window in or out of fullscreen (a page's host fullscreen ask).</summary>
    public const string Fullscreen = "shell-fullscreen";
    /// <summary>A new press of the shell's Escape (repeat deliveries keep their sequence), dropped when X11 is the panic source.</summary>
    public static bool AcceptEscape(ref long last, long sequence, bool x11Source)
        { if (sequence <= last) return false; last = sequence; return !x11Source; }
    public const int MaxLineLength = 64 * 1024;
    public static JObject Parse(string line)
    {
        if (line.Length > MaxLineLength) throw new System.FormatException("Race frame too large");
        return JObject.Parse(line);
    }

    /// <summary>The page's own origin in the shell: every request on it goes to the asset server with the run's token.</summary>
    public const string ShellOrigin = "ccp-race://game";
    /// <summary>The shell's media host, WPF's own (GlassroadOwnMediaRules.MediaOrigin): the shell serves
    /// <c>https://ccp.assets/&lt;rel&gt;</c> from the asset server's <c>/ccp.assets/&lt;rel&gt;</c> with the run's token
    /// (main.js), because the page there sits on <c>ccp-race://game</c> and the loopback origin is not its own.</summary>
    public const string MediaOrigin = "https://ccp.assets";
    private const string AssetsPath = "/ccp.assets/";
    /// <summary>Server paths the shell's media host passes through unchanged (<c>https://ccp.assets/ccp.media-atlas/...</c> is
    /// the server's <c>/ccp.media-atlas/...</c>); main.js keeps the same list. Pages that check a media or expo origin
    /// (glassroad boot.js, fuzz edition.js expoBaseOk) take https://ccp.assets.</summary>
    public static readonly string[] MediaPaths =
        { "/ccp.race-folder/", "/ccp.race-scrolller/", "/ccp.race-atlas/", "/ccp.media-atlas/", "/ccp.expo/", "/ccp.tc-folder/" };

    /// <summary>Server page-asset prefixes that move onto <see cref="ShellOrigin"/> (e.g. Back Room bundled fallback loops).
    /// Any other path on the server stays untouched so page origin guards still reject unexpected local URLs.</summary>
    public static readonly string[] ShellPaths = { "/backroom/" };

    /// <summary>The 7 heavy 3D game pages the generalized Linux shell (Electron or --webkit-race) is allowed to launch.</summary>
    public static readonly string[] GamePages =
    {
        "/glassroad/index.html",
        "/dtrh/index.html",
        "/backroom/index.html",
        "/dressing/room/index.html",
        "/piecebypiece/index.html",
        "/prizecounter/index.html",
        "/fuzz/index.html",
    };

    public static bool IsAllowedGamePage(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        foreach (var p in GamePages)
            if (string.Equals(path, p, System.StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>A host frame as the shell's page must see it: every library url on the asset server
    /// (<paramref name="serverOrigin"/> + <c>/ccp.assets/</c>) and every <see cref="MediaPaths"/> url moves to
    /// <see cref="MediaOrigin"/>; any other url on the server moves to <see cref="ShellOrigin"/> (same path, the page's own
    /// origin); the init's own-media cap names the media origin, and a Scrolller cap says it too (boot.js: rows off that
    /// one origin are refused, as on WPF). Nothing else changes; the frame is copied, never edited in place.</summary>
    public static JObject ToShell(JObject frame, string serverOrigin)
    {
        var copy = (JObject)frame.DeepClone();
        // The shell's own launch frame must keep its loopback http://127.0.0.1:<port> URL for launchUrl() validation.
        if ((string?)copy["type"] == "launch") return copy;
        Rewrite(copy, serverOrigin.TrimEnd('/'));
        if ((string?)copy["type"] == "init" && copy["caps"] is JObject caps)
        {
            if (caps["ownMedia"] is JObject own
                && (own["mediaOrigin"] != null || own["library"]?.Value<bool>() == true || own["pickFolder"]?.Value<bool>() == true))
                own["mediaOrigin"] = MediaOrigin;
            if (caps["scrolller"] is JObject scrolller) scrolller["mediaOrigin"] = MediaOrigin;
        }
        return copy;
    }

    private static void Rewrite(JToken token, string baseOrigin)
    {
        switch (token)
        {
            case JObject o: foreach (var p in o.Properties()) Rewrite(p.Value, baseOrigin); break;
            case JArray a: foreach (var t in a) Rewrite(t, baseOrigin); break;
            case JValue { Type: JTokenType.String } v when ((string)v!).StartsWith(baseOrigin + "/", System.StringComparison.Ordinal):
                if (ToShellUrl(((string)v!).Substring(baseOrigin.Length)) is { } rewritten) v.Value = rewritten;
                break;
        }
    }

    private static string? ToShellUrl(string path)
    {
        if (path.StartsWith(AssetsPath, System.StringComparison.Ordinal)) return MediaOrigin + "/" + path.Substring(AssetsPath.Length);
        foreach (var media in MediaPaths)
            if (path.StartsWith(media, System.StringComparison.Ordinal)) return MediaOrigin + path;
        foreach (var page in ShellPaths)
            if (path.StartsWith(page, System.StringComparison.Ordinal)) return ShellOrigin + path;
        return null;
    }
}
