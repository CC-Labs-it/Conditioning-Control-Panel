// The phone cockpit, fix round three (2026-11-29, handoff-1129/tc-phone-cockpit/FIX3-BRIEF.md): EMI's face never waits
// for a canvas seat, her phone spot has its own key, the badge's count rule, the toys that have a real stock, the tweens'
// reduced-motion switch and their properties, and the smaller Bouncing Button copy on the phone only.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { badgeText, tweensOn, flipFrom, emiLayoutKey, EMI_LAYOUT_KEY, EMI_PHONE_LAYOUT_KEY } from '../ui/cockpit-rules.js';
import { startLiveBudget, SEAT_OFF, SEAT_FREE } from '../ui/live-budget.js';
import { timedPhone } from '../ui/unlocks/phone-toy.js';
import { slotsPhone } from '../ui/unlocks/arcade/slots.js';
import { dispenserPhone } from '../ui/unlocks/arcade/dispenser.js';
import { toyBoxPhone } from '../ui/unlocks/arcade/toy-box.js';
import { wheelPhone } from '../ui/unlocks/basics/prize-wheel.js';
import { PHONE_COPY_SIZE } from '../ui/unlocks/basics.js';
import { TWEEN, PULSE_SCALE, COCKPIT_CSS, EMI_PHONE_SIZE } from '../ui/cockpit.js';
import { PILE_CSS } from '../ui/pile.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');

test('the badge shows a real stock from 1 up and a plain dot otherwise', () => {
  assert.equal(badgeText(null), '');
  assert.equal(badgeText({ kind: 'timed' }), '', 'no count field: a dot');
  assert.equal(badgeText({ count: () => 0 }), '');
  assert.equal(badgeText({ count: () => 1 }), '1');
  assert.equal(badgeText({ count: () => 2 }), '2');
  assert.equal(badgeText({ count: () => 3.7 }), '3');
  assert.equal(badgeText({ count: () => 12 }), '9+');
  assert.equal(badgeText({ count: () => NaN }), '');
  assert.equal(badgeText({ count: () => -2 }), '');
  assert.equal(badgeText({ count: () => { throw new Error('gone'); } }), '');
  assert.equal(badgeText({ count: 3 }), '', 'a number is not a reader');
});

test('timedPhone carries count only when the toy gives one, and it never goes below 0', () => {
  const plain = timedPhone({ ready: () => true });
  assert.equal('count' in plain.phone, false);
  const t = timedPhone({ ready: () => true, count: () => 'x' });
  assert.equal(t.phone.count(), 0);
  assert.equal(timedPhone({ count: () => { throw new Error('x'); } }).phone.count(), 0);
});

// Round sixteen: Mystery Boxes have no tag on the cockpit any more (they lie on the page), so their count is gone here.
test('Mini Slots counts its coins; the other three keep a dot', () => {
  const m = { coins: 0, pending: false, elapsed: 0 };
  const slots = slotsPhone(() => m, () => 30000).phone;
  for (const n of [1, 2, 3]) { m.coins = n; assert.equal(badgeText(slots), String(n), n + ' coins'); }
  m.coins = 0; assert.equal(badgeText(slots), '');
  assert.equal(slotsPhone(() => null, () => 30000).phone.count(), 0, 'before the machine exists');
  for (const phone of [dispenserPhone(() => ({ phase: 'ready' }), () => 1).phone, toyBoxPhone(() => ({ phase: 'play' })).phone,
    wheelPhone(() => ({ round: null, wait: 0, holding: false })).phone]) {
    assert.equal('count' in phone, false, 'one crank, one lid, one free spin: no stock');
    assert.equal(badgeText(phone), '');
  }
});

test('EMI keeps her phone spot under its own key; the desktop key is unchanged', () => {
  assert.equal(emiLayoutKey(false), 'em_head:mascot');
  assert.equal(EMI_LAYOUT_KEY, 'em_head:mascot');
  assert.equal(emiLayoutKey(true), EMI_PHONE_LAYOUT_KEY);
  assert.notEqual(EMI_PHONE_LAYOUT_KEY, EMI_LAYOUT_KEY);
  const emi = src('../ui/unlocks/extras/emi.js');
  assert.match(emi, /const ck = ctx\.cockpit\?\.emi \|\| null;/);
  assert.match(emi, /emiLayoutKey\(!!ck\)/);
  assert.match(emi, /ck\?\.onTidy\?\./, 'Tidy sends her home');
  assert.ok(EMI_PHONE_SIZE >= 40 && EMI_PHONE_SIZE <= 50, 'small on the phone');
  // the old pin is gone from the cockpit and the pile keeps it only for a phone shell without the cockpit
  assert.doesNotMatch(COCKPIT_CSS, /\.xe \{ transform/);
  assert.match(PILE_CSS, /html\[data-phone-shell\] body:not\(\.phone-cockpit\) \.xe \{ transform/);
});

test('the tweens switch off under reduced motion and gentle mode, and move only transform and opacity', () => {
  assert.equal(tweensOn({}), true);
  assert.equal(tweensOn({ reduced: true }), false);
  assert.equal(tweensOn({ gentle: true }), false);
  assert.equal(tweensOn({ reduced: true, gentle: true }), false);
  for (const k of ['tagIn', 'open', 'close', 'settle', 'ready', 'pulse']) assert.ok(TWEEN[k] > 0 && TWEEN[k] <= 1600, k);
  assert.ok(PULSE_SCALE > 1 && PULSE_SCALE <= 1.15);
  const cockpit = src('../ui/cockpit.js');
  const part = cockpit.slice(cockpit.indexOf('/* ---- motion'), cockpit.indexOf('  function paint(s) {'));
  const frames = [...part.matchAll(/\[(\{ [^\]]*\})\]/g)].map((m) => m[1]);
  // juice (2026-11-30): a tag's IN is the shared spring pop of ui/juice.js (spawnFrames, scale and opacity only, pinned
  // in tests/juice.test.mjs), so one literal list left this block
  assert.ok(frames.length >= 4, 'found the keyframe lists');
  assert.match(part, /const sp = spawnFrames\('pop'\);/);
  for (const f of frames) for (const [, key] of f.matchAll(/(\w+):/g)) assert.ok(['transform', 'opacity', 'offset'].includes(key), 'keyframe key ' + key);
  // the pulse: one shared keyframe on transform, held still under reduced motion and gentle mode
  assert.match(COCKPIT_CSS, /@keyframes ck-pulse \{ 0%, 100% \{ transform: scale\(1\); \} 50% \{ transform: scale\(1\.12\); \} \}/);
  assert.match(COCKPIT_CSS, /prefers-reduced-motion: reduce\) \{[^\n]*\.ck-badge, #ps-more \{ animation: none !important; \}/);
  assert.match(COCKPIT_CSS, /body\.gentle \.ck-tag\.ready > \.ck-badge, body\.gentle #ps-more \{ animation: none !important; \}/);
  assert.doesNotMatch(part, /\bzoom\b|filter|width:|height:|left:|top:/, 'no layout property or filter is animated');
});

test('flipFrom lays the final box over the first one', () => {
  assert.equal(flipFrom({ x: 0, y: 0, w: 40, h: 40 }, { x: 100, y: 100, w: 200, h: 200 }), 'translate(-180.0px, -180.0px) scale(0.200, 0.200)');
  assert.equal(flipFrom({ x: 10, y: 10, w: 50, h: 50 }, { x: 10, y: 10, w: 50, h: 50 }), 'translate(0.0px, 0.0px) scale(1.000, 1.000)');
  assert.equal(flipFrom(null, { x: 0, y: 0, w: 1, h: 1 }), 'none');
});

/* a page with three touch canvases (EMI's face among them) and one canvas seat */
function fakePage() {
  const mk = (free) => {
    const at = new Set(free ? [SEAT_FREE] : []);
    return { isConnected: true, hasAttribute: (a) => at.has(a), setAttribute: (a) => at.add(a), removeAttribute: (a) => at.delete(a),
      getBoundingClientRect: () => ({ width: 40, height: 30 }), closest: (sel) => (sel.includes('#l-over') ? {} : null), id: '' };
  };
  const face = mk(true), a = mk(false), b = mk(false);
  face.setAttribute(SEAT_OFF);   // held before (the old rule): it must come back
  const canvases = [a, b, face];
  const pulse = { effect: { getTiming: () => ({ iterations: Infinity }), target: { isConnected: true, hasAttribute: (x) => x === SEAT_FREE, closest: () => null, id: 'ps-more' } },
    playState: 'running', paused: 0, pause() { this.paused++; this.playState = 'paused'; }, play() { this.playState = 'running'; } };
  const doc = {
    hidden: false,
    querySelectorAll: (sel) => (sel === 'canvas' ? canvases : sel.startsWith('canvas[') ? canvases.filter((c) => c.hasAttribute(SEAT_FREE) && c.hasAttribute(SEAT_OFF)) : []),
    getAnimations: () => [pulse],
  };
  const win = { setInterval: () => 1, clearInterval() {}, performance: { now: () => 0 } };
  return { doc, win, face, a, b, pulse };
}

test('a seat-free canvas (EMI face) never waits for a seat and does not take one; a seat-free loop is never held', () => {
  const { doc, win, face, a, b, pulse } = fakePage();
  const lb = startLiveBudget({ doc, win, budget: { canvases: 1, anims: 0, videos: 1, seatMs: 1000, turnS: 20 } });
  assert.equal(face.hasAttribute(SEAT_OFF), false, 'the face shows');
  assert.equal([a, b].filter((c) => c.hasAttribute(SEAT_OFF)).length, 1, 'the one seat still goes to one of the others');
  assert.equal(lb.stats.canvases, 1);
  lb.sweep();
  assert.equal(face.hasAttribute(SEAT_OFF), false);
  // anims cap 0 means no limit; with a cap of 1 and nothing else running the pulse is not even counted
  const p2 = fakePage();
  const lb2 = startLiveBudget({ doc: p2.doc, win: p2.win, budget: { canvases: 1, anims: 1, videos: 1, seatMs: 1000, turnS: 20 } });
  assert.equal(p2.pulse.paused, 0);
  assert.equal(lb2.stats.loops, 0, 'the pulse takes no seat');
  void pulse;
  assert.match(src('../ui/unlocks/extras/emi-face.js'), /canvas\.setAttribute\(SEAT_FREE,''\)/);
  assert.match(src('../ui/pile.js'), /more\.setAttribute\('data-seat-free', ''\)/);
  assert.match(src('../ui/cockpit.js'), /<span class="ck-badge" data-seat-free aria-hidden="true"><\/span>/);
});

test('the Bouncing Button copy is drawn smaller on the phone cockpit only, with a 44 px press area', () => {
  assert.ok(PHONE_COPY_SIZE > 0.6 && PHONE_COPY_SIZE < 0.75, 'about two thirds');
  const basics = src('../ui/unlocks/basics.js');
  assert.match(basics, /shrink:\(\)=>\(onCockpit\(ctx\)\?PHONE_COPY_SIZE:1\)/);
  // the press area is ::before: ::after is the stand-in's owned-count badge (ui/phone-caps.js), which it must not cover
  assert.match(basics, /body\.phone-cockpit \[data-stray\]::before \{[^}]*width: max\(100%, 44px\); height: max\(100%, 44px\);/);
  assert.doesNotMatch(basics, /\[data-stray\]::after/);
  assert.match(src('../ui/bouncing-art.js'), /copyScale\(prefs\) \* \(typeof shrink === 'function' \? shrink\(\) \|\| 1 : 1\)/);
});
