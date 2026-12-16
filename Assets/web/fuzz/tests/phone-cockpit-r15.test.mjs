// Round fifteen (2026-11-30, fix9/NOTES.md "Round fifteen"): free placement with the button on top, and a smaller button.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { BTN_SCALE, BTN_MIN_PX, mainButtonK } from '../ui/cockpit-rules.js';
import { BUDGET_DEFAULTS, budgetFor } from '../ui/perf.js';

const src = (rel) => readFileSync(new URL(rel, import.meta.url), 'utf8');

test('the button is four fifths of its old size, never under the thumb floor, never bigger than before', () => {
  assert.equal(BTN_SCALE, 0.8);
  assert.equal(BTN_MIN_PX, 72);
  assert.equal(mainButtonK({ fill: 1.5, w: 120, h: 120 }), 1.2);
  assert.equal(mainButtonK({ fill: 1.5, scale: 1, w: 120, h: 120 }), 1.5, 'heat-btnScale=1 is the old size');
  assert.equal(mainButtonK({ fill: 1.5, scale: 0, w: 120, h: 120 }), 1.5, 'a 0 reads as the old size, never a vanished button');
  assert.equal(mainButtonK({ fill: 1, scale: 0.5, w: 120, h: 120 }), 0.6, 'the floor: 72 px across the short side');
  assert.equal(mainButtonK({ fill: 1.35, w: 132, h: 72 }), 1.08, 'the trance pendulum seen on the phone: 0.8 of 1.35');
  assert.equal(mainButtonK({ fill: 0.5, scale: 0.8, w: 120, h: 120 }), 0.5, 'the floor never makes it bigger than it was');
  assert.equal(BUDGET_DEFAULTS.btnScale, 0.8);
  assert.equal(budgetFor({ shell: true, hostname: '127.0.0.1', search: '?heat-btnScale=1' }).btnScale, 1, 'a tune host takes heat-btnScale');
  assert.equal(budgetFor({ shell: true, hostname: 'tc.cclabs.app', search: '?heat-btnScale=1' }).btnScale, 0.8, 'the live site ignores it');
});

test('the cockpit draws the button through mainButtonK and the page hands it the tuned number', () => {
  assert.match(src('../ui/cockpit.js'), /const k = mainButtonK\(\{ fill, scale: btnScale, w: bw, h: bh \}\);/);   // bw, bh: the button's offset size (hectic-run round)
  assert.match(src('../ui/app.js'), /btnScale: BUDGET\.btnScale/);
  const bench = src('../dev/phone-bench/bench.js');
  assert.equal((bench.match(/for \(const \[k, v\] of q\) if \(k\.startsWith\('heat-'\)\) params\.set\(k, v\);/g) || []).length, 2, 'both bench runs pass heat- numbers on');
});

test('the button stays on top: every object lives in #l-side, which stands under the stage unless a toy is open', () => {
  const ck = src('../ui/cockpit.js'), css = src('../styles.css'), shell = src('../ui/phone-shell.js');
  const side = Number(css.match(/#l-side \{ position: absolute; inset: 0; z-index: (\d+);/)[1]);
  const stage = Number(shell.match(/html\[data-phone-shell\] #stage \{ z-index: (\d+); \}/)[1]);
  const open = Number(ck.match(/html\[data-ck-open\] #l-side \{ z-index: (\d+); \}/)[1]);
  assert.ok(side < stage && open > stage, `objects ${side} under the stage ${stage}, an opened toy's layer ${open} over it`);
  assert.doesNotMatch(ck, /body\.appendChild\(s\.root\)|\.append\(s\.root\)/, 'no object root leaves #l-side');
});
