// node --test dome/cut/tests/play-rules.test.mjs   the PLAY lane's pure rules (round 4, lane SHOOT: the shooter): the
// score and its PERFECT, the ripening on the kick, the aim (a generous cone, wider far out, the nearest thing on the aim
// wins, a target in its first frame still counts), the floating text, the ghost's choices, the flight and the edge,
// and the juice numbers. No three.js, no DOM.
import test from 'node:test';
import assert from 'node:assert/strict';
import { PLAY, ONBEAT_S, makeGrid, beatAt } from '../core/contract.js';
import {
  SCORE, pointsFor, bookHit, comboEased, COMBO, ripen, RIPEN, bubbleEnd, leaveFade, pointAt, bubbleDist, strikeDist, edgeOf, cleanEntry,
  BUBBLE_KINDS, ownTarget, firstOwnBeat, travelEnd, CARD_TRAVEL, cardPath, growAt, edgeLook, EDGE, EDGE_S, aimCone, aimR, aimBall, aimBox,
  betterAim, AIM, floatLook, FLOAT, farK, ghostShot, GHOST, pitchFor, PITCH_STEPS, soundDelay, hapticsFor, shakeAmp, shakeAt, SHAKE, sparkCount,
  APPROACH, approachEnd, powerAt, approachR, approachAt, powerShape, POWER, FLASH, flashArrive,
  FAR, farStart, approachShare, flashFlight, flashOut,
} from '../play/rules.js';
import { TARGET } from '../play/targetLook.js';
import { SCREENS } from '../sync/heart.js';
import { FACE_LIMIT } from '../sync/plan.js';

const DEG = Math.PI / 180;
const fresh = () => ({ score: 0, combo: 0, best: 0, pops: 0, cuts: 0, misses: 0, words: 0 });
const unit = (v) => { const L = Math.hypot(v.x, v.y, v.z); return { x: v.x / L, y: v.y / L, z: v.z / L }; };
/** A unit direction exactly `deg` degrees off the line from o to p (turned about an axis square to it). */
function offBy(o, p, deg) {
  const d = unit({ x: p.x - o.x, y: p.y - o.y, z: p.z - o.z });
  const k = unit({ x: -d.z, y: 0, z: d.x });   // d x up, square to d
  const a = deg * DEG, c = Math.cos(a), s = Math.sin(a);
  // Rodrigues, with k square to d: d c + (k x d) s
  return { x: d.x * c + (k.y * d.z - k.z * d.y) * s, y: d.y * c + (k.z * d.x - k.x * d.z) * s, z: d.z * c + (k.x * d.y - k.y * d.x) * s };
}

test('every hit scores, a hit on the beat pays double, the streak adds, and nothing else changes the score', () => {
  const s = fresh();
  assert.equal(bookHit(s, 'pop', true), SCORE.bubble * 2 + SCORE.comboStep);
  assert.equal(bookHit(s, 'cut', false), SCORE.card + SCORE.comboStep * 2);
  assert.equal(bookHit(s, 'word', true), SCORE.word * 2 + SCORE.comboStep * 3);
  assert.deepEqual([s.pops, s.cuts, s.words, s.combo, s.best], [1, 1, 1, 3, 3]);
  const before = { ...s };
  assert.equal(bookHit(s, 'miss', true), 0);
  assert.equal(bookHit(s, 'shot', true), 0);
  assert.deepEqual(s, before, 'a miss or an empty shot changes nothing');
  assert.equal(pointsFor('cut', true, 999), SCORE.card * 2 + SCORE.comboStep * SCORE.comboCap, 'the streak bonus is capped');
});

test('the streak only eases down with time, one step at a time, never at once', () => {
  assert.equal(comboEased(10, COMBO.holdS - 0.01), 10);
  assert.equal(comboEased(10, COMBO.holdS + 0.01), 9);
  assert.equal(comboEased(10, COMBO.holdS + COMBO.stepS * 3 + 0.01), 6);
  assert.equal(comboEased(2, 999), 0);
});

test('a target ripens on its kick: it swells in from nothing over the lead and is fullest, ring closed, exactly on the kick', () => {
  const at = 10 - PLAY.leadS, popAt = 10;
  const first = ripen(at, at, popAt);
  assert.ok(first.scale <= RIPEN.start + 1e-9 && first.scale > 0, 'from nearly nothing: ' + first.scale);
  assert.ok(first.ring > 2, 'the ring starts wide');
  let last = 0;
  for (let t = at; t <= popAt + 1e-9; t += 0.01) { const r = ripen(t, at, popAt); assert.ok(r.scale >= last - 1e-9, 'it only grows'); last = r.scale; }
  const on = ripen(popAt, at, popAt);
  assert.ok(on.scale >= 1 && Math.abs(on.ring - 1) < 1e-9 && on.ripe === 1, 'full, the ring on its edge, on the kick');
  assert.ok(on.ringA > 0.85, 'and the ring at its brightest');
  const later = ripen(popAt + 1, at, popAt);
  assert.ok(Math.abs(later.scale - 1) < 1e-9 && later.ringA === 0, 'after its moment it lives on at full size, the ring gone');
});

test('a bubble floats PLAY.bubbleLifeBeats after its kick and fades over its last moment', () => {
  const end = bubbleEnd(5, 0.5);
  assert.equal(end, 5 + PLAY.bubbleLifeBeats * 0.5);
  assert.equal(leaveFade(end - 2, end), 1);
  assert.ok(leaveFade(end - 0.3, end) > 0 && leaveFade(end - 0.3, end) < 1);
  assert.equal(leaveFade(end, end), 0);
});

test('the aim: a ball is hit inside it, a near miss inside the cone, never outside it, and the cone widens far out', () => {
  assert.equal(aimCone(0.5), PLAY.aimConeDeg);
  assert.ok(aimCone(4.5) > PLAY.aimConeDeg + 1.5, 'far: ' + aimCone(4.5));
  for (let d = 0.5; d < 6; d += 0.5) assert.ok(aimCone(d + 0.5) >= aimCone(d) - 1e-9);
  const o = { x: 0.17, y: -0.3, z: -0.28 };
  for (const dist of [0.8, 2.5, 4.4]) {
    const c = pointAt(10, 8, dist), R = 0.3;
    const inside = aimBall(o, offBy(o, c, 0), c, R);
    assert.ok(inside && inside.gap === 0, 'straight at it');
    const L = Math.hypot(c.x - o.x, c.y - o.y, c.z - o.z);
    const edge = Math.asin(R / L) / DEG;
    const near = aimBall(o, offBy(o, c, edge + aimCone(L) - 0.3), c, R);
    assert.ok(near && near.gap > 0, dist + ' m: a near miss inside the cone hits');
    assert.equal(aimBall(o, offBy(o, c, edge + aimCone(L) + 0.3), c, R), null, dist + ' m: outside the cone misses');
    const hp = near.point;
    assert.ok(Math.abs(Math.hypot(hp.x - c.x, hp.y - c.y, hp.z - c.z) - R) < 1e-6, 'the hit point lies on the target');
  }
  assert.equal(aimBall(o, { x: 0, y: 0, z: 1 }, pointAt(0, 0, 4), 0.3), null, 'behind the hand: nothing');
});

test('THE RULE in the aim: a target swelling in from nothing in its first frame counts as at least AIM.minR', () => {
  const c = pointAt(-12, 10, 4.2);
  const first = ripen(0, 0, PLAY.leadS);
  const drawn = 0.32 * first.scale;
  assert.ok(drawn < AIM.minR, 'drawn tiny: ' + drawn);
  const o = { x: 0, y: 0, z: 0 };
  const L = Math.hypot(c.x, c.y, c.z);
  const off = Math.asin(AIM.minR / L) / DEG + aimCone(L) * 0.5;
  assert.ok(aimBall(o, offBy(o, c, off), c, aimR(drawn)), 'still a target');
});

test('the aim on a card or a word: inside its box, a near miss in the cone, edge on as a ball, the point held on it', () => {
  const c = pointAt(0, 0, 3);
  const r = { x: 1, y: 0, z: 0 }, u = { x: 0, y: 1, z: 0 };
  const o = { x: 0, y: 0, z: 0 };
  const hw = 0.15, hh = 0.2;
  const hit = aimBox(o, unit({ x: 0.1, y: -0.1, z: -3 }), c, r, u, hw, hh);
  assert.ok(hit && hit.gap === 0 && Math.abs(hit.s - Math.hypot(0.1, 0.1, 3)) < 1e-6);
  // (offBy turns a straight-ahead line up or down: the card's height is the side it misses by)
  const besideDeg = Math.atan2(hh, 3) / DEG + aimCone(3) - 0.2;
  const near = aimBox(o, offBy(o, c, besideDeg), c, r, u, hw, hh);
  assert.ok(near && near.gap > 0, 'beside it, inside the cone');
  assert.ok(Math.abs(near.point.y) <= hh + 1e-9, 'the point is held on the card');
  assert.equal(aimBox(o, offBy(o, c, besideDeg + 0.6), c, r, u, hw, hh), null);
  // seen edge on (its face turned away from the shot): it counts as a ball of its half diagonal
  const side = aimBox({ x: -2, y: 0, z: -3 }, { x: 1, y: 0, z: 0 }, c, { x: 0, y: 0, z: 1 }, u, hw, hh);
  assert.ok(side && side.gap === 0);
});

test('the nearest target on the aim wins: a real entry beats every near miss, the nearer entry beats the farther', () => {
  const near = { s: 1, gap: 0 }, farHit = { s: 4, gap: 0 }, close = { s: 0.5, gap: 0.8 }, wide = { s: 0.5, gap: 2 };
  assert.ok(betterAim(near, farHit) && !betterAim(farHit, near));
  assert.ok(betterAim(farHit, close), 'a real entry beats a near miss, however near');
  assert.ok(betterAim(close, wide));
  assert.ok(betterAim(close, null) && !betterAim(null, close));
});

test('PERFECT: the floating text rises a little and is gone within about half a second', () => {
  assert.ok(FLOAT.lifeS <= 0.6);
  const a0 = floatLook(0), a1 = floatLook(0.1), a2 = floatLook(FLOAT.lifeS - 0.01), done = floatLook(FLOAT.lifeS);
  assert.ok(a0.alpha === 0 && a1.alpha === 1 && a2.alpha < 0.05 && done.done);
  assert.ok(a2.rise > a1.rise && a2.rise <= 1);
  assert.ok(farK(4) > 5 && farK(0.3) === 1, 'it reads as big far out as near');
});

test('the ghost: mostly on the kick, one in ten in the first frame, some off the beat, later and late, one in ten in the last moment, one in five left', () => {
  const grid = makeGrid({ bpm: 120 });
  const why = {};
  let none = 0;
  for (let n = 0; n < 100; n++) {
    const at = 10, popAt = 10 + PLAY.leadS, end = popAt + 4;
    const g = ghostShot(n, at, popAt, end, grid);
    if (!g) { none++; continue; }
    why[g.why] = (why[g.why] || 0) + 1;
    assert.ok(g.at >= at && g.at < end, 'inside its life');
    if (g.why === 'first') assert.equal(g.at, at);
    if (g.why === 'beat') assert.equal(g.at, popAt);
    if (g.why === 'off') assert.ok(Math.abs(beatAt(grid, g.at).err) > ONBEAT_S, 'off the beat');
    if (g.why === 'later') assert.ok(g.at > popAt && Math.abs(beatAt(grid, g.at).err) < 1e-9, 'a later beat');
    if (g.why === 'late') assert.ok(g.at >= popAt + 5 * 0.5 && Math.abs(beatAt(grid, g.at).err) < 1e-9, 'late on its way, on a beat');
    if (g.why === 'last') assert.ok(end - g.at < 0.05);
  }
  assert.equal(none, 20);
  assert.ok(why.beat >= 30 && why.first >= 10 && why.off >= 10 && why.later >= 10 && why.late >= 10 && why.last >= 10, JSON.stringify(why));
  assert.equal(GHOST.every, 10);
});

test('a plan entry is made safe: its type, its kind, its lead, and a flash bubble\'s three cards', () => {
  const card = cleanEntry({ type: 'card', popAt: 5, az: 99, el: -50 });
  assert.equal(card.type, 'card');
  assert.equal(card.kind, null);
  assert.equal(card.at, 5 - PLAY.leadS);
  // round 6: a plan's own place is held on the video's face (FACE_LIMIT), a hand level's aim in the seated window
  assert.ok(Math.abs(card.az) <= FACE_LIMIT.azDeg && card.el >= FACE_LIMIT.elDeg[0]);
  const aimed = cleanEntry({ type: 'card', popAt: 5, az: 0, el: 0, aim: { az: 99, el: -50 } });
  assert.ok(Math.abs(aimed.az) <= PLAY.spawnAzDeg && aimed.el >= PLAY.spawnElDeg[0] && aimed.aimed);
  for (const k of BUBBLE_KINDS) assert.equal(cleanEntry({ kind: k, at: 4.5, popAt: 5, az: 0, el: 0 }).kind, k);
  assert.equal(cleanEntry({ popAt: 5, az: 0, el: 0 }).kind, 'subliminal');
  const flash = cleanEntry({ kind: 'flash', at: 4.5, popAt: 5, az: 10, el: 5 });
  assert.equal(flash.cards.length, PLAY.flashCards);
  for (const c of flash.cards) { assert.ok(c.flyS >= PLAY.flightS); assert.ok(Math.abs(c.az) <= PLAY.strikeAzDeg); }
  assert.equal(cleanEntry({ kind: 'spiral', popAt: 5 }).cards.length, 0, 'only a flash throws cards');
  assert.equal(cleanEntry({ popAt: 'x' }), null);
});

test('the lane\'s own plan: a target every 4 beats on a beat, cards and bubbles by turns, every kind comes round', () => {
  const grid = makeGrid({ bpm: 100 });
  let B = firstOwnBeat(grid, 0);
  const kinds = new Set(), types = [];
  for (let i = 0; i < 12; i++) {
    const e = ownTarget(grid, B);
    assert.ok(Math.abs(beatAt(grid, e.popAt).err) < 1e-9);
    assert.ok(Math.abs(e.popAt - e.at - PLAY.leadS) < 1e-9);
    types.push(e.type); if (e.kind) kinds.add(e.kind);
    B = e.next;
  }
  assert.deepEqual(types.slice(0, 4), ['card', 'bubble', 'card', 'bubble']);
  assert.deepEqual([...kinds].sort(), BUBBLE_KINDS.slice().sort());
});

test('a lone card floats from its kick to the edge in CARD_TRAVEL beats, growing, then waits and dissolves softly', () => {
  const grid = makeGrid({ bpm: 120 });
  const t1 = travelEnd(grid, 4);
  assert.ok(t1 >= 4 + CARD_TRAVEL.leastS - 1e-9 && Math.abs(beatAt(grid, t1).err) < 1e-9, 'on a beat, never too fast: ' + t1);
  const e = edgeOf(10, 8);
  const from = pointAt(10, 8, bubbleDist(10, 8)), to = pointAt(e.az, e.el, strikeDist(e.el));
  const out = {};
  let lastD = Infinity, lastS = 0;
  for (let t = 4; t <= t1; t += 0.05) {
    cardPath(out, from, to, 4, t1, t, 0.2, false);
    const d = Math.hypot(out.x, out.y, out.z);
    assert.ok(d <= lastD + 0.03, 'it comes toward the player'); lastD = d;
    assert.ok(out.scale >= lastS - 1e-9, 'growing'); lastS = out.scale;
  }
  assert.ok(Math.abs(lastS - growAt(1)) < 0.02 && lastD < 1);
  assert.ok(edgeLook(0).fade === 1 && edgeLook(EDGE.waitS + EDGE.goS * 0.5).fade < 1 && edgeLook(EDGE_S).done);
  for (let a = 0; a < EDGE_S; a += 0.02) assert.ok(edgeLook(a).glow <= 0.7, 'never a white flash');
});

test('the juice numbers: the pitch climbs with the streak, the shot has its own short kick, the shake is none at low motion', () => {
  assert.equal(pitchFor(0), 1);
  assert.equal(pitchFor(999), PITCH_STEPS[PITCH_STEPS.length - 1]);
  assert.equal(soundDelay(-0.05, true), 0.05);
  assert.equal(soundDelay(0.05, true), 0);
  const shot = hapticsFor('shot', false);
  assert.equal(shot.length, 1);
  assert.ok(shot[0].intensity < hapticsFor('cut', false)[0].intensity, 'the shot is lighter than a hit');
  assert.equal(hapticsFor('cut', true).length, 2, 'an echo on the beat');
  assert.deepEqual(hapticsFor('cut', true, 'off'), []);
  assert.equal(shakeAmp('cut', true, 'soft', true), 0);
  assert.ok(shakeAmp('cut', true) > shakeAmp('cut', false));
  assert.ok(shakeAmp('cut', true, 'strong') <= SHAKE.maxM * 1.8);
  assert.equal(shakeAt(0), 0); assert.equal(shakeAt(SHAKE.lifeS), 0);
  assert.ok(sparkCount('cut', true, 5) > sparkCount('cut', false, 5));
});

// ---------------------------------------------------------------- round 5: the approach and its power
test('round 5: a bubble reaches the edge PLAY.approachBeats beats after its kick, on a beat, also when the kick sits off the grid', () => {
  const grid = makeGrid({ bpm: 120 });
  const beat = 0.5;
  assert.ok(Math.abs(approachEnd(grid, 10) - (10 + PLAY.approachBeats * beat)) < 1e-9);
  // a hand-made kick 80 ms late: the edge is still on the beat that many beats after the nearest one
  assert.ok(Math.abs(approachEnd(grid, 10.08) - (10 + PLAY.approachBeats * beat)) < 1e-9);
  assert.ok(Math.abs(beatAt(grid, approachEnd(grid, 7.37)).err) < 1e-9, 'on a beat');
  // a listed grid that ends: that many beat lengths on
  const short = makeGrid({ bpm: 120, beats: [0, 0.5, 1, 1.5] });
  assert.ok(Math.abs(approachEnd(short, 1) - (1 + PLAY.approachBeats * 0.5)) < 1e-9);
  assert.ok(approachEnd(null, 3) > 3);
});

test('round 5: POWER is the share of the way, 0 as it appears and 1 at the edge, and rises with lateness', () => {
  assert.equal(powerAt(5, 5, 9), 0);
  assert.equal(powerAt(9, 5, 9), 1);
  assert.equal(powerAt(12, 5, 9), 1);
  let last = -1;
  for (let t = 5; t <= 9; t += 0.25) { const p = powerAt(t, 5, 9); assert.ok(p > last); last = p; }
});

test('round 5: the bubble comes straight at the player to the cards\' edge, shrinking in body and growing to the eye', () => {
  const from = pointAt(30, 20, bubbleDist(30, 20));
  const to0 = edgeOf(30, 20);
  const to = pointAt(to0.az, to0.el, strikeDist(to0.el));
  const r0 = 0.4;
  let lastD = Infinity, lastA = 0;
  for (let e = 0; e <= 1.0001; e += 0.05) {
    const q = approachAt({ x: 0, y: 0, z: 0 }, from, to, e, 0);
    const d = Math.hypot(q.x, q.y, q.z), r = approachR(r0, e);
    const ang = Math.asin(Math.min(1, r / d)) / DEG;
    assert.ok(d < lastD, 'nearer every step');
    assert.ok(ang > lastA, 'bigger to the eye every step');
    lastD = d; lastA = ang;
  }
  assert.ok(Math.abs(lastD - Math.hypot(to.x, to.y, to.z)) < 1e-6, 'it ends at the edge the cards use');
  assert.ok(lastD >= PLAY.strikeDist[0] - 1e-6 && lastD <= PLAY.strikeDist[1] + 1e-6);
  assert.equal(approachR(r0, 1), APPROACH.edgeR);
  assert.ok(lastA < 25, 'at the edge it does not fill the view: ' + lastA.toFixed(1) + ' degrees');
  // the float fades as it nears
  const bobFar = approachAt({ x: 0, y: 0, z: 0 }, from, to, 0, 1).y - from.y;
  const bobNear = approachAt({ x: 0, y: 0, z: 0 }, from, to, 1, 1).y - to.y;
  assert.ok(Math.abs(bobNear) < Math.abs(bobFar));
});

test('round 5: power costs: the effect is stronger and longer the later, never under PLAY.powerFloor of its full self', () => {
  const lo = powerShape(0), hi = powerShape(1), mid = powerShape(0.5);
  assert.equal(lo.strength, PLAY.powerFloor);
  assert.equal(hi.strength, 1, 'at the edge: today\'s strength');
  assert.ok(Math.abs(hi.length - POWER.fullLen) < 1e-9 && POWER.fullLen >= 1 && POWER.fullLen <= 1.3, 'today\'s length or a little more');
  assert.ok(Math.abs(lo.length / hi.length - PLAY.powerFloor) < 1e-9, 'never under the floor of its full self');
  assert.ok(lo.strength < mid.strength && mid.strength < hi.strength && lo.length < mid.length && mid.length < hi.length);
  assert.deepEqual(powerShape(-3), powerShape(0));
  assert.deepEqual(powerShape(7), powerShape(1));
});

test('round 8: a flash bubble\'s cards fly shorter the nearer it was, never under about 1.2 s, far ones much more, landing on a beat', () => {
  assert.ok(FLASH.leastS >= 1.2 - 1e-9, 'the least flight is about 1.2 s: ' + FLASH.leastS);
  for (const bpm of [70, 100, 120, 150]) {
    const grid = makeGrid({ bpm });
    for (const t of [10.13, 33.71]) {
      let last = Infinity;
      for (const near of [0, 0.25, 0.5, 0.75, 0.95, 1]) {
        const a = flashArrive(grid, t, 1.8, near);
        assert.ok(a - t >= FLASH.leastS - 1e-9, 'long enough to be seen and shot at ' + bpm + ' BPM: ' + (a - t));
        assert.ok(Math.abs(beatAt(grid, a).err) < 1e-9, 'on a beat');
        assert.ok(a - t <= last + 1e-9, 'shorter or the same as it nears');
        last = a - t;
      }
    }
  }
  // the wanted flights, before the beat: the least at the edge, the plan's flight and more from far out
  assert.ok(Math.abs(flashFlight(1.8, 1) - FLASH.leastS) < 1e-9);
  assert.ok(flashFlight(1.8, 0) >= 1.5 * FLASH.leastS, 'far out: much more: ' + flashFlight(1.8, 0));
  assert.ok(flashFlight(2.6, 0) > flashFlight(1.8, 0), 'a plan that asks a longer flight gets it');
  assert.ok(flashArrive(null, 2, 1.8, 0.5) - 2 >= FLASH.leastS);
});

test('round 8: a bubble starts at the video\'s face, its whole ball in front of the picture, farther than round 5\'s middle', () => {
  for (const r0 of [TARGET.bubbleR[0], TARGET.bubbleR[1]]) {
    for (const R of [SCREENS.far.r, SCREENS.near.r]) {
      const d = farStart(r0, R);
      assert.ok(d + r0 * FAR.swell < R - 0.05, 'in front of the picture at ' + R + ' m, never behind it: ' + d);
      assert.ok(d + r0 * FAR.swell > R - 0.2, 'right at its face: ' + d);
    }
    // at the default 5 m picture: beyond where round 5 put a bubble in the middle of the view (bubbleDist(0, 10))
    assert.ok(farStart(r0) > bubbleDist(0, 10) + 0.25, 'farther than the middle bubble of round 5: ' + farStart(r0) + ' against ' + bubbleDist(0, 10));
  }
  assert.equal(farStart(0.4, NaN), farStart(0.4, FAR.heartR), 'no heart known: the 5 m picture');
});

test('round 8: the approach hangs far out most of its flight and comes in at the end, settling into the edge', () => {
  assert.equal(approachShare(0), 0);
  assert.equal(approachShare(1), 1);
  let last = -1, farTime = 0, quarterTime = 0;
  const N = 1000;
  for (let i = 0; i <= N; i++) {
    const s = approachShare(i / N);
    assert.ok(s >= last, 'only ever nearer'); last = s;
    if (s < 0.5) farTime++;
    if (s < 0.25) quarterTime++;
  }
  assert.ok(farTime / N >= 0.7, 'the far half of the way holds most of the time: ' + (farTime / N));
  assert.ok(quarterTime / N >= 0.55, 'the far quarter more than half of it: ' + (quarterTime / N));
  // it comes in at the end, then slows into the edge (no strike at the face)
  const speed = (u) => (approachShare(u + 1e-4) - approachShare(u)) / 1e-4;
  assert.ok(speed(0.85) > 3 * speed(0.4), 'it comes in toward the end');
  assert.ok(speed(0.999) < 0.2 * speed(0.85), 'and settles into the edge');
});

test('round 8: a card thrown from near the player goes out toward the video and comes back to the edge', () => {
  const e = edgeOf(0, 10);
  const to = pointAt(e.az, e.el, strikeDist(e.el));
  const from = { x: to.x * 1.05, y: to.y * 1.05 + 0.05, z: to.z * 1.05 };   // the bubble at the edge
  const out = {};
  let most = 0;
  for (let i = 0; i <= 80; i++) {
    cardPath(out, from, to, 0, 1.6, i * 0.02, 0.1, true, flashOut(1));
    most = Math.max(most, Math.hypot(out.x, out.y, out.z));
  }
  cardPath(out, from, to, 0, 1.6, 1.6, 0.1, true, flashOut(1));
  const lastD = Math.hypot(out.x, out.y, out.z);
  assert.ok(most > Math.hypot(from.x, from.y, from.z) + 1.4, 'out toward the video: ' + most.toFixed(2) + ' m');
  assert.ok(Math.abs(lastD - Math.hypot(to.x, to.y, to.z)) < 1e-6, 'back at the edge');
  assert.equal(flashOut(0), 0, 'from far out it just comes in');
  assert.ok(flashOut(0.5) > 0 && flashOut(0.5) < flashOut(1));
});

test('round 5: a hand-made entry\'s aim places it, held inside the seated window; with none the plan\'s az and el stand', () => {
  const a = cleanEntry({ kind: 'spiral', popAt: 5, az: 3, el: 4, aim: { az: -20, el: 15 } });
  assert.deepEqual([a.az, a.el, a.aimed], [-20, 15, true]);
  const b = cleanEntry({ type: 'card', popAt: 5, aim: { az: 90, el: 60 } });
  assert.deepEqual([b.az, b.el, b.aimed], [PLAY.spawnAzDeg, PLAY.spawnElDeg[1], true]);
  const c = cleanEntry({ kind: 'glitch', popAt: 5, az: 3, el: 4, aim: { az: 'x' } });
  assert.deepEqual([c.az, c.el, c.aimed], [3, 4, false]);
  const d = cleanEntry({ popAt: 5, aim: { az: -99, el: -99 } });
  assert.deepEqual([d.az, d.el], [-PLAY.spawnAzDeg, PLAY.spawnElDeg[0]]);
});
