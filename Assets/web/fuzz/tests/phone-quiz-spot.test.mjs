// Feedback round 1, item 10 (owner on the phone beta: "lets have the popup question window be movable and also remember
// where it was when it comes back up again"). EMI's quiz card moves by its frame with the glass drag; the spot is kept
// with the run (phoneLayouts 'cockpit:quiz', { seed, x, y }), clamped on screen when it comes back, and a spot that
// would sit over the main button falls back to the default; a drop over the button goes the shortest way off it.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { QUIZ_SPOT_KEY, quizSpotFor, quizClamp, quizBack, quizDrop, DRIFT_GAP } from '../ui/cockpit-rules.js';
import '../ui/cockpit.js';   // parses: the module the drag lives in
import '../ui/pile.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');
const view = { W: 390, top: 11, bottom: 760, btn: { x: 110, y: 470, w: 170, h: 200 } };

test('the saved spot belongs to its run and is two numbers', () => {
  assert.equal(QUIZ_SPOT_KEY, 'cockpit:quiz');
  assert.deepEqual(quizSpotFor({ seed: 7, x: 20, y: 140 }, 7), { x: 20, y: 140 });
  assert.equal(quizSpotFor({ seed: 7, x: 20, y: 140 }, 8), null, 'another run\'s spot is not this run\'s');
  assert.deepEqual(quizSpotFor({ x: '20', y: 140 }, 8), { x: 20, y: 140 }, 'no seed saved: taken');
  assert.equal(quizSpotFor({ seed: 7, x: 'a', y: 1 }, 7), null);
  assert.equal(quizSpotFor(null, 7), null);
  assert.equal(quizSpotFor('x', 7), null);
});

test('the card stays whole on screen', () => {
  assert.deepEqual(quizClamp({ x: -40, y: 300, w: 200, h: 150 }, view), { x: 0, y: 300, w: 200, h: 150 });
  assert.deepEqual(quizClamp({ x: 300, y: 300, w: 200, h: 150 }, view), { x: 190, y: 300, w: 200, h: 150 });
  assert.deepEqual(quizClamp({ x: 50, y: -30, w: 200, h: 150 }, view), { x: 50, y: 11, w: 200, h: 150 });
  assert.deepEqual(quizClamp({ x: 50, y: 700, w: 200, h: 150 }, view), { x: 50, y: 610, w: 200, h: 150 });
});

test('coming back: clamped on screen, the default when it would sit over the main button', () => {
  assert.deepEqual(quizBack({ x: 20, y: 120, w: 200, h: 150 }, view), { x: 20, y: 120 }, 'where it was left');
  assert.deepEqual(quizBack({ x: 300, y: 120, w: 200, h: 150 }, { ...view, W: 360 }), { x: 160, y: 120 }, 'a narrower screen: pulled in');
  assert.equal(quizBack({ x: 20, y: 400, w: 200, h: 150 }, view), null, 'over the button: the default spot');
  assert.equal(quizBack({ x: 20, y: 120, w: 200, h: 150 }, { ...view, btn: { x: 0, y: 200, w: 390, h: 300 } }), null, 'the button grew under it');
});

test('a drop over the main button goes the shortest way off it; elsewhere it lands where it was let go', () => {
  assert.deepEqual(quizDrop({ x: 30, y: 200, w: 200, h: 150 }, view), { x: 30, y: 200 });
  const off = quizDrop({ x: 40, y: 400, w: 200, h: 150 }, view);
  assert.deepEqual(off, { x: 40, y: view.btn.y - DRIFT_GAP - 150 }, 'up and off, the shortest way that fits');
  const box = { ...off, w: 200, h: 150 }, b = view.btn;
  assert.ok(!(box.x < b.x + b.w && b.x < box.x + box.w && box.y < b.y + b.h && b.y < box.y + box.h), 'clear of the button');
  const flung = quizDrop({ x: 500, y: 900, w: 200, h: 150 }, view);
  assert.ok(flung.x >= 0 && flung.x + 200 <= view.W && flung.y >= view.top && flung.y + 150 <= view.bottom, 'flung off screen: whole on it');
});

test('the cockpit wires it: the pile hands the card over, the quiz drags by its frame, the spot is saved with the run', () => {
  assert.match(src('../ui/pile.js'), /const p = fit \? fit\(w, h, el, opening\) : placeIn\(rect, w, h\);/);   // lane P: opening (the quiz room)
  const app = src('../ui/app.js');
  assert.match(app, /fit: \(w, h, el, opening\) => cockpit\.popupPlace\(w, h, el, opening\),/);
  assert.match(app, /quizStore: \{ read: \(\) => layouts\.get\(QUIZ_SPOT_KEY\), write\(v\) \{ layouts\.set\(QUIZ_SPOT_KEY, v\); engine\?\.save\(\); \}, seed: \(\) => engine\?\.run\?\.seed \?\? null \}/);
  const ck = src('../ui/cockpit.js');
  assert.match(ck, /popupPlace: \(w, h, el = null, opening = null\) => \{/);
  assert.match(ck, /const p = quizAt\(el, w, h, cardPlace\(w, h\), opening\);/);
  assert.match(ck, /const QUIZ_SEL = '\.xq-dock';/, 'the quiz only: ads and story cards keep their spots');
  assert.match(ck, /card\.classList\.contains\('locked'\) \|\| !canMoveFrom\(ev\.target, card\)\) return;/, 'never from its answers, never under the layout lock');
  assert.match(ck, /if \(glassGesture\(\{ travel: Math\.hypot\(dx, dy\) \}\) !== 'drag'\) return;/, 'item 12\'s rule: past the slop, no hold');
  assert.match(ck, /const to = quizDrop\(/);
  assert.match(ck, /safe\(\(\) => quizStore\?\.write\?\.\(\{ seed: quizSeed \?\? null, x, y \}\)\);/);
  assert.match(src('../ui/unlocks/extras/quiz.js'), /zone\.dataset\.dockInteractive = '';/, 'the answers are not the frame');
});
