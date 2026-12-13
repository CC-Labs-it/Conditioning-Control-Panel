// node --test dome/cut/tests/   round 12, the contract's own rules: the multiplier, the Stillness (charge, hold,
// field time, marks, release) and the Rush buff. No browser, no lane.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createCut, makeGrid, MULT, STILL, RUSH, PHRASE, releaseTimes, holdLag, RELEASE, flightShare, mostInWindow } from '../core/contract.js';
import { muffleHz, MUFFLE } from '../core/audio.js';

// a cut on a 120 BPM grid whose clock the test moves by hand
function setup() {
  const cut = createCut();
  const clock = { t: 0 };
  cut.setGrid(makeGrid({ bpm: 120, offset: 0 }));
  cut.setClock(() => clock.t);
  cut.setPhase('play');
  const told = [];
  for (const name of ['mult', 'charge', 'still', 'mark', 'release', 'markpop', 'buff', 'phrase']) cut.on(name, (e) => told.push({ name, ...e }));
  const go = (t) => { while (clock.t < t - 1e-9) { clock.t = Math.min(t, clock.t + 0.05); cut.tick(0.05); } };
  const hit = (onBeat = true, kind = 'pop', by = 'shot') => {
    const e = { id: 'x', t: clock.t, onBeat, point: { x: 0, y: 0, z: -3 }, by };
    cut.emit(kind === 'word' ? 'wordcut' : kind, e);
  };
  const miss = (extra = {}) => cut.emit('shot', { hand: 'right', t: clock.t, hit: null, ...extra });
  return { cut, clock, told, go, hit, miss };
}

test('the multiplier climbs with hits on the beat, a miss or an edge lowers it one step, never under 1', () => {
  const { cut, hit, miss, told } = setup();
  assert.deepEqual({ ...cut.mult }, { step: 1, x: 1, k: 0 });
  hit(); hit();
  assert.equal(cut.mult.step, 1);
  assert.ok(Math.abs(cut.mult.k - 2 / 3) < 1e-9);
  hit();
  assert.equal(cut.mult.step, 2);
  assert.equal(cut.mult.x, 2);
  for (let i = 0; i < 3; i++) hit(false);   // off the beat: a third each
  assert.equal(cut.mult.step, 2);
  assert.ok(Math.abs(cut.mult.k - 1 / 3) < 1e-9);
  hit(); hit();
  assert.equal(cut.mult.step, 3);
  miss();
  assert.equal(cut.mult.step, 2);
  assert.equal(cut.mult.k, 0);
  cut.emit('pop', { id: 'b', by: 'edge', onBeat: false });
  assert.equal(cut.mult.step, 1);
  miss(); miss();
  assert.equal(cut.mult.step, 1);
  assert.equal(cut.mult.x, 1);
  assert.deepEqual(told.filter((e) => e.name === 'mult').map((e) => e.dir), ['up', 'up', 'down', 'down']);
});

test('the multiplier stops at the top', () => {
  const { cut, hit, go, clock } = setup();
  for (let i = 0; i < RUSH.hits; i++) hit();
  assert.equal(cut.mult.step, 5, 'twelve on the beat: four steps up');
  assert.equal(cut.buff.on, true);
  hit(); hit(); hit();
  assert.equal(cut.mult.step, 5, 'the step is held while a Rush runs');
  go(clock.t + RUSH.bars * 2 + 2);
  assert.equal(cut.buff.on, false);
  for (let i = 0; i < 9; i++) hit();
  assert.equal(cut.mult.step, MULT.top);
  hit(); hit();
  assert.equal(cut.mult.step, MULT.top);
  assert.equal(cut.mult.k, 1);
});

test('an automatic Stream shot that hits nothing costs nothing', () => {
  const { cut, hit, miss } = setup();
  hit(); hit(); hit();
  miss({ auto: true });
  assert.equal(cut.mult.step, 2);
  assert.equal(cut.buff.count, 3);
});

test('the charge fills with hits and the squeeze starts a hold only when ready', () => {
  const { cut, hit, told, clock } = setup();
  assert.equal(cut.stillStart('right'), false);
  for (let i = 0; i < STILL.chargeHits - 1; i++) hit();
  assert.equal(cut.still.ready, false);
  hit();
  assert.equal(cut.still.ready, true);
  assert.equal(cut.still.charge, 1);
  clock.t = 0.3;
  assert.equal(cut.stillStart('right'), true);
  assert.equal(cut.still.on, true);
  assert.equal(cut.still.ready, false);
  // the first beat after 0.3 is 0.5, the hold ends four beats later
  assert.ok(Math.abs(cut.still.until - 2.5) < 1e-9, 'until ' + cut.still.until);
  assert.equal(cut.stillStart('right'), false, 'no second hold inside one');
  hit();
  assert.equal(cut.still.charge, 0, 'no charge while a hold runs');
  assert.deepEqual(told.filter((e) => e.name === 'charge').map((e) => e.ready), [true, false]);
});

test('the field falls behind in the hold, never runs backwards, and rejoins the song exactly', () => {
  const { cut, hit, go, clock } = setup();
  for (let i = 0; i < STILL.chargeHits; i++) hit();
  clock.t = 0.3;
  cut.stillStart('left');
  let last = cut.fieldTime(), worst = 0;
  for (let t = 0.3; t < 6; t += 0.02) {
    go(t);
    const f = cut.fieldTime();
    assert.ok(f >= last - 1e-9, 'backwards at ' + t);
    last = f;
    worst = Math.max(worst, cut.time() - f);
  }
  const peak = holdLag(2.5 - 0.3);
  assert.ok(Math.abs(worst - peak) < 0.06, 'peak lag ' + worst + ' of ' + peak);
  assert.ok(peak > 1.7 && peak < 2);
  assert.equal(cut.still.on, false);
  assert.equal(cut.still.catching, false);
  assert.equal(cut.fieldTime(), cut.time());
  assert.equal(cut.still.rate, 1);
});

test('the field rate is slow in the hold and over 1 while it catches up', () => {
  const { cut, hit, go, clock } = setup();
  for (let i = 0; i < STILL.chargeHits; i++) hit();
  clock.t = 0.3; cut.stillStart('left');
  go(1.5);
  assert.ok(Math.abs(cut.still.rate - STILL.rate) < 1e-9);
  assert.ok(cut.still.left > 1.9 && cut.still.left <= 2.01, 'beats left ' + cut.still.left);
  go(3.5);
  assert.equal(cut.still.catching, true);
  assert.ok(cut.still.rate > 1.5, 'rate ' + cut.still.rate);
});

test('pass 24: a shot marks in a hold; at its end the marks pop in order on the spot, all within a quarter second', () => {
  const { cut, hit, go, clock, told } = setup();
  for (let i = 0; i < STILL.chargeHits; i++) hit();
  clock.t = 0.3; cut.stillStart('right');
  assert.equal(cut.mark({ type: 'bubble', id: 7, hand: 'right', point: { x: 1, y: 0, z: -3 } }), true);
  assert.equal(cut.mark({ type: 'bubble', id: 7 }), false, 'one mark per target');
  assert.equal(cut.mark({ type: 'card', id: 'c1' }), true);
  assert.equal(cut.mark({ type: 'word', id: 'w1' }), true);
  assert.equal(cut.mark({ type: 'card', id: 'c2' }), true);
  assert.equal(cut.still.marks, 4);
  assert.equal(cut.marked('card', 'c1'), true);
  assert.equal(cut.marked('card', 'zz'), false);
  // the field from the hold's end to the last pop: it stands still (every marked target where the hold left it)
  const fts = [];
  for (let t = 0.32; t < 5; t += 0.01) { go(t); fts.push({ t, ft: cut.fieldTime(), on: cut.still.on }); }
  const rel = told.find((e) => e.name === 'release');
  assert.equal(rel.n, 4);
  assert.ok(Math.abs(rel.t - 2.5) < 1e-9);
  const pops = told.filter((e) => e.name === 'markpop');
  assert.deepEqual(pops.map((p) => p.type + ':' + p.id), ['bubble:7', 'card:c1', 'word:w1', 'card:c2']);
  assert.ok(Math.abs(pops[0].t - (2.5 + RELEASE.streakS)) < 1e-9, 'the first lands as the shots streak in');
  assert.ok(pops[3].t <= 2.5 + RELEASE.spanS + 1e-9, 'the last within the quarter second: ' + pops[3].t);
  for (let i = 1; i < 4; i++) assert.ok(pops[i].t > pops[i - 1].t, 'a ripple, in firing order');
  assert.ok(Math.abs(rel.last - pops[3].t) < 1e-9);
  assert.deepEqual(pops.map((p) => p.mul), [1, 1.5, 2, 2.5], 'the scoring per mark is kept');
  assert.equal(pops[3].last, true);
  const still = fts.filter((q) => q.t >= 2.5 + 0.011 && q.t <= pops[3].t - 1e-6);
  assert.ok(still.length >= 10);
  for (const q of still) assert.ok(Math.abs(q.ft - still[0].ft) < 1e-9, 'the field stands still at ' + q.t.toFixed(2));
  const after = fts.find((q) => q.t > pops[3].t + 0.1);
  assert.ok(after.ft > still[0].ft, 'and catches the song up after the last pop');
  assert.ok(rel.catchEnd > pops[3].t, 'the catch-up starts from the last pop');
  assert.equal(cut.marked('card', 'c1'), false);
  const ends = told.filter((e) => e.name === 'still');
  assert.deepEqual(ends.map((e) => e.on), [true, false]);
  assert.equal(ends[1].cancelled, undefined);
  assert.equal(cut.fieldTime(), cut.time(), 'rejoined exactly');
});

test('pass 24: at 5 frames a second the field still stands still through the frame that pops the last mark', () => {
  const { cut, hit, go, clock, told } = setup();
  for (let i = 0; i < STILL.chargeHits; i++) hit();
  clock.t = 0.3; cut.stillStart('right');
  for (let i = 0; i < 5; i++) assert.equal(cut.mark({ type: 'bubble', id: i }), true);
  let atEnd = null, atLast = null;
  for (let t = 0.3; t < 6; t += 0.2) {
    const n = told.filter((e) => e.name === 'markpop').length;
    clock.t = t; cut.tick(0.2);   // one late frame, not go()'s 0.05 s steps
    if (atEnd == null && !cut.still.on) atEnd = cut.fieldTime();
    const pops = told.filter((e) => e.name === 'markpop');
    if (pops.length === 5 && n < 5) atLast = cut.fieldTime();
  }
  assert.ok(atEnd != null && atLast != null);
  assert.ok(Math.abs(atLast - atEnd) < 1e-9, 'the field never moved before the last pop: ' + (atLast - atEnd));
  assert.equal(cut.fieldTime(), cut.time(), 'and it rejoins the song after');
});

test('pass 24: release times: firing order, the last inside RELEASE.spanS, never more than 4 pops in 60 ms; the cap holds', () => {
  assert.deepEqual(releaseTimes(10, 0), []);
  assert.deepEqual(releaseTimes(10, 1), [10 + RELEASE.streakS]);
  for (let n = 1; n <= STILL.maxMarks; n++) {
    const r = releaseTimes(10, n);
    assert.equal(r.length, n);
    assert.ok(r[0] > 10, 'never on the hold\'s end itself (the shots streak in first)');
    assert.ok(r[n - 1] <= 10 + RELEASE.spanS + 1e-9, n + ' marks: last at ' + r[n - 1]);
    for (let i = 1; i < n; i++) assert.ok(r[i] - r[i - 1] >= RELEASE.gapMinS - 1e-9, 'a ripple, never a stack');
    assert.ok(mostInWindow(r, 0.06) <= 4, n + ' marks: ' + mostInWindow(r, 0.06) + ' pops in 60 ms');
  }
  assert.equal(mostInWindow([0, 0.01, 0.02, 0.03, 0.04]), 5, 'the counter itself');
  const { cut, hit, clock } = setup();
  for (let i = 0; i < STILL.chargeHits; i++) hit();
  clock.t = 0.3; cut.stillStart('right');
  for (let i = 0; i < STILL.maxMarks; i++) assert.equal(cut.mark({ type: 'bubble', id: i }), true);
  assert.equal(cut.mark({ type: 'bubble', id: 99 }), false);
});

test('pass 24: a shot in the hold flies slowed and never arrives; an early one covers most of the way, a late one a little', () => {
  const since = 1, until = 3.4;
  assert.equal(flightShare(1, 1, since, until), 0, 'at the press');
  const early = flightShare(until, since, since, until);
  assert.ok(Math.abs(early - RELEASE.reach) < 1e-9 && early < 1, 'the first moment\'s shot: ' + early);
  const mid = flightShare(until, 2.2, since, until);
  assert.ok(mid > 0.3 && mid < 0.6, 'half way through: ' + mid);
  const late = flightShare(until, 3.3, since, until);
  assert.ok(late > 0.02 && late < 0.15, 'a late one a little: ' + late);
  assert.ok(flightShare(1.05, 1, since, until) > 0.02, 'it leaves the hand at once');
  assert.equal(flightShare(9, since, since, until), early, 'held at the hold\'s end (the release takes over)');
  let last = -1;
  for (let t = 1; t <= 3.5; t += 0.01) { const v = flightShare(t, 1, since, until); assert.ok(v >= last - 1e-12 && v < 1, 'on its way at ' + t); last = v; }
});

test('a miss in a hold costs nothing, and a mark outside one is refused', () => {
  const { cut, hit, miss, clock } = setup();
  assert.equal(cut.mark({ type: 'bubble', id: 1 }), false);
  for (let i = 0; i < STILL.chargeHits; i++) hit();
  const step = cut.mult.step;
  clock.t = 0.3; cut.stillStart('right');
  miss({ still: true });
  assert.equal(cut.mult.step, step);
});

test('a seek cancels a hold and drops its marks without a pop', () => {
  const { cut, hit, go, clock, told } = setup();
  for (let i = 0; i < STILL.chargeHits; i++) hit();
  clock.t = 0.3; cut.stillStart('right');
  cut.mark({ type: 'bubble', id: 1 });
  go(1);
  clock.t = 40; cut.tick(0.016);
  assert.equal(cut.still.on, false);
  assert.equal(cut.fieldTime(), 40);
  go(44);
  assert.equal(told.filter((e) => e.name === 'markpop').length, 0);
  assert.equal(told.filter((e) => e.name === 'still').pop().cancelled, true);
});

test('twelve hits in a row start a Rush; it pins the multiplier, a hit adds time, a miss takes a bar, it ends by itself', () => {
  const { cut, hit, miss, go, told, clock } = setup();
  for (let i = 0; i < 5; i++) hit(false);
  miss();
  assert.equal(cut.buff.count, 5, 'pass 27: a missed shot no longer breaks the row');
  cut.emit('miss', { id: 'c', kind: 'card' });
  assert.equal(cut.buff.count, 0, 'a card that arrives uncut does');
  for (let i = 0; i < 3; i++) hit(false);
  cut.emit('pop', { id: 'e', by: 'edge', onBeat: false });
  assert.equal(cut.buff.count, 0, 'and so does a bubble that goes off by itself');
  for (let i = 0; i < RUSH.hits - 1; i++) hit(false);
  assert.equal(cut.buff.on, false);
  hit(false);
  assert.equal(cut.buff.on, true);
  assert.equal(cut.buff.kind, 'chain');
  assert.equal(cut.mult.x, MULT.top);
  const bar = 2, full = RUSH.bars * bar;
  assert.ok(Math.abs(cut.buff.until - full) < 1e-9);
  const step = cut.mult.step;
  miss();
  assert.equal(cut.mult.step, step, 'a miss in a Rush never lowers the step');
  assert.ok(Math.abs(cut.buff.until - (full - bar)) < 1e-9);
  go(4);
  hit();
  assert.ok(Math.abs(cut.buff.until - (full - bar + 0.25)) < 1e-9);
  for (let i = 0; i < 200; i++) hit();
  assert.ok(cut.buff.until <= clock.t + full + 1e-9, 'never more than its bars from now');
  go(clock.t + full + 0.2);
  assert.equal(cut.buff.on, false);
  assert.equal(cut.mult.x, cut.mult.step);
  assert.deepEqual(told.filter((e) => e.name === 'buff').map((e) => e.on), [true, false]);
});

test('the buffs are dealt in turn and the knob pins one', () => {
  const { cut, hit, go, clock } = setup();
  const seen = [];
  for (let r = 0; r < 4; r++) {
    for (let i = 0; i < RUSH.hits; i++) hit(false);
    seen.push(cut.buff.kind);
    go(clock.t + RUSH.bars * 2 + 0.5);
  }
  assert.deepEqual(seen, ['chain', 'pierce', 'stream', 'chain']);
  const b = setup();
  b.cut.pinBuff('stream');
  for (let i = 0; i < RUSH.hits; i++) b.hit(false);
  assert.equal(b.cut.buff.kind, 'stream');
});

test('a bubble, a card and a word in a row make a phrase, and not again too soon', () => {
  const { cut, hit, go, told, clock } = setup();
  hit(true, 'pop'); hit(true, 'cut'); hit(true, 'word');
  const p = told.filter((e) => e.name === 'phrase');
  assert.equal(p.length, 1);
  assert.equal(p[0].points, PHRASE.points * cut.mult.x);
  hit(true, 'pop'); hit(true, 'cut'); hit(true, 'word');
  assert.equal(told.filter((e) => e.name === 'phrase').length, 1);
  go(clock.t + PHRASE.gapS + 0.1);
  hit(true, 'cut'); hit(true, 'word'); hit(true, 'pop');
  assert.equal(told.filter((e) => e.name === 'phrase').length, 2);
});

test('nothing runs in a theater mode, in a take, or with flow off', () => {
  for (const prep of [(c) => c.setMode('deeper'), (c) => c.setRecording(true), (c) => c.setFlow(false)]) {
    const { cut, hit, told } = setup();
    prep(cut);
    told.length = 0;
    for (let i = 0; i < 30; i++) hit();
    assert.deepEqual({ ...cut.mult }, { step: 1, x: 1, k: 0 });
    assert.equal(cut.still.ready, false);
    assert.equal(cut.buff.on, false);
    assert.equal(cut.stillStart('right'), false);
    assert.equal(told.length, 0);
  }
});

test('a fresh run starts from rest, and the dev holds do what they say', () => {
  const { cut, hit, go, clock } = setup();
  for (let i = 0; i < 20; i++) hit();
  cut.reset();
  assert.deepEqual({ ...cut.mult }, { step: 1, x: 1, k: 0 });
  assert.equal(cut.still.charge, 0);
  assert.equal(cut.buff.on, false);
  cut.flowDev({ charge: true, step: 5, buff: 'pierce' });
  go(clock.t + 0.1);
  assert.equal(cut.still.ready, true);
  assert.equal(cut.mult.step, 5);
  assert.equal(cut.buff.kind, 'pierce');
  assert.equal(cut.mult.x, MULT.top);
});

test('the muffle slides from open to the floor', () => {
  assert.equal(muffleHz(0), MUFFLE.openHz);
  assert.ok(Math.abs(muffleHz(1) - MUFFLE.floorHz) < 1e-6);
  assert.ok(muffleHz(0.5) > MUFFLE.floorHz && muffleHz(0.5) < MUFFLE.openHz);
  assert.equal(muffleHz(-1), MUFFLE.openHz);
  assert.equal(STILL.muffleHz, MUFFLE.floorHz);
});
