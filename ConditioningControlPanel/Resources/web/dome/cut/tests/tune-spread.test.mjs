// node --test dome/cut/tests/tune-spread.test.mjs   lane TUNE (round 6): the owner's "spown bubbles and images not
// always on the same spot using the whole video". The places of bubbles and lone cards are an even, seeded spread over
// the video's whole face as the seat sees it: the four quarters about evenly, no two in a row near each other, the same
// seed the same places, a hand level's aim left alone, and the committed level's plan remade with every time kept.
// Pure, no browser.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { PLAY, makeGrid } from '../core/contract.js';
import { makePlan, spreadPlace, spreadBox, FACE_DEFAULT, FACE_LIMIT, SPREAD, inPlanLimit, seedOf } from '../sync/plan.js';
import { faceDeg, playFaceDeg } from '../sync/heart.js';
import { checkLevel } from '../sync/level.js';
import { cleanEntry, ownTarget, OWN_SPREAD_SEED } from '../play/rules.js';
import { placeInward, spreadSeedOf } from '../sync/deal.js';

const level = JSON.parse(readFileSync(new URL('../levels/113466.json', import.meta.url), 'utf8'));
const NEAR_DEG = 8;   // "close together": two targets in a row are never this near, as the seat sees them

/** How a list of places falls into the four quarters of a face's spread box: [left low, right low, left high, right high]. */
function quarters(list, face = FACE_DEFAULT) {
  const box = spreadBox(face), mid = (box.lo + box.hi) / 2;
  const q = [0, 0, 0, 0];
  for (const p of list) q[(p.az > 0 ? 1 : 0) + (p.el > mid ? 2 : 0)]++;
  return q;
}
const nearest = (list) => { let d = Infinity; for (let i = 1; i < list.length; i++) d = Math.min(d, Math.hypot(list[i].az - list[i - 1].az, list[i].el - list[i - 1].el)); return d; };

test('the spread box is the whole video face, inside its rim and above the floor', () => {
  const box = spreadBox(FACE_DEFAULT);
  // round 10 (lane LEVELS): the rim given up is the inset or SPREAD.inward of the half span, whichever is more
  const mAz = Math.max(SPREAD.insetAz, SPREAD.inward * FACE_DEFAULT.halfAz), mEl = Math.max(SPREAD.insetEl, SPREAD.inward * FACE_DEFAULT.halfEl);
  assert.ok(Math.abs(box.az - (FACE_DEFAULT.halfAz - mAz)) < 1e-9, 'full width less the rim');
  assert.ok(Math.abs(box.hi - (FACE_DEFAULT.hi - mEl)) < 1e-9, 'up to the top less the rim');
  assert.equal(box.lo, Math.max(SPREAD.floorEl, FACE_DEFAULT.lo + mEl), 'down to the rim or where the floor allows');
  assert.ok(box.hi - box.lo > 40 && box.az > 11, JSON.stringify(box));
  // a landscape face is wider and keeps the floor's limit too (pass 27: the play field, the size the picture had before LANDSCAPE_SHRINK)
  const land = spreadBox(playFaceDeg(16 / 9, 'far'));
  assert.ok(land.az > 30 && land.az <= FACE_LIMIT.azDeg && land.lo >= SPREAD.floorEl);
});

test('over many targets the four quarters fill evenly, no corner favoured, and two in a row are never near', () => {
  for (const seed of [1, 0x0c07, seedOf('spread:113466'), 987654321]) {
    const list = [];
    for (let i = 0; i < 400; i++) list.push({ ...spreadPlace(i, seed) });
    const q = quarters(list);
    for (const n of q) assert.ok(n >= 85 && n <= 115, 'quarters ' + q.join(' '));
    assert.ok(nearest(list) > 15, 'nearest two in a row ' + nearest(list).toFixed(1));
    const box = spreadBox();
    for (const p of list) assert.ok(Math.abs(p.az) <= box.az + 1e-9 && p.el >= box.lo - 1e-9 && p.el <= box.hi + 1e-9 && inPlanLimit(p.az, p.el));
    // its reach: the spread touches every side of the box, so the targets come out of the whole picture
    const azs = list.map((p) => p.az), els = list.map((p) => p.el);
    assert.ok(Math.min(...azs) < -0.9 * box.az && Math.max(...azs) > 0.9 * box.az);
    assert.ok(Math.min(...els) < box.lo + 0.1 * (box.hi - box.lo) && Math.max(...els) > box.hi - 0.1 * (box.hi - box.lo));
  }
});

test('the same seed gives the same places, another seed others', () => {
  const a = [], b = [], c = [];
  for (let i = 0; i < 50; i++) { a.push({ ...spreadPlace(i, 42) }); b.push({ ...spreadPlace(i, 42) }); c.push({ ...spreadPlace(i, 43) }); }
  assert.deepEqual(a, b);
  assert.notDeepEqual(a, c);
  const grid = makeGrid({ bpm: 120, offset: 0, sections: [{ t: 0, kind: 'drop', energy: 1 }] });
  assert.deepEqual(makePlan({ grid, duration: 90, id: 'same' }), makePlan({ grid, duration: 90, id: 'same' }));
});

test('the committed level is remade: its places spread over the face, its times and kinds as they were', () => {
  assert.equal(checkLevel(level).ok, true, checkLevel(level).why);
  // round 10 (lane LEVELS): the file keeps round 6's places; the sync lane places it inward when it deals it
  const before = level.plan.map((e) => [e.az, e.el]);
  const P = placeInward(level.plan, FACE_DEFAULT, spreadSeedOf(level));
  assert.equal(P.length, 50);
  assert.ok(P.every((e, i) => e !== level.plan[i] && e.at === level.plan[i].at && e.popAt === level.plan[i].popAt && e.kind === level.plan[i].kind && e.type === level.plan[i].type), 'only the places move');
  assert.deepEqual(level.plan.map((e) => [e.az, e.el]), before, 'the file\'s own entries are never written');
  const q = quarters(P);
  for (const n of q) assert.ok(n >= 8 && n <= 17, 'quarters ' + q.join(' '));
  assert.ok(nearest(P) > NEAR_DEG, 'nearest two in a row ' + nearest(P).toFixed(1));
  const seed = seedOf('spread:' + level.id);
  P.forEach((e, i) => { const s = spreadPlace(i, seed); assert.equal(e.az, Math.round(s.az * 10) / 10); assert.equal(e.el, Math.round(s.el * 10) / 10); });
  // the times and the kinds the round 4 plan had (read from the level before this round: first and last, and a count)
  assert.deepEqual([P[0].type, P[0].at, P[0].popAt, P[0].cards[0].cutAt], ['card', 5.488, 5.908, 9.189]);
  assert.deepEqual([P[1].type, P[1].kind, P[1].at, P[1].popAt], ['bubble', 'glitch', 9.2385, 9.6585]);
  assert.deepEqual([P[49].kind, P[49].popAt], ['spiral', 120.2309]);
  assert.equal(P.filter((e) => e.type === 'card').length, 23);
});

test('a hand level\'s aim always wins and is left alone; a plan\'s own place is held on the face', () => {
  const aimed = cleanEntry({ type: 'bubble', kind: 'spiral', popAt: 10, az: 30, el: 40, aim: { az: -12.5, el: 7.25 } });
  assert.equal(aimed.az, -12.5); assert.equal(aimed.el, 7.25); assert.equal(aimed.aimed, true);
  const own = cleanEntry({ type: 'card', popAt: 10, az: 12, el: 38 });
  assert.equal(own.az, 12); assert.equal(own.el, 38, 'high on the video, above the old seated window');
  assert.equal(own.aimed, false);
  assert.ok(38 > PLAY.spawnElDeg[1]);
});

test('the play lane\'s own plan (no level) spreads the same way over the face it is given', () => {
  const grid = makeGrid({ bpm: 120 });
  const list = [];
  for (let B = 8; B < 8 + 4 * 200; B += 4) list.push(ownTarget(grid, B));
  const q = quarters(list);
  for (const n of q) assert.ok(n >= 38 && n <= 62, 'quarters ' + q.join(' '));
  assert.ok(nearest(list) > NEAR_DEG);
  const s = spreadPlace(2, OWN_SPREAD_SEED);   // beat 8 is the own plan's target number 2
  assert.deepEqual([list[0].az, list[0].el], [s.az, s.el]);
  const land = faceDeg(16 / 9, 'far');
  const wide = ownTarget(grid, 8 + 4 * 7, land);
  assert.ok(Math.abs(wide.az) <= spreadBox(land).az);
});
