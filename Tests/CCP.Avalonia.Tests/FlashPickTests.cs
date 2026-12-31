using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Newtonsoft.Json;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF 7.0.3 flash picks on this head: #627 shuffle bag, #658 images-per-flash range.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class FlashPickTests
{
    /// <summary>#627: the folder is re-listed per burst, and still every file comes up once
    /// before any repeats (with replacement shows ~63% of 300).</summary>
    [Fact]
    public void A_relisted_folder_is_walked_in_full_before_anything_repeats()
    {
        FlashOverlay.DiskBag.Reset();
        var seen = new HashSet<string>();
        for (var i = 0; i < 300; i++)
        {
            var files = Enumerable.Range(0, 300).Select(n => $"/img/{n:000}.png").ToList();   // fresh list per burst
            seen.Add(FlashOverlay.NextPath(files)!);
        }
        Assert.Equal(300, seen.Count);
    }

    /// <summary>#658: with the switch on, every burst loads a count inside [Fewest, Images]
    /// (either order), and both ends come up; a test override still wins.</summary>
    [Fact]
    public void A_random_burst_rolls_its_count_inside_the_range()
    {
        var s = new ConditioningControlPanel.Models.AppSettings { SimultaneousImagesRandom = true, SimultaneousImagesMin = 2, SimultaneousImages = 6 };
        var rng = new System.Random(5);
        var seen = new HashSet<int>();
        for (var i = 0; i < 500; i++) seen.Add(FlashOverlay.BurstCount(null, s, rng));
        Assert.Equal(new[] { 2, 3, 4, 5, 6 }, seen.OrderBy(n => n));
        Assert.Equal(9, FlashOverlay.BurstCount(9, s, rng));
    }

    /// <summary>#658: the Random image count switch saves and reveals the Fewest row.</summary>
    [Fact]
    public async Task Random_image_count_switch_reveals_the_floor_and_saves()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            var s = CoreSettings.Current;
            var (random, min) = (s.SimultaneousImagesRandom, s.SimultaneousImagesMin);
            s.SimultaneousImagesRandom = false;
            var card = new FlashFeatureControl();
            var host = new Window { Content = card };
            host.Show();
            try
            {
                var row = card.FindControl<Grid>("RowImagesMin")!;
                Assert.False(row.IsVisible);
                card.FindControl<CheckBox>("ChkRandomImages")!.IsChecked = true;
                Assert.True(s.SimultaneousImagesRandom);
                Assert.True(row.IsVisible);
                card.FindControl<Slider>("SliderImagesMin")!.Value = 3;
                Assert.Equal(3, s.SimultaneousImagesMin);
            }
            finally
            {
                host.Close();
                (s.SimultaneousImagesRandom, s.SimultaneousImagesMin) = (random, min);
            }
            return Task.CompletedTask;
        });
    }

    /// <summary>WPF FlashService.LoadAssets (FlashService.cs:884-896): ReloadAssets drops the
    /// queued voices and sweeps decrypted pack temps; both image shuffle bags keep their cycle,
    /// as WPF never resets DiskBag or PackBag there.</summary>
    [Fact]
    public void ReloadAssets_clears_voice_queue_and_keeps_shuffle_cycles()
    {
        var root = Path.Combine(Path.GetTempPath(), "flash-reload-" + Guid.NewGuid().ToString("N"));
        var voices = Path.Combine(root, "resources", "sounds", "flashes_audio");
        Directory.CreateDirectory(voices);
        var oldMod = CoreMods.ActiveModPackageProvider;
        var oldId = CoreMods.ActiveModIdProvider;
        var oldStore = ContentPackStore.Current;
        var oldRng = FlashOverlay.Rng;
        try
        {
            FlashOverlay.Rng = new Random(1);
            CoreMods.ActiveModIdProvider = () => "custom";
            CoreMods.ActiveModPackageProvider = () => new ModPackage(new ModManifest(), root, false);
            var settings = new AppSettings();

            for (int i = 0; i < 4; i++) File.WriteAllText(Path.Combine(voices, $"old{i}.mp3"), "v");
            // First draw drops any stale paths from earlier tests, refills with the 4 old files,
            // and leaves 3 old files queued before the new files exist on disk.
            Assert.NotNull(FlashOverlay.NextVoice(settings));
            for (int i = 0; i < 12; i++) File.WriteAllText(Path.Combine(voices, $"new{i:00}.mp3"), "v");

            // Prime DiskBag with 3 paths -> 2 remaining in this cycle.
            FlashOverlay.DiskBag.Reset();
            Assert.NotNull(FlashOverlay.NextPath(new[] { "/img/a.png", "/img/b.png", "/img/c.png" }));
            Assert.Equal(2, FlashOverlay.DiskBag.Remaining);

            // Prime PackImages with 3 encrypted pack images -> 1 temp on record, 2 remaining in bag.
            var guid = Guid.NewGuid().ToString("N");
            var packDir = Path.Combine(root, ".packs", guid);
            Directory.CreateDirectory(Path.Combine(packDir, "content"));
            var manifest = new InstalledPackManifest { PackId = "p1", PackGuid = guid, PackName = "One", InstalledDate = DateTime.UtcNow };
            foreach (var name in new[] { "a.png", "b.png", "c.png" })
            {
                var obf = PackEncryptionService.GenerateObfuscatedFilename() + ".enc";
                File.WriteAllBytes(Path.Combine(packDir, "content", obf), PackEncryptionService.Encrypt(Encoding.UTF8.GetBytes("p1/" + name)));
                manifest.Files.Add(new PackFileEntry { OriginalName = name, ObfuscatedName = obf, FileType = ContentPackStore.ImageType, Extension = ".png" });
            }
            PackEncryptionService.SaveEncryptedManifest(JsonConvert.SerializeObject(manifest), Path.Combine(packDir, ".manifest.enc"));
            ContentPackStore.Current = new ContentPackStore(() => root, () => settings, () => { }, tempDir: () => Path.Combine(root, ".temp"));
            FlashOverlay.PackImages.ResetShuffle();
            Assert.NotNull(FlashOverlay.NextFlashPath(Array.Empty<string>()));
            Assert.Equal(1, FlashOverlay.PackImages.TempCount);
            Assert.Equal(2, FlashOverlay.PackImages.Remaining);

            FlashOverlay.ReloadAssets();

            var drawn = Enumerable.Range(0, 3).Select(_ => Path.GetFileName(FlashOverlay.NextVoice(settings)!)).ToList();
            Assert.Equal(
                (2, 2, 0, true),
                (FlashOverlay.DiskBag.Remaining, FlashOverlay.PackImages.Remaining, FlashOverlay.PackImages.TempCount,
                    drawn.Any(name => name.StartsWith("new", StringComparison.Ordinal))));
        }
        finally
        {
            FlashOverlay.PackImages.CleanupTemps();
            FlashOverlay.PackImages.ResetShuffle();
            FlashOverlay.DiskBag.Reset();
            FlashOverlay.Rng = oldRng;
            ContentPackStore.Current = oldStore;
            CoreMods.ActiveModPackageProvider = oldMod;
            CoreMods.ActiveModIdProvider = oldId;
            try { Directory.Delete(root, true); } catch { }
        }
    }
}
