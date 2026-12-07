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

/*
 * NO CLIPS ON THE WEBSITE (VR wave 12, lane A). The website's feed asks the campus provider for PICTURE and GIF pages
 * only, so every moving thing it hands over is the clip half of a gif post, named `online100:loop:<id>`, and not one
 * plain clip. hostMedia.js puts every loop with a same-origin copy in its own pool behind drawLoop() (a moving
 * picture), while the game's video doors (the WATCH bubble's video card through payloadFx drawDom('video'); the
 * Private Show and the tube's video cards through spawner drawKind('video')) ask for kind 'video' only, so on the
 * site they all drew null and a 20 minute run never showed a video. Measured in the emulated headset on the site's
 * shape of the feed: 30 pictures, 0 clips, 30 loops; drawKind('video') and drawDom('video') 0 of 50; the WATCH
 * payload fired three times showed nothing.
 *
 * clipsFromLoops: when a routed manifest holds loops but no plain clip at all, each loop is ALSO listed as a plain clip
 * (the same url, the name without `loop:`, the `online<pct>:` mark kept so "via Scrolller" still rises), so the video
 * doors play the gif clips the site does have. A manifest with even one plain clip (the kit server's, which has
 * Scrolller VIDEO pages, or a library) is handed on untouched. Web mode only, like the rest of this file.
 */
const LOOP_MARK_RE = /^(online\d{1,3}:)?loop:/i;
export function clipsFromLoops(routed) {
  const r = routed && typeof routed === 'object' ? routed : { images: [], videos: [], routed: 0, dropped: 0 };
  const videos = Array.isArray(r.videos) ? r.videos : [];
  const loops = videos.filter((e) => e && LOOP_MARK_RE.test(String(e.name || '')));
  if (!loops.length || loops.length !== videos.length) return { ...r, clipsFromLoops: 0 };
  const clips = loops.map((e) => ({ name: String(e.name).replace(LOOP_MARK_RE, (m, pct) => pct || ''), url: e.url }));
  return { ...r, videos: videos.concat(clips), clipsFromLoops: clips.length };
}
