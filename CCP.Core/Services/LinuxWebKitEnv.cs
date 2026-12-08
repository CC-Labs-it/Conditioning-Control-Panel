using System;

namespace ConditioningControlPanel.Services
{
    /// <summary>
    /// WebKitGTK's DMA-BUF renderer allocates its frames through GBM; NVIDIA's driver cannot, so every web view
    /// stays blank with "Failed to create GBM buffer" (live-safety S18, RTX 4080, WebKitGTK 2.54.2).
    /// WEBKIT_DMABUF_RENDERER_FORCE_SHM=1 keeps the renderer on the GPU (NVIDIA EGL, surfaceless) and hands finished
    /// frames over in shared memory, so views show and stay accelerated (2026-12-07, WebKitGTK 2.54.4: T&C web process
    /// ~92% CPU down to 6-22%). The older fix, WEBKIT_DISABLE_DMABUF_RENDERER=1, also shows the views but turns off
    /// hardware acceleration for every web view (webkit://gpu: Policy never), so canvas games drew on the CPU and lagged;
    /// it stays the manual fallback. Set only when the NVIDIA kernel driver is loaded (Mesa GPUs keep zero-copy DMA-BUF)
    /// and never when the user set either variable (any value, "0" or empty included, wins).
    /// Applied in the tarball launcher and at the top of Program.Main (Flatpak, AUR and dotnet runs).
    /// </summary>
    public static class LinuxWebKitEnv
    {
        public const string DisableDmabuf = "WEBKIT_DISABLE_DMABUF_RENDERER";
        public const string ForceShm = "WEBKIT_DMABUF_RENDERER_FORCE_SHM";

        /// <summary>Present while NVIDIA's kernel module (proprietary or open) is loaded; nouveau creates neither.</summary>
        public static readonly string[] NvidiaProbes = { "/proc/driver/nvidia/version", "/sys/module/nvidia" };

        /// <summary>The value to set for <see cref="ForceShm"/>, or null to leave the environment alone.</summary>
        public static string? ForceShmDefault(Func<string, string?> env, Func<string, bool> exists) =>
            env(DisableDmabuf) is null && env(ForceShm) is null && Array.Exists(NvidiaProbes, p => exists(p)) ? "1" : null;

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
