/* ============================================================================
 * webhost/remoteMedia.js - Scrolller pictures on the WebGL road, web mode only.
 *
 * Inside the desktop app a remote Scrolller entry reaches the tube only after
 * DtrhAssetManifest.cs has copied it to this machine and re-posted it as a
 * https://ccp.assets url: hostMedia.js decides remote-ness by ORIGIN, and a
 * local origin is one a WebGL texture may take. The CDN itself sends no CORS
 * headers, so its own url can never become a texture.
 *
 * The browser stand-in keeps no copies (the Scrolller licence: nothing outlives
 * a day or the off switch, and nothing of theirs is stored on this PC). The kit
 * server (C:/wt-vr-kit/dtrh/serve-dtrh.mjs) instead streams each picture through
 * a same-origin pass-through, /__remote/<encoded url>, with Cache-Control:
 * no-store and only for urls in its live pool. This module rewrites each
 * Scrolller entry of the manifest onto that path before the page sees it, which
 * is the web-mode twin of the app's copy step: the entry keeps its
 * "online<pct>:" name, so hostMedia.js still marks it online and the page still
 * raises "via Scrolller" (shared/sourceCredit.js) while it is on screen.
 *
 * Only ever imported by webhost/host.js, which exists only in web mode, so the
 * hosted page never runs a line of it.
 *
 * ON THE WEBSITE the pass-through is not the kit's: the production host names
 * its own (the site's signed-in relay, webhost/config.js `remote`), and
 * routeRemote takes it as its second argument. Whatever it answers must be a
 * same-origin path; an entry it cannot route is DROPPED, never handed on with
 * its CDN url, because a third-party url has no business on the WebGL road.
 * ==========================================================================*/

import { isScrolllerUrl } from '../shared/sourceCredit.js';
import { isSameOriginTarget } from './config.js';

export const REMOTE_PATH = '/__remote/';

/** The same-origin pass-through path for one Scrolller url (the kit server's). */
export function passThroughUrl(url) {
  return REMOTE_PATH + encodeURIComponent(url);
}

/**
 * Rewrite a manifest's Scrolller entries onto the pass-through. Returns
 * { images, videos, routed, dropped } with fresh {name,url} entries; anything that
 * is not a Scrolller url (the user's own ccp.assets files) is passed on untouched.
 * `passThrough(url)` names the pass-through (the kit's by default); a Scrolller
 * entry it answers with anything but a same-origin path is dropped and counted.
 */
export function routeRemote(manifest, passThrough = passThroughUrl) {
  let routed = 0;
  let dropped = 0;
  const map = (list) => (Array.isArray(list) ? list : []).filter((e) => e && e.url).map((e) => {
    const name = String(e.name || '');
    if (!isScrolllerUrl(e.url)) return { name, url: e.url };
    let url = null;
    try { url = passThrough(e.url); } catch (err) { url = null; }
    if (!isSameOriginTarget(url)) { dropped++; return null; }
    routed++;
    return { name, url };
  }).filter(Boolean);
  const images = map(manifest && manifest.images);
  const videos = map(manifest && manifest.videos);
  return { images, videos, routed, dropped };
}
