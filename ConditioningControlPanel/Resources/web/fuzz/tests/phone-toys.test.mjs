// The phone cockpit, lane B (2026-11-29, handoff-1129/tc-phone-cockpit/BRIEF.md): every object the toys put in the dock
// carries a phone descriptor; the five timed toys read their own machines for ready and progress; onPlayed fires once per
// play, after the show, and lets go when unsubscribed. Off the phone the hooks never exist, so nothing here acts.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync, readdirSync, statSync } from 'node:fs';
import { join } from 'node:path';
import { PHONE_KINDS, PHONE_STATES, timedPhone, playLatch, playedSignal, phoneStateOf, phoneTag, fitZoom, PHONE_TOY_CSS, GROW_EVENT, growRequest } from '../ui/unlocks/phone-toy.js';
import { slotsPhone } from '../ui/unlocks/arcade/slots.js';
import { dispenserPhone } from '../ui/unlocks/arcade/dispenser.js';
import { toyBoxPhone } from '../ui/unlocks/arcade/toy-box.js';
import { wheelPhone } from '../ui/unlocks/basics/prize-wheel.js';
import { boxesPhone, bedSpot } from '../ui/unlocks/basics/side.js';
import { slotState, slotStep, beginSpin, finishSpin, dispenserState, dispense, dispenserStep, catchPrize, COIN_MS } from '../sim/arcade.js';
import { createToyBox, advanceBox } from '../ui/unlocks/arcade/toy-box-model.js';
import { WHEEL_WAIT } from '../sim/prize-wheel.js';

const here = new URL('..', import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, '$1');
const walk = (dir) => readdirSync(dir).flatMap((n) => { const p = join(dir, n); return statSync(p).isDirectory() ? walk(p) : p.endsWith('.js') ? [p] : []; });

/** Every ctx.dock( call: its whole argument text, parens balanced. */
function dockCalls(src) {
  const out = [];
  const re = /\bctx\.dock\(/g;
  let m;
  while ((m = re.exec(src))) {
    let depth = 1, i = re.lastIndex;
    for (; i < src.length && depth; i++) { if (src[i] === '(') depth++; else if (src[i] === ')') depth--; }
    out.push({ at: m.index, args: src.slice(re.lastIndex, i - 1) });
  }
  return out;
}

test('every object a toy puts in the dock carries a phone descriptor with a known kind', () => {
  const files = [...walk(join(here, 'ui', 'unlocks')), join(here, 'ui', 'screens.js')];
  let calls = 0;
  for (const file of files) {
    const src = readFileSync(file, 'utf8');
    for (const c of dockCalls(src)) {
      if (file.endsWith('phone-toy.js')) continue;
      calls++;
      assert.match(c.args, /\bphone\b/, `${file} at ${c.at}: ctx.dock(${c.args.slice(0, 60)}) has no phone descriptor`);
    }
    for (const line of src.split(/\r?\n/).filter((l) => /phone|PHONE/.test(l))) {
      for (const [, kind] of line.matchAll(/kind:\s*'([a-z]+)'/g)) assert.ok(PHONE_KINDS.includes(kind), `${file}: kind ${kind}`);
    }
  }
  assert.ok(calls >= 26, `found ${calls} dock calls`);
});

test('the skill toys say how big they grow, and the kinds and states are the contract\'s', async () => {
  assert.deepEqual([...PHONE_KINDS], ['alive', 'timed', 'skill', 'passive']);
  assert.deepEqual([...PHONE_STATES], ['prop', 'tag', 'open', 'small', 'grown']);
  for (const f of ['arcade/breakout.js', 'arcade/deep-end.js']) {
    const src = readFileSync(join(here, 'ui', 'unlocks', f), 'utf8');
    const m = /const PHONE = Object\.freeze\(\{ kind: 'skill'.*grown: Object\.freeze\(\{ w: (\d+), h: (\d+) \}\)/.exec(src);
    assert.ok(m, f);
    assert.ok(Number(m[1]) <= 404 && Number(m[2]) <= 600, `${f} grows inside a 428 x 781 screen`);
  }
});

test('Mini Slots: ready while a coin waits and no reel turns; the ring fills toward the next coin', () => {
  const s = slotState({ coins: 1 });
  const t = slotsPhone(() => s, () => COIN_MS);
  assert.equal(t.phone.kind, 'timed');
  assert.equal(t.phone.ready(), true); assert.equal(t.phone.progress(), 1);
  assert.ok(beginSpin(s, () => 0.5));
  assert.equal(t.phone.ready(), false, 'spinning'); assert.equal(t.phone.progress(), 0);
  slotStep(s, 3000); finishSpin(s);
  assert.equal(s.coins, 0);
  assert.equal(t.phone.ready(), false);
  slotStep(s, COIN_MS / 4);
  assert.ok(Math.abs(t.phone.progress() - (3000 + COIN_MS / 4) / COIN_MS) < 1e-9);
  slotStep(s, COIN_MS);
  assert.equal(t.phone.ready(), true); assert.equal(t.phone.progress(), 1);
  assert.equal(slotsPhone(() => null, () => COIN_MS).phone.ready(), false, 'before the machine exists');
});

test('Prize Dispenser: ready when the crank turns; the ring fills through its own cooldown', () => {
  const s = dispenserState();
  const t = dispenserPhone(() => s, () => 30000);
  assert.equal(t.phone.ready(), true);
  assert.ok(dispense(s, 30000, () => 0.5));
  assert.equal(t.phone.ready(), false); assert.equal(t.phone.progress(), 0);
  dispenserStep(s, 4000);
  assert.equal(s.phase, 'catch'); assert.ok(catchPrize(s));
  assert.equal(s.phase, 'cooldown');
  assert.ok(Math.abs(t.phone.progress() - 4000 / 30000) < 1e-9);
  dispenserStep(s, 26000);
  assert.equal(t.phone.ready(), true); assert.equal(t.phone.progress(), 1);
});

test('Prize Wheel: ready when a free spin waits; never during a spin or under a hand', () => {
  const w = { round: null, wait: 0, holding: false };
  const t = wheelPhone(() => w);
  assert.equal(t.phone.ready(), true);
  w.holding = true; assert.equal(t.phone.ready(), false); w.holding = false;
  w.round = { elapsed: 0 }; w.wait = WHEEL_WAIT;
  assert.equal(t.phone.ready(), false); assert.equal(t.phone.progress(), 0);
  w.round = null; w.wait = WHEEL_WAIT / 2;
  assert.ok(Math.abs(t.phone.progress() - 0.5) < 1e-9);
});

test('Toy Box: ready while the lid is open; the ring fills toward the next box', () => {
  let box = createToyBox(() => 0);
  const t = toyBoxPhone(() => box);
  assert.equal(t.phone.ready(), false);
  assert.equal(t.phone.progress(), 0);
  box = advanceBox(box, box.interval / 2, () => 0).box;
  assert.ok(Math.abs(t.phone.progress() - 0.5) < 1e-9);
  box = advanceBox(box, box.interval, () => 0).box;
  assert.equal(box.phase, 'play');
  assert.equal(t.phone.ready(), true); assert.equal(t.phone.progress(), 1);
});

test('Mystery Boxes: ready while a box waits; three boxes stay inside the bed', () => {
  let live = 0, since = 0;
  const t = boxesPhone(() => live, () => since);
  since = 13000; assert.ok(Math.abs(t.phone.progress() - 0.5) < 1e-9);
  live = 1; assert.equal(t.phone.ready(), true); assert.equal(t.phone.progress(), 1);
  for (let i = 0; i < 3; i++) { const p = bedSpot(i); assert.ok(p.x >= 0 && p.x + 84 <= 150 && p.y >= 0 && p.y + 88 <= 104, `box ${i}`); }
});

test('a descriptor never throws into the dock: a machine that throws reads as not ready and empty', () => {
  const t = timedPhone({ ready: () => { throw new Error('x'); }, progress: () => { throw new Error('y'); } });
  assert.equal(t.phone.ready(), false); assert.equal(t.phone.progress(), 0);
  const odd = timedPhone({ ready: () => false, progress: () => NaN });
  assert.equal(odd.phone.progress(), 0);
  assert.equal(timedPhone({ ready: () => false, progress: () => 7 }).phone.progress(), 1);
});

test('onPlayed fires once per play, after the show, and unsubscribes', () => {
  const t = timedPhone({ ready: () => false, progress: () => 0 });
  let a = 0, b = 0, busy = true;
  const offA = t.phone.onPlayed(() => a++);
  const offB = t.phone.onPlayed(() => b++);
  const latch = playLatch({ played: t.played, busy: () => busy, settleMs: 1000 });
  assert.equal(latch.step(5000), false, 'nothing armed');
  latch.arm(1000);
  latch.arm(1500);   // a second arm before it fired keeps the first
  assert.equal(latch.step(1500), false, 'settling');
  assert.equal(latch.step(2500), false, 'the show still plays');
  busy = false;
  assert.equal(latch.step(2600), true);
  assert.equal(latch.step(2700), false, 'once');
  assert.deepEqual([a, b], [1, 1]);
  offA();
  latch.arm(3000); latch.step(9000);
  assert.deepEqual([a, b], [1, 2]);
  offB(); offB();
  latch.arm(10000); latch.step(20000);
  assert.deepEqual([a, b], [1, 2]);
  const sig = playedSignal();
  const f = () => a++;
  const off1 = sig.subscribe(f), off2 = sig.subscribe(f);
  assert.equal(sig.size, 2); off1(); assert.equal(sig.size, 1); off2(); assert.equal(sig.size, 0);
  assert.equal(typeof sig.subscribe(null), 'function');
});

test('a listener that throws does not stop the others', () => {
  const t = timedPhone({ ready: () => false, progress: () => 0 });
  let n = 0;
  const err = console.error; console.error = () => {};
  try {
    t.phone.onPlayed(() => { throw new Error('boom'); });
    t.phone.onPlayed(() => n++);
    t.played();
  } finally { console.error = err; }
  assert.equal(n, 1);
});

test('off the phone every hook reads empty, and the shared rules only match under the cockpit', () => {
  assert.equal(phoneStateOf(null), '');
  assert.equal(phoneStateOf({}), '');
  const root = { getAttribute: (k) => (k === 'data-phone-state' ? null : null) };
  assert.equal(phoneStateOf({ dock: { root } }), '');
  assert.equal(phoneTag({ dock: { root } }), false);
  const tag = { getAttribute: (k) => (k === 'data-phone-state' ? 'tag' : null) };
  assert.equal(phoneTag({ dock: { root: tag } }), true);
  for (const line of PHONE_TOY_CSS.trim().split('\n')) if (!line.startsWith('.ph-only')) assert.match(line, /^body\.phone-cockpit /, line);
  assert.equal(fitZoom(115, 230), 0.5);
  assert.equal(fitZoom(0, 230), 1);
  assert.equal(GROW_EVENT, 'fz-phone-grow');
  assert.equal(growRequest(null), false);
});

test('every toy rule a toy file adds for the phone is scoped under the cockpit', () => {
  for (const f of ['arcade/slots.js', 'arcade/dispenser.js', 'arcade/breakout.js', 'arcade/deep-end.js', 'arcade/race.js', 'lofi-player.js', 'podcast-player.js', '../screens.js']) {
    const src = readFileSync(join(here, 'ui', 'unlocks', f), 'utf8');
    const lines = src.split(/\r?\n/).filter((l) => /data-phone-state/.test(l) && /\{/.test(l) && !/getAttribute|phoneStateOf/.test(l));
    assert.ok(lines.length, f);
    for (const l of lines) assert.match(l.trim(), /^body\.phone-cockpit /, `${f}: ${l.trim().slice(0, 80)}`);
  }
});
