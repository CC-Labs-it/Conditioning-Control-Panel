using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Controls;
using Avalonia.Input;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Services.Chaos;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF Bubble hit-area press: a press inside a bubble pops it and pays the ambient 5 XP
/// from the daily bucket; a press beside it pops nothing.</summary>
public sealed class BubbleOverlayTests
{
    [Fact]
    public void Variant_art_and_fallback_label_follow_wpf()
    {
        var pink = new ConditioningControlPanel.Services.Chaos.EffectBubbleSpec { VariantId = "pink", Label = "PINK" };
        var missing = new ConditioningControlPanel.Services.Chaos.EffectBubbleSpec { VariantId = "no-such-variant", Label = "MISSING" };
        var image = BubbleOverlay.VariantImage(pink);
        Assert.NotNull(image);
        Assert.False(BubbleOverlay.ShowVariantLabel(pink, image));
        Assert.Null(BubbleOverlay.VariantImage(missing));
        Assert.True(BubbleOverlay.ShowVariantLabel(missing, null));
        Assert.Same(BubbleOverlay.Image, BubbleOverlay.VariantImage(new() { VariantId = "flash" }));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void Chaos_window_birth_respects_pin_and_existing_ambient(bool pin, bool ambient, bool oneShot) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var host = new Window();
        var oldChecks = BubbleOverlay.SkipPlatformChecksForTests;
        var oldPin = CoreSettings.Current.ChaosPinOnTop;
        try
        {
            BubbleOverlay.SkipPlatformChecksForTests = true;
            CoreSettings.Current.ChaosPinOnTop = pin;
            host.Show();
            if (ambient) BubbleOverlay.Start(host);
            ChaosRunHost.StartRun(new ChaosRunConfig { DurationSec = 60, WaveCount = 3, BoonDraftEnabled = false });
            Assert.True(ChaosRunHost.IsActive);
            if (oneShot) BubbleOverlay.SpawnOnce(host);
            else BubbleOverlay.BeginChaos(host, _ => { });
            Assert.NotEmpty(BubbleOverlay.OpenWindows);
            Assert.All(BubbleOverlay.OpenWindows, w => Assert.Equal(pin || ambient, w.Topmost));
            ChaosRunHost.ForceShutdown();
            BubbleOverlay.EndChaos();
            BubbleOverlay.Stop();
            BubbleOverlay.Start(host);
            Assert.NotEmpty(BubbleOverlay.OpenWindows);
            Assert.All(BubbleOverlay.OpenWindows, w => Assert.True(w.Topmost));
        }
        finally
        {
            ChaosRunHost.ForceShutdown();
            BubbleOverlay.EndChaos();
            BubbleOverlay.Stop();
            BubbleOverlay.SkipPlatformChecksForTests = oldChecks;
            CoreSettings.Current.ChaosPinOnTop = oldPin;
            host.Close();
        }
    });

    [Theory]
    [InlineData(1.0, 0, false)]
    [InlineData(1.5, -1920, false)]
    [InlineData(1.0, 0, true)]
    public async Task Pop_draws_particles_above_the_sprite_with_screen_scaling(double scale, int left, bool gold)
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia().WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            var s = CoreSettings.Current;
            var old = (s.FlashGlowEnabled, s.AmbientBubbleXpDayKey, s.AmbientBubbleXpPaidToday);
            var added = !s.UnlockedSkills.Contains("sparkle_boost_1");
            var lucky = s.UnlockedSkills.Remove("lucky_bubbles");
            var w = new BubbleOverlayWindow(0, new PixelRect(left, 0, 600, 600), scale);
            try
            {
                if (added) s.UnlockedSkills.Add("sparkle_boost_1");
                s.FlashGlowEnabled = true;
                s.AmbientBubbleXpDayKey = "";
                var b = new AmbientBubble { X = left / scale + 100, Y = 100, Size = 100, Screen = 0 };
                BubbleOverlay.Field.Bubbles.Clear();
                BubbleOverlay.Field.Bubbles.Add(b);
                BubbleOverlay.Pop(b); // exercise the real head path, not a render-only fixture
                Assert.Equal(8, b.Sparkles.Length);
                // A particle outside the sprite: it must not inherit the sprite's scale/rotation.
                b.Angle = 90; b.Scale = 1.6; b.Fade = 0.5; b.Lucky = gold;
                for (var i = 0; i < b.Sparkles.Length; i++)
                    b.Sparkles[i] = new AmbientBubble.Sparkle { X = 150, Y = 50, Size = 6, Alpha = i == 0 ? 0.5 : 0 };
                var layer = (Control)w.Content!;
                layer.Measure(new Size(600, 600));
                layer.Arrange(new Rect(0, 0, 600, 600));
                using var image = new global::Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(600, 600));
                image.Render(layer);
                var buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(4);
                try
                {
                    image.CopyBgraPixels(new PixelRect((int)(250 * scale), (int)(150 * scale), 1, 1), buf, 4, 4);
                    var pixel = unchecked((uint)System.Runtime.InteropServices.Marshal.ReadInt32(buf));
                    Assert.InRange(pixel >> 24, 63u, 64u);
                    var green = (pixel >> 8) & 255;
                    var blue = pixel & 255;
                    Assert.True(gold ? green > blue : blue > green, $"Wrong particle colour: {pixel:X8}");
                }
                finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buf); }
                b.Popping = true;
                w.Sync();
                Assert.Equal(0, w.InputRectCount); // sparkles never intercept desktop input
            }
            finally
            {
                BubbleOverlay.Field.Bubbles.Clear(); w.Close();
                if (added) s.UnlockedSkills.Remove("sparkle_boost_1");
                if (lucky) s.UnlockedSkills.Add("lucky_bubbles");
                (s.FlashGlowEnabled, s.AmbientBubbleXpDayKey, s.AmbientBubbleXpPaidToday) = old;
            }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Ambient_pop_credits_achievements_once_after_the_xp_cap()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            var dir = System.IO.Directory.CreateTempSubdirectory("ccp-bubble-head-credit-");
            var property = typeof(global::ConditioningControlPanel.Avalonia.App).GetProperty("Achievements",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
            var previous = property.GetValue(null);
            var s = CoreSettings.Current;
            var (day, paid) = (s.AmbientBubbleXpDayKey, s.AmbientBubbleXpPaidToday);
            try
            {
                var engine = new AchievementEngine(new AchievementStore(System.IO.Path.Combine(dir.FullName, "achievements.json")));
                property.SetValue(null, engine);
                s.AmbientBubbleXpDayKey = "";
                AmbientBubbleXp.Take(s, AmbientBubbleXp.DailyXpCap);
                var bubble = new AmbientBubble();
                BubbleOverlay.Pop(bubble);
                BubbleOverlay.Pop(bubble);
                Assert.Equal(1, engine.Progress.TotalBubblesPopped);
                Assert.Equal(AmbientBubbleXp.DailyXpCap, AmbientBubbleXp.PaidToday(s));
            }
            finally
            {
                property.SetValue(null, previous);
                s.AmbientBubbleXpDayKey = day; s.AmbientBubbleXpPaidToday = paid;
                dir.Delete(true);
            }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Frozen_chaos_bubble_draws_an_aura_that_clears_on_thaw()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            var field = BubbleOverlay.Field;
            var window = new BubbleOverlayWindow(0, new PixelRect(0, 0, 240, 240), 1) { Width = 240, Height = 240 };
            try
            {
                field.Bubbles.Clear();
                // HintSuppressed: the unlearned "click to pop" verb pill (WPF BubbleService.cs:5300-5338) pulses on the
                // wall clock, so two frames taken a moment apart differ under the bubble whatever the freeze does.
                field.Bubbles.Add(new AmbientBubble { X = 70, Y = 70, Size = 100, HintSuppressed = true,
                    Spec = new ConditioningControlPanel.Services.Chaos.EffectBubbleSpec { Tint = 0xFF80A0FF } });
                window.Show();
                window.UpdateLayout();
                byte[] Frame()
                {
                    using var bitmap = new global::Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(240, 240));
                    bitmap.Render((Control)window.Content!);
                    var pixels = new byte[240 * 240 * 4];
                    var ptr = System.Runtime.InteropServices.Marshal.AllocHGlobal(pixels.Length);
                    try
                    {
                        bitmap.CopyPixels(new PixelRect(0, 0, 240, 240), ptr, pixels.Length, 240 * 4);
                        System.Runtime.InteropServices.Marshal.Copy(ptr, pixels, 0, pixels.Length);
                    }
                    finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(ptr); }
                    return pixels;
                }
                field.FreezeChaos = false;
                var normal = Frame();
                field.FreezeChaos = true;
                var frozen = Frame();
                Assert.False(System.Linq.Enumerable.SequenceEqual(normal, frozen));
                field.FreezeChaos = false;
                Assert.Equal(normal, Frame());
            }
            finally { field.FreezeChaos = false; field.ClearFreezeVisuals(); field.Bubbles.Clear(); window.Close(); }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void Pop_sound_resolves_mod_override_and_suppressed_lucky_falls_back()
    {
        var dir = System.IO.Directory.CreateTempSubdirectory("ccp-bubble-sound-");
        var path = System.IO.Path.Combine(dir.FullName, "cue.wav");
        System.IO.File.WriteAllBytes(path, new byte[0]);
        var previous = CoreModArt.AudioOverridePathProvider;
        var requests = new System.Collections.Generic.List<string>();
        try
        {
            CoreModArt.AudioOverridePathProvider = cue => { requests.Add(cue); return path; };
            Assert.Equal((path, true), BubbleOverlay.ResolvePopSound(true, false, new System.Random(1)));
            Assert.StartsWith("chime", requests[0]);
            requests.Clear();
            Assert.Equal((path, false), BubbleOverlay.ResolvePopSound(true, true, new System.Random(1)));
            Assert.StartsWith("bubbles/Pop", requests[0]);
            requests.Clear();
            CoreModArt.AudioOverridePathProvider = cue => { requests.Add(cue); return cue.StartsWith("chime") ? path + ".missing" : path; };
            Assert.Equal((path, false), BubbleOverlay.ResolvePopSound(true, false, new System.Random(1)));
            Assert.Equal(2, requests.Count);
        }
        finally { CoreModArt.AudioOverridePathProvider = previous; dir.Delete(true); }
    }

    /// <summary>WPF BubbleService.cs:2275-2285: a skin plays its own pops, a missing one falls back to the soap
    /// pops, and the Classic pop sound switch (BubbleClassicPop) gives every skin the original pop.</summary>
    [Fact]
    public void Pop_sound_follows_the_skin_unless_classic_pop_is_on()
    {
        var dir = System.IO.Directory.CreateTempSubdirectory("ccp-bubble-skin-sound-");
        var path = System.IO.Path.Combine(dir.FullName, "cue.wav");
        System.IO.File.WriteAllBytes(path, new byte[0]);
        var previous = CoreModArt.AudioOverridePathProvider;
        var requests = new System.Collections.Generic.List<string>();
        try
        {
            CoreModArt.AudioOverridePathProvider = cue => { requests.Add(cue); return path; };
            BubbleOverlay.ResolvePopSound(false, false, new System.Random(1), "disco");
            Assert.StartsWith("bubbles/disco_", Assert.Single(requests));
            requests.Clear();
            BubbleOverlay.ResolvePopSound(false, false, new System.Random(1), "disco", classicPop: true);
            Assert.StartsWith("bubbles/Pop", Assert.Single(requests));
            requests.Clear();
            BubbleOverlay.ResolvePopSound(false, false, new System.Random(1), "soap");
            Assert.StartsWith("bubbles/Pop", Assert.Single(requests));
            requests.Clear();
            CoreModArt.AudioOverridePathProvider = cue => { requests.Add(cue); return cue.Contains("frost") ? path + ".missing" : path; };
            Assert.Equal((path, false), BubbleOverlay.ResolvePopSound(false, false, new System.Random(1), "frost"));
            Assert.Equal(2, requests.Count);
            Assert.StartsWith("bubbles/Pop", requests[1]);
        }
        finally { CoreModArt.AudioOverridePathProvider = previous; dir.Delete(true); }
    }

    /// <summary>WPF 7.4.5 BubbleService.cs:2277-2278 with WinterSounds.PlaysBaublePops (App.xaml.cs:2997 starts the
    /// winter sounds at app start): a Baubles pop plays no pop of its own, and nothing raises SeasonCues.BaublePopped
    /// (BubbleLayer.Skins.Baubles.cs:130 has no caller), so it is silent. A lucky chime still plays, Classic pop gives
    /// it the soap pop, and with no winter sounds live it pops with the soap pops (BubbleSkinSounds.PopClips).</summary>
    [Fact]
    public void Baubles_pop_is_silent_while_the_winter_sounds_run_as_on_WPF()
    {
        var dir = System.IO.Directory.CreateTempSubdirectory("ccp-bubble-bauble-sound-");
        var path = System.IO.Path.Combine(dir.FullName, "cue.wav");
        System.IO.File.WriteAllBytes(path, new byte[0]);
        var previous = CoreModArt.AudioOverridePathProvider;
        var requests = new System.Collections.Generic.List<string>();
        try
        {
            CoreModArt.AudioOverridePathProvider = cue => { requests.Add(cue); return path; };
            const string baubles = ConditioningControlPanel.BubbleCore.BubbleSkinIds.Baubles;
            Assert.Equal((string.Empty, false), BubbleOverlay.ResolvePopSound(false, false, new System.Random(1), baubles, winterPlaysBaubles: true));
            Assert.Empty(requests);
            Assert.Equal((path, true), BubbleOverlay.ResolvePopSound(true, false, new System.Random(1), baubles, winterPlaysBaubles: true));
            Assert.StartsWith("chime", Assert.Single(requests));
            requests.Clear();
            BubbleOverlay.ResolvePopSound(false, false, new System.Random(1), baubles, classicPop: true, winterPlaysBaubles: true);
            Assert.StartsWith("bubbles/Pop", Assert.Single(requests));
            requests.Clear();
            BubbleOverlay.ResolvePopSound(false, false, new System.Random(1), baubles);
            Assert.StartsWith("bubbles/Pop", Assert.Single(requests));
            requests.Clear();
            // Only Baubles: another skin keeps its own pops while the winter sounds run.
            BubbleOverlay.ResolvePopSound(false, false, new System.Random(1), "disco", winterPlaysBaubles: true);
            Assert.StartsWith("bubbles/disco_", Assert.Single(requests));
        }
        finally { CoreModArt.AudioOverridePathProvider = previous; dir.Delete(true); }
    }

    /// <summary>The live pop reads WinterSounds.PlaysBaublePops, which is true while a WinterSounds is live (App start-up
    /// makes one, as WPF's Start runs at app start).</summary>
    [Fact]
    public void Baubles_ambient_pop_plays_nothing_while_a_winter_sounds_is_live() => AvaloniaTestDispatcher.Run(() =>
    {
        var oldAudio = CoreAudio.PlayOneShotProvider;
        var oldOverride = CoreModArt.AudioOverridePathProvider;
        var oldMaster = CoreSettings.Current.MasterVolume;
        var oldBubbles = CoreSettings.Current.BubblesVolume;
        var oldClassic = CoreSettings.Current.BubbleClassicPop;
        var soundPath = System.IO.Path.GetTempFileName();
        var tags = new System.Collections.Generic.List<string>();
        try
        {
            CoreSettings.Current.MasterVolume = 80; CoreSettings.Current.BubblesVolume = 80; CoreSettings.Current.BubbleClassicPop = false;
            CoreModArt.AudioOverridePathProvider = _ => soundPath;
            CoreAudio.PlayOneShotProvider = (_, _, tag, _, _) => tags.Add(tag);
            AmbientBubble Bauble()
            {
                var b = AmbientBubble.Spawn(new Random(1), 0, 0, 0, 1000, 1000, 1.0, CoreSettings.Current, null, true, ConditioningControlPanel.Models.MotionLevel.Full);
                b.Skin = ConditioningControlPanel.BubbleCore.BubbleSkinIds.Baubles;
                b.Lucky = false;
                return b;
            }
            Assert.False(WinterSounds.PlaysBaublePops);
            BubbleOverlay.Pop(Bauble());
            Assert.Equal(new[] { "bubble-pop" }, tags);
            tags.Clear();
            using (new WinterSounds(_ => null))
            {
                Assert.True(WinterSounds.PlaysBaublePops);
                BubbleOverlay.Pop(Bauble());
                Assert.DoesNotContain("bubble-pop", tags);
            }
            Assert.False(WinterSounds.PlaysBaublePops);
        }
        finally
        {
            CoreAudio.PlayOneShotProvider = oldAudio; CoreModArt.AudioOverridePathProvider = oldOverride;
            CoreSettings.Current.MasterVolume = oldMaster; CoreSettings.Current.BubblesVolume = oldBubbles;
            CoreSettings.Current.BubbleClassicPop = oldClassic;
            System.IO.File.Delete(soundPath);
        }
    });
    public void One_shots_obey_cap_and_retire_without_starting_ambient_schedule() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var host = new Window();
        var oldChecks = BubbleOverlay.SkipPlatformChecksForTests;
        var oldShared = CoreSettings.Current.BubbleSharedHost;
        try
        {
            BubbleOverlay.SkipPlatformChecksForTests = true;
            CoreSettings.Current.BubbleSharedHost = false; // legacy cap of three
            host.Show();
            ConditioningControlPanel.Services.UI.DisplayChangeCoordinator.NotifyDisplayChange("one-shot test");
            BubbleOverlay.SpawnOnce(host);
            Assert.Empty(BubbleOverlay.Field.Bubbles);
            Assert.Equal(0, BubbleOverlay.WindowCount);
            ConditioningControlPanel.Services.UI.DisplayChangeCoordinator.ResetForTests();
            for (var i = 0; i < 5; i++) BubbleOverlay.SpawnOnce(host);
            Assert.Equal(3, BubbleOverlay.Field.Bubbles.Count);
            Assert.False(BubbleOverlay.IsRunning);
            BubbleOverlay.Field.Bubbles.Clear();
            BubbleOverlay.OnFrame(System.TimeSpan.FromSeconds(1));
            BubbleOverlay.OnFrame(System.TimeSpan.FromSeconds(2));
            Assert.Empty(BubbleOverlay.Field.Bubbles);
            Assert.False(BubbleOverlay.IsRunning);
            Assert.Equal(0, BubbleOverlay.WindowCount);
            // The retired windows must be reopened for the next reward.
            BubbleOverlay.SpawnOnce(host);
            Assert.Single(BubbleOverlay.Field.Bubbles);
            BubbleOverlay.Start(host);
            Assert.True(BubbleOverlay.IsRunning); // ambient takes over existing one-shot windows
            Assert.Equal(2, BubbleOverlay.Field.Bubbles.Count); // immediate first ambient spawn
        }
        finally
        {
            BubbleOverlay.Stop();
            ConditioningControlPanel.Services.UI.DisplayChangeCoordinator.ResetForTests();
            BubbleOverlay.SkipPlatformChecksForTests = oldChecks;
            CoreSettings.Current.BubbleSharedHost = oldShared;
            host.Close();
        }
    });

    [Fact]
    public void Chaos_disables_froth_in_the_running_host() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var host = new Window();
        var oldChecks = BubbleOverlay.SkipPlatformChecksForTests;
        var oldEffect = BubbleOverlay.FrothEffectOn;
        try
        {
            BubbleOverlay.SkipPlatformChecksForTests = true; BubbleOverlay.FrothEffectOn = _ => true;
            host.Show(); BubbleOverlay.Start(host);
            BubbleOverlay.Field.Bubbles.Clear();
            BubbleOverlay.Field.Bubbles.AddRange(new[] { new AmbientBubble { X = 300, Y = 300, Size = 150 }, new AmbientBubble { X = 300, Y = 300, Size = 150 } });
            BubbleOverlay.BeginChaos(host, _ => { });
            BubbleOverlay.OnFrame(TimeSpan.FromSeconds(1));
            Assert.Equal(2, BubbleOverlay.Field.Bubbles.Count);
        }
        finally
        {
            BubbleOverlay.EndChaos(); BubbleOverlay.Stop(); BubbleOverlay.FrothEffectOn = oldEffect;
            BubbleOverlay.SkipPlatformChecksForTests = oldChecks; host.Close();
        }
    });

    [Fact]
    public void Ripe_froth_draws_a_gold_rim() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var oldImage = BubbleOverlay.Image;
        var w = new BubbleOverlayWindow(0, new PixelRect(0, 0, 600, 600), 1);
        try
        {
            BubbleOverlay.Image = null;
            var field = BubbleOverlay.Field;
            field.Bubbles.Clear();
            for (int i = 0; i < 6; i++) field.Bubbles.Add(new AmbientBubble { X = 250, Y = 250, Size = 100 });
            for (int i = 0; i < 60; i++) field.StepFroth(true, .03, 45, 4.5, _ => { });
            Assert.True(Assert.Single(field.Bubbles).FrothRim > .99);
            var layer = (Control)w.Content!;
            layer.Measure(new Size(600, 600)); layer.Arrange(new Rect(0, 0, 600, 600));
            using var image = new global::Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(600, 600));
            image.Render(layer);
            var buffer = System.Runtime.InteropServices.Marshal.AllocHGlobal(30 * 30 * 4);
            try
            {
                image.CopyBgraPixels(new PixelRect(395, 285, 30, 30), buffer, 30 * 30 * 4, 30 * 4);
                bool gold = false;
                for (int i = 0; i < 30 * 30; i++)
                {
                    uint pixel = unchecked((uint)System.Runtime.InteropServices.Marshal.ReadInt32(buffer, i * 4));
                    if (((pixel >> 16) & 255) > 180 && ((pixel >> 8) & 255) > 120 && (pixel & 255) < 80) { gold = true; break; }
                }
                Assert.True(gold);
            }
            finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer); }
        }
        finally
        {
            BubbleOverlay.Field.StepFroth(false, 0, 45, 4.5, _ => { });
            BubbleOverlay.Field.Bubbles.Clear(); BubbleOverlay.Image = oldImage; w.Close();
        }
    });

    [Theory]
    [InlineData(0, false)]
    [InlineData(100, true)]
    public void Froth_pop_reach_controls_chain(int reach, bool expected) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var host = new Window();
        var oldChecks = BubbleOverlay.SkipPlatformChecksForTests;
        var oldEffect = BubbleOverlay.FrothEffectOn;
        var settings = CoreSettings.Current;
        var oldReach = settings.FrothPopReach;
        try
        {
            BubbleOverlay.SkipPlatformChecksForTests = true;
            BubbleOverlay.FrothEffectOn = _ => true;
            settings.FrothPopReach = reach;
            host.Show(); BubbleOverlay.Start(host);
            BubbleOverlay.Field.Bubbles.Clear();
            var source = new AmbientBubble { X = 300, Y = 300, Size = 500 };
            var neighbour = new AmbientBubble { X = 950, Y = 500, Size = 150 };
            BubbleOverlay.Field.Bubbles.AddRange(new[] { source, neighbour });
            BubbleOverlay.Pop(source);
            for (int i = 0; i < 30; i++) BubbleOverlay.Field.StepFroth(true, .03, 90, 4.5, BubbleOverlay.Pop);
            Assert.Equal(expected, neighbour.Popping);
        }
        finally
        {
            BubbleOverlay.Stop(); settings.FrothPopReach = oldReach;
            BubbleOverlay.FrothEffectOn = oldEffect;
            BubbleOverlay.SkipPlatformChecksForTests = oldChecks; host.Close();
        }
    });

    [Fact]
    public void Froth_switch_merges_pays_each_part_and_chaos_ends_it() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var host = new Window();
        var oldChecks = BubbleOverlay.SkipPlatformChecksForTests;
        var oldEffect = BubbleOverlay.FrothEffectOn;
        bool on = true;
        int pops = 0;
        Action counted = () => pops++;
        try
        {
            BubbleOverlay.SkipPlatformChecksForTests = true;
            BubbleOverlay.FrothEffectOn = _ => on;
            BubbleOverlay.Popped += counted;
            host.Show();
            BubbleOverlay.Start(host);
            Assert.True(BubbleOverlay.IsRunning);
            BubbleOverlay.Field.Bubbles.Clear();
            BubbleOverlay.Field.Bubbles.AddRange(new[] { new AmbientBubble { X = 300, Y = 300, Size = 150 }, new AmbientBubble { X = 300, Y = 300, Size = 150 } });
            BubbleOverlay.OnFrame(TimeSpan.FromSeconds(1));
            var merged = Assert.Single(BubbleOverlay.Field.Bubbles);
            Assert.Equal(2, merged.FrothPartCount);
            BubbleOverlay.Pop(merged);
            BubbleOverlay.Pop(merged);
            Assert.Equal(2, pops);
            BubbleOverlay.Field.Bubbles.Clear();
            BubbleOverlay.Field.Bubbles.AddRange(new[] { new AmbientBubble { X = 300, Y = 300, Size = 150 }, new AmbientBubble { X = 300, Y = 300, Size = 150 } });
            BubbleOverlay.OnFrame(TimeSpan.FromSeconds(2));
            Assert.Equal(2, Assert.Single(BubbleOverlay.Field.Bubbles).FrothPartCount);
            on = false;
            ConditioningControlPanel.Services.Super.SuperAccess.RaiseChanged(ConditioningControlPanel.Services.Super.SuperEffect.InnerBloom);
            Assert.Empty(BubbleOverlay.Field.Bubbles);
            on = true;
            ConditioningControlPanel.Services.Super.SuperAccess.RaiseChanged(ConditioningControlPanel.Services.Super.SuperEffect.InnerBloom);
            BubbleOverlay.Field.Bubbles.AddRange(new[] { new AmbientBubble { X = 300, Y = 300, Size = 150 }, new AmbientBubble { X = 300, Y = 300, Size = 150 } });
            BubbleOverlay.BeginChaos(host, _ => { });
            BubbleOverlay.OnFrame(TimeSpan.FromSeconds(3));
            Assert.Equal(2, BubbleOverlay.Field.Bubbles.Count);
        }
        finally
        {
            BubbleOverlay.EndChaos(); BubbleOverlay.Stop();
            BubbleOverlay.Popped -= counted;
            BubbleOverlay.FrothEffectOn = oldEffect;
            BubbleOverlay.SkipPlatformChecksForTests = oldChecks;
            host.Close();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Panic_bubble_surface_closes_windows_even_during_chaos(bool ambient) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var host = new Window();
        var oldChecks = BubbleOverlay.SkipPlatformChecksForTests;
        try
        {
            BubbleOverlay.SkipPlatformChecksForTests = true;
            host.Show();
            if (ambient) BubbleOverlay.Start(host);
            BubbleOverlay.BeginChaos(host, _ => { });
            Assert.True(BubbleOverlay.WindowCount > 0);
            global::ConditioningControlPanel.Avalonia.Views.Windows.PanicSurfaces.All.Single(s => s.Id == "bubble-host").Stop(null);
            Assert.Equal(0, BubbleOverlay.WindowCount);
            Assert.Empty(BubbleOverlay.Field.Bubbles);
            Assert.False(BubbleOverlay.IsRunning);
        }
        finally
        {
            BubbleOverlay.EndChaos();
            BubbleOverlay.Stop();
            BubbleOverlay.SkipPlatformChecksForTests = oldChecks;
            host.Close();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void End_chaos_retires_parked_one_shot_windows_unless_ambient_owns_them(bool ambient) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var host = new Window();
        var oldChecks = BubbleOverlay.SkipPlatformChecksForTests;
        try
        {
            BubbleOverlay.SkipPlatformChecksForTests = true;
            host.Show();
            BubbleOverlay.SpawnOnce(host);
            Assert.Single(BubbleOverlay.Field.Bubbles);
            if (ambient) BubbleOverlay.Start(host);
            var windows = BubbleOverlay.WindowCount;
            Assert.True(windows > 0);
            BubbleOverlay.BeginChaos(host, _ => { });
            // Model expiry, then run the last frame while Chaos still owns the field.
            BubbleOverlay.Field.Bubbles.Clear();
            BubbleOverlay.OnFrame(System.TimeSpan.FromSeconds(100));
            Assert.Empty(BubbleOverlay.Field.Bubbles);
            Assert.Equal(windows, BubbleOverlay.WindowCount);
            BubbleOverlay.EndChaos();
            // No later frame is available to do this cleanup.
            Assert.Equal(ambient ? windows : 0, BubbleOverlay.WindowCount);
            Assert.Equal(ambient, BubbleOverlay.IsRunning);
        }
        finally
        {
            BubbleOverlay.EndChaos();
            BubbleOverlay.Stop();
            BubbleOverlay.SkipPlatformChecksForTests = oldChecks;
            host.Close();
        }
    });

    /// <summary>WPF BubbleService.cs:221 LoadBubbleImage: each Start re-resolves bubble.png through the
    /// active mod, so after a mod switch the next start draws the new mod's sprite, not the cached one.</summary>
    [Fact]
    public async Task Each_start_reads_the_active_mods_bubble_sprite()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia().WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            var dir = System.IO.Directory.CreateTempSubdirectory("ccp-bubble-");
            var png = System.IO.Path.Combine(dir.FullName, "pill.png");
            using (var bmp = new global::Avalonia.Media.Imaging.WriteableBitmap(new PixelSize(7, 3), new Vector(96, 96)))
                bmp.Save(png);
            var (previous, oldImage) = (CoreModArt.OverridePathProvider, BubbleOverlay.Image);
            try
            {
                CoreModArt.OverridePathProvider = _ => null;              // the default mod's sprite
                BubbleOverlay.LoadBubbleImage();
                Assert.NotEqual(7, BubbleOverlay.Image!.PixelSize.Width);
                CoreModArt.OverridePathProvider = p => p == "bubble.png" ? png : null;   // switched mod
                BubbleOverlay.LoadBubbleImage();
                Assert.Equal(7, BubbleOverlay.Image!.PixelSize.Width);
            }
            finally
            {
                CoreModArt.OverridePathProvider = previous;
                BubbleOverlay.Image = oldImage;
                dir.Delete(true);
            }
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData(MouseButton.Left, true)]
    [InlineData(MouseButton.Right, true)]
    [InlineData(MouseButton.Middle, false)]
    public void Bubble_press_only_handles_left_and_right(MouseButton button, bool shouldPop) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();

        var settings = CoreSettings.Current;
        var xp = (settings.AmbientBubbleXpDayKey, settings.AmbientBubbleXpPaidToday);
        var window = new BubbleOverlayWindow(0, new PixelRect(0, 0, 400, 400), 1) { Width = 400, Height = 400 };
        var bubble = new AmbientBubble { Screen = 0, X = 100, Y = 100, Size = 200, Clickable = true };
        bool? handled = null;
        window.AddHandler(InputElement.PointerPressedEvent, (_, e) => handled = e.Handled, handledEventsToo: true);
        BubbleOverlay.Field.Bubbles.Add(bubble);
        try
        {
            window.Show();
            var center = new Point(200, 200);
            window.MouseDown(center, button);
            window.MouseUp(center, button);
            Assert.Equal(shouldPop, bubble.Popping);
            Assert.Equal(shouldPop, handled);
        }
        finally
        {
            BubbleOverlay.Field.Bubbles.Remove(bubble);
            window.Close();
            (settings.AmbientBubbleXpDayKey, settings.AmbientBubbleXpPaidToday) = xp;
        }
    });

    [Fact]
    public async Task Press_on_a_bubble_pops_it_and_pays_the_bucket()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia().WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            var s = CoreSettings.Current;
            var (dayKey, paid) = (s.AmbientBubbleXpDayKey, s.AmbientBubbleXpPaidToday);   // process-global: put it back
            s.AmbientBubbleXpDayKey = "";   // fresh day
            var w = new BubbleOverlayWindow(0, new PixelRect(0, 0, 1280, 720), 1) { Width = 1280, Height = 720 };
            var card = new ConditioningControlPanel.Avalonia.Views.Features.BubblePopFeatureControl();
            var host = new global::Avalonia.Controls.Window { Content = card };
            host.Show();
            var line = card.FindControl<global::Avalonia.Controls.TextBlock>("TxtAmbientXpBudget")!;
            var b = new AmbientBubble { Screen = 0, X = 400, Y = 300, Size = 200, Clickable = true };
            BubbleOverlay.Field.Bubbles.Clear();
            BubbleOverlay.Field.Bubbles.Add(b);
            try
            {
                w.Show();
                w.MouseDown(new Point(300, 400), MouseButton.Left);   // beside it
                Assert.False(b.Popping);
                w.MouseDown(new Point(500, 400), MouseButton.Right);  // its centre; right pops too
                Assert.True(b.Popping);
                Assert.Equal(5, AmbientBubbleXp.PaidToday(s));
                Assert.Contains("5/300", line.Text);   // preserve the original live budget assertion
                var pops = 0;
                void Count() => pops++;
                BubbleOverlay.Popped += Count;
                try
                {
                    s.AmbientBubbleXpPaidToday = AmbientBubbleXp.DailyXpCap;
                    var dry = new AmbientBubble();
                    BubbleOverlay.Pop(dry);
                    BubbleOverlay.Pop(dry);
                    Assert.Equal(1, pops);
                    Assert.Equal(AmbientBubbleXp.DailyXpCap, AmbientBubbleXp.PaidToday(s));
                }
                finally { BubbleOverlay.Popped -= Count; }
                Assert.Contains("300/300", line.Text);   // the card's N/300 line follows the pop
            }
            finally
            {
                BubbleOverlay.Field.Bubbles.Clear(); w.Close(); host.Close();
                s.AmbientBubbleXpDayKey = dayKey; s.AmbientBubbleXpPaidToday = paid;
            }
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData(1.0, 0, 0, 20)]
    [InlineData(1.5, -1920, -240, 20)]
    [InlineData(1.25, -1920, 0, -20)]
    [InlineData(2.0, 0, 0, 260)]
    public async Task Native_region_matches_the_hit_disc_including_transparent_corners(double scale, int left, int top, int offset)
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia().WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            var bounds = new PixelRect(left, top, 300, 300);
            var w = new BubbleOverlayWindow(0, bounds, scale);
            var b = new AmbientBubble { Screen = 0, X = (left + offset) / scale, Y = (top + offset) / scale, Size = 100 / scale, Clickable = true };
            BubbleOverlay.Field.Bubbles.Clear();
            BubbleOverlay.Field.Bubbles.Add(b);
            try
            {
                w.Sync();
                // Every native pixel must agree with Core's WPF-style disc decision, including
                // the exact radius, negative screen origin and mixed DPI conversion.
                for (var y = 0; y < bounds.Height; y++)
                    for (var x = 0; x < bounds.Width; x++)
                    {
                        var hit = b.Contains((left + x) / scale, (top + y) / scale);
                        Assert.Equal(hit, Win32Overlay.Hits(w.Rects, w.InputRectCount, x, y));
                        Assert.Equal(hit, w.HitsPixel(x, y));
                    }
                Assert.False(w.HitsPixel(-1, 0));
                Assert.False(w.HitsPixel(bounds.Width, bounds.Height - 1));
                b.Popping = true;
                w.Sync();
                Assert.False(Win32Overlay.Hits(w.Rects, w.InputRectCount, 70, 70));
                Assert.False(w.HitsPixel(70, 70));
            }
            finally { BubbleOverlay.Field.Bubbles.Clear(); w.Close(); }
            return Task.CompletedTask;
        });
    }

    private sealed class EggHitRandom : Random
    {
        public override int Next(int maxValue) => 0;
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    public async Task Native_region_excludes_a_claimed_bubble_and_restores_it_on_release(double scale)
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia().WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            var w = new BubbleOverlayWindow(0, new PixelRect(0, 0, 600, 300), scale);
            var claimed = new AmbientBubble { Screen = 0, X = 40, Y = 40, Size = 80, Clickable = true,
                AmbientTrigger = true, Spec = AmbientBubblePayloads.Build("flash") };
            var other = new AmbientBubble { Screen = 0, X = 200, Y = 40, Size = 80, Clickable = true };
            var x = (int)(80 * scale); var otherX = (int)(240 * scale); var y = (int)(80 * scale);
            try
            {
                BubbleOverlay.Field.Bubbles.Clear();
                BubbleOverlay.Field.Bubbles.Add(claimed);
                BubbleOverlay.Field.Bubbles.Add(other);
                w.Sync();
                Assert.True(Win32Overlay.Hits(w.Rects, w.InputRectCount, x, y));
                Assert.True(claimed.TryClaimForAvatar(new EggHitRandom(), DateTime.UtcNow.AddSeconds(5)));
                w.Sync();
                Assert.False(Win32Overlay.Hits(w.Rects, w.InputRectCount, x, y));
                Assert.True(Win32Overlay.Hits(w.Rects, w.InputRectCount, otherX, y));
                Assert.False(w.HitsPixel(x, y));
                Assert.True(w.HitsPixel(otherX, y));
                Assert.Null(BubbleOverlay.Field.HitTest(0, claimed.CenterX, claimed.CenterY));
                BubbleOverlay.Field.Bubbles.Remove(other);
                w.Sync();
                Assert.Equal(0, w.InputRectCount);
                claimed.ReleaseAvatarClaim();
                w.Sync();
                Assert.True(Win32Overlay.Hits(w.Rects, w.InputRectCount, x, y));
                Assert.True(w.HitsPixel(x, y));
                Assert.Same(claimed, BubbleOverlay.Field.HitTest(0, claimed.CenterX, claimed.CenterY));
            }
            finally { BubbleOverlay.Field.Bubbles.Clear(); w.Close(); }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Dense_field_keeps_input_for_bubbles_after_the_first_64()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia().WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            var w = new BubbleOverlayWindow(0, new PixelRect(0, 0, 1600, 100), 1);
            BubbleOverlay.Field.Bubbles.Clear();
            for (var i = 0; i < 70; i++)
                BubbleOverlay.Field.Bubbles.Add(new AmbientBubble { Screen = 0, X = i * 20, Y = 20, Size = 10, Clickable = true });
            try
            {
                w.Sync();
                for (var i = 0; i < 70; i++)
                    Assert.True(Win32Overlay.Hits(w.Rects, w.InputRectCount, i * 20 + 5, 25));
                // A different screen, a non-clickable bubble and a popping bubble must all
                // leave the native input region when the field shrinks.
                BubbleOverlay.Field.Bubbles[0].Screen = 1;
                BubbleOverlay.Field.Bubbles[1].Clickable = false;
                BubbleOverlay.Field.Bubbles[2].Popping = true;
                BubbleOverlay.Field.Bubbles.RemoveRange(3, 67);
                w.Sync();
                Assert.False(Win32Overlay.Hits(w.Rects, w.InputRectCount, 5, 25));
                Assert.False(Win32Overlay.Hits(w.Rects, w.InputRectCount, 25, 25));
                Assert.False(Win32Overlay.Hits(w.Rects, w.InputRectCount, 45, 25));
                Assert.False(Win32Overlay.Hits(w.Rects, w.InputRectCount, 69 * 20 + 5, 25));
            }
            finally { BubbleOverlay.Field.Bubbles.Clear(); w.Close(); }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Dense_chaos_field_region_stays_bounded_and_cheap()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia().WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            // 120 large bubbles at 150 %: r = 112 px, so ~225 pixel rows per bubble before coalescing.
            var w = new BubbleOverlayWindow(0, new PixelRect(0, 0, 2560, 1440), 1.5);
            BubbleOverlay.Field.Bubbles.Clear();
            for (var i = 0; i < 120; i++)
                BubbleOverlay.Field.Bubbles.Add(new AmbientBubble { Screen = 0, X = (i % 12) * 140 + 0.37 * i, Y = (i / 12) * 90 + 0.21 * i, Size = 150, Clickable = true });
            try
            {
                w.Sync();
                var sw = System.Diagnostics.Stopwatch.StartNew();
                for (var k = 0; k < 20; k++) w.Sync();
                var ms = sw.Elapsed.TotalMilliseconds / 20;
                var report = $"120 bubbles @150%: {w.InputRectCount} rects, {ms:F3} ms/sync";
                // Identical adjacent rows coalesce, so the region stays well under one rect per row.
                Assert.True(w.InputRectCount is >= 120 and <= 120 * 160, report);
                Assert.True(ms < 30, report + " (budget 30 ms = one step)");
            }
            finally { BubbleOverlay.Field.Bubbles.Clear(); w.Close(); }
            return Task.CompletedTask;
        });
    }

    /// <summary>WPF BubbleService.cs:4967: with no per-variant sprite the freeze pickup wears its
    /// label glyph, so it reads as a freeze before it is caught. Same bubble, label vs none.</summary>
    [Fact]
    public async Task Freeze_pickup_draws_its_label_glyph()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            ConditioningControlPanel.Avalonia.Views.Chaos.ChaosArt.ResetForTest();
            ConditioningControlPanel.Avalonia.Views.Chaos.ChaosArt.RootsOverride = () => Array.Empty<string>();
            var saved = BubbleOverlay.Field.Bubbles.ToArray();
            var w = new BubbleOverlayWindow(0, new PixelRect(0, 0, 1280, 720), 1) { Width = 1280, Height = 720 };
            ConditioningControlPanel.Services.Chaos.EffectBubbleSpec Spec(string label) => new()
                { VariantId = "bambifreeze", IsFreeze = true, SizePx = 200, Tint = 0xFF8AE6FFu, Label = label };
            // The first-contact verb pill under an unlearned freeze bubble ("click to freeze", WPF BubbleService.cs:5300-5338,
            // ported with ChaosVerbHints) pulses 0.55-1 on the wall clock, so it differs between the two frames whenever the
            // shared chaos_meta has not learned "freeze" yet; it is not the label under test, so this bubble skips it.
            var b = new AmbientBubble { Screen = 0, X = 400, Y = 200, Size = 200, Clickable = true, Spec = Spec("\u2744"), HintSuppressed = true };
            int stride = 0;
            byte[] Frame()
            {
                (w.Content as Control)!.InvalidateVisual();
                using var bmp = w.CaptureRenderedFrame()!;
                using var fb = bmp.Lock();
                stride = fb.RowBytes;
                var px = new byte[fb.RowBytes * fb.Size.Height];
                System.Runtime.InteropServices.Marshal.Copy(fb.Address, px, 0, px.Length);
                return px;
            }
            try
            {
                BubbleOverlay.Field.Bubbles.Clear();
                BubbleOverlay.Field.Bubbles.Add(b);
                w.Show();
                var labelled = Frame();
                b.Spec = Spec("");
                var plain = Frame();
                int inside = 0, outside = 0;
                for (int i = 0; i < labelled.Length; i += 4)
                {
                    if (labelled[i] == plain[i] && labelled[i + 1] == plain[i + 1] && labelled[i + 2] == plain[i + 2]) continue;
                    int x = i % stride / 4, y = i / stride;
                    if (Math.Abs(x - 500) < 50 && Math.Abs(y - 300) < 50) inside++; else outside++;
                }
                Assert.True(inside > 100, $"label pixels {inside}");
                Assert.Equal(0, outside);
            }
            finally
            {
                ConditioningControlPanel.Avalonia.Views.Chaos.ChaosArt.ResetForTest();
                w.Close();
                BubbleOverlay.Field.Bubbles.Clear();
                BubbleOverlay.Field.Bubbles.AddRange(saved);
            }
            return Task.CompletedTask;
        });
    }

    /// <summary>WPF BubbleService.cs:4967-4975: with tease art missing, the fallback label is drawn
    /// above the tease face, so the face does not hide it.</summary>
    [Fact]
    public async Task Tease_fallback_label_draws_above_the_face()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            ConditioningControlPanel.Avalonia.Views.Chaos.ChaosArt.ResetForTest();
            ConditioningControlPanel.Avalonia.Views.Chaos.ChaosArt.RootsOverride = () => Array.Empty<string>();
            var saved = BubbleOverlay.Field.Bubbles.ToArray();
            var w = new BubbleOverlayWindow(0, new PixelRect(0, 0, 1280, 720), 1) { Width = 1280, Height = 720 };
            ConditioningControlPanel.Services.Chaos.EffectBubbleSpec Spec(string label) => new()
                { VariantId = "tease", IsTease = true, SizePx = 200, Label = label };
            var b = new AmbientBubble { Screen = 0, X = 400, Y = 200, Size = 200, Clickable = true, Spec = Spec("\u2716") };
            using var black = new SkiaSharp.SKBitmap(2, 2);
            black.Erase(SkiaSharp.SKColors.Black);
            using var png = black.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            var face = new global::Avalonia.Media.Imaging.Bitmap(png.AsStream());
            int stride = 0;
            byte[] Frame()
            {
                (w.Content as Control)!.InvalidateVisual();
                using var bmp = w.CaptureRenderedFrame()!;
                using var fb = bmp.Lock();
                stride = fb.RowBytes;
                var px = new byte[fb.RowBytes * fb.Size.Height];
                System.Runtime.InteropServices.Marshal.Copy(fb.Address, px, 0, px.Length);
                return px;
            }
            try
            {
                Assert.Null(BubbleOverlay.VariantImage(b.Spec));
                BubbleOverlay.Field.Bubbles.Clear();
                BubbleOverlay.Field.Bubbles.Add(b);
                BubbleOverlay.TeaseFaces[b] = (new() { face }, 100, Environment.TickCount64, false);
                w.Show();
                var labelled = Frame();
                b.Spec = Spec("");
                var plain = Frame();
                int shown = 0;
                for (int i = 0; i < labelled.Length; i += 4)
                {
                    int x = i % stride / 4, y = i / stride;
                    if (Math.Abs(x - 500) >= 50 || Math.Abs(y - 300) >= 50) continue;
                    // Under the 0.92 face the label shifts a pixel by at most ~20; above it, far more.
                    if (Math.Abs(labelled[i] - plain[i]) + Math.Abs(labelled[i + 1] - plain[i + 1]) + Math.Abs(labelled[i + 2] - plain[i + 2]) > 150) shown++;
                }
                Assert.True(shown > 50, $"label pixels over the face {shown}");
            }
            finally
            {
                BubbleOverlay.TeaseFaces.Remove(b);
                face.Dispose();
                ConditioningControlPanel.Avalonia.Views.Chaos.ChaosArt.ResetForTest();
                w.Close();
                BubbleOverlay.Field.Bubbles.Clear();
                BubbleOverlay.Field.Bubbles.AddRange(saved);
            }
            return Task.CompletedTask;
        });
    }

    /// <summary>Windows input region: the window takes clicks only while the cursor is inside a
    /// live bubble rect (Win32Overlay.SetInputRects toggles WS_EX_TRANSPARENT on this answer).</summary>
    [Fact]
    public void Win32_rect_hit_decision_takes_input_only_inside_live_rects()
    {
        var rects = new[] { new PixelRect(100, 100, 50, 50), new PixelRect(400, 0, 10, 10), new PixelRect(0, 0, 999, 999) };
        Assert.True(Win32Overlay.Hits(rects, 2, 120, 120));
        Assert.True(Win32Overlay.Hits(rects, 2, 405, 5));
        Assert.False(Win32Overlay.Hits(rects, 2, 150, 150));   // right/bottom edge is outside
        Assert.False(Win32Overlay.Hits(rects, 2, 300, 300));   // the third rect is past count
        Assert.False(Win32Overlay.Hits(rects, 0, 120, 120));   // empty field: fully click-through
    }

    [Fact]
    public void Froth_rechecks_the_switch_after_one_second_without_an_event() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var host = new Window();
        var oldChecks = BubbleOverlay.SkipPlatformChecksForTests;
        var oldEffect = BubbleOverlay.FrothEffectOn;
        bool on = true;
        try
        {
            BubbleOverlay.SkipPlatformChecksForTests = true; BubbleOverlay.FrothEffectOn = _ => on;
            host.Show(); BubbleOverlay.Start(host);
            BubbleOverlay.Field.Bubbles.Clear();
            BubbleOverlay.Field.Bubbles.AddRange(new[] { new AmbientBubble { X = 300, Y = 300, Size = 150 }, new AmbientBubble { X = 300, Y = 300, Size = 150 } });
            BubbleOverlay.OnFrame(TimeSpan.FromSeconds(1));
            Assert.Equal(2, Assert.Single(BubbleOverlay.Field.Bubbles).FrothPartCount);
            on = false;
            System.Threading.Thread.Sleep(1100);
            BubbleOverlay.OnFrame(TimeSpan.FromSeconds(2));
            Assert.Empty(BubbleOverlay.Field.Bubbles);
        }
        finally
        {
            BubbleOverlay.Stop(); BubbleOverlay.FrothEffectOn = oldEffect;
            BubbleOverlay.SkipPlatformChecksForTests = oldChecks; host.Close();
        }
    });

    [Fact]
    public void Panic_during_froth_payout_stops_the_remaining_parts() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var host = new Window();
        var oldChecks = BubbleOverlay.SkipPlatformChecksForTests;
        var oldEffect = BubbleOverlay.FrothEffectOn;
        var settings = CoreSettings.Current;
        var oldBudget = (settings.AmbientBubbleXpDayKey, settings.AmbientBubbleXpPaidToday);
        int pops = 0;
        Action panic = () =>
        {
            pops++;
            global::ConditioningControlPanel.Avalonia.Views.Windows.PanicSurfaces.All.Single(s => s.Id == "bubble-host").Stop(null);
        };
        try
        {
            BubbleOverlay.SkipPlatformChecksForTests = true; BubbleOverlay.FrothEffectOn = _ => true;
            host.Show(); BubbleOverlay.Start(host);
            BubbleOverlay.Field.Bubbles.Clear();
            for (int i = 0; i < 3; i++) BubbleOverlay.Field.Bubbles.Add(new AmbientBubble { X = 300, Y = 300, Size = 150 });
            BubbleOverlay.Field.StepFroth(true, .03, 67.5, 4.5, _ => { });
            var carrier = Assert.Single(BubbleOverlay.Field.Bubbles);
            BubbleOverlay.Popped += panic;
            BubbleOverlay.Pop(carrier);
            Assert.Equal(1, pops);
            Assert.Equal(0, BubbleOverlay.WindowCount);
            Assert.Empty(BubbleOverlay.Field.Bubbles);
        }
        finally
        {
            BubbleOverlay.Popped -= panic; BubbleOverlay.EndChaos(); BubbleOverlay.Stop();
            (settings.AmbientBubbleXpDayKey, settings.AmbientBubbleXpPaidToday) = oldBudget;
            BubbleOverlay.FrothEffectOn = oldEffect; BubbleOverlay.SkipPlatformChecksForTests = oldChecks; host.Close();
        }
    });
}
