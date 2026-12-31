// Feedback round 2, item A of the T&C phone beta (2026-12-01, owner: "Lets make the games go away faster as we complete
// them, so reduce the time we got for gaining the fuzz, add a fly through to the counter and shorten the time"): on the
// phone cockpit a timed toy that finished a play leaves about twice as soon, and its won Fuzz flies to the counter bigger,
// on an arc. The desktop runs at pace 1, exactly as before.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { FINISH_PACE, finishPace, finishMs, SHOW_HOLD_MS, showCapMs, PLAYED_FOLD_MS, TOY_FLY, toyFlies, toyFlyFrames, TAG_ORDER } from '../ui/cockpit-rules.js';
import { playLatch } from '../ui/unlocks/phone-toy.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');

test('one knob: half, the phone only', () => {
  assert.equal(FINISH_PACE, 0.5);
  assert.equal(finishPace(true), 0.5);
  assert.equal(finishPace(false), 1);
  assert.equal(finishMs(900, 1), 900);
  assert.equal(finishMs(900, FINISH_PACE), 450);
  assert.equal(finishMs(1400, FINISH_PACE), 700);
  assert.equal(showCapMs(1), Infinity, 'the desktop waits for the whole show');
  assert.equal(showCapMs(FINISH_PACE), SHOW_HOLD_MS / 2);
  assert.equal(PLAYED_FOLD_MS, 300, 'the cockpit beat before the fold: half of 600 ms');
});

test('the latch waits for the show only until its cap; busy is always waited for', () => {
  let n = 0, show = true, busy = false;
  const l = playLatch({ played: () => n++, busy: () => busy, show: () => show, settleMs: 450, showCapMs: 2250 });
  l.arm(1000);
  assert.equal(l.step(1449), false, 'settling');
  assert.equal(l.step(2000), false, 'the show still plays, inside the cap');
  busy = true;
  assert.equal(l.step(3300), false, 'a spin in flight is never cut');
  busy = false;
  assert.equal(l.step(3300), true, 'past the cap the show no longer holds it');
  assert.equal(n, 1);
  const desk = playLatch({ played: () => n++, show: () => show, settleMs: 900 });
  desk.arm(0);
  assert.equal(desk.step(60000), false, 'no cap: the whole show, as before');
  show = false;
  assert.equal(desk.step(60001), true);
});

test('a phone toy leaves in about half the time it did', () => {
  // the dispenser burst (4.5 s) then 900 ms settle and the 600 ms beat, against the phone's capped wait
  const before = SHOW_HOLD_MS + 600;
  const after = Math.max(finishMs(900, FINISH_PACE), showCapMs(FINISH_PACE)) + PLAYED_FOLD_MS;
  assert.ok(after <= before * 0.55, `${before} -> ${after}`);
  // the Toy Box: its 1.1 s flip then the beat, against half the flip from the first frame of the close
  assert.ok(finishMs(1100, FINISH_PACE) + PLAYED_FOLD_MS <= (1100 + 600) * 0.55);
});

test('a timed toy flies its win bigger on the phone; anything else, and the desktop, keep the plain lump', () => {
  for (const id of TAG_ORDER) { assert.equal(toyFlies(id, true), true, id); assert.equal(toyFlies(id, false), false, id); }
  assert.equal(toyFlies('golden', true), false);
  assert.ok(TOY_FLY.ms > 520 && TOY_FLY.px > 15);
  const k = toyFlyFrames({ x: 100, y: 500 }, { x: 200, y: 60 });
  assert.equal(k.length, 4);
  assert.match(k[0].transform, /translate\(100px,500px\)/);
  assert.match(k[3].transform, /translate\(200px,60px\)/);
  assert.match(k[2].transform, new RegExp(`translate\\(150px,${60 - TOY_FLY.lift}px\\)`), 'the arc rises over the counter');
});

test('wired: every timed toy, the cockpit beat and the fly', () => {
  assert.match(src('../ui/unlocks/arcade/dispenser.js'), /playLatch\(\{ played: phone\.played, show: \(\) => effects\.active, settleMs: finishMs\(900, fp\), showCapMs: showCapMs\(fp\) \}\)/);
  assert.match(src('../ui/unlocks/arcade/slots.js'), /busy:\(\)=>rolling\|\|!!s\?\.pending,show:\(\)=>effects\.active,settleMs:finishMs\(1400,fp\),showCapMs:showCapMs\(fp\)/);
  assert.match(src('../ui/unlocks/basics/prize-wheel.js'), /busy: \(\) => !!round, show: \(\) => !!media\?\.busy, settleMs: finishMs\(1200, fp\), showCapMs: showCapMs\(fp\)/);
  assert.match(src('../ui/unlocks/arcade/toy-box.js'), /settleMs: earlyClose \? finishMs\(BOX_FLIP \* 1000, fp\) : 0/);
  assert.match(src('../ui/cockpit.js'), /\}, PLAYED_FOLD_MS\)\) \|\| null;/);
  assert.match(src('../ui/engine.js'), /ui\.paid\?\.\(got, at, owner\);/);
  assert.match(src('../ui/app.js'), /const toy = toyFlies\(owner, PHONE_SHELL\) && !!at;/);
});
