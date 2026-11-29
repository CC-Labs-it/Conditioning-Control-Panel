// Round eleven (owner: "If a noti comes like the sticker one, add a guard so we dont insta dismiss while clicking on the
// button"): a surface that arrives unasked takes no tap while a burst on the main button runs, up to a ceiling.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { ARRIVAL, GUARD_ATTR, ARRIVAL_CSS, guardEnd, notePress, inBurstAt, GUARDED_SOURCES, arrivalGuarded } from '../ui/arrival-guard.js';
import { PILE_SOURCES } from '../ui/pile.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');

test('the guard times', () => {
  assert.deepEqual({ ...ARRIVAL }, { minMs: 600, quietMs: 400, ceilMs: 1200 });
  // nobody tapping: 600 ms after it arrives
  assert.equal(guardEnd({ arrivedAt: 1000 }), 1600);
  // a burst that began before it arrived: 400 ms after the last press, at least 600 after arrival
  assert.equal(guardEnd({ arrivedAt: 1000, lastPress: 1050, burstStart: 200 }), 1600);
  assert.equal(guardEnd({ arrivedAt: 1000, lastPress: 1450, burstStart: 200 }), 1850);
  // a burst that never stops: the ceiling, so aiming at it works after 1.2 s
  assert.equal(guardEnd({ arrivedAt: 1000, lastPress: 5000, burstStart: 200 }), 2200);
  // a burst that had ended before it arrived does not extend it
  assert.equal(guardEnd({ arrivedAt: 1000, lastPress: 500, burstStart: 200 }), 1600);
  // presses that began after it arrived (taps aimed at it) do not extend it
  assert.equal(guardEnd({ arrivedAt: 1000, lastPress: 1500, burstStart: 1100 }), 1600);
});

test('a burst at 12 a second keeps it guarded until the ceiling, and its presses form one burst', () => {
  let p = {};
  for (let t = 0; t <= 3000; t += 83) p = notePress(p, t);
  assert.equal(p.burstStart, 0, 'one burst');
  assert.equal(inBurstAt(p, 2000), true);
  assert.equal(guardEnd({ arrivedAt: 1000, ...p }), 2200);
  // a pause longer than quietMs starts a new burst
  p = notePress(p, 3500);
  assert.equal(p.burstStart, 3500);
  assert.equal(inBurstAt({ lastPress: 100, burstStart: 0 }, 1000), false, 'a burst 900 ms gone');
});

test('a guarded surface lets every tap through, its close x and its whole card included', () => {
  assert.equal(GUARD_ATTR, 'data-arrival-guard');
  assert.match(ARRIVAL_CSS, /\[data-arrival-guard\], \[data-arrival-guard\] \* \{ pointer-events: none !important; \}/);
  assert.match(ARRIVAL_CSS, /\[data-arrival-guard\] \{ opacity: \.82; \}/);
  // the sticker card and its x set pointer-events: auto themselves; the !important rule on every descendant outranks them
  assert.match(src('../ui/unlocks/basics/sticker-toast.js'), /\.stk-x \{[^}]*pointer-events: auto;/);
});

test('which arriving surfaces are guarded', () => {
  const by = Object.fromEntries(PILE_SOURCES.map((s) => [s.sel, s]));
  for (const sel of GUARDED_SOURCES) assert.ok(by[sel], `${sel} is a pile source`);
  assert.equal(arrivalGuarded(by['#stk-notes > .stk-note']), true, 'the sticker announcement');
  assert.equal(arrivalGuarded(by['.xq-dock']), true, "EMI's quiz");
  assert.equal(arrivalGuarded(by['#l-over > [data-fz-owner^="o_"]']), true, 'pop-up ads');
  assert.equal(arrivalGuarded(by['#l-over > .fz-box']), true, 'Mystery Boxes');
  assert.equal(arrivalGuarded(by['#l-toast > .toast']), true, 'toasts');
  assert.equal(arrivalGuarded(by['.xe > .xe-s']), false, "EMI's speech hangs on EMI");
  assert.equal(arrivalGuarded(by['#l-floaters > .fz-line']), false, 'lines take no tap');
  assert.equal(arrivalGuarded(by['#l-banner > *']), false, 'the banners rotate in their own spots');
  assert.equal(arrivalGuarded(null), false);
});

test('wired on the phone cockpit: the pile guards what it opens, cards that arrive in a burst are guarded', () => {
  const app = src('../ui/app.js'), pile = src('../ui/pile.js'), g = src('../ui/arrival-guard.js');
  assert.match(app, /if \(cockpit\) ui\.arrivalGuard = createArrivalGuard\(\{ doc, win \}\);/);
  assert.match(app, /arrive: \(el, src\) => \{ if \(arrivalGuarded\(src\)\) ui\.arrivalGuard\?\.guard\(el\); \}/);
  assert.match(pile, /if \(opened\) \{ stats\.opened\+\+; place\(opened\); try \{ arrive\?\.\(opened\.el, opened\.src\); \}/);
  assert.match(g, /for \(const n of m\.addedNodes\) if \(n\.nodeType === 1\) guard\(n, \{ onlyInBurst: true \}\);/);
  assert.match(g, /doc\.addEventListener\('pointerdown', onDown, true\);/, 'it reads the presses, never changes them');
});
