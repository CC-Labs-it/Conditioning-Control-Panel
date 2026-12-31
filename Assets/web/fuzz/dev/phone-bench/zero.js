/* dev/phone-bench/zero.js - run "0" of the phone bench (fix round five, 2026-11-29, FIX5-BRIEF.md part 4). DEV ONLY.
 *
 * A brand new game in the phone cockpit, free play, nothing measured, on the bench's real pictures. The game keeps its
 * save on this origin under its own key and a backup beside it (sim/save.js SAVE_KEY and SAVE_KEY + '.bak'), plus a
 * few one-time keys (tips, notices, preview preferences), all of which the other runs overwrite with their seed and a
 * game copy on the same origin would read. So run 0 keeps EVERYTHING the game has on this origin (every key that is not
 * the bench's own `tcbench.*`) as one bundle of its own, ZERO_KEY:
 *   start: the game's keys as they are now are set aside (PRIOR_KEY), cleared, and run 0's own bundle is written back,
 *          or nothing at all for a game from zero (the game then starts as for a first visitor);
 *   play:  every couple of seconds, and once more at the end, the game's keys are copied into ZERO_KEY;
 *   end:   the game's keys are cleared and the set-aside ones written back exactly as they were. A tab that dies
 *          mid-play leaves PRIOR_KEY behind, and the next bench load keeps run 0's game and puts the rest back.
 * "0 again" drops ZERO_KEY first. Pure on a Storage-like object (getItem, setItem, removeItem, key, length).
 * SLOTS (2026-11-30, the speedruns): the same keeping works for any bundle key (`slot`), so each speedrun keeps its own
 * game beside run 0's. SLOT_LIVE names the bundle that is live while a game plays, so keep and recover put a game back
 * into the slot it came from; with no SLOT_LIVE (a run 0 from before) it is ZERO_KEY. */

export const ZERO_KEY = 'tcbench.zero.save.v1';
export const PRIOR_KEY = 'tcbench.zero.prior.v1';
export const ZERO_KEEP_MS = 2000;
/** The speedruns' own bundles (bench.js SPEED_RUNS), and which bundle is live while a game plays. */
export const SPEED_SMALL_KEY = 'tcbench.speed.small.save.v1';
export const SPEED_FULL_KEY = 'tcbench.speed.full.save.v1';
export const SLOT_LIVE = 'tcbench.zero.slot.v1';
const SLOTS = [ZERO_KEY, SPEED_SMALL_KEY, SPEED_FULL_KEY];
const liveSlot = (ls) => { const k = get(ls, SLOT_LIVE); return SLOTS.includes(k) ? k : ZERO_KEY; };
/** The bench's own keys (results, prefs, the crumb, run 0's two) are never part of a game's bundle. */
export const BENCH_PREFIX = 'tcbench.';

const get = (ls, k) => { try { return ls.getItem(k); } catch { return null; } };
const set = (ls, k, v) => { try { if (v == null) ls.removeItem(k); else ls.setItem(k, v); return true; } catch { return false; } };
const parse = (s) => { try { const o = JSON.parse(s); return o && typeof o === 'object' ? o : null; } catch { return null; } };

/** Every key the game has on this origin: { key: value }. */
export function gameKeys(ls) {
  const out = {};
  let n = 0; try { n = ls.length; } catch { n = 0; }
  const keys = [];
  for (let i = 0; i < n; i++) { let k = null; try { k = ls.key(i); } catch { k = null; } if (k != null && !k.startsWith(BENCH_PREFIX)) keys.push(k); }
  for (const k of keys) { const v = get(ls, k); if (v != null) out[k] = v; }
  return out;
}
/** Replaces the game's keys with a bundle (null = none: a first visit). */
function putGame(ls, bundle) {
  for (const k of Object.keys(gameKeys(ls))) set(ls, k, null);
  for (const [k, v] of Object.entries(bundle || {})) set(ls, k, v);
}

/** Before the game loads. fresh: start from zero (run 0's own bundle is dropped). Answers what the game will load. */
export function zeroStart(ls, { fresh = false, slot = ZERO_KEY } = {}) {
  zeroRecover(ls);   // a dead run 0 never sets aside run 0's own game as "the other save"
  if (!SLOTS.includes(slot)) slot = ZERO_KEY;
  set(ls, PRIOR_KEY, JSON.stringify(gameKeys(ls)));
  set(ls, SLOT_LIVE, slot);
  if (fresh) set(ls, slot, null);
  const mine = parse(get(ls, slot));
  putGame(ls, mine);
  return mine && Object.keys(mine).length ? 'continue' : 'new';
}

/** While it plays and once at the end: run 0's game is kept. */
export function zeroKeep(ls) {
  if (get(ls, PRIOR_KEY) == null) return false;   // run 0 is not live: never bottle someone else's keys
  set(ls, liveSlot(ls), JSON.stringify(gameKeys(ls)));
  return true;
}

/** After the game is gone: run 0's game is kept and everything that was there before goes back. */
export function zeroEnd(ls) {
  zeroKeep(ls);
  const prior = get(ls, PRIOR_KEY);
  if (prior == null) return false;
  putGame(ls, parse(prior) || {});
  set(ls, PRIOR_KEY, null);
  set(ls, SLOT_LIVE, null);
  return true;
}

/** At bench load and before run 0: a run 0 that never ended (a dead tab) is ended now. Nothing set aside: nothing. */
export const zeroRecover = (ls) => (get(ls, PRIOR_KEY) == null ? false : zeroEnd(ls));
