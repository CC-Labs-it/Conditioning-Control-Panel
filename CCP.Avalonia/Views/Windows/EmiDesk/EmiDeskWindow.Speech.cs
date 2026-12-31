using System;
using Avalonia.Threading;
using ConditioningControlPanel.Services.EmiDesk;
namespace ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
public partial class EmiDeskWindow
{
    // Say plays WPF's MakeSay chain through the shared chain player (WPF EmiDeskWindow.xaml.cs:1080-1087);
    // this test seam elapses its current frame hold, as the frame clock would.
    internal void AdvanceSpeech() => _player.ElapsePendingHold();
    internal void SpeakLine(LineDraw line, EmiLineEngine engine)
    {
        if (PresentationActive || !IsVisible) return;
        if (!AskLive) StopAskTimer();
        if (PropUp) HideProp();
        // WPF Bubble.cs:525-526 SpeakLine: a line takes the face from a live glass channel as a DECLINE (rest face,
        // effectDeclined, the wrong-channel roll). A hold does the same inside HoldFace. The CancelHold below then
        // drops the effectDeclined hold's own timer, so its rest face never lands on top of this line.
        if (!line.Hold) CloseChannel(declined: true);
        CancelChain();
        CancelHold();
        engine.Ack(line.Id, spoke: !line.Hold);
        if (line.Hold) { HoldFace(line); return; }
        EmiDeskService.Instance.NoteEmiSpoke();
        // WPF EmiDeskWindow.Bubble.cs:524-530: a wordless row is a chain, or just a face.
        if (string.IsNullOrWhiteSpace(line.Text))
        {
            if (!string.IsNullOrEmpty(line.Chain)) PlayChain(line.Chain!);
            else DrawFace(line.Face);
            return;
        }
        Say(line.Text, line.Face);
    }
    // WPF EmiDeskWindow.Bubble.cs:554-580 HoldFace: a face, held, no bubble, then back to rest. A live glass
    // channel closes first as a decline (WPF :561 CloseChannel(declined: true)), so an intake or avatar hold never
    // sits behind a saver. Panic took the glass down silently before its hold (PanicSilence), so it never declines.
    private const int IgnoreFaceMs = 1400;
    private DispatcherTimer? _holdTimer;
    internal bool HoldPending => _holdTimer != null;
    private void HoldFace(LineDraw line)
    {
        CloseChannel(declined: true);
        // After the close, not before it (WPF's order): the nested effectDeclined hold must not leave a second
        // timer behind that would end this hold early.
        CancelHold();
        StopIdleBeats();
        DrawFace(string.IsNullOrEmpty(line.Face) ? "-_-" : line.Face);
        _holdTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(line.HoldMs > 0 ? line.HoldMs : IgnoreFaceMs) };
        _holdTimer.Tick += (_, _) => ExpireHold();
        _holdTimer.Start();
    }
    internal void ExpireHold()
    {
        if (_holdTimer == null) return;
        CancelHold();
        DrawFace(EmiChains.RestFace);
        RestartIdleBeats();
    }
    private void CancelHold()
    {
        _holdTimer?.Stop();
        _holdTimer = null;
        StopParkTimer();   // WPF releases a parked line on _holdTimer, so whatever cancels a hold cancels it too
    }
}
