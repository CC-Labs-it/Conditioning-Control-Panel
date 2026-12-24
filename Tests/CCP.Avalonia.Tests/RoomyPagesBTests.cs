using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls.Rows;
using ConditioningControlPanel.Avalonia.Controls.Super;
using ConditioningControlPanel.Avalonia.Views.Controls.Studio;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Avalonia.Views.Windows.Street;
using ConditioningControlPanel.Controls.Preview;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The second half of the Studio pages in the roomy look of Flash Images (owner 2026-12-24, FlashRoomyPageTests):
/// one big button, two columns of bigger options that scroll, a preview that stands still.
/// CCP_ROWS_DUMP=dir also writes every page in the real shell.
/// </summary>
public sealed class RoomyPagesBTests
{
    public static readonly string[] Keys = ["video", "subliminal", "mindwipe", "braindrain", "wallpaper", "scheduler", "ramp", "haptics"];
    public static IEnumerable<object[]> Pages => Keys.Select(k => new object[] { k });
    public static IEnumerable<object[]> Widths => from k in Keys from w in new[] { 900d, 701, 699, 520 } where k != "haptics" || w > 750 select new object[] { k, w };

    private static void Boot()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        _ = CorePaths.UserData;
    }

    private static UserControl Make(string key) => key switch
    {
        "video" => new VideoFeatureControl(),
        "subliminal" => new SubliminalFeatureControl(),
        "mindwipe" => new MindWipeFeatureControl(),
        "braindrain" => new BrainDrainFeatureControl(),
        "wallpaper" => new WallpaperFeatureControl(),
        "scheduler" => new SchedulerRackPanel(),
        "ramp" => new RampRackPanel(),
        "haptics" => new HapticsTabView(),
        _ => throw new ArgumentOutOfRangeException(nameof(key)),
    };

    /// <summary>The control that holds the options: the page itself, or the editor a rack panel frames.</summary>
    private static UserControl Inner(UserControl page) => page switch
    {
        SchedulerRackPanel s => s.Inner,
        RampRackPanel r => r.Inner,
        _ => page,
    };

    private static (UserControl Page, UserControl Inner) Show(string key, double width, double height, out Window window)
    {
        Boot();
        LocalizationManager.Instance.SetLanguage("en");
        var page = Make(key);
        window = new Window { Width = width, Height = height, Content = page };
        window.Show();
        HeadlessFrame.Publish(window);
        return (page, Inner(page));
    }

    private static Rect In(Visual part, Visual page) => new Rect(part.Bounds.Size).TransformToAABB(part.TransformToVisual(page)!.Value);
    private static FeatureButton Master(UserControl inner) => Assert.IsType<FeatureButton>(inner.FindControl<CheckBox>("ChkEnable") ?? inner.FindControl<CheckBox>("ChkEnabled") ?? inner.FindControl<CheckBox>("ChkHapticsEnabled"));
    private static Control? Side(UserControl inner) => inner.FindControl<Border>("SideArt") ?? inner.FindControl<Border>("VideoSideArt") ?? inner.FindControl<Border>("CurveCard") ?? inner.FindControl<Border>("HapticsSideArt");

    private static void OpenAll(UserControl inner, Window window)
    {
        foreach (var fold in inner.GetLogicalDescendants().OfType<MoreFold>()) fold.IsOpen = true;
        foreach (var section in inner.GetLogicalDescendants().OfType<OptionSection>()) section.IsOpen = true;
        foreach (var drawer in inner.GetLogicalDescendants().OfType<Expander>()) drawer.IsExpanded = true;
        for (int i = 0; i < 40; i++) { System.Threading.Thread.Sleep(10); HeadlessFrame.Publish(window); }
    }

    private static void CheckCells(UserControl inner, UserControl page)
    {
        var options = In(inner.FindControl<ScrollViewer>("OptionsScroll")!, page);
        foreach (var cell in inner.GetVisualDescendants().OfType<RowCell>().Where(c => c.IsEffectivelyVisible))
        {
            // A RowCell places one name, one number and one control: a second control would never be drawn.
            Assert.True(cell.Children.Count(c => c is not (RowLabel or RowValue)) == 1, "a cell has more than one control");
            var label = cell.Children.OfType<RowLabel>().Single();
            var control = cell.Children.Single(c => c is not (RowLabel or RowValue));
            Rect text = In(label.TextPart, page), at = In(control, page), box = In(cell, page);
            Assert.True(at.Right <= box.Right + 1 && text.Right <= box.Right + 1, $"{label.ShownText} runs out of its cell: {at} {text} {box}");
            Assert.True(box.Right <= options.Right + 1, $"{label.ShownText} is cut by the page");
            foreach (var part in control.GetVisualDescendants().OfType<Control>().Append(control).Where(c => c is Slider or CheckBox or ComboBox or Button or TextBox && c.Name is { Length: > 0 } n && !n.StartsWith("PART_") && c.IsEffectivelyVisible))
                Assert.True(In(part, page).Right <= box.Right + 1, $"{part.Name} runs out of its cell");
            Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(control)), $"{label.ShownText} has no spoken name");
            if (control is CheckBox) Assert.InRange(at.Left - In(label, page).Right, 0, 24);
        }
        foreach (var named in inner.GetVisualDescendants().OfType<Button>().Where(b => b.Name is { Length: > 0 } n && !n.StartsWith("PART_") && b.IsEffectivelyVisible && b.FindAncestorOfType<RoomyRows>() != null))
            Assert.True(In(named, page).Right <= options.Right + 1, $"{named.Name} is cut by the page");
    }

    [Theory, MemberData(nameof(Pages))]
    public Task The_side_stands_still_while_the_options_scroll(string key) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var (page, inner) = Show(key, 1178, 300, out var window);
        try
        {
            OpenAll(inner, window);
            var side = Side(inner);
            Assert.Equal(key == "scheduler", side == null);   // it draws nothing on screen
            if (side is Border { Child: EffectPreview preview }) Assert.True(preview.WholeDesktop);
            else Assert.Contains(key, new[] { "scheduler", "ramp" });
            var scroll = inner.FindControl<ScrollViewer>("OptionsScroll")!;
            Rect button = In(Master(inner), page), before = side == null ? default : In(side, page);
            if (side != null) Assert.True(before.Width > 400 && before.Top >= button.Bottom, before.ToString());
            if (key != "scheduler") Assert.True(scroll.Extent.Height > scroll.Viewport.Height, $"{scroll.Extent} in {scroll.Viewport}");
            scroll.Offset = new Vector(0, 9999);
            HeadlessFrame.Publish(window);
            Assert.True(key == "scheduler" || scroll.Offset.Y > 20);
            Assert.Equal(button, In(Master(inner), page));
            if (side != null) Assert.Equal(before, In(side, page));
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Theory, MemberData(nameof(Pages))]
    public Task Nothing_runs_out_of_its_cell(string key) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var (page, inner) = Show(key, 1178, 532, out var window);
        try
        {
            OpenAll(inner, window);
            CheckCells(inner, page);
            foreach (var language in new[] { "de", "ru" })
            {
                LocalizationManager.Instance.SetLanguage(language);
                HeadlessFrame.Publish(window);
                HeadlessFrame.Publish(window);
                CheckCells(inner, page);
            }
        }
        finally { window.Close(); LocalizationManager.Instance.SetLanguage("en"); }
        return Task.CompletedTask;
    });

    [Theory, MemberData(nameof(Widths))]
    public Task A_narrow_page_still_fits(string key, double width) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var (page, inner) = Show(key, width, 600, out var window);
        try
        {
            OpenAll(inner, window);
            bool wide = width >= RoomyPage.PreviewFrom;
            var button = In(Master(inner), page);
            var scroll = In(inner.FindControl<ScrollViewer>("OptionsScroll")!, page);
            Assert.True(button.Right <= width && button.Width > 50);
            if (wide) Assert.True(scroll.Right <= button.Left); else Assert.True(scroll.Top >= button.Bottom);
            if (Side(inner) is { } side)
            {
                var at = In(side, page);
                if (key == "ramp") Assert.True(at.Width > 200 && at.Height > 100, $"the curve is gone: {at}");
                else Assert.Equal(wide, at.Width > 200);
            }
            CheckCells(inner, page);
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    /// <summary>The named controls each page had before the new look (counted in its markup at 116fab0ba5).
    /// Video had 19 names: the length pair now has two, and the dice beside Targets has its own.</summary>
    [Theory]
    [InlineData("video", 27, 21, "video.basics,video.showing,video.minigame,video.gaze")]
    [InlineData("subliminal", 10, 7, "subliminal.basics,subliminal.sound,subliminal.extras,subliminal.look,subliminal.looks")]
    [InlineData("mindwipe", 7, 3, "")]
    [InlineData("braindrain", 12, 8, "braindrain.basics,braindrain.extras")]
    [InlineData("wallpaper", 12, 7, "")]
    [InlineData("scheduler", 10, 2, "")]
    [InlineData("ramp", 14, 13, "ramp.basics,ramp.options,ramp.links")]
    [InlineData("haptics", 43, 21, "")]
    public Task Every_option_is_still_there_and_the_lock_banner_sits_on_top(string key, int inputs, int names, string sections) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var (page, inner) = Show(key, 1178, 532, out var window);
        try
        {
            var all = inner.GetLogicalDescendants().OfType<Control>().Where(c => c is Slider or CheckBox or ComboBox or TextBox or Button && c.Name is { Length: > 0 } && c.FindLogicalAncestorOfType<SuperBox>() == null).ToList();
            Assert.Equal(inputs, all.Count);
            Assert.Equal(names, inner.GetLogicalDescendants().OfType<RowLabel>().Count(l => l.FindLogicalAncestorOfType<SuperBox>() == null && l.FindLogicalAncestorOfType<ConditioningControlPanel.Avalonia.Views.Controls.LookRow>() == null));
            Assert.Equal(sections, string.Join(",", inner.GetLogicalDescendants().OfType<OptionSection>().Select(s => s.Key)));
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(Master(inner))));
            Assert.NotNull(ToolTip.GetTip(Master(inner)));

            Assert.Null(inner.FindControl<Border>("HeroArt") ?? inner.FindControl<Border>("VideoHeroArt") ?? inner.FindControl<Border>("HapticsHeroArt"));   // no feature pictures
            if (key == "haptics") return Task.CompletedTask;   // its master is locked in place, without a banner

            // The shell inserts the session banner first in the root panel: a full strip above everything.
            var root = Assert.IsAssignableFrom<Panel>(page.Content);
            var banner = new Border { Height = 30 };
            root.Children.Insert(0, banner);
            HeadlessFrame.Publish(window);
            Assert.Equal(new Rect(0, 0, 1178, 30), In(banner, page));
            Assert.Equal(30, In(inner.FindControl<ScrollViewer>("OptionsScroll")!, page).Top, 1);
            Assert.Equal(30, In(Master(inner), page).Top, 1);
            if (page != inner)
                Assert.True(In(Master(inner), page).Contains(In(page.GetVisualDescendants().OfType<Button>().Single(b => b.Name?.StartsWith("HelpBtn") == true), page)), "the help mark left the button's corner");
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Emis_hints_still_find_their_controls() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Boot();
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            HeadlessFrame.Publish(shell);
            foreach (var (key, module, name) in new[] { ("sub", "subliminal", "SliderPerMin"), ("wipe", "mindwipe", "SliderFreq"), ("drain", "braindrain", "SliderIntensity"), ("ramp", "ramp", "SliderDuration"), ("scheduler", "scheduler", "TxtStart") })
            {
                shell.OpenStudioModule(module);
                HeadlessFrame.Publish(shell);
                Control? aimed = null;
                using var watch = shell.FocusDiscovery(key, _ => { }, aim: (target, _, _) => aimed = target);
                Assert.NotNull(watch);
                for (int i = 0; i < 80 && aimed == null; i++) { System.Threading.Thread.Sleep(10); HeadlessFrame.Publish(shell); }
                Assert.Equal(name, aimed?.Name);
                HeadlessFrame.Publish(shell);
                var scroll = aimed!.GetVisualAncestors().OfType<ScrollViewer>().First(s => s.Name == "OptionsScroll");
                var at = In(aimed!, scroll);
                Assert.True(at.Top >= -1 && at.Bottom <= scroll.Bounds.Height + 1, $"{name} is scrolled out of view: {at}");
            }
        }
        finally { shell.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Pages_in_the_shell() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Environment.GetEnvironmentVariable("CCP_ROWS_DUMP") is not { Length: > 0 } dir) return Task.CompletedTask;
        Boot();
        Directory.CreateDirectory(dir);
        var only = Environment.GetEnvironmentVariable("CCP_ROWS_ONLY")?.Split(',');
        var language = LocalizationManager.Instance.CurrentLanguage;
        var gate = EffectPreview.GateOverride;
        var door = ConditioningControlPanel.Services.SettingsPaletteIndex.WallpaperDoorAvailableProvider;
        ConditioningControlPanel.Services.SettingsPaletteIndex.WallpaperDoorAvailableProvider = () => true;   // as App does
        StreetClock.CalmForTests = true;
        EffectPreview.GateOverride = () => (MotionLevel.Full, false, true, true);
        LocalizationManager.Instance.SetLanguage("en");
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            void Shot(string key, string name, double w, double h, double scale, double at, bool open = false)
            {
                shell.Width = w; shell.Height = h;
                HeadlessFrame.Publish(shell);
                shell.OpenStudioModule(key);
                HeadlessFrame.Publish(shell);
                var host = shell.StudioRack!.HostFor(key)!;
                var page = key == "haptics" ? (UserControl)host : Inner((UserControl)((ScrollViewer)host).Content!);
                if (open)
                {
                    foreach (var f in page.GetLogicalDescendants().OfType<MoreFold>()) f.IsOpen = true;
                    foreach (var d in page.GetLogicalDescendants().OfType<Expander>()) d.IsExpanded = true;
                    foreach (var s in page.GetLogicalDescendants().OfType<OptionSection>()) s.IsOpen = true;
                    for (int i = 0; i < 40; i++) { System.Threading.Thread.Sleep(10); HeadlessFrame.Publish(shell); }
                }
                HeadlessFrame.Publish(shell);
                System.Threading.Thread.Sleep(150);
                shell.StudioRack!.StepFx();   // the page fade, whose timer does not run here
                (page.FindControl<ScrollViewer>("OptionsScroll") ?? page.GetVisualDescendants().OfType<ScrollViewer>().First()).Offset = new Vector(0, at);
                HeadlessFrame.Publish(shell);
                if (page.GetVisualDescendants().OfType<EffectPreview>().FirstOrDefault() is { } preview)
                {
                    for (int i = 0; i < 70; i++) preview.SceneInstance?.Tick(1 / 30d);
                    preview.Repaint();
                }
                HeadlessFrame.Publish(shell);
                // Fold cards wear a glow effect, which RenderTargetBitmap draws at the wrong place inside a scaled part:
                // the compositor's own frame is what the window shows.
                if (key == "haptics") { using var frame = shell.CaptureRenderedFrame(); frame!.Save(Path.Combine(dir, $"{key}-{name}.png"), PngBitmapEncoderOptions.Default); return; }
                using var bmp = new RenderTargetBitmap(new PixelSize((int)(w * scale), (int)(h * scale)), new Vector(96 * scale, 96 * scale));
                bmp.Render(shell);
                bmp.Save(Path.Combine(dir, $"{key}-{name}.png"), PngBitmapEncoderOptions.Default);
            }
            const double End = 99999;
            foreach (var code in only == null || only.Contains("haptics") ? new[] { "en", "de" } : [])
            {
                // Every drawer of the long page at once.
                var tall = new HapticsTabView();
                var window = new Window { Width = 1178, Height = 4300, Content = tall };
                window.Show();
                LocalizationManager.Instance.SetLanguage(code);
                HeadlessFrame.Publish(window);
                OpenAll(tall, window);
                using (var frame = window.CaptureRenderedFrame()) frame!.Save(Path.Combine(dir, $"haptics-whole-{code}.png"), PngBitmapEncoderOptions.Default);
                window.Close();
            }
            LocalizationManager.Instance.SetLanguage("en");
            foreach (var key in Keys.Where(k => only == null || only.Contains(k)))
            {
                Shot(key, "1280-top", 1280, 800, 1.5, 0);
                Shot(key, "1280-bottom", 1280, 800, 1.5, End);
                Shot(key, "min-top", 1131, 620, 1.5, 0);
                Shot(key, "min-bottom", 1131, 620, 1.5, End);
                Shot(key, "max-top", 2464, 1486, 1, 0);
                Shot(key, "max-bottom", 2464, 1486, 1, End);
                Shot(key, "open-top", 1280, 800, 1.5, 0, open: true);
                Shot(key, "open-middle", 1280, 800, 1.5, 480);
                Shot(key, "open-bottom", 1280, 800, 1.5, End);
                LocalizationManager.Instance.SetLanguage("de");
                Shot(key, "de-top", 1280, 800, 1.5, 0);
                Shot(key, "de-middle", 1280, 800, 1.5, 480);
                Shot(key, "de-bottom", 1280, 800, 1.5, End);
                LocalizationManager.Instance.SetLanguage("en");
            }
        }
        finally
        {
            EffectPreview.GateOverride = gate;
            ConditioningControlPanel.Services.SettingsPaletteIndex.WallpaperDoorAvailableProvider = door;
            StreetClock.CalmForTests = null;
            shell.Close();
            LocalizationManager.Instance.SetLanguage(language);
        }
        return Task.CompletedTask;
    });
}
