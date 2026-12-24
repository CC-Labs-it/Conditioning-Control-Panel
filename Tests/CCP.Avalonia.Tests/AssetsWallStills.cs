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

/// <summary>Pictures of Library > Assets in the real shell, for a look by eye. Does nothing unless CCP_WALL_LIBRARY names a
/// media library on this PC; CCP_WALL_ONLY picks shots by a part of their name.</summary>
public sealed class AssetsWallStills
{
    [Fact]
    public Task The_page_in_the_shell() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Environment.GetEnvironmentVariable("CCP_WALL_LIBRARY") is not { Length: > 0 } library
            || Environment.GetEnvironmentVariable("CCP_PROOF_SHOTS") is not { Length: > 0 } dir) return;
        var only = Environment.GetEnvironmentVariable("CCP_WALL_ONLY")?.Split(',');
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        Directory.CreateDirectory(dir);
        App.StartMods();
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
                if (only != null && !only.Any(name.Contains)) return;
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
            if (only == null || only.Any("07-scrolller-tune".Contains))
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
        }
    });
}
