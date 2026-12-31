using ConditioningControlPanel.Services.Deeper;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>Preview bugs 12 and 27: after a panic closed the camera, a reactive Deeper enhancement played
/// twice with a dead camera and no word, because the player's banner was remembered once per loaded
/// enhancement. The first offer keeps the WPF rule; a camera that stops afterwards earns one more offer.</summary>
public class DeeperCameraOfferTests
{
    private static DeeperCameraOfferContext Ctx(bool needs = true, bool on = false, bool consent = true,
        bool heldOff = false, bool hidden = false) => new(needs, on, consent, heldOff, hidden);

    [Fact]
    public void FirstStartOffersOnceAsWpfDoes()
    {
        var offer = new DeeperCameraOffer();
        var enh = new object();
        offer.Loaded(enh);
        Assert.True(offer.ShouldOffer(Ctx()));
        Assert.False(offer.ShouldOffer(Ctx()));
        Assert.False(offer.ShouldOffer(Ctx()));
        offer.Loaded(enh);                       // the same enhancement again is no reset
        Assert.False(offer.ShouldOffer(Ctx()));
        offer.Loaded(new object());              // another one is
        Assert.True(offer.ShouldOffer(Ctx()));
    }

    [Fact]
    public void FirstStartWithTheCameraOnAsksNothing()
    {
        var offer = new DeeperCameraOffer();
        offer.Loaded(new object());
        Assert.False(offer.ShouldOffer(Ctx(on: true)));
        Assert.False(offer.ShouldOffer(Ctx(on: false)));   // WPF: a running camera counted as asked
    }

    [Theory]
    [InlineData(true)]    // the banner was dismissed (or the camera was running at the first start)
    [InlineData(false)]   // the banner was used: the camera ran from it
    public void CameraStoppedAfterTheOfferOffersOnceMore(bool cameraOnAtFirstStart)
    {
        var offer = new DeeperCameraOffer();
        offer.Loaded(new object());
        offer.ShouldOffer(Ctx(on: cameraOnAtFirstStart));
        offer.CameraStopped(byThisPlayer: false);        // the panic key, an error, the hotkey
        Assert.True(offer.ReofferPending);
        Assert.True(offer.ShouldOffer(Ctx()));
        Assert.False(offer.ShouldOffer(Ctx()));          // once per stop, never a nag
        Assert.False(offer.ReofferPending);
    }

    [Fact]
    public void ThePlayersOwnStopButtonEarnsNoOffer()
    {
        var offer = new DeeperCameraOffer();
        offer.Loaded(new object());
        offer.ShouldOffer(Ctx(on: true));
        offer.CameraStopped(byThisPlayer: true);
        Assert.False(offer.ShouldOffer(Ctx()));
    }

    [Fact]
    public void NoSecondOfferWithoutConsent()
    {
        var offer = new DeeperCameraOffer();
        offer.Loaded(new object());
        offer.ShouldOffer(Ctx(on: true));
        offer.CameraStopped(byThisPlayer: false);
        Assert.False(offer.ShouldOffer(Ctx(consent: false)));
        Assert.False(offer.ShouldOffer(Ctx(consent: false)));
    }

    [Fact]
    public void NoSecondOfferWhileTheCameraIsHeldOff()
    {
        var offer = new DeeperCameraOffer();
        offer.Loaded(new object());
        offer.ShouldOffer(Ctx(on: true));
        offer.CameraStopped(byThisPlayer: false);
        Assert.False(offer.ShouldOffer(Ctx(heldOff: true)));
    }

    [Fact]
    public void HiddenChromeHoldsTheSecondOfferForALaterStart()
    {
        var offer = new DeeperCameraOffer();
        offer.Loaded(new object());
        offer.ShouldOffer(Ctx(on: true));
        offer.CameraStopped(byThisPlayer: false);
        Assert.False(offer.ShouldOffer(Ctx(hidden: true)));   // Lockdown, Takeover, the player's fullscreen
        Assert.True(offer.ReofferPending);
        Assert.True(offer.ShouldOffer(Ctx()));
    }

    [Fact]
    public void TheCameraBackOnCancelsTheSecondOffer()
    {
        var offer = new DeeperCameraOffer();
        offer.Loaded(new object());
        offer.ShouldOffer(Ctx(on: true));
        offer.CameraStopped(byThisPlayer: false);
        Assert.False(offer.ShouldOffer(Ctx(on: true)));
        Assert.False(offer.ShouldOffer(Ctx()));
    }

    [Fact]
    public void AnEnhancementWithoutCameraRulesNeverOffers()
    {
        var offer = new DeeperCameraOffer();
        offer.Loaded(new object());
        Assert.False(offer.ShouldOffer(Ctx(needs: false)));
        offer.CameraStopped(byThisPlayer: false);
        Assert.False(offer.ShouldOffer(Ctx(needs: false)));
    }
}
