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
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Companion;
using ConditioningControlPanel.Services.Safety;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Owner 2026-12-08: the new avatar takes the V2 slot, and the tube on this head plays its talking and
/// emotion clips (WPF AvatarTubeWindow.CirceEmotes.cs). The set here is a temp folder named like the
/// real one, filled with Rain's six-second clips from the repo under the new names, because her clips
/// are not in git; the shipped path reads them from an encrypted pack built from that folder. Runs alone:
/// the pack folder is process-wide.
/// </summary>
[Collection(RunsAloneCollection.Name)]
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

    /// <summary>The release switch shut (tests only now: it ships on): a saved "v2" plays V1 and stays saved.</summary>
    [Fact]
    public Task GateOffPlaysV1AndNeverLoadsTheSet() => WithEnv(async (service, root) =>
    {
        var set = WriteSet(root);
        var tube = new AvatarTubeWindow(null) { V2FolderFor = _ => set, RainGateOn = () => false };
        try
        {
            tube.Show(); await tube.RefreshRainPlayback();
            Assert.Equal("avatar0_emotes", tube.RainFolder);
            Assert.Equal("v2", service.Current.AvatarGeneration);
            Assert.Equal(new[] { "talkA", "talkB", "talkC", "talkD", "talkE", "talkF" }, tube.EmoteMapForTests!.TalkPool);
        }
        finally { tube.Close(); }
    });

    /// <summary>Her set on the parity emote line (WPF CirceEmotes.cs:626-860): talk clips join a second into the
    /// voice, the mood's reaction closes the line, and the clip's end returns the tube to her idle rotation.</summary>
    [Fact]
    public Task TheV2SetTalksThenReactsThenReturnsToIdle() => WithEnv(async (service, root) =>
    {
        var set = WriteSet(root);
        long clock = 100_000; var steps = new List<Step>();
        var tube = new AvatarTubeWindow(null) { V2FolderFor = _ => set, RainGateOn = () => true, RainClock = () => clock };
        tube.EmoteLineScheduler = (fire, delay) => { var s = new Step(fire, delay); steps.Add(s); return s; };
        tube.SpeechDelayScheduler = (_, _) => () => { };
        tube.SpeechAudioPlayer = (_, _, _, done) => done?.Invoke();
        try
        {
            PanicAftermath.EndQuiet();
            tube.Show(); await tube.RefreshRainPlayback();
            Assert.Equal(set, tube.RainFolder);
            var map = tube.EmoteMapForTests!;
            Assert.Equal(new[] { "talk_a", "talk_b" }, map.TalkPool);
            Assert.Equal(0, map.FadeMs);
            await Until(() => tube.RainActivePlayer?.IsReady == true);
            Assert.Contains(tube.RainClip, new[] { "idle", "sway" });

            clock += 10_000;   // the idle on screen has had its minimum
            tube.GigglePriority(TenWords, aiGenerated: false, mood: "proud");
            Dispatcher.UIThread.RunJobs();
            var start = Assert.Single(steps); Assert.Equal(TimeSpan.FromMilliseconds(1000), start.Delay);
            steps.Clear(); start.Fire();
            Assert.True(tube.TalkSequenceActive);
            await Until(() => (tube.RainClip ?? "").StartsWith("talk_", StringComparison.Ordinal) && tube.RainActivePlayer?.IsReady == true);
            Assert.StartsWith("talk_", tube.RainClip);

            for (var i = 0; i < 6 && tube.TalkSequenceActive; i++) { var next = steps[^1]; steps.Clear(); next.Fire(); Dispatcher.UIThread.RunJobs(); }
            Assert.False(tube.TalkSequenceActive);
            await Until(() => tube.RainClip == "joy" && tube.RainActivePlayer?.IsReady == true);
            Assert.Equal("joy", tube.RainClip);   // "mood": { "proud": "joy" }

            var reaction = tube.RainActivePlayer!; long late = reaction.FrameStarted + 60_000; reaction.Now = () => late; reaction.Tick(late);
            await Until(() => tube.RainClip != "joy" && tube.RainActivePlayer?.IsReady == true);
            Assert.Contains(tube.RainClip, new[] { "idle", "sway" });   // the reaction played once, idle resumed

            // A click plays her click emote; panic mid-line leaves no step behind.
            clock += 10_000;
            Assert.True(tube.RainClickEmote());
            clock += 10_000; steps.Clear();
            tube.GigglePriority(TenWords, aiGenerated: false, mood: "proud");
            Dispatcher.UIThread.RunJobs();
            var pending = Assert.Single(steps);
            tube.PanicSilence(); Dispatcher.UIThread.RunJobs();
            Assert.True(pending.Cancelled); Assert.False(tube.EmoteLinePending); Assert.False(tube.TalkSequenceActive);
        }
        finally { tube.Close(); PanicAftermath.EndQuiet(); }
    });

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

    /// <summary>The picker's still: the set's own .webp idle while V1 plays, her idle from the encrypted pack while V2 plays,
    /// and the classic still when the build carries no pack.</summary>
    [Fact]
    public Task ThePickerShowsAWebpIdleAndTheV2StillFromThePack() => WithEnv((service, root) =>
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
            byte[] Expected(string file) { using var s = File.OpenRead(file); using var b = global::Avalonia.Media.Imaging.Bitmap.DecodeToWidth(s, 240); return Pixels(b); }

            ConditioningControlPanel.Avalonia.Views.Controls.Companion.CompanionPickerCard.V2GateOn = () => false;
            card.ShowPreview(mod, global::Avalonia.Media.Colors.HotPink);   // gate shut: the set's own still, a .webp idle
            Assert.Equal(Expected(Path.Combine(set1, "idle.webp")), Pixels(Picture()));

            ConditioningControlPanel.Avalonia.Views.Controls.Companion.CompanionPickerCard.V2GateOn = () => true;
            card.ShowPreview(mod, global::Avalonia.Media.Colors.HotPink);   // no pack: the V1 still stays
            Assert.Equal(Expected(Path.Combine(set1, "idle.webp")), Pixels(Picture()));

            var her = WriteSet(Path.Combine(root, "her"));
            File.Copy(Path.Combine(RepoAssets(), "rain_emotes", "joy.webp"), Path.Combine(her, "idle.webp"), overwrite: true);   // tell the two apart
            using (Avatar3dTestPack.Build(her))
            {
                card.ShowPreview(mod, global::Avalonia.Media.Colors.HotPink);
                Assert.Equal(Expected(Path.Combine(her, "idle.webp")), Pixels(Picture()));   // V2 plays: her idle, decrypted
            }
        }
        finally { ConditioningControlPanel.Avalonia.Views.Controls.Companion.CompanionPickerCard.V2GateOn = saved; }
        return Task.CompletedTask;
    });

    /// <summary>The registry puts her set in the three mods' V2 slot; the slot plays only when the build carries her
    /// pack (a build without her source plays the classic avatar with the setting kept), and then every clip her
    /// map names comes from the pack.</summary>
    [Fact]
    public Task TheV2SlotPlaysHerSetOnlyFromHerPack() => WithEnv(async (service, root) =>
    {
        foreach (var mod in new[] { "builtin-bambisleep", "builtin-sissyhypno", "builtin-ccp-default" })
            Assert.Equal("avatar3d_emotes", AvatarTubeWindow.EmoteGenerationFolder(mod, "v2"));
        Assert.Null(AvatarTubeWindow.EmoteGenerationFolder("builtin-locked", "v2"));

        var tube = new AvatarTubeWindow(null);
        try
        {
            tube.Show(); await tube.RefreshRainPlayback();
            Assert.Equal("avatar0_emotes", tube.RainFolder);   // no pack: classic, nothing broken
            Assert.Equal("v2", service.Current.AvatarGeneration);
            Assert.False(tube.DressingFilesInstalled());
        }
        finally { tube.Close(); }

        using var pack = Avatar3dTestPack.Build(WriteSet(Path.Combine(root, "her")));
        tube = new AvatarTubeWindow(null);
        try
        {
            tube.Show(); await tube.RefreshRainPlayback();
            Assert.Equal("avatar3d_emotes", tube.RainFolder);
            var map = tube.EmoteMapForTests!;
            Assert.Equal(new[] { "talk_a", "talk_b" }, map.TalkPool);
            Assert.All(map.TalkPool.Concat(map.Idle.Select(i => i.Clip)),
                clip => Assert.True(ShippedAsset.Exists($"avatar3d_emotes/{clip}.webp"), clip));
            await Until(() => tube.RainActivePlayer?.IsReady == true);
            Assert.True(tube.RainActivePlayer!.IsReady);   // a clip decoded from the pack in memory
            Assert.False(Directory.Exists(Path.Combine(AppContext.BaseDirectory, "Resources", "avatar3d_emotes")));
            Assert.False(tube.DressingFilesInstalled());   // no room/ in this pack: no hanger
        }
        finally { tube.Close(); }
    });

    private static void PickGeneration(AvatarTubeWindow tube, bool threeD)
    {
        tube.UpdateLayout();
        var pill = tube.FindControl<Border>("BtnAvatarGeneration")!;
        Assert.True(pill.IsVisible && pill.IsHitTestVisible);
        var half = tube.FindControl<Border>(threeD ? "PillSegV2" : "PillSegV1")!;
        var click = AvatarTubeGenerationPillTests.PressOn(pill, half);
        pill.RaiseEvent(click);
        Assert.True(click.Handled);
    }

    [Theory]
    [InlineData(BuiltInMods.LockedId, "v2")]
    [InlineData(BuiltInMods.DronificationId, "v1")]
    [InlineData(BuiltInMods.InfectionControlId, "v2")]
    [InlineData("user.other", "v1")]
    public Task ModSwitchChangesBothLayersAndKeepsTheOriginalChoice(string mod, string globalChoice) => WithEnv(async (service, root) =>
    {
        var s = service.Current;
        s.AvatarGeneration = globalChoice;
        s.Avatar3dDoorHintSeen = true;
        s.Mod3dCompanion["user.previous"] = true;
        s.TubeLayoutOverridesByMod = new() { [mod] = new ModTubeLayout { AvatarOffsetX = 25, AvatarOffsetY = 80, AvatarScale = 0.6 } };
        CoreMods.ActiveModIdProvider = () => mod;
        var glass = Directory.CreateDirectory(Path.Combine(root, "glass")).FullName;
        AvatarTubeWindowingTests.WriteTube3dFiles(glass);
        using var pack = Avatar3dTestPack.Build(WriteSet(root), tube: glass);
        var tube = new AvatarTubeWindow(null)
        {
            Tube3dModTube = () => true, Tube3dMidnight = () => false,
            DressingFilesInstalled = () => true, DressingDoorChanged = _ => { }
        };
        try
        {
            tube.Show();
            Dispatcher.UIThread.RunJobs();
            var border = tube.FindControl<Border>("AvatarBorder")!;
            var classic = border.Margin;
            var set = tube.CurrentAvatarSet;
            Assert.False(tube.Tube3dShowing);
            Assert.Equal("v1", AvatarTubeWindow.ChosenGeneration(mod));
            PickGeneration(tube, true);
            await Until(() => tube.RainActivePlayer?.IsReady == true);
            await tube.Tube3dSettled;
            Assert.True(tube.RainActivePlayer?.IsReady == true);
            Assert.Equal("avatar3d_emotes", tube.RainFolder);
            Assert.True(tube.Tube3dShowing);
            Assert.False(tube.FindControl<Image>("ImgTubeFrame")!.IsVisible);
            Assert.NotNull(tube.FindControl<Image>("ImgTube3dBack")!.Source);
            Assert.NotEqual(classic, border.Margin);
            Assert.True(tube.DressingDoorShown);
            Assert.True(s.Mod3dCompanion[mod]);
            Assert.Equal("v1", AvatarTubeWindow.ChosenGeneration("user.untouched"));
            Assert.Equal(globalChoice, AvatarTubeWindow.ChosenGeneration(BuiltInMods.BambiSleepId));
            PickGeneration(tube, true);
            Assert.True(s.Mod3dCompanion[mod]);
            PickGeneration(tube, false);
            Assert.False(tube.Tube3dShowing);
            Assert.True(tube.FindControl<Image>("ImgTubeFrame")!.IsVisible);
            Assert.Equal(classic, border.Margin);
            Assert.Equal(set, tube.CurrentAvatarSet);
            Assert.NotEqual("avatar3d_emotes", tube.RainFolder);
            Assert.False(tube.DressingDoorShown);
            Assert.False(s.Mod3dCompanion.ContainsKey(mod));
            Assert.True(s.Mod3dCompanion["user.previous"]);
            Assert.Equal(globalChoice, s.AvatarGeneration);
            Assert.False(s.AvatarGenerationChosen);
        }
        finally { tube.Close(); }
    });

    /// <summary>ccp-bugs #1973: the looks belong to the classic avatar, so the Look list rests with a hint while 3D plays,
    /// and an open card follows the tube's Classic | 3D switch both ways.</summary>
    [Fact]
    public Task TheLookListRestsWhileThreeDPlaysAndFollowsTheSwitch() => WithEnv((service, root) =>
    {
        CoreMods.ActiveModIdProvider = () => BuiltInMods.InfectionControlId;
        using var pack = Avatar3dTestPack.Build(WriteSet(root));
        var savedLive = AvatarTubeWindow.TestLive;
        var tube = new AvatarTubeWindow(null);
        var card = new ConditioningControlPanel.Avalonia.Views.Controls.Companion.CompanionPickerCard();
        var host = new Window { Width = 900, Height = 500, Content = card };
        try
        {
            tube.Show();
            AvatarTubeWindow.TestLive = tube;
            host.Show();
            Dispatcher.UIThread.RunJobs();
            var looks = card.FindControl<ComboBox>("CmbAvatar")!;
            var hint = card.FindControl<TextBlock>("TxtAvatarHint")!;
            var picked = tube.CurrentAvatarSet;
            Assert.False(tube.Plays3dAvatar);
            Assert.True(looks.ItemCount > 1 && looks.IsEnabled);
            Assert.False(hint.IsVisible);

            PickGeneration(tube, true);
            Dispatcher.UIThread.RunJobs();
            Assert.True(tube.Plays3dAvatar);
            Assert.False(looks.IsEnabled);
            Assert.True(hint.IsVisible);
            Assert.Equal(ConditioningControlPanel.Localization.Loc.Get("modmgr_avatar_3d_hint"), hint.Text);
            Assert.Equal(picked, (looks.SelectedItem as ComboBoxItem)?.Tag);   // the classic look is kept, only resting

            PickGeneration(tube, false);
            Dispatcher.UIThread.RunJobs();
            Assert.True(looks.IsEnabled);
            Assert.False(hint.IsVisible);
        }
        finally
        {
            AvatarTubeWindow.TestLive = savedLive;
            host.Close();
            tube.Close();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task PortraitModCanReturnToItsOriginalSkinAfterThreeD() => WithEnv(async (service, root) =>
    {
        using var pack = Avatar3dTestPack.Build(WriteSet(root));
        var (folder, audio, mod) = AvatarTubeFinishTests.PortraitFixture("custom.portrait", """
            {"idleEmotion":"neutral","skins":[{"id":"a","dir":"a","title":"First"},{"id":"b","dir":"b","title":"Second"}],"emotions":{"neutral":{"portraits":[{"file":"idle.png"}]}}}
            """, new[] { "a", "b" }, "idle.png");
        var saved = CoreMods.ActiveModPackageProvider;
        AvatarTubeWindow? tube = null;
        try
        {
            CoreMods.ActiveModPackageProvider = () => mod;
            CoreMods.ActiveModIdProvider = () => mod.Id;
            service.Current.ModAvatarSet[mod.Id] = 2;
            tube = new AvatarTubeWindow(null);
            tube.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.True(tube.IsPortraitMode);
            Assert.Equal(Path.Combine(audio, "b", "idle.png"), tube.PortraitPath);
            PickGeneration(tube, true);
            await Until(() => tube.RainActivePlayer?.IsReady == true);
            Assert.True(tube.RainActivePlayer?.IsReady == true);
            Assert.False(tube.IsPortraitMode);
            Assert.False(tube.FindControl<Control>("MistOverlay")!.IsVisible);
            Assert.Equal("SECOND", tube.FindControl<TextBlock>("TxtAvatarTitle")!.Text);
            PickGeneration(tube, false);
            Assert.True(tube.IsPortraitMode);
            Assert.True(tube.FindControl<Control>("MistOverlay")!.IsVisible);
            Assert.Equal(Path.Combine(audio, "b", "idle.png"), tube.PortraitPath);
            Assert.Null(tube.RainActivePlayer);
        }
        finally
        {
            tube?.Close();
            CoreMods.ActiveModPackageProvider = saved;
            Directory.Delete(folder, recursive: true);
        }
    });

    /// <summary>The Customise checkbox still drives the same per-mod choice as the tube switch. When selected, the
    /// hanger opens, her look's reveal and bake answer there and the Prize Counter's two tabs read the same folder. The
    /// tick taken off puts Circe's tube back.</summary>
    [Fact]
    public Task CircesLockGetsHerSetOnlyOnceTickedForIt() => WithEnv(async (service, root) =>
    {
        CoreMods.ActiveModIdProvider = () => "builtin-locked";   // WithEnv puts the provider back
        service.Current.Avatar3dDoorHintSeen = true;
        using var pack = Avatar3dTestPack.Build(WriteSet(Path.Combine(root, "her")));
        var tube = new AvatarTubeWindow(null) { DressingFilesInstalled = () => true, DressingDoorChanged = _ => { } };
        try
        {
            tube.Show(); await tube.RefreshRainPlayback();
            Assert.NotEqual("avatar3d_emotes", tube.RainFolder);   // nobody's tube changes by itself
            Assert.False(tube.HerSetOnTube());
            Assert.False(tube.DressingDoorShown);
            Assert.Null(AvatarTubeWindow.PlayableV2Folder(AvatarTubeWindow.HerV2Folder("builtin-locked")));

            service.Current.Mod3dCompanion = new() { ["builtin-locked"] = true };
            Dispatcher.UIThread.RunJobs();
            await tube.RefreshRainPlayback();
            Assert.Equal("avatar3d_emotes", tube.RainFolder);
            Assert.True(tube.HerSetOnTube());
            Assert.True(tube.DressingDoorShown);
            Assert.Equal("avatar3d_emotes", AvatarTubeWindow.PlayableV2Folder(AvatarTubeWindow.HerV2Folder("builtin-locked")));
            Assert.Null(AvatarTubeWindow.HerV2Folder("builtin-dronification"));   // the tick is per mod

            service.Current.Mod3dCompanion = new();
            Dispatcher.UIThread.RunJobs();
            await tube.RefreshRainPlayback();
            Assert.NotEqual("avatar3d_emotes", tube.RainFolder);
            Assert.False(tube.DressingDoorShown);
        }
        finally { tube.Close(); }
    });

    /// <summary>Her giggle aloud (owner pick 2026-12-10): the giggle clip names a pool of her recorded laughs and when
    /// the laugh starts (clip_timing.json); the tube plays one, decrypted from her pack into memory, at that start, never
    /// the same one twice in a row, only on a mod whose giggle sounds are on, and never once the clip changed or a panic
    /// came first. The other clips carry no sound.</summary>
    [Fact]
    public Task HerGiggleLaughsFromThePackWhereGigglesAreHeard() => WithEnv(async (service, root) =>
    {
        service.Current.MasterVolume = 60;
        service.Current.Mod3dCompanion = new() { ["builtin-locked"] = true };   // Circe's Lock has her by the Customise tick only
        var her = WriteSet(Path.Combine(root, "her"));
        File.WriteAllText(Path.Combine(her, "clip_timing.json"), """
            { "talk_a": { "durationMs": 6000, "speakStartMs": 460, "speakEndMs": 3530 },
              "talk_b": { "durationMs": 6000, "speakStartMs": 410, "speakEndMs": 3860 },
              "giggle": { "durationMs": 6000, "sound": "a.mp3", "soundStartMs": 1100, "soundPool": [ "a.mp3", "b.mp3" ] } }
            """);
        var room = Path.Combine(root, "room");
        Directory.CreateDirectory(Path.Combine(room, "sfx"));
        File.WriteAllBytes(Path.Combine(room, "sfx", "a.mp3"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(room, "sfx", "b.mp3"), new byte[] { 4, 5, 6, 7 });
        using var pack = Avatar3dTestPack.Build(her, room: room);

        string mod = "builtin-sissyhypno";
        var steps = new List<Step>();
        var played = new List<(byte[] Data, string Name, float Gain)>();
        int stops = 0;
        var tube = new AvatarTubeWindow(null) { ClipSoundMod = () => mod };
        tube.ClipSoundScheduler = (fire, delay) => { var s = new Step(fire, delay); steps.Add(s); return s; };
        tube.ClipSoundPlayer = (data, name, gain, tag) => { played.Add((data, name, gain)); return () => stops++; };
        async Task<Step> Giggle()
        {
            steps.Clear();
            await tube.PlayRainClip("giggle");
            var s = Assert.Single(steps);
            Assert.Equal(TimeSpan.FromMilliseconds(1100), s.Delay);   // 1.1 s into the clip, where her mouth starts
            return s;
        }
        try
        {
            tube.Show(); await tube.RefreshRainPlayback();
            Assert.Equal("avatar3d_emotes", tube.RainFolder);

            (await Giggle()).Fire();
            var first = Assert.Single(played);
            Assert.Equal(File.ReadAllBytes(Path.Combine(room, "sfx", first.Name)), first.Data);   // from her pack, in memory
            Assert.InRange(first.Gain, 0.01f, 1f);
            await tube.PlayRainClip("idle");
            (await Giggle()).Fire();
            Assert.Equal(2, played.Count);
            Assert.NotEqual(played[0].Name, played[1].Name);   // never the same laugh twice in a row

            var late = await Giggle();
            await tube.PlayRainClip("idle");   // she moved on before the laugh's start
            late.Fire();
            Assert.Equal(2, played.Count);

            var beforePanic = await Giggle();
            tube.PanicSilence(); Dispatcher.UIThread.RunJobs();
            beforePanic.Fire();
            Assert.Equal(2, played.Count);   // a panic before the start drops it

            (await Giggle()).Fire();
            Assert.Equal(3, played.Count);
            int stopsBefore = stops;
            tube.PanicSilence(); Dispatcher.UIThread.RunJobs();
            Assert.Equal(stopsBefore + 1, stops);   // a panic cuts a laugh in flight

            foreach (var quiet in new[] { "builtin-ccp-default", "builtin-bambisleep" })
            {
                mod = quiet;
                (await Giggle()).Fire();
            }
            Assert.Equal(3, played.Count);   // giggle sounds stay off on CCP Default and the Bambi mods

            mod = "builtin-locked";   // ticked for her before the tube opened
            (await Giggle()).Fire();
            Assert.Equal(3, played.Count);   // her laughs belong to the mods that carry her: silent on a ticked mod, never borrowed

            mod = "builtin-sissyhypno";
            service.Current.MasterVolume = 0;
            (await Giggle()).Fire();
            Assert.Equal(3, played.Count);   // the app's volume at nothing
            service.Current.MasterVolume = 60;
            (await Giggle()).Fire();
            Assert.Equal(4, played.Count);

            steps.Clear();
            await tube.PlayRainClip("joy");
            Assert.Empty(steps);   // only the giggle carries a sound
        }
        finally { tube.Close(); }
        Assert.Equal(new byte[] { 4, 5, 6, 7 }, Avatar3dShipped.ReadSound("b.mp3"));
        Assert.Null(Avatar3dShipped.ReadSound("../b.mp3"));
        Assert.Null(Avatar3dShipped.ReadSound("missing.mp3"));
    });
}
