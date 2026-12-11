/* ============================================================================
 * engine/xr/warren/images.js - the Warren's art (logo, unlock icons, the
 * intro hero, the how-to pictures) decoded once per url for canvas panels.
 *
 * get(url, onSettle) returns the decoded image once it is ready (else null)
 * and, while it is still loading, calls onSettle(ok) once it settles, so a
 * panel can redraw (never at once for a settled url, so a draw that asks for
 * its art cannot set itself dirty again). A failed url
 * stays failed: the caller draws its glyph or text fallback, as the DOM does
 * when an <img> errors. The art comes through https://ccp.art/, which the web
 * host's service worker serves same-origin, so the canvas never taints.
 * ==========================================================================*/

function defaultLoad(url, done) {
  try {
    const img = new Image();
    img.crossOrigin = 'anonymous';   // a response without CORS fails instead of tainting the canvas
    img.decoding = 'async';
    img.onload = () => done((img.naturalWidth || img.width) > 0 ? img : null);
    img.onerror = () => done(null);
    img.src = url;
  } catch (e) { done(null); }
}

export function createImageCache(load = defaultLoad) {
  const cache = new Map();   // url -> { img, ok, waiters }
  function get(url, onSettle) {
    if (!url) return null;
    let e = cache.get(url);
    if (!e) {
      e = { img: null, ok: null, waiters: [] };
      cache.set(url, e);
      load(url, (img) => {
        e.img = img || null;
        e.ok = !!img;
        for (const f of e.waiters.splice(0)) { try { f(e.ok); } catch (err) { /* ignore */ } }
      });
    }
    if (onSettle && e.ok == null && !e.waiters.includes(onSettle)) e.waiters.push(onSettle);
    return e.ok ? e.img : null;
  }
  /** true / false once settled, null while loading or never asked. */
  function state(url) { const e = cache.get(url); return e ? e.ok : null; }
  function clear() { cache.clear(); }
  return { get, state, clear };
}
