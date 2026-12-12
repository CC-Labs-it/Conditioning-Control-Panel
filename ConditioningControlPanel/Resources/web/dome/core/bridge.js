/* ============================================================================
 * dome/core/bridge.js - the CCP home bridge, the headset side (lane PAGE,
 * 2026-12-10; brief C:/wt-vr-kit/ccp/BRIEF-BRIDGE.md).
 *
 * The CCP app on the player's PC answers a few of the kit server's routes over
 * HTTPS on the home network (https://<the PC's LAN address>:<port>/), behind a
 * fresh token each time it starts. The PC sends { url, token } in its intent's
 * `bridge` field; the page talks to that one origin, for exactly these routes,
 * and nothing else ever leaves the page's own origin (core/webhost.js keeps the
 * site rules for everything else):
 *   /__bridge/hello              the connect check: { app: 'ccp', version, routes }
 *   /__bridge/accept?return=     the PC's own page, opened once to accept its certificate
 *   /__cut/resolve?id=<id>       a HypnoTube video read from the page CCP opened
 *   /__cut/media/<id>, /__cut/poster/<id>
 *   /__media/manifest.json, /__media/own/<id>   the player's own pictures (opaque ids)
 *   /__dome/subliminals.json, /__dome/fyp_stats.json
 * The token rides as ?t= on every address (a <video> sends no headers) and as
 * Authorization: Bearer on this file's own fetches.
 *
 * Where a pairing comes from: the intent heard by house/remote.js, the address
 * (?bridge=<url>&bt=<token>, the kit and a lobby that forwards it; the page
 * takes them out of its address at once), or this headset's storage (kept
 * KEEP_MS, dropped on a 401: the app restarted and its token changed).
 *
 * The Quest asks once for Local Network Access, and only on a request that
 * follows a press (spike REACH); the PC's certificate is self-signed, so the
 * first fetch fails until the player opens the accept page once. So the page
 * tries by itself only when the permission is already granted (or the browser
 * has no such permission); otherwise the flat page's connect button does the
 * first fetch (house/bridgeDoor.js).
 *
 * Pure but for createBridge, which only calls what it is handed.
 * ==========================================================================*/

export const BRIDGE = Object.freeze({
  storeKey: 'vr-bridge:pair',
  keepMs: 24 * 3600 * 1000,
  helloMs: 8000,
  urlParam: 'bridge',
  tokenParam: 'bt',
  // lane HSUX: the marker the bridge's accept page adds to the return address when it sends the player back by itself
  okParam: 'bridgeok',
});

/** The bridge's fixed routes; media, poster and own files are matched by ROUTE_RES. */
export const ROUTES = Object.freeze(['/__bridge/hello', '/__bridge/accept', '/__cut/resolve', '/__media/manifest.json',
  '/__dome/subliminals.json', '/__dome/fyp_stats.json']);
const ROUTE_RES = Object.freeze([/^\/__cut\/(media|poster)\/\d{1,9}$/, /^\/__media\/own\/[A-Za-z0-9_-]{1,64}(\.[A-Za-z0-9]{1,5})?$/]);
const TOKEN_RE = /^[A-Za-z0-9_-]{32,128}$/;

export const routeAllowed = (path) => typeof path === 'string' && (ROUTES.includes(path) || ROUTE_RES.some((re) => re.test(path)));

function v4(host) {
  const m = /^(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})$/.exec(String(host || ''));
  if (!m) return null;
  const n = m.slice(1).map(Number);
  return n.some((x) => x > 255) ? null : n;
}
/** A private home address (10/8, 172.16/12, 192.168/16); loopback only when asked (the kit on this PC). */
export function privateHost(host, { loopback = false } = {}) {
  const n = v4(host);
  if (!n) return false;
  if (n[0] === 127) return !!loopback;
  return n[0] === 10 || (n[0] === 172 && n[1] >= 16 && n[1] <= 31) || (n[0] === 192 && n[1] === 168);
}

/** { url, token } as the PC sends it -> { origin, base, token } or null. https only, a private IPv4 address, no path. */
export function readPair(raw, { loopback = false } = {}) {
  if (!raw || typeof raw !== 'object') return null;
  const token = typeof raw.token === 'string' ? raw.token : '';
  if (!TOKEN_RE.test(token) || typeof raw.url !== 'string' || raw.url.length > 80) return null;
  let u;
  try { u = new URL(raw.url); } catch (e) { return null; }
  if (u.protocol !== 'https:' || u.username || u.password || u.search || u.hash || (u.pathname !== '/' && u.pathname !== '')) return null;
  if (!privateHost(u.hostname, { loopback })) return null;
  return { origin: u.origin, base: u.origin + '/', token };
}

/** The pairing in an address's query (?bridge=<url>&bt=<token>), or null. */
export function pairFromSearch(search, o) {
  let q;
  try { q = new URLSearchParams(search || ''); } catch (e) { return null; }
  if (!q.has(BRIDGE.urlParam)) return null;
  return readPair({ url: q.get(BRIDGE.urlParam), token: q.get(BRIDGE.tokenParam) }, o);
}
/** The same address without the pairing (so it never sits in the address bar or a return link). */
export function searchWithoutPair(search) {
  let q;
  try { q = new URLSearchParams(search || ''); } catch (e) { return ''; }
  q.delete(BRIDGE.urlParam); q.delete(BRIDGE.tokenParam); q.delete(BRIDGE.okParam);
  const s = q.toString();
  return s ? '?' + s : '';
}

/** Lane HSUX: whether an address came back from the bridge's accept page (its certificate was just accepted). */
export function okFromSearch(search) {
  try { return new URLSearchParams(search || '').get(BRIDGE.okParam) === '1'; } catch (e) { return false; }
}

/** An address on the bridge for one of its routes, the token added; null for any other path. */
export function bridgeUrl(pair, path, query = null) {
  if (!pair || !routeAllowed(path)) return null;
  const q = new URLSearchParams();
  if (query) for (const [k, v] of Object.entries(query)) if (v != null && k !== 't') q.set(k, String(v));
  q.set('t', pair.token);
  return pair.origin + path + '?' + q.toString();
}
/** Whether an absolute address is this bridge's, on one of its routes. */
export function ownsUrl(pair, url) {
  if (!pair || typeof url !== 'string') return false;
  let u;
  try { u = new URL(url); } catch (e) { return false; }
  return u.origin === pair.origin && routeAllowed(u.pathname);
}

/** A HypnoTube page address or a bare id -> the id (digits), or null (the kit's htTarget patterns). */
export function htIdOf(target) {
  const s = String(target == null ? '' : target).trim();
  if (/^\d{1,9}$/.test(s)) return s;
  let u;
  try { u = new URL(s); } catch (e) { return null; }
  const h = u.hostname.toLowerCase();
  if (h !== 'hypnotube.com' && !h.endsWith('.hypnotube.com')) return null;
  const b = /^\/video\/.+-(\d{1,9})\.html$/i.exec(u.pathname) || /^\/video\/(\d{1,9})(?:[/.-]|$)/i.exec(u.pathname);
  return b ? b[1] : null;
}

/**
 * The bridge's /__media/manifest.json made ready for the page: { images, videos, web } where every own entry's url is
 * the bridge's absolute address (token added) and every other entry is dropped. Pure. null for a bad answer.
 */
export function mapManifest(pair, m) {
  if (!pair || !m || typeof m !== 'object') return null;
  const list = (l) => (Array.isArray(l) ? l : []).map((e) => {
    if (!e || typeof e.url !== 'string') return null;
    const path = e.url.split('?')[0];
    if (!/^\/__media\/own\//.test(path)) return null;
    const url = bridgeUrl(pair, path);
    return url ? { name: '', url } : null;
  }).filter(Boolean);
  const w = m.web && typeof m.web === 'object' ? m.web : {};
  const web = {};
  if (['online', 'mixed', 'local'].includes(w.source)) web.source = w.source;
  if (typeof w.consent === 'boolean') web.consent = w.consent;
  if (typeof w.offline === 'boolean') web.offline = w.offline;
  if (w.own && typeof w.own === 'object') web.own = { images: list(w.own.images), videos: list(w.own.videos) };
  return { images: list(m.images), videos: list(m.videos), web };
}

/** The site's manifest and the bridge's together: the PC's own pictures first, the site's Scrolller after; web from the PC. */
export function mergeManifest(site, pc) {
  const s = site && typeof site === 'object' ? site : {};
  if (!pc) return s;
  const arr = (v) => (Array.isArray(v) ? v : []);
  return { ...s, images: [...pc.images, ...arr(s.images)], videos: [...pc.videos, ...arr(s.videos)], web: { ...(s.web && typeof s.web === 'object' ? s.web : {}), ...pc.web } };
}

export const STATES = Object.freeze(['none', 'paired', 'trying', 'on', 'unreached', 'refused', 'wrong']);

/**
 * Preview bug 2 (12 Dec, ccp-bugs #1861, owner's pick A): the one sentence the page adds when the website says the
 * account's CCP app is running, the headset trusts the PC's certificate, and the PC still does not answer. A failed
 * fetch cannot say why, but in that state the usual cause is Windows marking the home Wi-Fi Public, so the firewall
 * drops the headset. Shown on the flat page (house/bridgeDoor.js) and on the in-VR load card (cut/stream/panels.js).
 */
export const BLOCKED_LINE = 'The CCP app is running on your PC, so Windows on the PC is probably blocking the headset: set the Wi-Fi network to Private in the Windows Settings of the PC, or allow the CCP app through Windows Firewall.';

/**
 * createBridge({ fetchFn, storage, permissions, now, loopback, timeoutMs })
 *   -> { state, pair, on, set(raw, from), connect({ pressed }), mayTryAlone(), url(path, query), owns(url),
 *        fetchJson(path, query), manifest(), acceptUrl(returnUrl), forget(), onChange(fn), stats() }
 * States: none (no pairing), paired (known, not tried), trying, on, unreached (no answer: the certificate not accepted
 * yet, the permission refused, or the app closed), refused (401: the app restarted; the pairing is dropped), wrong
 * (something answered that is not the CCP app).
 */
export function createBridge({ fetchFn = (typeof fetch === 'function' ? fetch.bind(globalThis) : null), storage = null,
  permissions = (typeof navigator !== 'undefined' ? navigator.permissions : null), now = () => Date.now(), loopback = false,
  timeoutMs = BRIDGE.helloMs } = {}) {
  const S = { state: 'none', pair: null, from: null, hello: null, tries: 0, presses: 0, ons: 0, fails: 0, refusals: 0, version: null };
  const fns = new Set();
  const emit = () => { for (const f of fns) { try { f(S.state); } catch (e) { /* ignore */ } } };
  const setState = (s) => { if (S.state !== s) { S.state = s; emit(); } };

  function save() {
    if (!storage) return;
    try {
      if (S.pair) storage.setItem(BRIDGE.storeKey, JSON.stringify({ url: S.pair.base, token: S.pair.token, at: now() }));
      else storage.removeItem(BRIDGE.storeKey);
    } catch (e) { /* private mode: this page keeps it */ }
  }
  function load() {
    if (!storage) return null;
    try {
      const j = JSON.parse(storage.getItem(BRIDGE.storeKey) || 'null');
      if (!j || !(now() - Number(j.at) < BRIDGE.keepMs)) return null;
      return readPair(j, { loopback });
    } catch (e) { return null; }
  }

  const api = {
    get state() { return S.state; },
    get pair() { return S.pair; },
    get on() { return S.state === 'on'; },
    /** Where the pairing came from: 'intent', 'live' (the account's live bridge on the intent poll, lane LOBBY2),
     *  'address', 'storage', or null. */
    get from() { return S.from; },
    /** A pairing from the PC (an intent, the live bridge, the address or storage). A new one starts over at 'paired'. */
    set(raw, from = 'intent') {
      const p = raw && raw.origin && raw.token ? readPair({ url: raw.base || raw.origin, token: raw.token }, { loopback }) : readPair(raw, { loopback });
      if (!p) return false;
      if (S.pair && S.pair.origin === p.origin && S.pair.token === p.token) {
        // lane LOBBY2: the same pairing heard again from the PC now counts as the PC's, not as an old stored one
        if (S.from === 'storage' && from !== 'storage') S.from = from;
        return true;
      }
      S.pair = p; S.from = from; S.version = null;
      save();
      setState('paired');
      return true;
    },
    /** Read the stored pairing, if one is still fresh. */
    restore() { const p = load(); if (p && !S.pair) { S.pair = p; S.from = 'storage'; setState('paired'); } return !!p; },
    forget() { S.pair = null; S.from = null; save(); setState('none'); },
    /** Lane HSUX: the Local Network Access permission as the browser reads it: granted, prompt, denied, or unknown
     *  (this browser has no such permission). */
    async permission() {
      if (!permissions || typeof permissions.query !== 'function') return 'unknown';
      for (const name of ['local-network-access', 'local-network']) {
        try { const st = (await permissions.query({ name })).state; return ['granted', 'prompt', 'denied'].includes(st) ? st : 'unknown'; } catch (e) { /* not known here */ }
      }
      return 'unknown';
    },
    /** Whether the page may ask the bridge before a press: the permission is granted, or this browser has none to ask. */
    async mayTryAlone() { const p = await api.permission(); return p === 'granted' || p === 'unknown'; },
    url: (path, query) => bridgeUrl(S.pair, path, query),
    owns: (url) => ownsUrl(S.pair, url),
    headers: () => (S.pair ? { Authorization: 'Bearer ' + S.pair.token } : {}),
    /** The connect check. pressed: this follows the player's press (counted). Resolves the state it ends in. */
    async connect({ pressed = false } = {}) {
      if (!S.pair || !fetchFn) { setState(S.pair ? S.state : 'none'); return S.state; }
      if (S.state === 'trying') return S.state;
      S.tries++; if (pressed) S.presses++;
      const pair = S.pair;
      setState('trying');
      let r = null;
      let timer = null;
      try {
        const ctl = typeof AbortController === 'function' ? new AbortController() : null;
        if (ctl) timer = setTimeout(() => ctl.abort(), timeoutMs);
        r = await fetchFn(bridgeUrl(pair, '/__bridge/hello'), { cache: 'no-store', credentials: 'omit', headers: api.headers(), signal: ctl ? ctl.signal : undefined });
      } catch (e) { r = null; } finally { if (timer) clearTimeout(timer); }
      if (S.pair !== pair) return S.state;   // a newer pairing came meanwhile
      if (!r) { S.fails++; setState('unreached'); return S.state; }
      if (r.status === 401) { S.refusals++; S.pair = null; save(); setState('refused'); return S.state; }
      let body = null;
      try { body = r.ok ? await r.json() : null; } catch (e) { body = null; }
      if (!body || body.app !== 'ccp') { S.fails++; setState('wrong'); return S.state; }
      S.version = typeof body.version === 'string' ? body.version.slice(0, 24) : null;
      S.ons++;
      setState('on');
      return S.state;
    },
    /** A JSON route while on; null on any failure (a 401 also drops the pairing). */
    async fetchJson(path, query = null) {
      if (S.state !== 'on' || !fetchFn) return null;
      const url = bridgeUrl(S.pair, path, query);
      if (!url) return null;
      try {
        const r = await fetchFn(url, { cache: 'no-store', credentials: 'omit', headers: api.headers() });
        if (r.status === 401) { S.refusals++; S.pair = null; save(); setState('refused'); return null; }
        return r.ok ? await r.json() : null;
      } catch (e) { return null; }
    },
    /** The PC's own pictures, mapped for the page (mapManifest), or null. */
    async manifest() { const m = await api.fetchJson('/__media/manifest.json'); return m ? mapManifest(S.pair, m) : null; },
    /** Resolves once no connect check is running (at most ms): a pick that came with its pairing waits for it. */
    whenSettled(ms = timeoutMs) {
      if (S.state !== 'trying') return Promise.resolve(S.state);
      return new Promise((res) => {
        let off = null;
        const t = setTimeout(() => { if (off) off(); res(S.state); }, ms);
        off = api.onChange((st) => { if (st !== 'trying') { clearTimeout(t); off(); res(st); } });
      });
    },
    /**
     * Lane LOBBY2: a Session or Play picked inside VR uses the bridge: on stays on, a running check is waited for, and a
     * pairing that did not answer yet is asked once more where the browser allows it without a press. Resolves the state.
     */
    async ensure(ms = timeoutMs) {
      if (S.state === 'on') return S.state;
      if (S.state === 'trying') return api.whenSettled(ms);
      if (S.pair && (S.state === 'paired' || S.state === 'unreached') && (await api.mayTryAlone())) return api.connect();
      return S.state;
    },
    /** The PC's own page the player opens once to accept its certificate, coming back to returnUrl. */
    acceptUrl: (returnUrl) => bridgeUrl(S.pair, '/__bridge/accept', { return: returnUrl }),
    onChange(fn) { fns.add(fn); return () => fns.delete(fn); },
    stats: () => ({ state: S.state, from: S.from, paired: !!S.pair, tries: S.tries, presses: S.presses, ons: S.ons, fails: S.fails,
      refusals: S.refusals, version: S.version }),
  };
  return api;
}
