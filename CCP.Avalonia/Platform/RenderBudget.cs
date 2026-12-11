// Home smoothness lane (owner, 2026-10-09: "as smooth as the WPF one; still a little bit laggy").
//
// What the owner's Release trace showed (a 30 s sampled trace on
// Home, engine on, RTX 5080 + Intel iGPU):
//   - ImmutableBitmap.Draw: 1568 calls, 3 ms EACH (4.7 s of the render thread's 30 s). A cached GPU
//     texture draws in microseconds; 3 ms is an UPLOAD. Every Home tile picture is 1376x768
//     (4.2 MB decoded) and Home shows about twenty of them, 85 MB, against Avalonia's default Skia
//     GPU resource cache of ~28 MB (SkiaOptions.MaxGpuResourceSizeBytes = 1024*600*4*12). Skia
//     evicts and re-uploads the pictures every frame, and the full-window blit (7.3 s) then waits
//     on a GPU queue full of uploads.
//   - Avalonia 12.1 on Windows draws the dirty rect into a retained layer and blits the WHOLE layer
//     into the composition surface every frame (ServerCompositionTarget.Render: the WinUI /
//     DirectComposition / swap-chain targets never claim RetainsPreviousFrameContents, only the
//     software framebuffer does). There is no dirty-rect presentation on the GPU paths; the lever is
//     to make each frame cheap, and to compose 30 frames a second, not 60.
//
// The budget below keeps every Home picture, the tile BitmapCaches and the window layer resident.
// The env switches let the owner A/B the Win32 presentation path without a rebuild:
//   CCP_WIN32_COMPOSITION = winui | dcomp | swapchain | redirection (comma list, priority order)
//   CCP_WIN32_RENDERING   = angle | wgl | vulkan | software        (comma list, priority order)
//   CCP_GPU_ADAPTER       = index or a case-insensitive substring of the adapter name
// With CCP_WIN32_RENDERING unset, a machine whose only DXGI adapter is the Microsoft Basic Render
// Driver (WARP: no GPU, e.g. CI runners, VMs) renders with Skia software instead of ANGLE on WARP
// (ChooseRendering; evidence perf-combined-20261104/floor-investigation: tab switches 80-92 -> 35-38 ms).
//   CCP_FRAME_STATS=1     frame stats from the animated overlays (BouncingTextOverlay, BubbleOverlay);
//                         the per-window composed-fps counter lives in FrameClock, not in this head yet.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;

namespace ConditioningControlPanel.Avalonia.Platform
{
    /// <summary>Pure rules for the GPU budget and the presentation switches (tests).</summary>
    public static class RenderBudget
    {
        /// <summary>Decoded bytes of one Home tile picture (Assets/features/*.png are 1376x768 BGRA).</summary>
        public const long TileArtBytes = 1376L * 768 * 4;

        /// <summary>Tiles a full Home can show at once (the mosaic + launcher strip + billboard art), rounded up.</summary>
        public const int HomeTilesResident = 32;

        /// <summary>Two window-sized layers (the compositor's retained layer and the fog surface) at 2560x1440.</summary>
        public const long WindowLayersBytes = 2L * 2560 * 1440 * 4;

        /// <summary>The Skia GPU resource cache: 256 MB, comfortably above the Home working set so no
        /// picture is uploaded twice. Still a cap: a long media session cannot grow it without bound.</summary>
        public const long GpuResourceCacheBytes = 256L * 1024 * 1024;

        /// <summary>Linux Skia GPU resource cache (128 MB): Linux shares GPU VRAM with WebKitGTK sub-processes.</summary>
        public const long LinuxGpuResourceCacheBytes = 128L * 1024 * 1024;

        /// <summary>What Home keeps on the GPU at once; the cache must hold it with headroom.</summary>
        public static long HomeWorkingSetBytes => HomeTilesResident * TileArtBytes + WindowLayersBytes;

        /// <summary>Parses a comma list of mode names; null when the variable is unset or names nothing.</summary>
        public static IReadOnlyList<T>? ParseModes<T>(string? env, Func<string, T?> map) where T : struct
        {
            if (string.IsNullOrWhiteSpace(env)) return null;
            var list = new List<T>();
            foreach (var raw in env.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (map(raw.ToLowerInvariant()) is T m && !list.Contains(m)) list.Add(m);
            return list.Count == 0 ? null : list;
        }

        /// <summary>One DXGI adapter as EnumAdapters1/GetDesc1 reports it (DedicatedBytes for the crash.log
        /// render block, Platform/RenderFailureReport).</summary>
        public readonly record struct DxgiAdapter(string Name, uint VendorId, uint DeviceId, uint Flags, ulong DedicatedBytes = 0)
        {
            /// <summary>The Microsoft Basic Render Driver (vendor 0x1414, device 0x8C) or any adapter
            /// flagged DXGI_ADAPTER_FLAG_SOFTWARE (2).</summary>
            public bool IsSoftware => (VendorId == 0x1414 && DeviceId == 0x8C) || (Flags & 2) != 0;
        }

        /// <summary>DXGI_ERROR_NOT_FOUND: EnumAdapters1 past the last adapter, the normal end of the list.</summary>
        public const int DxgiErrorNotFound = unchecked((int)0x887A0002);

        /// <summary>Reads adapter <paramref name="index"/> and returns an HRESULT: EnumAdapters1's, or
        /// GetDesc1's when that call fails (never DXGI_ERROR_NOT_FOUND for a GetDesc1 failure).</summary>
        public delegate int ReadAdapter(uint index, out DxgiAdapter adapter);

        /// <summary>The DXGI enumeration loop (DxgiAdapters.List). Stops at DXGI_ERROR_NOT_FOUND. Any other
        /// failure, or an exception, returns an empty list (= Avalonia's default): DXGI lists WARP last, so
        /// skipping a GPU that failed to read would leave [WARP] and push a GPU machine to Software.</summary>
        public static List<DxgiAdapter> CollectAdapters(ReadAdapter read)
        {
            var list = new List<DxgiAdapter>();
            try
            {
                for (uint i = 0; i < 16; i++)
                {
                    int hr = read(i, out var a);
                    if (hr == DxgiErrorNotFound) break;
                    if (hr < 0) { list.Clear(); break; }
                    list.Add(a);
                }
            }
            catch (Exception ex)
            {
                list.Clear();
                Serilog.Log.Warning(ex, "DXGI adapter enumeration failed; keeping Avalonia's default renderer");
            }
            return list;
        }

        /// <summary>The Win32 rendering modes: the env override when set; Software when every adapter is
        /// WARP/software; otherwise null, which keeps Avalonia's default (ANGLE). An empty list (enumeration
        /// failed) keeps the default too, so an unknown machine is never pushed off its GPU.</summary>
        public static IReadOnlyList<Win32RenderingMode>? ChooseRendering(
            IReadOnlyList<DxgiAdapter> adapters, IReadOnlyList<Win32RenderingMode>? overrideModes)
        {
            if (overrideModes != null) return overrideModes;
            if (adapters.Count == 0) return null;
            foreach (var a in adapters)
                if (!a.IsSoftware) return null;
            return new[] { Win32RenderingMode.Software };
        }

        /// <summary>The adapter the app renders on: index 0 (the primary, what Avalonia picks on its
        /// own) unless CCP_GPU_ADAPTER names another by index or by a substring of its name.</summary>
        public static int ChooseAdapter(IReadOnlyList<string?> names, string? env)
        {
            if (names.Count == 0) return 0;
            if (string.IsNullOrWhiteSpace(env)) return 0;
            env = env.Trim();
            if (int.TryParse(env, out var idx)) return idx >= 0 && idx < names.Count ? idx : 0;
            for (int i = 0; i < names.Count; i++)
                if (names[i] is { } n && n.Contains(env, StringComparison.OrdinalIgnoreCase)) return i;
            return 0;
        }

        /// <summary>6 GiB in kB: systems at or below this total RAM enable lighter effects under Auto.</summary>
        public const long LowMemoryTotalKb = 6L * 1024 * 1024;

        /// <summary>1.5 GiB in kB: systems at or below this available RAM enable lighter effects under Auto.</summary>
        public const long LowMemoryAvailableKb = 1536L * 1024;

        /// <summary>Logical CPU core count at or below which lighter effects activate under Auto.</summary>
        public const int LowCpuCoreThreshold = 4;

        /// <summary>One Linux DRM card device as /sys/class/drm/cardN/device reports it.</summary>
        public readonly record struct LinuxGpuDevice(string CardName, uint VendorId, uint DeviceId, bool BootVga = false)
        {
            /// <summary>Virtual / paravirtualized display adapters (VirtIO, VMware, VirtualBox, QEMU/Bochs, QXL, Cirrus).</summary>
            public bool IsVirtual => VendorId is 0x1af4 or 0x15ad or 0x80ee or 0x1234 or 0x1b36 or 0x1013;

            /// <summary>Common discrete/integrated hardware GPU PCI vendors (AMD, NVIDIA, Intel).</summary>
            public bool IsKnownHardwareVendor => VendorId is 0x1002 or 0x10de or 0x8086;
        }

        /// <summary>Vendor-neutral Linux hardware and compositor capability snapshot for Lighter effects (Auto).</summary>
        public sealed record LinuxHardwareCapabilities(
            bool? SkiaSoftware,
            bool SoftwareWebKitOrGlEnv,
            IReadOnlyList<LinuxGpuDevice> Gpus,
            long MemTotalKb,
            long MemAvailableKb,
            int ProcessorCount)
        {
            /// <summary>At least one non-virtual hardware DRM GPU is present (handles hybrid iGPU+dGPU cleanly).</summary>
            public bool HasHardwareGpu => Gpus.Any(g => !g.IsVirtual);

            /// <summary>DRM enumerated at least one GPU and all of them are virtual/software adapters.</summary>
            public bool VirtualGpuOnly => Gpus.Count > 0 && !HasHardwareGpu;

            /// <summary>System RAM is constrained (&lt;= 6 GiB total or &lt;= 1.5 GiB available when reported).</summary>
            public bool LowMemory => (MemTotalKb > 0 && MemTotalKb <= LowMemoryTotalKb)
                || (MemAvailableKb > 0 && MemAvailableKb <= LowMemoryAvailableKb);

            /// <summary>Logical CPU core count is constrained (&lt;= 4).</summary>
            public bool LowCpu => ProcessorCount > 0 && ProcessorCount <= LowCpuCoreThreshold;

            /// <summary>True when Auto mode should use lighter effects on this machine/environment.</summary>
            public bool NeedsLighterEffects =>
                SkiaSoftware == true
                || SoftwareWebKitOrGlEnv
                || VirtualGpuOnly
                || LowMemory
                || LowCpu;
        }

        /// <summary>True for DRM primary card entries such as <c>card0</c> or <c>card1</c> (not connectors or render nodes).</summary>
        public static bool IsDrmCardName(string? name)
        {
            if (string.IsNullOrEmpty(name) || !name.StartsWith("card", StringComparison.Ordinal) || name.Length <= 4)
                return false;
            for (int i = 4; i < name.Length; i++)
                if (name[i] < '0' || name[i] > '9') return false;
            return true;
        }

        /// <summary>Parses a PCI sysfs hex identifier such as <c>0x10de</c>.</summary>
        public static uint? ParseHexId(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var s = raw.Trim();
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
            return uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id) ? id : null;
        }

        /// <summary>Enumerates Linux DRM PCI GPU entries using injectable sysfs callbacks.</summary>
        public static IReadOnlyList<LinuxGpuDevice> ReadLinuxGpus(
            Func<IEnumerable<string>> listDrmEntries,
            Func<string, string, string?> readDrmDeviceFile)
        {
            var list = new List<LinuxGpuDevice>();
            try
            {
                var cards = listDrmEntries().Where(IsDrmCardName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
                foreach (var card in cards)
                {
                    if (ParseHexId(readDrmDeviceFile(card, "vendor")) is not { } vendorId) continue;
                    uint deviceId = ParseHexId(readDrmDeviceFile(card, "device")) ?? 0;
                    bool bootVga = string.Equals(readDrmDeviceFile(card, "boot_vga")?.Trim(), "1", StringComparison.Ordinal);
                    list.Add(new LinuxGpuDevice(card, vendorId, deviceId, bootVga));
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug("Linux DRM GPU enumeration failed: {E}", ex.Message);
            }
            return list;
        }

        /// <summary>Parses <c>MemTotal</c> and <c>MemAvailable</c> (in kB) from <c>/proc/meminfo</c> content.</summary>
        public static (long TotalKb, long AvailableKb) ParseMemInfo(string? memInfoText)
        {
            long total = 0, available = 0;
            if (string.IsNullOrEmpty(memInfoText)) return (total, available);
            foreach (var raw in memInfoText.Split('\n'))
            {
                var line = raw.AsSpan().Trim();
                if (line.StartsWith("MemTotal:", StringComparison.Ordinal))
                    total = ParseMemInfoKb(line["MemTotal:".Length..]);
                else if (line.StartsWith("MemAvailable:", StringComparison.Ordinal))
                    available = ParseMemInfoKb(line["MemAvailable:".Length..]);
            }
            return (total, available);
        }

        private static long ParseMemInfoKb(ReadOnlySpan<char> value)
        {
            value = value.Trim();
            int end = 0;
            while (end < value.Length && value[end] >= '0' && value[end] <= '9') end++;
            return end > 0 && long.TryParse(value[..end], NumberStyles.Integer, CultureInfo.InvariantCulture, out var kb) ? kb : 0;
        }

        /// <summary>
        /// True when WebKit or OpenGL is explicitly forced into software / non-composited rendering via environment variables.
        /// Note: <c>WEBKIT_DMABUF_RENDERER_FORCE_SHM=1</c> keeps GPU rendering active and is intentionally NOT treated as software.
        /// </summary>
        public static bool HasSoftwareWebKitOrGlEnv(Func<string, string?> env)
        {
            if (IsTruthyEnv(env("WEBKIT_DISABLE_DMABUF_RENDERER"))
                || IsTruthyEnv(env("WEBKIT_DISABLE_COMPOSITING_MODE"))
                || IsTruthyEnv(env("LIBGL_ALWAYS_SOFTWARE")))
                return true;
            return IsSoftwareDriver(env("GALLIUM_DRIVER")) || IsSoftwareDriver(env("MESA_LOADER_DRIVER_OVERRIDE"));
        }

        private static bool IsTruthyEnv(string? value) => value?.Trim().ToLowerInvariant() switch
        {
            "1" or "true" or "yes" or "on" => true,
            _ => false,
        };

        private static bool IsSoftwareDriver(string? value) => value?.Trim().ToLowerInvariant() switch
        {
            "llvmpipe" or "softpipe" or "swrast" => true,
            _ => false,
        };

        /// <summary>Builds a <see cref="LinuxHardwareCapabilities"/> snapshot from injectable platform probes.</summary>
        public static LinuxHardwareCapabilities ProbeLinuxHardware(
            bool? skiaSoftware,
            Func<string, string?> env,
            Func<IEnumerable<string>> listDrmEntries,
            Func<string, string, string?> readDrmDeviceFile,
            Func<string?> readMemInfo,
            int processorCount)
        {
            var gpus = ReadLinuxGpus(listDrmEntries, readDrmDeviceFile);
            var (totalKb, availKb) = ParseMemInfo(readMemInfo());
            var swEnv = HasSoftwareWebKitOrGlEnv(env);
            return new LinuxHardwareCapabilities(skiaSoftware, swEnv, gpus, totalKb, availKb, processorCount);
        }
    }
}
