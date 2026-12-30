using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Avalonia.Views.Windows.Street;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Fyp.Online;
using Xunit;
using App = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>Pictures of Library > Assets in the real shell, for a look by eye. Does nothing unless CCP_WALL_ONLY
/// picks shots by a part of their name and CCP_PROOF_SHOTS names a folder. The library is made here: plain colour gradients only.</summary>
public sealed class AssetsWallStills
{
    [Fact]
    public Task The_page_in_the_shell() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Environment.GetEnvironmentVariable("CCP_WALL_ONLY") is not { Length: > 0 } wanted
            || Environment.GetEnvironmentVariable("CCP_PROOF_SHOTS") is not { Length: > 0 } dir) return;
        var only = wanted.Split(',');
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        Directory.CreateDirectory(dir);
        App.StartMods();
        var library = PlainLibrary();
        var empty = Directory.CreateTempSubdirectory("ccp-wall-empty-").FullName;
        Directory.CreateDirectory(Path.Combine(empty, "images"));
        Directory.CreateDirectory(Path.Combine(empty, "videos"));
        var (provider, settings, mod) = (CorePaths.EffectiveAssetsProvider, CoreSettings.ServiceProvider, App.Mods!.ActiveModId);
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var s = service.Current;
        CorePaths.EffectiveAssetsProvider = () => library;
        s.MediaSource = "local";
        s.RemoteMediaConsented = true;
        s.RemoteMediaRatio = 40;
        var pink = FlavourPresets.Resolve(FlavourPresets.ById("pink")!, FypOnlineCoordinator.Catalog);
        s.FypOnlineNiches = pink.NicheIds.ToList();
        s.FypOnlineCustomSubs = pink.CustomSubs.ToList();
        s.DisabledAssetPaths.Clear();
        s.DisabledAssetFolders.Clear();
        StreetClock.CalmForTests = true;
        LocalizationManager.Instance.SetLanguage("en");
        var shell = new MainShellWindow { Width = 1585, Height = 901 };
        try
        {
            shell.Show();
            async Task Shot(string name, string source = "local", string? folder = null, double y = 0, string mods = BuiltInMods.CCPDefaultId, string language = "en",
                double w = 1585, double h = 901, double scale = 1.25, bool nothing = false, Action<AssetsTabView>? set = null)
            {
                if (!only.Any(name.Contains)) return;
                if (App.Mods!.ActiveModId != mods) App.Mods.ActivateMod(mods);
                LocalizationManager.Instance.SetLanguage(language);
                shell.Width = w; shell.Height = h;
                CorePaths.EffectiveAssetsProvider = () => nothing ? empty : library;
                s.MediaSource = source;
                shell.ShowTab("assets");
                shell.CompleteTabTransition();
                HeadlessFrame.Publish(shell);
                var tab = shell.Named<AssetsTabView>("AssetsTab")!;
                tab.RefreshAssetTree();
                await tab.AssetScan;
                tab.RefreshRemoteMediaPicker();
                if (folder != null) tab.OpenFolder(tab.AssetTree[0].Children.Single(c => c.Name == folder));
                HeadlessFrame.Publish(shell);
                tab.PageScroll.Offset = new Vector(0, y);
                set?.Invoke(tab);
                for (int i = 0; i < 12; i++) { HeadlessFrame.Publish(shell); await tab.CoverLoads; await tab.ThumbnailLoads; await Task.Delay(30); }
                using var bmp = new RenderTargetBitmap(new PixelSize((int)(w * scale), (int)(h * scale)), new Vector(96 * scale, 96 * scale));
                bmp.Render(shell);
                bmp.Save(Path.Combine(dir, name + ".png"), PngBitmapEncoderOptions.Default);
            }
            await Shot("01-own");
            await Shot("02-own-lower", y: 330);
            void SomeOff(AssetsTabView tab)
            {
                foreach (var i in new[] { 1, 4, 5 }) tab.CurrentFolderFiles[i].IsChecked = false;
                tab.UpdateFileCheckState(tab.CurrentFolderFiles[1]); tab.UpdateFileCheckState(tab.CurrentFolderFiles[4]); tab.UpdateFileCheckState(tab.CurrentFolderFiles[5]);
            }
            await Shot("03-folder", folder: "beach", y: 330, set: SomeOff);
            await Shot("04-folder-deep", folder: "beach", y: 1100);
            await Shot("05-own-partly", y: 330);
            await Shot("06-scrolller", source: "online");
            await Shot("07-scrolller-tune", source: "online", y: 420, set: t => t.BtnRemoteFineTune.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)));
            if (only.Any("07-scrolller-tune".Contains))
                shell.Named<AssetsTabView>("AssetsTab")!.BtnRemoteFineTune.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Shot("08-both", source: "mixed");
            await Shot("09-empty", nothing: true);
            await Shot("10-empty-scrolller", source: "online", nothing: true, y: 400);
            foreach (var (id, label) in new[] { (BuiltInMods.BambiSleepId, "bambi"), (BuiltInMods.LockedId, "locked") })
            {
                await Shot($"11-{label}-own", mods: id, y: 200);
                await Shot($"12-{label}-both", mods: id, source: "mixed");
                await Shot($"13-{label}-folder", mods: id, folder: "beach", y: 330);
                await Shot($"14-{label}-empty", mods: id, nothing: true);
            }
            foreach (var language in new[] { "de", "ja" })
            {
                await Shot($"15-{language}-own", language: language);
                await Shot($"16-{language}-both", language: language, source: "mixed");
                await Shot($"17-{language}-folder", language: language, folder: "beach", y: 330);
                await Shot($"18-{language}-empty", language: language, nothing: true);
            }
            await Shot("19-small-window", w: 1131, h: 645, scale: 1.75, y: 200);
        }
        finally
        {
            shell.Close();
            if (App.Mods!.ActiveModId != mod) App.Mods.ActivateMod(mod);
            LocalizationManager.Instance.SetLanguage("en");
            StreetClock.CalmForTests = null;
            service.SealForReset();
            CoreSettings.ServiceProvider = settings;
            CorePaths.EffectiveAssetsProvider = provider;
            try { Directory.Delete(empty, true); } catch { }
            try { Directory.Delete(library, true); } catch { }
        }
    });

    /// <summary>A library of plain gradients: a few folders of different sizes and some loose pictures.</summary>
    private static string PlainLibrary()
    {
        var root = Directory.CreateTempSubdirectory("ccp-wall-plain-").FullName;
        Directory.CreateDirectory(Path.Combine(root, "videos"));
        int n = 0;
        foreach (var (folder, count) in new[] { ("beach", 14), ("forest", 7), ("night", 3), ("a folder with quite a long name", 5), ("one", 1), ("", 4) })
        {
            var at = Path.Combine(root, "images", folder);
            Directory.CreateDirectory(at);
            for (int i = 0; i < count; i++, n++)
            {
                var (w, h) = (n % 3) switch { 0 => (640, 420), 1 => (420, 640), _ => (520, 520) };
                using var bmp = new RenderTargetBitmap(new PixelSize(w, h));
                using (var ctx = bmp.CreateDrawingContext())
                    ctx.FillRectangle(new global::Avalonia.Media.LinearGradientBrush
                    {
                        StartPoint = RelativePoint.TopLeft, EndPoint = RelativePoint.BottomRight,
                        GradientStops =
                        {
                            new(new global::Avalonia.Media.HsvColor(1, n * 37 % 360, 0.55, 0.85).ToRgb(), 0),
                            new(new global::Avalonia.Media.HsvColor(1, (n * 37 + 50) % 360, 0.7, 0.45).ToRgb(), 1),
                        },
                    }, new Rect(0, 0, w, h));
                bmp.Save(Path.Combine(at, $"plain {i + 1:00}.png"), PngBitmapEncoderOptions.Default);
            }
        }
        return root;
    }
}
