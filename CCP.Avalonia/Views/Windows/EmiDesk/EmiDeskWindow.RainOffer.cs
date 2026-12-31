using ConditioningControlPanel.Services.EmiDesk;

namespace ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;

public partial class EmiDeskWindow
{
    // WPF has no separate rain offer: the rain channel lands and fires glassOffer like every other channel
    // (EmiDeskWindow.Glass.cs:386-419 LandChannel), the service draws it, and the question goes up through
    // ShowAsk (Bubble.cs:596-650): the dots, then the question, then the chip row 12 DIP under the bubble.
    // This head does the same. The one thing kept from the old separate offer is its stricter safety gate:
    // the rain cascade covers the screen, so the offer is never made, and an open one is dropped silently,
    // while a session, a video, Lockdown or Intake runs or panic's quiet lasts.
    private bool _askFromRain;

    /// <summary>Whether the open question is the rain channel's own glassOffer (test seam).</summary>
    internal bool RainAskLive => AskLive && _askFromRain;

    private bool RainOfferUnsafe() =>
        PresentationActive || CoreSession.IsSessionRunning || CoreEngine.Video?.IsPlaying == true ||
        MainShellWindow.LockdownActive || IntakeHostWindow.IsAnyOpen() ||
        ConditioningControlPanel.Services.Safety.PanicAftermath.TriggersSilenced();

    // WPF Glass.cs:403-409: the offer fires while the channel is up, and cannot close its own channel.
    private void OfferRainGlass()
    {
        if (RainOfferUnsafe()) return;
        _glassOffering = true;
        try
        {
            if (GlassOfferForTest != null) GlassOfferForTest("rain");
            else EmiDeskService.Instance.Fire("glassOffer", new { channel = "rain" });
        }
        finally { _glassOffering = false; }
    }

    /// <summary>Stricter than WPF, kept: an open rain offer goes quietly when it stops being safe. No
    /// <c>-_-</c> and no "...", only her rest face; it still counts as an ignored question.</summary>
    private bool DropUnsafeRainOffer()
    {
        if (!RainAskLive || !RainOfferUnsafe()) return false;
        CancelAsk(visual: false);
        if (IsVisible && !_closingForGood)
        {
            DrawFace(EmiChains.RestFace);
            RestartIdleBeats();
        }
        return true;
    }
}
