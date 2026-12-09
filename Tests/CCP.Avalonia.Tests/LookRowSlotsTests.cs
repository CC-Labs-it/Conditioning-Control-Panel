using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Services.Prizes;
using ConditioningControlPanel.SuperCore;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Row prize-worn-looks (WPF Controls/LookRow.cs, Services/Prizes/LookWardrobe.cs; ported from WPF
/// LookWardrobeTests): the Studio look row for the Deck's card and behind slots and the Two-tone fog block. The row lists
/// the free row and the account's owned rows, the worn one ticked; a wear goes to the server's equip.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class LookRowSlotsTests
{
    private static void With(Func<string, bool> owns, Func<string, string?> worn, List<(string Slot, string? Id)> sent, Action body)
    {
        var old = (LookWardrobe.Owns, LookWardrobe.Equip, WornLooks.Source);
        try
        {
            LookWardrobe.Owns = owns;
            LookWardrobe.Equip = (slot, id) => { sent.Add((slot, id)); return Task.FromResult(true); };
            WornLooks.Source = worn;
            body();
        }
        finally { (LookWardrobe.Owns, LookWardrobe.Equip, WornLooks.Source) = old; }
    }

    [Fact]
    public void The_card_row_lists_the_free_row_and_the_owned_frames_and_a_gift_only_when_owned()
    {
        var sent = new List<(string, string?)>();
        With(id => id is "fx.card.lace" or DeckLooks.YearOneRow, slot => slot == WornLooks.Card ? "fx.card.lace" : null, sent, () =>
        {
            var row = LookWardrobe.Choices(WornLooks.Card);
            Assert.Equal(new[] { "fx.card.plain", "fx.card.lace", DeckLooks.YearOneRow }, row.Select(c => c.Id));
            Assert.Equal(new[] { false, true, false }, row.Select(c => c.Worn));
            Assert.True(row[2].Gift);
        });
        With(_ => false, _ => null, sent, () =>
            Assert.Equal(new[] { "fx.card.plain" }, LookWardrobe.Choices(WornLooks.Card).Select(c => c.Id)));
        With(id => id == "fx.behind.whisper", _ => null, sent, () =>
            Assert.Equal(new[] { "fx.behind.none", "fx.behind.whisper" }, LookWardrobe.Choices(WornLooks.Behind).Select(c => c.Id)));
        Assert.Empty(LookWardrobe.Choices(WornLooks.Fog));   // fog has its own block
    }

    [Fact]
    public void A_wear_sends_the_equip_and_an_unowned_or_foreign_row_is_refused()
    {
        var sent = new List<(string Slot, string? Id)>();
        string? card = null;
        With(id => id == "fx.card.lace", slot => slot == WornLooks.Card ? card : null, sent, () =>
        {
            Assert.True(LookWardrobe.Wear(WornLooks.Card, "fx.card.lace"));
            Assert.Equal((WornLooks.Card, (string?)"fx.card.lace"), sent[^1]);
            Assert.False(LookWardrobe.Wear(WornLooks.Card, "fx.card.ink"));       // not owned
            Assert.False(LookWardrobe.Wear(WornLooks.Behind, "fx.card.lace"));    // another slot's row
            card = "fx.card.lace";
            Assert.True(LookWardrobe.Wear(WornLooks.Card, "fx.card.plain"));      // the free row takes it off
            Assert.Equal((WornLooks.Card, (string?)null), sent[^1]);
            int before = sent.Count;
            Assert.True(LookWardrobe.Wear(WornLooks.Card, "fx.card.lace"));       // already worn: nothing sent
            Assert.Equal(before, sent.Count);
        });
    }

    [Fact]
    public Task The_row_draws_a_card_chip_per_look_and_the_two_tone_block_follows_ownership() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var sent = new List<(string Slot, string? Id)>();
        bool twoTone = false, mixOn = true;
        With(id => id == "fx.card.check" || (twoTone && id == FogLooks.Twotone),
            slot => slot == WornLooks.Mix ? (mixOn ? FogLooks.Twotone : null) : null, sent, () =>
        {
            var row = new LookRow { Slot = WornLooks.Card };
            row.Rebuild();
            var chips = row.Children.OfType<WrapPanel>().Single().Children.OfType<Button>().ToArray();
            Assert.Equal(2, chips.Length);
            Assert.Equal(true, chips[0].Tag);    // Plain worn
            Assert.Equal(false, chips[1].Tag);
            Assert.NotNull(LookRow.Picture(new LookChoice("fx.card.check", WornLooks.Card, false)));

            var block = new FogTwoToneBlock();
            block.Rebuild();
            Assert.Empty(block.Children);        // not owned: nothing here on this head
            twoTone = true;
            block.Rebuild();
            Assert.True(block.Children.Count >= 2);   // the switch and, while on, the swatches
            var swatches = ((Grid)block.Children[1]).Children.OfType<StackPanel>().Single();
            Assert.Equal(FogLooks.Palette.Count + 1, swatches.Children.Count);   // the palette and "choose a colour"
            mixOn = false;
            block.Rebuild();
            Assert.Single(block.Children);
        });
        return Task.CompletedTask;
    });
}
