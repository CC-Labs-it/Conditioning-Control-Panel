// The house contract: the doors' moves, the counted pause, the pausables, the seen cards, the frozen copy.
import test from 'node:test';
import assert from 'node:assert/strict';
import { createHouse, COPY, MOMENTS, CARD_FOR_MOMENT, CARD_IDS, SEEN_KEY, helpCardFor, OPTIONS_BUTTON } from '../contract.js';

const memStore = () => { const m = new Map(); return { getItem: (k) => (m.has(k) ? m.get(k) : null), setItem: (k, v) => m.set(k, String(v)), m }; };

test('go moves between the four places and carries the picker choice', () => {
  const h = createHouse();
  const seen = [];
  h.on('go', (e) => seen.push(e));
  assert.equal(h.where, 'doors');
  assert.equal(h.go('session', { session: 'plain', track: '113466' }), true);
  assert.equal(h.where, 'session');
  assert.equal(h.session, 'plain');
  assert.equal(h.go('nowhere'), false);
  assert.deepEqual(seen[0], { from: 'doors', to: 'session', opts: { session: 'plain', track: '113466' } });
});

test('pause is counted per holder and runs the pausables on the edges only', () => {
  const h = createHouse();
  const calls = [];
  h.addPausable({ pause: () => calls.push('p'), resume: () => calls.push('r') });
  const edges = [];
  h.on('pause', () => edges.push('pause'));
  h.on('resume', () => edges.push('resume'));
  h.pause('card'); h.pause('options');
  assert.equal(h.paused, true);
  h.resume('card');
  assert.equal(h.paused, true, 'the options still hold the room');
  h.resume('options');
  assert.equal(h.paused, false);
  assert.deepEqual(calls, ['p', 'r']);
  assert.deepEqual(edges, ['pause', 'resume']);
});

test('a pausable added while paused pauses at once, and an unsubscribed one is left alone', () => {
  const h = createHouse();
  const calls = [];
  h.pause('card');
  const off = h.addPausable({ pause: () => calls.push('p'), resume: () => calls.push('r') });
  assert.deepEqual(calls, ['p']);
  off();
  h.resume('card');
  assert.deepEqual(calls, ['p']);
});

test('a throwing pausable or listener never stops the rest', () => {
  const h = createHouse();
  let ok = 0;
  h.addPausable({ pause() { throw new Error('x'); } });
  h.addPausable({ pause: () => { ok++; } });
  h.on('pause', () => { throw new Error('y'); });
  h.pause('card');
  assert.equal(ok, 1);
});

test('seen cards survive a new house on the same storage', () => {
  const s = memStore();
  const a = createHouse({ storage: s });
  a.markSeen('c1'); a.markSeen('zz');
  const b = createHouse({ storage: s });
  assert.equal(b.seen('c1'), true);
  assert.deepEqual(JSON.parse(s.getItem(SEEN_KEY)), ['c1']);
  b.unsee('c1');
  assert.equal(createHouse({ storage: s }).seen('c1'), false);
});

test('a broken storage value reads as nothing seen', () => {
  const s = memStore(); s.setItem(SEEN_KEY, '{nope');
  assert.equal(createHouse({ storage: s }).seen('c1'), false);
});

test('every card has a moment, copy, a resume noun and at most four rules', () => {
  for (const id of CARD_IDS) {
    assert.ok(MOMENTS[id]);
    assert.equal(CARD_FOR_MOMENT[MOMENTS[id]], id);
    const c = COPY.cards[id];
    assert.ok(c.title && c.resume && c.rules.length >= 2 && c.rules.length <= 4);
  }
  assert.ok(COPY.cardFoot.includes('{resume}'));
});

test('the help card follows the place, and the options button is Y on the left hand', () => {
  assert.equal(helpCardFor('drift'), 'c2');
  assert.equal(helpCardFor('session', 'deeper'), 'c3');
  assert.equal(helpCardFor('session', 'plain'), 'c1');
  assert.equal(helpCardFor('play'), 'recap');   // pass 22 (CARDS): the recap card in Play
  assert.equal(helpCardFor('doors'), 'c1');
  assert.deepEqual({ ...OPTIONS_BUTTON }, { hand: 'left', name: 'b' });
});

test('the player copy names the thing: no bare "it" closing a line, no em or en dashes', () => {
  const all = JSON.stringify(COPY);
  assert.ok(!/[–—]/.test(all));
  assert.ok(!/plays it again|keep going|how it works/.test(all));
});

test('options and exit reach their listeners', () => {
  const h = createHouse();
  const got = [];
  h.on('options', (e) => got.push(e.open));
  h.on('exit', () => got.push('exit'));
  h.setOptions(true); h.setOptions(true); h.setOptions(false); h.exit();
  assert.deepEqual(got, [true, false, 'exit']);
});
