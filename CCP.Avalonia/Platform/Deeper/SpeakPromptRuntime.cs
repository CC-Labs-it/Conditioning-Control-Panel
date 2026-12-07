using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel.Services.Deeper;
using ConditioningControlPanel.Services.Speech;

namespace ConditioningControlPanel.Avalonia.Platform.Deeper;

// One instance per app run: a declined consent prompt is not repeated.
internal sealed class SpeakPromptRuntime
{
    private readonly Func<bool> _available, _consented, _armed, _listening;
    private readonly Func<Task<bool>> _askConsent;
    private readonly Action _stopVoice, _restoreVoice, _stopListening, _hide;
    private readonly Func<string, RecognizeOptions, CancellationToken, Task<PhraseResult>> _recognize;
    private readonly Action<string> _show, _flash;
    private Task<bool>? _consentAttempt;
    private readonly Func<TimeSpan, Action, Action> _startCueTimer;
    // The mic is process-wide, so the player and browser runtimes share one borrow count and one session list.
    private static readonly object Gate = new();
    private static int _borrowers;
    private static readonly List<WeakReference<SpeakPromptSession>> Live = new();

    internal SpeakPromptRuntime(Func<bool> available, Func<bool> consented, Func<Task<bool>> askConsent,
        Func<bool> armed, Action stopVoice, Action restoreVoice, Func<bool> listening,
        Func<string, RecognizeOptions, CancellationToken, Task<PhraseResult>> recognize, Action stopListening,
        Action<string> show, Action hide, Action<string>? flash = null,
        Func<TimeSpan, Action, Action>? startCueTimer = null)
    {
        _available = available; _consented = consented; _askConsent = askConsent;
        _armed = armed; _stopVoice = stopVoice; _restoreVoice = restoreVoice; _listening = listening;
        _recognize = recognize; _stopListening = stopListening; _show = show; _hide = hide;
        _flash = flash ?? SpeakPromptSession.FlashCustom;
        _startCueTimer = startCueTimer ?? ((interval, tick) =>
        {
            var timer = new global::Avalonia.Threading.DispatcherTimer { Interval = interval };
            timer.Tick += (_, _) => tick();
            timer.Start();
            return timer.Stop;
        });
    }

    // Mic consent revoke: every live speak session ends, so none can listen again.
    internal static void StopAll()
    {
        var live = new List<SpeakPromptSession>();
        lock (Gate)
            foreach (var reference in Live)
                if (reference.TryGetTarget(out var session)) live.Add(session);
        foreach (var session in live)
            try { session.Stop(); } catch (Exception ex) { Serilog.Log.Warning(ex, "Speak stop failed"); }
    }

    internal SpeakPromptSession CreateSession(TriggerEffectAction effect, IPlaybackTimeSource? source)
    {
        bool evicted = false, waited = false;
        int capturing = 0, cueStopped = 0;
        Action? stopTimer = null;
        bool intermittent = effect.SpeakCueMode == SpeakCueMode.Intermittent;
        SpeakPromptSession? session = null;
        session = new SpeakPromptSession(effect, source, _available, ConsentAsync,
            () =>
            {
                // Only the first borrower disarms voice; later ones join, so it is restored after the last.
                lock (Gate)
                {
                    if (_borrowers == 0) { if (!_armed()) return false; _stopVoice(); evicted = true; }
                    _borrowers++;
                    return true;
                }
            },
            () => { lock (Gate) if (--_borrowers == 0) _restoreVoice(); },
            async (target, ct) =>
            {
                // Stricter than WPF (consent read once at start): a revoke ends the loop before the next listen.
                if (!_consented()) { session!.Stop(); throw new OperationCanceledException(); }
                Interlocked.Exchange(ref capturing, 1);
                try
                {
                    if (evicted && !waited) { waited = true; for (int i = 0; i < 24 && _listening(); i++) await Task.Delay(25, ct); }
                    ct.ThrowIfCancellationRequested();
                    return await _recognize(target, new RecognizeOptions { Timeout = TimeSpan.FromSeconds(10) }, ct);
                }
                finally { Interlocked.Exchange(ref capturing, 0); }
            }, cue =>
            {
                if (!intermittent) { _show(cue); return; }
                _flash(cue);
                stopTimer = _startCueTimer(TimeSpan.FromMilliseconds(Math.Max(80, effect.SpeakCueIntervalMs)),
                    () => { if (Volatile.Read(ref cueStopped) == 0) _flash(cue); });
            }, () => { if (intermittent) stopTimer?.Invoke(); else _hide(); }, stopCapture: () =>
            {
                Interlocked.Exchange(ref cueStopped, 1);
                stopTimer?.Invoke();
                if (Volatile.Read(ref capturing) != 0) _stopListening();
            }, intermittentCues: true);
        lock (Gate)
        {
            Live.RemoveAll(reference => !reference.TryGetTarget(out _));
            Live.Add(new WeakReference<SpeakPromptSession>(session));
        }
        return session;
    }

    private async Task<bool> ConsentAsync()
    {
        if (_consented()) return true;
        var attempt = _consentAttempt ??= AskOnceAsync();
        return await attempt && _consented();
    }

    private async Task<bool> AskOnceAsync()
    {
        try { return await _askConsent(); }
        catch (Exception ex) { Serilog.Log.Warning(ex, "Speak consent failed"); return false; }
    }

    internal static SpeakPromptRuntime CreateProduction(Func<Views.Windows.MainShellWindow?> shell) => new(
        () => CoreSpeech.IsAvailable,
        () => CoreSettings.Current.MicConsentGiven,
        async () =>
        {
            var owner = shell();
            if (owner == null) return false;
            var dialog = new Views.Dialogs.MicConsentDialog();
            await dialog.ShowDialogSafe(owner);
            return dialog.ConsentGiven && CoreSettings.Current.MicConsentGiven;
        },
        () => shell() is { } s && (s.WakeLoopArmed || s.PushToTalkArmed),
        () => shell()?.StopVoiceInput(),
        () => shell()?.RefreshVoiceInputModes(),
        () => PulseMicSource.Speech?.IsListening == true,
        (target, options, ct) => PulseMicSource.Speech?.RecognizePhraseAsync(target, options, ct) ?? Task.FromResult(PhraseResult.NotAvailable),
        () => PulseMicSource.Speech?.StopListening(),
        Views.Overlays.SpeakCueOverlay.ShowCue,
        Views.Overlays.SpeakCueOverlay.HideCue);
}
