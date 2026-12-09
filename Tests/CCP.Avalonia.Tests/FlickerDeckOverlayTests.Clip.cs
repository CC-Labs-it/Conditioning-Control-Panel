using System.Threading.Tasks;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Headless;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class FlickerDeckOverlayTests
{
    private static void FlipOnce(FlashOverlayWindow w, Clock clock)
    {
        w.MouseDown(new Point(w.Width / 2, w.Height / 2), MouseButton.Left);
        for (var i = 0; i < 40; i++) Tick(clock, 0.02);
    }

    /// <summary>WPF ApplyDeckSwap (FlashService.cs:3007-3026): a flip disposes the card's old clip player and takes the new
    /// face's clip path, so a moving online face plays on the card and an old clip never draws over a new face. The
    /// "via Scrolller" mark follows the face (the Scrolller rule; WPF set it once at spawn).</summary>
    [Fact]
    public Task A_flip_swaps_the_cards_clip_and_its_credit_with_the_face() => OnUi((_, clock) =>
    {
        // An online moving face: its poster carries its clip. Kept by its URL while the card rests (a face with a clip
        // is never kept decoded), and drawn again at the flip.
        FlashOverlay.DeckPicture = (_, _) =>
        {
            var poster = Solid(0, 255, 0);
            FlashOverlay.TagClip(poster, "new-clip.mp4");
            return Task.FromResult<(Bitmap, string)?>((poster, "https://media.scrolller.com/clip.mp4"));
        };
        var (w, _) = Card();
        w.Deck!.BreakAt = 6;
        Assert.Null(w.DeckReady);
        Assert.Equal("https://media.scrolller.com/clip.mp4", w.DeckReadyKey);
        FlashOverlay.StartClip(w, (Bitmap)w.Picture!, "old-clip.mp4", W, 1);
        Assert.Equal("old-clip.mp4", FlashOverlay.ClipPathOf(w));
        Assert.Null(w.CreditMark);

        FlipOnce(w, clock);
        Assert.Equal(1, w.Deck!.Flips);
        Assert.Equal("new-clip.mp4", FlashOverlay.ClipPathOf(w));
        Assert.True(w.CreditMark is { Shown: true }, "an online face wears the via Scrolller mark");

        // A local still: the clip stops and the mark goes.
        FlashOverlay.DeckPicture = (_, _) => Task.FromResult<(Bitmap, string)?>((Solid(0, 0, 255), "next.png"));
        FlipOnce(w, clock);
        Assert.Equal(2, w.Deck!.Flips);
        Assert.Null(FlashOverlay.ClipPathOf(w));
        Assert.False(w.CreditMark!.Shown);
        w.Close();
        Assert.Null(FlashOverlay.ClipPathOf(w));
    });
}
