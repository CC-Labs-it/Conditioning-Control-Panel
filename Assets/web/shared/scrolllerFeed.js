/* shared/scrolllerFeed.js - the one host Scrolller feed helper (24h TTL, device-origin & scrolller.com row validation).
 *
 * DISPLAY ONLY. Scrolller's media hosts send no CORS headers, so the browser shows their pictures but never
 * lets them enter the GPU or be read back. Stills go to the flash-burst page canvas (stillFor) and, with the
 * GIF-style clips (`kind: 'video'` rows, muted <video>, metadata only here), to display-only world panels behind
 * depth-tested windows in the game canvas (render/webMediaScreens.js). Nothing here fetches:
 * each <img> / <video> is loaded by the browser itself, and
 * the rows come from the host, which asks api.scrolller.com from this same browser (no CC Labs server
 * touches a byte). The desktop host never sends the message, so there it stays empty.
 *
 * Consent is the host's: the page asks with `set-setting` { key: 'media.remoteConsent', value } and only the
 * `setting` echo (what is stored) moves the switch. A closed gate arrives as an empty feed.
 *
 * DEVICE ORIGIN (phone, `caps.scrolller.origin === 'device'`): the host caches each picture and serves it from the
 * page's own loopback server, so its rows are same-origin stills with no CORS problem. The guard flips: only the
 * page's own origin passes, a scrolller.com url is refused. No element is made here: `deviceRows` goes to
 * host/devicePictures.js, which puts them on the real world screens. Without the origin nothing here changes.
 * A host that says `caps.scrolller.clips` (the desktop) may also send `kind: 'video'` rows from that origin; without
 * it (the phone) a clip row is refused like any other stranger.
 */
export const MAX_FEED_ROWS = 12;
export const SCROLLLER_TTL_MS = 24 * 60 * 60 * 1000;
const NO_ROWS = Object.freeze([]);
const SCROLLLER_MEDIA = /^https:\/\/([a-z0-9-]+\.)*scrolller\.com\//i;
/** A feed clip is a <video> element (test fakes say so with tagName). */
export const isVideo = (el) => String(el?.tagName || '').toUpperCase() === 'VIDEO';
// A clip is usable once its metadata is in (HAVE_METADATA); each world face still waits for its own frame.
const loaded = (el) => isVideo(el) ? !el.error && el.readyState >= 1 : el.complete && el.naturalWidth > 0;

/** A device-origin row url: absolute, on exactly this page's origin, no credentials. The parsed href, or ''. */
export function deviceUrl(url, pageOrigin) {
  if (typeof url !== 'string' || !pageOrigin || pageOrigin === 'null' || !/^https?:\/\//i.test(url)) return '';
  try {
    const u = new URL(url);
    return u.origin === pageOrigin && !u.username && !u.password ? u.href : '';
  } catch { return ''; }
}

/** The rows a device-origin feed may carry: v1, stills (never svg) and, only with `clips`, clips, on the page's own origin, deduped, capped. */
export function deviceRows(msg, pageOrigin, clips = false, limit = MAX_FEED_ROWS) {
  if (!msg || msg.v !== 1 || !Array.isArray(msg.rows)) return [];
  const out = [], seen = new Set();
  for (const r of msg.rows) {
    if (out.length >= limit) break;
    const clip = clips && r?.kind === 'video';
    const url = r?.kind === 'image' || clip ? deviceUrl(r.url, pageOrigin) : '';
    if (!url || seen.has(url) || /\.svg($|[?#])/i.test(url) || (r.mime !== undefined && !(clip ? /^video\//i : /^image\/(?!svg)/i).test(String(r.mime)))) continue;
    seen.add(url); out.push({ url, kind: clip ? 'video' : 'image' });
  }
  return out;
}

/** The rows a feed message may carry: v1, https on a scrolller.com host, stills and GIF-style clips, deduped, capped. */
export function feedRows(msg, limit = MAX_FEED_ROWS) {
  if (!msg || msg.v !== 1 || !Array.isArray(msg.rows)) return [];
  const out = [], seen = new Set();
  for (const r of msg.rows) {
    if (out.length >= limit) break;
    const url = r && typeof r.url === 'string' ? r.url : '';
    if ((r?.kind !== 'image' && r?.kind !== 'video') || !SCROLLLER_MEDIA.test(url) || seen.has(url)) continue;
    seen.add(url);
    if (r.kind === 'image') { out.push({ url, kind: 'image' }); continue; }
    const poster = typeof r.poster === 'string' && SCROLLLER_MEDIA.test(r.poster) ? r.poster : '';
    out.push(poster ? { url, kind: 'video', poster } : { url, kind: 'video' });
  }
  return out;
}

/** A display-only clip: muted, inline, looping. It never asks for CORS: nothing reads it back. */
export function displayVideo(doc = globalThis.document) {
  const v = doc?.createElement('video');
  if (!v) return null;
  v.muted = true; v.defaultMuted = true; v.playsInline = true; v.loop = true;
  v.setAttribute?.('muted', ''); v.setAttribute?.('playsinline', '');
  return v;
}

/** The host catalog a feed carries: [{ id, label }] with plain ids and short labels, or null when absent. */
export function feedCatalog(msg) {
  if (!Array.isArray(msg?.catalog)) return null;
  const out = [];
  for (const c of msg.catalog) {
    if (out.length >= 40) break;
    if (typeof c?.id === 'string' && /^[a-z0-9_-]{1,24}$/.test(c.id) && typeof c.label === 'string' && c.label.length <= 24
      && !out.some((x) => x.id === c.id)) out.push({ id: c.id, label: c.label });
  }
  return out.length ? out : null;
}

/** Require an explicit host capability. Browser defaults after init timeout grant no remote pictures. */
export async function createHostScrolllerFeed(options = {}) {
  const init = await options.bridge.init;
  return init?.caps?.scrolller ? createScrolllerFeed(options) : null;
}

export function createScrolllerFeed({ bridge, makeImage = () => new Image(), makeVideo = () => displayVideo(), now = () => Date.now() } = {}) {
  // stills: the flash burst's pictures, the image rows plus each clip's poster. The host sends a clip's poster on
  // its row and never again as a still, so in a GIF niche the posters are the only stills (2026-10-30).
  let pictures = [], stills = [], consent = null, disposed = false, catalog = null, expires = 0;
  // Device origin (the phone): the guard's page origin, the rows for host/devicePictures.js and the last message,
  // kept so a feed that lands before the init named the origin is read again under the right guard.
  let pageOrigin = '', device = NO_ROWS, last = null, deviceClips = false;
  // A player's press asked the phone's consent sheet and no echo has answered yet.
  let asking = false;
  const declined = new Set();
  const listeners = new Set();
  const notify = () => { for (const fn of listeners) { try { fn(consent); } catch (e) { console.warn('[scrolller]', e); } } };
  /** Release every element; a clip also drops its poster and load() frees its decoder. */
  function drop(list) {
    for (const el of list) {
      try {
        el.removeAttribute('src');
        if (isVideo(el)) { el.removeAttribute('poster'); el.load?.(); }
      } catch { /* gone */ }
    }
  }
  function apply(msg) {
    if (disposed) return;
    last = msg;
    const next = feedCatalog(msg);
    if (next && JSON.stringify(next) !== JSON.stringify(catalog)) { catalog = next; notify(); }
    if (pageOrigin) {
      device = consent === false ? NO_ROWS : deviceRows(msg, pageOrigin, deviceClips);
      expires = now() + SCROLLLER_TTL_MS;
      return;
    }
    const rows = consent === false ? [] : feedRows(msg), old = [...pictures, ...stills];
    expires = now() + SCROLLLER_TTL_MS;
    const still = (url) => { const img = makeImage(); img.decoding = 'async'; img.src = url; return img; };
    stills = [];
    pictures = rows.map(({ url, kind, poster }) => {
      if (kind === 'video') {   // metadata only here: the world face that shows it loads the frames
        const v = makeVideo();
        if (!v) return null;
        v.preload = 'metadata';
        if (poster) { v.poster = poster; stills.push(still(poster)); }
        v.src = url;
        return v;
      }
      const img = still(url);
      stills.push(img);
      return img;
    }).filter(Boolean);
    drop(old);
  }
  function echo(m) {
    if (disposed || m?.key !== 'media.remoteConsent') return;
    consent = m.value === true;
    if (!consent) release();
    const refused = asking && !consent;
    asking = false;
    if (refused) for (const fn of declined) { try { fn(); } catch (e) { console.warn('[scrolller]', e); } }
    notify();
  }
  const offFeed = bridge?.on('scrolller-feed', apply);
  const offEcho = bridge?.on('setting', echo);
  const release = () => { drop(pictures); drop(stills); pictures = []; stills = []; device = NO_ROWS; };
  const current = () => {
    if (now() >= expires || consent === false) release();
    return pictures;
  };
  const readyStills = () => { current(); return stills.filter(loaded); };
  return {
    /** The stored consent from the last echo, or null before any echo. */
    get consent() { return consent; },
    /** Device origin: rows are same-origin from now on (idempotent), clips only when the host offers them; a feed already here is read again. */
    useDeviceOrigin(origin, { clips = false } = {}) {
      if (disposed || !origin || pageOrigin === origin) return;
      release(); pageOrigin = origin; deviceClips = clips === true;
      if (last) apply(last);
    },
    /** Device origin: the rows now in force; the same array until a feed replaces it, empty past consent or expiry. */
    get deviceRows() {
      if (device !== NO_ROWS && (now() >= expires || consent === false)) device = NO_ROWS;
      return device;
    },
    get count() { return current().length; },
    get ready() { return current().filter(loaded).length; },
    /** Loaded stills only (clip posters count): the flash burst shows at most this many cards per hit. */
    get stillCount() { return readyStills().length; },
    /** A loaded display-only picture or clip (<video>) for a world panel, or null. */
    sourceFor(seed = 0) {
      const ready = current().filter(loaded);
      return ready.length ? ready[Math.abs(Math.trunc(seed)) % ready.length] : null;
    },
    /** A loaded still (or a clip's poster) for the flash-burst page canvas, never a clip, or null. */
    stillFor(seed = 0) {
      const ready = readyStills();
      return ready.length ? ready[Math.abs(Math.trunc(seed)) % ready.length] : null;
    },
    /** The niches the host can serve ([{ id, label }]), from its last feed; null until one lands. */
    get catalog() { return catalog; },
    /** `ask`: the player's own press on a device-origin host (the host may show its sheet). No other frame carries it. */
    setConsent(on, ask = false) {
      asking = ask === true && on === true && !!pageOrigin;
      bridge?.send(asking ? { type: 'set-setting', key: 'media.remoteConsent', value: true, ask: true }
        : { type: 'set-setting', key: 'media.remoteConsent', value: on === true });
    },
    /** Device origin: an echo answered false to a pending ask. */
    onDeclined(fn) { declined.add(fn); return () => declined.delete(fn); },
    /** This course's niches (host/scrolllerNiches.js): the host draws the next pictures from them. */
    setNiches(track, niches) { bridge?.send({ type: 'scrolller-niches', track: String(track || ''), niches: [...niches] }); },
    subscribe(fn) { listeners.add(fn); return () => listeners.delete(fn); },
    dispose() { disposed = true; offFeed?.(); offEcho?.(); release(); listeners.clear(); declined.clear(); },
  };
}
