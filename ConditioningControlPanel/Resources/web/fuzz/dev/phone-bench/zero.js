/* dev/phone-bench/zero.js - run "0" of the phone bench (fix round five, 2026-11-29, FIX5-BRIEF.md part 4). DEV ONLY.
 *
 * A brand new game in the phone cockpit, free play, nothing measured, on the bench's real pictures. The game keeps one
 * save under its own key (sim/save.js SAVE_KEY) on this origin, which the other runs overwrite with their seed and which
 * a game copy on the same origin would read too. So run 0 keeps its game in a key of its own, ZERO_KEY:
 *   start: whatever save sits in the game's key now is set aside (PRIOR_KEY), and the game's key gets run 0's own save,
 *          or nothing at all for a game from zero (the game then starts as for a first visitor);
 *   play:  every couple of seconds, and at the end, the game's key is copied into ZERO_KEY;
 *   end:   the save that was set aside goes back into the game's key, exactly as it was (or the key is emptied when there
 *          was none). A tab that dies mid-play leaves PRIOR_KEY behind, and the next bench load puts it back (heal).
 * "0 again" clears ZERO_KEY first, so the game starts from zero once more. Pure on a Storage-like object, so tests need
 * no page. */

export const ZERO_KEY = 'tcbench.zero.save.v1';
export const PRIOR_KEY = 'tcbench.zero.prior.v1';
export const ZERO_KEEP_MS = 2000;
/** PRIOR_KEY's value when the game's key was empty before run 0. */
const NONE = '\u0000none';

const get = (ls, k) => { try { return ls.getItem(k); } catch { return null; } };
const set = (ls, k, v) => { try { if (v == null) ls.removeItem(k); else ls.setItem(k, v); return true; } catch { return false; } };

/** Before the game loads. fresh: start from zero (run 0's own save is dropped). Answers what the game will load. */
export function zeroStart(ls, gameKey, { fresh = false } = {}) {
  zeroRecover(ls, gameKey);   // a dead run 0 never sets aside run 0's own save as "his"
  const prior = get(ls, gameKey);
  set(ls, PRIOR_KEY, prior == null ? NONE : prior);
  if (fresh) set(ls, ZERO_KEY, null);
  const mine = get(ls, ZERO_KEY);
  set(ls, gameKey, mine);
  return mine == null ? 'new' : 'continue';
}

/** While it plays and once at the end: run 0's game is kept. */
export function zeroKeep(ls, gameKey) {
  const now = get(ls, gameKey);
  if (now != null) set(ls, ZERO_KEY, now);
}

/** After the game is gone: run 0's game is kept and the save that was there before goes back. */
export function zeroEnd(ls, gameKey) {
  zeroKeep(ls, gameKey);
  zeroHeal(ls, gameKey);
}

/** At bench load and before run 0: a run 0 that never ended (a dead tab) left its game in the game's key and the save
 *  it set aside in PRIOR_KEY. Its game is kept and the other save goes back. Nothing set aside: nothing changes. */
export function zeroRecover(ls, gameKey) {
  if (get(ls, PRIOR_KEY) == null) return false;
  zeroEnd(ls, gameKey);
  return true;
}

/** Puts back a save set aside by run 0. Nothing set aside: nothing changes. */
export function zeroHeal(ls, gameKey) {
  const prior = get(ls, PRIOR_KEY);
  if (prior == null) return false;
  set(ls, gameKey, prior === NONE ? null : prior);
  set(ls, PRIOR_KEY, null);
  return true;
}
