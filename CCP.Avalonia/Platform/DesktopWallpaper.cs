using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// The Linux desktop setter behind <see cref="IWallpaperPlatform"/>, picked by <c>XDG_CURRENT_DESKTOP</c>:
/// GNOME and its forks (Ubuntu, Unity, Budgie, Pantheon) through gsettings <c>org.gnome.desktop.background</c>
/// picture-uri AND picture-uri-dark; Cinnamon and MATE through their own gsettings schemas; XFCE through xfconf-query
/// (every monitor and workspace); KDE Plasma through the <c>org.kde.PlasmaShell</c> evaluateScript D-Bus call (every
/// desktop), with <c>plasma-apply-wallpaperimage</c> as the setter when no qdbus is installed. Every backend snapshots
/// what it is about to change (the picture AND its fit) and puts exactly that back, which is WPF's
/// SPI_GETDESKWALLPAPER + WallpaperStyle capture. Desktops without any of these (sway, Hyprland, LXQt, ...) report
/// <see cref="UnsupportedDesktop"/>: no write, and the Studio page says why.
/// </summary>
public sealed class LinuxWallpaperPlatform : IWallpaperPlatform
{
    private readonly Func<string, string[], string?> _run;
    private readonly string _desktop;
    private readonly string? _backend;
    private string? _dbus;
    private string[]? _kdeIds;  // Only these desktops have an original to restore.
    private bool _gnomeDark = true;           // picture-uri-dark exists (GNOME 42+); forks before that have no such key
    private string? _capturedOptions;         // the fit the user had, so a "keep my fit" write never leaves 'none' up
    private string[]? _xfceProps;             // the last-image properties seen by the last capture

    public LinuxWallpaperPlatform(Func<string, string[], string?>? run = null, string? desktop = null)
    {
        _run = run ?? Run;
        _desktop = desktop ?? Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "";
        _backend = BackendFor(_desktop);
    }

    private sealed record Snapshot(string Backend, Dictionary<string, string> Values, Dictionary<string, string>? Fit = null);
    private static readonly string[] GnomeKeys = ["picture-uri", "picture-uri-dark", "picture-options"];
    private const string Schema = "org.gnome.desktop.background";
    private const string CinnamonSchema = "org.cinnamon.desktop.background";
    private const string CinnamonSlideshow = "org.cinnamon.desktop.background.slideshow";
    private const string MateSchema = "org.mate.background";
    private const string Xfce = "xfce4-desktop";

    /// <summary>The backend for a <c>XDG_CURRENT_DESKTOP</c> value (colon-separated), or null when the desktop
    /// offers none of the interfaces above.</summary>
    internal static string? BackendFor(string? desktop)
    {
        var parts = (desktop ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var part in parts)
        {
            var p = part.ToUpperInvariant();
            if (p is "KDE" or "PLASMA") return "kde";
            if (p is "X-CINNAMON" or "CINNAMON") return "cinnamon";
            if (p is "MATE") return "mate";
            if (p is "XFCE" or "XUBUNTU") return "xfce";
        }
        foreach (var part in parts)
        {
            var p = part.ToUpperInvariant();
            if (p is "GNOME" or "GNOME-CLASSIC" or "GNOME-FLASHBACK" or "UBUNTU" or "UNITY" or "BUDGIE" or "PANTHEON" or "ZORIN" or "POP")
                return "gnome";
        }
        return null;
    }

    /// <summary>The desktop's own name when it offers no wallpaper interface CCP can write AND put back, else null.</summary>
    public string? UnsupportedDesktop => _backend == null ? (string.IsNullOrWhiteSpace(_desktop) ? "unknown" : _desktop) : null;

    // ---------------------------------------------------------------- capture

    public string? Capture() => Capture(allowSolid: false);

    /// <summary>Studio > Wallpaper's capture also takes a plain colour desktop (picture-options 'none', XFCE image
    /// style 0): the restore writes those keys back, which is WPF's solid-colour clear.</summary>
    public string? CaptureForCollage() => Capture(allowSolid: true);

    private string? Capture(bool allowSolid)
    {
        switch (_backend)
        {
            case "gnome":
            {
                var values = new Dictionary<string, string>();
                foreach (var key in GnomeKeys)
                {
                    var value = _run("gsettings", ["get", Schema, key]);
                    if (value == null)
                    {
                        if (key == "picture-uri-dark" && values.Count > 0) { _gnomeDark = false; continue; }
                        return null;
                    }
                    values[key] = value.Trim();
                }
                if (values.ContainsKey("picture-uri-dark")) _gnomeDark = true;
                _capturedOptions = values["picture-options"];
                bool solid = values["picture-options"] == "'none'";
                if (solid && !allowSolid) return null;
                if (!solid && values.Where(kv => kv.Key != "picture-options").Any(kv => !LocalImage(kv.Value.Trim('\'')))) return null;
                return JsonSerializer.Serialize(new Snapshot("gnome", values));
            }
            case "cinnamon":
            {
                var uri = _run("gsettings", ["get", CinnamonSchema, "picture-uri"])?.Trim();
                var options = _run("gsettings", ["get", CinnamonSchema, "picture-options"])?.Trim();
                if (uri == null || options == null) return null;
                _capturedOptions = options;
                bool solid = options == "'none'";
                if (solid && !allowSolid) return null;
                if (!solid && !LocalImage(uri.Trim('\''))) return null;
                return JsonSerializer.Serialize(new Snapshot("cinnamon", new() { ["picture-uri"] = uri, ["picture-options"] = options }));
            }
            case "mate":
            {
                var file = _run("gsettings", ["get", MateSchema, "picture-filename"])?.Trim();
                var options = _run("gsettings", ["get", MateSchema, "picture-options"])?.Trim();
                if (file == null || options == null) return null;
                _capturedOptions = options;
                bool solid = options == "'none'";
                if (solid && !allowSolid) return null;
                if (!solid && !File.Exists(file.Trim('\''))) return null;
                return JsonSerializer.Serialize(new Snapshot("mate", new() { ["picture-filename"] = file, ["picture-options"] = options }));
            }
            case "xfce":
            {
                var props = XfceImageProps();
                if (props.Length == 0) return null;
                var values = new Dictionary<string, string>();
                var fit = new Dictionary<string, string>();
                foreach (var prop in props)
                {
                    var image = _run("xfconf-query", ["-c", Xfce, "-p", prop])?.Trim();
                    if (image == null) return null;
                    var style = _run("xfconf-query", ["-c", Xfce, "-p", StyleProp(prop)])?.Trim();
                    if (!string.IsNullOrEmpty(style)) fit[prop] = style;
                    bool solid = style == "0";
                    if (solid && !allowSolid) return null;
                    if (!solid && !File.Exists(image)) return null;
                    values[prop] = image;
                }
                _xfceProps = props;
                _capturedOptions = fit.Values.FirstOrDefault();
                return JsonSerializer.Serialize(new Snapshot("xfce", values, fit));
            }
            case "kde":
            {
                foreach (var executable in QdbusCandidates())
                {
                    var result = _run(executable, ["org.kde.plasmashell", "/PlasmaShell", "org.kde.PlasmaShell.evaluateScript",
                        "print(JSON.stringify(desktops().filter(d => d.screen >= 0 && d.screen < screenCount).map(d => { d.currentConfigGroup = ['Wallpaper', 'org.kde.image', 'General']; return [String(d.id), d.wallpaperPlugin === 'org.kde.image' ? d.readConfig('Image', '') : '', String(d.readConfig('FillMode', 2))]; })));"]);
                    if (result == null) continue;
                    string[][]? entries;
                    try { entries = JsonSerializer.Deserialize<string[][]>(result); }
                    catch (JsonException) { return null; }
                    if (entries == null || entries.Length == 0 || entries.Any(e => e.Length is < 2 or > 3 || !KdeLocalPath(e[1]))) return null;
                    _dbus = executable;
                    _kdeIds = entries.Select(e => e[0]).ToArray();
                    var fit = entries.Where(e => e.Length == 3 && int.TryParse(e[2], out _)).ToDictionary(e => e[0], e => e[2]);
                    return JsonSerializer.Serialize(new Snapshot("kde", entries.ToDictionary(e => e[0], e => e[1]), fit.Count > 0 ? fit : null));
                }
                return null;
            }
            default:
                return null;
        }
    }

    // ---------------------------------------------------------------- the desktop check

    /// <summary>WPF WriteWouldLoseDesktop: a slideshow that one write would stop (Cinnamon's slideshow schema, an
    /// XFCE backdrop cycle, a Plasma slideshow plugin), or a desktop with no interface at all.</summary>
    public string? WhyNotWritable()
    {
        switch (_backend)
        {
            case null:
                return "no wallpaper interface on " + (UnsupportedDesktop ?? "this desktop");
            case "cinnamon":
                return _run("gsettings", ["get", CinnamonSlideshow, "slideshow-enabled"])?.Trim() == "true" ? "slideshow" : null;
            case "xfce":
                foreach (var prop in XfceImageProps())
                {
                    var cycle = prop[..prop.LastIndexOf('/')] + "/backdrop-cycle-enable";
                    if (_run("xfconf-query", ["-c", Xfce, "-p", cycle])?.Trim() == "true") return "slideshow";
                }
                return null;
            case "kde":
                foreach (var executable in QdbusCandidates())
                {
                    var result = _run(executable, ["org.kde.plasmashell", "/PlasmaShell", "org.kde.PlasmaShell.evaluateScript",
                        "print(JSON.stringify(desktops().filter(d => d.screen >= 0 && d.screen < screenCount).map(d => 'plugin:' + String(d.wallpaperPlugin))));"]);
                    if (result == null) continue;
                    try
                    {
                        var plugins = JsonSerializer.Deserialize<string[]>(result) ?? [];
                        return plugins.Any(p => p.Contains("slideshow", StringComparison.OrdinalIgnoreCase)) ? "slideshow" : null;
                    }
                    catch (JsonException) { return null; }
                }
                return null;
            default:
                return null;
        }
    }

    // ---------------------------------------------------------------- apply

    /// <summary>The Takeover shuffle's write (Fill, as before).</summary>
    public bool Apply(string path)
    {
        var full = Path.GetFullPath(path);
        var uri = new Uri(full).AbsoluteUri;
        return _backend switch
        {
            "kde" => KdeWrite(null, uri, null),
            "gnome" => GsettingsWrite(Schema, GnomeApply(uri, "'zoom'")),
            "cinnamon" => GsettingsWrite(CinnamonSchema, new() { ["picture-uri"] = Quote(uri), ["picture-options"] = "'zoom'" }),
            "mate" => GsettingsWrite(MateSchema, new() { ["picture-filename"] = Quote(full), ["picture-options"] = "'zoom'" }),
            "xfce" => XfceWrite(full, "5"),
            _ => false,
        };
    }

    /// <summary>Studio > Wallpaper's write: the picture with CCP's fit (#1544), or with the user's own fit left alone
    /// for <see cref="WallpaperFit.Windows"/> (a plain colour desktop gets Fill, or the picture would not show).</summary>
    public bool Apply(string path, WallpaperFit fit)
    {
        var full = Path.GetFullPath(path);
        var uri = new Uri(full).AbsoluteUri;
        var option = GsettingsOption(fit);
        switch (_backend)
        {
            case "kde":
                return KdeWrite(null, uri, KdeFill(fit));
            case "gnome":
                return GsettingsWrite(Schema, GnomeApply(uri, option));
            case "cinnamon":
            {
                var values = new Dictionary<string, string> { ["picture-uri"] = Quote(uri) };
                if (option != null) values["picture-options"] = option;
                return GsettingsWrite(CinnamonSchema, values);
            }
            case "mate":
            {
                var values = new Dictionary<string, string> { ["picture-filename"] = Quote(full) };
                if (option != null) values["picture-options"] = option;
                return GsettingsWrite(MateSchema, values);
            }
            case "xfce":
                return XfceWrite(full, XfceStyle(fit));
            default:
                return false;
        }
    }

    private Dictionary<string, string> GnomeApply(string uri, string? options)
    {
        var values = new Dictionary<string, string> { ["picture-uri"] = Quote(uri) };
        if (_gnomeDark) values["picture-uri-dark"] = Quote(uri);
        if (options != null) values["picture-options"] = options;
        return values;
    }

    /// <summary>GNOME / Cinnamon / MATE picture-options for a fit; null keeps the user's own, unless that is 'none'
    /// (a plain colour), where the picture would not show at all.</summary>
    internal string? GsettingsOption(WallpaperFit fit) => fit switch
    {
        WallpaperFit.Fill => "'zoom'",
        WallpaperFit.Fit => "'scaled'",
        WallpaperFit.Stretch => "'stretched'",
        WallpaperFit.Span => "'spanned'",
        WallpaperFit.Center => "'centered'",
        _ => _capturedOptions == "'none'" ? "'zoom'" : null,
    };

    /// <summary>XFCE image-style: 1 centered, 3 stretched, 4 scaled, 5 zoomed, 6 spanning; null keeps the user's
    /// (0 = no image would hide the picture, so that gets zoomed).</summary>
    internal string? XfceStyle(WallpaperFit fit) => fit switch
    {
        WallpaperFit.Fill => "5",
        WallpaperFit.Fit => "4",
        WallpaperFit.Stretch => "3",
        WallpaperFit.Span => "6",
        WallpaperFit.Center => "1",
        _ => _capturedOptions == "0" ? "5" : null,
    };

    /// <summary>Plasma FillMode: 0 stretch, 1 preserve-aspect fit, 2 preserve-aspect crop (fill), 6 pad (centred).
    /// Plasma has no picture spanning every monitor, so Span fills each screen. Null keeps the user's.</summary>
    internal static string? KdeFill(WallpaperFit fit) => fit switch
    {
        WallpaperFit.Fill => "2",
        WallpaperFit.Fit => "1",
        WallpaperFit.Stretch => "0",
        WallpaperFit.Span => "2",
        WallpaperFit.Center => "6",
        _ => null,
    };

    // ---------------------------------------------------------------- restore

    public bool Restore(string snapshot)
    {
        Snapshot? state;
        try { state = JsonSerializer.Deserialize<Snapshot>(snapshot); }
        catch (JsonException) { return false; }
        if (state == null) return false;
        switch (state.Backend)
        {
            case "gnome":
            {
                if (!state.Values.ContainsKey("picture-uri")) return false;
                bool solid = state.Values.GetValueOrDefault("picture-options") == "'none'";
                if (!solid && state.Values.Where(kv => kv.Key != "picture-options").Any(kv => !LocalImage(kv.Value.Trim('\'')))) return false;
                return GsettingsWrite(Schema, state.Values);
            }
            case "cinnamon":
            {
                bool solid = state.Values.GetValueOrDefault("picture-options") == "'none'";
                if (!solid && !LocalImage(state.Values.GetValueOrDefault("picture-uri", "").Trim('\''))) return false;
                return GsettingsWrite(CinnamonSchema, state.Values);
            }
            case "mate":
            {
                bool solid = state.Values.GetValueOrDefault("picture-options") == "'none'";
                if (!solid && !File.Exists(state.Values.GetValueOrDefault("picture-filename", "").Trim('\''))) return false;
                return GsettingsWrite(MateSchema, state.Values);
            }
            case "xfce":
            {
                var fit = state.Fit ?? new();
                if (state.Values.Any(kv => fit.GetValueOrDefault(kv.Key) != "0" && !File.Exists(kv.Value))) return false;
                var ok = true;
                foreach (var (prop, image) in state.Values)
                {
                    if (fit.TryGetValue(prop, out var style))
                        ok &= _run("xfconf-query", ["-c", Xfce, "-p", StyleProp(prop), "-n", "-t", "int", "-s", style]) != null;
                    ok &= _run("xfconf-query", ["-c", Xfce, "-p", prop, "-n", "-t", "string", "-s", image]) != null;
                }
                return ok;
            }
            case "kde":
            {
                if (state.Values.Values.Any(value => !KdeLocalPath(value))) return false;
                var success = true;
                foreach (var entry in state.Values)
                    success &= KdeWrite(entry.Key, entry.Value, state.Fit?.GetValueOrDefault(entry.Key));
                return success;
            }
            default:
                return false;
        }
    }

    // ---------------------------------------------------------------- writers

    private bool GsettingsWrite(string schema, Dictionary<string, string> values)
    {
        var success = true;
        foreach (var entry in values) success &= _run("gsettings", ["set", schema, entry.Key, entry.Value]) != null;
        return success;
    }

    private bool XfceWrite(string path, string? style)
    {
        var props = _xfceProps ?? XfceImageProps();
        if (props.Length == 0) return false;
        var ok = true;
        foreach (var prop in props)
        {
            // The style first: xfdesktop repaints on the image change, with the style it reads then.
            if (style != null) ok &= _run("xfconf-query", ["-c", Xfce, "-p", StyleProp(prop), "-n", "-t", "int", "-s", style]) != null;
            ok &= _run("xfconf-query", ["-c", Xfce, "-p", prop, "-n", "-t", "string", "-s", path]) != null;
        }
        return ok;
    }

    private static readonly Regex XfceImageProp = new(@"^/backdrop/screen\d+/monitor[^/]+/workspace\d+/last-image$", RegexOptions.CultureInvariant);

    private string[] XfceImageProps()
    {
        var list = _run("xfconf-query", ["-c", Xfce, "-l"]);
        if (list == null) return [];
        return list.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(p => XfceImageProp.IsMatch(p)).Distinct().ToArray();
    }

    private static string StyleProp(string imageProp) => imageProp[..imageProp.LastIndexOf('/')] + "/image-style";

    private IEnumerable<string> QdbusCandidates() => _dbus == null ? ["qdbus6", "qdbus", "qdbus-qt6", "qdbus-qt5"] : [_dbus];

    private bool KdeWrite(string? id, string uri, string? fillMode)
    {
        var fill = fillMode != null && int.TryParse(fillMode, out var n) ? n : (int?)null;
        var guard = id == null
            ? "if (d.screen < 0 || d.screen >= screenCount) return; "
            : $"if (String(d.id) !== {JsonSerializer.Serialize(id)}) return; ";
        if (id == null && _kdeIds != null)
            guard += $"if ({JsonSerializer.Serialize(_kdeIds)}.indexOf(String(d.id)) < 0) return; ";
        var script = "var written = 0; desktops().forEach(d => { " + guard +
            "d.wallpaperPlugin = 'org.kde.image'; d.currentConfigGroup = ['Wallpaper', 'org.kde.image', 'General']; " +
            (fill == null ? "" : "d.writeConfig('FillMode', " + fill.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) + "); ") +
            "d.writeConfig('Image', " + JsonSerializer.Serialize(uri) + "); written++; }); print(written);";
        foreach (var executable in QdbusCandidates())
        {
            var result = _run(executable, ["org.kde.plasmashell", "/PlasmaShell", "org.kde.PlasmaShell.evaluateScript", script]);
            if (result != null) return int.TryParse(result, out var written) && written > 0;
        }
        // No qdbus: Plasma's own setter covers every desktop. Apply only: a per-screen restore needs D-Bus, and a
        // capture without D-Bus has already refused the takeover.
        if (id != null || _kdeIds != null) return false;
        var args = new List<string>();
        var mode = fill switch { 0 => "stretch", 1 => "preserveAspectFit", 2 => "preserveAspectCrop", 6 => "pad", _ => null };
        if (mode != null) { args.Add("--fill-mode"); args.Add(mode); }
        args.Add(new Uri(uri).LocalPath);
        return _run("plasma-apply-wallpaperimage", args.ToArray()) != null;
    }

    private static bool LocalImage(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.IsFile && File.Exists(uri.LocalPath);
    /// <summary>Plasma 6 default wallpapers can be KPackage directories (e.g. /usr/share/wallpapers/Next/) as well as
    /// individual image files; accept either a local file or an existing local directory.</summary>
    internal static bool KdeLocalPath(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.IsFile && (File.Exists(uri.LocalPath) || Directory.Exists(uri.LocalPath));
    private static string Quote(string value) => "'" + value.Replace("\\", "\\\\").Replace("'", "\\'") + "'";
    private static string? Run(string executable, string[] arguments)
    {
        try
        {
            var info = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            foreach (var argument in arguments) info.ArgumentList.Add(argument);
            using var process = Process.Start(info);
            if (process == null) return null;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(5000)) { process.Kill(entireProcessTree: true); return null; }
            return process.ExitCode == 0 ? output.GetAwaiter().GetResult().Trim() : null;
        }
        catch { return null; }
    }
}
