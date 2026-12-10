using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>The Win32 desktop as <see cref="WindowsWallpaperPlatform"/> needs it: exactly the calls WPF 7.4.5 makes
/// (WallpaperService.cs + WallpaperService.Collage.cs). A seam so tests prove the arguments without ever touching
/// the desktop of the machine they run on.</summary>
public interface IWin32Desktop
{
    /// <summary>SPI_GETDESKWALLPAPER; null when Windows hands back nothing usable.</summary>
    string? SpiGetWallpaper();
    /// <summary>SPI_SETDESKWALLPAPER with SPIF_UPDATEINIFILE, then the WM_SETTINGCHANGE notify (#1453). "" clears.</summary>
    bool SpiSetWallpaper(string path);
    /// <summary>Explorer\Wallpapers BackgroundType: 0 picture, 1 solid colour, 2 slideshow, 3 Spotlight; -1 unknown.</summary>
    int BackgroundType();
    /// <summary>IDesktopWallpaper.GetStatus, or -1.</summary>
    int SlideshowStatus();
    /// <summary>IDesktopWallpaper.GetWallpaper for every monitor.</summary>
    IReadOnlyList<string> MonitorWallpapers();
    /// <summary>HKCU\Control Panel\Desktop WallpaperStyle|TileWallpaper packed "style|tile", "none" when there is no
    /// value at all, null when unreadable.</summary>
    string? ReadStyle();
    /// <summary>Write the packed pair (or delete both for "none"). Windows reads it at the next set.</summary>
    void WriteStyle(string packed);
    /// <summary>The source path in the TranscodedImageCache blob, or null.</summary>
    string? TranscodedImageCacheSource();
    /// <summary>%AppData%\Microsoft\Windows\Themes\TranscodedWallpaper.</summary>
    string? TranscodedCachePath { get; }
    /// <summary>Where the frozen copy of the user's wallpaper lives (CCP's media temp folder).</summary>
    string FrozenOriginalPath { get; }
    bool Exists(string path);
    void Copy(string from, string to);
    void Delete(string path);
}

/// <summary>
/// PORTED from WPF <c>Services/Video/WallpaperService.cs</c> + <c>WallpaperService.Collage.cs</c> (7.4.5): the Windows
/// desktop setter behind <see cref="IWallpaperPlatform"/>. The snapshot is the user's wallpaper (or the solid-colour
/// marker, or a frozen copy when Windows only names its own transcoded cache, #1584) plus their WallpaperStyle; the
/// restore writes the style back first and then sets the picture, exactly as WPF's restore does. A slideshow,
/// Spotlight or a picture per monitor refuse the write (<see cref="WhyNotWritable"/>, #1584).
/// </summary>
public sealed class WindowsWallpaperPlatform : IWallpaperPlatform
{
    internal const string SolidColorMarker = "solid-colour";
    internal const string NoStyleMarker = "none";
    internal const int SlideshowConfiguredFlag = 0x2;

    private readonly IWin32Desktop _desk;

    /// <summary>The WPF breadcrumb's fit (<see cref="AppSettings.WallpaperOriginalStyle"/>) for a plain-path snapshot a
    /// WPF install left behind; reading it clears it.</summary>
    internal Func<string?> LegacyStyle = () =>
    {
        var s = CoreSettings.Service?.Current;
        if (s == null || string.IsNullOrWhiteSpace(s.WallpaperOriginalStyle)) return null;
        var style = s.WallpaperOriginalStyle;
        s.WallpaperOriginalStyle = "";
        return style;
    };

    public WindowsWallpaperPlatform(IWin32Desktop desk) => _desk = desk;

    /// <summary>WPF WindowsDefaultWallpaper (WallpaperService.cs:654): %WINDIR%\Web\Wallpaper\Windows\img0.jpg.</summary>
    internal Func<string?> WindowsDefault = () =>
    {
        try { return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Web", "Wallpaper", "Windows", "img0.jpg"); }
        catch { return null; }
    };

    /// <summary>WPF Deactivate :268: Windows' own default picture is the first cover for an online picture that cannot
    /// stay set when the user's own wallpaper cannot come back (licence 3.4).</summary>
    public string? NeutralPicture() => WindowsDefault();

    private sealed record Snapshot(string Backend, string Path, string? Style);

    // ---------------------------------------------------------------- capture

    /// <summary>WPF Activate's capture (the Takeover): what SPI_GETDESKWALLPAPER reports, or a frozen copy when that is
    /// Windows' own cache (#1584). Solid colour, slideshow, theme and Spotlight desktops report nothing: refused.</summary>
    public string? Capture()
    {
        var reported = _desk.SpiGetWallpaper();
        if (string.IsNullOrWhiteSpace(reported) || !_desk.Exists(reported)) return null;
        string original = reported;
        if (IsTranscodedCache(reported, _desk.TranscodedCachePath))
        {
            try { _desk.Copy(reported, _desk.FrozenOriginalPath); original = _desk.FrozenOriginalPath; }
            catch (Exception ex) { Log.Warning("[Wallpaper] Could not freeze Windows' wallpaper cache: {Error}", ex.Message); return null; }
        }
        return Pack(original);
    }

    /// <summary>WPF CaptureOriginalWallpaper: a solid colour is the marker (the restore clears the picture); else the
    /// live picture (IDesktopWallpaper, the registry, TranscodedImageCache, Windows' cache last) with a frozen copy
    /// beside it in case the source goes away during the session.</summary>
    public string? CaptureForCollage()
    {
        if (_desk.BackgroundType() == 1)
        {
            Log.Information("[Collage] Original desktop is a solid colour - will clear the wallpaper on stop");
            return Pack(SolidColorMarker);
        }
        var path = LiveWallpaperPath(out var source);
        if (string.IsNullOrEmpty(path) || !_desk.Exists(path)) return null;

        bool mustUseCopy = source == "transcoded-cache" || IsTranscodedCache(path, _desk.TranscodedCachePath);
        var frozen = _desk.FrozenOriginalPath;
        try
        {
            if (!SamePath(path, frozen)) _desk.Copy(path, frozen);
            Log.Information("[Collage] Captured original wallpaper ({Source})", source);
            return Pack(mustUseCopy ? frozen : path);
        }
        catch (Exception ex)
        {
            Log.Debug("[Collage] Could not snapshot original wallpaper: {Error}", ex.Message);
            return mustUseCopy ? null : Pack(path);
        }
    }

    private string Pack(string path) => JsonSerializer.Serialize(new Snapshot("windows", path, _desk.ReadStyle()));

    private string? LiveWallpaperPath(out string source)
    {
        source = "none";
        var monitors = _desk.MonitorWallpapers();
        if (monitors.Count > 0 && IsForeignImage(monitors[0])) { source = "IDesktopWallpaper"; return monitors[0]; }
        var reg = _desk.SpiGetWallpaper();
        if (IsForeignImage(reg)) { source = "registry"; return reg; }
        var cached = _desk.TranscodedImageCacheSource();
        if (IsForeignImage(cached)) { source = "image-cache"; return cached; }
        var cache = _desk.TranscodedCachePath;
        if (!string.IsNullOrEmpty(cache) && _desk.Exists(cache)) { source = "transcoded-cache"; return cache; }
        return null;
    }

    /// <summary>A real image we did NOT create: our collage and frozen copies are never captured as "the original".</summary>
    private bool IsForeignImage(string? p)
    {
        if (string.IsNullOrWhiteSpace(p) || !_desk.Exists(p)) return false;
        var name = System.IO.Path.GetFileName(p);
        return !name.StartsWith("ccp_collage_", StringComparison.OrdinalIgnoreCase)
            && !name.StartsWith("ccp_original_wallpaper", StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------- the desktop check

    public string? WhyNotWritable()
    {
        int type = _desk.BackgroundType(), slideshow = _desk.SlideshowStatus();
        var why = DesktopLossReason(type, slideshow, _desk.MonitorWallpapers());
        if (why != null) Log.Information("[Wallpaper] Desktop check: {Why} (BackgroundType {Type}, slideshow status {Status})", why, type, slideshow);
        return why;
    }

    /// <summary>WPF DesktopLossReason, pure: what one wallpaper write would destroy, or null.</summary>
    internal static string? DesktopLossReason(int backgroundType, int slideshowStatus, IReadOnlyList<string> monitorWallpapers)
    {
        if (backgroundType == 2 || (slideshowStatus > 0 && (slideshowStatus & SlideshowConfiguredFlag) != 0)) return "slideshow";
        if (backgroundType >= 3) return "Spotlight";
        for (int i = 1; i < monitorWallpapers.Count; i++)
            if (!string.Equals(monitorWallpapers[0], monitorWallpapers[i], StringComparison.OrdinalIgnoreCase))
                return "a different picture per monitor";
        return null;
    }

    // ---------------------------------------------------------------- apply

    public bool Apply(string path) => _desk.SpiSetWallpaper(path);

    /// <summary>WPF ApplyWallpaperNow(path, style): the fit is written first, since Windows reads WallpaperStyle at
    /// SPI_SETDESKWALLPAPER time. Fit "Windows setting" never touches the user's.</summary>
    public bool Apply(string path, WallpaperFit fit)
    {
        if (FitStyle(fit) is { } style) _desk.WriteStyle(style);
        return _desk.SpiSetWallpaper(path);
    }

    /// <summary>WPF FitStyle: the WallpaperStyle|TileWallpaper pair for a fit; null for Windows setting.</summary>
    internal static string? FitStyle(WallpaperFit fit) => fit switch
    {
        WallpaperFit.Fill => "10|0",
        WallpaperFit.Fit => "6|0",
        WallpaperFit.Stretch => "2|0",
        WallpaperFit.Span => "22|0",
        WallpaperFit.Center => "0|0",
        _ => null,
    };

    // ---------------------------------------------------------------- restore

    /// <summary>WPF Deactivate / RestoreStaleOriginal: the user's fit goes back first (it rides the restore, #1544),
    /// then the picture. Never hands Windows an empty or missing path unless it is the solid-colour clear (#692), nor
    /// its own transcoded cache (#1584). False keeps the breadcrumb for the next launch.</summary>
    public bool Restore(string snapshot)
    {
        Snapshot? state = null;
        if (snapshot.TrimStart().StartsWith('{'))
        {
            try { state = JsonSerializer.Deserialize<Snapshot>(snapshot); }
            catch (JsonException) { return false; }
        }
        else state = new Snapshot("windows", snapshot, LegacyStyle());   // a WPF breadcrumb: a bare path
        if (state == null || string.IsNullOrWhiteSpace(state.Path)) return false;

        if (!string.IsNullOrWhiteSpace(state.Style)) _desk.WriteStyle(state.Style);
        var frozen = _desk.FrozenOriginalPath;
        var transcoded = _desk.TranscodedCachePath;
        if (!IsRestorable(state.Path, _desk.Exists, frozen, transcoded))
        {
            Log.Warning("[Wallpaper] No usable original to restore - leaving the desktop as it is");
            return false;
        }
        var target = RestoreTarget(state.Path, _desk.Exists, frozen, transcoded);
        if (!_desk.SpiSetWallpaper(target))
        {
            Log.Warning("[Wallpaper] Windows refused to restore the original wallpaper");
            return false;
        }
        // The real wallpaper is back: the frozen copy has done its job, unless Windows now points at it.
        try { if (!SamePath(target, frozen) && _desk.Exists(frozen)) _desk.Delete(frozen); }
        catch (Exception ex) { Diag.Swallowed(ex, "drop frozen wallpaper"); }
        Log.Information("[Wallpaper] Restored original wallpaper");
        return true;
    }

    /// <summary>WPF RestoreTarget: "" for a solid colour, the user's own file while it exists, else the frozen copy.</summary>
    internal static string RestoreTarget(string original, Func<string, bool> exists, string frozenCopy, string? transcodedCache)
    {
        if (original == SolidColorMarker) return "";
        if (IsTranscodedCache(original, transcodedCache)) return frozenCopy;
        if (exists(original)) return original;
        return exists(frozenCopy) ? frozenCopy : original;
    }

    /// <summary>WPF IsRestorable.</summary>
    internal static bool IsRestorable(string? original, Func<string, bool> exists, string frozenCopy, string? transcodedCache)
    {
        if (original == SolidColorMarker) return true;
        if (string.IsNullOrWhiteSpace(original)) return false;
        if (IsTranscodedCache(original, transcodedCache)) return exists(frozenCopy);
        return exists(original) || exists(frozenCopy);
    }

    internal static bool IsTranscodedCache(string? path, string? transcodedCache)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(transcodedCache)) return false;
        return SamePath(path, transcodedCache);
    }

    private static bool SamePath(string a, string b)
    {
        try { return string.Equals(System.IO.Path.GetFullPath(a), System.IO.Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
    }
}

/// <summary>The real Win32 desktop: WPF's P/Invokes, registry reads and IDesktopWallpaper queries. The raw calls are
/// replaceable delegates so a test can read the exact arguments without a single one reaching Windows.</summary>
[SupportedOSPlatform("windows")]
internal sealed class Win32Desktop : IWin32Desktop
{
    internal const int SPI_SETDESKWALLPAPER = 0x0014;
    internal const int SPI_GETDESKWALLPAPER = 0x0073;
    internal const int SPIF_UPDATEINIFILE = 0x01;
    internal const uint WM_SETTINGCHANGE = 0x001A;
    internal static readonly IntPtr HWND_BROADCAST = new(0xffff);
    private const string DesktopKey = @"Control Panel\Desktop";
    private const string WallpapersKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Wallpapers";

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SystemParametersInfoW")]
    private static extern int SystemParametersInfo(int uAction, int uParam, string? lpvParam, int fuWinIni);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SystemParametersInfoW")]
    private static extern int SystemParametersInfo(int uAction, int uParam, StringBuilder lpvParam, int fuWinIni);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SendNotifyMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    /// <summary>SystemParametersInfo for the set: (action, uParam, path, flags) -> nonzero on success.</summary>
    internal Func<int, int, string?, int, int> SpiSet = (a, p, path, f) => SystemParametersInfo(a, p, path, f);
    internal Func<int, int, StringBuilder, int, int> SpiGet = (a, p, sb, f) => SystemParametersInfo(a, p, sb, f);
    /// <summary>SendNotifyMessage, never SPIF_SENDCHANGE: SENDCHANGE waits on every top-level window (#1453).</summary>
    internal Func<IntPtr, uint, IntPtr, IntPtr, bool> Notify = SendNotifyMessage;
    internal Func<string, string, object?> RegGet = (key, name) =>
    {
        using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key);
        return k?.GetValue(name);
    };
    internal Action<string, string, string> RegSet = (key, name, value) =>
    {
        using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(key);
        k?.SetValue(name, value, Microsoft.Win32.RegistryValueKind.String);
    };
    internal Action<string, string> RegDelete = (key, name) =>
    {
        using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key, writable: true);
        k?.DeleteValue(name, throwOnMissingValue: false);
    };
    internal Func<IDesktopWallpaperQuery?> DesktopWallpaper = () => new ComDesktopWallpaper();

    public string FrozenOriginalPath { get; init; } = System.IO.Path.Combine(CorePaths.MediaTemp(), "ccp_original_wallpaper.jpg");

    public string? TranscodedCachePath
    {
        get
        {
            try { return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Windows", "Themes", "TranscodedWallpaper"); }
            catch { return null; }
        }
    }

    /// <summary>The buffer is well past MAX_PATH: OneDrive Pictures paths run long and the API truncates silently.</summary>
    public string? SpiGetWallpaper()
    {
        var sb = new StringBuilder(4096);
        if (SpiGet(SPI_GETDESKWALLPAPER, sb.Capacity, sb, 0) == 0)
        {
            Log.Warning("[Wallpaper] SPI_GETDESKWALLPAPER failed (win32 {Err})", Marshal.GetLastWin32Error());
            return null;
        }
        var path = sb.ToString();
        return string.IsNullOrWhiteSpace(path) ? null : path;
    }

    public bool SpiSetWallpaper(string path)
    {
        if (SpiSet(SPI_SETDESKWALLPAPER, 0, path, SPIF_UPDATEINIFILE) == 0)
        {
            Log.Warning("[Wallpaper] SPI_SETDESKWALLPAPER failed (win32 {Err})", Marshal.GetLastWin32Error());
            return false;
        }
        // lParam stays null: the async send functions refuse pointers below WM_USER.
        try { Notify(HWND_BROADCAST, WM_SETTINGCHANGE, new IntPtr(SPI_SETDESKWALLPAPER), IntPtr.Zero); }
        catch (Exception ex) { Diag.Swallowed(ex, "wallpaper notify"); }
        return true;
    }

    public int BackgroundType()
    {
        try { return RegGet(WallpapersKey, "BackgroundType") is int bt ? bt : -1; }
        catch (Exception ex) { Diag.Swallowed(ex, "wallpaper background type"); return -1; }
    }

    public int SlideshowStatus()
    {
        try { using var dw = DesktopWallpaper(); return dw?.Status() ?? -1; }
        catch (Exception ex) { Log.Debug("[Wallpaper] IDesktopWallpaper.GetStatus failed: {Error}", ex.Message); return -1; }
    }

    public IReadOnlyList<string> MonitorWallpapers()
    {
        try { using var dw = DesktopWallpaper(); return dw?.Monitors() ?? Array.Empty<string>(); }
        catch (Exception ex) { Log.Debug("[Collage] IDesktopWallpaper query failed: {Error}", ex.Message); return Array.Empty<string>(); }
    }

    public string? ReadStyle()
    {
        try
        {
            var style = RegGet(DesktopKey, "WallpaperStyle")?.ToString() ?? "";
            var tile = RegGet(DesktopKey, "TileWallpaper")?.ToString() ?? "0";
            return style.Length == 0 ? WindowsWallpaperPlatform.NoStyleMarker : style.Trim() + "|" + tile.Trim();
        }
        catch (Exception ex) { Diag.Swallowed(ex, "wallpaper style"); return null; }
    }

    /// <summary>REG_SZ, as Windows itself writes them; "none" deletes both so the registry ends exactly as it was.</summary>
    public void WriteStyle(string packed)
    {
        try
        {
            if (packed == WindowsWallpaperPlatform.NoStyleMarker)
            {
                RegDelete(DesktopKey, "WallpaperStyle");
                RegDelete(DesktopKey, "TileWallpaper");
                return;
            }
            int bar = packed.IndexOf('|');
            if (bar <= 0) return;
            RegSet(DesktopKey, "WallpaperStyle", packed[..bar]);
            RegSet(DesktopKey, "TileWallpaper", packed[(bar + 1)..]);
        }
        catch (Exception ex) { Log.Warning("[Wallpaper] Could not write the desktop fit: {Error}", ex.Message); }
    }

    /// <summary>HKCU\Control Panel\Desktop\TranscodedImageCache: a blob whose tail is the UTF-16 source path.</summary>
    public string? TranscodedImageCacheSource()
    {
        try
        {
            if (RegGet(DesktopKey, "TranscodedImageCache") is byte[] data && data.Length > 24)
            {
                var s = Encoding.Unicode.GetString(data, 24, data.Length - 24);
                int z = s.IndexOf('\0');
                if (z >= 0) s = s[..z];
                s = s.Trim();
                return s.Length > 0 ? s : null;
            }
        }
        catch (Exception ex) { Log.Debug("[Collage] TranscodedImageCache read failed: {Error}", ex.Message); }
        return null;
    }

    public bool Exists(string path) => File.Exists(path);
    public void Copy(string from, string to)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(to)!);
        File.Copy(from, to, overwrite: true);
    }
    public void Delete(string path) => File.Delete(path);
}

/// <summary>The two IDesktopWallpaper reads WPF makes (status, every monitor's picture).</summary>
internal interface IDesktopWallpaperQuery : IDisposable
{
    int Status();
    IReadOnlyList<string> Monitors();
}

[SupportedOSPlatform("windows")]
internal sealed class ComDesktopWallpaper : IDesktopWallpaperQuery
{
    private IDesktopWallpaper? _dw = (IDesktopWallpaper)new DesktopWallpaperClass();

    public int Status() => _dw!.GetStatus();

    public IReadOnlyList<string> Monitors()
    {
        var paths = new List<string>();
        uint count = _dw!.GetMonitorDevicePathCount();
        for (uint i = 0; i < count; i++)
        {
            try { paths.Add(_dw.GetWallpaper(_dw.GetMonitorDevicePathAt(i)) ?? ""); }
            catch (COMException) { }   // a monitor that just went away
        }
        return paths;
    }

    public void Dispose()
    {
        var dw = _dw;
        _dw = null;
        if (dw != null) Marshal.ReleaseComObject(dw);
    }

    // IDesktopWallpaper: the vtable up to GetStatus, in order (shobjidl_core.h). Only reads are called.
    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorID, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
        [return: MarshalAs(UnmanagedType.LPWStr)]
        string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorID);
        [return: MarshalAs(UnmanagedType.LPWStr)]
        string GetMonitorDevicePathAt(uint monitorIndex);
        uint GetMonitorDevicePathCount();
        void GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorID, out NativeRect displayRect);
        void SetBackgroundColor(uint color);
        uint GetBackgroundColor();
        void SetPosition(int position);
        int GetPosition();
        void SetSlideshow(IntPtr items);
        IntPtr GetSlideshow();
        void SetSlideshowOptions(int options, uint slideshowTick);
        void GetSlideshowOptions(out int options, out uint slideshowTick);
        void AdvanceSlideshow([MarshalAs(UnmanagedType.LPWStr)] string? monitorID, int direction);
        int GetStatus();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [ComImport, Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD")]
    private class DesktopWallpaperClass { }
}
