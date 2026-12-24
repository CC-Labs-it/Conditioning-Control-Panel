using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls.Rows;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Avalonia.Views.Windows.Street;
using ConditioningControlPanel.Controls.Preview;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The Flash Images page in the roomy look (owner 2026-12-24): a landscape preview that stays in view while
/// the options scroll, options in two columns with their control beside the name, everything a quarter bigger.
/// CCP_ROWS_DUMP=dir also writes the page in the real shell at the sizes the owner uses.
/// </summary>
public sealed class FlashRoomyPageTests
{
    private static void Boot()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        _ = CorePaths.UserData;
    }

    private static FlashFeatureControl Show(double width, double height, out Window window)
    {
        Boot();
        LocalizationManager.Instance.SetLanguage("en");
        var page = new FlashFeatureControl();
        window = new Window { Width = width, Height = height, Content = page };
        window.Show();
        HeadlessFrame.Publish(window);
        return page;
    }

    private static Rect In(Visual part, Visual page) => new Rect(part.Bounds.Size).TransformToAABB(part.TransformToVisual(page)!.Value);

    [Fact]
    public Task The_preview_fills_its_side_and_stays_while_the_options_scroll() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var page = Show(1178, 532, out var window);
        try
        {
            var card = page.FindControl<Border>("SideArt")!;
            Assert.True(Assert.IsType<EffectPreview>(card.Child).WholeDesktop);
            var scroll = page.FindControl<ScrollViewer>("OptionsScroll")!;
            var before = In(card, page);
            // It reaches down to the end of the options (owner, 2026-12-24), from a 16:9 screen up to a square one.
            Assert.InRange(before.Width / before.Height, 1, 16 / 9d + .01);
            Assert.True(before.Width > 480 && before.Bottom is > 528 and <= 533, before.ToString());
            Assert.Equal(400 / 3d, RoomyPage.PreviewHeight(400, 100));
            Assert.Equal(180, RoomyPage.PreviewHeight(400, 180));
            Assert.Equal(300, RoomyPage.PreviewHeight(400, 300));
            Assert.Equal(400, RoomyPage.PreviewHeight(400, 900));
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height + 100);
            scroll.Offset = new Vector(0, 9999);
            HeadlessFrame.Publish(window);
            Assert.True(scroll.Offset.Y > 100);
            Assert.Equal(before, In(card, page));
            Assert.True(In(page.FindControl<CheckBox>("ChkEnable")!, page).Bottom < before.Top);
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Options_stand_in_two_columns_a_quarter_bigger_with_the_control_beside_the_name() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var page = Show(1178, 532, out var window);
        try
        {
            var cells = page.GetVisualDescendants().OfType<RowCell>().Where(c => c.IsEffectivelyVisible).ToList();
            Assert.True(cells.Count >= 9, $"{cells.Count} cells");
            Assert.Equal(2, cells.Take(9).Select(c => Math.Round(In(c, page).Left)).Distinct().Count());
            foreach (var cell in cells)
            {
                var label = cell.Children.OfType<RowLabel>().Single();
                var control = cell.Children.Single(c => c is Slider or CheckBox or ComboBox);
                Rect text = In(label.TextPart, page), at = In(control, page), box = In(cell, page);
                Assert.True(at.Right <= box.Right + 1 && text.Right <= box.Right + 1, $"{label.ShownText} runs out of its cell");
                Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(control)), $"{label.ShownText} has no spoken name");
                if (control is CheckBox) Assert.InRange(at.Left - In(label, page).Right, 0, 24);
            }
            var row = cells[0].Children.OfType<RowLabel>().Single().TextPart;
            Assert.Equal(20, row.FontSize * page.FindControl<Slider>("SliderFrequency")!.TransformToVisual(page)!.Value.M11, 1);
            var groove = page.FindControl<Slider>("SliderFrequency")!.GetVisualDescendants().OfType<Border>().First(b => b.Name == "TrackGroove");
            Assert.InRange(In(groove, page).Height, 10, 12);
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(900, true, 1)]
    [InlineData(701, true, 1)]
    [InlineData(699, false, 2)]
    [InlineData(520, false, 1)]
    public Task A_narrow_page_drops_the_preview_then_the_second_column(double width, bool preview, int columns) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var page = Show(width, 600, out var window);
        try
        {
            Assert.Equal(preview, In(page.FindControl<Border>("SideArt")!, page).Width > 200);
            var scroll = page.FindControl<ScrollViewer>("OptionsScroll")!;
            var enable = In(page.FindControl<CheckBox>("ChkEnable")!, page);
            Assert.True(enable.Right <= width && enable.Width > 50);
            Assert.True(preview || In(scroll, page).Top > enable.Bottom, "the title card is under the options");
            var cells = page.GetVisualDescendants().OfType<RowCell>().Where(c => c.IsEffectivelyVisible).Take(4);
            Assert.Equal(columns, cells.Select(c => Math.Round(In(c, page).Left)).Distinct().Count());
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Every_option_is_still_there_and_the_lock_banner_sits_on_top() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var page = Show(1178, 532, out var window);
        try
        {
            // The counts of the page before the new look.
            var all = page.GetLogicalDescendants().OfType<Control>().Where(c => c.Name is { } n && (n.StartsWith("Chk") || n.StartsWith("Slider") || n.StartsWith("Cmb"))).ToList();
            Assert.Equal(24, all.Count);
            Assert.Equal(26, page.GetLogicalDescendants().OfType<RowLabel>().Count());
            Assert.Equal(new[] { "flash.basics", "flash.clicking", "flash.extras", "flash.gaze" }, page.GetLogicalDescendants().OfType<OptionSection>().Select(s => s.Key));

            // Tab walks the options as they read: left, right, next line.
            var stops = page.GetVisualDescendants().OfType<Control>().Where(c => c is Slider or CheckBox or ComboBox && c.IsEffectivelyVisible && c.IsEffectivelyEnabled && In(c, page).Left < 700).Select(c => In(c, page)).ToList();
            for (int i = 1; i < stops.Count; i++) Assert.True(stops[i].Center.Y > stops[i - 1].Center.Y - 45, $"stop {i} jumps up");

            // The shell inserts the session banner first in the root panel: a full strip above everything.
            var root = Assert.IsType<RoomyPage>(page.Content);
            var banner = new Border { Height = 30 };
            root.Children.Insert(0, banner);
            HeadlessFrame.Publish(window);
            Assert.Equal(new Rect(0, 0, 1178, 30), In(banner, page));
            Assert.Equal(30, In(page.FindControl<ScrollViewer>("OptionsScroll")!, page).Top, 1);
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_slider_outside_the_roomy_rows_keeps_its_look() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Boot();
        var plain = new Slider();
        var window = new Window { Width = 400, Height = 200, Content = plain };
        try
        {
            window.Show();
            HeadlessFrame.Publish(window);
            Assert.Equal(3, plain.GetVisualDescendants().OfType<Border>().First(b => b.Name == "TrackGroove").Bounds.Height);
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
            foreach (var (key, name) in new[] { ("flash", "SliderFrequency"), ("center", "ChkFlashAvoidCenter") })
            {
                shell.OpenStudioModule("flash");
                HeadlessFrame.Publish(shell);
                Control? aimed = null;
                using var watch = shell.FocusDiscovery(key, _ => { }, aim: (target, _, _) => aimed = target);
                Assert.NotNull(watch);
                for (int i = 0; i < 80 && aimed == null; i++) { System.Threading.Thread.Sleep(10); HeadlessFrame.Publish(shell); }
                Assert.Equal(name, aimed?.Name);
                HeadlessFrame.Publish(shell);
                var scroll = aimed!.FindAncestorOfType<ScrollViewer>()!;
                var at = In(aimed!, scroll);
                Assert.True(at.Top >= -1 && at.Bottom <= scroll.Bounds.Height + 1, $"{name} is scrolled out of view: {at}");
            }
        }
        finally { shell.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Page_in_the_shell() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Environment.GetEnvironmentVariable("CCP_ROWS_DUMP") is not { Length: > 0 } dir) return Task.CompletedTask;
        Boot();
        Directory.CreateDirectory(dir);
        var language = LocalizationManager.Instance.CurrentLanguage;
        var gate = EffectPreview.GateOverride;
        var owned = PrizeOwnership.IsGranted;
        StreetClock.CalmForTests = true;
        EffectPreview.GateOverride = () => (MotionLevel.Full, false, true, true);
        LocalizationManager.Instance.SetLanguage("en");
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            void Shot(string name, double w, double h, double scale, Action<FlashFeatureControl>? set = null)
            {
                shell.Width = w; shell.Height = h;
                HeadlessFrame.Publish(shell);
                shell.OpenStudioModule("flash");
                HeadlessFrame.Publish(shell);
                var page = shell.StudioRack!.FindControl<FlashFeatureControl>("PanelFlash")!;
                set?.Invoke(page);
                HeadlessFrame.Publish(shell);
                HeadlessFrame.Publish(shell);
                var preview = page.GetVisualDescendants().OfType<EffectPreview>().Single();
                for (int i = 0; i < 70; i++) preview.SceneInstance?.Tick(1 / 30d);
                preview.Repaint();
                HeadlessFrame.Publish(shell);
                var size = new PixelSize((int)(w * scale), (int)(h * scale));
                using var bmp = new RenderTargetBitmap(size, new Vector(96 * scale, 96 * scale));
                bmp.Render(shell);
                bmp.Save(Path.Combine(dir, name + ".png"), PngBitmapEncoderOptions.Default);
            }
            void Sections(FlashFeatureControl page, bool open)
            {
                foreach (var s in page.GetLogicalDescendants().OfType<OptionSection>()) s.IsOpen = open;
                for (int i = 0; i < 40; i++) { System.Threading.Thread.Sleep(10); HeadlessFrame.Publish(shell); }
            }
            void End(FlashFeatureControl page)
            {
                var v = page.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault(x => x.Name == "OptionsScroll")
                        ?? page.FindAncestorOfType<ScrollViewer>()!;
                v.Offset = new Vector(0, 99999);
            }
            void Top(FlashFeatureControl page)
            {
                var v = page.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault(x => x.Name == "OptionsScroll")
                        ?? page.FindAncestorOfType<ScrollViewer>()!;
                v.Offset = default;
            }
            void Scroll(FlashFeatureControl page, double y) { if (page.FindControl<ScrollViewer>("OptionsScroll") is { } v) v.Offset = new Vector(0, y); }
            Shot("max-top", 2464, 1486, 1);
            Shot("max-bottom", 2464, 1486, 1, End);
            Shot("1280-top", 1280, 800, 1.5, Top);
            Shot("1280-bottom", 1280, 800, 1.5, End);
            Shot("min-top", 1131, 620, 1.5, Top);
            Shot("min-bottom", 1131, 620, 1.5, End);
            Shot("collapsed", 1280, 800, 1.5, p => { Sections(p, false); Top(p); });
            Shot("open-top", 1280, 800, 1.5, p => { Sections(p, true); Top(p); });
            PrizeOwnership.IsGranted = _ => true;
            CoreSettings.Current.FlashMotionStyle = FlashMotionStyle.Mix;
            CoreSettings.Current.SimultaneousImagesRandom = true;
            Shot("owned-top", 1280, 800, 1.5, p => { shell.StudioRack!.FindControl<FlashFeatureControl>("PanelFlash"); Top(p); });
            Shot("owned-extras", 1280, 800, 1.5, p => Scroll(p, 560));
            Shot("owned-v2", 1280, 800, 1.5, p => Scroll(p, 950));
            Shot("owned-bottom", 1280, 800, 1.5, End);
            foreach (var lang in new[] { "de", "ru" })
            {
                LocalizationManager.Instance.SetLanguage(lang);
                Shot(lang + "-top", 1280, 800, 1.5, Top);
                Shot(lang + "-middle", 1280, 800, 1.5, p => Scroll(p, 620));
                Shot(lang + "-v2", 1280, 800, 1.5, p => Scroll(p, 1000));
                Shot(lang + "-bottom", 1280, 800, 1.5, End);
            }
        }
        finally
        {
            CoreSettings.Current.FlashMotionStyle = FlashMotionStyle.Still;
            CoreSettings.Current.SimultaneousImagesRandom = false;
            PrizeOwnership.IsGranted = owned;
            EffectPreview.GateOverride = gate;
            StreetClock.CalmForTests = null;
            shell.Close();
            LocalizationManager.Instance.SetLanguage(language);
        }
        return Task.CompletedTask;
    });
}
