/* ============================================================================
 * dome/house/link.js - "Link with the CCP app": the headset signs in to the
 * player's CCP account with a code typed into the CCP app on the PC (lane
 * LINKDOOR, owner 2026-12-10: "we should add a button over the two doors to
 * link the VR and show the code, make it easy for them").
 *
 * No second sign-in system: this is the website's own typed-code sign-in, the
 * one the /vr lobby's card runs (cclabs-web src/components/pair/
 * PairCodeSignIn.tsx and pairCode.ts, src/lib/server/pair.ts "Typed-code
 * pairing"), from the house page on the same origin:
 *   the headset mints a secret (32 random bytes, hex), POST /api/auth/pair/code
 *   { secret } -> { code, expires_in }, shows the code, and polls POST
 *   /api/auth/pair/poll { secret } every 2 s; the CCP app claims the code (POST
 *   /api/vr/claim { code }, the desktop's VR page), and the next poll answers
 *   { status: 'ok' } with the session cookies on that answer, in this
 *   browser's own jar. The code alone signs nobody in: only the holder of the
 *   secret can poll.
 * The record ({ secret, code, expiresAt }) is kept under the website card's
 * own key for the code's life, so a reload (or the website's card) resumes the
 * same code. A code that runs out while the code card shows is renewed by
 * itself; the old secret is still asked for PAIR.graceMs after it ran out, so a
 * claim typed in its last second still links.
 *
 * Pure: fetch, storage, the clock, the timers and the random bytes are handed
 * in, so node tests drive it bare.
 *   createLinkFlow({ fetchFn, storage, now, setTimer, clearTimer, randomBytes, onChange, onLinked })
 *   -> { open(), close(), retry(), forget(), reset(), view(), stats(), dispose() }
 *   view() -> { phase: 'idle' | 'starting' | 'showing' | 'limited' | 'error' | 'linked', code, groups, leftMs, open }
 * ==========================================================================*/

/** The website's numbers (cclabs-web pairCode.ts), kept the same. */
export const PAIR = Object.freeze({
  storeKey: 'cclabs_pair_code',   // the website card's key: one code per browser, whichever page showed it
  pollMs: 2000,
  graceMs: 30000,
  tickMs: 1000,                   // the time left, once a second while the code card shows
  linkedMs: 2600,                 // "Linked with the CCP app on your PC", then the card goes
  codeRe: /^[A-Z0-9]{8}$/,
  secretRe: /^[a-f0-9]{64}$/,
});

/**
 * PROPOSAL (lane LINKDOOR, waiting on the owner's words): the button over the doors and the code card. Copy rules:
 * names the thing, no em-dashes, no exclamation marks.
 */
export const LINK_COPY = Object.freeze({
  button: 'Link with the CCP app',
  linkedMark: 'Linked with the CCP app',
  title: 'Link this headset with the CCP app',
  line: 'On your PC, open the VR page in the CCP app and type this code',
  left: 'This code works for {time}, then a new code shows here',
  starting: 'Getting a code for this headset',
  limited: 'Too many codes were asked for from this network, so a new code comes in a minute',
  error: 'The code could not be fetched, so check the Wi-Fi and press Try again',
  retry: 'Try again',
  linked: 'Linked with the CCP app on your PC',
  back: 'Back to the doors',
});

/** 'ABCDEFGH' -> ['ABCD', 'EFGH'], the two groups the website card shows. */
export function codeGroups(code) {
  const c = String(code || '');
  const half = Math.ceil(c.length / 2);
  return [c.slice(0, half), c.slice(half)];
}
/** Milliseconds left -> "9:41" (never below 0:00). */
export function clockOf(ms) {
  const s = Math.max(0, Math.ceil((Number(ms) || 0) / 1000));
  return Math.floor(s / 60) + ':' + String(s % 60).padStart(2, '0');
}
export const leftLine = (ms) => LINK_COPY.left.replace('{time}', clockOf(ms));

/** A stored record that is ours and still inside the code's life, or null (the website's liveStoredPairCode). */
export function liveRecord(raw, now) {
  if (!raw) return null;
  try {
    const v = JSON.parse(raw);
    if (!v || typeof v !== 'object') return null;
    if (typeof v.secret !== 'string' || !PAIR.secretRe.test(v.secret)) return null;
    if (typeof v.code !== 'string' || !PAIR.codeRe.test(v.code)) return null;
    if (typeof v.expiresAt !== 'number' || !Number.isFinite(v.expiresAt) || v.expiresAt <= now) return null;
    return { secret: v.secret, code: v.code, expiresAt: v.expiresAt };
  } catch (e) { return null; }
}
/** The server's start answer -> the record to keep, or null (the website's storedFromStart). */
export function recordFromStart(secret, answer, now) {
  const a = answer && typeof answer === 'object' ? answer : null;
  if (!a || typeof a.code !== 'string' || !PAIR.codeRe.test(a.code)) return null;
  const ttl = typeof a.expires_in === 'number' && a.expires_in > 0 ? a.expires_in : 0;
  return ttl ? { secret, code: a.code, expiresAt: now + ttl * 1000 } : null;
}

const hex = (bytes) => Array.from(bytes, (b) => (b & 255).toString(16).padStart(2, '0')).join('');
const cryptoBytes = (n) => { const a = new Uint8Array(n); globalThis.crypto.getRandomValues(a); return a; };
async function readJson(r) { try { return await r.json(); } catch (e) { return null; } }

export function createLinkFlow({ fetchFn = (typeof fetch === 'function' ? fetch.bind(globalThis) : null), storage = null,
  now = () => Date.now(), setTimer = (fn, ms) => setTimeout(fn, ms), clearTimer = (h) => clearTimeout(h),
  randomBytes = cryptoBytes, onChange = () => {}, onLinked = () => {}, opts = {} } = {}) {
  const O = { ...PAIR, ...opts };
  const S = { phase: 'idle', open: false, rec: null, old: null, pollT: null, tickT: null, retryT: null, inFlight: false, starting: false,
    starts: 0, polls: 0, renewals: 0, limited: 0, errors: 0, linked: 0, disposed: false };

  const tell = () => { try { onChange(api.view()); } catch (e) { /* the flow never stops on a listener */ } };
  const write = (rec) => {
    try {
      if (!storage) return;
      if (rec) storage.setItem(O.storeKey, JSON.stringify(rec));
      else if (typeof storage.removeItem === 'function') storage.removeItem(O.storeKey);
      else storage.setItem(O.storeKey, '');
    } catch (e) { /* private mode: this page keeps it */ }
  };
  const read = () => { try { return storage ? liveRecord(storage.getItem(O.storeKey), now()) : null; } catch (e) { return null; } };
  const stopT = (k) => { if (S[k] != null) { clearTimer(S[k]); S[k] = null; } };
  const halt = () => { stopT('pollT'); stopT('tickT'); stopT('retryT'); };

  async function fresh() {
    if (S.starting || S.disposed || S.phase === 'linked') return;
    S.starting = true;
    stopT('retryT');
    if (S.rec) S.old = { secret: S.rec.secret, until: S.rec.expiresAt + O.graceMs };   // still asked during its grace
    S.rec = null;
    write(null);
    S.phase = 'starting';
    S.starts++;
    tell();
    try {
      const secret = hex(randomBytes(32));
      const r = await fetchFn('/api/auth/pair/code', { method: 'POST', credentials: 'same-origin', cache: 'no-store',
        headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ secret }) });
      if (r.status === 429) {
        const b = await readJson(r);
        const s = Number(b && b.retry_after);
        S.phase = 'limited'; S.limited++;
        if (S.open) S.retryT = setTimer(() => { S.retryT = null; if (S.open) fresh(); }, Math.max(5, Number.isFinite(s) && s > 0 ? s : 60) * 1000);
        return;
      }
      const rec = r.ok ? recordFromStart(secret, await readJson(r), now()) : null;
      if (!rec) { S.phase = 'error'; S.errors++; return; }
      S.rec = rec;
      write(rec);
      S.phase = 'showing';
      schedulePoll(0);
    } catch (e) { S.phase = 'error'; S.errors++; }
    finally { S.starting = false; schedule(); tell(); }
  }

  function linked() {
    halt();
    S.rec = null; S.old = null;
    write(null);
    S.phase = 'linked'; S.linked++;
    tell();
    try { onLinked(); } catch (e) { /* ignore */ }
  }

  /** One poll for a secret: 'ok' | 'pending' | 'expired' | 'failed' | 'busy'. */
  async function ask(secret) {
    S.polls++;
    const r = await fetchFn('/api/auth/pair/poll', { method: 'POST', credentials: 'same-origin', cache: 'no-store',
      headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ secret }) });
    if (r.status === 429) return 'busy';
    const b = await readJson(r);
    if (!r.ok) return 'failed';
    return b && (b.status === 'ok' || b.status === 'expired') ? b.status : 'pending';
  }

  async function poll() {
    S.pollT = null;
    if (S.disposed || S.phase === 'linked' || S.inFlight) return;
    const t = now();
    if (S.old && t > S.old.until) S.old = null;
    if (S.rec && t > S.rec.expiresAt + O.graceMs) { S.rec = null; write(null); }
    const secrets = [S.rec && S.rec.secret, S.old && S.old.secret].filter(Boolean);
    if (!secrets.length) { if (S.phase === 'showing') { S.phase = 'idle'; tell(); } return; }
    S.inFlight = true;
    try {
      for (const sec of secrets) {
        let out = 'pending';
        try { out = await ask(sec); } catch (e) { out = 'pending'; }   // an offline blip: keep polling
        if (out === 'ok') { S.inFlight = false; linked(); return; }
        if (out === 'expired' || out === 'failed') {
          if (S.old && sec === S.old.secret) S.old = null;
          else if (S.rec && sec === S.rec.secret) { S.rec = null; write(null); if (out === 'failed') { S.phase = 'error'; S.errors++; tell(); } }
        }
      }
    } finally { S.inFlight = false; }
    schedule();
  }
  function schedulePoll(ms) { if (S.pollT == null && !S.disposed) S.pollT = setTimer(poll, ms); }

  /** What runs next: the poll while a secret is out, the clock and the renewal while the card shows. */
  function schedule() {
    if (S.disposed || S.phase === 'linked') return;
    if (S.rec || S.old) schedulePoll(O.pollMs);
    if (S.open && S.tickT == null) S.tickT = setTimer(tick, O.tickMs);
  }
  function tick() {
    S.tickT = null;
    if (!S.open || S.disposed || S.phase === 'linked') return;
    // a code that ran out while the card shows: a new one by itself
    if (S.phase === 'showing' && (!S.rec || now() >= S.rec.expiresAt)) { S.renewals++; fresh(); }
    else tell();
    if (S.tickT == null) S.tickT = setTimer(tick, O.tickMs);
  }

  const api = {
    /** The button over the doors was pressed: the code card shows a live code (the kept one, or a new one). */
    open() {
      if (S.disposed) return;
      S.open = true;
      if (S.phase === 'linked') { tell(); return; }
      const kept = S.rec && now() < S.rec.expiresAt ? S.rec : read();
      if (kept && S.phase !== 'starting') { S.rec = kept; S.phase = 'showing'; schedulePoll(0); schedule(); tell(); return; }
      if (S.phase === 'starting' || (S.phase === 'limited' && S.retryT != null)) { schedule(); tell(); } else fresh();
    },
    /** The card went away: no renewal, the clock stops; the poll keeps going while the code lives, so a code typed on
     *  the PC after the player closed the card still links. */
    close() { S.open = false; stopT('tickT'); stopT('retryT'); tell(); },
    retry() { if (S.open) fresh(); },
    /** This browser turned out to be signed in another way (the intent poll answers again): no code is needed. */
    forget() { halt(); S.rec = null; S.old = null; write(null); if (S.phase !== 'linked') S.phase = 'idle'; tell(); },
    /** This headset was signed out again (the CCP app's Unpair): the next press starts from the beginning. */
    reset() { halt(); S.rec = null; S.old = null; S.phase = 'idle'; tell(); },
    view() {
      const left = S.rec ? Math.max(0, S.rec.expiresAt - now()) : 0;
      return { phase: S.phase, open: S.open, code: S.rec ? S.rec.code : null, groups: S.rec ? codeGroups(S.rec.code) : null, leftMs: left };
    },
    /** Numbers only: never the code or the secret. */
    stats: () => ({ phase: S.phase, open: S.open, starts: S.starts, polls: S.polls, renewals: S.renewals, limited: S.limited, errors: S.errors,
      linked: S.linked, code: !!S.rec, old: !!S.old }),
    dispose() { S.disposed = true; halt(); },
  };
  return api;
}
