using System.Threading;

namespace ConditioningControlPanel.Services.Tc;

/// <summary>What the radio manifest's <c>"tc": { "christmas": "off" | "on" }</c> block says (7.4.10). <see cref="Unset"/>
/// = no block, or a block in any other shape: the server said nothing.</summary>
public enum TcChristmas
{
    Unset = 0,
    Off = 1,
    On = 2,
}

/// <summary>
/// The server's word on the Terms &amp; Conditioning Christmas season (7.4.10). Fed from the same radio.json the winter
/// look reads (cached copy first, then the fresh one), and independent of <see cref="Season.WinterSeason"/>: the app's
/// winter look and the game's season switch never move each other. The T&amp;C host reads <see cref="Cap"/> into
/// <c>init.caps.season</c> on every page <c>ready</c>; with <see cref="TcChristmas.Unset"/> the key stays out and the
/// game keeps its own built-in dates. Thread safe; default unset.
/// </summary>
public static class TcSeasonGate
{
    /// <summary><c>caps.season</c> when the server switched the season off.</summary>
    public const string CapOff = "off";

    /// <summary><c>caps.season</c> when the server switched the season on.</summary>
    public const string CapChristmas = "christmas";

    private static int _server;

    /// <summary>The last manifest's word (unset until a manifest with a valid block was applied).</summary>
    public static TcChristmas Server => (TcChristmas)Volatile.Read(ref _server);

    /// <summary>From each applied manifest, its block or <see cref="TcChristmas.Unset"/> when it has none, so removing
    /// the block on the server hands the dates back to the game.</summary>
    public static void SetServer(TcChristmas value)
    {
        if (value is not (TcChristmas.Off or TcChristmas.On)) value = TcChristmas.Unset;
        Volatile.Write(ref _server, (int)value);
    }

    /// <summary>The wire value for <c>caps.season</c>, or null when the key must stay out.</summary>
    public static string? CapFor(TcChristmas value) => value switch
    {
        TcChristmas.Off => CapOff,
        TcChristmas.On => CapChristmas,
        _ => null,
    };

    /// <summary><see cref="CapFor"/> of the current word.</summary>
    public static string? Cap => CapFor(Server);
}
