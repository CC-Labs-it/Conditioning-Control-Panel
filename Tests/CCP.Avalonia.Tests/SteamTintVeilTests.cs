using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services.Super;
using ConditioningControlPanel.SuperCore;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit d5 A1 and A6: the flat pink tint under Super Steam, against WPF 7.4.5. WPF moves the tint aside behind
/// a veil only while <c>SuperAccess.ReplacesBase(Creep)</c> holds (Super only, a real unlock, never a weekly try) and
/// nothing else holds the tint (a timed pop, a voice or session hold), on the compositor only (OverlayService.cs:286-306,
/// 1409, 254); the veil fades over <c>SuperStepAside.FadeSeconds</c> (0.45 s, x2 at Reduced, 0.12 s at Off) and the fog
/// draws over the tint. A Gentle fade-in fades the whole fog layer, words included (CompositorEngine.cs:516-522).</summary>
public sealed class SteamTintVeilTests
{
    private static global::Avalonia.Platform.Screen Screen()
    {
        var s = (global::Avalonia.Platform.Screen)Activator.CreateInstance(typeof(global::Avalonia.Platform.PlatformScreen),
            new object[] { new global::Avalonia.Platform.PlatformHandle(new IntPtr(1), "headless-test") })!;
        typeof(global::Avalonia.Platform.Screen).GetProperty("Scaling")!.SetValue(s, 1.0);
        typeof(global::Avalonia.Platform.Screen).GetProperty("Bounds")!.SetValue(s, new PixelRect(0, 0, 800, 600));
        typeof(global::Avalonia.Platform.Screen).GetProperty("WorkingArea")!.SetValue(s, new PixelRect(0, 0, 800, 600));
        typeof(global::Avalonia.Platform.Screen).GetProperty("IsPrimary")!.SetValue(s, true);
        return s;
    }

    /// <summary>A premium profile with Steam on "Super only", the pink filter on one 800x600 monitor.</summary>
    private static Task With(Action<ConditioningControlPanel.Models.AppSettings, Window> body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var provider = CoreSettings.ServiceProvider;
        var settings = new ConditioningControlPanel.Services.SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var s = settings.Current;
        var look = (s.PinkFilterEnabled, s.PinkFilterOpacity, s.GentleVisuals, s.MotionLevel, s.UnifiedOverlayHost, s.SuperModes);
        SteamOverlay.Seed();
        var saved = (PinkFilterOverlay.SkipPlatformChecksForTests, ScreenList.QueryOverride, PinkFilterOverlay.PulseHold,
            CoreEntitlement.HasPremiumProvider, SuperAccess.TryingProvider, SuperStageHost.CursorProvider, SuperStageHost.ClickProvider);
        var all = Environment.GetEnvironmentVariable("CCP_SUPER_ALL");
        var host = new Window();
        try
        {
            Environment.SetEnvironmentVariable("CCP_SUPER_ALL", null);   // the gate as shipped
            PinkFilterOverlay.Stop();
            SuperStageHost.Stop();
            PinkFilterOverlay.SkipPlatformChecksForTests = true;
            PinkFilterOverlay.PulseHold = true;
            ScreenList.QueryOverride = _ => new[] { Screen() };
            CoreEntitlement.HasPremiumProvider = () => true;
            SuperAccess.TryingProvider = () => null;
            SuperStageHost.CursorProvider = () => (400, 300);   // never the desk's real mouse
            SuperStageHost.ClickProvider = () => (false, false);
            s.PinkFilterEnabled = true;
            s.PinkFilterOpacity = 40;
            s.GentleVisuals = false;
            s.MotionLevel = ConditioningControlPanel.Models.MotionLevel.Full;
            s.UnifiedOverlayHost = true;
            s.SuperModes = SuperModeRule.With(s.SuperModes, SuperEffect.Creep, SuperMode.SuperOnly);
            host.Show();
            body(s, host);
        }
        finally
        {
            SuperStageHost.Stop();
            PinkFilterOverlay.Stop();
            // A test profile's switches never outlive it (the next fresh profile must see the stock renderer and motion).
            (s.PinkFilterEnabled, s.PinkFilterOpacity, s.GentleVisuals, s.MotionLevel, s.UnifiedOverlayHost, s.SuperModes) = look;
            (PinkFilterOverlay.SkipPlatformChecksForTests, ScreenList.QueryOverride, PinkFilterOverlay.PulseHold,
                CoreEntitlement.HasPremiumProvider, SuperAccess.TryingProvider, SuperStageHost.CursorProvider, SuperStageHost.ClickProvider) = saved;
            Environment.SetEnvironmentVariable("CCP_SUPER_ALL", all);
            host.Close();
            CoreSettings.ServiceProvider = provider;
            settings.SealForReset();
        }
        return Task.CompletedTask;
    });

    private static byte TintAlpha(TintOverlayWindow w) => ((ISolidColorBrush)w.Flat.Background!).Color.A;

    private static void Settle()
    {
        for (int i = 0; i < 200 && !PinkFilterOverlay.VeilSettled; i++) PinkFilterOverlay.StepVeil(1 / 60.0);
    }

    [Fact]
    public Task SuperOnlySnapsTheTintAsideOnAFreshShowAndFadesItBackOverTheFadeTime() => With((s, host) =>
    {
        PinkFilterOverlay.Refresh(host);
        var tint = Assert.Single(PinkFilterOverlay.Shown);
        SuperStageHost.Sync();
        Assert.True(SteamOverlay.On);
        Assert.True(SuperAccess.ReplacesBase(SuperEffect.Creep));
        // WPF GetPinkLayer :254: a first show under Super only starts hidden, nothing to fade from.
        Assert.Equal(0, PinkFilterOverlay.Veil);
        Assert.Equal(0, TintAlpha(tint));
        // The fog draws OVER the flat tint, never in its place (WPF: the tint layer and SteamLayer are two layers).
        Assert.NotNull(tint.Steam);
        Assert.Contains(tint.Flat, ((Panel)tint.Content!).Children);

        // The star off: the fog goes and the tint comes back behind its veil over 0.45 s at Full motion, not at once
        // (WPF OnSuperChanged -> PushStepAside -> PinkTintLayer.SetStepAside(false)).
        s.SuperModes = SuperModeRule.With(s.SuperModes, SuperEffect.Creep, SuperMode.Classic);
        SuperStageHost.Sync();
        Assert.False(SteamOverlay.On);
        Assert.Null(tint.Steam);
        Assert.Equal(0, PinkFilterOverlay.Veil);
        PinkFilterOverlay.StepVeil(0.2);
        Assert.InRange(PinkFilterOverlay.Veil, 0.3, 0.6);
        Assert.InRange(TintAlpha(tint), 1, (int)(0.4 * 255) - 1);
        PinkFilterOverlay.StepVeil(0.3);
        Assert.Equal(1, PinkFilterOverlay.Veil);
        Assert.Equal((byte)(0.4 * 255), TintAlpha(tint));

        // The star on again at Reduced motion: the tint steps aside over twice as long (0.9 s).
        s.MotionLevel = ConditioningControlPanel.Models.MotionLevel.Reduced;
        s.SuperModes = SuperModeRule.With(s.SuperModes, SuperEffect.Creep, SuperMode.SuperOnly);
        SuperStageHost.Sync();
        Assert.True(SteamOverlay.On);
        Assert.Equal(1, PinkFilterOverlay.Veil);
        PinkFilterOverlay.StepVeil(0.45);
        Assert.InRange(PinkFilterOverlay.Veil, 0.4, 0.6);
        PinkFilterOverlay.StepVeil(0.5);
        Assert.Equal(0, PinkFilterOverlay.Veil);
    });

    /// <summary>Z11-R 2: the fog wears the colour the tint was last told to show (WPF SteamLayer.cs:118 reads
    /// PinkTintLayer.LastLook, set only by PinkTintLayer.Set), never the filter setting read fresh on its own tick.</summary>
    [Fact]
    public Task TheFogWearsTheLastShownTintColourNotTheSetting() => With((s, host) =>
    {
        var readLook = typeof(SteamOverlay).GetMethod("ReadLook",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        s.PinkFilterColor = "#102030";
        PinkFilterOverlay.Refresh(host);
        SuperStageHost.Sync();
        Assert.True(SteamOverlay.On);
        readLook.Invoke(null, null);
        Assert.Equal(((byte)0x10, (byte)0x20, (byte)0x30), (SteamOverlay.Look.R, SteamOverlay.Look.G, SteamOverlay.Look.B));

        // The setting moves; until the tint is told, the fog keeps the shown colour.
        s.PinkFilterColor = "#405060";
        readLook.Invoke(null, null);
        Assert.Equal(((byte)0x10, (byte)0x20, (byte)0x30), (SteamOverlay.Look.R, SteamOverlay.Look.G, SteamOverlay.Look.B));

        // A tint painted in another colour (a mod, a remote command) is the fog's colour on the next tick.
        PinkFilterOverlay.Paint(Assert.Single(PinkFilterOverlay.Shown), 0x40, 0x50, 0x60, 0.4);
        readLook.Invoke(null, null);
        Assert.Equal(((byte)0x40, (byte)0x50, (byte)0x60), (SteamOverlay.Look.R, SteamOverlay.Look.G, SteamOverlay.Look.B));
    });

    [Fact]
    public Task AWeeklyTryAndAVoiceHoldKeepTheTint() => With((s, host) =>
    {
        SuperAccess.TryingProvider = () => SuperEffect.Creep;   // a try is never a real unlock
        PinkFilterOverlay.Refresh(host);
        var tint = Assert.Single(PinkFilterOverlay.Shown);
        SuperStageHost.Sync();
        Assert.True(SteamOverlay.On);
        Assert.Equal(1, PinkFilterOverlay.Veil);
        Assert.True(TintAlpha(tint) > 0);

        SuperAccess.TryingProvider = () => null;
        PinkFilterOverlay.PushStepAside();
        Settle();
        Assert.Equal(0, PinkFilterOverlay.Veil);

        // A voice "go pink" holds the tint: it comes back even under Super only (WPF ApplyPinkOpacityDirect :1409).
        PinkFilterOverlay.SetVoiceHold(host, true);
        Settle();
        Assert.Equal(1, PinkFilterOverlay.Veil);
        Assert.True(TintAlpha(Assert.Single(PinkFilterOverlay.Shown)) > 0);
        PinkFilterOverlay.SetVoiceHold(host, false);
    });

    [Fact]
    public Task WithTheUnifiedRendererOffTheTintNeverStepsAside() => With((s, host) =>
    {
        s.UnifiedOverlayHost = false;   // WPF: only the compositor layers step aside; the legacy windows keep drawing
        PinkFilterOverlay.Refresh(host);
        var tint = Assert.Single(PinkFilterOverlay.Shown);
        PinkFilterOverlay.PushStepAside();
        Settle();
        Assert.Equal(1, PinkFilterOverlay.Veil);
        Assert.Equal((byte)(0.4 * 255), TintAlpha(tint));
    });

    /// <summary>A6: under Gentle visuals the whole fog layer rises, words and all, through one alpha layer
    /// (WPF CompositorEngine.cs:516-522 with SteamLayer.GentleFades): every pixel at half the fade is half the pixel at
    /// full, so no word ever stands at full strength over a faint fog.</summary>
    [Fact]
    public void TheGentleFadeInFadesTheWholeLayerWordsIncluded() => AvaloniaTestDispatcher.Run(() =>
    {
        var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        var tProp = typeof(SteamOverlay).GetProperty("T", flags)!;
        var poolProp = typeof(SteamOverlay).GetProperty("Pool", flags)!;
        var showProp = typeof(SteamOverlay).GetProperty("ShowAlpha", flags)!;
        var (t0, pool0, show0) = (tProp.GetValue(null), poolProp.GetValue(null), showProp.GetValue(null));
        try
        {
            SteamOverlay.Seed();
            poolProp.SetValue(null, new[] { "deeper" });
            SuperStageHost.Stage.SteamOn = true;
            var fog = new SteamCanvas();
            using var surface = SKSurface.Create(new SKImageInfo(1280, 720, SKColorType.Bgra8888, SKAlphaType.Premul));
            var field = SuperStageHost.Stage.Field(new System.Drawing.Rectangle(0, 0, 1280, 720).ToString(), 0, 0, 1280, 720);
            Array.Fill(field.Mem, 1f);
            Array.Fill(field.Fog, 1f);
            fog.Draw(surface.Canvas);
            // Run until a word stands fully out in the fog.
            double t = (double)tProp.GetValue(null)!;
            bool out_ = false;
            for (int i = 0; i < 400 && !out_; i++)
            {
                t += 0.1;
                tProp.SetValue(null, t);
                fog.Draw(surface.Canvas);
                foreach (var w in fog.Words.Slots) if (w.Phase == SteamWordPhase.Out) out_ = true;
            }
            Assert.True(out_, "a word stands in the fog");

            SKBitmap Shot(double alpha)
            {
                showProp.SetValue(null, alpha);
                surface.Canvas.Clear(SKColors.Transparent);
                fog.Draw(surface.Canvas);
                using var img = surface.Snapshot();
                return SKBitmap.FromImage(img);
            }
            using var full = Shot(1);
            using var half = Shot(0.5);
            int checkedPx = 0, words = 0;
            byte fogA = full.GetPixel(4, 4).Alpha;
            for (int y = 0; y < 720; y += 3)
                for (int x = 0; x < 1280; x += 3)
                {
                    var f = full.GetPixel(x, y); var h = half.GetPixel(x, y);
                    if (f.Alpha == 0) continue;
                    checkedPx++;
                    if (Math.Abs(f.Alpha - fogA) > 20) words++;
                    Assert.InRange(h.Alpha, f.Alpha * 0.5 - 3, f.Alpha * 0.5 + 3);
                }
            Assert.True(checkedPx > 1000);
            Assert.True(words > 0, "the word's pixels differ from the plain fog, so they were checked too");
        }
        finally
        {
            SuperStageHost.Stop();
            tProp.SetValue(null, t0);
            poolProp.SetValue(null, pool0);
            showProp.SetValue(null, show0);
        }
    });

    /// <summary>Audit d5 A5 (pool rest): WPF steps the Super stage on every engine frame (SteamLayer and WhirlpoolLayer
    /// Update, CompositorEngine.cs:248) and the stage smooths the cursor speed 0.3 a step (SuperStageHost.cs:137), so
    /// resting reads at the frame rate. Here a frame clock on the fog's own window steps it while Steam is up and goes
    /// with it; with no frames coming (this headless window) the 30 fps ticks keep stepping.</summary>
    [Fact]
    public Task TheStageStepsOnTheFogWindowsFramesWhileSteamIsUp() => With((s, host) =>
    {
        s.SuperModes = SuperModeRule.With(s.SuperModes, SuperEffect.Vortex, SuperMode.Classic);   // no pool: Steam alone holds the clock
        PinkFilterOverlay.Refresh(host);
        Assert.Single(PinkFilterOverlay.Shown);
        SuperStageHost.Sync();
        Assert.True(SteamOverlay.On);
        Assert.True(SteamOverlay.StageClockArmed);
        SuperStageHost.SteamSurface(false);
        Assert.False(SteamOverlay.On);
        Assert.False(SteamOverlay.StageClockArmed);
    });

    // ---- stills (CCP_TEST_EVIDENCE_DIR only): the real tint window's pixels over a real Scrolller picture ----

    private static readonly string? Evidence = Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR");
    private static readonly string? Picture = Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_PICTURE");

    /// <summary>The desktop under the overlay: the evidence picture, cover-scaled to the monitor.</summary>
    internal static SKBitmap Desktop(int w, int h)
    {
        var bmp = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var c = new SKCanvas(bmp);
        c.Clear(new SKColor(60, 70, 90));
        if (Picture is { Length: > 0 } path && System.IO.File.Exists(path) && SKBitmap.Decode(path) is { } pic)
            using (pic)
            {
                float k = Math.Max(w / (float)pic.Width, h / (float)pic.Height);
                float dw = pic.Width * k, dh = pic.Height * k;
                using var paint = new SKPaint { FilterQuality = SKFilterQuality.High };
                c.DrawBitmap(pic, new SKRect((w - dw) / 2, (h - dh) / 2, (w + dw) / 2, (h + dh) / 2), paint);
            }
        return bmp;
    }

    private static void SaveOver(Control root, string name)
    {
        var size = new PixelSize(800, 600);
        using var rtb = new global::Avalonia.Media.Imaging.RenderTargetBitmap(size);
        rtb.Render(root);
        using var ms = new System.IO.MemoryStream();
        rtb.Save(ms);
        ms.Position = 0;
        using var over = SKBitmap.Decode(ms);
        using var desk = Desktop(800, 600);
        using (var c = new SKCanvas(desk)) c.DrawBitmap(over, 0, 0);
        System.IO.Directory.CreateDirectory(Evidence!);
        using var img = SKImage.FromBitmap(desk);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        System.IO.File.WriteAllBytes(System.IO.Path.Combine(Evidence!, name), data.ToArray());
    }

    [Fact]
    public Task StillsOfTheTintBehindItsVeilUnderTheFog() => With((s, host) =>
    {
        if (Evidence is not { Length: > 0 }) return;
        var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        var poolProp = typeof(SteamOverlay).GetProperty("Pool", flags)!;
        var pool0 = poolProp.GetValue(null);
        try
        {
            s.SuperModes = SuperModeRule.With(s.SuperModes, SuperEffect.Vortex, SuperMode.Classic);
            PinkFilterOverlay.Refresh(host);
            var tint = Assert.Single(PinkFilterOverlay.Shown);
            SuperStageHost.Sync();
            Assert.True(SteamOverlay.On);
            // A fog with one wiped hole where the cursor rested.
            var field = SuperStageHost.Stage.Field(new System.Drawing.Rectangle(0, 0, 800, 600).ToString(), 0, 0, 800, 600);
            for (int y = 0; y < field.H; y++)
                for (int x = 0; x < field.W; x++)
                {
                    double dx = (x + 0.5) / field.W * 800 - 400, dy = (y + 0.5) / field.H * 600 - 300;
                    field.Fog[y * field.W + x] = Math.Sqrt(dx * dx + dy * dy) < 130 ? 0f : 1f;
                }
            tint.Steam!.PublishFromUiTick();   // the fog's next tick hands the filled field to the canvas
            var root = (Control)tint.Content!;
            root.Measure(new Size(800, 600)); root.Arrange(new Rect(0, 0, 800, 600));
            SaveOver(root, "z11-a1-veil-0-tint-aside-fog-only.png");
            PinkFilterOverlay.SetVoiceHold(host, true);   // a voice hold brings the tint back behind its veil
            tint = Assert.Single(PinkFilterOverlay.Shown);
            root = (Control)tint.Content!;
            root.Measure(new Size(800, 600)); root.Arrange(new Rect(0, 0, 800, 600));
            tint.Steam!.PublishFromUiTick();
            PinkFilterOverlay.StepVeil(0.225);
            SaveOver(root, "z11-a1-veil-half-tint-fading-in-under-fog.png");
            PinkFilterOverlay.StepVeil(0.3);
            SaveOver(root, "z11-a1-veil-1-tint-and-fog.png");
            PinkFilterOverlay.SetVoiceHold(host, false);
        }
        finally { poolProp.SetValue(null, pool0); }
    });

    [Fact]
    public void StillsOfTheGentleFadeOfTheWholeFogLayer() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Evidence is not { Length: > 0 }) return;
        var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        var tProp = typeof(SteamOverlay).GetProperty("T", flags)!;
        var poolProp = typeof(SteamOverlay).GetProperty("Pool", flags)!;
        var showProp = typeof(SteamOverlay).GetProperty("ShowAlpha", flags)!;
        var (t0, pool0, show0) = (tProp.GetValue(null), poolProp.GetValue(null), showProp.GetValue(null));
        try
        {
            SteamOverlay.Seed();
            poolProp.SetValue(null, new[] { "deeper", "relax", "let go" });
            var lookProp = typeof(SteamOverlay).GetProperty("Look", flags)!;
            var look0 = lookProp.GetValue(null);
            lookProp.SetValue(null, ((byte)255, (byte)105, (byte)180, 0.4));   // the stock filter's colour at 40 %
            SuperStageHost.Stage.SteamOn = true;
            var fog = new SteamCanvas(new PixelRect(0, 0, 800, 600), 1);
            using var surface = SKSurface.Create(new SKImageInfo(800, 600, SKColorType.Bgra8888, SKAlphaType.Premul));
            var field = SuperStageHost.Stage.Field(new System.Drawing.Rectangle(0, 0, 800, 600).ToString(), 0, 0, 800, 600);
            Array.Fill(field.Mem, 1f);
            Array.Fill(field.Fog, 1f);
            double t = (double)tProp.GetValue(null)!;
            int outs = 0;
            for (int i = 0; i < 600 && outs < 2; i++)
            {
                t += 0.1; tProp.SetValue(null, t);
                fog.Draw(surface.Canvas);
                outs = 0;
                foreach (var w in fog.Words.Slots) if (w.Phase == SteamWordPhase.Out) outs++;
            }
            // A wiped hole, so the picture shows through the fog where the words are not.
            for (int y = 0; y < field.H; y++)
                for (int x = 0; x < field.W; x++)
                {
                    double dx = (x + 0.5) / field.W * 800 - 400, dy = (y + 0.5) / field.H * 600 - 300;
                    if (Math.Sqrt(dx * dx + dy * dy) < 130) field.Fog[y * field.W + x] = 0f;
                }
            fog.Draw(surface.Canvas);
            foreach (var (alpha, name) in new[] { (1.0, "z11-a6-gentle-fade-1-full.png"), (0.5, "z11-a6-gentle-fade-0.5-half.png"), (0.2, "z11-a6-gentle-fade-0.2.png") })
            {
                showProp.SetValue(null, alpha);
                using var desk = Desktop(800, 600);
                using (var c = new SKCanvas(desk)) fog.Draw(c);
                System.IO.Directory.CreateDirectory(Evidence!);
                using var img = SKImage.FromBitmap(desk);
                using var data = img.Encode(SKEncodedImageFormat.Png, 100);
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(Evidence!, name), data.ToArray());
            }
            lookProp.SetValue(null, look0);
        }
        finally
        {
            SuperStageHost.Stop();
            tProp.SetValue(null, t0);
            poolProp.SetValue(null, pool0);
            showProp.SetValue(null, show0);
        }
    });
}
