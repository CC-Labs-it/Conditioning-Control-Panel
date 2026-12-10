using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit c33 item 7. WPF MainWindow.Exclusives.cs:588-596: a card's art is an Image whose source may be
/// null, so a card whose art does not load keeps an empty art area; there is no glyph stand-in.</summary>
public sealed class ExclusivesCardArtTests
{
    [Fact]
    public Task A_card_draws_no_glyph_in_place_of_missing_art() => ExclusivesCardFaceTests.WithVault(view =>
    {
        var shelf = view.FindControl<ItemsControl>("ExclusivesShelf")!;
        var cards = shelf.GetVisualDescendants().OfType<Border>().Where(b => b.Name == "ExCard").ToList();
        Assert.NotEmpty(cards);
        Assert.All(cards, c => Assert.Single(c.GetVisualDescendants().OfType<Image>(), i => i.Name == "CardArt"));
        // The old 76 px emoji stand-in is gone.
        Assert.DoesNotContain(cards.SelectMany(c => c.GetVisualDescendants().OfType<TextBlock>()), t => t.FontSize == 76);
    });
}
