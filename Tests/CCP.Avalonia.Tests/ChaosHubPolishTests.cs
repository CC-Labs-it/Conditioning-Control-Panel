using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Media;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class ChaosHubPolishTests
{
    // WPF ChaosHubWindow.Bench.cs:166-171,196: rank-short bench rows dim to 0.6 with DeeperTip +
    // RankSpecifics hover cards (no inner lock tooltip); unlocked rows sit at 1.0 with item.Line + gold title.
    [Fact]
    public Task Bench_rows_dim_rank_short_and_attach_themed_hover_cards() => Run(() =>
    {
        ChaosMeta.State.RunsCompleted = 10;   // Slipping: ToyPocket1 open, ToyPocket2 needs Devoted (50)
        using var hub = new Hub();
        var host = hub.Window.FindControl<StackPanel>("ImprovementsHost")!;
        var items = ChaosBench.Items.ToList();

        var shortItem = items.Single(i => i.Id == BenchIds.ToyPocket2);
        var openItem = items.Single(i => i.Id == BenchIds.ToyPocket1);
        var shortCard = (Border)host.Children[items.IndexOf(shortItem) + 1];
        var openCard = (Border)host.Children[items.IndexOf(openItem) + 1];

        Assert.Equal(0.6, shortCard.Opacity);
        Assert.Equal(1.0, openCard.Opacity);

        var shortLock = ((Grid)shortCard.Child!).Children[2];
        Assert.Null(ToolTip.GetTip(shortLock));

        var shortLines = TipLines(shortCard);
        Assert.Equal(shortItem.Label, shortLines[0].Text);
        Assert.Equal("she'll sell this to someone deeper.", shortLines[1].Text);
        Assert.Equal(ChaosRanks.RankSpecifics(shortItem.RankNeed!.Value, 10), shortLines[2].Text);
        Assert.Equal(Color.FromRgb(0xFF, 0xD7, 0x00), Assert.IsAssignableFrom<ISolidColorBrush>(shortLines[2].Foreground).Color);

        var openLines = TipLines(openCard);
        Assert.Equal(openItem.Label, openLines[0].Text);
        Assert.Equal(Color.FromRgb(0xE8, 0xB4, 0x43), Assert.IsAssignableFrom<ISolidColorBrush>(openLines[0].Foreground).Color);
        Assert.Equal(openItem.Line, openLines[1].Text);

        var hazyCard = (Border)host.Children[items.Count + 1];
        var hazyLines = TipLines(hazyCard);
        Assert.Equal(ChaosBench.ReservedRows[0], hazyLines[0].Text);
        Assert.Equal("not yet. she hasn't decided what it costs.", hazyLines[1].Text);
    });

    // WPF ChaosHubWindow.xaml.cs:413,462,600-605,730,1250,1333: habit icons/toggles, boon icons
    // (unlocked + rank-locked mystery), pocket/bag tiles, and seen mantras carry ChaosTips cards.
    [Fact]
    public Task Shelf_and_bag_cards_carry_rich_hover_tooltips() => Run(() =>
    {
        var habit = ChaosUpgrades.ById("slow_fuses")!;
        var activeToy = ChaosLifetimeBoons.ById("vibe_popping")!;
        var lockedBoon = ChaosLifetimeBoons.LegacyAll.First(b => b.Category != ChaosBoonCategory.Utility && b.RankFloor > ChaosRank.Slipping);
        var mantra = ChaosBoonPool.All.First(b => !b.IsCurse);

        ChaosMeta.State.RunsCompleted = 10;   // Slipping: starter + Slipping open, deeper boons rank-locked
        ChaosMeta.State.ToyPockets = 1;
        ChaosMeta.State.PurchasedUpgrades.Add(habit.Id);
        ChaosMeta.State.LifetimeBoonLevels[activeToy.Id] = 1;
        ChaosMeta.State.ActiveLifetimeBoons.Add(activeToy.Id);
        ChaosMeta.State.DiscoveredCodexIds.Add("boon:" + mantra.Id);

        using var hub = new Hub();
        var w = hub.Window;

        // Habit row icon + toggle
        var habitsHost = w.FindControl<StackPanel>("HabitsHost")!;
        var habitIndex = ChaosUpgrades.All.ToList().FindIndex(u => u.Id == habit.Id);
        var habitGrid = (Grid)((Border)habitsHost.Children[habitIndex]).Child!;
        var habitIconTip = TipLines(habitGrid.Children[0]);
        Assert.Equal(habit.Name, habitIconTip[0].Text);
        Assert.Equal(habit.Desc, habitIconTip[1].Text);
        if (!string.IsNullOrWhiteSpace(habit.Flavor))
            Assert.Contains(habitIconTip, t => t.Text == habit.Flavor && t.FontStyle == FontStyle.Italic);

        var habitToggle = ((StackPanel)habitGrid.Children[2]).Children.OfType<Button>().Single();
        var toggleTip = TipLines(habitToggle);
        Assert.Equal(habit.Name, toggleTip[0].Text);
        Assert.Contains("switched on", toggleTip[1].Text);

        // Unlocked boon row icon (name + level, desc, flavor, gold capstone)
        var skillsHost = w.FindControl<StackPanel>("BoonHostSkills")!;
        var skillBoons = ChaosLifetimeBoons.LegacyAll.Where(b => b.Category == ChaosBoonCategory.Skill).ToList();
        var toyGrid = (Grid)((Border)skillsHost.Children[skillBoons.FindIndex(b => b.Id == activeToy.Id)]).Child!;
        var toyIconTip = TipLines(toyGrid.Children[0]);
        Assert.Equal($"{activeToy.Name} · L1", toyIconTip[0].Text);
        Assert.Equal(activeToy.Desc, toyIconTip[1].Text);
        if (!string.IsNullOrWhiteSpace(activeToy.Flavor))
            Assert.Contains(toyIconTip, t => t.Text == activeToy.Flavor && t.FontStyle == FontStyle.Italic);
        if (!string.IsNullOrWhiteSpace(activeToy.CapstoneDesc))
            Assert.Contains(toyIconTip, t => t.Text == "max: " + activeToy.CapstoneDesc
                && Assert.IsAssignableFrom<ISolidColorBrush>(t.Foreground).Color == Color.FromRgb(0xFF, 0xD7, 0x00));

        // Rank-locked boon row icon (mystery ? ? ? + RankLockedTip + RankSpecifics) and disabled held button
        var lockedHost = w.FindControl<StackPanel>(lockedBoon.Category == ChaosBoonCategory.Skill ? "BoonHostSkills" : "BoonHostAccessories")!;
        var lockedList = ChaosLifetimeBoons.LegacyAll.Where(b => b.Category == lockedBoon.Category).ToList();
        var lockedGrid = (Grid)((Border)lockedHost.Children[lockedList.FindIndex(b => b.Id == lockedBoon.Id)]).Child!;
        var lockedIconTip = TipLines(lockedGrid.Children[0]);
        Assert.Equal("? ? ?", lockedIconTip[0].Text);
        Assert.Equal(ChaosRanks.RankLockedTip, lockedIconTip[1].Text);
        Assert.Equal(ChaosRanks.RankSpecifics(lockedBoon.RankFloor, 10), lockedIconTip[2].Text);
        Assert.DoesNotContain(lockedIconTip, t => t.Text == lockedBoon.Name || t.Text == lockedBoon.Desc);
        var heldBtn = ((StackPanel)lockedGrid.Children[2]).Children.OfType<Button>().Single();
        Assert.True(ToolTip.GetShowOnDisabled(heldBtn));

        // Pocket tile & bag tile carry rich ChaosTips cards
        var pocketGroup = (StackPanel)w.FindControl<StackPanel>("PocketSlotsHost")!.Children[0];
        var pocketRow = (StackPanel)pocketGroup.Children[1];
        var pocketTip = TipLines(pocketRow.Children[0]);
        Assert.Equal($"{activeToy.Name} · L1", pocketTip[0].Text);
        Assert.Equal(activeToy.Desc, pocketTip[1].Text);
        Assert.Contains(pocketTip, t => t.Text == "click to unequip");

        var bagTile = w.FindControl<Panel>("TilesSkills")!.Children[skillBoons.FindIndex(b => b.Id == activeToy.Id)];
        var bagTip = TipLines(bagTile);
        Assert.Equal($"{activeToy.Name} · L1", bagTip[0].Text);
        Assert.Contains(bagTip, t => t.Text == "click to unequip");

        // Seen mantra row carries rich ChaosTips card including flavor
        var mantrasHost = w.FindControl<StackPanel>("MantrasHost")!;
        var mantraCard = mantrasHost.Children[ChaosBoonPool.All.IndexOf(mantra)];
        var mantraTip = TipLines(mantraCard);
        Assert.Equal(mantra.Name, mantraTip[0].Text);
        Assert.Equal(mantra.Desc, mantraTip[1].Text);
        if (!string.IsNullOrWhiteSpace(mantra.Flavor))
            Assert.Contains(mantraTip, t => t.Text == mantra.Flavor && t.FontStyle == FontStyle.Italic);
        Assert.Contains(mantraTip, t => t.Text == "click to whisper it on the way down.");
    });

    // WPF ChaosHubWindow.xaml.cs:1378-1396,1434-1455,1494-1534: seen codex rows resolve bubble art
    // via ChaosArt, fall back to the glyph when art is absent, attach ChaosTips, and never leak unseen art.
    [Fact]
    public Task Codex_bubble_entries_render_art_fallback_to_glyph_and_hide_unseen() => Run(() =>
    {
        var flash = ChaosBubbleVariants.All.First(v => v.Id == "flash");
        ChaosMeta.State.DiscoveredCodexIds.Add("bubble:flash");
        ChaosMeta.State.DiscoveredCodexIds.Add("bubble:darter");

        static (Border Flash, Border Darter, Border Golden) CodexRows(ChaosHubWindow w)
        {
            var host = w.FindControl<StackPanel>("DiaryHost")!;
            int metIdx = host.Children.ToList().FindIndex(c => c is TextBlock tb && tb.Text == "WHAT YOU'VE MET");
            int firstBubble = metIdx + 1;
            int flashOffset = ChaosBubbleVariants.All.ToList().FindIndex(v => v.Id == "flash");
            int extrasStart = firstBubble + ChaosBubbleVariants.All.Count;
            return (
                (Border)host.Children[firstBubble + flashOffset],
                (Border)host.Children[extrasStart],       // darter = White Rabbit
                (Border)host.Children[extrasStart + 1]    // golden = Lucky Bubble
            );
        }

        static Control RowIcon(Border row) => ((StackPanel)row.Child!).Children[0];

        // 1. Shipped bubble art resolves for seen entries; unseen stays hidden ("?") without art or tooltip.
        ChaosArt.ResetForTest();
        using (var hub = new Hub())
        {
            var (flashRow, darterRow, goldenRow) = CodexRows(hub.Window);

            var flashIcon = RowIcon(flashRow);
            var flashImg = Assert.Single(flashIcon.GetLogicalDescendants().OfType<Image>());
            Assert.NotNull(flashImg.Source);
            var flashTip = TipLines(flashIcon);
            Assert.Equal(flash.Name, flashTip[0].Text);
            Assert.Equal(ChaosBubbleVariants.DescriptionFor("flash"), flashTip[1].Text);

            var darterIcon = RowIcon(darterRow);
            var darterImg = Assert.Single(darterIcon.GetLogicalDescendants().OfType<Image>());
            Assert.NotNull(darterImg.Source);
            var darterTip = TipLines(darterIcon);
            Assert.Equal("White Rabbit", darterTip[0].Text);

            var goldenIcon = RowIcon(goldenRow);
            Assert.Empty(goldenIcon.GetLogicalDescendants().OfType<Image>());
            Assert.Equal("?", Assert.Single(goldenIcon.GetLogicalDescendants().OfType<TextBlock>()).Text);
            Assert.Contains(goldenRow.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "???");
            Assert.Null(ToolTip.GetTip(goldenIcon));
        }

        // 2. When no art exists under the configured roots, seen entries fall back to IconGlyph.
        var emptyDir = Path.Combine(Path.GetTempPath(), "ccp-codex-empty-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(emptyDir);
        try
        {
            ChaosArt.ResetForTest();
            ChaosArt.RootsOverride = () => new[] { emptyDir };
            using var hub = new Hub();
            var (flashRow, _, _) = CodexRows(hub.Window);
            var flashIcon = RowIcon(flashRow);
            Assert.Empty(flashIcon.GetLogicalDescendants().OfType<Image>());
            Assert.Single(flashIcon.GetLogicalDescendants().OfType<IconGlyph>());
            Assert.Equal(flash.Name, TipLines(flashIcon)[0].Text);
        }
        finally
        {
            ChaosArt.ResetForTest();
            Directory.Delete(emptyDir, true);
        }
    });

    private static List<TextBlock> TipLines(Control target)
    {
        var chrome = Assert.IsType<ToolTip>(ToolTip.GetTip(target));
        Assert.Equal(Color.FromArgb(0xF2, 0x15, 0x12, 0x26), Assert.IsType<SolidColorBrush>(chrome.Background).Color);
        Assert.Equal(Color.FromArgb(0x55, 0xFF, 0x69, 0xB4), Assert.IsType<SolidColorBrush>(chrome.BorderBrush).Color);
        Assert.Equal(250, ToolTip.GetShowDelay(target));
        return Assert.IsType<StackPanel>(chrome.Content).Children.OfType<TextBlock>().ToList();
    }

    private static Task Run(Action test) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var oldRendering = global::ConditioningControlPanel.Avalonia.RenderProof.Rendering;
        var oldState = ChaosMeta.State;
        var stateProp = typeof(ChaosMeta).GetProperty(nameof(ChaosMeta.State))!;
        global::ConditioningControlPanel.Avalonia.RenderProof.Rendering = true;
        stateProp.SetValue(null, new ChaosMetaState());
        try
        {
            test();
        }
        finally
        {
            global::ConditioningControlPanel.Avalonia.RenderProof.Rendering = oldRendering;
            ChaosArt.ResetForTest();
            stateProp.SetValue(null, oldState);
        }
        Assert.Same(oldState, ChaosMeta.State);
        return Task.CompletedTask;
    });

    private sealed class Hub : IDisposable
    {
        public ChaosHubWindow Window { get; } = new();
        public void Dispose() => Window.Close();
    }
}
