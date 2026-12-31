using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

public class AvatarTubeGenerationPillTests
{
    private static readonly Color MutedLilac = Color.FromRgb(0xB8, 0xA9, 0xC6);
    private sealed class Noop : IDisposable { public static readonly Noop Instance = new(); public void Dispose() { } }

    private static Task WithEnv(Func<SettingsService, string, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current == null) AppBuilder.Configure<ConditioningControlPanel.Avalonia.App>().WithInterFont()
            .With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
            .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var root = Path.Combine(Path.GetTempPath(), "rain-pill-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        // A private file: the pill click saves, and that must never reach the shared settings.json.
        var service = new SettingsService(Path.Combine(root, "settings.json"));
        var (savedSettings, savedMod) = (CoreSettings.ServiceProvider, CoreMods.ActiveModIdProvider);
        try { CoreSettings.ServiceProvider = () => service; CoreMods.ActiveModIdProvider = () => "builtin-bambisleep"; await body(service, root); }
        finally { CoreSettings.ServiceProvider = savedSettings; CoreMods.ActiveModIdProvider = savedMod; TryDeleteRoot(root); }
    });

    // Best-effort: on Windows CI a scanner can still hold a pack file written moments ago (sharing violation on emotes.json).
    private static void TryDeleteRoot(string root)
    {
        for (var i = 0; i < 5 && Directory.Exists(root); i++)
        {
            try { Directory.Delete(root, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Threading.Thread.Sleep(100); }
        }
    }

    private static void WritePack(string dir, string hash, bool withGreeting)
    {
        Directory.CreateDirectory(dir);
        static void Strip(string path) { using var b = new SKBitmap(1, 2); b.SetPixel(0, 0, SKColors.HotPink); b.SetPixel(0, 1, SKColors.DeepPink); using var p = b.Encode(SKEncodedImageFormat.Png, 100); File.WriteAllBytes(path, p.ToArray()); }
        Strip(Path.Combine(dir, "idle.strip.png"));
        if (withGreeting) Strip(Path.Combine(dir, "greeting.strip.png"));
        File.WriteAllText(Path.Combine(dir, "emotes.json"), withGreeting ? "{idleRotation:[{clip:'idle',weight:1}],stemPrefix:{greeting:'greeting'},fadeMs:0}" : "{idleRotation:[{clip:'idle',weight:1}],fadeMs:0}");
        File.WriteAllText(Path.Combine(dir, "clip_timing.json"), "{}");
        var clips = withGreeting ? "idle:{file:'idle.strip.png',frames:2,fps:10,w:1,h:1},greeting:{file:'greeting.strip.png',frames:2,fps:10,w:1,h:1}" : "idle:{file:'idle.strip.png',frames:2,fps:10,w:1,h:1}";
        File.WriteAllText(Path.Combine(dir, "manifest.json"), $"{{rev:1,lookHash:'{hash}',clips:{{{clips}}}}}");
    }

    private static PointerPressedEventArgs LeftPress(Control t) => new(t, new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true), t, new Point(5, 5), 0, new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None);
    /// <summary>A left press raised on the pill that lands 5 px into <paramref name="half"/> (one of its two segments).</summary>
    internal static PointerPressedEventArgs PressOn(Control pill, Control half)
    {
        var root = TopLevel.GetTopLevel(half)!;
        var at = half.TranslatePoint(new Point(5, 5), root) ?? throw new InvalidOperationException("the pill is not laid out");
        return new(pill, new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true), root, at, 0, new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None);
    }
    private static TimeSpan? OpacityMs(Control c) => c.Transitions?.OfType<DoubleTransition>().FirstOrDefault(t => t.Property == Visual.OpacityProperty)?.Duration;
    private static double BaseOpacity(Control c) => c.GetBaseValue(Visual.OpacityProperty).Value;

    [Fact]
    public Task GateOffKeepsPillCollapsedAndIgnoresClick() => WithEnv(async (service, _) =>
    {
        var tube = new AvatarTubeWindow(null);
        try
        {
            tube.Show(); await tube.RefreshRainPlayback();
            var pill = Assert.IsType<Border>(tube.FindControl<Border>("BtnAvatarGeneration"));
            Assert.False(pill.IsVisible); Assert.False(pill.IsHitTestVisible); Assert.Equal(0, pill.Opacity);
            tube.FindControl<Grid>("PossessionGlitchLayer")!.IsVisible = true;
            await tube.RefreshRainPlayback(); Assert.False(pill.IsVisible);
            pill.RaiseEvent(LeftPress(pill)); Assert.Equal("v1", service.Current.AvatarGeneration);
            Assert.False(service.Current.AvatarGenerationChosen);   // an ignored press is no pick
        }
        finally { tube.Close(); }
    });

    [Fact]
    public Task PillVisibilityPaintToggleGreetingAndGlitchSlot() => WithEnv(async (service, root) =>
    {
        var hash = new string('c', 64); var packDir = Path.Combine(root, hash); WritePack(packDir, hash, withGreeting: true);
        service.Current.AvatarGeneration = "v1"; service.Current.RainPackHash = hash;
        Action? pendingCollapse = null;
        var tube = new AvatarTubeWindow(null) { RainPackRoot = root, RainGateOn = () => true, V2FolderFor = RainPlaybackTests.RainSlot, GenPillFadeScheduler = (a, _) => { pendingCollapse = a; return Noop.Instance; } };
        try
        {
            tube.Show(); await tube.RefreshRainPlayback();
            var pill = tube.FindControl<Border>("BtnAvatarGeneration")!;
            var (segV1, segV2, txtV1, txtV2) = (tube.FindControl<Border>("PillSegV1")!, tube.FindControl<Border>("PillSegV2")!, tube.FindControl<TextBlock>("PillTxtV1")!, tube.FindControl<TextBlock>("PillTxtV2")!);
            Assert.True(pill.IsVisible); Assert.True(pill.IsHitTestVisible); Assert.Equal(1, BaseOpacity(pill));
            Assert.Equal(TimeSpan.FromMilliseconds(180), OpacityMs(pill)); Assert.Equal(Loc.Get("tube_pill_classic_tip"), ToolTip.GetTip(pill));
            Assert.Equal(("Classic", "3D"), (txtV1.Text, txtV2.Text));   // owner 2026-12-08: never "V1 | V2"
            Assert.DoesNotContain("V2", Loc.Get("tube_pill_classic_tip") + Loc.Get("tube_pill_3d_tip"));
            Assert.NotEqual(segV1.Background, segV2.Background);
            Assert.Equal(MutedLilac, Assert.IsAssignableFrom<ISolidColorBrush>(txtV2.Foreground).Color);
            Assert.NotEqual(MutedLilac, Assert.IsAssignableFrom<ISolidColorBrush>(txtV1.Foreground).Color);

            Assert.False(service.Current.AvatarGenerationChosen);
            var click = PressOn(pill, segV2); pill.RaiseEvent(click);
            Assert.True(click.Handled); Assert.Equal("v2", service.Current.AvatarGeneration); Assert.Equal(packDir, tube.RainFolder);
            Assert.True(service.Current.AvatarGenerationChosen);   // owner 2026-12-10: a pick outlives the one-time 3D default
            Assert.Equal(Loc.Get("tube_pill_3d_tip"), ToolTip.GetTip(pill));
            Assert.Equal(MutedLilac, Assert.IsAssignableFrom<ISolidColorBrush>(txtV1.Foreground).Color);
            Assert.NotEqual(MutedLilac, Assert.IsAssignableFrom<ISolidColorBrush>(txtV2.Foreground).Color);
            for (var i = 0; i < 60 && tube.RainClip != "greeting"; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(25); }
            Assert.Equal("greeting", tube.RainClip);

            pill.RaiseEvent(PressOn(pill, segV1)); Assert.Equal("v1", service.Current.AvatarGeneration); Assert.Equal("avatar0_emotes", tube.RainFolder);
            Assert.Equal(MutedLilac, Assert.IsAssignableFrom<ISolidColorBrush>(txtV2.Foreground).Color);

            tube.FindControl<Grid>("PossessionGlitchLayer")!.IsVisible = true; await tube.RefreshRainPlayback();
            Assert.True(pill.IsVisible); Assert.False(pill.IsHitTestVisible); Assert.Equal(0, BaseOpacity(pill));
            Assert.Equal(TimeSpan.FromMilliseconds(140), OpacityMs(pill));

            service.Current.GentleVisuals = true; tube.ClearGlitchPortrait();
            Assert.True(pill.IsVisible); Assert.True(pill.IsHitTestVisible); Assert.Equal(1, BaseOpacity(pill));
            Assert.True(OpacityMs(pill) >= TimeSpan.FromMilliseconds(300));

            CoreMods.ActiveModIdProvider = () => "builtin-locked"; await tube.RefreshRainPlayback();
            Assert.False(pill.IsHitTestVisible); Assert.Equal(0, BaseOpacity(pill)); Assert.NotNull(pendingCollapse);
            pendingCollapse!(); Assert.False(pill.IsVisible);
        }
        finally { tube.Close(); }
    });

    // ccp-bugs #1933 ("the classic and 3d buttons are inverted"): a press on the half already on switched to the other one.
    [Fact]
    public Task APressPicksTheHalfItLandsOn() => WithEnv(async (service, root) =>
    {
        var hash = new string('f', 64); var packDir = Path.Combine(root, hash); WritePack(packDir, hash, withGreeting: false);
        service.Current.AvatarGeneration = "v2"; service.Current.RainPackHash = hash;
        var tube = new AvatarTubeWindow(null) { RainPackRoot = root, RainGateOn = () => true, V2FolderFor = RainPlaybackTests.RainSlot };
        try
        {
            tube.Show(); await tube.RefreshRainPlayback(); tube.UpdateLayout();
            var (pill, segV1, segV2) = (tube.FindControl<Border>("BtnAvatarGeneration")!, tube.FindControl<Border>("PillSegV1")!, tube.FindControl<Border>("PillSegV2")!);
            Assert.True(pill.IsVisible); Assert.True(segV2.Bounds.X > 0);   // laid out: the 3D half sits right of the Classic half

            pill.RaiseEvent(PressOn(pill, segV2));   // 3D on, press 3D: stays 3D, and no pick is recorded
            Assert.Equal("v2", service.Current.AvatarGeneration); Assert.False(service.Current.AvatarGenerationChosen);
            pill.RaiseEvent(PressOn(pill, segV1));   // press Classic: Classic
            Assert.Equal("v1", service.Current.AvatarGeneration); Assert.True(service.Current.AvatarGenerationChosen);
            pill.RaiseEvent(PressOn(pill, segV1));   // Classic on, press Classic: stays Classic
            Assert.Equal("v1", service.Current.AvatarGeneration);
            pill.RaiseEvent(PressOn(pill, segV2));   // press 3D: 3D
            Assert.Equal("v2", service.Current.AvatarGeneration);
        }
        finally { tube.Close(); }
    });

    [Fact]
    public Task ClickOnSwappedSettingsStillRefreshesTheFolder() => WithEnv(async (_, root) =>
    {
        var hash = new string('e', 64); var packDir = Path.Combine(root, hash); WritePack(packDir, hash, withGreeting: false);
        var tube = new AvatarTubeWindow(null) { RainPackRoot = root, RainGateOn = () => true, V2FolderFor = RainPlaybackTests.RainSlot };
        var saved = CoreSettings.ServiceProvider;
        try
        {
            tube.Show(); await tube.RefreshRainPlayback();
            // Settings replaced after the tube started watching (the old object no longer drives a refresh).
            var swapped = new SettingsService(Path.Combine(root, "swapped.json"));
            swapped.Current.AvatarGeneration = "v1"; swapped.Current.RainPackHash = hash;
            CoreSettings.ServiceProvider = () => swapped;
            var pill = tube.FindControl<Border>("BtnAvatarGeneration")!;
            pill.RaiseEvent(PressOn(pill, tube.FindControl<Border>("PillSegV2")!));
            Assert.Equal("v2", swapped.Current.AvatarGeneration);
            for (var i = 0; i < 60 && tube.RainFolder != packDir; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(25); }
            Assert.Equal(packDir, tube.RainFolder);
        }
        finally { CoreSettings.ServiceProvider = saved; tube.Close(); }
    });

    [Fact]
    public Task RefreshRainLookReResolvesPackAndIsSafeAfterClose() => WithEnv(async (service, root) =>
    {
        var hash = new string('d', 64); var packDir = Path.Combine(root, hash);
        service.Current.AvatarGeneration = "v2"; service.Current.RainPackHash = hash;
        var tube = new AvatarTubeWindow(null) { RainPackRoot = root, RainGateOn = () => true, V2FolderFor = RainPlaybackTests.RainSlot };
        try
        {
            tube.Show(); await tube.RefreshRainPlayback(); Assert.Equal("rain_emotes", tube.RainFolder);
            WritePack(packDir, hash, withGreeting: false);
            tube.RefreshRainLook();
            for (var i = 0; i < 60 && tube.RainFolder != packDir; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(25); }
            Assert.Equal(packDir, tube.RainFolder);
            tube.Close(); tube.RefreshRainLook(); Dispatcher.UIThread.RunJobs(); Assert.Null(tube.RainFolder);
        }
        finally { tube.Close(); }
    });
}
