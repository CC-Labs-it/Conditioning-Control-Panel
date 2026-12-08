using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Platform;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Companion;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Owner 2026-12-08: the new avatar takes the V2 slot, and the tube on this head plays its talking and
/// emotion clips (WPF AvatarTubeWindow.CirceEmotes.cs). The set here is a temp folder named like the
/// real one, filled with Rain's six-second clips from the repo under the new names, because the new
/// clips are not in git.
/// </summary>
public class AvatarTubeEmoteLineTests
{
    private sealed class Step(Action fire, TimeSpan delay) : IDisposable
    {
        public TimeSpan Delay => delay;
        public bool Cancelled;
        public void Fire() { if (!Cancelled) fire(); }
        public void Dispose() => Cancelled = true;
    }

    private static Task WithEnv(Func<SettingsService, string, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current == null) AppBuilder.Configure<ConditioningControlPanel.Avalonia.App>().WithInterFont()
            .With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
            .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var root = Path.Combine(Path.GetTempPath(), "avatar3d-lines-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var service = new SettingsService(Path.Combine(root, "settings.json"));
        service.Current.AvatarGeneration = "v2"; service.Current.AvatarEnabled = true;
        var (savedSettings, savedMod) = (CoreSettings.ServiceProvider, CoreMods.ActiveModIdProvider);
        try { CoreSettings.ServiceProvider = () => service; CoreMods.ActiveModIdProvider = () => "builtin-ccp-default"; await body(service, root); }
        finally
        {
            CoreSettings.ServiceProvider = savedSettings; CoreMods.ActiveModIdProvider = savedMod;
            for (var i = 0; i < 5 && Directory.Exists(root); i++)
                try { Directory.Delete(root, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Threading.Thread.Sleep(100); }
        }
    });

    private static string RepoAssets()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "Assets", "rain_emotes"))) dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? throw new InvalidOperationException("repo root not found"), "Assets");
    }

    /// <summary>A set folder in the new avatar's shape: idle rotation, two talk clips, reactions, a click emote.</summary>
    private static string WriteSet(string root)
    {
        var dir = Path.Combine(root, "avatar3d_emotes"); Directory.CreateDirectory(dir);
        var rain = Path.Combine(RepoAssets(), "rain_emotes");
        foreach (var (name, from) in new[] { ("idle", "idle"), ("sway", "shy_sway"), ("talk_a", "talk_a"), ("talk_b", "talk_b"), ("joy", "joy"), ("giggle", "giggle"), ("greeting", "greeting") })
            File.Copy(Path.Combine(rain, from + ".webp"), Path.Combine(dir, name + ".webp"));
        File.WriteAllText(Path.Combine(dir, "emotes.json"), """
            { "fadeMs": 0, "idleRotation": [ { "clip": "idle", "weight": 6 }, { "clip": "sway", "weight": 2 } ],
              "talking": { "pool": [ "talk_a", "talk_b" ], "maxTalkClips": 3 },
              "expressive": { "pool": [ "giggle" ] }, "clickEmotes": [ "giggle" ],
              "talkStartDelayMs": 1000, "talkLeadOutMs": 500, "minClipMs": 2500,
              "stemPrefix": { "level_up": "joy", "greeting": "greeting" }, "mood": { "proud": "joy" } }
            """);
        File.WriteAllText(Path.Combine(dir, "clip_timing.json"), """
            { "talk_a": { "durationMs": 6000, "speakStartMs": 460, "speakEndMs": 3530 },
              "talk_b": { "durationMs": 6000, "speakStartMs": 410, "speakEndMs": 3860 } }
            """);
        return dir;
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 120 && !done(); i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(25); }
    }

    private const string TenWords = "you did so well today and I am proud of you";

    [Fact]
    public Task GateOffPlaysV1AndNeverTalks() => WithEnv(async (service, root) =>
    {
        var set = WriteSet(root);
        var tube = new AvatarTubeWindow(null) { V2FolderFor = _ => set };
        try
        {
            tube.Show(); await tube.RefreshRainPlayback();
            Assert.Equal("avatar0_emotes", tube.RainFolder);   // a saved "v2" plays V1 while the gate is shut
            Assert.Equal("v2", service.Current.AvatarGeneration);
            tube.PlayEmoteLine("level_up", null, TenWords, null, heldIdle: false);
            Assert.Null(tube.LastEmotePlan); Assert.Null(tube.Emotes);
        }
        finally { tube.Close(); }
    });

    [Fact]
    public Task TheV2SetTalksThenReactsThenReturnsToIdle() => WithEnv(async (service, root) =>
    {
        var set = WriteSet(root);
        long clock = 100_000; var steps = new List<Step>();
        var tube = new AvatarTubeWindow(null) { V2FolderFor = _ => set, RainGateOn = () => true, RainClock = () => clock };
        tube.EmoteLineScheduler = (fire, delay) => { var s = new Step(fire, delay); steps.Add(s); return s; };
        try
        {
            tube.Show(); await tube.RefreshRainPlayback();
            Assert.Equal(set, tube.RainFolder);
            Assert.NotNull(tube.Emotes);
            await Until(() => tube.RainActivePlayer?.IsReady == true);
            Assert.Contains(tube.RainClip, new[] { "idle", "sway" });

            clock += 5_000;   // the idle on screen has had its minimum
            tube.PlayEmoteLine("level_up_7", null, TenWords, null, heldIdle: false);
            var plan = tube.LastEmotePlan!;
            Assert.True(plan.Talks); Assert.Equal(1000, plan.StartDelayMs);
            Assert.Equal(new EmoteStep(plan.Steps[^1].AtMs, "joy", true), plan.Steps[^1]);
            Assert.Equal(TimeSpan.FromMilliseconds(1000), Assert.Single(steps).Delay);

            steps[0].Fire();   // the voice is a second in: the first mouth clip joins
            await Until(() => tube.RainClip == plan.Steps[0].Clip && tube.RainActivePlayer?.IsReady == true);
            Assert.Equal(plan.Steps[0].Clip, tube.RainClip); Assert.True(tube.EmoteTalking);
            Assert.Equal(TimeSpan.FromMilliseconds(plan.Steps[1].AtMs), steps[^1].Delay);

            // A talk clip that ends early holds its last frame for the next step instead of rotating to idle.
            var talking = tube.RainActivePlayer!; var version = tube.RainVersion; long late = talking.FrameStarted + 60_000; talking.Now = () => late; talking.Tick(late);
            Assert.True(talking.IsComplete); Dispatcher.UIThread.RunJobs(); await Task.Delay(100); Dispatcher.UIThread.RunJobs();
            Assert.Equal(version, tube.RainVersion); Assert.Same(talking, tube.RainActivePlayer); Assert.Equal(plan.Steps[0].Clip, tube.RainClip);

            for (int i = 1; i < plan.Steps.Count; i++)
            {
                steps[^1].Fire();
                await Until(() => tube.RainClip == plan.Steps[i].Clip && tube.RainActivePlayer?.IsReady == true);
                Assert.Equal(plan.Steps[i].Clip, tube.RainClip);
            }
            Assert.Equal("joy", tube.RainClip); Assert.False(tube.EmoteTalking);

            var reaction = tube.RainActivePlayer!; late = reaction.FrameStarted + 60_000; reaction.Now = () => late; reaction.Tick(late);
            await Until(() => tube.RainClip != "joy" && tube.RainActivePlayer?.IsReady == true);
            Assert.Contains(tube.RainClip, new[] { "idle", "sway" });   // the reaction played once, idle resumed
        }
        finally { tube.Close(); }
    });

    [Fact]
    public Task SpokenLinesSilentLinesAndClicksDriveTheSet() => WithEnv(async (service, root) =>
    {
        var set = WriteSet(root);
        long clock = 100_000; var steps = new List<Step>();
        var tube = new AvatarTubeWindow(null) { V2FolderFor = _ => set, RainGateOn = () => true, RainClock = () => clock };
        tube.EmoteLineScheduler = (fire, delay) => { var s = new Step(fire, delay); steps.Add(s); return s; };
        tube.SpeechAudioPlayer = (_, _, _, _) => { };
        try
        {
            tube.Show(); await tube.RefreshRainPlayback();
            await Until(() => tube.RainActivePlayer?.IsReady == true);

            // A held silent line (no sound) reacts without moving the mouth, once the clip on screen has its minimum.
            tube.PlayEmoteLine("greeting_morning", null, TenWords, null, heldIdle: true);
            Assert.False(tube.LastEmotePlan!.Talks);
            Assert.Equal(new[] { new EmoteStep(0, "greeting", true) }, tube.LastEmotePlan.Steps);
            Assert.Equal(TimeSpan.FromMilliseconds(2500), steps[^1].Delay);
            var silent = steps[^1];

            // A click interrupts the line (WPF CirceClickEmote).
            Assert.True(tube.RainClickEmote());
            Assert.True(silent.Cancelled); Assert.False(tube.EmoteTalking);

            // The speech path hands the line to the set: the mood picks the reaction.
            clock += 5_000;
            tube.GigglePriority(TenWords, playSound: false, aiGenerated: false, mood: "proud, warm");
            Dispatcher.UIThread.RunJobs();
            Assert.True(tube.LastEmotePlan!.Talks);
            Assert.Equal("joy", tube.LastEmotePlan.Steps[^1].Clip);

            // A new line replaces the last one's pending step; panic cuts the voice and no mouth step survives it.
            var spoken = steps[^1]; Assert.False(spoken.Cancelled);
            tube.PlayEmoteLine(null, null, TenWords, null, heldIdle: false);
            Assert.True(spoken.Cancelled);
            var pending = steps[^1]; Assert.False(pending.Cancelled);
            tube.PanicSilence(); Dispatcher.UIThread.RunJobs();
            Assert.True(pending.Cancelled);
        }
        finally { tube.Close(); }
    });

    /// <summary>Owner 2026-12-08: the new set's clips share one pose, so a change of clip is a straight
    /// cut ("fadeMs": 0). Both layers swap in one turn with the new first frame already up, no transition
    /// is left on them and the old clip stops at once; Gentle Visuals still lengthens it to its own fade.</summary>
    [Fact]
    public Task AZeroFadeIsAStraightCutOnTheTwoLayers() => WithEnv(async (service, root) =>
    {
        var set = WriteSet(root);
        var tube = new AvatarTubeWindow(null) { V2FolderFor = _ => set, RainGateOn = () => true };
        try
        {
            tube.Show(); await tube.RefreshRainPlayback();
            await Until(() => tube.RainActivePlayer?.IsReady == true);
            var a = tube.FindControl<Image>("ImgAvatarAnimated")!; var b = tube.FindControl<Image>("ImgAvatarAnimatedB")!;
            (Image incoming, Image outgoing) Layers(string clip) => Equals(a.Tag, clip) ? (a, b) : (b, a);

            await tube.PlayRainClip("joy");
            var (shown, hidden) = Layers("joy");
            Assert.Equal("joy", shown.Tag); Assert.True(shown.IsVisible);
            Assert.Equal(1, shown.Opacity); Assert.Equal(0, hidden.Opacity);   // no clock has run: the cut is already done
            Assert.NotNull(shown.Source);                                       // her first frame, never an empty layer
            Assert.Null(shown.Transitions); Assert.Null(hidden.Transitions);
            Assert.Null(hidden.Source);                                         // the old clip stopped now, no timer left over
            Assert.False(tube.FindControl<Image>("ImgAvatar")!.IsVisible);      // and the static pose never came back

            await tube.PlayRainClip("giggle");
            (shown, hidden) = Layers("giggle");
            Assert.Equal(1, shown.Opacity); Assert.Equal(0, hidden.Opacity); Assert.Null(hidden.Source);

            service.Current.GentleVisuals = true; service.Current.GentleFadeSeconds = 0.75;
            await tube.PlayRainClip("joy");
            (shown, _) = Layers("joy");
            var fade = Assert.IsType<global::Avalonia.Animation.DoubleTransition>(Assert.Single(shown.Transitions!));
            Assert.Equal(TimeSpan.FromMilliseconds(750), fade.Duration);   // gentle players get their own fade instead of the cut
        }
        finally { tube.Close(); }
    });

    [Fact]
    public Task RainsPackAndDressingRoomStayShutWhileTheV2SetIsNotHers() => WithEnv(async (service, root) =>
    {
        var set = WriteSet(root);
        var hash = new string('f', 64); var packDir = Path.Combine(root, "packs", hash); Directory.CreateDirectory(packDir);
        using (var b = new SKBitmap(1, 2)) { b.SetPixel(0, 0, SKColors.HotPink); b.SetPixel(0, 1, SKColors.DeepPink); using var p = b.Encode(SKEncodedImageFormat.Png, 100); File.WriteAllBytes(Path.Combine(packDir, "idle.strip.png"), p.ToArray()); }
        File.WriteAllText(Path.Combine(packDir, "emotes.json"), "{idleRotation:[{clip:'idle',weight:1}],fadeMs:0}");
        File.WriteAllText(Path.Combine(packDir, "clip_timing.json"), "{}");
        File.WriteAllText(Path.Combine(packDir, "manifest.json"), $"{{rev:1,lookHash:'{hash}',clips:{{idle:{{file:'idle.strip.png',frames:2,fps:10,w:1,h:1}}}}}}");
        service.Current.RainPackHash = hash;
        var tube = new AvatarTubeWindow(null) { V2FolderFor = _ => set, RainGateOn = () => true, RainPackRoot = Path.Combine(root, "packs") };
        try
        {
            tube.Show(); await tube.RefreshRainPlayback();
            Assert.Equal(set, tube.RainFolder);   // her baked look never stands in for another avatar
            tube.UpdateQuickMenuState();
            Assert.False(tube.FindControl<MenuItem>("MenuItemRainWardrobe")!.IsVisible);
            Assert.False(tube.RainHoldsV2Slot());

            tube.V2FolderFor = _ => RainV2Gate.RainFolder; await tube.RefreshRainPlayback();
            Assert.Equal(packDir, tube.RainFolder);
            tube.UpdateQuickMenuState();
            Assert.True(tube.FindControl<MenuItem>("MenuItemRainWardrobe")!.IsVisible);
        }
        finally { tube.Close(); }
    });

    private static byte[] Pixels(global::Avalonia.Media.Imaging.Bitmap bitmap)
    {
        var size = bitmap.PixelSize; var pixels = new byte[size.Width * size.Height * 4];
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
        try { bitmap.CopyPixels(new PixelRect(size), handle.AddrOfPinnedObject(), pixels.Length, size.Width * 4); }
        finally { handle.Free(); }
        return pixels;
    }

    [Fact]
    public Task ThePickerShowsAWebpIdleAndTheV2StillWhileV2Plays() => WithEnv((service, root) =>
    {
        var set1 = Path.Combine(root, "mod", "resources", "emotes", "set1"); Directory.CreateDirectory(set1);
        File.Copy(Path.Combine(RepoAssets(), "rain_emotes", "idle.webp"), Path.Combine(set1, "idle.webp"));
        File.WriteAllText(Path.Combine(set1, "emotes.json"), "{}");
        var mod = new ConditioningControlPanel.Models.ModPackage(new ConditioningControlPanel.Models.ModManifest { Id = "builtin-ccp-default", Name = "Preview" }, Path.Combine(root, "mod"), false);
        var saved = ConditioningControlPanel.Avalonia.Views.Controls.Companion.CompanionPickerCard.V2GateOn;
        try
        {
            var card = new ConditioningControlPanel.Avalonia.Views.Controls.Companion.CompanionPickerCard();
            global::Avalonia.Media.Imaging.Bitmap Picture() => Assert.IsType<global::Avalonia.Media.Imaging.Bitmap>(card.FindControl<Image>("ImgPreview")!.Source);
            card.ShowPreview(mod, global::Avalonia.Media.Colors.HotPink);   // gate shut: the set's own still, a .webp idle
            using (var file = File.OpenRead(Path.Combine(set1, "idle.webp"))) using (var expected = global::Avalonia.Media.Imaging.Bitmap.DecodeToWidth(file, 240))
                Assert.Equal(Pixels(expected), Pixels(Picture()));

            ConditioningControlPanel.Avalonia.Views.Controls.Companion.CompanionPickerCard.V2GateOn = () => true;
            card.ShowPreview(mod, global::Avalonia.Media.Colors.HotPink);
            var embedded = new Uri("avares://CCP.Avalonia/Resources/avatar3d_emotes/idle.webp");
            if (AssetLoader.Exists(embedded))
            {
                using var asset = AssetLoader.Open(embedded); using var expected = global::Avalonia.Media.Imaging.Bitmap.DecodeToWidth(asset, 240);
                Assert.Equal(Pixels(expected), Pixels(Picture()));   // V2 plays: the new avatar's idle
            }
        }
        finally { ConditioningControlPanel.Avalonia.Views.Controls.Companion.CompanionPickerCard.V2GateOn = saved; }
        return Task.CompletedTask;
    });

    [Fact]
    public Task TheRegistryPutsTheNewSetInTheV2Slot() => WithEnv(async (service, root) =>
    {
        foreach (var mod in new[] { "builtin-bambisleep", "builtin-sissyhypno", "builtin-ccp-default" })
            Assert.Equal("avatar3d_emotes", AvatarTubeWindow.EmoteGenerationFolder(mod, "v2"));
        Assert.Null(AvatarTubeWindow.EmoteGenerationFolder("builtin-locked", "v2"));

        var tube = new AvatarTubeWindow(null) { RainGateOn = () => true };
        try
        {
            tube.Show(); await tube.RefreshRainPlayback();
            // The clips are not in git: a checkout without them keeps the static poses, one with them plays the set.
            if (AssetLoader.Exists(new Uri("avares://CCP.Avalonia/Resources/avatar3d_emotes/emotes.json")))
            {
                Assert.Equal("avatar3d_emotes", tube.RainFolder);
                Assert.NotEmpty(tube.Emotes!.TalkPool);
                Assert.All(tube.Emotes.TalkPool.Concat(tube.Emotes.Idle.Select(i => i.Clip)),
                    clip => Assert.True(AssetLoader.Exists(new Uri($"avares://CCP.Avalonia/Resources/avatar3d_emotes/{clip}.webp")), clip));
            }
            else
            {
                Assert.Null(tube.RainFolder);
                Assert.True(tube.FindControl<Image>("ImgAvatar")!.IsVisible);
            }
        }
        finally { tube.Close(); }
    });
}
