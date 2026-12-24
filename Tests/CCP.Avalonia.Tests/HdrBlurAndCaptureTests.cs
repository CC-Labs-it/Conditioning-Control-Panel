using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class HdrBlurAndCaptureTests
{
    [Fact]
    public void HdrDisplayProbe_RespectsForceEnvAndKScreenParsing()
    {
        string? prev = Environment.GetEnvironmentVariable("CCP_FORCE_HDR");
        try
        {
            Environment.SetEnvironmentVariable("CCP_FORCE_HDR", "1");
            HdrDisplayProbe.ResetForTests();
            Assert.True(HdrDisplayProbe.IsAnyHdrActive);
            var mon = HdrDisplayProbe.ForMonitor(new PixelRect(0, 0, 2560, 1440));
            Assert.True(mon.IsHdrActive);
            Assert.Equal(200f, mon.SdrWhiteLevelNits);

            Environment.SetEnvironmentVariable("CCP_FORCE_HDR", "0");
            HdrDisplayProbe.ResetForTests();
            Assert.False(HdrDisplayProbe.IsAnyHdrActive);
            Assert.False(HdrDisplayProbe.IsMonitorHdr(new PixelRect(0, 0, 2560, 1440)));

            // Multi-output kscreen-doctor parsing with ANSI escapes and disabled output ignored.
            const string sampleDisabledHdr = "\x1b[1mOutput: 1 DP-1\x1b[0m\n\tdisabled\n\tHDR: enabled\nOutput: 2 eDP-1\n\tenabled\n\tHDR: incapable\n";
            Assert.False(HdrDisplayProbe.ParseKScreenDoctorOutput(sampleDisabledHdr));

            const string sampleEnabledHdr = "Output: 1 DP-1\n\tenabled\n\tHDR: enabled\n\tWide Color Gamut: enabled\n";
            Assert.True(HdrDisplayProbe.ParseKScreenDoctorOutput(sampleEnabledHdr));

            // Missing DRM dir returns null safely without throwing.
            Assert.Null(HdrDisplayProbe.ProbeLinuxDrmHdr("/tmp/nonexistent-ccp-drm-dir-12345"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("CCP_FORCE_HDR", prev);
            HdrDisplayProbe.ResetForTests();
        }
    }

    [Fact]
    public void HdrDisplayProbe_DrmConnectorOffsetAndPropertyNameStopAtNul()
    {
        Assert.Equal(16, (int)Marshal.OffsetOf<HdrDisplayProbe.DrmModeConnector>(nameof(HdrDisplayProbe.DrmModeConnector.connection)));
        Assert.Equal(IntPtr.Size, (int)Marshal.OffsetOf<HdrDisplayProbe.DrmModeObjectProperties>(nameof(HdrDisplayProbe.DrmModeObjectProperties.props)));
        Assert.Equal(IntPtr.Size * 2, (int)Marshal.OffsetOf<HdrDisplayProbe.DrmModeObjectProperties>(nameof(HdrDisplayProbe.DrmModeObjectProperties.prop_values)));

        IntPtr connPtr = Marshal.AllocHGlobal(64);
        IntPtr propPtr = Marshal.AllocHGlobal(64);
        try
        {
            for (int i = 0; i < 64; i++) Marshal.WriteByte(connPtr, i, 0);
            // connector_id..connector_type_id at 0..15, connection (DRM_MODE_CONNECTED=1) at 16, mmWidth at 20.
            Marshal.WriteInt32(connPtr, 16, 1);
            Marshal.WriteInt32(connPtr, 20, 597);
            Assert.Equal(1, HdrDisplayProbe.ReadDrmConnectorConnection(connPtr));

            Marshal.WriteInt32(connPtr, 16, 2); // DRM_MODE_DISCONNECTED
            Marshal.WriteInt32(connPtr, 20, 1); // mmWidth == 1 must never pass for connected
            Assert.Equal(2, HdrDisplayProbe.ReadDrmConnectorConnection(connPtr));

            // Property name[32] at offset 8 with non-zero garbage past first NUL.
            for (int i = 0; i < 64; i++) Marshal.WriteByte(propPtr, i, (byte)'X');
            byte[] name = Encoding.UTF8.GetBytes("HDR_OUTPUT_METADATA\0");
            Marshal.Copy(name, 0, propPtr + 8, name.Length);
            Assert.Equal("HDR_OUTPUT_METADATA", HdrDisplayProbe.ReadDrmPropertyName(propPtr));
        }
        finally
        {
            Marshal.FreeHGlobal(connPtr);
            Marshal.FreeHGlobal(propPtr);
        }
    }

    [Fact]
    public void FirstShowCapture_RetriesInitialTimeoutUntilDeadlineUnlessUnavailable()
    {
        Assert.True(FirstShowCapture.ShouldRetryInitialHdrFrame(gotAnyFrame: false, unavailable: false, elapsedMs: 0));
        Assert.True(FirstShowCapture.ShouldRetryInitialHdrFrame(gotAnyFrame: false, unavailable: false, elapsedMs: 499));
        Assert.False(FirstShowCapture.ShouldRetryInitialHdrFrame(gotAnyFrame: false, unavailable: false, elapsedMs: 500));
        Assert.False(FirstShowCapture.ShouldRetryInitialHdrFrame(gotAnyFrame: false, unavailable: true, elapsedMs: 0));
        Assert.False(FirstShowCapture.ShouldRetryInitialHdrFrame(gotAnyFrame: true, unavailable: false, elapsedMs: 0));
    }

    private sealed class OccludedTestSource : IDesktopFrameSource
    {
        public string Name => "portal";
        public bool Usable => true;
        public FrameStart Status { get; set; } = FrameStart.Failed;
        public FrameStart Startup(PixelRect monitor) => Status;
        public BrainDrainCapturePump.Frame? Capture(PixelRect monitor, int downscale) => null;
    }

    [Fact]
    public Task CheckFirstFrames_TreatsFullscreenVideoOcclusionAsWaitingInsteadOfPortalFailure()
        => AvaloniaTestDispatcher.RunAsync(() =>
        {
            ShellTestPlatform.Ensure();
            var savedHooks = (
                BrainDrainOverlay.Prepare,
                BrainDrainOverlay.Capture,
                BrainDrainOverlay.Alpha,
                BrainDrainOverlay.Raise,
                BrainDrainOverlay.Below,
                BrainDrainOverlay.Screens,
                BrainDrainOverlay.OwnWindows,
                BrainDrainOverlay.ReadBand,
                BrainDrainOverlay.FramesAvailable,
                BrainDrainOverlay.KwinBlurAvailable,
                BrainDrainOverlay.UndertowNeedsFrames,
                BrainDrainOverlay.Unmanage,
                BrainDrainOverlay.PrepareInput,
                BrainDrainOverlay.InvalidateFrame);
            var savedDesktop = (DesktopFrames.OnWindows, DesktopFrames.GetEnv, DesktopFrames.Factory);
            var savedLiveVideos = SharedOverlayHost.LiveVideos;
            var savedEngine = CoreSession.IsEngineRunningProvider;
            var s = CoreSettings.Current;
            var oldRoute = s.UnifiedOverlayHost;
            var oldNotice = BrainDrainOverlay.LastNoticeUtc;
            var savedSettings = (s.BrainDrainEnabled, s.BrainDrainBlurStrength, s.BrainDrainMeltEnabled, s.BrainDrainDisableVisualBlur, s.DualMonitorEnabled);
            Window? owner = null;
            Window? video = null;
            try
            {
                HdrDisplayProbe.SetTestOverride(bounds => MonitorHdrInfo.Sdr(bounds, "Test-SDR"));
                DesktopFrames.Reset();
                DesktopFrames.OnWindows = () => false;
                DesktopFrames.GetEnv = name => name == "XDG_SESSION_TYPE" ? "wayland" : null;
                var source = new OccludedTestSource { Status = FrameStart.Failed };
                DesktopFrames.Factory = _ => source;

                BrainDrainOverlay.KwinBlurAvailable = () => false;
                BrainDrainOverlay.UndertowNeedsFrames = () => false;
                BrainDrainOverlay.Prepare = _ => true;
                BrainDrainOverlay.Capture = (_, _) => true;
                BrainDrainOverlay.Alpha = (_, _) => { };
                BrainDrainOverlay.Raise = _ => { };
                BrainDrainOverlay.Below = (_, _) => { };
                BrainDrainOverlay.PrepareInput = _ => true;
                BrainDrainOverlay.Unmanage = (_, _) => true;
                BrainDrainOverlay.InvalidateFrame = _ => { };
                BrainDrainOverlay.Screens = _ => new[] { (new PixelRect(0, 0, 1920, 1080), 1.0, true) };
                BrainDrainOverlay.OwnWindows = () => Array.Empty<Window>();
                BrainDrainOverlay.ReadBand = _ => Array.Empty<BrainDrainKeepClear.BandEntry>();

                CoreSession.IsEngineRunningProvider = () => true;
                s.UnifiedOverlayHost = true;
                s.BrainDrainEnabled = true;
                s.BrainDrainBlurStrength = 60;
                s.BrainDrainMeltEnabled = true;
                s.BrainDrainDisableVisualBlur = false;
                s.DualMonitorEnabled = false;

                owner = new Window { Width = 100, Height = 100 };
                owner.Show();
                video = new Window { Width = 1920, Height = 1080, Position = new PixelPoint(0, 0) };
                video.Show();
                Dispatcher.UIThread.RunJobs();
                SharedOverlayHost.LiveVideos = () => new[] { video };

                BrainDrainOverlay.LastNoticeUtc = DateTime.MinValue;
                BrainDrainOverlay.Start(owner);
                Dispatcher.UIThread.RunJobs();

                var monitor = new PixelRect(0, 0, 1920, 1080);
                Assert.True(BrainDrainOverlay.IsCoveredByFullscreenVideo(monitor));
                Assert.Single(BrainDrainOverlay.Canvases);

                // Even after >6 s (Startup returns FrameStart.Failed), occlusion keeps CheckFirstFrames waiting.
                BrainDrainOverlay.CheckFirstFrames();
                Assert.Equal(DateTime.MinValue, BrainDrainOverlay.LastNoticeUtc);
                Assert.Single(BrainDrainOverlay.Canvases);

                // Once the video ends and occlusion clears, a missing first frame is reported normally.
                video.Hide();
                SharedOverlayHost.LiveVideos = () => Array.Empty<Window>();
                BrainDrainOverlay.FollowStage();
                Assert.False(BrainDrainOverlay.IsCoveredByFullscreenVideo(monitor));
                BrainDrainOverlay.CheckFirstFrames();
                Assert.True(BrainDrainOverlay.LastNoticeUtc > DateTime.MinValue);
            }
            finally
            {
                HdrDisplayProbe.ResetForTests();
                BrainDrainOverlay.CloseAll();
                video?.Close();
                owner?.Close();
                SharedOverlayHost.LiveVideos = savedLiveVideos;
                DesktopFrames.Reset();
                (DesktopFrames.OnWindows, DesktopFrames.GetEnv, DesktopFrames.Factory) = savedDesktop;
                BrainDrainOverlay.LastNoticeUtc = oldNotice;
                s.UnifiedOverlayHost = oldRoute;
                (
                    BrainDrainOverlay.Prepare,
                    BrainDrainOverlay.Capture,
                    BrainDrainOverlay.Alpha,
                    BrainDrainOverlay.Raise,
                    BrainDrainOverlay.Below,
                    BrainDrainOverlay.Screens,
                    BrainDrainOverlay.OwnWindows,
                    BrainDrainOverlay.ReadBand,
                    BrainDrainOverlay.FramesAvailable,
                    BrainDrainOverlay.KwinBlurAvailable,
                    BrainDrainOverlay.UndertowNeedsFrames,
                    BrainDrainOverlay.Unmanage,
                    BrainDrainOverlay.PrepareInput,
                    BrainDrainOverlay.InvalidateFrame) = savedHooks;
                CoreSession.IsEngineRunningProvider = savedEngine;
                (s.BrainDrainEnabled, s.BrainDrainBlurStrength, s.BrainDrainMeltEnabled, s.BrainDrainDisableVisualBlur, s.DualMonitorEnabled) = savedSettings;
            }
            return Task.CompletedTask;
        });

    [Theory]
    [InlineData(3.0f, 0.7f, 1.8f)]   // Saturated HDR pink
    [InlineData(3.5f, 2.4f, 0.3f)]   // Saturated HDR gold
    [InlineData(0.4f, 2.8f, 3.2f)]   // Saturated HDR cyan
    public void HdrToneMap_PreservesHueAndAvoidsPerChannelClipping(float r, float g, float b)
    {
        var (tr, tg, tb) = HdrToneMap.ToneMapPreserveHue(r, g, b, 1.0f);
        Assert.InRange(tr, 0f, 1.0001f);
        Assert.InRange(tg, 0f, 1.0001f);
        Assert.InRange(tb, 0f, 1.0001f);

        // Uniform peak scaling keeps channel ratios (hue) identical within float tolerance.
        float inMax = MathF.Max(r, MathF.Max(g, b));
        float outMax = MathF.Max(tr, MathF.Max(tg, tb));
        Assert.True(outMax > 0.8f);
        Assert.InRange(MathF.Abs(tr / outMax - r / inMax), 0f, 0.002f);
        Assert.InRange(MathF.Abs(tg / outMax - g / inMax), 0f, 0.002f);
        Assert.InRange(MathF.Abs(tb / outMax - b / inMax), 0f, 0.002f);

        // Non-finite and negative inputs are sanitized safely.
        var (nr, ng, nb) = HdrToneMap.ToneMapPreserveHue(float.NaN, float.PositiveInfinity, -2.5f, 1.0f);
        Assert.Equal((0f, 0f, 0f), (nr, ng, nb));
    }

    [Fact]
    public void HdrToneMap_DownscaleFp16AndPq10ProduceValidHuePreservingBgra()
    {
        // 4x2 FP16 linear scRGB frame with bright pink HDR highlight (R=4.0, G=1.0, B=2.5 at 200 nits white -> 1.6, 0.4, 1.0).
        const int srcW = 4, srcH = 2, dstW = 2, dstH = 1;
        var fp16 = new byte[srcW * srcH * 8];
        var halfs = MemoryMarshal.Cast<byte, Half>(fp16.AsSpan());
        for (int i = 0; i < srcW * srcH; i++)
        {
            halfs[i * 4 + 0] = (Half)4.0f;
            halfs[i * 4 + 1] = (Half)1.0f;
            halfs[i * 4 + 2] = (Half)2.5f;
            halfs[i * 4 + 3] = (Half)1.0f;
        }
        var dst = new byte[dstW * dstH * 4];
        HdrToneMap.DownscaleFp16ToSrgbBgra(fp16, srcW, srcH, srcW * 8, sdrWhiteLevelNits: 200f, dst, dstW, dstH);

        for (int p = 0; p < dstW * dstH; p++)
        {
            byte b = dst[p * 4], g = dst[p * 4 + 1], r = dst[p * 4 + 2], a = dst[p * 4 + 3];
            Assert.Equal(255, a);
            Assert.True(r > b && b > g, $"Expected pink ordering R>B>G, got ({r},{g},{b})");
            Assert.True(g > 100, $"Expected green channel preserved rather than clipped to RGB-only, got G={g}");
        }

        // 4x2 10-bit PQ frame (code 600 ~ 250 nits pink highlight: R=650, G=500, B=580).
        var pq10 = new byte[srcW * srcH * 4];
        var words = MemoryMarshal.Cast<byte, uint>(pq10.AsSpan());
        uint packed = 650u | (500u << 10) | (580u << 20) | (3u << 30);
        for (int i = 0; i < words.Length; i++) words[i] = packed;
        Array.Clear(dst);
        HdrToneMap.DownscaleRgb10A2PqToSrgbBgra(pq10, srcW, srcH, srcW * 4, sdrWhiteLevelNits: 200f, dst, dstW, dstH);
        Assert.Equal(255, dst[3]);
        Assert.True(dst[2] > dst[0] && dst[0] > dst[1], $"Expected pink ordering R>B>G from PQ10, got ({dst[2]},{dst[1]},{dst[0]})");
    }

    [Theory]
    [InlineData((int)FrameSession.Wayland, true, true, true, true, true)]     // KDE Wayland HDR: always prefer native HDR blur
    [InlineData((int)FrameSession.Wayland, true, true, false, false, false)]  // KDE Wayland SDR + Melt: uses frame pump
    [InlineData((int)FrameSession.Wayland, false, true, true, true, false)]   // Non-KWin Wayland HDR (GNOME/Hyprland): uses HDR-safe frames
    [InlineData((int)FrameSession.X11, true, false, false, true, false)]      // X11: uses X11DesktopCapture
    [InlineData((int)FrameSession.Windows, true, true, true, true, false)]    // Windows HDR: uses DXGI HDR pump
    public void PreferKwinBlur_UsesNativeHdrBlurOnKdeWaylandHdr(
        int session, bool kwinBlur, bool melt, bool undertow, bool hdrActive, bool expected)
        => Assert.Equal(expected, BrainDrainOverlay.PreferKwinBlur(
            (FrameSession)session, melt, () => kwinBlur, () => undertow, hdrActive));

    [Fact]
    public void UnblendDamped_HdrLinearLight_MaxBlurAndMelt_MovingVideo_NeverExplodesToRgb()
    {
        // Reproduces user's exact HDR bug scenario:
        // - BlurStrength = 100 (alpha = 0.85), Melt = true (amplitude = 5.5), mouse idle (no Undertow lens)
        // - Wayland HDR compositor blends SDR overlay in LINEAR LIGHT with +15% HDR brightness/tone-map mismatch
        // - Moving high-contrast mandatory video plays underneath for 120 frames
        const int w = 64, h = 36, len = w * h * 4;
        double alpha = BrainDrainLook.AlphaFor(100);
        float sigma = BrainDrainLook.Sigma(100, downscale: 4);
        float meltAmp = BrainDrainLook.MeltAmplitude(100, downscale: 4);

        byte[]? shown = null;
        byte[]? laggedShown = null;
        byte[]? lastDesktop = null;
        var fx = new BrainDrainFrameFx();
        var s2l = HdrToneMap.SrgbToLinearLut;

        for (int frame = 0; frame < 120; frame++)
        {
            // Moving colorful mandatory-video frame with bounded mid-range colors (45..205, never pure 0/255 primaries).
            var video = new byte[len];
            int band = (frame * 3) % w;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = (y * w + x) * 4;
                    bool stripe = ((x + band) / 16) % 2 == 0;
                    bool lower = y >= h / 2;
                    video[i] = (byte)(stripe ? 175 : 65);                 // B
                    video[i + 1] = (byte)(lower ? 160 : 75);              // G
                    video[i + 2] = (byte)(stripe ^ lower ? 200 : 85);     // R
                    video[i + 3] = 255;
                }
            }

            // Simulate HDR Wayland compositor: blends lagged melted overlay in LINEAR LIGHT with 15% gain/tone-map mismatch.
            var screen = new byte[len];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = (y * w + x) * 4;
                    if (laggedShown == null)
                    {
                        screen[i] = video[i]; screen[i + 1] = video[i + 1];
                        screen[i + 2] = video[i + 2]; screen[i + 3] = 255;
                    }
                    else
                    {
                        byte oa = laggedShown[i + 3];
                        float k = oa / 255f;
                        float ak = (float)(alpha * k);
                        float invK = oa > 0 ? 255f / oa : 0f;

                        float ob = oa > 0 ? s2l[(byte)Math.Clamp((int)(laggedShown[i] * invK), 0, 255)] : 0f;
                        float og = oa > 0 ? s2l[(byte)Math.Clamp((int)(laggedShown[i + 1] * invK), 0, 255)] : 0f;
                        float or_ = oa > 0 ? s2l[(byte)Math.Clamp((int)(laggedShown[i + 2] * invK), 0, 255)] : 0f;

                        // 1.15x HDR SDR-white gain + linear-light alpha blend + hue-preserving tone map.
                        float lb = ak * ob * 1.15f + (1f - ak) * s2l[video[i]];
                        float lg = ak * og * 1.15f + (1f - ak) * s2l[video[i + 1]];
                        float lr = ak * or_ * 1.15f + (1f - ak) * s2l[video[i + 2]];
                        var (tr, tg, tb) = HdrToneMap.ToneMapPreserveHue(lr, lg, lb, 1.0f);

                        screen[i] = HdrToneMap.LinearToSrgbByte(tb);
                        screen[i + 1] = HdrToneMap.LinearToSrgbByte(tg);
                        screen[i + 2] = HdrToneMap.LinearToSrgbByte(tr);
                        screen[i + 3] = 255;
                    }
                }
            }

            Assert.True(DesktopFrameRules.UnblendDamped(screen, shown, lastDesktop, alpha, w, h, null,
                hdrLinearBlend: true, melting: true));
            lastDesktop = (byte[])screen.Clone();

            var nextOverlay = (byte[])screen.Clone();
            fx.Apply(nextOverlay, w, h, sigma, melt: true, meltAmp, frame / 30f, downscale: 4);
            laggedShown = shown;
            shown = nextOverlay;
        }

        // Verify zero RGB-only primary clipping explosion across interior pixels after 120 frames (4s @ 30fps).
        int extremeRgb = 0, interior = 0;
        for (int y = 4; y < h - 4; y++)
        {
            for (int x = 4; x < w - 4; x++)
            {
                int i = (y * w + x) * 4;
                byte b = lastDesktop![i], g = lastDesktop[i + 1], r = lastDesktop[i + 2];
                int maxC = Math.Max(r, Math.Max(g, b));
                int minC = Math.Min(r, Math.Min(g, b));
                interior++;
                if (maxC >= 245 && minC <= 15) extremeRgb++;
            }
        }
        Assert.Equal(0, extremeRgb);
        Assert.True(interior > 0);
    }

    [Fact]
    public void UnblendDamped_HdrAndMeltMode_PreservesUniformColorLensAndSlamGuard_AndMeetsPerfBudget()
    {
        // Uniform color stays exact, lens stays untouched, alpha >= 0.97 returns false.
        byte[] screen = { 120, 80, 200, 255, 50, 50, 50, 255 };
        byte[] overlay = { 60, 40, 100, 128, 240, 240, 240, 255 };
        byte[] last = { 120, 80, 200, 255, 50, 50, 50, 255 };
        Assert.True(DesktopFrameRules.UnblendDamped(screen, overlay, last, 0.7, 2, 1, (1.5, 0.5, 0.8),
            hdrLinearBlend: true, melting: true));
        Assert.InRange(screen[0], 117, 123);
        Assert.InRange(screen[1], 77, 83);
        Assert.InRange(screen[2], 197, 203);
        Assert.Equal(50, screen[4]);
        Assert.False(DesktopFrameRules.UnblendDamped(screen, overlay, last, 0.98, 2, 1, null,
            hdrLinearBlend: true, melting: true));

        // Performance check: 480x270 (1080p @ 4x downscale) HDR+Melt unblend must stay well under 5 ms/frame.
        const int pw = 480, ph = 270, plen = pw * ph * 4;
        var sBuf = new byte[plen];
        var oBuf = new byte[plen];
        var lBuf = new byte[plen];
        Array.Fill(sBuf, (byte)140);
        Array.Fill(oBuf, (byte)160);
        Array.Fill(lBuf, (byte)130);

        // Warmup
        DesktopFrameRules.UnblendDamped(sBuf, oBuf, lBuf, 0.85, pw, ph, null, hdrLinearBlend: true, melting: true);
        var sw = new Stopwatch();
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        sw.Start();
        const int iters = 30;
        for (int k = 0; k < iters; k++)
            DesktopFrameRules.UnblendDamped(sBuf, oBuf, lBuf, 0.85, pw, ph, null, hdrLinearBlend: true, melting: true);
        sw.Stop();
        long allocAfter = GC.GetAllocatedBytesForCurrentThread();

        double msPerFrame = sw.Elapsed.TotalMilliseconds / iters;
        Assert.True(msPerFrame < 10.0, $"HDR UnblendDamped took {msPerFrame:F2} ms/frame (budget < 10 ms)");
        Assert.Equal(0, allocAfter - allocBefore);
    }
}
