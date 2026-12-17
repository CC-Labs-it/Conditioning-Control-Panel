/* ============================================================================
 * dome/house/remote.js - the house page listens for the CCP app (lane LISTEN,
 * 2026-12-10). Pure: no three.js, no DOM; fetch, storage and the timers are
 * handed in, so node tests drive it bare. Routes: C:/wt-vr-kit/ccp/API.md
 * (headset side, cookie session, same origin).
 *
 *   GET  /api/vr/intent?after=<last id>  every REMOTE.pollMs; the last id seen
 *        is kept in storage (REMOTE.lastKey). 429 waits its retry_after, a
 *        network error or a refusal backs off (doubling, capped at capMs).
 *        401 (signed out) or 404 (no routes on this host, e.g. the Wi-Fi kit
 *        without the mock) stops everything: the page works as it always did.
 *   POST /api/vr/headset { state, where }  every REMOTE.beatMs, and at once
 *        when nudge() sees the state or the place change.
 *
 * Lane LOBBY2 (VR first, 2026-12-10): the intent answer also carries the
 * account's live bridge ({ intent, bridge: { url, token } | null }): the CCP
 * app posts its bridge address to the website while it runs, so the headset
 * finds the PC with no send from the PC at all. onBridge hears it on the first
 * answer and on every change (null: no CCP app running for this account, or
 * the routes are gone: { dead } says why). An answer without the field (an
 * older website) says nothing about it.
 *
 * Lane LINKDOOR (2026-12-10): whether this headset is linked to a CCP account is the first thing the doors show, so
 * the remote says it: status 'unknown' until the first answer, 'linked' once the intent poll answered, 'signed-out'
 * (a 401: the button "Link with the CCP app" stands over the doors) or 'no-routes' (a 404: nothing to link to here).
 * revive() starts again after a 401, once the typed-code sign-in (house/link.js) signed this browser in.
 *
 * createRemote({ fetchFn, storage, setTimer, clearTimer, now, getState, onIntent, onBridge, onStatus })
 *   getState() -> { state: 'idle' | 'inside', where }
 *   onIntent(intent, { first })  first: the first answer since the page opened
 *   onBridge(bridge | null, { first, dead })
 *   onStatus(status)  on every change of status
 *   -> { start(), stop(), nudge(), revive(), stats(), get dead, get last, get status }
 * The pure rules beside it: readIntent, readLiveBridge, intentAction, pickWords, gentlePlan.
 * ==========================================================================*/

import { COPY, SESSIONS, DIFFICULTIES } from './contract.js';

export const REMOTE = Object.freeze({ pollMs: 2000, beatMs: 5000, capMs: 30000, lastKey: 'vr-remote:last', loweredKey: 'vr-remote:lowered',
  ttlMs: 10 * 60 * 1000 });   // lane LINK: an intent older than this is never acted on (the website keeps one ten minutes)

/**
 * Lane LINK (2026-12-11, Mort's report): the website's lobby opens this page with the pick in the address
 * (cclabs-web intentEntryHref: ?intent=<id>&mode=...). An older lobby also wrote that id under REMOTE.lastKey first, so
 * the poll's ?after=<id> was answered null and the page never saw the pick it was opened for (a plain Enter VR, then
 * the doors and the picker). openedFromSearch reads the id; createRemote's `opened` makes the first poll ask for the
 * newest intent again (the newest still wins: one intent per account), and the address is cleaned at once, so a reload
 * never takes the pick twice.
 */
export const INTENT_PARAMS = Object.freeze(['intent', 'mode', 'track', 'show', 'difficulty', 'niche', 'gentle']);
export function openedFromSearch(search) {
  try { const id = new URLSearchParams(search || '').get('intent'); return id && /^[A-Za-z0-9_-]{1,80}$/.test(id) ? id : null; } catch (e) { return null; }
}
export function searchWithoutIntent(search) {
  const q = new URLSearchParams(search || '');
  for (const k of INTENT_PARAMS) q.delete(k);
  const s = q.toString();
  return s ? '?' + s : '';
}
/** Lane LINK: an intent whose `at` is more than ttlMs ago is not acted on (an unreadable `at` is left to the server's own ten minutes). */
export function staleIntent(it, now = Date.now(), ttlMs = REMOTE.ttlMs) {
  const at = it && typeof it.at === 'string' ? Date.parse(it.at) : NaN;
  return Number.isFinite(at) && now - at > ttlMs;
}
export const INTENT_MODES = Object.freeze(['drift', 'session', 'play', 'stop']);
export const STOP_REASONS = Object.freeze(['panic', 'lockdown', 'user']);
const PLACES = Object.freeze(['doors', 'drift', 'session', 'play']);

export const intentUrl = (last) => '/api/vr/intent' + (last ? '?after=' + encodeURIComponent(last) : '');
export const backoffMs = (fails, { pollMs = REMOTE.pollMs, capMs = REMOTE.capMs } = {}) => Math.min(capMs, pollMs * 2 ** Math.max(0, fails | 0));
/** A 429's wait: its retry_after (body first, then the header), never under one poll, never over the cap. */
export function retryAfterMs(body, header, { pollMs = REMOTE.pollMs, capMs = REMOTE.capMs } = {}) {
  const s = Number(body && body.retry_after != null ? body.retry_after : header);
  const ms = Number.isFinite(s) && s > 0 ? s * 1000 : pollMs * 2;
  return Math.min(capMs, Math.max(pollMs, ms));
}

/** A bridge field ({ url, token }) as the route sends it, its shape checked; null otherwise. core/bridge.js readPair
 *  checks the address and the token again. */
export function readLiveBridge(br) {
  return br && typeof br === 'object' && typeof br.url === 'string' && typeof br.token === 'string' && br.url.length <= 80 && br.token.length <= 128
    ? { url: br.url, token: br.token } : null;
}

/** An intent as the route sends it, checked field by field: the fields kept, or null when it cannot be used. */
export function readIntent(raw) {
  if (!raw || typeof raw !== 'object') return null;
  const id = typeof raw.id === 'string' || typeof raw.id === 'number' ? String(raw.id) : '';
  if (!id || id.length > 80 || !INTENT_MODES.includes(raw.mode)) return null;
  const out = { id, mode: raw.mode, gentle: raw.gentle === true, at: typeof raw.at === 'string' ? raw.at.slice(0, 40) : null };
  if (raw.mode === 'stop') { out.reason = STOP_REASONS.includes(raw.reason) ? raw.reason : 'user'; return out; }
  if (typeof raw.niche === 'string' && /^[a-z0-9_-]{1,40}$/.test(raw.niche)) out.niche = raw.niche;
  // lane PAGE: the CCP app's home bridge ({ url, token }, additive); checked again by core/bridge.js readPair
  const br = readLiveBridge(raw.bridge);
  if (br) out.bridge = br;
  if (raw.mode === 'drift') return out;
  const track = String(raw.track == null ? '' : raw.track);
  if (!/^\d{1,9}$/.test(track)) return null;
  out.track = track;
  if (typeof raw.title === 'string') { const t = raw.title.replace(/[\u0000-\u001f\u007f]/g, ' ').replace(/\s+/g, ' ').trim().slice(0, 120); if (t) out.title = t; }
  if (raw.mode === 'session') out.show = SESSIONS.includes(raw.show) ? raw.show : 'plain';
  else out.difficulty = DIFFICULTIES.includes(raw.difficulty) ? raw.difficulty : 'medium';
  return out;
}

/**
 * What the page does with an intent: 'stop' (everything stops, back to the doors), 'go' (inside the headset: move
 * there), 'arm' (the flat page: only the enter button changes, the browser needs the player's own press to enter VR),
 * 'note' (a stop already waiting when the page opened: nothing of this page ran, so nothing stops).
 */
export function intentAction(intent, { inside = false, first = false } = {}) {
  if (!intent) return null;
  if (intent.mode === 'stop') return first ? 'note' : 'stop';
  return inside ? 'go' : 'arm';
}

const clip = (s, n) => (s.length > n ? s.slice(0, n - 3).trimEnd() + '...' : s);
/** The pick in words, for the line in the room and the enter button: "Play, <title>, medium". */
export function pickWords(intent, { nicheName = null, max = 60 } = {}) {
  const R = COPY.remote;
  if (!intent) return '';
  if (intent.mode === 'drift') return nicheName ? R.drift + ', ' + nicheName : R.drift;
  const title = clip(intent.title || R.video.replace('{id}', intent.track || ''), max);
  if (intent.mode === 'play') return [R.play, title, intent.difficulty || 'medium'].join(', ');
  return [R.session, title, intent.show === 'deeper' ? R.deeper : R.plain].join(', ');
}
export const sentLine = (intent, o) => COPY.remote.sent.replace('{what}', pickWords(intent, o));
export const enterLabel = (intent, o) => COPY.remote.enter.replace('{what}', pickWords(intent, { max: 40, ...(o || {}) }));
/**
 * Round 14 (lane POOL-A): the line in the room when the CCP app asked for the Deeper show on a video that has none (a
 * level made from the beat of a pool video): the session plays the video plain. Words the owner reads before they stay.
 */
export const NO_SHOW_LINE = '{title} has no Deeper show, so the video plays without the show';
export const noShowLine = (intent) => NO_SHOW_LINE.replace('{title}', clip((intent && intent.title) || COPY.remote.video.replace('{id}', (intent && intent.track) || ''), 60));
export const missingLine = (intent) => COPY.remote.missing.replace('{title}', clip(intent.title || COPY.remote.video.replace('{id}', intent.track || ''), 60));

/**
 * Gentle Visuals from the PC on the dome's one motion setting (core/motion.js: low = no flash brighter than a soft
 * pulse, subliminals faded in): on lowers full to low and remembers the PC did it; off gives back only what the PC
 * lowered, never a low the player chose. -> { set: 'low' | 'full' | null, lowered }
 */
export function gentlePlan(gentle, level, lowered) {
  if (gentle) return level === 'low' ? { set: null, lowered: !!lowered } : { set: 'low', lowered: true };
  if (lowered && level === 'low') return { set: 'full', lowered: false };
  return { set: null, lowered: false };
}

async function readJson(r) { try { return await r.json(); } catch (e) { return null; } }
const headerOf = (r, k) => { try { return r.headers && typeof r.headers.get === 'function' ? r.headers.get(k) : null; } catch (e) { return null; } };

export function createRemote({ fetchFn = (typeof fetch === 'function' ? fetch.bind(globalThis) : null), storage = null,
  setTimer = (fn, ms) => setTimeout(fn, ms), clearTimer = (h) => clearTimeout(h), now = () => Date.now(),
  getState = () => ({ state: 'idle', where: 'doors' }), onIntent = () => {}, onBridge = null, onStatus = null, opened = null, opts = {} } = {}) {
  const O = { ...REMOTE, ...opts };
  let last = '';
  try { last = (storage && storage.getItem(O.lastKey)) || ''; } catch (e) { last = ''; }
  // lane LINK: the lobby opened this page for the pick it names; an older lobby marked that pick as taken first
  const reopened = !!(opened && last === String(opened));
  if (reopened) last = '';
  const S = { started: false, dead: null, polls: 0, got: 0, fails: 0, limited: 0, beats: 0, beatFails: 0, first: true, wait: 0,
    pollT: null, beatT: null, sentKey: '', beatQuietUntil: 0, liveKey: undefined, lives: 0, status: 'unknown', revives: 0, stale: 0, reopened };

  // lane LINKDOOR: linked, signed out or no routes, told once a change
  function setStatus(s) {
    if (s === S.status) return;
    S.status = s;
    if (typeof onStatus === 'function') { try { onStatus(s); } catch (e) { /* the page never stops listening on a listener */ } }
  }

  // lane LOBBY2: the account's live bridge, told on the first answer that carries the field and on every change
  function live(br, o) {
    const key = br ? br.url + ' ' + br.token : '';
    if (key === S.liveKey) return;
    S.liveKey = key; S.lives++;
    if (typeof onBridge === 'function') { try { onBridge(br, o); } catch (e) { /* the page never stops listening on a listener */ } }
  }
  const die = (why) => { S.dead = why; halt(); live(null, { first: false, dead: why }); setStatus(why); };
  function halt() {
    if (S.pollT != null) { clearTimer(S.pollT); S.pollT = null; }
    if (S.beatT != null) { clearTimer(S.beatT); S.beatT = null; }
  }
  const schedulePoll = (ms) => { if (S.started && !S.dead) { S.wait = ms; S.pollT = setTimer(poll, ms); } };
  const scheduleBeat = () => { if (S.started && !S.dead) S.beatT = setTimer(() => { S.beatT = null; beat(); }, O.beatMs); };

  async function poll() {
    S.pollT = null;
    if (!S.started || S.dead || !fetchFn) return;
    S.polls++;
    let wait = O.pollMs;
    try {
      const r = await fetchFn(intentUrl(last), { credentials: 'same-origin', cache: 'no-store', headers: { Accept: 'application/json' } });
      if (r.status === 401 || r.status === 404) { die(r.status === 404 ? 'no-routes' : 'signed-out'); return; }
      if (r.status === 429) { S.limited++; wait = retryAfterMs(await readJson(r), headerOf(r, 'retry-after'), O); }
      else if (!r.ok) { S.fails++; wait = backoffMs(S.fails, O); }
      else {
        S.fails = 0;
        setStatus('linked');
        const body = await readJson(r);
        const first = S.first;
        S.first = false;
        if (body && typeof body === 'object' && 'bridge' in body) live(readLiveBridge(body.bridge), { first, dead: null });
        const it = readIntent(body && body.intent);
        if (it && it.id !== last) {
          last = it.id;
          try { if (storage) storage.setItem(O.lastKey, last); } catch (e) { /* private mode: this page keeps it */ }
          if (staleIntent(it, now(), O.ttlMs)) S.stale++;   // lane LINK: older than ten minutes: read once, never acted on
          else {
            S.got++;
            try { onIntent(it, { first }); } catch (e) { /* the page never stops listening on a listener */ }
          }
        }
      }
    } catch (e) { S.fails++; wait = backoffMs(S.fails, O); }
    if (!S.dead && S.started) schedulePoll(wait);
  }

  function stateNow() {
    let s = null;
    try { s = getState() || null; } catch (e) { s = null; }
    const state = s && s.state === 'inside' ? 'inside' : 'idle';
    const where = s && PLACES.includes(s.where) ? s.where : null;
    return { state, where, key: state + '|' + (where || '') };
  }
  async function beat() {
    if (!S.started || S.dead || !fetchFn) return;
    if (S.beatT != null) { clearTimer(S.beatT); S.beatT = null; }
    const st = stateNow();
    if (now() >= S.beatQuietUntil) {
      S.sentKey = st.key;
      S.beats++;
      try {
        const r = await fetchFn('/api/vr/headset', { method: 'POST', credentials: 'same-origin', cache: 'no-store',
          headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(st.where ? { state: st.state, where: st.where } : { state: st.state }) });
        if (r.status === 401 || r.status === 404) { die(r.status === 404 ? 'no-routes' : 'signed-out'); return; }
        if (r.status === 429) S.beatQuietUntil = now() + retryAfterMs(await readJson(r), headerOf(r, 'retry-after'), O);
        else if (!r.ok) S.beatFails++;
      } catch (e) { S.beatFails++; }
    }
    if (S.beatT == null) scheduleBeat();
  }

  return {
    start() {
      if (S.started || S.dead) return;
      S.started = true;
      schedulePoll(0);
      beat();
    },
    stop() { S.started = false; halt(); },
    /** Lane LINKDOOR: after a 401, once this browser is signed in again (the typed code): listen as on a fresh page. */
    revive() {
      if (!S.dead) { if (!S.started) this.start(); return false; }
      S.dead = null; S.started = false; S.first = true; S.fails = 0; S.liveKey = undefined; S.sentKey = ''; S.beatQuietUntil = 0;
      S.revives++;
      setStatus('unknown');
      this.start();
      return true;
    },
    /** The state or the place may have changed: a heartbeat at once when it did. */
    nudge() { if (S.started && !S.dead && stateNow().key !== S.sentKey) beat(); },
    get dead() { return S.dead; },
    get last() { return last; },
    get status() { return S.status; },
    stats: () => ({ started: S.started, dead: S.dead, polls: S.polls, got: S.got, fails: S.fails, limited: S.limited, wait: S.wait,
      beats: S.beats, beatFails: S.beatFails, sent: S.sentKey,
      live: S.liveKey === undefined ? null : S.liveKey ? 'known' : 'none', lives: S.lives, status: S.status, revives: S.revives,
      stale: S.stale, reopened: S.reopened }),
  };
}
