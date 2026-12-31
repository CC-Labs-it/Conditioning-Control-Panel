using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls.Rows;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.UI;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>Owner, 2026-12-24: Studio's strip keeps the Effects Rack and one big "Presets and sessions" button
/// (Haptics and Scheduler and Ramp are rows of the rack), and every rack row wears its neon sign on every mod.
/// With CCP_ROWS_DUMP set the strip and the rack are drawn for the eye check.</summary>
public sealed class StudioMenuTests
{
    private static readonly string[] Rows =
    {
        "flash", "video", "subliminal", "spiral", "pinkfilter", "visuals", "bubbles", "bubblecount",
        "lockcard", "bouncingtext", "mindwipe", "braindrain", "haptics", "scheduler", "ramp",
    };

    [Fact]
    public Task The_strip_is_the_rack_and_one_big_presets_door() => Run(BuiltInMods.CCPDefaultId, 1400, (shell, rack) =>
    {
        var strip = shell.PageStrip!;
        Assert.Equal(new[] { "studio", "presets" }, strip.PillKeys);
        Assert.Equal(new[] { "presets" }, NavSections.AllTabs.Where(t => t.Big).Select(t => t.Key));
        Button pill = strip.PillFor("studio")!, door = strip.PillFor("presets")!;
        Assert.Equal("Presets and sessions", strip.Part("presets")!.Label.Text);
        Assert.Equal("Presets", Loc.Get("tab_presets"));
        Assert.True(door.Bounds.Height >= pill.Bounds.Height + 8, $"{door.Bounds.Height} against {pill.Bounds.Height}");
        Assert.True(door.Bounds.Width > pill.Bounds.Width * 1.4, $"{door.Bounds.Width} against {pill.Bounds.Width}");
        Assert.True(door.Bounds.Height <= strip.Track.Bounds.Height); // the header keeps its height
        Assert.True(Left(door, strip) > Left(strip.Track, strip) + strip.Track.Bounds.Width);

        // Both rows keep their keys, their crumb and their memory; the rack's pill lights for them.
        foreach (var (key, row, page) in new[] { ("haptics", "haptics", "tab_haptics"), ("ramp", "scheduler", "nav_tab_ramp") })
        {
            shell.ShowTab(key);
            Settle(shell);
            Assert.Equal((key, row), (shell.CurrentTab, rack.SelectedRackKey));
            Assert.Equal("studio", strip.ActivePillKey);
            Assert.EndsWith(Loc.Get(page), strip.CrumbText);
            Assert.True(strip.ActiveFill.IsVisible);
            Assert.Equal("studio", strip.HelpShownFor);
            Assert.Equal(key, MainShellWindow.NavLastTabFor("studio"));
            shell.ShowTab("settings");
            shell.FindControl<Button>("DoorStudio")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(shell);
            Assert.Equal((key, row), (shell.CurrentTab, rack.SelectedRackKey));
        }

        // The strip was rebuilt on the way back from Home.
        (pill, door) = (strip.PillFor("studio")!, strip.PillFor("presets")!);
        // The door lights in place, answers the arrow keys and gives the light back.
        pill.Focus();
        pill.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
        Settle(shell);
        Assert.Equal("presets", shell.CurrentTab);
        Assert.True(door.IsFocused);
        Assert.False(strip.ActiveFill.IsVisible);
        Assert.Equal(NavStripRules.Accent("studio"), ((ISolidColorBrush)strip.Part("presets")!.Fill!.Background!).Color);
        Assert.True(strip.Part("presets")!.Fill!.IsVisible);
        Proof(shell, "strip-presets");
        Settle(shell);
        Proof(shell, "strip-presets-later");
        door.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Left });
        Settle(shell);
        Assert.Equal("studio", shell.CurrentTab);
        Assert.IsNotType<SolidColorBrush>(strip.Part("presets")!.Face.Background);

        // A section without a big door has none, and its tray owns the free column again.
        shell.ShowTab("assets");
        Settle(shell);
        Assert.All(strip.PillKeys, k => Assert.Equal(38, strip.PillFor(k)!.Bounds.Height, 1));
        Assert.Null(strip.PillFor("presets"));
        Proof(shell, "strip-library");
    });

    /// <summary>Every sign lit and at rest, the Wallpaper row's too (its row only shows where wallpapers can run).</summary>
    [Fact]
    public Task Every_sign_draws_lit_and_at_rest() => Run(BuiltInMods.CCPDefaultId, 1131, (shell, _) =>
    {
        var sheet = new StackPanel { Background = new SolidColorBrush(Color.Parse("#0E0B18")), Spacing = 6 };
        foreach (bool lit in new[] { true, false })
        {
            var line = new StackPanel { Orientation = global::Avalonia.Layout.Orientation.Horizontal, Spacing = 6 };
            foreach (var key in Rows.Append("wallpaper"))
                line.Children.Add(new NeonChip(StudioTabView.SignFor(key), StudioTabView.SignSize) { Lit = lit });
            sheet.Children.Add(line);
        }
        var size = new Size(48 * (Rows.Length + 1), 96);
        sheet.Measure(size);
        sheet.Arrange(new Rect(size));
        using var bmp = new RenderTargetBitmap(new PixelSize((int)size.Width * 2, (int)size.Height * 2), new Vector(192, 192));
        bmp.Render(sheet);
        if (Environment.GetEnvironmentVariable("CCP_ROWS_DUMP") is { Length: > 0 } dir)
            bmp.Save(Path.Combine(dir, "signs.png"), PngBitmapEncoderOptions.Default);
    });

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("es")]
    [InlineData("fr")]
    [InlineData("it")]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("pt-BR")]
    [InlineData("ru")]
    [InlineData("zh-CN")]
    public Task The_big_door_fits_the_smallest_window(string lang) => Run(BuiltInMods.CCPDefaultId, 1131, (shell, _) =>
    {
        LocalizationManager.Instance.SetLanguage(lang);
        Settle(shell);
        var strip = shell.PageStrip!;
        var part = strip.Part("presets")!;
        Assert.Equal(Loc.Get("sd_page_title"), part.Label.Text);
        double end = Left(part.Pill, strip) + part.Pill.Bounds.Width;
        Assert.True(end <= Left(strip.HelpButtonForTests, strip), $"{lang}: the door ends at {end}");
        Assert.True(part.Pill.Bounds.Height >= 44, $"{lang}: {part.Pill.Bounds.Height}");
        var corner = part.Label.TranslatePoint(new Point(part.Label.Bounds.Width, 0), part.Pill)!.Value;
        Assert.True(corner.X <= part.Pill.Bounds.Width - 8, $"{lang}: the words end at {corner.X} of {part.Pill.Bounds.Width}");
        if (lang is "de" or "fr") Proof(shell, "narrow-strip-" + lang);
    });

    [Fact]
    public Task Snow_rests_on_the_sign_and_a_screen_reader_pick_opens_the_page() => Run(BuiltInMods.CCPDefaultId, 1131, (shell, rack) =>
    {
        rack.OnTabShown();
        rack.FocusRackEntry("flash");
        Settle(shell);
        var row = rack.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Tag as string == "bubbles");
        var ground = ConditioningControlPanel.Avalonia.Views.Overlays.SnowSilhouette.Measure(row);
        Assert.NotNull(ground);
        var sign = rack.SignsFor("bubbles").Strip!;
        double end = sign.TranslatePoint(new Point(sign.Bounds.Width, 0), row)!.Value.X;
        Assert.Contains(ground!, y => !float.IsNaN(y));
        Assert.All(ground!.Skip((int)Math.Ceiling(end) + 2), y => Assert.True(float.IsNaN(y)));

        var peer = global::Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(row);
        ((global::Avalonia.Automation.Provider.ISelectionItemProvider)peer).Select();
        Settle(shell);
        Assert.True(row.IsChecked);
        Assert.Equal("bubbles", typeof(StudioTabView).GetField("_selected", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(rack));
    });

    [Theory]
    [InlineData(BuiltInMods.CCPDefaultId, "default")]
    [InlineData(BuiltInMods.SissyHypnoId, "sissy")]
    public Task Every_row_keeps_its_place_with_neon_or_with_pictures(string mod, string name) => Run(mod, 1131, (shell, rack) =>
    {
        var s = CoreSettings.Current;
        NeonIcons.Set(false); // one switch for Home, the side rail and Studio: the chips turn, nothing moves
        foreach (var key in Rows)
        {
            Assert.True(FeaturePictures.Wears(key) && FeaturePictures.Wears(StudioTabView.SignFor(key)), key);
            Assert.Same(FeaturePictures.For(key), FeaturePictures.For(StudioTabView.SignFor(key)));
            Assert.Equal(key is "visuals" or "scheduler" or "ramp", FeaturePictures.For(key) == null);
        }
        (s.FlashEnabled, s.SubliminalEnabled, s.BubblesEnabled, s.BrainDrainEnabled, s.SchedulerEnabled) = (true, true, true, true, false);
        rack.OnTabShown();
        Settle(shell);
        foreach (var key in Rows)
        {
            var (strip, tile) = rack.SignsFor(key);
            Assert.Equal(StudioTabView.SignFor(key), strip!.Key);
            Assert.InRange(strip.Width, 40, 44);
            Assert.Equal(StudioTabView.SignFor(key), (tile ?? strip).Key);
            Assert.NotNull(NeonTile.Chip(strip.Key).Image);
            Assert.Same(NeonTile.Chip(strip.Key).Image, NeonTile.Chip(strip.Key).Image);
        }
        Assert.True(rack.SignsFor("flash").Strip!.Lit && rack.SignsFor("flash").Tile!.Lit);
        Assert.False(rack.SignsFor("scheduler").Strip!.Lit);
        s.FlashEnabled = false;
        Dispatcher.UIThread.RunJobs();
        Assert.False(rack.SignsFor("flash").Strip!.Lit);
        s.FlashEnabled = true;
        Assert.Equal(1.5, rack.SignsFor("haptics").Strip!.BorderThickness.Top);
        Assert.Equal(0, rack.SignsFor("flash").Strip!.BorderThickness.Top);
        Settle(shell);

        // English names stay on one line, marks and all.
        foreach (var key in Rows.Where(k => rack.LabelFor(k)!.IsEffectivelyVisible))
            Assert.True(rack.LabelFor(key)!.Bounds.Height < 30, $"{key} wraps: {rack.LabelFor(key)!.FontSize}, {rack.LabelFor(key)!.Bounds}");
        Rack(shell, rack, "rack-" + name);
        rack.FocusRackEntry("ramp");
        Settle(shell);
        LocalizationManager.Instance.SetLanguage("de");
        Settle(shell);
        Rack(shell, rack, $"rack-{name}-de");
    });

    /// <summary>The window as it opens, then the whole list in one picture.</summary>
    private static void Rack(MainShellWindow shell, StudioTabView rack, string name)
    {
        Proof(shell, name + "-window");
        if (Environment.GetEnvironmentVariable("CCP_ROWS_DUMP") is not { Length: > 0 } dir) return;
        var list = rack.FindControl<StackPanel>("RackList")!;
        var size = list.Bounds.Size;
        using var bmp = new RenderTargetBitmap(new PixelSize((int)(size.Width * 1.5) + 30, (int)(size.Height * 1.5) + 30), new Vector(144, 144));
        using (var dc = bmp.CreateDrawingContext())
        {
            dc.FillRectangle(new SolidColorBrush(Color.Parse("#0E0B18")), new Rect(0, 0, size.Width + 20, size.Height + 20));
            dc.FillRectangle(new VisualBrush(list) { Stretch = Stretch.None }, new Rect(10, 10, size.Width, size.Height));
        }
        bmp.Save(Path.Combine(dir, name + ".png"), PngBitmapEncoderOptions.Default);
    }

    private static double Left(Visual v, Visual to) => v.TranslatePoint(default, to)!.Value.X;

    private static void Settle(MainShellWindow shell)
    {
        Dispatcher.UIThread.RunJobs();
        shell.UpdateLayout();
        HeadlessFrame.Publish(shell);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>The compositor's own frame: an offline render of the shell misplaces animated parts.</summary>
    private static void Proof(MainShellWindow shell, string name)
    {
        if (Environment.GetEnvironmentVariable("CCP_ROWS_DUMP") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        using var frame = shell.CaptureRenderedFrame();
        frame?.Save(Path.Combine(dir, name + ".png"), PngBitmapEncoderOptions.Default);
    }

    private static Task Run(string modId, double width, Action<MainShellWindow, StudioTabView> body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        LocalizationManager.Instance.SetLanguage("en");
        using var coreMods = new CoreModsSnapshot();
        var oldMods = AvApp.Mods;
        if (oldMods is null) AvApp.StartMods();
        var mods = AvApp.Mods!;
        var startId = mods.ActiveModId;
        mods.ActivateMod(modId);
        Dispatcher.UIThread.RunJobs();
        var shell = new MainShellWindow { Width = width, Height = 860 };
        try
        {
            shell.Show();
            shell.ShowTab("studio");
            Settle(shell);
            body(shell, shell.StudioRack!);
        }
        finally
        {
            LocalizationManager.Instance.SetLanguage("en");
            shell.Close();
            if (mods.ActiveModId != startId) mods.ActivateMod(startId);
            Dispatcher.UIThread.RunJobs();
            typeof(AvApp).GetProperty(nameof(AvApp.Mods), BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, oldMods);
        }
        return Task.CompletedTask;
    });
}
