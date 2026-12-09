using System;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services.Chaos;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Games
{
    // The native effects the DtRH and Classic race pages reach through the host.
    internal sealed partial class GameWindow
    {
        private bool _payloadFired;

        /// <summary>WPF DtrhHostService.FirePayload (:624) and CaucusHostService.FirePayload (:395): audio only,
        /// video is refused. Stricter than WPF: nothing new fires while a panic or exit waits for the page.</summary>
        private void FirePayload(JObject o)
        {
            if (_closing || _dtrhExiting || _raceExiting) return;
            try
            {
                var kind = (string?)o["kind"];
                if (string.IsNullOrWhiteSpace(kind)) return;
                if (!DtrhNativePayloadRule.Accepts(kind))
                {
                    Log.Warning("{Game}: payload kind '{Kind}' is in-world, ignored", Spec.Id, kind);
                    return;
                }
                var payload = EffectPayloadFactory.Build(EffectBubblePayloadKind.Audio);
                payload.Strength = Math.Clamp((int?)o["strength"] ?? 60, 0, 100);
                payload.DurationMult = Math.Clamp((double?)o["durationMult"] ?? 1.0, 0.1, 10.0);
                lock (Open)
                    if (_dtrhRunActive) _dtrhRunMetrics.SubliminalsHeard++;
                _payloadFired = true;
                payload.Fire();
            }
            catch (Exception ex) { Log.Warning("{Game}: fire-payload: {E}", Spec.Id, ex.Message); }
        }

        /// <summary>Stricter than WPF, which lets a whisper play out: panic and close cut it and its card. The DtRH
        /// panic rung stops only this window, so nothing else would.
        /// shortcut: also cuts an ambient whisper playing at that moment, give payloads an owner if that is ever heard.</summary>
        private void StopPayload()
        {
            if (!_payloadFired) return;
            _payloadFired = false;
            try { SubliminalWhisperShow.StopAll(); }
            catch (Exception ex) { Log.Debug("{Game}: whisper stop: {E}", Spec.Id, ex.Message); }
            try { SubliminalOverlay.CloseAll(); }
            catch (Exception ex) { Log.Debug("{Game}: card stop: {E}", Spec.Id, ex.Message); }
        }

        /// <summary>WPF OnVideoStarted/OnVideoEnded (:959-1009): hold the page under a covering video, then give it
        /// the keyboard back. shortcut: VideoEnded also fires before an attention replay, so the page runs under the
        /// verdict card; needs a sequence-end event on MandatoryVideoScheduler.</summary>
        private void PostDtrhVideoState(bool on) => Dispatcher.UIThread.Post(() =>
        {
            try
            {
                if (_closing || _dtrhExiting) return;
                Post(new { type = "payload-state", kind = "video", on });
                if (!on) ActivateAndFocusWeb(this, Web);
            }
            catch (Exception ex) { Log.Debug("DtrhHost: payload-state: {E}", ex.Message); }
        });
    }
}
