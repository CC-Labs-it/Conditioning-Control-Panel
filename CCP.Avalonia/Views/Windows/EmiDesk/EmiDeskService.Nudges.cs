using System;
using System.Linq;
using Avalonia.Threading;
using ConditioningControlPanel.Services.EmiDesk;
using Serilog;
namespace ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;

// Port of WPF ConditioningControlPanel/Services/EmiDesk/EmiDeskService.cs:1155-1361 and EmiNudges.cs:311-327.
internal sealed partial class EmiDeskService
{
    private const int NudgePollMs = 5_000;
    private const string PetNudgeFallbackText = "pat me. it's allowed.";
    private const string RingNudgeFallbackText = "my other side has stuff in it. the other button.";
    private const string PinNudgeFallbackText = "like one? squeeze it. the other button. it stays.";
    private EmiNudgeMachine? _nudges;
    private EmiNudgeMachine Nudges => _nudges ??= new EmiNudgeMachine(() => UtcNow());
    private readonly EmiNudgeWorld _nudgeWorld = new();
    private DispatcherTimer? _nudgeTimer, _pinNudgeTimer;
    private long _nudgeGen;
    internal int PinNudgeDelayMs = 900;
    internal bool NudgesArmed => _nudges?.Armed == true && _nudgeTimer != null;
    internal bool PinNudgePending => _pinNudgeTimer != null;
    internal void ResetNudgesForTest() { StopNudges(); _nudges = null; }

    internal bool NudgeQuiet()
    {
        try { return IsOut && AskSituationOk() && _window is { IsVisible: true, ChainLive: false } && !LineEngine.HoldActive; }
        catch (Exception ex) { Log.Debug(ex, "[EmiDesk] nudge quiet check failed"); return false; }
    }
    private void StartNudges(int summonCount)
    {
        try
        {
            if (!IsOut) return;
            StopNudgeTimers();
            _nudgeGen++;
            Nudges.NoteSummon(summonCount);
            _nudgeTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(NudgePollMs) };
            _nudgeTimer.Tick += OnNudgeTick;
            _nudgeTimer.Start();
        }
        catch (Exception ex) { Log.Debug(ex, "[EmiDesk] nudge machine failed to arm"); }
    }
    private void StopNudges()
    {
        _nudgeGen++;
        try { _nudges?.NoteDismiss(); } catch (Exception ex) { Log.Debug(ex, "[EmiDesk] nudge disarm failed"); }
        StopNudgeTimers();
    }
    private void StopNudgeTimers()
    {
        try
        {
            if (_nudgeTimer != null) { _nudgeTimer.Stop(); _nudgeTimer.Tick -= OnNudgeTick; _nudgeTimer = null; }
            if (_pinNudgeTimer != null) { _pinNudgeTimer.Stop(); _pinNudgeTimer = null; }
        }
        catch (Exception ex) { Log.Debug(ex, "[EmiDesk] nudge timer stop failed"); }
    }
    private void OnNudgeTick(object? sender, EventArgs e) { if (ReferenceEquals(sender, _nudgeTimer)) PollNudgesOnce(); }
    internal void PollNudgesOnce()
    {
        try
        {
            if (_nudgeTimer == null) return;
            if (!IsOut) { StopNudges(); return; }
            if (Nudges.Tick(_nudgeWorld) is { } track) SpeakNudge(track);
        }
        catch (Exception ex) { Log.Debug(ex, "[EmiDesk] nudge tick failed"); }
    }
    internal void NoteRingOpened()
    {
        try
        {
            EmiState.NoteRingOpen();
            if (Nudges.OnRingOpened(_nudgeWorld) is not { } track) return;
            if (_pinNudgeTimer != null) { _pinNudgeTimer.Stop(); _pinNudgeTimer = null; }
            long gen = _nudgeGen;
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(PinNudgeDelayMs) };
            timer.Tick += (_, _) =>
            {
                try { timer.Stop(); if (ReferenceEquals(_pinNudgeTimer, timer)) _pinNudgeTimer = null; if (gen == _nudgeGen && IsOut) SpeakNudge(track); }
                catch (Exception ex) { Log.Debug(ex, "[EmiDesk] pin nudge failed"); }
            };
            _pinNudgeTimer = timer;
            timer.Start();
        }
        catch (Exception ex) { Log.Debug(ex, "[EmiDesk] ring-open bookkeeping failed"); }
    }
    private void SpeakNudge(string track)
    {
        bool spoke = false;
        try
        {
            if (!IsOut || _window is not { IsVisible: true, PresentationActive: false } win) return;
            if (DrawNudge(track, LineEngine) is not { } line) return;
            win.SpeakLine(line, LineEngine);
            spoke = true;
            Log.Information("[EmiDesk] nudge {Track}: {Line}", track, line.Id);
        }
        catch (Exception ex) { Log.Debug(ex, "[EmiDesk] nudge {Track} failed", track); }
        finally { try { Nudges.Attempted(_nudgeWorld, track, spoke); } catch (Exception ex) { Log.Debug(ex, "[EmiDesk] nudge bookkeeping failed"); } }
    }
    public static LineDraw? DrawNudge(string track) => DrawNudge(track, EmiLineEngine.Instance);
    internal static LineDraw? DrawNudge(string track, EmiLineEngine engine)
    {
        try
        {
            bool known = false;
            try { known = engine.MomentIds.Contains(track); } catch (Exception ex) { Log.Debug(ex, "[EmiDesk] nudge vocabulary probe failed"); }
            if (known) { var d = engine.Draw(track); return d != null && !d.Hold && !string.IsNullOrWhiteSpace(d.Text) ? d : null; }
            if (engine.HoldActive) return null;
            var (text, face) = track switch
            {
                EmiNudgeMachine.PetTrack => (PetNudgeFallbackText, "^_^"),
                EmiNudgeMachine.RingTrack => (RingNudgeFallbackText, "^_~"),
                EmiNudgeMachine.PinTrack => (PinNudgeFallbackText, "^_^"),
                _ => (null, null)
            };
            return text != null && face != null ? new LineDraw(track + ".fallback", track, text, face, null, 2, false, 0) : null;
        }
        catch (Exception ex) { Log.Debug(ex, "[EmiDesk] nudge draw failed for {Track}", track); return null; }
    }
}
