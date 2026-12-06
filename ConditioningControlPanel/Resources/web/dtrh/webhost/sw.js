/* ============================================================================
 * webhost/sw.js - the WebView2 virtual hosts, rebuilt as a service worker for
 * the browser (web mode only; registered by webhost/vhost.js).
 *
 * Inside the desktop app WebView2 maps https://ccp.art, ccp.assets, ccp.content,
 * ccp.spirals, ccp.mod and ccp.game onto local folders, and the page's code says
 * those absolute URLs in about fourteen files (<img>, CSS backgrounds built in
 * innerHTML, three.js texture loads, <video> with Range requests, Audio(),
 * fetch). In a plain browser those hosts do not exist. Rather than edit every
 * caller, this worker answers each of those requests from the same origin the
 * page came from, under the kit server's read-only mounts:
 *
 *   https://ccp.art/...      -> /__art/...
 *   https://ccp.assets/...   -> /__media/...
 *   https://ccp.content/...  -> /__content/...
 *   https://ccp.spirals/...  -> /__spirals/...
 *   https://ccp.mod/...      -> /__mod/...
 *   https://ccp.game/...     -> /...            (the web root itself)
 *
 * The answer is a same-origin response, so it is CORS-clean for WebGL uploads
 * even when the element asked with crossOrigin="anonymous". A Range header is
 * passed through untouched, so the server's 206 reaches the <video> element.
 * Every other request is left alone (no respondWith), so the page's own files
 * load exactly as they would without the worker.
 *
 * The worker must control /dtrh/, one folder above this file, so the server
 * sends `Service-Worker-Allowed: /dtrh/` with it (C:/wt-vr-kit/dtrh/serve-dtrh.mjs).
 *
 * ON THE WEBSITE the game lives at /dtrh-vr/ and its mounts inside that folder
 * (/dtrh-vr/__art/ ...), never at the site root. The production host says so
 * through webhost/config.js, and webhost/vhost.js registers this worker as
 * sw.js?mounts=/dtrh-vr. The base is read back from this script's own url and
 * put in front of every mount but ccp.game; a missing or malformed one is the
 * kit's root, so the kit server sees exactly the requests it always saw.
 * ==========================================================================*/

/** `?mounts=<base>`: a same-origin path of plain characters, no dot segment, no trailing slash; else ''. */
function mountBase(search) {
  let v = '';
  try { v = new URLSearchParams(search || '').get('mounts') || ''; } catch (err) { return ''; }
  if (!/^\/[A-Za-z0-9._~\-/]*$/.test(v) || v.startsWith('//')) return '';
  if (v.split('/').some((seg) => seg === '.' || seg === '..')) return '';
  return v.replace(/\/+$/, '');
}
const BASE = mountBase(self.location && self.location.search);

const MAP = {
  'ccp.art': BASE + '/__art',
  'ccp.assets': BASE + '/__media',
  'ccp.content': BASE + '/__content',
  'ccp.spirals': BASE + '/__spirals',
  'ccp.mod': BASE + '/__mod',
  'ccp.game': '',
};

self.addEventListener('install', () => { self.skipWaiting(); });
self.addEventListener('activate', (e) => { e.waitUntil(self.clients.claim()); });

self.addEventListener('fetch', (e) => {
  let u;
  try { u = new URL(e.request.url); } catch (err) { return; }
  if (u.protocol !== 'https:' || !Object.prototype.hasOwnProperty.call(MAP, u.hostname)) return;
  const target = self.location.origin + MAP[u.hostname] + u.pathname + u.search;
  e.respondWith(forward(e.request, target));
});

async function forward(req, target) {
  const headers = new Headers();
  const range = req.headers.get('range');
  if (range) headers.set('range', range);
  const method = req.method === 'HEAD' ? 'HEAD' : 'GET';
  try {
    return await fetch(target, { method, headers, credentials: 'same-origin', redirect: 'follow' });
  } catch (err) {
    // The kit server is gone or refused: answer like a missing file, which every caller
    // in the game already degrades from (a 404 on a virtual host), never a thrown fetch.
    return new Response('', { status: 504, statusText: 'web host unreachable' });
  }
}
