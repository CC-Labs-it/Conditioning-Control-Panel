// node --test dome/cut/tests/birth-play.test.mjs   round 10, lane BIRTH, the play lane mounted in node: every bubble and
// lone card dealt in mode play is born (and nothing in deeper or while a take is recorded); a birth's frames run with
// nothing thrown; easy flies exactly today, hard quicker; a flash bubble's cards keep their least flight; and a hard
// plan with eight targets in the air drops none of them (the pools and the contract's live lists hold it).
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { PLAY, DIFFICULTY, LIVE_BUBBLES, LIVE_CARDS } from '../core/contract.js';
import { FLASH, travelEnd } from '../play/rules.js';
import { BIRTH, approachBeatsFor } from '../play/birth.js';
import { stage, mountIt } from './stage-harness.mjs';

const BPM = 128, BEAT = 60 / BPM;

/** Steps the clock and the lane, letting the picture loads resolve every frame. */
async function run(s, h, seconds, each = null, dt = 1 / 60) {
  for (let i = 0, n = Math.round(seconds / dt); i < n; i++) {
    s.cut.tick(dt);
    h.frame(dt);
    if (each) each(s.cut.time());
    await new Promise((r) => setImmediate(r));
  }
}
function quietErrors() {
  const errors = [], orig = console.error;
  console.error = (...a) => { errors.push(a.map(String).join(' ')); };
  return { errors, done() { console.error = orig; return errors.filter((e) => /threw/.test(e)); } };
}

/** An easy-like plan: one target every 4 beats, cards and bubbles by turns, the four kinds in rotation. */
function easyPlan(from = 2, to = 40) {
  const out = [];
  let n = 0;
  for (let t = from; t < to; t += 4 * BEAT, n++) {
    const popAt = Math.round(t / BEAT) * BEAT;
    const type = n % 2 ? 'bubble' : 'card';
    out.push({ type, kind: type === 'bubble' ? ['subliminal', 'spiral', 'glitch', 'flash'][(n >> 1) % 4] : undefined, at: popAt - PLAY.leadS, popAt, az: ((n * 7) % 5 - 2) * 8, el: 6 + (n % 3) * 6, cards: [] });
  }
  return out;
}

test('mode play: every bubble and lone card is born, bright in the tone, and the frames of a birth throw nothing', async () => {
  const q = quietErrors();
  try {
    const s = stage('');
    s.cut.setGrid({ bpm: BPM, offset: 0 });
    s.cut.setPlan(easyPlan());
    const h = await mountIt(s);
    let seen = 0, mostFloor = 0;
    await run(s, h, 20, () => { const b = h.api.births(); if (b.now.length) { seen++; for (const x of b.now) mostFloor = Math.max(mostFloor, x.floor); } });
    const st = h.api.stats();
    assert.ok(st.spawned >= 8, 'targets dealt: ' + st.spawned);
    assert.equal(st.births.bubble, st.bubbles, 'every bubble born');
    assert.equal(st.births.card, st.cards, 'every lone card born');
    assert.ok(st.births.motes >= st.spawned * 3, 'motes gathered: ' + st.births.motes);
    assert.ok(seen > 0 && mostFloor > BIRTH.popTo * 0.9, 'a probe sees births under way: ' + seen + ' frames');
    // a birth is over in under half a second: no target is still being born that long after it appeared
    const b = h.api.births();
    for (const x of b.now) assert.ok(x.age < 0.5, 'still born at ' + x.age);
    assert.equal(s.events.spawn.length, st.spawned);
    h.dispose();
  } finally { assert.deepEqual(q.done(), [], 'no lane frame threw'); }
});

test('deeper and a recorded take keep their entrance: nothing is born', async () => {
  for (const setup of [(c) => c.setMode('deeper'), (c) => { c.setRecording(true); c.setOverdub(true); }]) {
    const s = stage('');
    s.cut.setGrid({ bpm: BPM, offset: 0 });
    s.cut.setPlan(easyPlan(2, 14));
    setup(s.cut);
    if (s.cut.mode === 'deeper') s.cut.setShow([{ id: 'b', at: 1, end: 6, cue: 'bubbles', k: 1 }, { id: 'f', at: 3, end: 5, cue: 'flash', k: 1 }]);
    const h = await mountIt(s);
    await run(s, h, 8);
    const st = h.api.stats();
    assert.equal(st.births.bubble + st.births.card, 0, 'none born: ' + JSON.stringify(st.births));
    h.dispose();
  }
});

test('easy flies exactly today, hard flies in over 6 beats; a flash bubble still gives its cards their least flight', async () => {
  const edge = {};
  for (const d of ['easy', 'medium', 'hard']) {
    const s = stage('auto=1');
    s.cut.setGrid({ bpm: BPM, offset: 0 });
    s.cut.setPlan(easyPlan(2, 30));
    s.cut.setDifficulty(d);
    const h = await mountIt(s);
    const seenEdge = new Map(), thrown = [];
    await run(s, h, 30, () => {
      const T = h.api.targets();
      for (const b of T.bubbles) if (!seenEdge.has(b.id)) seenEdge.set(b.id, b.edgeAt - b.popAt);
      for (const c of T.cards) if (c.src === 'flash' && !thrown.some((x) => x.id === c.id)) thrown.push({ id: c.id, fly: c.edgeAt - c.at });
    });
    const st = h.api.stats();
    assert.equal(st.flightBeats, approachBeatsFor(d));
    for (const [id, span] of seenEdge) assert.ok(Math.abs(span - approachBeatsFor(d) * BEAT) < 1e-6, d + ' ' + id + ' flies ' + span);
    for (const c of thrown) assert.ok(c.fly >= FLASH.leastS - 1e-6, d + ' a thrown card flies at least ' + FLASH.leastS + ': ' + c.fly);
    edge[d] = [...seenEdge.values()][0];
    h.dispose();
  }
  assert.ok(Math.abs(edge.easy - PLAY.approachBeats * BEAT) < 1e-6, 'easy is PLAY.approachBeats beats: ' + edge.easy);
  assert.ok(edge.hard < edge.medium && edge.medium < edge.easy, JSON.stringify(edge));
});

/**
 * A hard-like plan at the most the contract lets fly: targets on eighths, at most DIFFICULTY.hard.perBar a bar and
 * DIFFICULTY.hard.inAir in the air by the planner's own measure (sync/plan.js: a bubble is gone PLAY.bubbleLifeBeats
 * after its kick, a card its travel plus 0.95 s after), three bubbles in five, a flash bubble at most every fourth.
 */
function hardPlan(from = 3, to = 63) {
  const D = DIFFICULTY.hard, air = [], out = [], perBar = new Map();
  const kinds = ['subliminal', 'spiral', 'glitch', 'subliminal', 'spiral', 'flash'];   // pass 25: a flash every sixth bubble (deal.js DEAL.flashGap)
  let n = 0, nb = 0;
  for (let t = from; t < to; t += BEAT / 2) {
    const popAt = t;
    const type = [1, 0, 0][n % 3] ? 'bubble' : 'card';   // pass 25 (LEVELS): a third bubbles, as the deal leaves at most
    const gone = type === 'bubble' ? popAt + PLAY.bubbleLifeBeats * BEAT : travelEnd(null, popAt) + 0.95;
    const bar = Math.floor(popAt / (4 * BEAT));
    if ((perBar.get(bar) || 0) >= D.perBar) continue;
    if (air.filter((g) => g[0] < gone && g[1] > popAt - PLAY.leadS).length >= D.inAir) continue;
    air.push([popAt - PLAY.leadS, gone]);
    perBar.set(bar, (perBar.get(bar) || 0) + 1);
    out.push({ type, kind: type === 'bubble' ? kinds[nb++ % kinds.length] : undefined, at: popAt - PLAY.leadS, popAt, az: ((n * 7) % 9 - 4) * 7, el: 4 + (n % 4) * 6, cards: [] });
    n++;
  }
  return out;
}

test('a hard plan with eight in the air drops no target: zen and the ghost, the pools and the live lists hold it', async () => {
  const plan = hardPlan();
  for (const q of ['', 'auto=1']) {
    const errs = quietErrors();
    const s = stage(q);
    s.cut.setGrid({ bpm: BPM, offset: 0 });
    s.cut.setDifficulty('hard');
    s.cut.setPlan(plan);
    const h = await mountIt(s);
    let liveB = 0, liveC = 0, lent = 0;
    await run(s, h, 66, () => {
      liveB = Math.max(liveB, s.cut.live.bubbles.n); liveC = Math.max(liveC, s.cut.live.cards.n);
      const p = h.api.stats().pictures; lent = Math.max(lent, p.lentNow + p.heldNow);
    });
    const st = h.api.stats();
    const report = { mode: q || 'zen', plan: plan.length, spawned: st.spawned, dropped: st.dropped, noPicture: st.noPicture, peak: st.peak, liveB, liveC, lent };
    console.log('BIRTH pools ' + JSON.stringify(report));
    assert.equal(st.spawned, plan.length, 'every target dealt: ' + JSON.stringify(report));
    assert.deepEqual(st.dropped, { bubble: 0, card: 0 });
    assert.equal(st.noPicture, 0, 'never a card without a picture');
    assert.ok(liveB <= LIVE_BUBBLES && liveC <= LIVE_CARDS);
    assert.equal(st.births.bubble + st.births.card, plan.length, 'and every one was born');
    h.dispose();
    assert.deepEqual(errs.done(), []);
  }
});
