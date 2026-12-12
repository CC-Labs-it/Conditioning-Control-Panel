using System;
using System.Globalization;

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

        /// <summary>at-spi2-core's ATK bridge, loaded by GTK on Avalonia's GLib thread for the web views. When the a11y bus
        /// refuses the connection, atk_bridge_adaptor_init installs its socket hook, then frees its state and returns; the
        /// next web process that embeds its accessibility plug segfaults the app in spi_register_object_to_path. Set to
        /// "1" at startup unless the user set it; Avalonia's own AT-SPI does not read it.</summary>
        public const string NoAtBridge = "NO_AT_BRIDGE";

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

        /// <summary>
        /// GStreamer hardware video decoders (NVIDIA nvcodec, VA-API va/vaapi, V4L2 stateless) sit at PRIMARY+1 (257),
        /// above software libav (256). Minigames rapidly cycle many short &lt;video&gt; elements inside WebKitWebProcess:
        /// on NVIDIA each nvcodec clip allocates a ~300 MB CUDA NVDEC context and blocks the WebKit main thread in
        /// futex_wait for 8 to 67 s on teardown; on hybrid iGPU+dGPU and low-slot VPUs (AMD, Intel, ARM/SoC) hardware
        /// decoders hit cross-GPU stalls or decoder-slot limits. Demoting them to rank 1 keeps software decoders
        /// (avdec_*, vpx, openh264) preferred while still allowing hardware decode as a last-resort fallback if no
        /// software decoder is installed. Applied via libc setenv only so user-launched apps keep full hardware decode.
        /// </summary>
        public const string GstPluginFeatureRank = "GST_PLUGIN_FEATURE_RANK";
        public const string GstLowPriorityHwDecoders =
            "nvh264dec:1,nvh265dec:1,nvav1dec:1,nvvp9dec:1,nvvp8dec:1,nvh264sldec:1,nvh265sldec:1,nvav1sldec:1,"
            + "nvmpeg2videodec:1,nvmpeg4videodec:1,nvmpegvideodec:1,nvjpegdec:1,"
            + "vah264dec:1,vah265dec:1,vaav1dec:1,vavp9dec:1,vavp8dec:1,vajpegdec:1,vampeg2dec:1,vavp9alphadecodebin:1,"
            + "vaapidecodebin:1,vaapih264dec:1,vaapih265dec:1,vaapivp9dec:1,vaapivp8dec:1,vaapiav1dec:1,vaapimpeg2dec:1,vaapijpegdec:1,"
            + "v4l2slh264dec:1,v4l2slh265dec:1,v4l2slvp9dec:1,v4l2slav1dec:1,"
            + "v4l2h264dec:1,v4l2h265dec:1,v4l2vp8dec:1,v4l2vp9dec:1";

        /// <summary>The value to set for <see cref="GstPluginFeatureRank"/>, or null to keep a value the user set.</summary>
        public static string? GstPluginFeatureRankDefault(string? current) => current is null ? GstLowPriorityHwDecoders : null;

        /// <summary>
        /// On NVIDIA with WEBKIT_DMABUF_RENDERER_FORCE_SHM=1, GStreamer's GL video sink (gstglcontext) spins up extra
        /// NVIDIA EGL contexts inside WebKitWebProcess and contends with ThreadedCompositor during rapid &lt;video&gt;
        /// swaps; under software GL or disabled DMA-BUF (VMs/Xvfb), gstglcontext also falls back to slow software GL
        /// texture uploads. Disabling only the GStreamer GL sink keeps WebKit GPU compositing on while avoiding GL stalls.
        /// </summary>
        public const string DisableGstGlSink = "WEBKIT_GST_DISABLE_GL_SINK";

        /// <summary>The value to set for <see cref="DisableGstGlSink"/>, or null to leave the environment alone.</summary>
        public static string? DisableGstGlSinkDefault(Func<string, string?> env, Func<string, bool> exists) =>
            env(DisableGstGlSink) is null
            && (Array.Exists(NvidiaProbes, p => exists(p))
                || env("LIBGL_ALWAYS_SOFTWARE") == "1"
                || env(DisableDmabuf) == "1")
                ? "1"
                : null;

        /// <summary>
        /// WebKitGTK's MediaPlayerPrivateGStreamer::managePlayerSuspend() automatically suspends/resumes off-screen
        /// or hidden &lt;video&gt; elements by synchronously calling gst_element_set_state() on the WebKit main thread.
        /// Under multi-clip minigame workloads (off-screen preloaders, fading screens), that state change deadlocks
        /// on GStreamer's element STATE_LOCK (pthread_mutex_lock) for 8 to 67 s until WatchDogQueue aborts the web
        /// process (confirmed in 2026-12-11 WebKitGTK 2.54.4 coredumps). Setting this to "1" bypasses the broken
        /// visibility suspend/resume path on all GPUs and distros while pages still pause clips explicitly.
        /// </summary>
        public const string AllowInvisibleVideoPlayback = "WEBKIT_GST_ALLOW_PLAYBACK_OF_INVISIBLE_VIDEOS";

        /// <summary>The value to set for <see cref="AllowInvisibleVideoPlayback"/>, or null to keep a value the user set.</summary>
        public static string? AllowInvisibleVideoPlaybackDefault(string? current) => current is null ? "1" : null;

        /// <summary>
        /// WebKitGTK already uses GStreamer's playbin3 for blob: and mediastream: URLs, but falls back to legacy
        /// playbin2 for http://127.0.0.1 local asset server URLs. Under looping &lt;video&gt; elements, playbin2 hits
        /// a 3-thread deadlock between webkitwebsrc (blocked pushing into queue2), doSeek (holding playbin STATE_LOCK
        /// while waiting in webKitWebSrcEvent -> gst_pad_pause_task), and HTMLMediaElement::pausePlayer on the main
        /// thread (confirmed via gdb on WebKitGTK 2.54.4 coredump 1233051). Setting WEBKIT_GST_USE_PLAYBIN3=1 puts
        /// local HTTP videos on the same playbin3 pipeline that blob: videos already use.
        /// </summary>
        public const string UsePlaybin3 = "WEBKIT_GST_USE_PLAYBIN3";

        /// <summary>The value to set for <see cref="UsePlaybin3"/>, or null to keep a value the user set.</summary>
        public static string? UsePlaybin3Default(string? current) => current is null ? "1" : null;

        /// <summary>
        /// Under WEBKIT_DMABUF_RENDERER_FORCE_SHM=1 on high-Hz monitors (e.g. 500 Hz / 350 Hz / 144 Hz),
        /// WebKitGTK's DisplayLink runs requestAnimationFrame at full monitor Hz. WebKitGTK 2.54.4 accepts
        /// WEBKIT_DISPLAY_REFRESH_THROTTLE_FPS only when it evenly divides the display refresh rate and sits
        /// strictly below it. Target >= 60 fps (or 50..59 fallback above 100 Hz such as 165 -> 55) so
        /// interactive WebKitGTK games (arcademy, intake, goon, raceclassic) stay smooth without 500 Hz SHM spin.
        /// </summary>
        public const string DisplayRefreshThrottleFps = "WEBKIT_DISPLAY_REFRESH_THROTTLE_FPS";

        /// <summary>Picks the smallest integer divisor of <paramref name="refreshRateHz"/> strictly below
        /// <paramref name="refreshRateHz"/> targeting >= 60 fps (with 50..59 fallback above 100 Hz), or null
        /// when already <= 60 Hz or unknown.</summary>
        public static string? ChooseDisplayRefreshThrottleFps(int? refreshRateHz)
        {
            if (refreshRateHz is not { } hz || hz <= 60) return null;
            for (int fps = 60; fps < hz; fps++)
                if (hz % fps == 0) return fps.ToString(CultureInfo.InvariantCulture);
            if (hz > 100)
            {
                for (int fps = 59; fps >= 50; fps--)
                    if (hz % fps == 0) return fps.ToString(CultureInfo.InvariantCulture);
            }
            return null;
        }

        /// <summary>Picks the smallest integer divisor of <paramref name="refreshHz"/> at or above
        /// <paramref name="minTargetFps"/> for isolated high-rate WebKit views (e.g. 500 -> "100", 144 -> "72",
        /// 120/240/60 -> "60"), or null when no such divisor exists.</summary>
        public static string? ChooseHighRateThrottleFps(int refreshHz, int minTargetFps = 60)
        {
            if (refreshHz <= 0) return null;
            int min = Math.Max(1, minTargetFps);
            for (int fps = min; fps <= refreshHz; fps++)
                if (refreshHz % fps == 0) return fps.ToString(CultureInfo.InvariantCulture);
            return null;
        }

        /// <summary>The value to set for <see cref="DisplayRefreshThrottleFps"/> when SHM compositing is active, or null.</summary>
        public static string? DisplayRefreshThrottleFpsDefault(Func<string, string?> env, Func<string, bool> exists, int? refreshRateHz = null)
        {
            if (env(DisplayRefreshThrottleFps) is not null) return null;
            var shmActive = ForceShmDefault(env, exists) == "1"
                || (env(ForceShm) == "1" && env(DisableDmabuf) != "1");
            return shmActive ? ChooseDisplayRefreshThrottleFps(refreshRateHz) : null;
        }

        /// <summary>High-rate throttle for isolated <c>--webkit-race</c> processes: uses
        /// <see cref="ChooseHighRateThrottleFps"/> when SHM compositing is active and refresh rate is known;
        /// never falls back to 20 fps.</summary>
        public static string? HighRateThrottleFpsDefault(Func<string, string?> env, Func<string, bool> exists, int? refreshRateHz = null, int minTargetFps = 60)
        {
            if (env(DisplayRefreshThrottleFps) is not null) return null;
            var shmActive = ForceShmDefault(env, exists) == "1"
                || (env(ForceShm) == "1" && env(DisableDmabuf) != "1");
            return shmActive && refreshRateHz is { } hz ? ChooseHighRateThrottleFps(hz, minTargetFps) : null;
        }
    }
}
