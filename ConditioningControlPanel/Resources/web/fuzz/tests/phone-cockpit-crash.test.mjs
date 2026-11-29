// The phone cockpit crash lane (handoff-1129/tc-phone-cockpit/CRASH-BRIEF.md, 2026-11-29): the fit loop that refitted
// the Trance frames every frame (WebKit drove their zoom to 0.00005, Chromium swung them between two sizes), and the
// guards that keep any engine from doing it again.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fitWrite, FIT_EPS, FIT_MAX } from '../ui/cockpit.js';
import { fitWhole } from '../ui/cockpit-rules.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');

test('the old natural size fed each fit into the next one when the engine reads the box unzoomed', () => {
  // A Trance frame 200 px wide drawing 240 px tall, in a 124 x 150 slot. WebKit answers getBoundingClientRect under
  // `zoom` in the element's own unzoomed px; the old code divided that by the zoom again.
  const rect = { x: 0, y: 0, w: 124, h: 150 }, natW = 200, H0 = 240;
  let z = 1;
  for (let i = 0; i < 30; i++) z = fitWhole(rect, natW, H0 / z).k;   // old: h = rect / zoom, rect already unzoomed
  assert.ok(z < 0.001, 'collapses towards zero: ' + z);
  // measured at zoom 1 the answer does not depend on the zoom at all: one step, then the same number for ever
  const once = fitWhole(rect, natW, H0).k;
  assert.equal(fitWhole(rect, natW, H0).k, once);
  assert.ok(Math.abs(once - 0.62) < 0.01);
});

test('natural() reads the body with the zoom taken off, and puts it back', () => {
  const s = src('../ui/cockpit.js');
  const body = s.slice(s.indexOf('function natural(s) {'), s.indexOf('function fitZoom('));
  assert.match(body, /if \(z0\) s\.body\.style\.zoom = '';/);
  assert.match(body, /if \(z0\) s\.body\.style\.zoom = z0;/);
  assert.doesNotMatch(body, /\/ z\b/);
  // the dock's zoom goes only through the guard
  assert.equal(s.split('s.body.style.zoom = String(').length - 1, 1);
  assert.match(s, /if \(f\.write\) s\.body\.style\.zoom = String\(f\.k\);/);
});

test('a zoom is written only when it changes by more than the epsilon', () => {
  assert.equal(FIT_EPS, 0.002);
  assert.deepEqual(fitWrite({ cur: 0.5, k: 0.5015, t: 10 }), { write: false, k: 0.5, log: [] });
  assert.equal(fitWrite({ cur: 0.5, k: 0.51, t: 10 }).write, true);
  assert.equal(fitWrite({ cur: NaN, k: 0.5, t: 10 }).write, true);   // no zoom yet: always the first write
});

test('a fit that keeps moving holds its last zoom after FIT_MAX writes in a second, whatever the engine says', () => {
  let log = [], cur = NaN, writes = 0;
  for (let f = 0; f < 60; f++) {                      // one second at 60 fps, the answer swinging every frame
    const r = fitWrite({ cur, k: f % 2 ? 0.35 : 0.59, log, t: f * 16.7 });
    log = r.log; if (r.write) { writes++; cur = r.k; }
  }
  assert.equal(writes, FIT_MAX);
  // a second later it may move again, a few times
  const later = fitWrite({ cur, k: 0.7, log, t: 2100 });
  assert.equal(later.write, true);
  // held after the first pass for good (the bench switch heat-ckFitOnce=1)
  let once = fitWrite({ cur: NaN, k: 0.4, t: 0, max: 1, windowMs: Infinity });
  assert.equal(once.write, true);
  once = fitWrite({ cur: 0.4, k: 0.9, log: once.log, t: 60000, max: 1, windowMs: Infinity });
  assert.deepEqual([once.write, once.k], [false, 0.4]);
});

test('phoneFit never writes a zoom that has not changed', () => {
  const s = src('../ui/unlocks/phone-toy.js');
  const fit = s.slice(s.indexOf('const refit = () => {'), s.indexOf('const ro = win.ResizeObserver'));
  assert.match(fit, /Math\.abs\(cur - z\) <= 0\.002\) return;/);
  assert.ok(fit.indexOf('Math.abs(cur - z)') < fit.indexOf('inner.style.zoom = String(z)'));
  // it observes the body and writes the zoom on `inner`, never on what it observes
  assert.match(s, /ro\?\.observe\(body\);/);
});

test('the glass carries no spread shadow: the dim is one fixed layer under the opened toy', async () => {
  const { COCKPIT_CSS } = await import('../ui/cockpit.js');
  const glass = COCKPIT_CSS.slice(COCKPIT_CSS.indexOf('.ck-glass {'), COCKPIT_CSS.indexOf('}', COCKPIT_CSS.indexOf('.ck-glass {')));
  assert.doesNotMatch(glass, /9999px/);
  assert.doesNotMatch(COCKPIT_CSS, /0 0 0 \d{4,}px/);
  // the same tint the spread shadow gave, shown only while a toy is open or grown
  assert.match(COCKPIT_CSS, /\.ck-dim \{ position: fixed; inset: 0; z-index: 2147479999; display: none; pointer-events: none; background: #0b09241a; \}/);
  assert.match(COCKPIT_CSS, /html\[data-ck-open\] \.ck-dim \{ display: block; \}/);
  // under the opened toy (z 2147480000) and after the two rails app.js reads as #l-side's first children
  const s = src('../ui/cockpit.js');
  assert.match(s, /\(\$\('l-side'\) \|\| body\)\.appendChild\(dim\);/);
  assert.match(s, /r\.style\.zIndex = '2147480000';/);
});

test('the bench switches are budget numbers: on by default on the phone, tunable only on a tune host, zero off it', async () => {
  const { budgetFor, BUDGET_DEFAULTS } = await import('../ui/perf.js');
  assert.deepEqual([BUDGET_DEFAULTS.ckGlass, BUDGET_DEFAULTS.ckAutoOpen, BUDGET_DEFAULTS.ckFitOnce, BUDGET_DEFAULTS.ckTweens], [1, 1, 0, 1]);
  const q = '?heat-ckGlass=0&heat-ckAutoOpen=0&heat-ckFitOnce=1&heat-ckTweens=0';
  const b = budgetFor({ shell: true, hostname: '192.168.1.20', search: q });
  assert.deepEqual([b.ckGlass, b.ckAutoOpen, b.ckFitOnce, b.ckTweens], [0, 0, 1, 0]);
  const live = budgetFor({ shell: true, hostname: 'tc.cclabs.app', search: q });
  assert.deepEqual([live.ckGlass, live.ckAutoOpen, live.ckFitOnce, live.ckTweens], [1, 1, 0, 1]);
  const app = src('../ui/app.js');
  assert.match(app, /glass: !!BUDGET\.ckGlass, autoOpen: !!BUDGET\.ckAutoOpen, fitOnce: !!BUDGET\.ckFitOnce, tweens: !!BUDGET\.ckTweens,/);
  // the cockpit is still built only with the phone shell on
  assert.match(app, /cockpit = PHONE_SHELL \? createCockpit\(/);
  const s = src('../ui/cockpit.js');
  assert.match(s, /queue\.ready\(idOf\(s\), opts\.mode === 'auto' && autoOpen\)/);
  assert.match(s, /const moving = \(\) => tweens && tweensOn\(/);
  assert.match(s, /if \(glass\) \(\$\('l-side'\) \|\| body\)\.appendChild\(dim\);/);
});

test('the reel pictures of an opened Mini Slots take the toyDpr cap on a phone and keep 2 everywhere else', async () => {
  const { budgetFor, BUDGET } = await import('../ui/perf.js');
  assert.equal(budgetFor({ shell: true }).toyDpr, 2);
  assert.equal(budgetFor({ shell: true, hostname: 'localhost', search: '?heat-toyDpr=1' }).toyDpr, 1);
  assert.equal(BUDGET.toyDpr, 0);   // no shell here: the overlay falls back to its old 2
  const s = src('../ui/unlocks/arcade/slot-reel-overlay.js');
  assert.match(s, /const dpr = Math\.min\(BUDGET\.toyDpr \|\| 2, doc\.defaultView\?\.devicePixelRatio \|\| 1\);/);
});
