/* dev/phone-bench/speed.js - the speedrun's rules, no DOM (2026-11-30, fix9/NOTES.md "Speedrun on the bench"). DEV ONLY.
 *
 * The bench's speed bar asks these with the game's own modules (sim/economy.js, imported from the game copy) and the
 * run's state, then acts through window.fuzz (add, buy, speed). Pure: every function takes what it reads.
 *   offers      what the run has on offer now: open rows and forks, never an ending (buying one ends the run)
 *   nextGrant   Next: the cheapest offer and exactly the Fuzz still missing for it
 *   allStep     All: the next row to buy, or why it stops (a fork waits for the player, nothing on offer, too poor)
 *   pillText    what the pill reads: 0 at normal speed, x10 or x100 while sped up
 *   tallyText   the counter, rows owned / rows this run can own */

export const SPEEDS = Object.freeze([1, 10, 100]);
/** All buys at most this many rows a press, so one press can never lock the page. */
export const ALL_MAX = 400;

/** E = the game's sim/economy.js, s = the run. [{ id, kind, price }] by price, endings left out. */
export function offers(E, s) {
  if (!s || s.ended) return [];
  return E.openItems(s)
    .filter((it) => it.kind !== 'end')
    .map((it) => ({ id: it.id, kind: it.kind, price: E.price(s, it.id) }))
    .filter((o) => Number.isFinite(o.price))
    .sort((a, b) => a.price - b.price);
}

/** Next: the cheapest offer (a fork counts: its price is the Fuzz it waits for) and the Fuzz to add so it is affordable
 *  now, never negative. null when nothing is on offer. */
export function nextGrant(list, fuzz) {
  const o = list?.[0];
  if (!o) return null;
  return { id: o.id, kind: o.kind, price: o.price, add: Math.max(0, Math.ceil(o.price - (Number(fuzz) || 0))) };
}

/** All, one step: buy the cheapest affordable row; when no row is affordable, stop and say why. A fork on offer is never
 *  chosen: once nothing else can be bought the run stops there for the player ('fork'). 'none' = nothing on offer at all,
 *  'poor' = rows on offer, none affordable yet. `skip`: rows the game refused this press (a story step, a guard that
 *  waits for the player), passed over so the rest still get bought. */
export function allStep(list, fuzz, skip = null) {
  const f = Number(fuzz) || 0;
  const row = (list || []).find((o) => o.kind !== 'fork' && o.price <= f && !skip?.has(o.id));
  if (row) return { buy: row.id };
  if (!list?.length) return { stop: 'none' };
  if (list.some((o) => o.kind === 'fork')) return { stop: 'fork', fork: list.find((o) => o.kind === 'fork').id };
  return { stop: 'poor' };
}

export const pillText = (speed) => (speed > 1 ? 'x' + speed : '0');
export const tallyText = (t) => (t && Number.isFinite(t.owned) && Number.isFinite(t.can) ? `${t.owned}/${t.can}` : '-');
/** The speed after a press of x10 or x100: the same button again turns it off. */
export const toggleSpeed = (now, pressed) => (now === pressed ? 1 : SPEEDS.includes(pressed) ? pressed : 1);
