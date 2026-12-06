/* ============================================================================
 * webhost/vhost.js - make the ccp.* virtual hosts resolve in a plain browser.
 *
 * Registers webhost/sw.js for the /dtrh/ scope and waits until it controls this
 * page, because only a controlled page has its ccp.art / ccp.assets / ... requests
 * rewritten. The stand-in host holds `init` until this settles, so no game code
 * asks for a virtual-host URL before the worker can answer it.
 *
 * Why a service worker and not a URL helper: the absolute URLs sit in about
 * fourteen files owned by several lanes, and they travel through <img> src, CSS
 * background-image strings built in innerHTML, three.js loaders, <video> with
 * Range requests, new Audio() and fetch. One worker covers every road without a
 * single edit to those files, and it is never registered inside the desktop app,
 * so the hosted page cannot change.
 *
 * Needs a secure context: http://localhost (or 127.0.0.1) qualifies, which is how
 * the headset reaches the kit server through adb reverse. On an insecure origin
 * there is no navigator.serviceWorker; the game still boots and runs, but every
 * bundled sprite, banner and pack sound fails to load.
 * ==========================================================================*/

const SCOPE = new URL('../', import.meta.url).pathname;            // /dtrh/ (on the website /dtrh-vr/)
const SW_URL = new URL('./sw.js', import.meta.url).pathname;       // /dtrh/webhost/sw.js

/** The worker's url: the kit's plain one, or with `?mounts=<base>` when a production host moved the mounts
 *  (webhost/config.js mountBase; sw.js reads it back from its own url). */
export function workerUrl(mountBase = '') {
  return mountBase ? SW_URL + '?mounts=' + encodeURIComponent(mountBase) : SW_URL;
}

/** Resolve to { ok, reason } once the worker controls the page (or it is clear it never will). */
export async function ensureVirtualHosts({ timeoutMs = 8000, mountBase = '' } = {}) {
  const sw = (typeof navigator !== 'undefined') ? navigator.serviceWorker : null;
  if (!sw) return { ok: false, reason: (typeof isSecureContext !== 'undefined' && !isSecureContext) ? 'insecure origin: no service worker' : 'no service worker support' };
  try {
    await sw.register(workerUrl(mountBase), { scope: SCOPE });
  } catch (e) {
    return { ok: false, reason: 'register failed: ' + String(e && e.message || e) };
  }
  if (sw.controller) return { ok: true, reason: 'already controlled' };
  const controlled = new Promise((resolve) => {
    sw.addEventListener('controllerchange', () => resolve(true), { once: true });
  });
  const timeout = new Promise((resolve) => setTimeout(() => resolve(false), timeoutMs));
  const ok = await Promise.race([controlled, timeout]);
  return ok ? { ok: true, reason: 'claimed' } : { ok: false, reason: `not controlling after ${timeoutMs} ms` };
}
