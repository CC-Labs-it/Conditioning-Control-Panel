// Lane WORDS (round 2) and WORDSHOT (round 4): the clock cursor, a word's path and its target box (words/cursor.js).
import test from 'node:test';
import assert from 'node:assert/strict';
import { PLAY } from '../core/contract.js';
import { createWordCursor, wordPose, screenSpot, facing, makePose, PATH, SEEK_S, goneAt, meltAt, rayHitsBox, putLive, textHalfWidth } from '../words/cursor.js';
import { pointAt, WORDPLAN } from '../words/plan.js';

const W = [
  { id: 'w0', text: 'RELAX', showAt: 1.0, flyAt: 1.5, cutAt: 4.0, az: 14, el: 5, strong: true, src: 'placed', card: null },
  { id: 'w1', text: 'DEEPER', showAt: 4.0, flyAt: 4.6, cutAt: 7.1, az: -14, el: -3, strong: true, src: 'heard', card: null },
];

test('the cursor says each show and fly once as the clock crosses them', () => {
  const c = createWordCursor();
  const got = [];
  const show = (w) => got.push('show ' + w.id), fly = (w) => got.push('fly ' + w.id);
  c.step(W, 0, show, fly);                    // new list: only learns where the clock is
  for (let t = 0; t <= 8; t += 1 / 60) c.step(W, t, show, fly);
  assert.deepEqual(got, ['show w0', 'fly w0', 'show w1', 'fly w1']);
});

test('nothing is said across a seek, back or forward, nor at the frame a new list arrives', () => {
  const c = createWordCursor();
  const got = [];
  const show = (w) => got.push('show ' + w.id), fly = (w) => got.push('fly ' + w.id);
  c.step(W, 0.9, show, fly);
  c.step(W, 0.95, show, fly);
  assert.equal(c.step(W, 0.95 + SEEK_S + 0.5, show, fly), -1);     // a jump forward over w0: silent
  assert.deepEqual(got, []);
  c.step(W, 3.9, show, fly); c.step(W, 4.05, show, fly);
  assert.deepEqual(got, ['show w1']);
  assert.equal(c.step(W, 1.2, show, fly), -1);                     // back: silent
  c.step(W, 1.6, show, fly);
  assert.deepEqual(got, ['show w1', 'fly w0']);
  const fresh = W.map((w) => ({ ...w }));
  assert.equal(c.step(fresh, 4.7, show, fly), 0);                  // a new list: silent at once
  c.reset(4.7); c.step(fresh, 4.8, show, fly);
  assert.deepEqual(got, ['show w1', 'fly w0']);
});

test('a lone word is printed on the video, drifts out growing, hangs at about two and a half metres, then melts', () => {
  const w = W[1], spot = screenSpot(w), p = makePose();
  assert.equal(wordPose(w, 3.9, spot, p).phase, 'hidden');
  const on = wordPose(w, 4.2, spot, p);
  assert.equal(on.phase, 'show');
  assert.ok(Math.abs(Math.hypot(on.pos.x, on.pos.y, on.pos.z) - PATH.screenDist) < 1e-9);
  assert.ok(on.opacity > 0 && on.opacity < 1);                     // it rises out of the video, never flashes on
  assert.ok(Math.abs(spot.az) <= PATH.screenAz && spot.el >= PATH.screenEl[0] && spot.el <= PATH.screenEl[1]);
  const on2 = { ...on, pos: { ...on.pos } };
  const mid = wordPose(w, (w.flyAt + w.cutAt) / 2, spot, makePose());
  assert.equal(mid.phase, 'fly');
  const dm = Math.hypot(mid.pos.x, mid.pos.y, mid.pos.z);
  assert.ok(dm < PATH.screenDist && dm > PATH.hangDist);
  const at = wordPose(w, w.cutAt, spot, makePose());
  assert.equal(at.phase, 'hang');
  const goal = pointAt(w.az, w.el, PATH.hangDist);
  assert.ok(Math.hypot(at.pos.x - goal.x, at.pos.y - goal.y, at.pos.z - goal.z) < 0.03, 'arrives at its place on cutAt');
  assert.ok(Math.hypot(at.pos.x, at.pos.y, at.pos.z) > 2, 'big and well out of arm\'s reach (the owner: too close before)');
  const late = wordPose(w, meltAt(w) - 0.01, spot, makePose());
  assert.equal(late.phase, 'hang');
  assert.ok(Math.hypot(late.pos.x, late.pos.y, late.pos.z) < Math.hypot(at.pos.x, at.pos.y, at.pos.z), 'still coming a little nearer');
  const melt = wordPose(w, meltAt(w) + PATH.meltS / 2, spot, makePose());
  assert.equal(melt.phase, 'melt');
  assert.ok(melt.opacity > 0.3 && melt.opacity < 0.7);
  assert.equal(wordPose(w, goneAt(w), spot, makePose()).phase, 'gone');
  // the angle it covers grows all the way: on the video, arriving, and hanging
  const ang = (q) => q.h / Math.hypot(q.pos.x, q.pos.y, q.pos.z);
  assert.ok(ang(at) > ang(on2) && ang(late) > ang(at));
});

test('a pose faces the eye: its normal points at the origin, right and up are square to it', () => {
  for (const [x, y, z] of [[0, 0, -1], [0.4, 0.3, -0.5], [-0.3, -0.2, -0.6], [1, 2, -4]]) {
    const p = makePose(); p.pos.x = x; p.pos.y = y; p.pos.z = z; facing(p);
    const L = Math.hypot(x, y, z);
    const dot = (a, b) => a.x * b.x + a.y * b.y + a.z * b.z;
    assert.ok(Math.abs(dot(p.normal, { x: -x / L, y: -y / L, z: -z / L }) - 1) < 1e-9);
    assert.ok(Math.abs(dot(p.right, p.up)) < 1e-9 && Math.abs(dot(p.right, p.normal)) < 1e-9 && Math.abs(dot(p.up, p.normal)) < 1e-9);
    assert.ok(Math.abs(p.right.y) < 1e-12, 'the word stays level');
  }
});

test('the target box is generous: wider and taller than the letters by a share of their height', () => {
  const w = W[0];
  for (const t of [w.showAt + 0.01, (w.flyAt + w.cutAt) / 2, w.cutAt + 1, meltAt(w) + 0.5]) {
    const p = wordPose(w, t, null, makePose());
    const pad = PATH.pad + PATH.padK * p.h;
    assert.ok(Math.abs(p.hw - (textHalfWidth(w.text, p.h) + pad)) < 1e-12);
    assert.ok(Math.abs(p.hh - (p.h * 0.5 + pad)) < 1e-12);
    assert.ok(pad >= 0.03 && p.hh > p.h * 0.7, 'more than the letters at ' + t);
  }
});

test('a ray hits a box through its middle and inside its edges, misses beside it, and a cone widens the edges with distance', () => {
  const p = wordPose(W[0], W[0].cutAt, null, makePose());
  const O = { x: 0, y: 0, z: 0 };
  const L = Math.hypot(p.pos.x, p.pos.y, p.pos.z);
  const mid = { x: p.pos.x / L, y: p.pos.y / L, z: p.pos.z / L };
  assert.ok(rayHitsBox(O, mid, p) > 0);
  // just past the right edge: a miss, then a hit with the cone
  const e = { x: p.pos.x + p.right.x * (p.hw + 0.05), y: p.pos.y + p.right.y * (p.hw + 0.05), z: p.pos.z + p.right.z * (p.hw + 0.05) };
  const el = Math.hypot(e.x, e.y, e.z);
  const edge = { x: e.x / el, y: e.y / el, z: e.z / el };
  assert.equal(rayHitsBox(O, edge, p), -1);
  assert.ok(rayHitsBox(O, edge, p, PLAY.aimConeDeg) > 0);
  assert.equal(rayHitsBox(O, { x: -mid.x, y: -mid.y, z: -mid.z }, p, 10), -1, 'never behind the eye');
  // putLive writes the contract's entry
  const live = { n: 0, list: [{ id: '', pos: { x: 0, y: 0, z: 0 }, right: { x: 0, y: 0, z: 0 }, up: { x: 0, y: 0, z: 0 }, hw: 0, hh: 0 }] };
  assert.equal(putLive(live, 0, 'w0', p), 1);
  assert.equal(putLive(live, 1, 'w1', p), 1, 'a full list refuses quietly');
  assert.deepEqual(live.list[0].pos, p.pos); assert.equal(live.list[0].hw, p.hw); assert.equal(live.list[0].id, 'w0');
});

test('a long word is drawn smaller so it fits where it hangs', () => {
  const long = { id: 'w9', text: 'DROP FOR COCK', showAt: 0, flyAt: 0.5, cutAt: 3, az: 14, el: 5 };
  const p = wordPose(long, 3, screenSpot(long), makePose());
  assert.ok(p.hw <= PATH.maxHalfW + PATH.pad + PATH.padK * p.h + 1e-9, 'half width ' + p.hw);
  const short = wordPose(W[0], W[0].cutAt, screenSpot(W[0]), makePose());
  assert.ok(Math.abs(short.h - PATH.hHang) < 1e-9);
  assert.equal(PATH.liftS, PLAY.leadS);
  assert.equal(PATH.hangS, WORDPLAN.hangS);
});
