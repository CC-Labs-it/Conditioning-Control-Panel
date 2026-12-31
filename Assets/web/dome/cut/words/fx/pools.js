/* ============================================================================
 * dome/cut/words/fx/pools.js - fixed pools for the 3D words (lane WORDFX).
 * Pure, node tested. Everything is made once; the frame loop only reuses.
 *
 * createRowCache(n): the rows of the letter atlas, one painted word each,
 *   keyed by what was painted (the text), so a recurring word reuses its row
 *   without painting it again. A row in use (a word on screen, its pieces, its
 *   trace) is held; a row nobody holds stays painted until a new word needs the
 *   room, the one released longest ago going first.
 * createRing(n, make): n records made once; take() gives a free one, or the
 *   oldest taken when all are busy (it is reset by the caller).
 * ==========================================================================*/

export function createRowCache(n) {
  const rows = [];
  for (let i = 0; i < n; i++) rows.push({ key: null, holds: 0, stamp: 0 });
  const byKey = new Map();
  let clock = 0;
  return {
    size: n,
    /** The row for key: { row, fresh } (fresh = the caller must paint it), or { row: -1 } when every row is held. */
    acquire(key) {
      const have = byKey.get(key);
      if (have != null) { rows[have].holds++; return { row: have, fresh: false }; }
      let pick = -1, best = Infinity;
      for (let i = 0; i < n; i++) {
        const r = rows[i];
        if (r.holds > 0) continue;
        const age = r.key == null ? -1 : r.stamp;   // never-used rows first, then the one released longest ago
        if (age < best) { best = age; pick = i; }
      }
      if (pick < 0) return { row: -1, fresh: false };
      const r = rows[pick];
      if (r.key != null) byKey.delete(r.key);
      r.key = key; r.holds = 1; byKey.set(key, pick);
      return { row: pick, fresh: true };
    },
    /** One more holder of an acquired row (a trace that outlives its word). */
    hold(row) { if (row >= 0 && row < n) rows[row].holds++; },
    release(row) {
      if (row < 0 || row >= n) return;
      const r = rows[row];
      if (r.holds > 0) r.holds--;
      if (r.holds === 0) r.stamp = ++clock;
    },
    holds(row) { return row >= 0 && row < n ? rows[row].holds : 0; },
    keyOf(row) { return row >= 0 && row < n ? rows[row].key : null; },
    used() { let k = 0; for (const r of rows) if (r.holds > 0) k++; return k; },
  };
}

export function createRing(n, make) {
  const items = [];
  for (let i = 0; i < n; i++) { const it = make(i); it.busy = false; it.stampTaken = 0; items.push(it); }
  let clock = 0;
  return {
    items,
    /** A free item, or the one taken longest ago; reused (wasBusy true) means the caller must let its old use go. */
    take() {
      let pick = null;
      for (const it of items) if (!it.busy) { pick = it; break; }
      let wasBusy = false;
      if (!pick) { pick = items[0]; for (const it of items) if (it.stampTaken < pick.stampTaken) pick = it; wasBusy = true; }
      pick.busy = true; pick.stampTaken = ++clock;
      return { item: pick, wasBusy };
    },
    free(it) { it.busy = false; },
    busy() { let k = 0; for (const it of items) if (it.busy) k++; return k; },
  };
}
