/* ============================================================================
 * bridge.js - the postMessage contract with the WPF host (ChaosWebViewHost /
 * DtrhHostService). Protocol v1.
 *
 * Transport: window.chrome.webview.postMessage (JS->C#) and the host's
 * PostWebMessageAsJson (C#->JS). The host queues everything until we announce
 * 'ready', and we buffer any message that lands before its handler is
 * registered - so neither side ever races the other's boot.
 *
 * WEB MODE (index.html?host=web, and only when no WebView2 host exists): the
 * C# side is played by an in-page stand-in (webhost/host.js), loaded on demand.
 * Outgoing messages queue until it has loaded, and its replies come back
 * through the same dispatch, handler map and pre-buffer replay as the webview
 * path. With a webview host present none of that code runs or loads.
 * ==========================================================================*/

import { carrier } from '../shared/carrier.js';

export const PROTOCOL = 1;

const webview = carrier(window);
const handlers = new Map();   // type -> fn
const preBuffer = [];         // messages that arrived before their handler

/** One incoming host message: its handler, or the pre-buffer until one registers. */
function dispatch(m) {
  if (!m || typeof m.type !== 'string') return;
  const h = handlers.get(m.type);
  if (h) h(m);
  else preBuffer.push(m);
}

if (webview) {
  webview.addEventListener('message', (e) => dispatch(e.data));
}

// ---- web mode: the browser stand-in for the C# host (see webhost/host.js) ----
let webParam = false;
if (!webview) {
  try { webParam = new URLSearchParams(location.search).get('host') === 'web'; } catch (e) { webParam = false; }
}
let webHost = null;           // the stand-in once loaded: { receive(msg) }
const webOutbox = [];         // page -> host messages sent before it loaded
if (webParam) {
  import('./webhost/host.js')
    .then((mod) => {
      webHost = mod.createWebHost({ deliver: dispatch });
      for (const m of webOutbox.splice(0)) webHost.receive(m);
    })
    .catch((e) => { try { console.error('[dtrh] web host failed to load: ' + (e && (e.stack || e.message) || e)); } catch (err) { /* ignore */ } });
}

/** Register a handler; replays any buffered messages of that type in order. */
export function on(type, fn) {
  handlers.set(type, fn);
  for (let i = 0; i < preBuffer.length; i++) {
    if (preBuffer[i].type === type) {
      const m = preBuffer.splice(i, 1)[0];
      i--;
      fn(m);
    }
  }
}

/** Post a message object (must carry a string `type`) to the host. */
export function send(msg) {
  try {
    if (webview) webview.postMessage(msg);
    else if (webParam) { if (webHost) webHost.receive(msg); else webOutbox.push(msg); }
  } catch (e) { /* host gone */ }
}

/**
 * Serilog passthrough. `level` is optional and defaults to 'debug' (same signature as the
 * arcademy bridge: `log(msg)` or `log(level, msg)`).
 *
 * The default is the QUIET one. The host files 'info' and above; 'debug' still reaches the
 * flight recorder, so it is dumped with any crash, hang or bug report - it just stops being
 * written to disk on every run. Say 'warn' for a degraded surface, 'error' for a broken one.
 */
export function log(level, msg) {
  if (msg === undefined) { msg = level; level = 'debug'; }
  send({ type: 'log', level: String(level), msg: String(msg).slice(0, 400) });
}

/** Announce boot completion - the host flushes its queued init/manifest on receipt. */
export function announceReady() { send({ type: 'ready', protocol: PROTOCOL }); }

export const isHosted = !!webview;

/** 'webview' inside the desktop app, 'web' when the browser stand-in plays the host, else 'none'. */
export const hostMode = webview ? 'webview' : (webParam ? 'web' : 'none');
