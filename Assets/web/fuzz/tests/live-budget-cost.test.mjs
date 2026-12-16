// Round nine: the phone's live budget counted in what things cost (ui/live-budget.js planCost), not in a count of two.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { planCost, canvasCost, canvasMp, restGate, CLASS } from '../ui/live-budget.js';
import { BUDGET_DEFAULTS, budgetFor } from '../ui/perf.js';

const it = (owner, cls, cost, extra = {}) => ({ owner, cls, cost, rest: extra.rest ?? cost, rank: extra.rank ?? null });
const modes = (r, items) => items.map((i) => r.plan.get(i));

test('the budget numbers and their switches', () => {
  assert.equal(BUDGET_DEFAULTS.seatCost, 1, 'the cost budget is on');
  assert.equal(BUDGET_DEFAULTS.canvases, 2, 'the old two seats are kept for heat-seatCost=0');
  assert.ok(BUDGET_DEFAULTS.liveMp > 0 && BUDGET_DEFAULTS.restEvery >= 2 && BUDGET_DEFAULTS.rotateS <= 2 && BUDGET_DEFAULTS.videoMp > 0);
  const old = budgetFor({ shell: true, hostname: 'localhost', search: '?heat-seatCost=0' });
  assert.equal(old.seatCost, 0);
  const big = budgetFor({ shell: true, hostname: 'localhost', search: '?heat-liveMp=6' });
  assert.equal(big.liveMp, 6);
  assert.equal(budgetFor({ shell: false }).liveMp, 0, 'a desktop has no budget');
});

test('a canvas costs its backing megapixels; a resting 2D one counts at its slower rate, WebGL cannot be slowed', () => {
  assert.equal(canvasMp({ width: 1024, height: 1024 }), 1.048576);
  assert.deepEqual(canvasCost(1, '2d', 2), { cost: 1, rest: 0.5 });
  assert.deepEqual(canvasCost(1, 'webgl', 2), { cost: 1, rest: 1 });
  assert.deepEqual(canvasCost(1, '2d', 1), { cost: 1, rest: 1 });
  assert.equal(restGate(0, 2).closed, false, 'phase 0 starts open');
  assert.equal(restGate(1, 2).closed, true, 'phase 1 starts closed, so full-rate painters spread over the frames');
  assert.equal(restGate(1, 1).closed, false, 'no resting: always open');
});

test('no budget: everything plays at full rate', () => {
  const items = [it('a', CLASS.ambient, 5), it('b', CLASS.touch, 5)];
  assert.deepEqual(modes(planCost(items, { budget: 0 }), items), ['full', 'full']);
});

test('frame and sheet always play, the opened toy always plays, and a sheet holds the page behind it', () => {
  const frame = it('card', CLASS.frame, 2), open = it('slots', CLASS.touch, 3, { rank: 0 }), prop = it('radio', CLASS.touch, 0.2, { rank: 1 });
  const prop2 = it('wave', CLASS.touch, 0.2, { rank: 1 });
  let r = planCost([frame, open, prop, prop2], { budget: 1, now: 0, rotateMs: 2000 });
  assert.deepEqual(modes(r, [frame, open, prop, prop2]), ['full', 'full', 'full', 'held'], 'over budget: the opened toy still plays, one resting owner has its turn, the other waits');
  r = planCost([frame, open, prop, prop2], { budget: 1, now: 2000, rotateMs: 2000 });
  assert.deepEqual(modes(r, [prop, prop2]), ['held', 'full'], 'and next turn the other one');
  r = planCost([frame, open, prop], { budget: 1, sheetOpen: true });
  assert.deepEqual(modes(r, [frame, open, prop]), ['full', 'held', 'held']);
});

test('every resting thing on screen plays while the budget lasts: the spiral and the race tile both get a place', () => {
  // the worst late screen as measured: the spiral backdrop (1.05 Mpx, 2D), Lo-fi Radio (0.84), Mini Slots resting, a Trance frame
  const spiral = it('e_spiral', CLASS.ambient, 1.05, { rest: 0.525 }), radio = it('lofi_radio', CLASS.touch, 0.84, { rank: 1, rest: 0.42 });
  const slots = it('mini_slots', CLASS.touch, 0.6, { rank: 1 }), frame = it('tr_head', CLASS.touch, 0.1, { rank: 1, rest: 0.05 });
  const items = [spiral, radio, slots, frame];
  const r = planCost(items, { budget: BUDGET_DEFAULTS.liveMp, now: 0, rotateMs: 2000 });
  assert.deepEqual(modes(r, items), ['rest', 'rest', 'full', 'rest']);
  assert.ok(r.used <= BUDGET_DEFAULTS.liveMp);
});

test('past the budget the resting owners take turns, so none stands still longer than a couple of turns', () => {
  const items = ['a', 'b', 'c', 'd'].map((o) => it(o, CLASS.ambient, 1));
  const seen = new Map(items.map((i) => [i.owner, []]));
  for (let now = 0; now < 16000; now += 2000) {
    const r = planCost(items, { budget: 2, now, rotateMs: 2000 });
    const on = items.filter((i) => r.plan.get(i) !== 'held');
    assert.equal(on.length, 2);
    for (const i of items) seen.get(i.owner).push(r.plan.get(i) !== 'held');
  }
  for (const [owner, runs] of seen) {
    let longest = 0, cur = 0;
    for (const on of runs) { cur = on ? 0 : cur + 1; longest = Math.max(longest, cur); }
    assert.ok(longest <= 2, owner + ' waited ' + longest + ' turns');
  }
});

test('an owner is one group: its canvases play together or wait together', () => {
  const a1 = it('tr_head', CLASS.touch, 0.6, { rank: 1 }), a2 = it('tr_head', CLASS.touch, 0.6, { rank: 1 }), b = it('radio', CLASS.touch, 0.6, { rank: 1 });
  const r = planCost([a1, a2, b], { budget: 1, now: 0, rotateMs: 2000 });
  assert.equal(r.plan.get(a1), r.plan.get(a2));
});

test('loops and videos take the same plan: counted loops, decoded video megapixels', () => {
  const loops = Array.from({ length: 20 }, (_, i) => it('o' + (i % 5), CLASS.touch, 1, { rank: 1 }));
  const r = planCost(loops, { budget: 12, now: 0, rotateMs: 2000 });
  assert.equal(loops.filter((l) => r.plan.get(l) !== 'held').length, 12);
  const race = it('mini_race', CLASS.touch, 0.41, { rank: 1 }), wall = it('v_frame', CLASS.touch, 0.92, { rank: 1 });
  const turns = [0, 6000, 12000].map((now) => planCost([race, wall], { budget: 1, now, rotateMs: 6000 }).plan.get(race));
  assert.ok(turns.includes('full'), 'the race tile plays on its turn');
});

test('the owner whose turn it is always plays, even one bigger than the whole budget, so nothing waits for ever', () => {
  const big = it('swipe', CLASS.touch, 2.07, { rank: 1 }), race = it('mini_race', CLASS.touch, 0.08, { rank: 1 }), wall = it('v_frame', CLASS.touch, 0.9, { rank: 1 });
  const items = [big, race, wall];
  const played = new Map(items.map((i) => [i.owner, 0]));
  for (let now = 0; now < 18000; now += 6000) for (const i of items) if (planCost(items, { budget: 1, now, rotateMs: 6000 }).plan.get(i) !== 'held') played.set(i.owner, played.get(i.owner) + 1);
  for (const [owner, n] of played) assert.ok(n >= 1, owner + ' never played');
  assert.ok(played.get('mini_race') >= 2, 'the small race clip plays on most turns');
});
