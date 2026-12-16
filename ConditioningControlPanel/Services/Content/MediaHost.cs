namespace ConditioningControlPanel.Services.Content;

/// <summary>
/// Where CC Labs keeps the music that does not ship in the installer (owner 2026-12-01, 7.4.3): a Cloudflare R2 bucket
/// served at <see cref="Base"/>. Every path under it is versioned and never overwritten (a new file = a new folder), so a
/// cache can hold a file forever; the only mutable file is <see cref="RadioManifest"/>, served with a five-minute cache.
/// The upload script and the staged files live outside the repo (C:/wt-winter/r2-stage/upload.sh, owner-run).
/// Change the address HERE only.
/// </summary>
public static class MediaHost
{
    /// <summary>The one base address. https, ends in a slash.</summary>
    public const string Base = "https://media.cclabs.app/";

    /// <summary>CC Labs Radio's manifest (radio.json): the one mutable file in the bucket.</summary>
    public const string RadioManifest = Base + "radio/radio.json";

    /// <summary>Radio songs fetched by the manifest rows, first upload (7.4.3).</summary>
    public const string RadioSongs = Base + "radio/v1/";

    /// <summary>Terms &amp; Conditioning 1.0 lo-fi tracks the installer leaves out: <c>&lt;id&gt;.mp3</c>.</summary>
    public const string TcLofi = Base + "tc/lofi/v1/";

    /// <summary>Terms &amp; Conditioning podcasts, season two web root: <c>&lt;show&gt;/manifest.json</c>, waves.json and every file.</summary>
    public const string TcPodcast = Base + "tc/podcast/s2/";
}
