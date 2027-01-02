using System;
using System.Text.Json;

namespace ConditioningControlPanel.Avalonia.Platform;

// The Mac audio device id is not a WebKit sink id. Match a single, already
// exposed output by label. Silence, missing APIs and hidden labels cost no prompt.
internal static class MacWebOutput
{
    internal static string? Script(string? sharedOrigin, string? label)
    {
        if (string.IsNullOrWhiteSpace(label) || !Uri.TryCreate(sharedOrigin, UriKind.Absolute, out var origin)
            || origin.Scheme != Uri.UriSchemeHttp || origin.Host != "127.0.0.1" || origin.Port <= 0
            || sharedOrigin != $"http://127.0.0.1:{origin.Port}") return null;

        return $$"""
            (function () {
              'use strict';
              if (window !== window.top || location.origin !== {{JsonSerializer.Serialize(sharedOrigin)}}) return;
              const wanted = {{JsonSerializer.Serialize(label.Trim())}};
              const routed = new WeakSet();
              let selected;
              async function output() {
                try {
                  const devices = await navigator.mediaDevices.enumerateDevices();
                  const matches = devices.filter(d => d.kind === 'audiooutput' && d.deviceId &&
                    d.deviceId !== 'default' && d.deviceId !== 'communications' &&
                    d.label && d.label.trim() === wanted);
                  if (matches.length === 1) return matches[0].deviceId;
                } catch (_) {}
                return null;
              }
              async function route(target) {
                try {
                  if (!target || typeof target.setSinkId !== 'function' || routed.has(target)) return;
                  routed.add(target);
                  const id = await (selected || (selected = output()));
                  if (id) await target.setSinkId(id);
                } catch (_) {}
              }
              if (typeof HTMLMediaElement.prototype.setSinkId === 'function')
                document.addEventListener('play', e => {
                  if (e.target instanceof HTMLMediaElement) route(e.target);
                }, true);
              try {
                const Original = window.AudioContext || window.webkitAudioContext;
                if (!Original || typeof Original.prototype.setSinkId !== 'function') return;
                class Routed extends Original {
                  constructor(...args) { super(...args); route(this); }
                }
                if (window.webkitAudioContext === Original) window.webkitAudioContext = Routed;
                if (window.AudioContext === Original) window.AudioContext = Routed;
              } catch (_) {}
            })();
            """;
    }
}
