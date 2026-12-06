// The phone bench's speedrun (2026-11-30, handoff-1129/tc-phone-cockpit/fix9/NOTES.md "Speedrun on the bench"):
// what Next grants, where All stops, the counter, the save slots, and the gate on the income lever.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import * as E from '../sim/economy.js';
import { serialize } from '../sim/save.js';
import { allRoutes, playRoute } from '../sim/route.js';
import { devSpeedDoor } from '../ui/dev-speed.js';
import { offers, nextGrant, allStep, pillText, tallyText, toggleSpeed } from '../dev/phone-bench/speed.js';
import { ZERO_KEY, PRIOR_KEY, SPEED_SMALL_KEY, SPEED_FULL_KEY, SLOT_LIVE, zeroStart, zeroKeep, zeroEnd, zeroRecover } from '../dev/phone-bench/zero.js';

const G = 'fuzz:save';
const memory = () => {
  const m = new Map();
  return { getItem: (k) => (m.has(k) ? m.get(k) : null), setItem: (k, v) => m.set(k, String(v)), removeItem: (k) => m.delete(k),
    key: (i) => [...m.keys()][i] ?? null, get length() { return m.size; } };
};

test('the income lever is handed out on a tune host only, never on the live site or any other host', () => {
  const set = () => 1;
  for (const h of ['localhost', '127.0.0.1', '192.168.1.204', 'phone-bench.terms-and-conditioning.pages.dev']) assert.equal(devSpeedDoor(h, set), set, h);
  for (const h of ['tc.cclabs.app', 'app.cclabs.app', 'cclabs.app', 'example.com', 'pages.dev.evil.com', '', undefined]) assert.equal(devSpeedDoor(h, set), null, String(h));
  assert.equal(devSpeedDoor('localhost', null), null);
});

test('the lever multiplies every planned income while set, is 1 by default, and never enters a run or a save', () => {
  assert.equal(E.devSpeedNow(), 1, 'a page starts at normal speed');
  const a = E.createRun(), b = E.createRun();
  try {
    E.earn(a, 50, 'fps');
    assert.equal(E.setDevSpeed(10), 10);
    E.earn(b, 50, 'fps');
    assert.equal(b.fuzz, a.fuzz * 10);
    assert.equal(b.side.budget, a.side.budget * 10, 'side money follows income');
    assert.equal(E.setDevSpeed(7), 1, 'only 1, 10 or 100');
    E.setDevSpeed(100);
    const before = a.fuzz; E.lump(a, 5, 'dev');
    assert.equal(a.fuzz - before, 5, 'a dev lump and away pay are not planned income');
    const save = serialize(b, null, {});
    assert.doesNotMatch(save, /devSpeed|speed/i, 'nothing of it in the save');
    assert.deepEqual(Object.keys(b).sort(), Object.keys(E.createRun()).sort(), 'the run carries no new field');
  } finally { E.setDevSpeed(1); }
});

test('Next grants exactly what the cheapest offer still needs; nothing on offer says so', () => {
  const list = [{ id: 'a', kind: 'item', price: 120 }, { id: 'b', kind: 'item', price: 300 }];
  assert.deepEqual(nextGrant(list, 20), { id: 'a', kind: 'item', price: 120, add: 100 });
  assert.equal(nextGrant(list, 500).add, 0, 'already affordable: nothing added');
  assert.equal(nextGrant([{ id: 'f2', kind: 'fork', price: 900 }], 100).add, 800, 'a fork counts: its price is what it waits for');
  assert.equal(nextGrant([], 0), null);
  // on a real run: after the grant the cheapest offer is affordable, and the shop really sells it
  const s = E.createRun();
  E.grant(s, 'rounded');
  const n = nextGrant(offers(E, s), s.fuzz);
  E.lump(s, n.add, 'dev');
  assert.ok(s.fuzz >= n.price);
  if (n.kind === 'item') assert.equal(E.buy(s, n.id).ok, true);
});

test('offers never hold an ending, so Next and All can never end the run', () => {
  const p = allRoutes()[0];
  const { state: s } = playRoute(p, { side: true, maxS: 99999 });
  s.ended = null;
  for (const o of offers(E, s)) assert.notEqual(o.kind, 'end');
});

test('All buys the cheapest affordable row, never chooses a fork, and says why it stops', () => {
  assert.deepEqual(allStep([{ id: 'a', kind: 'item', price: 10 }, { id: 'f1', kind: 'fork', price: 5 }], 50), { buy: 'a' });
  assert.deepEqual(allStep([{ id: 'f1', kind: 'fork', price: 5 }, { id: 'a', kind: 'item', price: 100 }], 50), { stop: 'fork', fork: 'f1' });
  assert.deepEqual(allStep([{ id: 'a', kind: 'item', price: 100 }], 50), { stop: 'poor' });
  assert.deepEqual(allStep([], 50), { stop: 'none' });
  assert.deepEqual(allStep([{ id: 'go_hive', kind: 'item', price: 5 }, { id: 'grid', kind: 'item', price: 9 }], 50, new Set(['go_hive'])), { buy: 'grid' }, 'a row the game refused is passed over');
  // on a real run with a deep wallet: All runs to the first fork and leaves it unpicked
  const s = E.createRun();
  E.lump(s, 1e12, 'dev');
  let st = null;
  for (let i = 0; i < 400; i++) { st = allStep(offers(E, s), s.fuzz); if (!st.buy) break; assert.equal(E.buy(s, st.buy).ok, true); }
  assert.equal(st.stop, 'fork');
  assert.deepEqual(s.picks, {}, 'no fork was chosen for the player');
});

test('the pill and the counter', () => {
  assert.equal(pillText(1), '0');
  assert.equal(pillText(10), 'x10');
  assert.equal(pillText(100), 'x100');
  assert.equal(toggleSpeed(1, 10), 10);
  assert.equal(toggleSpeed(10, 10), 1, 'the same button again turns it off');
  assert.equal(toggleSpeed(10, 100), 100);
  assert.equal(tallyText({ owned: 82, can: 261 }), '82/261');
  assert.equal(tallyText(null), '-');
  const s = E.createRun();
  assert.deepEqual(E.ownableTally(s), { owned: 0, can: E.ownableTally(s).can });
  const end = playRoute(allRoutes()[0], { side: true, maxS: 99999 }).state;
  const t = E.ownableTally(end);
  assert.equal(t.owned, t.can, 'a finished route owns everything its picks allow');
});

test('each speedrun keeps its own game beside run 0, and none touches another', () => {
  const ls = memory();
  ls.setItem(G, 'player');
  zeroStart(ls);                                   // run 0
  ls.setItem(G, 'zero'); zeroEnd(ls);
  assert.equal(ls.getItem(G), 'player', 'the other save comes back');
  assert.equal(zeroStart(ls, { slot: SPEED_SMALL_KEY }), 'new', 'the free speedrun starts new beside run 0');
  ls.setItem(G, 'speed-small'); zeroKeep(ls); zeroEnd(ls);
  assert.equal(zeroStart(ls, { slot: SPEED_FULL_KEY }), 'new');
  ls.setItem(G, 'speed-full'); zeroEnd(ls);
  assert.deepEqual(JSON.parse(ls.getItem(ZERO_KEY)), { [G]: 'zero' });
  assert.deepEqual(JSON.parse(ls.getItem(SPEED_SMALL_KEY)), { [G]: 'speed-small' });
  assert.deepEqual(JSON.parse(ls.getItem(SPEED_FULL_KEY)), { [G]: 'speed-full' });
  assert.equal(ls.getItem(G), 'player');
  assert.equal(ls.getItem(SLOT_LIVE), null);
  // a speedrun whose tab died goes back to its own slot, not run 0's
  zeroStart(ls, { slot: SPEED_SMALL_KEY });
  assert.equal(ls.getItem(G), 'speed-small');
  ls.setItem(G, 'speed-small-died');
  assert.equal(zeroRecover(ls), true);
  assert.deepEqual(JSON.parse(ls.getItem(SPEED_SMALL_KEY)), { [G]: 'speed-small-died' });
  assert.deepEqual(JSON.parse(ls.getItem(ZERO_KEY)), { [G]: 'zero' });
  assert.equal(ls.getItem(PRIOR_KEY), null);
  // "again" drops only its own slot
  zeroStart(ls, { slot: SPEED_FULL_KEY, fresh: true }); zeroEnd(ls);
  assert.equal(ls.getItem(SPEED_FULL_KEY), '{}');
  assert.deepEqual(JSON.parse(ls.getItem(SPEED_SMALL_KEY)), { [G]: 'speed-small-died' });
});
