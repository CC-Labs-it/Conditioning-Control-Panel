using System;
using System.Linq;
using Avalonia;
using Serilog;
#if DEBUG
using Keincheck;
#endif

namespace ConditioningControlPanel.Avalonia
{
    internal static class Program
    {
        /// <summary>The Linux app id: .desktop file, WM_CLASS, portal registration (packaging/linux).</summary>
        internal const string AppId = "io.github.CodeBambi.ConditioningControlPanel";

        // .NET on Unix keeps its own copy of the environment: Environment.SetEnvironmentVariable is invisible to getenv in
        // WebKitGTK (same process) and to the WebKitWebProcess it spawns, so libc setenv too (overwrite 0 keeps a user value).
        [System.Runtime.InteropServices.DllImport("libc")] private static extern int setenv(string name, string value, int overwrite);
        [System.Runtime.InteropServices.DllImport("libc")] private static extern int unsetenv(string name);
        [System.Runtime.InteropServices.DllImport("libc")] private static extern IntPtr getenv(string name);
        [System.Runtime.InteropServices.DllImport("libc")] private static extern IntPtr setlocale(int category, string? locale);
        private const int LinuxLcNumeric = 1;
        private const int LinuxLcAll = 6;

        private static void ApplyWebKitEnv(bool highRateWebKit = false)
        {
            // Freeze .NET's environment snapshot to the clean inherited host environ before libc-only setenv.
            _ = Environment.GetEnvironmentVariables();
            var pulse = ConditioningControlPanel.Services.LinuxWebKitEnv.PulseProp;
            // libc only: programs .NET launches (xdg-open, a browser) get .NET's copy and must keep the user's saved volume and mute.
            if (ConditioningControlPanel.Services.LinuxWebKitEnv.PulsePropDefault(Environment.GetEnvironmentVariable(pulse)) is { } props)
                setenv(pulse, props, 0);
            var gstRank = ConditioningControlPanel.Services.LinuxWebKitEnv.GstPluginFeatureRank;
            // libc only: keep WebKitGTK off multi-clip hw video decoder deadlocks without affecting external browsers.
            if (ConditioningControlPanel.Services.LinuxWebKitEnv.GstPluginFeatureRankDefault(Environment.GetEnvironmentVariable(gstRank)) is { } ranks)
                setenv(gstRank, ranks, 0);
            var invisibleVideo = ConditioningControlPanel.Services.LinuxWebKitEnv.AllowInvisibleVideoPlayback;
            // libc only: bypass WebKitGTK managePlayerSuspend() STATE_LOCK deadlock on hidden/preloaded <video> elements.
            if (ConditioningControlPanel.Services.LinuxWebKitEnv.AllowInvisibleVideoPlaybackDefault(Environment.GetEnvironmentVariable(invisibleVideo)) is { } allowInvisible)
                setenv(invisibleVideo, allowInvisible, 0);
            var playbin3 = ConditioningControlPanel.Services.LinuxWebKitEnv.UsePlaybin3;
            // libc only: use playbin3 for local HTTP <video loop> streams (matches blob: URLs, avoids playbin2 queue2/doSeek deadlock).
            if (ConditioningControlPanel.Services.LinuxWebKitEnv.UsePlaybin3Default(Environment.GetEnvironmentVariable(playbin3)) is { } usePlaybin3)
                setenv(playbin3, usePlaybin3, 0);
            var name = ConditioningControlPanel.Services.LinuxWebKitEnv.ForceShm;
            // CCP_NVIDIA_PROBE replaces the probe paths, as in the tarball launcher: the test seam (WebKitEnvStartupTests).
            var seam = Environment.GetEnvironmentVariable("CCP_NVIDIA_PROBE")?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            static bool Exists(string p) => System.IO.File.Exists(p) || System.IO.Directory.Exists(p);
            bool Probe(string p) => seam is null ? Exists(p) : Array.Exists(seam, Exists);
            var gstGlSink = ConditioningControlPanel.Services.LinuxWebKitEnv.DisableGstGlSink;
            if (ConditioningControlPanel.Services.LinuxWebKitEnv.DisableGstGlSinkDefault(Environment.GetEnvironmentVariable, Probe) is { } noGlSink)
                setenv(gstGlSink, noGlSink, 0);
            var throttleFps = ConditioningControlPanel.Services.LinuxWebKitEnv.DisplayRefreshThrottleFps;
            int? refreshHz = int.TryParse(Environment.GetEnvironmentVariable("CCP_DISPLAY_REFRESH_HZ"),
                System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsedHz) && parsedHz > 0
                ? parsedHz
                : ProbeDrmRefreshHz(Environment.GetEnvironmentVariable("CCP_DRM_DIR"));
            // libc only: pace WebKit DisplayLink rAF under ForceShm on high-Hz displays without affecting child processes.
            var fpsVal = highRateWebKit
                ? ConditioningControlPanel.Services.LinuxWebKitEnv.HighRateThrottleFpsDefault(Environment.GetEnvironmentVariable, Probe, refreshHz)
                : ConditioningControlPanel.Services.LinuxWebKitEnv.DisplayRefreshThrottleFpsDefault(Environment.GetEnvironmentVariable, Probe, refreshHz);
            if (fpsVal is not null)
                setenv(throttleFps, fpsVal, 0);
            if (ConditioningControlPanel.Services.LinuxWebKitEnv.ForceShmDefault(Environment.GetEnvironmentVariable, Probe) is not { } value) return;
            Environment.SetEnvironmentVariable(name, value);
            setenv(name, value, 0);
        }

        /// <summary>
        /// Vendor-neutral, zero-fork Linux probe of active DRM CRTC refresh rates (card0..card7) via libdrm.so.2.
        /// Returns the highest active refresh rate in Hz, or null when DRM/libdrm is unavailable.
        /// </summary>
        internal static int? ProbeDrmRefreshHz(string? drmDir = null)
        {
            if (!OperatingSystem.IsLinux()) return null;
            var dir = string.IsNullOrEmpty(drmDir) ? "/dev/dri" : drmDir;
            if (!System.IO.Directory.Exists(dir)) return null;
            if (!System.Runtime.InteropServices.NativeLibrary.TryLoad("libdrm.so.2", out var libdrm)) return null;
            try
            {
                if (!System.Runtime.InteropServices.NativeLibrary.TryGetExport(libdrm, "drmModeGetResources", out var getResPtr)
                    || !System.Runtime.InteropServices.NativeLibrary.TryGetExport(libdrm, "drmModeFreeResources", out var freeResPtr)
                    || !System.Runtime.InteropServices.NativeLibrary.TryGetExport(libdrm, "drmModeGetCrtc", out var getCrtcPtr)
                    || !System.Runtime.InteropServices.NativeLibrary.TryGetExport(libdrm, "drmModeFreeCrtc", out var freeCrtcPtr))
                    return null;

                var getRes = System.Runtime.InteropServices.Marshal.GetDelegateForFunctionPointer<DrmGetResourcesFn>(getResPtr);
                var freeRes = System.Runtime.InteropServices.Marshal.GetDelegateForFunctionPointer<DrmFreePtrFn>(freeResPtr);
                var getCrtc = System.Runtime.InteropServices.Marshal.GetDelegateForFunctionPointer<DrmGetCrtcFn>(getCrtcPtr);
                var freeCrtc = System.Runtime.InteropServices.Marshal.GetDelegateForFunctionPointer<DrmFreePtrFn>(freeCrtcPtr);

                int maxHz = 0;
                for (int card = 0; card < 8; card++)
                {
                    var path = dir.TrimEnd('/') + "/card" + card;
                    if (!System.IO.File.Exists(path)) continue;
                    try
                    {
                        using var handle = System.IO.File.OpenHandle(path, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite);
                        var fd = (int)handle.DangerousGetHandle();
                        var resPtr = getRes(fd);
                        if (resPtr == IntPtr.Zero) continue;
                        try
                        {
                            var res = System.Runtime.InteropServices.Marshal.PtrToStructure<DrmModeRes>(resPtr);
                            if (res.crtcs == IntPtr.Zero || res.count_crtcs <= 0) continue;
                            for (int i = 0; i < res.count_crtcs; i++)
                            {
                                var crtcId = (uint)System.Runtime.InteropServices.Marshal.ReadInt32(res.crtcs, i * sizeof(uint));
                                var crtcPtr = getCrtc(fd, crtcId);
                                if (crtcPtr == IntPtr.Zero) continue;
                                try
                                {
                                    var crtc = System.Runtime.InteropServices.Marshal.PtrToStructure<DrmModeCrtc>(crtcPtr);
                                    if (crtc.mode_valid == 0) continue;
                                    int hz = crtc.mode.vrefresh > 0
                                        ? (int)crtc.mode.vrefresh
                                        : (crtc.mode.htotal > 0 && crtc.mode.vtotal > 0 && crtc.mode.clock > 0
                                            ? (int)Math.Round(crtc.mode.clock * 1000.0 / ((double)crtc.mode.htotal * crtc.mode.vtotal))
                                            : 0);
                                    if (hz > maxHz) maxHz = hz;
                                }
                                finally { freeCrtc(crtcPtr); }
                            }
                        }
                        finally { freeRes(resPtr); }
                    }
                    catch { }
                }
                return maxHz > 0 ? maxHz : null;
            }
            catch { return null; }
            finally { System.Runtime.InteropServices.NativeLibrary.Free(libdrm); }
        }

        [System.Runtime.InteropServices.UnmanagedFunctionPointer(System.Runtime.InteropServices.CallingConvention.Cdecl)]
        private delegate IntPtr DrmGetResourcesFn(int fd);
        [System.Runtime.InteropServices.UnmanagedFunctionPointer(System.Runtime.InteropServices.CallingConvention.Cdecl)]
        private delegate IntPtr DrmGetCrtcFn(int fd, uint crtcId);
        [System.Runtime.InteropServices.UnmanagedFunctionPointer(System.Runtime.InteropServices.CallingConvention.Cdecl)]
        private delegate void DrmFreePtrFn(IntPtr ptr);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct DrmModeRes
        {
            public int count_fbs;
            public IntPtr fbs;
            public int count_crtcs;
            public IntPtr crtcs;
            public int count_connectors;
            public IntPtr connectors;
            public int count_encoders;
            public IntPtr encoders;
            public uint min_width, max_width, min_height, max_height;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct DrmModeModeInfo
        {
            public uint clock;
            public ushort hdisplay, hsync_start, hsync_end, htotal, hskew;
            public ushort vdisplay, vsync_start, vsync_end, vtotal, vscan;
            public uint vrefresh;
            public uint flags;
            public uint type;
            public uint name0, name1, name2, name3, name4, name5, name6, name7;   // 32-byte DRM_DISPLAY_MODE_LEN
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct DrmModeCrtc
        {
            public uint crtc_id;
            public uint buffer_id;
            public uint x, y, width, height;
            public int mode_valid;
            public DrmModeModeInfo mode;
            public int gamma_size;
        }

        // A broken a11y bus made GTK's ATK bridge crash the app when a web game opened (LinuxWebKitEnv.NoAtBridge).
        private static void DisableAtkBridge() => setenv(ConditioningControlPanel.Services.LinuxWebKitEnv.NoAtBridge, "1", 0);

        // Avalonia 12.2.0 throws on any Type 1 face fontconfig matches (SkiaTypeface.ReadTableDirectory -> GetTableTags):
        // on Fedora the fallback for U+2715 is urw-base35's D050000L.t1, which aborted startup (distro-check fedora).
        // shortcut: hides Type 1 fonts from the whole process, drop once Avalonia ships AvaloniaUI/Avalonia#22973 (after 12.2.0).
        private static void HideType1Fonts()
        {
            var conf = System.IO.Path.Combine(AppContext.BaseDirectory, "fontconfig-no-type1.conf");
            if (System.IO.File.Exists(conf)) setenv("FONTCONFIG_FILE", conf, 0);
        }

        // GTK's gtk_init() calls setlocale(LC_ALL, ""), switching glibc LC_NUMERIC to comma-decimal locales (e.g. nl_NL, de_DE).
        // SkiaSharp's SKPath.ParseSvgPathData uses C strtof, which rejects '.' decimals and returns null (crashing NeonTile/StreetStrip).
        internal static void PinCNumericLocale()
        {
            if (!OperatingSystem.IsLinux()) return;
            var lcAllPtr = getenv("LC_ALL");
            var lcAll = lcAllPtr == IntPtr.Zero ? null : System.Runtime.InteropServices.Marshal.PtrToStringUTF8(lcAllPtr);
            if (!string.IsNullOrEmpty(lcAll))
            {
                setenv("LANG", lcAll, 0);
                foreach (var cat in new[] { "LC_CTYPE", "LC_TIME", "LC_COLLATE", "LC_MONETARY", "LC_MESSAGES" })
                    setenv(cat, lcAll, 1);
                unsetenv("LC_ALL");
            }
            setenv("LC_NUMERIC", "C", 1);
            setlocale(LinuxLcNumeric, "C");
        }

        /// <summary>The probe switches that build part or all of the app, or write its logs, on the profile folder.
        /// Not listed, so left exactly as before: <c>--webkit-race</c> (the app's own child for every 3D game on Linux,
        /// started with no sandbox), <c>--webkit-env-check</c>, <c>--tray-check</c> and <c>--webview-check</c>.</summary>
        internal static readonly string[] ProfileProbes =
        {
            "--smoke", "--nav-check", "--perf-bench", "--fx-bench", "--click-through", "--uia-dump", "--render",
            "--render-view", "--render-all", "--x11-probe", "--tube-shape-probe", "--wave-timer-check",
            "--x11-managed-raise-check", "--overlay-check", "--tray-probe", "--notify-check", "--portal-check",
            "--panic-check", "--win-panic-check", "--audio-probe", "--layers-probe", "--speech-check", "--video-check",
        };

        /// <summary>B256: a probe ran on the REAL profile (and --panic-check set its sandbox only after the profile
        /// folder was resolved, so it wrote another panic key and three effects into the real settings). When a
        /// profile probe is on the command line and no sandbox is set, the probe gets a fresh folder of its own.
        /// Returns the folder to use, or null to leave the variable as it is. No probe is refused.</summary>
        internal static string? ProbeSandbox(string[] args, string? userDataDir, Func<string> newFolder)
        {
            // CorePaths.UserDataFor reads a blank or relative value as "not set", the real profile.
            if (!string.IsNullOrWhiteSpace(userDataDir) && System.IO.Path.IsPathRooted(userDataDir)) return null;
            foreach (var a in args)
                if (Array.IndexOf(ProfileProbes, a) >= 0) return newFolder();
            return null;
        }

        /// <summary>WPF LogPipeline.VerboseRequested (:65-86): Debug on disk for this run, asked by support either as
        /// <c>--verbose</c> (also <c>-verbose</c>, <c>/verbose</c>) on a shortcut or as <c>CCP_LOG_VERBOSE=1</c> (or true).</summary>
        internal static bool VerboseRequested(string[]? args, Func<string, string?>? env = null)
        {
            try
            {
                if (args != null && args.Any(a => string.Equals(a, "--verbose", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(a, "-verbose", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(a, "/verbose", StringComparison.OrdinalIgnoreCase)))
                    return true;
                var value = (env ?? Environment.GetEnvironmentVariable)("CCP_LOG_VERBOSE");
                return value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }   // an unreadable environment must not stop logging
        }

        [STAThread]
        public static int Main(string[] args)
        {
            try { return Run(args); }
            finally
            {
                // WPF App.OnExit:6850: close the session file with its "== end:" line, then flush.
                Platform.LogPipeline.WriteSessionFooter();
                Serilog.Log.CloseAndFlush();
            }
        }

        private static int Run(string[] args)
        {
            if (args.Length >= 1 && args[0] == "--duck-watcher")
                return Platform.LibVlcAudio.RunDuckWatcherEntry(args);
            // Before anything resolves the profile folder (B256): a probe never runs on the real profile.
            if (ProbeSandbox(args, Environment.GetEnvironmentVariable("CCP_USERDATA_DIR"),
                    () => System.IO.Directory.CreateTempSubdirectory("ccp-probe-").FullName) is { } probeProfile)
                Environment.SetEnvironmentVariable("CCP_USERDATA_DIR", probeProfile);
            PerfBench.SinceMain.Start();   // --perf-bench startup clock: the first line of Main, by definition
            Platform.MemoryTrim.ConfigureStartup();
            bool webkitRace = Array.IndexOf(args, "--webkit-race") >= 0;
            if (OperatingSystem.IsLinux())
            {
                // Freeze .NET's Process.Start env snapshot to the host environ before libc-only setenv adds NO_AT_BRIDGE / FONTCONFIG_FILE.
                _ = Environment.GetEnvironmentVariables();
                ApplyWebKitEnv(highRateWebKit: webkitRace);   // before any thread or WebKitGTK init (LinuxWebKitEnv)
                DisableAtkBridge();   // before GTK init on the GLib thread
                HideType1Fonts();   // before Skia or GTK first reads fontconfig
                PinCNumericLocale();   // before GTK init calls setlocale(LC_ALL, ""), or comma locales break Skia SVG parsing
                // --webkit-env-check prints native getenv values (disable and force-shm on one line, then PULSE_PROP and
                // NO_AT_BRIDGE), then .NET's view of NO_AT_BRIDGE, then the PULSE_PROP .NET child processes get (WebKitEnvStartupTests).
                if (Array.IndexOf(args, "--webkit-env-check") >= 0)
                {
                    static string Format(string? v) => v is null ? "unset" : "=" + v;
                    static string Native(string n)
                    {
                        var v = getenv(n);
                        return Format(v == IntPtr.Zero ? null : System.Runtime.InteropServices.Marshal.PtrToStringUTF8(v));
                    }
                    Console.WriteLine(Native(ConditioningControlPanel.Services.LinuxWebKitEnv.DisableDmabuf) + " "
                        + Native(ConditioningControlPanel.Services.LinuxWebKitEnv.ForceShm));
                    Console.WriteLine(Native(ConditioningControlPanel.Services.LinuxWebKitEnv.PulseProp));
                    Console.WriteLine(Native(ConditioningControlPanel.Services.LinuxWebKitEnv.NoAtBridge));
                    var atBridge = ConditioningControlPanel.Services.LinuxWebKitEnv.NoAtBridge;
                    Console.WriteLine(Format(Environment.GetEnvironmentVariable(atBridge)));
                    Console.WriteLine(Format(Environment.GetEnvironmentVariables()[atBridge] as string));
                    Console.WriteLine(Format(new System.Diagnostics.ProcessStartInfo().Environment.TryGetValue(atBridge, out var inherited) ? inherited : null));
                    Console.WriteLine(new System.Diagnostics.ProcessStartInfo().Environment.TryGetValue(ConditioningControlPanel.Services.LinuxWebKitEnv.PulseProp, out var child) ? "=" + child : "unset");
                    Console.WriteLine(Native(ConditioningControlPanel.Services.LinuxWebKitEnv.GstPluginFeatureRank));
                    Console.WriteLine(new System.Diagnostics.ProcessStartInfo().Environment.TryGetValue(ConditioningControlPanel.Services.LinuxWebKitEnv.GstPluginFeatureRank, out var gstChild) ? "=" + gstChild : "unset");
                    Console.WriteLine(Native(ConditioningControlPanel.Services.LinuxWebKitEnv.DisableGstGlSink));
                    Console.WriteLine(Native(ConditioningControlPanel.Services.LinuxWebKitEnv.AllowInvisibleVideoPlayback));
                    Console.WriteLine(Native(ConditioningControlPanel.Services.LinuxWebKitEnv.UsePlaybin3));
                    Console.WriteLine(Native(ConditioningControlPanel.Services.LinuxWebKitEnv.DisplayRefreshThrottleFps));
                    Console.WriteLine(new System.Diagnostics.ProcessStartInfo().Environment.TryGetValue(ConditioningControlPanel.Services.LinuxWebKitEnv.DisplayRefreshThrottleFps, out var throttleChild) ? "=" + throttleChild : "unset");
                    Console.WriteLine(Native("LC_NUMERIC"));
                    Console.WriteLine(Native("LC_ALL"));
                    Console.WriteLine(Format(new System.Diagnostics.ProcessStartInfo().Environment.TryGetValue("LC_NUMERIC", out var lcNumChild) ? lcNumChild : null));
                    Console.WriteLine(Native("LC_CTYPE"));
                    // Simulate gtk_init()'s setlocale(LC_ALL, "") and verify Skia SVG decimal parsing still succeeds.
                    setlocale(LinuxLcAll, "");
                    using var svgProbe = SkiaSharp.SKPath.ParseSvgPathData("M42.5 42a4.5 4.5 0 1 1-9 0 4.5 4.5 0 1 1 9 0Z");
                    Console.WriteLine(svgProbe is not null ? "svg=ok" : "svg=null");
                    return 0;
                }
            }
            // WPF App.xaml.cs:2405-2431 and Services/Logging/LogPipeline.cs: one session-yyyyMMdd-HHmmss.log per run
            // under UserData/logs (a temp folder when that cannot be created), with WPF's header, footer, category
            // column, redaction, repeat cap, 8 MB cap and retention. Stderr stays for CI and kc.
            string logsDir;
            try
            {
                logsDir = System.IO.Path.Combine(ConditioningControlPanel.CorePaths.UserData, "logs");
                System.IO.Directory.CreateDirectory(logsDir);
            }
            catch
            {
                logsDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ConditioningControlPanel", "logs");
                try { System.IO.Directory.CreateDirectory(logsDir); } catch { }
            }
            // WPF LogPipeline.cs:96-146: Debug reaches only the flight recorder ring; stderr and the file keep their floor.
            var floor = Views.Windows.TabSwitchTiming.Enabled ? Serilog.Events.LogEventLevel.Debug : Serilog.Events.LogEventLevel.Information;
            var recorder = Platform.FlightRecorder.Install(logsDir);
            Serilog.Log.Logger = Platform.LogPipeline.Build(logsDir, VerboseRequested(args), recorder, floor, (new StderrSink(), floor));
            // WPF App.xaml.cs:471: the bug report attaches THIS session's file.
            ConditioningControlPanel.Services.BugReportService.SessionLogFile = () => Platform.LogPipeline.SessionFilePath;
            // WPF App.xaml.cs:462-464: the report's "Active mod:" field also names the render path and Auto performance.
            ConditioningControlPanel.Services.BugReportService.ActiveModHeaderProvider = Platform.RenderLabels.ActiveModHeader;
            // WPF App.xaml.cs:460, 466: the report's video/panic trace section and the per-surface health line.
            ConditioningControlPanel.Services.BugReportService.DiagnosticTailProvider = Platform.VideoDiag.Tail;
            ConditioningControlPanel.Services.VideoSurfaceHealth.DiagSink = Platform.VideoDiag.Log;
            // WPF App.xaml.cs:341: Core's stop paths (Lockdown end) are timed into the same trace.
            ConditioningControlPanel.Services.Diagnostics.CoreStopTrace.BeginProvider = Platform.StopTrace.Begin;
            // WPF App.xaml.cs:2438: the runtime version and the memory baseline.
            Serilog.Log.Information("Application starting v{Version} | workingSet {WS}MB",
                Platform.LogPipeline.VersionProvider(), Environment.WorkingSet / (1024 * 1024));
            Platform.CrashLog.Install();
            // WPF App.xaml.cs:2395: repair a damaged Windows bundle before opening any window.
            if (OperatingSystem.IsWindows() && !Platform.NativeBundleGuard.VerifyOrRepair()) return 1;
            var audioTrace = new ConditioningControlPanel.Services.Audio.AudioDiagnosticTrace(
                System.IO.Path.Combine(ConditioningControlPanel.CorePaths.UserData, "logs", "audio-diag.log"));
            ConditioningControlPanel.Services.Audio.RecentSounds.Shared.TraceSink = audioTrace.Note;
            ConditioningControlPanel.Services.BugReportService.AudioDiagnosticTailProvider = audioTrace.Tail;
            // The session's hold on the phrase pools (#906); WPF seeds the same three in App.xaml.cs:324.
            ConditioningControlPanel.Services.PhrasePoolCustody.Seed();

            // --smoke runs a headless self-check and exits, so CI can prove the head boots
            // without a display server. Without it the app starts normally.
            if (Array.IndexOf(args, "--smoke") >= 0)
                return HeadlessSmoke.Run();

            // --nav-check drives the shell's tab navigation headlessly and fails if a click
            // would land on a blank page. The render proofs are still frames; this is the one
            // check that exercises a click.
            if (Array.IndexOf(args, "--nav-check") >= 0)
                return NavCheck.Run();

            // --perf-bench <out.json> times startup, every nav tab switch and the working set on the REAL
            // windowing platform and writes JSON (PerfBench.cs). --perf-bench-tabs A,B overrides the tab list.
            var pb = Array.IndexOf(args, "--perf-bench");
            if (pb >= 0)
            {
                if (pb + 1 >= args.Length)
                {
                    Console.Error.WriteLine("usage: --perf-bench <out.json> [--perf-bench-tabs A,B]");
                    return 2;
                }
                var pbt = Array.IndexOf(args, "--perf-bench-tabs");
                return PerfBench.Run(args[pb + 1], pbt >= 0 && pbt + 1 < args.Length ? args[pbt + 1].Split(',') : null);
            }

            // --fx-bench <out.json> [--fx-bench-size WxH] times one CPU-Skia frame of each Home effect,
            // headless (FxBench.cs): the render cost a machine without a GPU pays, with no window shown.
            var fb = Array.IndexOf(args, "--fx-bench");
            if (fb >= 0)
            {
                if (fb + 1 >= args.Length)
                {
                    Console.Error.WriteLine("usage: --fx-bench <out.json> [--fx-bench-size WxH]");
                    return 2;
                }
                var fbs = Array.IndexOf(args, "--fx-bench-size");
                return FxBench.Run(args[fb + 1], fbs >= 0 && fbs + 1 < args.Length ? args[fbs + 1] : null);
            }

            // --click-through <dir> dispatches REAL pointer clicks at real controls and saves a
            // frame per step. The only proof here that can see a button which draws but does not
            // take a click - which is what the nav doors were doing.
            var ct = Array.IndexOf(args, "--click-through");
            if (ct >= 0)
            {
                if (ct + 1 >= args.Length)
                {
                    Console.Error.WriteLine("usage: --click-through <out-dir>");
                    return 2;
                }
                return ClickThrough.Run(args[ct + 1]);
            }

            // --uia-dump <dir> writes the automation tree per view for the WPF behaviour diff (UiaDump.cs).
            var ud = Array.IndexOf(args, "--uia-dump");
            if (ud >= 0)
            {
                if (ud + 1 >= args.Length)
                {
                    Console.Error.WriteLine("usage: --uia-dump <out-dir>");
                    return 2;
                }
                return UiaDump.Run(args[ud + 1]);
            }

            // --render <path> draws the real window offscreen and saves a PNG. Visual proof that
            // survives on a CI runner with no display server.
            var r = Array.IndexOf(args, "--render");
            if (r >= 0 && r + 1 < args.Length)
                return RenderProof.Run(args[r + 1]);

            // --render-view <TypeName> <path> renders ONE ported view by name, e.g.
            //   --render-view AchievementsTabView out.png
            // The name is matched against every Control under the Views namespace (simple name
            // or full name). Until this existed the flag ignored its argument and always drew
            // AppShell, so 20 of the first 21 ported views had never been rendered by anything.
            // --scale N (with --render-view / --render-all): render at N x DPI, e.g. --scale 2.
            var scl = Array.IndexOf(args, "--scale");
            if (scl >= 0 && scl + 1 < args.Length && double.TryParse(args[scl + 1], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var scale) && scale > 0)
                RenderProof.Scale = scale;

            var rv = Array.IndexOf(args, "--render-view");
            if (rv >= 0)
            {
                if (rv + 2 >= args.Length)
                {
                    Console.Error.WriteLine("usage: --render-view <TypeName> <out.png>");
                    return 2;
                }
                return RenderProof.RunView(args[rv + 1], args[rv + 2]);
            }

            // --render-all <dir> renders every view under Views/ to <dir>/<TypeName>.png and
            // fails if any one throws. This is the per-view proof CI uploads.
            var ra = Array.IndexOf(args, "--render-all");
            if (ra >= 0)
            {
                if (ra + 1 >= args.Length)
                {
                    Console.Error.WriteLine("usage: --render-all <dir>");
                    return 2;
                }
                return RenderProof.RunAll(args[ra + 1]);
            }

            // --x11-probe drives the X11 overlay shim against a real window and asks the X
            // server which window owns the pointer. Every way that shim can fail returns
            // success and changes nothing, so only the server's answer proves it works.
            // Run it inside a nested compositor - scripts/x11-overlay-probe.sh does that.
            if (Array.IndexOf(args, "--x11-probe") >= 0)
                return X11OverlayProbe.Run();

            // --tube-shape-probe [holdSeconds]: a real avatar tube beside a stand-in shell; reads the
            // tube's input shape and WM_TRANSIENT_FOR back from the X server (TubeShapeProbe.cs).
            var tsp = Array.IndexOf(args, "--tube-shape-probe");
            if (tsp >= 0)
                return TubeShapeProbe.Run(tsp + 1 < args.Length && int.TryParse(args[tsp + 1], out var hold) ? hold : 0);

            // Private native KWin regression: opens a real fullscreen video surface and watch.
            if (Array.IndexOf(args, "--wave-timer-check") >= 0)
                return OverlayCheck.RunWaveTimer();

            if (Array.IndexOf(args, "--x11-managed-raise-check") >= 0)
                return X11OverlayProbe.RunManagedRaise(direct: Array.IndexOf(args, "--direct-raise-control") >= 0);

            // --overlay-check opens one click-through override-redirect overlay per screen and
            // reads map state, override_redirect, depth, input shape and geometry back from the
            // X server. Non-zero on any mismatch. Safe on a live session (transparent, no input).
            if (Array.IndexOf(args, "--overlay-check") >= 0)
                return OverlayCheck.Run();

            // --tray-probe: prints whether a StatusNotifierWatcher owns its name. --tray-check asks whether it took the item.
            if (Array.IndexOf(args, "--tray-probe") >= 0)
            {
                var present = Views.Windows.MainShellWindow.ProbeTrayHost();
                Console.WriteLine($"tray host present: {present}");
                return present ? 0 : 1;
            }

            // --tray-check: runs the app until the icon has had time to register, then asks the watcher.
            if (Array.IndexOf(args, "--tray-check") >= 0) Views.Windows.MainShellWindow.TrayCheck = true;

            // --notify-check: org.freedesktop.Notifications Notify -> id -> CloseNotification, live.
            if (Array.IndexOf(args, "--notify-check") >= 0)
                return Platform.OsNotifications.CheckAsync().GetAwaiter().GetResult();

            // --portal-check: GlobalShortcuts CreateSession -> Response 0 -> Session.Close, live.
            if (Array.IndexOf(args, "--portal-check") >= 0)
                return Platform.PortalPanicShortcut.CheckAsync().GetAwaiter().GetResult();

            // --panic-check [Key] presses the panic key through XTest against the real app on a temp
            // profile and fails unless one press stops bouncing text and a double press exits.
            var pc = Array.IndexOf(args, "--panic-check");
            if (pc >= 0)
                return PanicCheck.Run(pc + 1 < args.Length ? args[pc + 1] : "Pause");
            // --win-panic-check [Key]: the Windows twin; injects F24 into the WH_KEYBOARD_LL hook (sandbox only).
            var wpc = Array.IndexOf(args, "--win-panic-check");
            if (wpc >= 0)
                return Win32PanicCheck.Run(wpc + 1 < args.Length && !args[wpc + 1].StartsWith("--") ? args[wpc + 1] : "F24");
            // --webview-check [--expect-blocked]: a real WebView2 Home host loads a loopback and an https page (WebViewCheck.cs).
            if (Array.IndexOf(args, "--webview-check") >= 0)
                return WebViewCheck.Run(args);

            // --audio-probe plays a clip through the REAL LibVLC output and ducks/unducks other
            // apps via CoreAudio, printing pactl's view of each step. Run with another stream
            // playing (e.g. a looping pw-play) to see its volume drop and come back.
            if (Array.IndexOf(args, "--audio-probe") >= 0)
                return AudioProbe.Run();
            if (Array.IndexOf(args, "--layers-probe") >= 0)
                return AudioProbe.RunLayers();

            // --speech-check <modelRoot> <pulseSource> <phrase>: one real grammar session through
            // PulseMicSource on the given source (scripts/speech-capture-check.sh feeds a null sink's
            // monitor; never a real mic). Exit 0 = matched, 1 = not matched.
            var sc = Array.IndexOf(args, "--speech-check");
            if (sc >= 0 && sc + 3 >= args.Length)
            {
                Console.Error.WriteLine("usage: --speech-check <modelRoot> <pulseSource> <phrase>");
                return 2;
            }
            if (sc >= 0)
            {
                using var engine = new ConditioningControlPanel.Services.Speech.SpeechEngine(
                    new Platform.PulseMicSource(args[sc + 2]), new[] { args[sc + 1] });
                var heard = engine.RecognizePhraseAsync(args[sc + 3],
                    new ConditioningControlPanel.Services.Speech.RecognizeOptions { Timeout = TimeSpan.FromSeconds(12) })
                    .GetAwaiter().GetResult();
                Console.WriteLine($"speech-check: matched={heard.Matched} heard='{heard.Transcript}' score={heard.Score:0.00} " +
                                  $"loud={heard.LoudEnough} timedOut={heard.TimedOut} unavailable={heard.Unavailable}");
                // Still alive, so a recorder that Stop failed to kill would still be here (no SIGPIPE yet).
                System.Threading.Thread.Sleep(500);
                var src = args[sc + 2];
                var stray = System.IO.Directory.GetDirectories("/proc").Any(d =>
                {
                    try { var c = System.IO.File.ReadAllText(d + "/cmdline"); return c.Contains(src) && (c.StartsWith("parec") || c.StartsWith("pw-record")); }
                    catch { return false; }
                });
                if (stray) { Console.Error.WriteLine("speech-check: recorder still running after the session"); return 3; }
                return heard.Matched ? 0 : 1;
            }

            // --video-check <file> [out.png] plays a video in the real MiniPlayerWindow and fails
            // unless frames change, seek moves, pause freezes and close frees the player.
            var vc = Array.IndexOf(args, "--video-check");
            if (vc >= 0)
            {
                if (vc + 1 >= args.Length)
                {
                    Console.Error.WriteLine("usage: --video-check <file> [out.png]");
                    return 2;
                }
                return VideoCheck.Run(args[vc + 1], vc + 2 < args.Length ? args[vc + 2] : null);
            }

            if (webkitRace)
                return RunWebKitRace();

            // WPF's single-instance gate: a second launch hands its surface (or none) to the running app
            // and exits; the primary routes it (WPF RouteSurfaceHandoff / LauncherHost.OnBareRelaunch).
            // A handoff that arrives before the shell has opened waits for it (Platform/HandoffQueue).
            var handoffs = new Platform.HandoffQueue();
            // The Windows preview beside WPF (CCP.Core PreviewProfile) holds its own mutex and pipe.
            Platform.SingleInstance.Preview = PreviewProfile.IsActive;
            // B258 a: the names follow the folder this run resolved to, so a sandbox value that resolves to the real
            // profile (spelled out, a trailing separator, blank or relative) cannot run a second copy on it.
            using var instance = Platform.SingleInstance.Claim(Platform.SingleInstance.SuffixForProfile(
                    ConditioningControlPanel.CorePaths.UserData, ConditioningControlPanel.CorePaths.UserDataFor(null), PreviewProfile.IsActive),
                handoffs.Enqueue,
                Services.Deeper.DeeperFileOpen.Encode(args) ?? Services.Launcher.LauncherHandoff.Encode(args));
            if (instance is null)
            {
                Serilog.Log.Information("Another instance holds this profile; this launch exits");
                return Views.Windows.MainShellWindow.TrayCheck ? 2 : 0;   // the check proved nothing
            }

            // WPF App.xaml.cs:4069: end protection after initialization, not an intermediate splash frame.
            App.DesktopStartupCompleted = () =>
            {
                instance.EndStartupPhase();
                // WPF App.xaml.cs:2445-2449: "App ready in N ms" at the first idle frame after startup.
                global::Avalonia.Threading.Dispatcher.UIThread.Post(Platform.LogPipeline.LogAppReady,
                    global::Avalonia.Threading.DispatcherPriority.ApplicationIdle);
            };
            App.Handoffs = handoffs;
            // Row C89: a copy running without the instance mutex steps down at the start of its exit (the UI thread is
            // this thread, which owns its mutexes).
            App.DesktopExiting = instance.StepDown;
            var app = BuildAvaloniaApp().AfterPlatformServicesSetup(_ => Platform.CrashLog.RegisterDispatcherLast());
#if DEBUG
            // Keincheck MCP server on http://127.0.0.1:3001, Debug builds only. Kept out of
            // BuildAvaloniaApp so the XAML previewer does not start a second server.
            app = app.UseMcpServer();
#endif
            // SIGTERM/SIGINT/SIGHUP (logout, terminal close, Ctrl+C, systemd, kill) are not handled by Avalonia's X11 backend:
            // shut down through the lifetime instead, so settings flush exactly as on tray Exit.
            using var exitSignals = RegisterExitSignals(OnSigterm);
            // A cold WSLg / on-demand Xwayland first reports a 640x480 placeholder screen; Avalonia would keep it all run.
            Platform.X11ScreenSettle.WaitForRealMonitors();
            App.SplashOnStartup = true;
            Platform.SystemSound.Arm();   // WPF's SystemSounds on Windows: a real launch only, never a test
            Platform.SoftwareRender.Armed = true;   // a CPU-only Skia backend takes WPF's Performance-mode FX tier
            using var linuxPerf = Platform.LinuxPerf.Start();
            app.StartWithClassicDesktopLifetime(args);
            App.StartupFailure?.Throw();   // a failed startup crashes non-zero, as it did before the splash
            return Views.Windows.MainShellWindow.TrayCheck ? Views.Windows.MainShellWindow.TrayCheckExit : 0;
        }

        internal static bool IsValidWebKitRaceLaunchUrl(string? raw, out Uri? launchUri)
        {
            launchUri = null;
            if (string.IsNullOrWhiteSpace(raw) || !Uri.TryCreate(raw, UriKind.Absolute, out var uri)) return false;
            if (uri.Scheme != Uri.UriSchemeHttp || !string.Equals(uri.Host, "127.0.0.1", StringComparison.Ordinal)
                || uri.IsDefaultPort || uri.Port <= 0 || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment)
                || !ConditioningControlPanel.Services.Race.RaceShellProtocol.IsAllowedGamePage(uri.AbsolutePath))
                return false;
            launchUri = uri;
            return true;
        }

        private sealed class WebKitRaceApp : Application
        {
            public override void Initialize()
            {
                RequestedThemeVariant = global::Avalonia.Styling.ThemeVariant.Dark;
                Styles.Add(new global::Avalonia.Themes.Fluent.FluentTheme());
            }
        }

        internal readonly record struct ScreenRect(int X, int Y, int Width, int Height, bool IsPrimary);

        internal static ScreenRect? PickHorizontalScreen(System.Collections.Generic.IReadOnlyList<ScreenRect>? screens)
        {
            if (screens is null || screens.Count == 0) return null;
            foreach (var s in screens)
                if (s.IsPrimary && s.Width >= s.Height) return s;
            ScreenRect? best = null;
            foreach (var s in screens)
            {
                if (s.Width < s.Height) continue;
                if (best is not { } cur
                    || s.Y < cur.Y
                    || (s.Y == cur.Y && (s.X + s.Width) > (cur.X + cur.Width)))
                    best = s;
            }
            if (best is not null) return best;
            foreach (var s in screens)
                if (s.IsPrimary) return s;
            return screens[0];
        }

        internal static (int X, int Y, double Width, double Height) CenterOnScreenRect(
            ScreenRect workArea, double scaling, double desiredWidth = 1280, double desiredHeight = 800)
        {
            double scale = scaling > 0 ? scaling : 1.0;
            int pxW = Math.Min(workArea.Width, Math.Max(320, (int)Math.Round(desiredWidth * scale)));
            int pxH = Math.Min(workArea.Height, Math.Max(240, (int)Math.Round(desiredHeight * scale)));
            int x = workArea.X + Math.Max(0, (workArea.Width - pxW) / 2);
            int y = workArea.Y + Math.Max(0, (workArea.Height - pxH) / 2);
            return (x, y, pxW / scale, pxH / scale);
        }

        internal sealed class WebKitRaceEscapeState
        {
            private bool _held;
            private long _sequence;

            internal bool IsHeld => _held;

            internal long? OnKeyDown()
            {
                if (_held) return null;
                _held = true;
                return ++_sequence;
            }

            internal bool OnKeyUp()
            {
                if (!_held) return false;
                _held = false;
                return true;
            }
        }

        [System.Runtime.InteropServices.UnmanagedFunctionPointer(System.Runtime.InteropServices.CallingConvention.Cdecl)]
        private delegate int GtkKeyReleaseCallback(IntPtr widget, IntPtr ev, IntPtr userData);
        [System.Runtime.InteropServices.DllImport("libgobject-2.0.so.0")]
        private static extern ulong g_signal_connect_data(IntPtr instance, string signal, GtkKeyReleaseCallback handler, IntPtr data, IntPtr destroy, int flags);
        [System.Runtime.InteropServices.DllImport("libgobject-2.0.so.0")]
        private static extern void g_signal_handler_disconnect(IntPtr instance, ulong id);
        [System.Runtime.InteropServices.DllImport("libgobject-2.0.so.0")]
        private static extern IntPtr g_object_ref(IntPtr obj);
        [System.Runtime.InteropServices.DllImport("libgobject-2.0.so.0")]
        private static extern void g_object_unref(IntPtr obj);
        [System.Runtime.InteropServices.DllImport("libgdk-3.so.0")]
        private static extern int gdk_event_get_keyval(IntPtr ev, out uint keyval);

        private static IDisposable? TryAttachGtkEscapeRelease(Views.Controls.WebHost web, Action onRelease)
        {
            if (!OperatingSystem.IsLinux()) return null;
            if (web.NativeView?.TryGetPlatformHandle() is not global::Avalonia.Platform.IGtkWebViewPlatformHandle gtk
                || gtk.WebKitWebView == IntPtr.Zero)
                return null;
            try
            {
                var view = gtk.WebKitWebView;
                g_object_ref(view);
                bool live = true;
                GtkKeyReleaseCallback cb = (_, ev, _) =>
                {
                    if (gdk_event_get_keyval(ev, out var keyval) != 0 && keyval == 0xff1b)
                        global::Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (live) onRelease(); });
                    return 0;
                };
                var id = g_signal_connect_data(view, "key-release-event", cb, IntPtr.Zero, IntPtr.Zero, 0);
                if (id == 0) { g_object_unref(view); return null; }
                return new GtkSignalGuard(() =>
                {
                    live = false;
                    try { g_signal_handler_disconnect(view, id); g_object_unref(view); } catch { }
                    GC.KeepAlive(cb);
                });
            }
            catch { return null; }
        }

        private sealed class GtkSignalGuard(Action dispose) : IDisposable
        {
            private Action? _dispose = dispose;
            public void Dispose() => System.Threading.Interlocked.Exchange(ref _dispose, null)?.Invoke();
        }

        private static int RunWebKitRace()
        {
            var firstLine = Console.In.ReadLine();
            if (string.IsNullOrWhiteSpace(firstLine)) return 2;
            Newtonsoft.Json.Linq.JObject launchFrame;
            try { launchFrame = ConditioningControlPanel.Services.Race.RaceShellProtocol.Parse(firstLine); }
            catch { return 2; }
            if ((string?)launchFrame["type"] != "launch"
                || !IsValidWebKitRaceLaunchUrl((string?)launchFrame["url"], out var launchUri)
                || launchUri == null)
                return 2;

            var lifetime = new global::Avalonia.Controls.ApplicationLifetimes.ClassicDesktopStyleApplicationLifetime
            {
                ShutdownMode = global::Avalonia.Controls.ShutdownMode.OnExplicitShutdown,
            };
            var builder = AppBuilder.Configure<WebKitRaceApp>()
                .UsePlatformDetect()
                .WithInterFont()
                .With(Platform.AppFonts.Options())
                .ConfigureFonts(Platform.AppFonts.Register)
                .LogToTrace()
                .With(new SkiaOptions { MaxGpuResourceSizeBytes = OperatingSystem.IsLinux() ? Platform.RenderBudget.LinuxGpuResourceCacheBytes : Platform.RenderBudget.GpuResourceCacheBytes });
            if (OperatingSystem.IsWindows()) builder = builder.With(Win32Options());
            if (OperatingSystem.IsLinux()) builder = builder.UseX11().With(X11Options(Environment.GetEnvironmentVariable));
            builder.SetupWithLifetime(lifetime);

            var stdoutLock = new object();
            bool closing = false;
            var escapeState = new WebKitRaceEscapeState();
            bool loadedSent = false;
            IDisposable? gtkReleaseGuard = null;

            void Send(object frame)
            {
                if (closing) return;
                try
                {
                    var line = Newtonsoft.Json.JsonConvert.SerializeObject(frame);
                    if (line.Length > ConditioningControlPanel.Services.Race.RaceShellProtocol.MaxLineLength) return;
                    lock (stdoutLock)
                    {
                        if (closing) return;
                        Console.Out.WriteLine(line);
                        Console.Out.Flush();
                    }
                }
                catch { }
            }

            void EmitEscapeDown()
            {
                if (escapeState.OnKeyDown() is { } seq)
                    Send(new { type = ConditioningControlPanel.Services.Race.RaceShellProtocol.Escape, sequence = seq, displayBackend = "x11" });
            }

            void EmitEscapeUp()
            {
                if (escapeState.OnKeyUp())
                    Send(new { type = ConditioningControlPanel.Services.Race.RaceShellProtocol.EscapeUp });
            }

            var web = new Views.Controls.WebHost { InjectCarrier = true, HostedPageMotion = true };
            web.AllowNavigation = u => Views.Games.GameWindow.SameOrigin(u, launchUri);

            var title = launchUri.AbsolutePath switch
            {
                "/dtrh/index.html" => "Down the Rabbit Hole",
                "/backroom/index.html" => "The Back Room",
                "/dressing/room/index.html" => "Dressing Room",
                "/piecebypiece/index.html" => "Piece by Piece",
                "/prizecounter/index.html" => "Prize Counter",
                "/fuzz/index.html" => "Terms & Conditioning",
                _ => "Racing Thoughts",
            };
            var window = new global::Avalonia.Controls.Window
            {
                Title = title,
                Width = 1280,
                Height = 800,
                WindowStartupLocation = global::Avalonia.Controls.WindowStartupLocation.CenterScreen,
                Content = web,
            };

            void CenterOnHorizontalScreen()
            {
                try
                {
                    var all = window.Screens.All;
                    if (all == null || all.Count == 0) return;
                    var primary = window.Screens.Primary;
                    var rects = new System.Collections.Generic.List<ScreenRect>(all.Count);
                    var map = new System.Collections.Generic.Dictionary<ScreenRect, global::Avalonia.Platform.Screen>();
                    foreach (var s in all)
                    {
                        var r = new ScreenRect(s.Bounds.X, s.Bounds.Y, s.Bounds.Width, s.Bounds.Height, ReferenceEquals(s, primary) || s.IsPrimary);
                        rects.Add(r);
                        map[r] = s;
                    }
                    if (PickHorizontalScreen(rects) is { } chosenRect && map.TryGetValue(chosenRect, out var chosen))
                    {
                        var wa = chosen.WorkingArea;
                        var workRect = new ScreenRect(wa.X, wa.Y, wa.Width, wa.Height, chosen.IsPrimary);
                        var (x, y, w, h) = CenterOnScreenRect(workRect, chosen.Scaling, 1280, 800);
                        window.WindowStartupLocation = global::Avalonia.Controls.WindowStartupLocation.Manual;
                        window.Width = w;
                        window.Height = h;
                        window.Position = new PixelPoint(x, y);
                    }
                }
                catch { }
            }

            void Shutdown()
            {
                if (closing) return;
                closing = true;
                System.Threading.Interlocked.Exchange(ref gtkReleaseGuard, null)?.Dispose();
                try { if (window.IsVisible) window.Close(); } catch { }
                try { lifetime.Shutdown(); } catch { }
            }

            web.NavigationCompleted += _ =>
            {
                if (gtkReleaseGuard == null) gtkReleaseGuard = TryAttachGtkEscapeRelease(web, EmitEscapeUp);
                if (loadedSent) return;
                loadedSent = true;
                Send(new { type = ConditioningControlPanel.Services.Race.RaceShellProtocol.Loaded, displayBackend = "x11" });
            };
            web.WebMessage += json =>
            {
                try
                {
                    var obj = Newtonsoft.Json.Linq.JObject.Parse(Views.Games.GameWindow.Unwrap(json));
                    var type = (string?)obj["type"];
                    if (string.IsNullOrEmpty(type) || type.StartsWith("shell-", StringComparison.Ordinal)) return;
                    Send(obj);
                }
                catch { }
            };
            web.NativeKeyFilter = (key, _) => key == global::Avalonia.Input.Key.Escape;
            web.NativeKeyDown += (key, _) =>
            {
                if (key == global::Avalonia.Input.Key.Escape) EmitEscapeDown();
            };
            window.KeyDown += (_, e) =>
            {
                if (e.Key == global::Avalonia.Input.Key.Escape && !e.Handled)
                {
                    e.Handled = true;
                    EmitEscapeDown();
                }
            };
            window.KeyUp += (_, e) =>
            {
                if (e.Key == global::Avalonia.Input.Key.Escape)
                    EmitEscapeUp();
            };
            window.Opened += (_, _) => CenterOnHorizontalScreen();
            window.Activated += (_, _) => Send(new { type = ConditioningControlPanel.Services.Race.RaceShellProtocol.Focus, active = true });
            window.Deactivated += (_, _) =>
            {
                EmitEscapeUp();
                Send(new { type = ConditioningControlPanel.Services.Race.RaceShellProtocol.Focus, active = false });
            };
            web.BrowserProcessUnresponsive += () => Send(new { type = ConditioningControlPanel.Services.Race.RaceShellProtocol.Unresponsive });
            web.BrowserProcessFailed += () => global::Avalonia.Threading.Dispatcher.UIThread.Post(Shutdown);
            window.Closed += (_, _) => Shutdown();

            int raceSignals = 0;
            using var raceExitSignals = RegisterExitSignals(ctx =>
            {
                if (System.Threading.Interlocked.Increment(ref raceSignals) > 1) return;
                ctx.Cancel = true;
                global::Avalonia.Threading.Dispatcher.UIThread.Post(Shutdown);
            });

            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    while (!closing)
                    {
                        var line = await Console.In.ReadLineAsync();
                        if (line is null) break;
                        if (line.Length == 0) continue;
                        var frame = ConditioningControlPanel.Services.Race.RaceShellProtocol.Parse(line);
                        var type = (string?)frame["type"];
                        if (type == "focus")
                        {
                            global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                            {
                                if (closing) return;
                                window.Show();
                                CenterOnHorizontalScreen();
                                window.Activate();
                                web.FocusPage();
                            });
                        }
                        else if (type == ConditioningControlPanel.Services.Race.RaceShellProtocol.Reload)
                        {
                            global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                            {
                                if (!closing) web.Navigate(launchUri);
                            });
                        }
                        else if (type == ConditioningControlPanel.Services.Race.RaceShellProtocol.Fullscreen)
                        {
                            var on = (bool?)frame["on"] == true;
                            global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                            {
                                if (!closing) window.WindowState = on ? global::Avalonia.Controls.WindowState.FullScreen : global::Avalonia.Controls.WindowState.Normal;
                            });
                        }
                        else if (type == "shell-close")
                        {
                            break;
                        }
                        else if (!string.IsNullOrEmpty(type))
                        {
                            global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                            {
                                if (!closing) _ = web.PostJsonAsync(line);
                            });
                        }
                    }
                }
                catch { }
                finally
                {
                    global::Avalonia.Threading.Dispatcher.UIThread.Post(Shutdown);
                }
            });

            CenterOnHorizontalScreen();
            window.Show();
            Send(new { type = ConditioningControlPanel.Services.Race.RaceShellProtocol.Focus, active = window.IsActive });
            web.Navigate(launchUri);
            lifetime.Start(Array.Empty<string>());
            return 0;
        }

        internal static IDisposable RegisterExitSignals(Action<System.Runtime.InteropServices.PosixSignalContext> handler)
        {
            var term = System.Runtime.InteropServices.PosixSignalRegistration.Create(
                System.Runtime.InteropServices.PosixSignal.SIGTERM, handler);
            var sigint = System.Runtime.InteropServices.PosixSignalRegistration.Create(
                System.Runtime.InteropServices.PosixSignal.SIGINT, handler);
            // SIGHUP is unsupported on Windows and throws PlatformNotSupportedException.
            var sighup = !OperatingSystem.IsWindows()
                ? System.Runtime.InteropServices.PosixSignalRegistration.Create(
                    System.Runtime.InteropServices.PosixSignal.SIGHUP, handler)
                : null;
            return new SignalRegistrationGroup(term, sigint, sighup);
        }

        private sealed class SignalRegistrationGroup(params IDisposable?[] registrations) : IDisposable
        {
            public void Dispose()
            {
                foreach (var r in registrations)
                    try { r?.Dispose(); } catch { }
            }
        }

        private static int _sigterms;
        internal static void ResetSigterm() => _sigterms = 0;

        /// <summary>ccp-bugs #1704 / #1982: the first SIGTERM/SIGINT/SIGHUP shuts down through the lifetime;
        /// a second one (that exit is stuck) flushes settings and restores ducks, then lets default termination run.</summary>
        internal static void OnSigterm(System.Runtime.InteropServices.PosixSignalContext ctx)
        {
            if (System.Threading.Interlocked.Increment(ref _sigterms) > 1)
            {
                // Flush settings synchronously before restoring ducks and letting default termination exit.
                try { (App.Settings ?? CoreSettings.Service)?.SaveImmediate(); } catch { }
                // Preview bug 6: the default termination skips the exit that hands other apps their volume
                // back, so put it back first (bounded; this runs on the runtime's signal thread).
                try { Platform.LibVlcAudio.Instance?.RestoreDucksForBackstop(1500); } catch { }
                return;
            }
            ctx.Cancel = true;
            global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                // Gaze round videos stop off the dispatcher before the lifetime ends (#5174).
                if (global::Avalonia.Application.Current?.ApplicationLifetime is global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
                    App.RequestDesktopShutdown(desktop);
            });
        }

        public static AppBuilder BuildAvaloniaApp()
        {
            var builder = AppBuilder.Configure<App>()
                .UsePlatformDetect()      // Win32 on Windows, X11 on Linux (12.1.2 has no Wayland backend)
                .WithInterFont()
                .With(Platform.AppFonts.Options())   // never-empty default, Fredoka, emoji fallback
                .ConfigureFonts(Platform.AppFonts.Register)
                .LogToTrace()
                // Home keeps ~85 MB of tile pictures on the GPU; Avalonia's default 28 MB Skia cache
                // re-uploaded them every frame (Platform/RenderBudget.cs has the trace numbers).
                // On Linux, share GPU VRAM with WebKitGTK sub-processes via the 128 MB Linux cap.
                .With(new SkiaOptions { MaxGpuResourceSizeBytes = OperatingSystem.IsLinux() ? Platform.RenderBudget.LinuxGpuResourceCacheBytes : Platform.RenderBudget.GpuResourceCacheBytes });
            Platform.RenderLoopStormSink.Install();   // a GL failure every render tick: one stack, then a warning a minute
            if (OperatingSystem.IsWindows())
                builder = builder.With(Win32Options());
            // Pinned, not detected: every desktop overlay is an X11 override-redirect window
            // (Platform/X11Overlay.cs), and under a future native Wayland backend those calls would
            // silently no-op. On a Wayland session this runs through XWayland.
            // See docs/avalonia-decisions.html (desktop overlays).
            // WM_CLASS = the app id, so desktops match windows to the .desktop file (StartupWMClass).
            return OperatingSystem.IsLinux()
                ? builder.UseX11().With(X11Options(Environment.GetEnvironmentVariable))
                : builder;
        }

        /// <summary>The X11 options: WM_CLASS, and CCP_X11_RENDERING (glx, egl, software; a comma list in priority
        /// order) as the Linux twin of CCP_WIN32_RENDERING. Unset keeps Avalonia's default (GLX, then software).
        /// software is the way out when the GPU has no video memory left for the overlay windows.</summary>
        internal static X11PlatformOptions X11Options(Func<string, string?> env)
        {
            var o = new X11PlatformOptions { WmClass = AppId };
            var rend = Platform.RenderBudget.ParseModes<global::Avalonia.X11RenderingMode>(
                env("CCP_X11_RENDERING"), s => s switch
                {
                    "glx" => global::Avalonia.X11RenderingMode.Glx,
                    "egl" => global::Avalonia.X11RenderingMode.Egl,
                    "software" => global::Avalonia.X11RenderingMode.Software,
                    _ => null,
                });
            if (rend != null)
            {
                o.RenderingMode = rend;
                Serilog.Log.Information("X11 rendering: {Modes} (CCP_X11_RENDERING)", string.Join(", ", rend));
            }
            return o;
        }

        /// <summary>The Win32 presentation path. Avalonia's defaults (WinUI composition over ANGLE on
        /// the primary adapter) unless CCP_WIN32_COMPOSITION / CCP_WIN32_RENDERING / CCP_GPU_ADAPTER
        /// say otherwise (Platform/RenderBudget.cs); with CCP_GPU_ADAPTER set the adapter list is logged
        /// once, so a log says which GPU drew the frames. With CCP_WIN32_RENDERING unset and only the
        /// Microsoft Basic Render Driver present, rendering is Software (RenderBudget.ChooseRendering).</summary>
        private static global::Avalonia.Win32PlatformOptions Win32Options() => Win32Options(Environment.GetEnvironmentVariable,
            () => OperatingSystem.IsWindows() ? Platform.DxgiAdapters.List() : new System.Collections.Generic.List<Platform.RenderBudget.DxgiAdapter>());

        /// <summary>Win32Options with its environment and adapter list passed in (RenderBudgetTests).</summary>
        internal static global::Avalonia.Win32PlatformOptions Win32Options(Func<string, string?> env,
            Func<System.Collections.Generic.IReadOnlyList<Platform.RenderBudget.DxgiAdapter>> listAdapters)
        {
            var o = new global::Avalonia.Win32PlatformOptions();
            var comp = Platform.RenderBudget.ParseModes<global::Avalonia.Win32CompositionMode>(
                env("CCP_WIN32_COMPOSITION"), s => s switch
                {
                    "winui" => global::Avalonia.Win32CompositionMode.WinUIComposition,
                    "dcomp" => global::Avalonia.Win32CompositionMode.DirectComposition,
                    "swapchain" => global::Avalonia.Win32CompositionMode.LowLatencyDxgiSwapChain,
                    "redirection" => global::Avalonia.Win32CompositionMode.RedirectionSurface,
                    _ => null,
                });
            if (comp != null) o.CompositionMode = comp;
            var rend = Platform.RenderBudget.ParseModes<global::Avalonia.Win32RenderingMode>(
                env("CCP_WIN32_RENDERING"), s => s switch
                {
                    "angle" => global::Avalonia.Win32RenderingMode.AngleEgl,
                    "wgl" => global::Avalonia.Win32RenderingMode.Wgl,
                    "vulkan" => global::Avalonia.Win32RenderingMode.Vulkan,
                    "software" => global::Avalonia.Win32RenderingMode.Software,
                    _ => null,
                });
            // The override wins; else a machine whose only adapter is WARP (no GPU) renders in software,
            // which beats ANGLE on WARP (Platform/RenderBudget.cs). This logs once per app start.
            var dxgi = rend == null ? listAdapters() : Array.Empty<Platform.RenderBudget.DxgiAdapter>();
            var modes = Platform.RenderBudget.ChooseRendering(dxgi, rend);
            if (modes != null) o.RenderingMode = modes;
            if (rend == null)
                Serilog.Log.Information("Win32 rendering: {Mode} (DXGI adapters: {List})", modes == null ? "default" : "software, WARP only",
                    dxgi.Count == 0 ? "none read" : string.Join(" | ", dxgi.Select(a => $"{a.Name} {a.VendorId:x4}:{a.DeviceId:x4} flags {a.Flags}")));
            if (comp != null || rend != null)
                Serilog.Log.Information("Win32 presentation override: composition {C}, rendering {R}",
                    comp == null ? "default" : string.Join(",", comp), rend == null ? "default" : string.Join(",", rend));
            // Only when asked: unset, Avalonia keeps its own adapter choice (index 0 is not proven
            // to be what it picks on every machine).
            if (string.IsNullOrWhiteSpace(env("CCP_GPU_ADAPTER"))) return o;
            o.GraphicsAdapterSelectionCallback = adapters =>
            {
                var names = adapters.Select(a => a.Description).ToList();
                int pick = Platform.RenderBudget.ChooseAdapter(names, env("CCP_GPU_ADAPTER"));
                Serilog.Log.Information("GPU adapters: {List}; rendering on #{Pick} {Name}",
                    string.Join(" | ", names.Select((n, i) => $"#{i} {n}")), pick, names.Count > pick ? names[pick] : "?");
                return pick;
            };
            return o;
        }
    }

    /// <summary>One line per event on stderr: time, level, rendered message, exception.</summary>
    internal sealed class StderrSink : Serilog.Core.ILogEventSink
    {
        public void Emit(Serilog.Events.LogEvent e) =>
            Console.Error.WriteLine($"{e.Timestamp:HH:mm:ss.fff} [{e.Level}] {e.RenderMessage()}{(e.Exception is null ? "" : " " + e.Exception)}");
    }
}
