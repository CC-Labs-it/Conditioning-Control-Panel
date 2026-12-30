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
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// ccp-bugs #1466 on the Avalonia head (WPF d0cb3d2029, PresetsTabRowsRenderTests
/// .Many_presets_never_squeeze_the_sessions_list): a long preset list scrolls inside its own rail,
/// so the session list keeps three rows and half a fourth at the default panel size (two at a short
/// one), and once the rail scrolls more presets cost the list nothing. Stills at 3, 12 and 30 own
/// presets go to C:/Projects/ccp-p9-proof/q3/ when C:/Projects exists.
/// </summary>
public sealed class PresetsChipRailTests
{
    private const string ProofDir = "C:/Projects/ccp-p9-proof/q3";

    [Fact]
    public void Rail_cap_matches_wpf_numbers()
    {
        Assert.Equal(45, PresetsTabView.ChipLine);
        Assert.Equal(171, PresetsTabView.SessionListFloor);
        // Room to spare: the rail may take everything the furniture and the floor leave.
        Assert.Equal(800 - 100 - 120 - 60 - 171, PresetsTabView.ChipRailMax(800, 100, 120, 60));
        // No room: never under one line of chips.
        Assert.Equal(PresetsTabView.ChipLine, PresetsTabView.ChipRailMax(400, 100, 120, 60));
    }

    [Theory]
    [InlineData(790.0, 3)]
    [InlineData(600.0, 2)]
    public Task Many_presets_never_squeeze_the_sessions_list(double height, int rowsWanted) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var settings = CoreSettings.Current;
        var saved = settings.UserPresets.ToList();
        double capped = -1;
        try
        {
            foreach (int extra in new[] { 0, 10, 25, 45 })
            {
                Seed(settings, extra);
                var (window, view) = Paint(1200, height);
                try
                {
                    var list = view.FindControl<ScrollViewer>("SessionRackScroller")!;
                    var rail = view.FindControl<ScrollViewer>("PresetChipsScroller")!;
                    var chips = view.FindControl<WrapPanel>("PresetCardsPanel")!;
                    Assert.True(list.Viewport.Height >= rowsWanted * 49 - 5,
                        $"{extra} extra presets at {height:0} px: the session list is {list.Viewport.Height:0} px tall (want {rowsWanted} rows)");
                    // The rail scrolls instead of pushing: every chip is still in it, and never less
                    // than one whole line of chips shows.
                    Assert.True(chips.Children.OfType<Border>().Count(b => b.Tag is string) >= 5 + extra);
                    Assert.True(rail.Viewport.Height >= PresetsTabView.ChipLine - 0.5, $"chip rail is {rail.Viewport.Height:0} px");
                    double scrollable = rail.Extent.Height - rail.Viewport.Height;
                    // The seven presets a player starts with fit whole at the default size: no scroll.
                    if (extra == 0 && height == 790) Assert.True(scrollable <= 0.5, $"rail scrolls {scrollable:0} px with no extra presets");
                    // Once the rail scrolls, more presets cost the list nothing at all.
                    if (scrollable > 0.5)
                    {
                        if (capped < 0) capped = list.Viewport.Height;
                        else Assert.Equal(capped, list.Viewport.Height, 0.5);
                    }
                }
                finally { window.Close(); Dispatcher.UIThread.RunJobs(); }
            }
            Assert.True(capped > 0, $"the chip rail never scrolled at {height:0} px");
        }
        finally { settings.UserPresets.Clear(); settings.UserPresets.AddRange(saved); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Rail_refits_when_the_window_shrinks_and_grows() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var settings = CoreSettings.Current;
        var saved = settings.UserPresets.ToList();
        try
        {
            Seed(settings, 30);
            var (window, view) = Paint(1200, 1000);
            try
            {
                var list = view.FindControl<ScrollViewer>("SessionRackScroller")!;
                var rail = view.FindControl<ScrollViewer>("PresetChipsScroller")!;
                double tallRail = rail.Viewport.Height;
                foreach (var h in new[] { 700.0, 620.0, 900.0, 1100.0 })
                {
                    window.Height = h;
                    Settle();
                    Assert.True(list.Viewport.Height >= PresetsTabView.SessionListFloor - 1 || rail.Viewport.Height <= PresetsTabView.ChipLine + 0.5,
                        $"at {h:0} px the list is {list.Viewport.Height:0} px and the rail {rail.Viewport.Height:0} px");
                    Assert.Equal(PresetsTabView.WholeLines(PresetsTabView.ChipRailMax(view.FindControl<Grid>("RackColumn")!.Bounds.Height,
                        view.FindControl<Border>("PresetsZone")!.DesiredSize.Height - rail.DesiredSize.Height,
                        view.FindControl<Border>("SessionsZone")!.DesiredSize.Height - list.DesiredSize.Height,
                        view.FindControl<Border>("TakeawayZone")!.DesiredSize.Height)), rail.MaxHeight, 0.5);
                }
                // Grown back past the first size: the rail is given its room back.
                Assert.True(rail.Viewport.Height >= tallRail - 0.5);
            }
            finally { window.Close(); Dispatcher.UIThread.RunJobs(); }
        }
        finally { settings.UserPresets.Clear(); settings.UserPresets.AddRange(saved); }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(3)]
    [InlineData(12)]
    [InlineData(30)]
    public Task Stills_of_the_rail(int own) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var settings = CoreSettings.Current;
        var saved = settings.UserPresets.ToList();
        try
        {
            settings.UserPresets.Clear();
            for (int i = 0; i < own; i++)
                settings.UserPresets.Add(new Preset { Id = $"rail-{i}", Name = $"Evening mix {i + 1}", IsDefault = false, FlashEnabled = true, SpiralEnabled = i % 2 == 0 });
            // The tab's entrance stagger runs on the animation clock: step it to the end so the
            // still shows every row as a player sees it once the tab has settled.
            var clock = new TestAnimationClock();
            var view = new PresetsTabView();
            view.Unfold(view.FindControl<WrapPanel>("PresetCardsPanel")!);   // Presets starts folded
            var window = new Window { Width = 1200, Height = 790, Content = view };
            clock.Attach(window);
            window.Show();
            Settle();
            for (int i = 1; i <= 6; i++) { clock.Step(i * 500); Settle(); }
            try
            {
                var list = view.FindControl<ScrollViewer>("SessionRackScroller")!;
                Assert.True(list.Viewport.Height >= 3 * 49 - 5, $"{own} presets: list {list.Viewport.Height:0} px");
                if (!Directory.Exists("C:/Projects")) return Task.CompletedTask;
                Directory.CreateDirectory(ProofDir);
                var size = new PixelSize((int)Math.Ceiling(window.Bounds.Width), (int)Math.Ceiling(window.Bounds.Height));
                using var rtb = new RenderTargetBitmap(size, new Vector(96, 96));
                rtb.Render(window);
                rtb.Save(Path.Combine(ProofDir, $"presets-rail-{own:00}-own.png"));
            }
            finally { window.Close(); Dispatcher.UIThread.RunJobs(); }
        }
        finally { settings.UserPresets.Clear(); settings.UserPresets.AddRange(saved); }
        return Task.CompletedTask;
    });

    /// <summary>Two seeded presets (as the WPF test) plus <paramref name="extra"/> more.</summary>
    private static void Seed(AppSettings settings, int extra)
    {
        settings.UserPresets.Clear();
        settings.UserPresets.Add(new Preset { Id = "seed-late", Name = "Late night drift", IsDefault = false, MandatoryVideosEnabled = true, SpiralEnabled = true });
        settings.UserPresets.Add(new Preset { Id = "seed-desk", Name = "Desk hours", IsDefault = false, FlashEnabled = true, SubliminalEnabled = true });
        for (int i = 0; i < extra; i++)
            settings.UserPresets.Add(new Preset { Id = $"seed-extra-{i}", Name = $"Evening mix {i + 1}", IsDefault = false, FlashEnabled = true });
    }

    private static (Window Window, PresetsTabView View) Paint(double width, double height)
    {
        var view = new PresetsTabView();
        view.Unfold(view.FindControl<WrapPanel>("PresetCardsPanel")!);   // Presets starts folded
        var window = new Window { Width = width, Height = height, Content = view };
        window.Show();
        Settle();
        return (window, view);
    }

    private static void Settle()
    {
        for (int i = 0; i < 4; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
        Dispatcher.UIThread.RunJobs();
    }

    private static void Setup()
    {
        if (Application.Current is null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }
}
