using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Fyp.Online;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Library > Assets in the Studio look (owner 2026-12-24): your own media as a wall of folder cards, three big
/// source buttons with a live line each, an inviting empty library, and all of it holding in every language.</summary>
public sealed class AssetsWallTests(ITestOutputHelper output)
{
    private sealed record Place(AssetsTabView Tab, AppSettings Settings, Window Window, string Assets)
    {
        internal void Draw() => HeadlessFrame.Publish(Window);
        internal AssetFolderCard Card(string title) => Tab.FolderCards.Single(c => c.Title == title);
        internal Control Tile(string title) => Tab.FolderWall.Tiles.Single(t => ((AssetFolderCard)t.DataContext!).Title == title);
        internal CheckBox Switch(string title) => Tile(title).GetVisualDescendants().OfType<CheckBox>().Single();
    }

    private static readonly byte[] Dot = Picture(8, 8, SkiaSharp.SKColors.HotPink);

    private static byte[] Picture(int w, int h, SkiaSharp.SKColor colour)
    {
        using var bmp = new SkiaSharp.SKBitmap(w, h);
        bmp.Erase(colour);
        using var data = bmp.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static void Put(string assets, string folder, int count, string ext = ".png")
    {
        var dir = Directory.CreateDirectory(Path.Combine(assets, folder)).FullName;
        for (int i = 0; i < count; i++) File.WriteAllBytes(Path.Combine(dir, $"{i:0000}{ext}"), ext == ".png" ? Dot : new byte[16]);
    }

    private static Task With(Action<string> fill, Func<Place, Task> body, double width = 1100, double height = 800) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        LocalizationManager.Instance.SetLanguage("en");
        var root = Directory.CreateTempSubdirectory("ccp-wall-").FullName;
        fill(root);
        var (provider, settings, consent) = (CorePaths.EffectiveAssetsProvider, CoreSettings.ServiceProvider, AssetsTabView.ConsentOverride);
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        CorePaths.EffectiveAssetsProvider = () => root;
        var s = service.Current;
        s.DisabledAssetPaths.Clear();
        s.DisabledAssetFolders.Clear();
        s.AssetPresets.Clear();
        s.CurrentAssetPresetId = null;
        s.MediaSource = "local";
        s.MotionLevel = MotionLevel.Off;
        var tab = new AssetsTabView();
        var window = new Window { Width = width, Height = height, Content = tab };
        try
        {
            window.Show();
            tab.OnTabShown();
            await tab.AssetScan;
            HeadlessFrame.Publish(window);
            await body(new Place(tab, s, window, root));
        }
        finally
        {
            window.Close();
            service.SealForReset();
            LocalizationManager.Instance.SetLanguage("en");
            AssetsTabView.ConsentOverride = consent;
            CoreSettings.ServiceProvider = settings;
            CorePaths.EffectiveAssetsProvider = provider;
            try { Directory.Delete(root, true); } catch { }
        }
    });

    private static Color Read(global::Avalonia.Media.Imaging.WriteableBitmap frame, int x, int y)
    {
        using var fb = frame.Lock();
        var at = fb.Address + y * fb.RowBytes + x * 4;
        byte a = System.Runtime.InteropServices.Marshal.ReadByte(at), g = System.Runtime.InteropServices.Marshal.ReadByte(at, 1), c = System.Runtime.InteropServices.Marshal.ReadByte(at, 2);
        return fb.Format == global::Avalonia.Platform.PixelFormat.Rgba8888 ? Color.FromRgb(a, g, c) : Color.FromRgb(c, g, a);
    }

    private static void Library(string assets)
    {
        Put(assets, "images", 2);
        Put(assets, "images/beach", 5);
        Put(assets, "images/beach/sunset", 3);
        Put(assets, "images/dolls", 3);
        Put(assets, "videos", 1, ".mp4");
    }

    [Fact]
    public Task Home_shows_every_main_folder_and_its_folders_with_what_is_on() => With(Library, async p =>
    {
        Assert.Equal(new[] { "All pictures", "beach", "dolls", "All videos" }, p.Tab.FolderCards.Select(c => c.Title));
        Assert.Equal("13 of 13 on", p.Card("All pictures").CountText);
        Assert.Equal("8 of 8 on", p.Card("beach").CountText);
        Assert.False(p.Tab.BtnFolderBack.IsVisible);
        Assert.Equal(4, p.Tab.FolderWall.Tiles.Count());

        // One file off: the folder and the ones above it stay on, and say how many are.
        p.Tab.OpenFolder(p.Card("beach").Node);
        var file = p.Tab.CurrentFolderFiles[0];
        file.IsChecked = false;
        p.Draw();
        var box = p.Tab.ThumbnailsItemsControl.Tiles.First().GetVisualDescendants().OfType<CheckBox>().Single();
        box.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Contains(p.Settings.DisabledAssetPaths, d => d.EndsWith("0000.png") && d.Contains("beach"));
        Assert.Equal("7 of 8 on", p.Tab.TxtFolderCount.Text);
        p.Tab.OpenFolder(null);
        Assert.Equal("7 of 8 on", p.Card("beach").CountText);
        Assert.Equal("12 of 13 on", p.Card("All pictures").CountText);
        Assert.True(p.Card("beach").IsOn);
        Assert.InRange(p.Card("beach").Share, .8, .9);
        await Task.CompletedTask;
    });

    [Fact]
    public Task A_cards_switch_turns_the_folder_and_everything_in_it_and_never_opens_it() => With(Library, async p =>
    {
        void Click(string title)
        {
            var on = p.Switch(title);
            on.BringIntoView();
            p.Draw();
            var at = on.TranslatePoint(new Point(on.Bounds.Width / 2, on.Bounds.Height / 2), p.Window)!.Value;
            p.Window.MouseDown(at, MouseButton.Left);
            p.Window.MouseUp(at, MouseButton.Left);
            p.Draw();
        }
        Click("beach");
        Assert.Null(p.Tab.OpenedFolder);
        Assert.Equal(8, p.Settings.DisabledAssetPaths.Count);
        Assert.NotEmpty(p.Settings.DisabledAssetFolders);       // files added later stay off too
        Assert.Equal("0 of 8 on", p.Card("beach").CountText);
        Assert.True(p.Card("beach").IsOff);
        Assert.False(p.Switch("beach").IsChecked);
        Assert.Equal("5 of 13 on", p.Card("All pictures").CountText);
        Click("beach");
        Assert.Empty(p.Settings.DisabledAssetPaths);
        Assert.Empty(p.Settings.DisabledAssetFolders);
        Assert.True(p.Switch("beach").IsChecked);

        // The two words speak for the open folder only. At home they are away: one press would wipe the whole library's ticks.
        Assert.False(p.Tab.BtnSelectAllAssets.IsVisible || p.Tab.BtnDeselectAllAssets.IsVisible);
        p.Tab.BtnDeselectAllAssets.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.All(p.Tab.FolderCards, c => Assert.True(c.IsOn));
        p.Tab.OpenFolder(p.Card("dolls").Node);
        Assert.True(p.Tab.BtnSelectAllAssets.IsVisible && p.Tab.BtnDeselectAllAssets.IsVisible);
        p.Tab.BtnDeselectAllAssets.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        p.Tab.OpenFolder(null);
        Assert.Equal(new[] { true, true, false, true }, p.Tab.FolderCards.Select(c => c.IsOn));
        await Task.CompletedTask;
    });

    [Fact]
    public Task Opening_a_folder_shows_its_folders_then_its_pictures_and_Back_returns_to_the_same_spot() => With(assets =>
    {
        Library(assets);
        for (int i = 0; i < 30; i++) Put(assets, $"images/many {i:00}", 1);
        Put(assets, "images/many 20/inner", 60);
    }, async p =>
    {
        var card = p.Card("many 20");
        p.Tab.PageScroll.Offset = new Vector(0, 900);
        p.Draw();
        p.Tab.OpenFolder(card.Node);
        p.Draw();
        Assert.Equal("inner", Assert.Single(p.Tab.FolderCards).Title);
        Assert.Single(p.Tab.CurrentFolderFiles);
        Assert.True(p.Tab.FolderWall.Bounds.Bottom <= p.Tab.ThumbnailsItemsControl.Bounds.Top);
        Assert.Equal(new[] { "Your pictures and videos", "All pictures", "many 20" }, p.Tab.PathCrumbs.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

        // Far down a long folder the path line is still there, over the tiles.
        p.Tab.OpenFolder(p.Card("inner").Node);
        p.Draw();
        p.Tab.PageScroll.Offset = new Vector(0, 99999);
        p.Draw();
        var bar = new Rect(p.Tab.PathBar.Bounds.Size).TransformToAABB(p.Tab.PathBar.TransformToVisual(p.Tab.PageScroll)!.Value);
        Assert.InRange(bar.Top, -1, 40);
        Assert.Contains("held", p.Tab.PathBar.Classes);

        p.Tab.BtnFolderBack.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Same(card.Node, p.Tab.OpenedFolder);
        p.Tab.PathCrumbs.GetVisualDescendants().OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        p.Draw();
        Assert.Null(p.Tab.OpenedFolder);
        Assert.Equal(900, p.Tab.PageScroll.Offset.Y, 1);
        await Task.CompletedTask;
    });

    [Fact]
    public Task Thousands_of_files_cost_a_few_rows_of_tiles() => With(assets =>
    {
        Put(assets, "images", 1);
        Put(assets, "images/big", 4000);
    }, async p =>
    {
        long Time(Action act) { var w = Stopwatch.StartNew(); act(); return w.ElapsedMilliseconds; }
        var big = p.Card("big").Node;
        long open = Time(() => { p.Tab.OpenFolder(big); p.Draw(); });
        await p.Tab.ThumbnailLoads;
        Assert.Equal(4000, p.Tab.CurrentFolderFiles.Count);
        int most = p.Tab.ThumbnailsItemsControl.Tiles.Count();
        long scroll = Time(() =>
        {
            for (int i = 1; i <= 40; i++)
            {
                p.Tab.PageScroll.Offset = new Vector(0, p.Tab.PageScroll.Extent.Height * i / 40);
                p.Draw();
                most = Math.Max(most, p.Tab.ThumbnailsItemsControl.Children.Count);
            }
        });
        for (int i = 0; i < 20; i++) { await p.Tab.ThumbnailLoads; await Task.Delay(20); p.Draw(); }
        Assert.InRange(most, 10, 90);
        Assert.Contains(p.Tab.ThumbnailsItemsControl.Tiles, t => t.DataContext == p.Tab.CurrentFolderFiles[^1]);
        Assert.NotNull(p.Tab.CurrentFolderFiles[^1].Thumbnail);
        int held = p.Tab.CurrentFolderFiles.Count(f => f.Thumbnail != null);
        Assert.InRange(held, 10, 200);

        var last = p.Tab.ThumbnailsItemsControl.Tiles.Last();
        long one = Time(() => Press(last.GetVisualDescendants().OfType<CheckBox>().Single()));
        long all = Time(() => p.Tab.BtnDeselectAllAssets.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
        long refresh = Time(p.Tab.RefreshAssetTree);
        await p.Tab.AssetScan;
        output.WriteLine($"4000 files: open {open} ms, 40 scrolls {scroll} ms, one switch {one} ms, all off {all} ms, refresh {refresh} ms, most tiles {most}, pictures held {held}");
        Assert.Equal(4000, p.Settings.DisabledAssetPaths.Count);
        Assert.True(open < 3000 && one < 1000 && all < 2000, $"open {open}, one {one}, all {all}");

        static void Press(CheckBox box)
        {
            box.IsChecked = !box.IsChecked;
            box.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
    });

    [Fact]
    public Task A_cover_is_made_of_the_folders_own_pictures() => With(assets =>
    {
        foreach (var (name, colour) in new[] { ("red", SkiaSharp.SKColors.Red), ("lime", SkiaSharp.SKColors.Lime) })
        {
            var dir = Directory.CreateDirectory(Path.Combine(assets, "images", name)).FullName;
            for (int i = 0; i < 6; i++) File.WriteAllBytes(Path.Combine(dir, i + ".png"), Picture(40, 60, colour));
        }
        Put(assets, "images/two", 2);
        Directory.CreateDirectory(Path.Combine(assets, "images", "none"));
        Directory.CreateDirectory(Path.Combine(assets, "videos"));
    }, async p =>
    {
        for (int i = 0; i < 100 && p.Tab.FolderCards.Count(c => c.Pictures != null) < 6; i++) { await Task.Delay(20); p.Draw(); }
        await p.Tab.CoverLoads;
        Assert.Equal(4, p.Card("red").Pictures!.Count);
        Assert.Equal(4, p.Card("All pictures").Pictures!.Count);   // none of its own: its folders lend theirs
        Assert.Equal(2, p.Card("two").Pictures!.Count);
        Assert.True(p.Card("none").HasNoPictures);
        Assert.Equal("Nothing here yet", p.Card("none").CountText);
        p.Draw();
        using var frame = p.Window.CaptureRenderedFrame()!;
        Color At(string title)
        {
            var cover = p.Tile(title).GetVisualDescendants().OfType<CoverMosaic>().Single();
            var at = cover.TranslatePoint(new Point(20, 40), p.Window)!.Value;
            return Read(frame, (int)at.X, (int)at.Y);
        }
        Assert.True(At("red").R > 200 && At("red").G < 60, At("red").ToString());
        Assert.True(At("lime").G > 200 && At("lime").R < 60, At("lime").ToString());

        // An unchanged folder keeps its cover through Refresh; a new picture brings a new one.
        var before = p.Card("two").Pictures;
        p.Tab.RefreshAssetTree();
        await p.Tab.AssetScan;
        p.Draw();
        await p.Tab.CoverLoads;
        Assert.Same(before, p.Card("two").Pictures);
        File.WriteAllBytes(Path.Combine(p.Assets, "images", "two", "x.png"), Dot);
        p.Tab.RefreshAssetTree();
        await p.Tab.AssetScan;
        p.Draw();
        await p.Tab.CoverLoads;
        Assert.Equal(3, p.Card("two").Pictures!.Count);
    });

    [Fact]
    public Task An_empty_library_offers_the_ways_in() => With(assets =>
    {
        Directory.CreateDirectory(Path.Combine(assets, "images"));
        Directory.CreateDirectory(Path.Combine(assets, "videos"));
    }, async p =>
    {
        Assert.True(p.Tab.EmptyLibrary.IsEffectivelyVisible);
        Assert.False(p.Tab.FolderWall.IsVisible);
        Assert.False(p.Tab.PathBar.IsVisible);
        Assert.True(p.Tab.EmptyLibrary.Bounds.Height >= 330);
        Assert.All(new Button[] { p.Tab.BtnEmptyPick, p.Tab.BtnEmptyPacks, p.Tab.BtnEmptyScrolller }, b => Assert.True(b.IsEffectivelyVisible));

        // Use Scrolller is the big button's own door: the same question first, and No leaves everything alone.
        int asked = 0;
        AssetsTabView.ConsentOverride = (_, _) => { asked++; return Task.FromResult(asked > 1); };
        p.Tab.BtnEmptyScrolller.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await p.Tab.LastPickerTask;
        Assert.Equal("local", p.Settings.MediaSource);
        p.Tab.BtnEmptyScrolller.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await p.Tab.LastPickerTask;
        Assert.Equal((2, "online"), (asked, p.Settings.MediaSource));
        Assert.False(p.Tab.BtnEmptyScrolller.IsVisible);

        // The drop door files a picture and refreshes the page: the welcome steps aside.
        Put(p.Assets, "images", 1);
        p.Tab.RefreshAssetTree();
        await p.Tab.AssetScan;
        Assert.False(p.Tab.EmptyLibrary.IsVisible);
        Assert.True(p.Tab.FolderWall.IsVisible);
        Assert.True(p.Tab.PathBar.IsVisible);
    });

    [Fact]
    public Task Each_source_button_says_what_it_plays() => With(Library, async p =>
    {
        var chips = p.Tab.RemoteSourceChips.Children.OfType<FeatureButton>().ToList();
        Assert.Equal(new[] { "My own assets", "Scrolller", "Both" }, chips.Select(c => (string)c.Content!));
        string? Line(string key) => chips.Single(c => (string)c.Tag! == key).Line;
        Assert.Equal("13 images, 1 videos active", Line("local"));
        p.Tab.OpenFolder(p.Card("All pictures").Node);
        p.Tab.BtnDeselectAllAssets.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        p.Tab.OpenFolder(null);
        Assert.Equal("0 images, 1 videos active", Line("local"));

        p.Settings.FypOnlineNiches = FlavourPresets.Resolve(FlavourPresets.ById("pink")!, FypOnlineCoordinator.Catalog).NicheIds.ToList();
        p.Settings.FypOnlineCustomSubs = FlavourPresets.Resolve(FlavourPresets.ById("pink")!, FypOnlineCoordinator.Catalog).CustomSubs.ToList();
        p.Settings.RemoteMediaRatio = 40;
        p.Tab.RefreshRemoteMediaPicker();
        Assert.StartsWith(FlavourPresets.ById("pink")!.Name + ", ", Line("online"));
        Assert.Equal("40% Scrolller, 60% your own", Line("mixed"));

        AssetsTabView.ConsentOverride = (_, _) => Task.FromResult(true);
        chips[2].IsChecked = true;
        await p.Tab.LastPickerTask;
        Assert.True(p.Tab.RemoteRatioRow.IsVisible);
        p.Tab.SliderRemoteRatio.Value = 70;
        Assert.Equal("70% Scrolller, 30% your own", Line("mixed"));
        Assert.Equal(new[] { false, false, true }, chips.Select(c => c.IsChecked == true));

        LocalizationManager.Instance.SetLanguage("de");
        p.Draw();
        Assert.Equal("Meine eigenen Dateien", chips[0].Content);
        Assert.Equal("70 % Scrolller, 30 % eigene", Line("mixed"));
        Assert.Equal("Alle Bilder", p.Tab.FolderCards[0].Title);
    });

    [Theory]
    [InlineData(700)]
    [InlineData(980)]
    [InlineData(1500)]
    public Task The_art_on_a_source_button_starts_behind_its_words(double width) => With(Library, async p =>
    {
        foreach (var language in new[] { "en", "de", "ru", "fr", "ja" })
        {
            LocalizationManager.Instance.SetLanguage(language);
            p.Tab.RefreshRemoteMediaPicker();
            p.Draw();
            p.Draw();
            var buttons = p.Tab.GetVisualDescendants().OfType<FeatureButton>().Where(b => b.IsEffectivelyVisible).ToList();
            Assert.Equal(3, buttons.Count);
            foreach (var button in buttons)
                foreach (var text in button.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)))
                {
                    double end = text.TranslatePoint(new Point(Math.Min(text.Bounds.Width, text.TextLayout.WidthIncludingTrailingWhitespace), 0), button)!.Value.X;
                    Assert.True(button.Scene!.Words >= end - 2, $"{language} {width}: '{text.Text}' ends at {end:0}, the art starts at {button.Scene.Words:0}");
                }
        }
        await Task.CompletedTask;
    }, width);

    [Fact]
    public Task Arrow_keys_walk_the_wall_and_Enter_opens() => With(Library, async p =>
    {
        Assert.True(p.Tab.FolderWall.FocusItem(0));
        AssetFolderCard? Here() => (p.Window.FocusManager!.GetFocusedElement() as Control)?.DataContext as AssetFolderCard;
        Assert.Equal("All pictures", Here()!.Title);
        p.Window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        Assert.Equal("beach", Here()!.Title);
        p.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        p.Window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.Equal("beach", p.Tab.OpenedFolder!.Name);
        Assert.Same(p.Tab.BtnFolderBack, p.Window.FocusManager!.GetFocusedElement());
        p.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        p.Window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.Null(p.Tab.OpenedFolder);
        Assert.Equal("beach", Here()!.Title);        // back on the folder it came from

        // Opened from its parent instead, Back returns to the parent.
        p.Tab.OpenFolder(p.Card("All pictures").Node);
        p.Tab.OpenFolder(p.Card("beach").Node);
        p.Tab.BtnFolderBack.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("images", p.Tab.OpenedFolder!.Name);
        await Task.CompletedTask;
    });

    [Theory]
    [InlineData(980, 560)]
    [InlineData(1131, 620)]
    [InlineData(1500, 800)]
    public Task Nothing_is_cut_in_any_language(double width, double height) => With(Library, async p =>
    {
        var wrong = new List<string>();
        foreach (var language in new[] { "en", "de", "es", "fr", "it", "ja", "ko", "pt-BR", "ru", "zh-CN" })
        {
            LocalizationManager.Instance.SetLanguage(language);
            foreach (var state in new[] { "local", "online", "mixed", "folder", "empty" })
            {
                p.Settings.MediaSource = state is "online" or "mixed" ? state : "local";
                p.Tab.RefreshRemoteMediaPicker();
                p.Tab.OpenFolder(state == "folder" ? p.Tab.AssetTree[0].Children[0] : null);
                p.Tab.EmptyLibrary.IsVisible = state == "empty";
                p.Draw();
                p.Draw();
                var page = (Visual)p.Tab.PageScroll.Content!;
                if (p.Tab.PageScroll.Extent.Width > p.Tab.PageScroll.Viewport.Width + .5) wrong.Add($"{language} {state}: page is {p.Tab.PageScroll.Extent.Width}");
                foreach (var text in page.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)))
                {
                    var box = new Rect(text.Bounds.Size).TransformToAABB(text.TransformToVisual(page)!.Value);
                    if (box.Right > page.Bounds.Width + .5) wrong.Add($"{language} {state}: '{text.Text}' ends at {box.Right:0} of {page.Bounds.Width:0}");
                    // A wrapped line may hang its last space past the edge; nobody sees it.
                    var inked = text.TextWrapping == TextWrapping.NoWrap ? text.TextLayout.WidthIncludingTrailingWhitespace : text.TextLayout.Width;
                    if (text.TextTrimming == TextTrimming.None && inked > text.Bounds.Width - text.Padding.Left - text.Padding.Right + 1)
                        wrong.Add($"{language} {state}: '{text.Text}' is cut, {inked:0} in {text.Bounds.Width:0}");
                    // Whatever holds it shows all of it.
                    for (var up = text.GetVisualParent(); up != null && up != page; up = up.GetVisualParent())
                        if (up is Button or Border && up.Bounds.Width > 0 && text.TextTrimming == TextTrimming.None)
                        {
                            var hold = new Rect(up.Bounds.Size).TransformToAABB(up.TransformToVisual(page)!.Value);
                            if (box.Right > hold.Right + 1 || box.Bottom > hold.Bottom + 1) wrong.Add($"{language} {state}: '{text.Text}' leaves its {up.GetType().Name}");
                            break;
                        }
                }
            }
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong.Distinct().Take(30)));
        await Task.CompletedTask;
    }, width, height);
}
