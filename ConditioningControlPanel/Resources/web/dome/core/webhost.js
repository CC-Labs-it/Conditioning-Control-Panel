/* ============================================================================
 * dome/core/webhost.js - where the dome finds its pool, its pictures and its
 * sounds (ship wave, lane TREE). The dome's ONE seam to a production host.
 *
 * The dome was written against the kit server on the owner's PC
 * (C:/wt-vr-kit/dome/serve-dome.mjs), which answers at the server ROOT:
 *   /__media/manifest.json          the inner manifest (the owner's library and the inner Scrolller pool)
 *   /__dome/pool.json?niches=..     the dome pool (feed/media.js)
 *   /__remote/<encoded url>         the no-store pass-through for a Scrolller url
 *   /__dome/fyp_stats.json          the desktop FYP's own watch stats (main.js)
 *   /__dome/subliminals.json        the owner's own active words (presets/index.js, `words: mine`)
 *   /__content/ /__sfx/ /__sounds/ /__dome/sfx/ /__lofi/   the sound mounts (sound/*.js)
 *   /fuzz/assets/lofi/tracks.js     the lo-fi list (sound/index.js)
 * Those stay the DEFAULT: with no config every address the page asks for is the
 * one it asked for before this file existed (dome/tests/t-ship-webhost.test.mjs
 * proves it string by string).
 *
 * A production host (the website's copy at /dome-vr/) says something else by
 * setting one global from a classic <script> above main.js:
 *
 *   window.__domeWebHostConfig = {
 *     manifest: () => Promise<{images, videos}>   the inner manifest, in place of fetching it
 *     pool: ({ niches, since, want, fill, wait }) => Promise<{images, videos, seq, state}>
 *                                         what /__dome/pool.json answers, same shape, same `since` and niche rules
 *     remote: (url) => same-origin path    the pass-through for one Scrolller url (the site's relay)
 *     sounds: { '<kit prefix>': '<same-origin path>' | null, ... }
 *                                         each sound mount the page names, moved; a kit url under no key here is
 *                                         not asked for on the site (a key may also be one whole file path)
 *     voiceSubset: true                   the speech layer draws only lines the DtRH voice subset lists
 *                                         (dtrh/webhost/voiceSubset.js, the list the site's /dtrh-vr/ carries)
 *     lofiTracks: () => Promise<[{ id, title, station, url, duration }]>
 *                                         the lo-fi list, in place of fuzz/assets/lofi/tracks.js
 *     ownFiles: false                     the owner's own files (fyp_stats.json, subliminals.json) do not exist
 *   };
 *
 * Every value is checked here and a bad one falls back field by field, never
 * off the page's own origin: a path must pass DtRH's isSameOriginPath (the same
 * check dtrh/webhost/config.js gives its own seam, imported, not copied). In
 * site mode a pool or manifest that is not an object is an empty answer, a
 * remote url the host cannot route is dropped, and the owner's files are never
 * asked for (the `words: mine` option then keeps the preset's words, exactly as
 * the kit route's 404 does).
 *
 * The third mode, `bridge` (lane PAGE, the CCP home bridge, core/bridge.js): the house attaches the bridge client with
 * setBridge(); while it is on, the CCP app on the player's PC is the ONE cross-origin target, for exactly its routes,
 * token added: the cut game's video (cut.resolve / media / poster), the player's own pictures merged into the site's
 * manifest, their phrases (wordsUrl) and the desktop FYP stats (statsUrl). Everything else keeps the host's rules
 * (`base` says which). The cut game's levels come from the kit's routes on the kit and from static files beside the
 * page everywhere else (cutRoutes, STATIC_LEVELS); with no bridge on the site, cut.resolve is null.
 * ==========================================================================*/

import { isSameOriginPath, isSameOriginTarget } from '../../dtrh/webhost/config.js';
import { voiceAllow } from '../../dtrh/webhost/voiceSubset.js';
import { htIdOf, mergeManifest } from './bridge.js';

export const CONFIG_GLOBAL = '__domeWebHostConfig';

/** The kit server's addresses: the default, and the fallback for any bad field. */
export const KIT = Object.freeze({
  manifest: '/__media/manifest.json',
  pool: '/__dome/pool.json',
  remotePrefix: '/__remote/',
  stats: '/__dome/fyp_stats.json',
  words: '/__dome/subliminals.json',
  lofiTracks: '/fuzz/assets/lofi/tracks.js',
});

/** The pool query the page has always sent (feed/media.js before this file): niches, since, want, then fill and
 *  wait for a preset switch's first answer. Pure. */
export function poolQuery({ niches = [], since = 0, want = 0, fill = null, wait = null } = {}) {
  const extra = fill != null || wait != null ? `&fill=${fill | 0}&wait=${wait | 0}` : '';
  return `${KIT.pool}?niches=${encodeURIComponent(niches.join(','))}&since=${since | 0}${want > 0 ? '&want=' + (want | 0) : ''}${extra}`;
}

/** The kit's pass-through for one Scrolller url. Pure. */
export const kitRemote = (url) => KIT.remotePrefix + encodeURIComponent(url);

/** A sound mount table made safe: kit prefixes (same-origin paths) to same-origin paths or null. A key ending in
 *  '/' maps a folder and its value must end in '/'; any other key is one file and maps to one file. */
export function cleanSounds(raw) {
  const out = [];
  if (!raw || typeof raw !== 'object') return out;
  for (const [k, v] of Object.entries(raw)) {
    if (!isSameOriginPath(k)) continue;
    const dir = k.endsWith('/');
    if (v === null) { out.push([k, null]); continue; }
    if (!isSameOriginPath(v) || v.includes('%') || dir !== v.endsWith('/')) continue;
    out.push([k, v]);
  }
  return out.sort((a, b) => b[0].length - a[0].length);   // the longest key wins
}

/** Kit sound urls -> the urls to try here: in kit mode the same list; in site mode each moved by its longest
 *  mount key, a url under no key (or under a null one) left out, repeats dropped. Pure. */
export function mapSounds(urls, table, site) {
  const list = Array.isArray(urls) ? urls.filter((u) => typeof u === 'string' && u) : [];
  if (!site) return list.slice();
  const out = [];
  for (const u of list) {
    const hit = table.find(([k]) => (k.endsWith('/') ? u.startsWith(k) : u === k));
    if (!hit || hit[1] === null) continue;
    const moved = hit[0].endsWith('/') ? hit[1] + u.slice(hit[0].length) : hit[1];
    if (!out.includes(moved)) out.push(moved);
  }
  return out;
}

/** One lo-fi track from a host list: { id, title, station, url, duration }, or null. Only https urls or same-origin
 *  paths. Pure. */
export function cleanTrack(t) {
  if (!t || typeof t !== 'object' || typeof t.id !== 'string' || !t.id || typeof t.url !== 'string') return null;
  const ok = isSameOriginPath(t.url) || /^https:\/\/[a-z0-9.-]+\/[\w./-]*\.mp3$/i.test(t.url);
  if (!ok) return null;
  return { id: t.id.slice(0, 80), title: String(t.title || t.id).slice(0, 120), station: typeof t.station === 'string' ? t.station : '',
    src: t.url, url: t.url, duration: Number(t.duration) || 0 };
}

/** Lane PAGE (the CCP home bridge): the cut game's levels, shipped as static files beside the page (dome/cut/tracks/),
 *  so a host with no kit routes still has them. index.json is what the kit's /__cut/tracks.json answers. */
export const STATIC_LEVELS = Object.freeze({ index: 'cut/tracks/index.json', dir: 'cut/tracks/' });
const domeFile = (rel) => new URL('../' + rel, import.meta.url).href;

/**
 * Lane PAGE: where the cut game (Session and Play) finds its videos and levels. Pure but for the bridge it reads.
 *   kit       the kit server's /__cut/ routes, as ever
 *   site      the levels as static files; no pool, no hand levels, no video (resolve is null: Session and Play need
 *             the CCP app)
 *   a bridge that is on: the video (resolve, media, poster) from the CCP app on the PC; the levels stay the host's
 * -> { pool(), tracks(), track(id), hand(id), resolve(target), media(path), poster(id), canResolve(), headers(), ready() }
 * ready() resolves once a connect check that is running has ended (a pick that brought its pairing waits for it); lane
 * LOBBY2: on the site a pairing that did not answer yet is asked once more first, where the browser allows it unpressed.
 */
export function cutRoutes(base, bridge = null) {
  const kit = base === 'kit';
  const on = () => !!(bridge && bridge.on);
  const enc = (id) => encodeURIComponent(String(id));
  return {
    pool: () => (kit ? '/__cut/pool.json' : null),
    tracks: () => (kit ? '/__cut/tracks.json' : domeFile(STATIC_LEVELS.index)),
    track: (id) => (!/^\d{1,9}$/.test(String(id)) ? null : kit ? '/__cut/track/' + enc(id) + '.json' : domeFile(STATIC_LEVELS.dir + enc(id) + '.json')),
    hand: (id) => (kit ? '/__cut/hand/' + enc(id) + '.json' : null),
    canResolve: () => kit || on(),
    /** The address that reads one video, fresh at every start: the bridge's by id when it is on, else the kit's. */
    resolve(target) {
      if (on()) { const id = htIdOf(target); return id ? bridge.url('/__cut/resolve', { id }) : null; }
      return kit ? '/__cut/resolve?u=' + encodeURIComponent(target) : null;
    },
    /** A resolve answer's media or poster path: on the bridge, its absolute address with the token; on the kit, as is. */
    media(path) {
      if (typeof path !== 'string' || !path) return null;
      if (on()) { const p = path.split('?')[0]; return /^\/__cut\/(media|poster)\/\d{1,9}$/.test(p) ? bridge.url(p) : null; }
      return kit && path.startsWith('/__cut/') ? path : null;
    },
    poster: (id) => (!/^\d{1,9}$/.test(String(id)) ? null : on() ? bridge.url('/__cut/poster/' + id) : kit ? '/__cut/poster/' + enc(id) : null),
    headers: () => (on() ? bridge.headers() : {}),
    // preview bug 2: true when the website says the CCP app runs and its trusted PC does not answer (the load card's line)
    blocked: () => !!(bridge && typeof bridge.blocked === 'function' && bridge.blocked()),
    // lane LOBBY2: on the site a pick inside VR asks a pairing that did not answer yet once more (bridge.ensure)
    ready: () => (!bridge ? Promise.resolve()
      : !kit && typeof bridge.ensure === 'function' ? bridge.ensure()
        : typeof bridge.whenSettled === 'function' ? bridge.whenSettled() : Promise.resolve()),
  };
}

const EMPTY = () => ({ images: [], videos: [] });
const isObj = (v) => !!v && typeof v === 'object' && !Array.isArray(v);

/**
 * The resolved seam: { mode: 'kit'|'site', manifest(), pool(q), remote(url), statsUrl, wordsUrl, ownFiles, sound(urls),
 *   voiceAllow(voice), lofiTracks() }.
 * raw: the production host's object (window.__domeWebHostConfig by default); absent = the kit.
 * fetchImpl: the fetch the kit mode uses (the page's own by default).
 */
export function resolveDomeHost(raw, { fetchImpl = null } = {}) {
  const o = isObj(raw) ? raw : null;
  const site = !!o;
  const f = (...a) => (fetchImpl || fetch)(...a);
  const sounds = site ? cleanSounds(o.sounds) : [];
  // lane PAGE: the CCP home bridge (core/bridge.js), attached by the house when a pairing is known; while it is on, the
  // host is in mode 'bridge': its routes go to the PC, everything else keeps this host's rules
  let bridge = null;
  const on = () => !!(bridge && bridge.on);
  let blockedProbe = null;   // preview bug 2: the house's bridge door says whether Windows probably blocks the headset

  async function baseManifest() {
    if (!site) {
      const res = await f(KIT.manifest, { cache: 'no-store' });
      return res.ok ? res.json() : {};
    }
    if (typeof o.manifest !== 'function') return EMPTY();
    try { const m = await o.manifest(); return isObj(m) ? m : EMPTY(); } catch (e) { return EMPTY(); }
  }
  /** The manifest; on the site with the bridge on, the PC's own pictures merged in (the kit already is the PC). */
  async function manifest() {
    const m = await baseManifest();
    if (!site || !on()) return m;
    let pc = null;
    try { pc = await bridge.manifest(); } catch (e) { pc = null; }
    return pc ? mergeManifest(m, pc) : m;
  }

  /** What the kit's /__dome/pool.json answers. Kit: the same request as ever (a failed answer throws, as it did);
   *  site: the host's answer, which must be an object (anything else throws, so the caller counts a failure). */
  async function pool(q) {
    if (!site) {
      const r = await f(poolQuery(q), { cache: 'no-store' });
      if (!r.ok) throw new Error('pool ' + r.status);
      return r.json();
    }
    if (typeof o.pool !== 'function') throw new Error('pool: none on this host');
    const a = await o.pool({ niches: (q && q.niches) || [], since: (q && q.since) | 0, want: (q && q.want) | 0,
      fill: q && q.fill != null ? q.fill | 0 : null, wait: q && q.wait != null ? q.wait | 0 : null });
    if (!isObj(a)) throw new Error('pool: no answer');
    return a;
  }

  const remote = site
    ? (url) => { if (typeof o.remote !== 'function') return null; try { const p = o.remote(url); return isSameOriginTarget(p) ? p : null; } catch (e) { return null; } }
    : kitRemote;

  const own = !site || o.ownFiles === true;
  const subset = site && o.voiceSubset === true;

  // preview bug 2 (12 Dec, ccp-bugs #1861): the wrapper carries ensure too, so a Session or Play picked inside VR asks a
  // pairing that did not answer yet once more (cutRoutes ready); without it the pick went straight to "need the CCP app"
  const cut = cutRoutes(site ? 'site' : 'kit', { get on() { return on(); }, url: (p, q) => bridge.url(p, q), headers: () => bridge.headers(),
    whenSettled: () => (bridge && typeof bridge.whenSettled === 'function' ? bridge.whenSettled() : Promise.resolve()),
    ensure: () => (bridge && typeof bridge.ensure === 'function' ? bridge.ensure() : Promise.resolve(bridge ? bridge.state : 'none')),
    blocked: () => { try { return !!(blockedProbe && blockedProbe()); } catch (e) { return false; } } });

  return {
    /** 'kit' | 'site', or 'bridge' while the CCP app's bridge is on (base says which host is under it). */
    get mode() { return on() ? 'bridge' : site ? 'site' : 'kit'; },
    base: site ? 'site' : 'kit',
    /** Lane PAGE: attach the bridge client (core/bridge.js createBridge), or null. */
    setBridge(b) { bridge = b && typeof b === 'object' ? b : null; },
    /** Preview bug 2: fn() -> whether the website says the CCP app runs while its trusted PC does not answer, or null. */
    setBlocked(fn) { blockedProbe = typeof fn === 'function' ? fn : null; },
    get bridge() { return bridge; },
    /** Lane PAGE: the cut game's routes (cutRoutes above). */
    cut,
    manifest,
    pool,
    remote,
    get statsUrl() { return on() ? bridge.url(KIT.stats) : own ? KIT.stats : null; },
    get wordsUrl() { return on() ? bridge.url(KIT.words) : own ? KIT.words : null; },
    /** Lane MINE: the player's own files (pictures folder, phrases) exist beside this page (false on the site, true
     *  there too while the CCP app's bridge is on). */
    get ownFiles() { return own || on(); },
    /** Lane PAGE: an own picture on the bridge (an absolute address of its /__media/own/ route): its id, else null. */
    bridgeOwnId(url) {
      if (!on() || typeof url !== 'string' || !bridge.owns(url)) return null;
      const m = /\/__media\/own\/([^?#]+)/.exec(url);
      return m ? 'pc/' + m[1] : null;
    },
    sound: (urls) => mapSounds(urls, sounds, site),
    /** The 'mod/file' keys the speech layer may play for a voice, or null (no limit: the kit). */
    voiceAllow: (voice) => (subset ? voiceAllow(voice === 'circe' ? 'circe' : 'sissy') : null),
    /** The host's lo-fi list, or null (the kit: tracks.js as ever). */
    async lofiTracks() {
      if (!site || typeof o.lofiTracks !== 'function') return null;
      try {
        const list = await o.lofiTracks();
        return (Array.isArray(list) ? list : []).map(cleanTrack).filter(Boolean);
      } catch (e) { return []; }
    },
  };
}

let current = null;
/** The seam this page runs with: the global a production host set before the modules ran, else the kit's. */
export function domeHost() {
  if (current) return current;
  let raw = null;
  try { raw = (typeof window !== 'undefined' && window[CONFIG_GLOBAL]) || null; } catch (e) { raw = null; }
  current = resolveDomeHost(raw);
  return current;
}
/** Tests only: forget the resolved seam (the next domeHost() reads the global again). */
export function resetDomeHost() { current = null; }
