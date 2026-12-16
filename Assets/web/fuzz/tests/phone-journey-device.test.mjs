// Feedback round 2 of the T&C phone beta (2026-12-01, owner on his iPhone, full edition: "seems like the shop is not
// showing anything to buy on the second screen, no idea how to end the run"). Double Wielding (dualwield) is Journey plan
// row 95 and needs a mouse (ui/platform.js), so a touch-only phone never sees it. Left on the shelf it held the rows behind
// it, and at the end it stood alone in front of the ending: the phone's Shop sheet was empty and the run could not end.
// The phone cockpit now hands the Journey the device's reading (main.js canOffer), and a row this device cannot use is
// passed over. Without it (desktop, standalone, website, every other test) the Journey is exactly as before.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import * as E from '../sim/economy.js';
import { createJourney, EXTRAS } from '../sim/journey.js';
import { offeredWindow, offerable } from '../ui/platform.js';
import { allRoutes } from '../sim/route.js';

const TOUCH = { toys: false, mouse: false }, MOUSE = { toys: false, mouse: true };
const route = allRoutes().find((p) => p.f5 === 'trance');

/** Plays a Journey run the way the shop shows it on this device (ui/shop.js: offeredWindow over the device reading), the
 *  first row each time, Go Outside at the seeds. Returns what it bought, how it ended and the shelf where it stopped. */
function play(device, canOffer) {
  const s = E.createRun(), j = createJourney(s, canOffer === undefined ? undefined : { canOffer });
  const bought = [];
  let stop = null;
  for (let g = 0; g < 3000 && !s.ended; g++) {
    const w = offeredWindow((k) => j.shop(k), 6, (it) => it.id !== 'go_end' && offerable(it, device));
    const it = [w.goal, ...w.rows].filter((x) => x && !EXTRAS.includes(x.id))[0];
    if (!it) { stop = j.shop(8); break; }
    const id = it.step === 1 && !E.fateOf(s) ? 'ft_window' : it.id;
    const cost = j.price(id); s.fuzz += cost; s.total += cost;
    const res = it.kind === 'fork' ? j.choose(it.id, route[it.id]) : j.buy(id, it.options?.[0]?.[0]);
    assert.ok(res.ok, `${id} ${res.reason}`);
    bought.push(id);
  }
  return { s, j, bought, stop };
}

test('the stall it fixes: without the reading, a touch phone ends on a shelf holding only Double Wielding', () => {
  const r = play(TOUCH, undefined);
  assert.equal(r.s.ended, null, 'the run never ended');
  assert.equal(r.stop?.goal?.id, 'dualwield', 'the shelf the phone cannot show');
  assert.ok(!r.bought.includes('dualwield'));
});

test('with the phone\'s reading the Journey passes over Double Wielding, and the run reaches its ending', () => {
  const r = play(TOUCH, (it) => offerable(it, TOUCH));
  assert.equal(r.stop, null, 'the shop never ran dry');
  assert.equal(r.s.ended?.id, 'outside');
  assert.ok(!r.bought.includes('dualwield') && !r.s.owned.dualwield);
});

test('a device that can use the row (a mouse) plays exactly as before, with or without the reading', () => {
  const before = play(MOUSE, undefined), now = play(MOUSE, (it) => offerable(it, MOUSE));
  assert.deepEqual(now.bought, before.bought);
  assert.equal(now.s.ended?.id, 'outside');
  assert.ok(now.bought.includes('dualwield'));
});

test('Next up never names the row either, and a mouse plugged in mid-run brings it back', () => {
  const s = E.createRun();
  let mouse = false;
  const j = createJourney(s, { canOffer: (it) => offerable(it, { toys: false, mouse }) });
  for (let g = 0; g < 3000; g++) {
    const sh = j.shop(8), it = [sh.goal, ...sh.rows].filter((x) => x && !EXTRAS.includes(x.id))[0];
    assert.ok(it, 'the shelf never runs dry');
    assert.ok(![sh.goal, ...sh.rows, ...j.peek(6)].some((x) => x?.id === 'dualwield'), 'never offered or shown next on touch');
    if (E.has(s, 'taste2') && s.buys > 100) break;   // well past plan row 95
    const id = it.step === 1 && !E.fateOf(s) ? 'ft_window' : it.id;
    const cost = j.price(id); s.fuzz += cost; s.total += cost;
    assert.ok((it.kind === 'fork' ? j.choose(it.id, route[it.id]) : j.buy(id, it.options?.[0]?.[0])).ok);
  }
  mouse = true;
  const sh = j.shop(8);
  assert.ok([sh.goal, ...sh.rows].some((x) => x?.id === 'dualwield'), 'back on the shelf with a mouse');
});

test('only the phone cockpit hands the reading over; the engine passes it to the Journey', () => {
  const main = readFileSync(new URL('../main.js', import.meta.url), 'utf8');
  const engine = readFileSync(new URL('../ui/engine.js', import.meta.url), 'utf8');
  assert.match(main, /const phoneOffer = PHONE_SHELL \? devicePlatform\(window, \(\) => init\.caps \|\| \{\}\)\.canOffer : null;/);
  assert.match(main, /env: \{ journey: JOURNEY_PREVIEW, canOffer: phoneOffer,/);
  assert.match(engine, /createJourney\(run, \{ canOffer: env\.canOffer \|\| null \}\)/);
});
