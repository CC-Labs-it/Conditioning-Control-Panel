using System;
using ConditioningControlPanel.Models;
using Microsoft.Web.WebView2.Core;
using Newtonsoft.Json.Linq;

namespace ConditioningControlPanel.Services.Tc;

/// <summary>What the watchdog does on a tick.</summary>
internal enum TcWatchVerdict { Keep, Close }

/// <summary>
/// The pure half of <see cref="TcHostService"/>'s window: the init frame (CONTRACT.md section 2 + 3.1,
/// Contract v2 caps from <see cref="TcRules.Caps"/>), the host frames it sends, the watchdog and the
/// close handshake timings. No I/O and no App statics.
/// </summary>
internal static class TcHostRules
{
    /// <summary>Before the page's ready: close when nothing at all came for this long.</summary>
    public static readonly TimeSpan BootLimit = TimeSpan.FromSeconds(45);

    /// <summary>After ready: the page beats every 5 s; this much silence closes the window. Generous on
    /// purpose: a heavy scene load may hold the page's thread, and the contract has no ping.</summary>
    public static readonly TimeSpan SilenceLimit = TimeSpan.FromSeconds(90);

    /// <summary>The page answers <c>close</c> with <c>exit-done</c> within this (CONTRACT.md section 2).</summary>
    public static readonly TimeSpan CloseAnswer = TimeSpan.FromMilliseconds(300);

    /// <summary>The host force-closes this long after it asked, answer or not.</summary>
    public static readonly TimeSpan CloseForce = TimeSpan.FromMilliseconds(800);

    public const string ReasonPanic = "panic";
    public const string ReasonFocus = "focus";

    public static TcWatchVerdict Watch(bool ready, TimeSpan sinceAnyMessage, TimeSpan sinceHeartbeat)
        => ready
            ? (sinceHeartbeat >= SilenceLimit ? TcWatchVerdict.Close : TcWatchVerdict.Keep)
            : (sinceAnyMessage >= BootLimit ? TcWatchVerdict.Close : TcWatchVerdict.Keep);

    /// <summary>
    /// What a WebView2 process failure does to the window (ccp-bugs #1903). WebView2 starts a new GPU,
    /// utility or plugin process by itself and the page keeps running, so those keep the window; a dead
    /// browser or render process has no page left and closes it. A page that did die without a kind
    /// listed here still goes silent and is closed by <see cref="Watch"/>.
    /// </summary>
    public static TcWatchVerdict ProcessFailed(CoreWebView2ProcessFailedKind kind) => kind switch
    {
        CoreWebView2ProcessFailedKind.GpuProcessExited => TcWatchVerdict.Keep,
        CoreWebView2ProcessFailedKind.UtilityProcessExited => TcWatchVerdict.Keep,
        CoreWebView2ProcessFailedKind.PpapiPluginProcessExited => TcWatchVerdict.Keep,
        CoreWebView2ProcessFailedKind.PpapiBrokerProcessExited => TcWatchVerdict.Keep,
        _ => TcWatchVerdict.Close,
    };

    /// <summary>A graceful close (the page's own exit, or a host <c>close</c>) ends on <c>exit-done</c> or
    /// at <see cref="CloseForce"/>, whichever comes first.</summary>
    public static bool CloseNow(bool exitDone, TimeSpan sinceAsked) => exitDone || sinceAsked >= CloseForce;

    /// <summary>The active mod as the page's <c>mod</c> id; community mods read as default.</summary>
    public static string ModWire(string? activeModId) => activeModId switch
    {
        BuiltInMods.BambiSleepId => "bambi",
        BuiltInMods.SissyHypnoId => "sissy",
        BuiltInMods.DronificationId => "drone",
        BuiltInMods.LockedId => "locked",
        _ => "default",
    };

    public static string MotionWire(MotionLevel level) => level switch
    {
        MotionLevel.Reduced => "reduced",
        MotionLevel.Off => "off",
        _ => "full",
    };

    /// <summary>The one origin the app's own library rows come from (the <c>ccp.assets</c> mapping, CONTRACT.md 3.3).</summary>
    public const string OwnMediaOrigin = "https://ccp.assets";

    /// <summary><c>caps.ownMedia</c>: the library, no folder of its own (the folder row and its window stay the browser's).</summary>
    public static JObject OwnMediaCap() => new() { ["library"] = true, ["mediaOrigin"] = OwnMediaOrigin };

    /// <summary>
    /// The boot frame. <paramref name="v2Caps"/> comes from <see cref="TcRules.Caps"/>. Pictures go out as
    /// the device-origin Scrolller cap (<see cref="TcMediaRules.ScrolllerCap"/>, consent = the gate's answer);
    /// <paramref name="sparkles"/> is true when a claim can be made (signed in); <paramref name="toysConnected"/>
    /// is the toy read at run start (CONTRACT.md 3.1). Words are the Circe recorded bank for every mod (never synthetic speech).
    /// <paramref name="ownMedia"/> false leaves <c>caps.ownMedia</c> out, for a host that cannot answer <c>own-media-list</c> yet.
    /// <paramref name="offlineMode"/> picks the remote music cap (<see cref="TcRemoteMediaRules.Cap"/>): bases online,
    /// an empty <c>media</c> in Offline Mode.
    /// <paramref name="lighter"/>, <paramref name="oggAudio"/>, and <paramref name="shmCompositor"/> emit optional
    /// <c>caps.lighter</c>, <c>caps.oggAudio</c>, and <c>caps.shmCompositor</c> booleans only when non-null
    /// (omitted on hosts that do not advertise them).
    /// <paramref name="season"/> is the server's Christmas switch (<see cref="TcSeasonGate.Cap"/>, 7.4.10): <c>caps.season</c>
    /// = <c>"off"</c> or <c>"christmas"</c>, and the key stays out for anything else (the game keeps its own dates).
    /// </summary>
    public static JObject InitFrame(string? lang, MotionLevel motion, bool gentle, string? activeModId, JObject v2Caps,
        bool picturesOn = false, bool sparkles = false, bool toys = false, bool toysConnected = false, bool ownMedia = true, bool offlineMode = false,
        bool? lighter = null, bool? oggAudio = null, bool? shmCompositor = null, string? season = null)
    {
        var caps = (JObject)v2Caps.DeepClone();
        caps["scrolller"] = TcMediaRules.ScrolllerCap(picturesOn);
        caps["sparkles"] = sparkles;
        caps["words"] = new JObject { ["bank"] = "circe" };
        caps["toys"] = toys;
        caps["toysConnected"] = toys && toysConnected;
        if (ownMedia) caps["ownMedia"] = OwnMediaCap();   // "Use local files" = the app's own ticked pictures (CONTRACT.md 3.3)
        caps["media"] = TcRemoteMediaRules.Cap(offlineMode);   // 7.4.3: music the installer leaves out, from the media host
        if (lighter is { } lighterValue) caps["lighter"] = lighterValue;
        if (oggAudio is { } oggAudioValue) caps["oggAudio"] = oggAudioValue;
        if (shmCompositor is { } shmCompositorValue) caps["shmCompositor"] = shmCompositorValue;
        caps.Remove("season");
        if (season is TcSeasonGate.CapOff or TcSeasonGate.CapChristmas) caps["season"] = season;
        return new JObject
        {
            ["type"] = "init",
            ["protocol"] = TcRules.Protocol,
            ["lang"] = string.IsNullOrWhiteSpace(lang) ? "en" : lang,
            ["reduced"] = motion != MotionLevel.Full,
            ["motion"] = MotionWire(motion),
            ["gentle"] = gentle,
            ["caps"] = caps,
            ["mod"] = ModWire(activeModId),
        };
    }

    public static JObject Suspend(bool on, string reason)
        => new() { ["type"] = "suspend", ["on"] = on, ["reason"] = reason is ReasonPanic or ReasonFocus or "arcade" ? reason : ReasonFocus };

    public static JObject Close(string reason) => new() { ["type"] = "close", ["reason"] = reason };
}
