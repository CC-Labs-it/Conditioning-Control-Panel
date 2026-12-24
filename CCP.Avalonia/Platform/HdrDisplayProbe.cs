using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>Per-monitor HDR capability snapshot (cached per display topology, never probed per frame).</summary>
internal readonly record struct MonitorHdrInfo(
    PixelRect Bounds,
    bool IsHdrActive,
    bool IsWideColorGamut,
    float SdrWhiteLevelNits,
    string Source)
{
    internal static MonitorHdrInfo Sdr(PixelRect bounds = default, string source = "SDR") =>
        new(bounds, IsHdrActive: false, IsWideColorGamut: false, SdrWhiteLevelNits: 80f, Source: source);
}

/// <summary>
/// Fast, cached HDR display probe across Windows (DisplayConfigGetDeviceInfo) and Linux
/// (zero-fork libdrm HDR_OUTPUT_METADATA connector property across all Wayland compositors,
/// with bounded kscreen-doctor fallback on KDE when DRM is inaccessible; SDR on X11/headless).
/// Supports <c>CCP_FORCE_HDR=1|0</c> for deterministic testing on SDR panels.
/// </summary>
internal static partial class HdrDisplayProbe
{
    private const int KScreenTimeoutMs = 800;

    private static readonly object Gate = new();
    private static bool _probed;
    private static bool _anyHdr;
    private static float _defaultWhiteNits = 200f;
    private static string _source = "SDR";
    private static List<MonitorHdrInfo> _monitors = new();
    private static Func<PixelRect, MonitorHdrInfo>? _testOverride;

    /// <summary>True if any active monitor currently outputs HDR (or <c>CCP_FORCE_HDR=1</c>).</summary>
    internal static bool IsAnyHdrActive
    {
        get
        {
            lock (Gate)
            {
                if (_testOverride is { } fn) return fn(default).IsHdrActive;
                EnsureProbedLocked();
                return _anyHdr;
            }
        }
    }

    internal static string ProbeSource
    {
        get
        {
            lock (Gate)
            {
                if (_testOverride is { } fn) return fn(default).Source;
                EnsureProbedLocked();
                return _source;
            }
        }
    }

    /// <summary>Per-monitor HDR state for <paramref name="bounds"/> (falls back to overall desktop state when topology is unmapped).</summary>
    internal static MonitorHdrInfo ForMonitor(PixelRect bounds)
    {
        lock (Gate)
        {
            if (_testOverride is { } fn) return fn(bounds);
            EnsureProbedLocked();
            if (_monitors.Count > 0 && bounds.Width > 0 && bounds.Height > 0)
            {
                foreach (var m in _monitors)
                {
                    if (m.Bounds == bounds || m.Bounds.Intersects(bounds))
                        return m;
                }
            }
            return new MonitorHdrInfo(bounds, _anyHdr, _anyHdr, _anyHdr ? _defaultWhiteNits : 80f, _source);
        }
    }

    internal static bool IsMonitorHdr(PixelRect bounds) => ForMonitor(bounds).IsHdrActive;

    /// <summary>Invalidates the cached display snapshot (called on monitor topology change).</summary>
    internal static void InvalidateCache()
    {
        lock (Gate)
        {
            _probed = false;
            _monitors.Clear();
        }
    }

    internal static void SetTestOverride(Func<PixelRect, MonitorHdrInfo>? fn)
    {
        lock (Gate)
        {
            _testOverride = fn;
            _probed = false;
            _monitors.Clear();
        }
    }

    internal static void ResetForTests() => SetTestOverride(null);

    private static void EnsureProbedLocked()
    {
        if (_probed) return;
        _probed = true;
        _monitors.Clear();
        _anyHdr = false;
        _defaultWhiteNits = 200f;
        _source = "SDR";

        string? forced = Environment.GetEnvironmentVariable("CCP_FORCE_HDR");
        if (string.Equals(forced, "1", StringComparison.Ordinal))
        {
            _anyHdr = true;
            _defaultWhiteNits = 200f;
            _source = "Forced-HDR";
            return;
        }
        if (string.Equals(forced, "0", StringComparison.Ordinal))
        {
            _anyHdr = false;
            _defaultWhiteNits = 80f;
            _source = "Forced-SDR";
            return;
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                ProbeWindowsLocked();
            }
            else if (OperatingSystem.IsLinux())
            {
                ProbeLinuxLocked();
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "HdrDisplayProbe: probe failed; assuming SDR");
            _anyHdr = false;
            _source = "Fallback-SDR";
        }
    }

    // ---- Linux: zero-fork libdrm HDR_OUTPUT_METADATA across all compositors, KDE kscreen-doctor fallback ----

    private static void ProbeLinuxLocked()
    {
        string? sessionType = Environment.GetEnvironmentVariable("XDG_SESSION_TYPE");
        string? wayland = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY");
        bool isWayland = string.Equals(sessionType, "wayland", StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrEmpty(wayland) && !string.Equals(sessionType, "x11", StringComparison.OrdinalIgnoreCase));

        if (!isWayland)
        {
            _anyHdr = false;
            _source = string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) ? "Headless-SDR" : "X11-SDR";
            return;
        }

        // Fast zero-fork DRM connector probe (works on KDE, GNOME, Hyprland, Sway, Cosmic, Gamescope).
        bool? drmHdr = ProbeLinuxDrmHdr(Environment.GetEnvironmentVariable("CCP_DRM_DIR"));
        if (drmHdr.HasValue)
        {
            _anyHdr = drmHdr.Value;
            _source = drmHdr.Value ? "Linux-DRM-HDR" : "Linux-DRM-SDR";
            return;
        }

        // Fallback when /dev/dri/card* is not readable (e.g. sandboxed container on KDE).
        string? desktop = Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP");
        if (!string.IsNullOrEmpty(desktop) && desktop.Contains("KDE", StringComparison.OrdinalIgnoreCase))
        {
            bool kdeHdr = ProbeKScreenDoctor();
            _anyHdr = kdeHdr;
            _source = kdeHdr ? "KScreen-HDR" : "KScreen-SDR";
            return;
        }

        _anyHdr = false;
        _source = "Wayland-SDR";
    }

    /// <summary>
    /// Vendor-neutral, zero-fork check of Linux DRM connector property <c>HDR_OUTPUT_METADATA</c> via libdrm.so.2.
    /// Returns true if any connected connector has a non-zero HDR metadata blob, false if DRM was read and none do,
    /// or null if DRM/libdrm could not be queried.
    /// </summary>
    internal static bool? ProbeLinuxDrmHdr(string? drmDir = null)
    {
        if (!OperatingSystem.IsLinux()) return null;
        string dir = string.IsNullOrEmpty(drmDir) ? "/dev/dri" : drmDir;
        if (!Directory.Exists(dir)) return null;
        if (!NativeLibrary.TryLoad("libdrm.so.2", out IntPtr libdrm)) return null;
        try
        {
            if (!NativeLibrary.TryGetExport(libdrm, "drmModeGetResources", out IntPtr pGetRes)
                || !NativeLibrary.TryGetExport(libdrm, "drmModeFreeResources", out IntPtr pFreeRes)
                || !NativeLibrary.TryGetExport(libdrm, "drmModeGetConnectorCurrent", out IntPtr pGetConn)
                || !NativeLibrary.TryGetExport(libdrm, "drmModeFreeConnector", out IntPtr pFreeConn)
                || !NativeLibrary.TryGetExport(libdrm, "drmModeObjectGetProperties", out IntPtr pGetProps)
                || !NativeLibrary.TryGetExport(libdrm, "drmModeFreeObjectProperties", out IntPtr pFreeProps)
                || !NativeLibrary.TryGetExport(libdrm, "drmModeGetProperty", out IntPtr pGetProp)
                || !NativeLibrary.TryGetExport(libdrm, "drmModeFreeProperty", out IntPtr pFreeProp))
                return null;

            var getRes = Marshal.GetDelegateForFunctionPointer<DrmGetResFn>(pGetRes);
            var freeRes = Marshal.GetDelegateForFunctionPointer<DrmFreeFn>(pFreeRes);
            var getConn = Marshal.GetDelegateForFunctionPointer<DrmGetConnFn>(pGetConn);
            var freeConn = Marshal.GetDelegateForFunctionPointer<DrmFreeFn>(pFreeConn);
            var getProps = Marshal.GetDelegateForFunctionPointer<DrmGetObjPropsFn>(pGetProps);
            var freeProps = Marshal.GetDelegateForFunctionPointer<DrmFreeFn>(pFreeProps);
            var getProp = Marshal.GetDelegateForFunctionPointer<DrmGetPropFn>(pGetProp);
            var freeProp = Marshal.GetDelegateForFunctionPointer<DrmFreeFn>(pFreeProp);

            bool openedAnyCard = false;
            for (int card = 0; card < 8; card++)
            {
                string path = dir.TrimEnd('/') + "/card" + card;
                if (!File.Exists(path)) continue;
                try
                {
                    using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    int fd = (int)handle.DangerousGetHandle();
                    IntPtr resPtr = getRes(fd);
                    if (resPtr == IntPtr.Zero) continue;
                    openedAnyCard = true;
                    try
                    {
                        var res = Marshal.PtrToStructure<DrmModeRes>(resPtr);
                        if (res.connectors == IntPtr.Zero || res.count_connectors <= 0) continue;
                        for (int i = 0; i < res.count_connectors; i++)
                        {
                            uint connId = (uint)Marshal.ReadInt32(res.connectors, i * sizeof(uint));
                            IntPtr connPtr = getConn(fd, connId);
                            if (connPtr == IntPtr.Zero) continue;
                            try
                            {
                                // drmModeConnector.connection is at offset 16 (DRM_MODE_CONNECTED == 1).
                                if (ReadDrmConnectorConnection(connPtr) != 1) continue;

                                // DRM_MODE_OBJECT_CONNECTOR == 0xc0c0c0c0
                                IntPtr propsPtr = getProps(fd, connId, 0xc0c0c0c0u);
                                if (propsPtr == IntPtr.Zero) continue;
                                try
                                {
                                    var objProps = Marshal.PtrToStructure<DrmModeObjectProperties>(propsPtr);
                                    if (objProps.props == IntPtr.Zero || objProps.prop_values == IntPtr.Zero) continue;
                                    for (int p = 0; p < (int)Math.Min(objProps.count_props, 256u); p++)
                                    {
                                        uint propId = (uint)Marshal.ReadInt32(objProps.props, p * sizeof(uint));
                                        ulong propVal = (ulong)Marshal.ReadInt64(objProps.prop_values, p * sizeof(ulong));
                                        if (propVal == 0) continue;
                                        IntPtr propPtr = getProp(fd, propId);
                                        if (propPtr == IntPtr.Zero) continue;
                                        try
                                        {
                                            if (string.Equals(ReadDrmPropertyName(propPtr), "HDR_OUTPUT_METADATA", StringComparison.Ordinal))
                                                return true;
                                        }
                                        finally { freeProp(propPtr); }
                                    }
                                }
                                finally { freeProps(propsPtr); }
                            }
                            finally { freeConn(connPtr); }
                        }
                    }
                    finally { freeRes(resPtr); }
                }
                catch { }
            }
            return openedAnyCard ? false : null;
        }
        catch { return null; }
        finally { NativeLibrary.Free(libdrm); }
    }

    private static bool ProbeKScreenDoctor()
    {
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "kscreen-doctor",
                    Arguments = "-o",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                },
            };
            if (!proc.Start()) return false;
            var outTask = proc.StandardOutput.ReadToEndAsync();
            var errTask = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(KScreenTimeoutMs))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return false;
            }
            string stdout = outTask.GetAwaiter().GetResult();
            _ = errTask.GetAwaiter().GetResult();
            return proc.ExitCode == 0 && ParseKScreenDoctorOutput(stdout);
        }
        catch { return false; }
    }

    internal static bool ParseKScreenDoctorOutput(string? output)
    {
        if (string.IsNullOrWhiteSpace(output)) return false;
        string clean = AnsiEscapeRegex().Replace(output, string.Empty);
        foreach (string block in OutputSplitRegex().Split(clean))
        {
            if (string.IsNullOrWhiteSpace(block)) continue;
            if (DisabledRegex().IsMatch(block) && !EnabledRegex().IsMatch(block)) continue;
            if (HdrEnabledRegex().IsMatch(block)) return true;
        }
        return false;
    }

    [GeneratedRegex(@"\x1B\[[0-9;]*[A-Za-z]")] private static partial Regex AnsiEscapeRegex();
    [GeneratedRegex(@"(?m)^Output:\s+")] private static partial Regex OutputSplitRegex();
    [GeneratedRegex(@"(?mi)\bdisabled\b")] private static partial Regex DisabledRegex();
    [GeneratedRegex(@"(?mi)^\s*enabled\s*$")] private static partial Regex EnabledRegex();
    [GeneratedRegex(@"(?mi)\bHDR\s*:\s*enabled\b")] private static partial Regex HdrEnabledRegex();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr DrmGetResFn(int fd);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr DrmGetConnFn(int fd, uint connectorId);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr DrmGetObjPropsFn(int fd, uint objId, uint objType);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr DrmGetPropFn(int fd, uint propId);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void DrmFreeFn(IntPtr ptr);

    internal static int ReadDrmConnectorConnection(IntPtr connPtr)
        => Marshal.PtrToStructure<DrmModeConnector>(connPtr).connection;

    internal static string ReadDrmPropertyName(IntPtr propPtr)
    {
        // drmModePropertyRes: uint32_t prop_id (0), uint32_t flags (4), char name[32] (8).
        Span<byte> buf = stackalloc byte[32];
        int len = 0;
        for (; len < buf.Length; len++)
        {
            byte b = Marshal.ReadByte(propPtr, 8 + len);
            if (b == 0) break;
            buf[len] = b;
        }
        return Encoding.UTF8.GetString(buf[..len]);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DrmModeConnector
    {
        public uint connector_id;
        public uint encoder_id;
        public uint connector_type;
        public uint connector_type_id;
        public int connection;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DrmModeObjectProperties
    {
        public uint count_props;
        public IntPtr props;
        public IntPtr prop_values;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DrmModeRes
    {
        public int count_fbs; public IntPtr fbs;
        public int count_crtcs; public IntPtr crtcs;
        public int count_connectors; public IntPtr connectors;
        public int count_encoders; public IntPtr encoders;
        public uint min_width, max_width, min_height, max_height;
    }

    // ---- Windows: QueryDisplayConfig + DisplayConfigGetDeviceInfo (Advanced Color + SDR White Level) ----

    [SupportedOSPlatform("windows")]
    private static void ProbeWindowsLocked()
    {
        const uint QdcOnlyActivePaths = 2;
        if (GetDisplayConfigBufferSizes(QdcOnlyActivePaths, out uint pathCount, out uint modeCount) != 0 || pathCount == 0)
        {
            _source = "Win32-SDR";
            return;
        }

        var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
        var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
        if (QueryDisplayConfig(QdcOnlyActivePaths, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) != 0)
        {
            _source = "Win32-SDR";
            return;
        }

        for (int i = 0; i < (int)pathCount; i++)
        {
            var path = paths[i];
            var adv = new DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO
            {
                header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                {
                    type = 9, // DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO
                    size = (uint)Marshal.SizeOf<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO>(),
                    adapterId = path.targetInfo.adapterId,
                    id = path.targetInfo.id,
                },
            };

            if (DisplayConfigGetDeviceInfo(ref adv) != 0) continue;

            // Bit 0: advancedColorSupported, Bit 1: advancedColorEnabled, Bit 2: wideColorEnforced
            bool hdrOn = (adv.value & 0x2u) != 0;
            bool wcgOn = (adv.value & 0x4u) != 0 || hdrOn;

            float whiteNits = 80f;
            if (hdrOn)
            {
                whiteNits = 200f;
                var sdr = new DISPLAYCONFIG_SDR_WHITE_LEVEL
                {
                    header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                    {
                        type = 11, // DISPLAYCONFIG_DEVICE_INFO_GET_SDR_WHITE_LEVEL
                        size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SDR_WHITE_LEVEL>(),
                        adapterId = path.targetInfo.adapterId,
                        id = path.targetInfo.id,
                    },
                };
                if (DisplayConfigGetDeviceInfo(ref sdr) == 0 && sdr.SDRWhiteLevel > 0)
                {
                    whiteNits = Math.Clamp((sdr.SDRWhiteLevel / 1000f) * 80f, 80f, 1000f);
                }
            }

            PixelRect bounds = ResolveSourceBounds(path.sourceInfo.adapterId, path.sourceInfo.id);
            var info = new MonitorHdrInfo(bounds, hdrOn, wcgOn, whiteNits, hdrOn ? "Win32-HDR" : "Win32-SDR");
            _monitors.Add(info);
            if (hdrOn)
            {
                _anyHdr = true;
                _defaultWhiteNits = whiteNits;
            }
        }

        _source = _anyHdr ? "Win32-HDR" : "Win32-SDR";
    }

    [SupportedOSPlatform("windows")]
    private static PixelRect ResolveSourceBounds(LUID adapterId, uint sourceId)
    {
        var srcName = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
        {
            header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
            {
                type = 1, // DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME
                size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(),
                adapterId = adapterId,
                id = sourceId,
            },
        };
        if (DisplayConfigGetDeviceInfo(ref srcName) != 0 || string.IsNullOrEmpty(srcName.viewGdiDeviceName))
            return default;

        var dm = new DEVMODE { dmSize = (ushort)Marshal.SizeOf<DEVMODE>() };
        if (!EnumDisplaySettingsW(srcName.viewGdiDeviceName, -1 /* ENUM_CURRENT_SETTINGS */, ref dm))
            return default;

        return new PixelRect(dm.dmPositionX, dm.dmPositionY, dm.dmPelsWidth, dm.dmPelsHeight);
    }

    [StructLayout(LayoutKind.Sequential)] private struct LUID { public uint LowPart; public int HighPart; }
    [StructLayout(LayoutKind.Sequential)] private struct DISPLAYCONFIG_RATIONAL { public uint Numerator, Denominator; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_SOURCE_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_TARGET_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint outputTechnology;
        public uint rotation;
        public uint scaling;
        public DISPLAYCONFIG_RATIONAL refreshRate;
        public uint scanLineOrdering;
        public int targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_INFO
    {
        public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
        public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct DISPLAYCONFIG_MODE_INFO { public uint infoType; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_DEVICE_INFO_HEADER
    {
        public uint type;
        public uint size;
        public LUID adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint value;
        public uint colorEncoding;
        public int bitsPerColorChannel;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_SDR_WHITE_LEVEL
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint SDRWhiteLevel;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string viewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public uint dmFields;
        public int dmPositionX, dmPositionY;
        public uint dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public int dmPelsWidth, dmPelsHeight;
        public uint dmDisplayFlags, dmDisplayFrequency;
        public uint dmICMMethod, dmICMIntent, dmMediaType, dmDitherType;
        public uint dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint numPathArrayElements,
        [Out] DISPLAYCONFIG_PATH_INFO[] pathArray, ref uint numModeInfoArrayElements,
        [Out] DISPLAYCONFIG_MODE_INFO[] modeInfoArray, IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO requestPacket);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SDR_WHITE_LEVEL requestPacket);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME requestPacket);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsW(string deviceName, int modeNum, ref DEVMODE devMode);
}
