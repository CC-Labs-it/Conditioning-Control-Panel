// shared/carrier.js - one host carrier for every desktop page: WPF's WebView2 chrome.webview unchanged, or the
// Avalonia head's WebKitGTK string carrier (invokeCSharpAction out, __ccpRnPush in) in the same shape; else null.

const strings = new WeakMap();   // global -> { carrier, push }, so every module on a page shares one __ccpRnPush

/** True inside a desktop host: WPF's WebView2 or the Avalonia head's string carrier. */
export function desktopHosted(g = globalThis) {
  return !!(g?.chrome?.webview || typeof g?.invokeCSharpAction === 'function');
}

/** A chrome.webview-shaped carrier for whichever host this page is in, or null. Same object on every call. */
export function carrier(g = globalThis) {
  if (!g || (typeof g !== 'object' && typeof g !== 'function')) return null;
  const memo = typeof g.invokeCSharpAction === 'function' ? strings.get(g) : null;
  // Once a string carrier owns __ccpRnPush, a chrome.webview the host shim adds later would never hear a frame.
  if (memo) { install(g, memo.push); return memo.carrier; }
  const webview = g.chrome?.webview;
  if (webview) return webview;
  if (typeof g.invokeCSharpAction !== 'function') return null;
  const listeners = new Set();
  const push = (json) => {
    let data;
    try { data = typeof json === 'string' ? JSON.parse(json) : json; } catch { return; }
    for (const fn of [...listeners]) { try { fn({ data }); } catch { /* keep listening */ } }
  };
  const made = {
    postMessage: (msg) => g.invokeCSharpAction(JSON.stringify(msg)),
    addEventListener: (type, fn) => { if (type === 'message' && typeof fn === 'function') listeners.add(fn); },
    removeEventListener: (type, fn) => { if (type === 'message') listeners.delete(fn); },
  };
  strings.set(g, { carrier: made, push });
  install(g, push);
  return made;
}

function install(g, push) {
  try { if (g.__ccpRnPush !== push) g.__ccpRnPush = push; } catch { /* frozen window: never throw at import */ }
}
