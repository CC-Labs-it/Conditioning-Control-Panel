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
 * ==========================================================================*/

const MAP = {
  'ccp.art': '/__art',
  'ccp.assets': '/__media',
  'ccp.content': '/__content',
  'ccp.spirals': '/__spirals',
  'ccp.mod': '/__mod',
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
