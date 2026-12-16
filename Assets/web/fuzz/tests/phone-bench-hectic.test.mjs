// Hectic-run round, lane B (2026-11-30, handoff-1130/tc-beta-perf PLAN.md): the shell's write-only-when-changed helpers,
// the floater observer's mirror rule, and the phone bench's run H (dev/phone-bench/hectic.js), which nothing in the game
// links to.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { sameMirror, setVar, setImportant } from '../ui/cockpit-rules.js';
import { HECTIC_LEVERS, HECTIC_TOGGLES, leverQs, leverText, togglesOn, toggleText, readout, segmentLine, pageToggles } from '../dev/phone-bench/hectic.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');
const fakeStyle = () => {
  const v = {}, pr = {}, log = [];
  return { log, getPropertyValue: (k) => v[k] ?? '', getPropertyPriority: (k) => pr[k] ?? '', setProperty(k, x, p = '') { log.push(k); v[k] = String(x); pr[k] = p; } };
};

test('a root property is written only when its value changes', () => {
  const st = fakeStyle();
  assert.equal(setVar(st, '--ck-main-x', '12px'), true);
  assert.equal(setVar(st, '--ck-main-x', '12px'), false);
  assert.equal(setVar(st, '--ck-main-x', '13px'), true);
  assert.equal(setVar(st, '--ps-count', 1), true, 'numbers are written as text');
  assert.equal(setVar(st, '--ps-count', '1'), false);
  assert.deepEqual(st.log, ['--ck-main-x', '--ck-main-x', '--ps-count']);
  assert.equal(setImportant(st, 'transform', 'scale(1)'), true);
  assert.equal(setImportant(st, 'transform', 'scale(1)'), false);
  st.setProperty('transform', 'scale(1)');   // the same value without !important is written again
  assert.equal(setImportant(st, 'transform', 'scale(1)'), true);
});

test('a bouncing copy re-mirroring its face is no new floater; anything else added under one is', () => {
  assert.equal(sameMirror([], []), true, 'nothing added');
  assert.equal(sameMirror([], ['SPAN.fz-face']), true, 'only taken away');
  assert.equal(sameMirror(['SPAN.fz-face'], ['SPAN.fz-face']), true, 'the same face put back');
  assert.equal(sameMirror(['SPAN.fz-face', 'I.'], ['I.', 'SPAN.fz-face']), true, 'order does not matter');
  assert.equal(sameMirror(['BUTTON.xb'], ['SPAN.fz-face']), false, 'a new kind of element');
  assert.equal(sameMirror(['SPAN.fz-face', 'SPAN.fz-face'], ['SPAN.fz-face']), false, 'one more than before');
  const ck = src('../ui/cockpit.js');
  const obs = ck.slice(ck.indexOf('function watchFloaters'), ck.indexOf('/* ---- EMI wakes her buttons'));
  const cb = obs.slice(obs.indexOf('new win.MutationObserver'));
  assert.doesNotMatch(cb, /getComputedStyle|taps\(/, 'the mutation callback reads no style');
  assert.match(obs, /requestAnimationFrame\(flush\)/, 'the sort runs in the next frame');
});

test('the shell timers read before they write', () => {
  const ck = src('../ui/cockpit.js');
  const slow = ck.slice(ck.indexOf('  function slow() {'), ck.indexOf('function paintShopBtn'));
  const firstWrite = slow.indexOf('applyGeometry(geo)');
  for (const read of ['busyRead()', 'watchRow()', 'wholeShift(openS)', 'readGeometry()', 'readBanners()']) assert.ok(slow.indexOf(read) >= 0 && slow.indexOf(read) < firstWrite, read + ' comes before the writes');
  assert.doesNotMatch(ck, /win\.setInterval\(watchRow/, 'the row check has no timer of its own');
  const tick = ck.slice(ck.indexOf('  function tick() {'), ck.indexOf('// NEW: three or more'));
  assert.match(tick, /slow\(\);/, 'the slow part runs first in the tick');
  const shell = src('../ui/phone-shell.js');
  const m = shell.slice(shell.indexOf('  function measure(fresh = true) {'), shell.indexOf("win.addEventListener('resize', () => { measure(); fitCounter(); });"));
  assert.doesNotMatch(m, /root\.style\.setProperty/, 'every root property goes through setVar');
  assert.ok(m.indexOf('setVar(') > m.indexOf('sheetReads()'), 'the reads come first');
  const sweep = src('../ui/loop-sweep.js');
  const body = sweep.slice(sweep.indexOf('  function sweep() {'));
  assert.ok(body.indexOf('a.play()') > body.indexOf('doc.getAnimations()') && body.indexOf('a.pause()') > body.indexOf('doc.getAnimations()'), 'plays and pauses after every read');
});

test('run H: the levers go on the address, the toggles and the readout', () => {
  assert.deepEqual(HECTIC_LEVERS.map((l) => l.key), ['trailSprites', 'tapPool', 'layerFit', 'glassBlur']);
  assert.deepEqual(leverQs({}), { 'heat-trailSprites': 1, 'heat-tapPool': 1, 'heat-layerFit': 1, 'heat-glassBlur': 10 });
  assert.deepEqual(leverQs({ tapPool: false, glassBlur: false }), { 'heat-trailSprites': 1, 'heat-tapPool': 0, 'heat-layerFit': 1, 'heat-glassBlur': 0 });
  assert.equal(leverText({}), 'levers: all on');
  assert.equal(leverText({ layerFit: false }), 'levers off: layer fit');
  assert.deepEqual(HECTIC_TOGGLES.map((t) => t.key), ['taps', 'softFocus', 'screenBlur', 'shadows']);
  assert.equal(toggleText(togglesOn()), 'all on');
  assert.equal(toggleText({ ...togglesOn(), taps: false, shadows: false }), 'off: taps, canvas shadows');
  // 20 fps for 10 s, one 300 ms stall 2 s before the end
  const times = []; for (let t = 0; t <= 10000; t += 50) { if (t > 8000 && t < 8300) continue; times.push(t); }
  const r = readout(times, 10000, 4000);
  assert.equal(r.fps1, 21, "both ends of the second count");
  assert.equal(r.worst5, 300);
  assert.equal(r.secs, 6);
  assert.ok(r.avg > 18 && r.avg < 20.5);
  assert.match(segmentLine({ state: togglesOn(), secs: 12, fps: { avg: 21, worst: 15, low1: 6, p99ms: 120, maxms: 300, over50: 40 }, long: { n: 3, ms: 210 } }, 0), /^ {2}seg 1 12s all on: fps avg 21 worst-s 15 1%low 6 p99 120ms max 300ms >50ms 40 \| longtask 3\/210ms$/);
});

test('run H page toggles take one suspect away each and put it back', () => {
  const head = [];
  const doc = { head: { appendChild: (s) => head.push(s) }, createElement: () => ({ setAttribute() {}, remove() { head.splice(head.indexOf(this), 1); } }) };
  class Ctx {} Object.defineProperty(Ctx.prototype, 'shadowBlur', { configurable: true, get() { return this._b || 0; }, set(v) { this._b = v; } });
  const t = pageToggles({ document: doc, CanvasRenderingContext2D: Ctx });
  t.set('softFocus', false); t.set('softFocus', false);
  assert.equal(head.length, 1, 'one style, however often it is pressed');
  assert.match(head[0].textContent, /#counter,#btn-zone\{filter:none!important;\}/);
  t.set('screenBlur', false);
  assert.match(head[1].textContent, /\[data-fz-owner="drain"\]/);
  t.set('shadows', false);
  const c = new Ctx(); c.shadowBlur = 8; assert.equal(c.shadowBlur, 0, 'shadows off');
  t.set('softFocus', true); assert.equal(head.length, 1);
  t.undo();
  assert.equal(head.length, 0);
  const d = new Ctx(); d.shadowBlur = 8; assert.equal(d.shadowBlur, 8, 'shadows back');
});

test('run H is dev only: the bench page offers it and nothing in the game names it', () => {
  const bench = src('../dev/phone-bench/bench.js'), page = src('../dev/phone-bench/index.html');
  assert.match(bench, /id: 'H'/);
  assert.match(page, /id="hectic"/);
  assert.match(page, /id="hud"/);
  for (const f of ['../ui/app.js', '../main.js', '../index.html']) assert.doesNotMatch(src(f), /phone-bench|hectic\.js/, f + ' never links the bench');
});
