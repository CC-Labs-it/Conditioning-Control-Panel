using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Services.Prizes;
using ConditioningControlPanel.Services.Prizes.AccountLooks;
using ConditioningControlPanel.SuperCore;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Row prize-worn-looks, wave H lane h1 (WPF Controls/LookRow.cs, Services/Prizes/LookWardrobe.cs; ported from
/// WPF LookWardrobeTests): the Studio look rows list every out look in shelf order, owned ones wear on click (the chip
/// presses in at once), unowned ones stay locked with their price and open the shop on that item, a gift shows only to
/// its owner, and Two-tone not owned is one locked chip. CCP_TEST_EVIDENCE_DIR writes look-rows-*.png.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class LookRowSlotsTests
{
    /// <summary>A store a test fills by hand (WPF LookWardrobeTests.FakeStore).</summary>
    internal sealed class FakeStore : ILookStore
    {
        public readonly HashSet<string> Owned = new(StringComparer.Ordinal);
        public readonly Dictionary<string, string?> Worn = new(StringComparer.Ordinal);
        public readonly List<(string, string?)> Equips = new();
        public bool Owns(string itemId) => Owned.Contains(itemId);
        string? ILookStore.Worn(string slot) => Worn.TryGetValue(slot, out var v) ? v : null;
        public bool Equip(string slot, string? itemId) { Equips.Add((slot, itemId)); Worn[slot] = itemId; WornLooks.Raise(slot); return true; }
    }

    internal static T With<T>(ILookStore store, Func<T> body)
    {
        var was = (LookWardrobe.Store, LookWardrobe.Settings, LookWardrobe.Save);
        var settings = new ConditioningControlPanel.Models.AppSettings();
        LookWardrobe.Store = store;
        LookWardrobe.Settings = () => settings;
        LookWardrobe.Save = () => { };
        try { return body(); }
        finally { (LookWardrobe.Store, LookWardrobe.Settings, LookWardrobe.Save) = was; }
    }

    private static void With(ILookStore store, Action body) => With(store, () => { body(); return 0; });

    [Fact]
    public void Free_only_owns_and_wears_the_free_rows_and_lists_the_rest_locked()
    {
        With(new FreeOnlyLookStore(), () =>
        {
            foreach (var slot in new[] { "bubble", "card", "behind", "word" })
            {
                var c = LookWardrobe.Choices(slot);
                Assert.Equal(WornLooks.DefaultOf(slot), c[0].Id);
                Assert.True(c[0].Owned && c[0].Worn);
                Assert.True(c.Count > 1);
                Assert.All(c.Skip(1).Where(x => x.Id != LookWardrobe.FreeBaubles), x => Assert.False(x.Owned || x.Worn));
                Assert.All(c.Where(x => !x.Owned), x => Assert.True(x.Price > 0));
                Assert.False(LookWardrobe.Wear(slot, c[^1].Id));
                Assert.True(LookWardrobe.Wear(slot, c[0].Id));
            }
            Assert.DoesNotContain(LookWardrobe.Choices("card"), c => c.Gift);   // a gift is never listed locked
            Assert.False(LookWardrobe.TwoToneOwned);
            LookWardrobe.TwoToneOn = true;
            Assert.False(LookWardrobe.TwoToneOn);
        });
        Assert.Empty(LookWardrobe.Choices(WornLooks.Fog));   // fog has its own block
    }

    [Fact]
    public void Owned_looks_wear_and_unowned_todo_and_other_slots_are_refused()
    {
        var s = new FakeStore();
        s.Owned.Add("fx.bubble.heart");
        With(s, () =>
        {
            var c = LookWardrobe.Choices("bubble");
            Assert.Equal(new[] { "fx.bubble.soap", LookWardrobe.FreeBaubles, "fx.bubble.marble", "fx.bubble.heart", "fx.bubble.champagne", "fx.bubble.spiral", "fx.bubble.disco", "fx.bubble.frost" }, c.Select(x => x.Id));
            Assert.True(LookWardrobe.Wear("bubble", "fx.bubble.heart"));
            Assert.Equal("fx.bubble.heart", LookWardrobe.Worn("bubble"));
            Assert.Equal("fx.bubble.heart", LookWardrobe.ReadWorn("bubble"));
            Assert.False(LookWardrobe.Wear("bubble", "fx.bubble.disco"));     // not owned
            Assert.False(LookWardrobe.Wear("card", "fx.bubble.heart"));       // another slot
            Assert.False(LookWardrobe.Wear("bubble", "fx.bubble.gum"));       // not out yet
            Assert.True(LookWardrobe.Wear("bubble", "fx.bubble.soap"));
            Assert.Equal(("bubble", (string?)null), s.Equips[^1]);           // the free row = take off
            s.Worn["card"] = "fx.card.lace";                                  // worn but no longer owned: the free row
            Assert.Equal("fx.card.plain", LookWardrobe.Worn("card"));
            LookWardrobe.SecondFogColour = FogLooks.Sky;
            Assert.Equal(FogLooks.DefaultSecond, LookWardrobe.SecondFogColour);
            s.Owned.Add(FogLooks.Twotone);
            LookWardrobe.TwoToneOn = true;
            Assert.True(LookWardrobe.TwoToneOn);
            LookWardrobe.SecondFogColour = FogLooks.Peach;
            Assert.Equal(FogLooks.Peach, LookWardrobe.SecondFogColour);
            Assert.Equal(FogLooks.Peach, LookWardrobe.ReadWorn(WornLooks.Fog2));
        });
    }

    [Fact]
    public void The_gift_band_is_listed_only_when_owned_and_wears_like_a_card_look()
    {
        var s = new FakeStore();
        s.Owned.Add("fx.card.lace");
        With(s, () =>
        {
            Assert.DoesNotContain(LookWardrobe.Choices("card"), c => c.Id == DeckLooks.YearOneRow);
            Assert.False(LookWardrobe.Wear("card", DeckLooks.YearOneRow));
            s.Owned.Add(DeckLooks.YearOneRow);
            var row = LookWardrobe.Choices("card");
            Assert.Equal(DeckLooks.YearOneRow, row[^1].Id);
            Assert.True(row[^1].Gift && row[^1].Owned);
            Assert.True(LookWardrobe.Wear("card", DeckLooks.YearOneRow));
            Assert.Equal(("card", (string?)DeckLooks.YearOneRow), s.Equips[^1]);   // a gift goes up by its id, never as "off"
            Assert.True(LookWardrobe.Choices("card")[^1].Worn);
        });
    }

    /// <summary>WPF optimistic wear through the real account store: the chip presses in before any answer, the effects
    /// read the look at once, and the account store owes the push.</summary>
    [Fact]
    public Task A_wear_from_the_row_presses_the_chip_in_at_once_through_the_account_store() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var oldSource = WornLooks.Source;
        var account = new AccountLookStore(() => "acct-h1", id => id == "cos.fx.card.lace");
        try
        {
            With(account, () =>
            {
                WornLooks.Source = LookWardrobe.ReadWorn;
                var row = new LookRow { Slot = WornLooks.Card };
                var host = new Window { Content = row, Width = 600, Height = 300 };
                host.Show();
                try
                {
                    var lace = Chips(row).Single(b => AutomationProperties.GetName(b) == "Lace");
                    Assert.Equal(LookChips.State.Owned, lace.Tag);
                    lace.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal("fx.card.lace", WornLooks.Get(WornLooks.Card));   // the effects follow before any answer
                    var worn = Chips(row).Single(b => b.Tag is LookChips.State.Worn);
                    Assert.Contains("Lace", AutomationProperties.GetName(worn));
                }
                finally { host.Close(); }
            });
        }
        finally { WornLooks.Source = oldSource; }
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_locked_chip_and_the_more_chip_open_the_shop_on_an_item() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var opened = new List<string>();
        var was = LookRow.OpenShopOn;
        LookRow.OpenShopOn = opened.Add;
        try
        {
            With(new FreeOnlyLookStore(), () =>
            {
                var panel = Sheet(330, out var host);
                var row = new LookRow { Slot = WornLooks.Bubble };
                panel.Children.Add(row);
                host.Show();
                Dispatcher.UIThread.RunJobs();
                try
                {
                    var chips = Chips(row);
                    Assert.All(chips, c => Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(c))));
                    var heart = chips.Single(c => AutomationProperties.GetName(c)!.StartsWith("Heart", StringComparison.Ordinal));
                    Assert.Equal(LookChips.State.Locked, heart.Tag);
                    Assert.Contains("360", ToolTip.GetTip(heart) as string);
                    heart.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    Assert.Equal(new[] { "fx.bubble.heart" }, opened);
                    // a narrow column needs more than two lines: the last chips give way to "More in the shop"
                    var wrap = row.Children.OfType<TwoLinePanel>().Single();
                    var more = (Button)wrap.Children[^1];
                    Assert.True(wrap.Shows(more));
                    Assert.NotNull(more.GetVisualDescendants().OfType<ConditioningControlPanel.Avalonia.Controls.ShopTag>().SingleOrDefault());
                    Assert.True(wrap.Bounds.Height <= 2 * 36 + 1, $"{wrap.Bounds.Height:0} px of chips");
                    more.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    Assert.Equal("fx.bubble.marble", opened[^1]);   // the first locked look
                }
                finally { host.Close(); }
            });
        }
        finally { LookRow.OpenShopOn = was; }
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_two_tone_block_is_one_locked_chip_until_owned_then_the_switch_and_swatches() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var opened = new List<string>();
        var was = LookRow.OpenShopOn;
        LookRow.OpenShopOn = opened.Add;
        var s = new FakeStore();
        try
        {
            With(s, () =>
            {
                var block = new FogTwoToneBlock();
                block.Rebuild();
                var locked = block.Children.OfType<WrapPanel>().Single().Children.OfType<Button>().Single();
                Assert.Equal(LookChips.State.Locked, locked.Tag);
                locked.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(new[] { FogLooks.Twotone }, opened);
                s.Owned.Add(FogLooks.Twotone);
                s.Worn[WornLooks.Mix] = FogLooks.Twotone;
                block.Rebuild();
                var swatches = ((Grid)block.Children[1]).Children.OfType<StackPanel>().Single();
                Assert.Equal(FogLooks.Palette.Count + 1, swatches.Children.Count);   // the palette and "choose a colour"
                s.Worn[WornLooks.Mix] = null;
                block.Rebuild();
                Assert.Single(block.Children);
            });
        }
        finally { LookRow.OpenShopOn = was; }
        return Task.CompletedTask;
    });

    /// <summary>WPF BuildInit (:606): the look row's door hands the counter page the item to open on, for that open only.</summary>
    [Fact]
    public void The_shop_door_opens_the_counter_page_on_the_item_once()
    {
        var session = new ConditioningControlPanel.Avalonia.Views.Games.PrizeCounterSession(_ => { }, () => false, _ => { }, _ => { }, () => null!);
        try
        {
            ConditioningControlPanel.Avalonia.Views.Games.PrizeCounterSession.Pick = "fx.bubble.heart";
            Assert.Equal("fx.bubble.heart", (string?)session.Init()["pick"]);
            Assert.Null(session.Init()["pick"]);
        }
        finally { ConditioningControlPanel.Avalonia.Views.Games.PrizeCounterSession.Pick = null; }
    }

    [Fact]
    public void Every_chip_carries_its_picture_bubble_still_card_band_and_aa()
    {
        Assert.NotNull(LookRow.Picture(new LookChoice("fx.card.check", WornLooks.Card, 120, true, false)));
        Assert.NotNull(LookRow.Picture(new LookChoice(DeckLooks.YearOneRow, WornLooks.Card, 0, true, false, Gift: true)));
        var aa = Assert.IsType<TextBlock>(LookRow.Picture(new LookChoice("fx.word.marquee", WornLooks.Word, 730, true, false)));
        Assert.Equal("Aa", aa.Text);
        Assert.NotNull(aa.Foreground);   // the marquee's own gold ink
        foreach (var skin in new[] { "fx.bubble.soap", "fx.bubble.heart", "fx.bubble.spiral", "fx.bubble.disco", "fx.bubble.frost", LookWardrobe.FreeBaubles })
            Assert.IsType<Image>(LookRow.Picture(new LookChoice(skin, WornLooks.Bubble, 0, true, false)));
    }

    /// <summary>The four states on screen, as a still each (headless, the app theme): locked (free only), owned (bought,
    /// not worn), worn (bought and worn, Two-tone on), gift (the Year One band worn on the card row).</summary>
    [Fact]
    public Task Stills_of_the_locked_owned_worn_and_gift_rows() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var some = new FakeStore();
        foreach (var id in new[] { "fx.bubble.heart", "fx.bubble.champagne", "fx.card.ink", "fx.word.chalk", "fx.behind.whisper" }) some.Owned.Add(id);
        var worn = new FakeStore();
        foreach (var e in LookWardrobe.Catalogue) worn.Owned.Add(e.Id);
        worn.Worn["bubble"] = "fx.bubble.spiral"; worn.Worn["card"] = "fx.card.lace"; worn.Worn["behind"] = "fx.behind.whisper"; worn.Worn["word"] = "fx.word.marquee";
        worn.Worn["mix"] = FogLooks.Twotone; worn.Worn["fog2"] = FogLooks.Pink;
        var gift = new FakeStore();
        foreach (var e in LookWardrobe.Catalogue) gift.Owned.Add(e.Id);
        gift.Owned.Add(DeckLooks.YearOneRow);
        gift.Worn["card"] = DeckLooks.YearOneRow;
        foreach (var (tag, store) in new (string, ILookStore)[] { ("locked", new FreeOnlyLookStore()), ("owned", some), ("worn", worn), ("gift", gift) })
            With(store, () =>
            {
                var panel = Sheet(460, out var host);
                foreach (var slot in new[] { "bubble", "card", "behind", "word" }) panel.Children.Add(new LookRow { Slot = slot });
                panel.Children.Add(new FogTwoToneBlock());
                host.Show();
                Dispatcher.UIThread.RunJobs();
                try
                {
                    foreach (var r in panel.Children.OfType<LookRow>())
                    {
                        var wrap = r.Children.OfType<TwoLinePanel>().Single();
                        Assert.True(wrap.Bounds.Height <= 2 * 36 + 1, $"{tag} {r.Slot}: {wrap.Bounds.Height:0} px of chips");
                    }
                    var chips = panel.GetVisualDescendants().OfType<Button>().ToList();
                    if (tag == "locked") Assert.Contains(chips, c => c.Tag is LookChips.State.Locked);
                    if (tag == "owned") Assert.Contains(chips, c => c.Tag is LookChips.State.Owned && AutomationProperties.GetName(c) == "Heart");
                    if (tag == "worn") Assert.Equal(4, chips.Count(c => c.Tag is LookChips.State.Worn));
                    if (tag == "gift") Assert.Contains(chips, c => c.Tag is LookChips.State.Worn && AutomationProperties.GetName(c)!.Contains("Year One", StringComparison.Ordinal));
                    if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } dir)
                    {
                        Directory.CreateDirectory(dir);
                        using var frame = host.CaptureRenderedFrame();
                        frame?.Save(Path.Combine(dir, $"look-rows-{tag}.png"));
                    }
                }
                finally { host.Close(); }
            });
        return Task.CompletedTask;
    });

    private static List<Button> Chips(LookRow row) => row.Children.OfType<TwoLinePanel>().Single().Children.OfType<Button>().ToList();

    /// <summary>The options column as the Studio draws it: dark glass, <paramref name="width"/> wide.</summary>
    private static StackPanel Sheet(int width, out Window host)
    {
        var panel = new StackPanel { Margin = new Thickness(16) };
        host = new Window
        {
            Width = width, Height = 720, SizeToContent = SizeToContent.Height,
            Content = new Border { Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x18, 0x2C)), Child = panel },
        };
        return panel;
    }

    private static void EnsureApp()
    {
        if (Application.Current is null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }
}
