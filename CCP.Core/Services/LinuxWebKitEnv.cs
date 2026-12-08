using System;

namespace ConditioningControlPanel.Services
{
    /// <summary>
    /// WebKitGTK's DMA-BUF renderer allocates its frames through GBM; NVIDIA's driver cannot, so every web view
    /// stays blank with "Failed to create GBM buffer" (live-safety S18, RTX 4080, WebKitGTK 2.54.2).
    /// WEBKIT_DISABLE_DMABUF_RENDERER=1 fixes it but also turns off hardware acceleration for every web view
    /// (WebKit AcceleratedBackingStore::canUseHardwareAcceleration returns false with no transport mode), which
    /// would cost the WebGL pages (backroom, spirals) on Mesa GPUs that work today, so it is set only when the NVIDIA
    /// kernel driver is loaded, and never over a value the user set (any value, "0" included, wins).
    /// Applied in the tarball launcher and at the top of Program.Main (Flatpak, AUR and dotnet runs).
    /// </summary>
    public static class LinuxWebKitEnv
    {
        public const string DisableDmabuf = "WEBKIT_DISABLE_DMABUF_RENDERER";

        /// <summary>Present while NVIDIA's kernel module (proprietary or open) is loaded; nouveau creates neither.</summary>
        public static readonly string[] NvidiaProbes = { "/proc/driver/nvidia/version", "/sys/module/nvidia" };

        /// <summary>The value to set for <see cref="DisableDmabuf"/>, or null to leave the environment alone.</summary>
        public static string? DmabufDefault(string? current, Func<string, bool> exists) =>
            current is null && Array.Exists(NvidiaProbes, p => exists(p)) ? "1" : null;

        /// <summary>
        /// WebKitGTK applies a page's &lt;video muted&gt; and element volume to the PulseAudio stream itself (playbin mute and
        /// volume reach pulsesink), and WirePlumber stores that per application.name ("CCP.Avalonia" for every web view) and
        /// restores it on the next stream. One muted clip in any game left Terms and Conditioning's Web Audio stream
        /// muted (2026-12-07, WirePlumber 0.5.19). WebView2 never touches the system mixer, so libpulse clients of this
        /// process (WebKitWebProcess inherits it) opt out of WirePlumber's per-app volume and mute restore.
        /// </summary>
        public const string PulseProp = "PULSE_PROP";
        public const string NoStreamRestore = "state.restore-props=false";

        /// <summary>The value to set for <see cref="PulseProp"/>, or null to keep a value the user set.</summary>
        public static string? PulsePropDefault(string? current) => current is null ? NoStreamRestore : null;
    }
}
