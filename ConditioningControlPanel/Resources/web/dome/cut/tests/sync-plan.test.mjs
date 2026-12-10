// The plan generator (sync/plan.js, round 4 by lane SHOOT: every target ripens on a kick, a little after it appears,
// a calm mix that follows the section), the live follower (sync/live.js) and the dev track's pure parts.
import test from 'node:test';
import { readFileSync } from 'node:fs';
import assert from 'node:assert/strict';
import { PLAY, makeGrid, beatAt } from '../core/contract.js';
import { makePlan, planStats, beatsOf, sectionAt, kickSlots, spanOf, PLAN, GAP, AIR, KINDS, KICK_NEAR_S, STAND_IN, spreadPlace, seedOf } from '../sync/plan.js';
import { checkBubble } from '../sync/level.js';
import { createFollower, LIVE } from '../sync/live.js';
import { devTrackUrl, devTrackId, createSmoothClock, MAX_CARRY_S } from '../sync/devtrack.js';

const sectionsFor = (bpm) => {
  const bar = (n) => n * 4 * 60 / bpm;
  return [{ t: bar(0), kind: 'intro', energy: 0.3 }, { t: bar(4), kind: 'build', energy: 0.6 }, { t: bar(12), kind: 'drop', energy: 0.95 },
    { t: bar(20), kind: 'break', energy: 0.3 }, { t: bar(28), kind: 'drop', energy: 0.9 }, { t: bar(36), kind: 'outro', energy: 0.1 }];
};
/** Kicks on every beat with a strong one on each bar's one, and a few loose ones off the grid that must never be taken. */
function kicksFor(grid, duration) {
  const out = [];
  for (const [n, t] of beatsOf(grid, duration).entries()) {
    out.push([t + 0.02, n % 4 === 0 ? 0.95 : 0.5]);
    if (n % 8 === 3) out.push([t + 0.2, 1]);
  }
  return out.sort((a, b) => a[0] - b[0]);
}

for (const bpm of [88, 100, 128, 150, 168]) {
  test('any analysed track gets a plan of targets on its kicks that keeps the contract: ' + bpm + ' BPM', () => {
    const duration = 40 * 4 * 60 / bpm;
    const grid = makeGrid({ bpm, offset: 0.2, sections: sectionsFor(bpm), source: 'file' });
    const beatS = 60 / bpm;
    const plan = makePlan({ grid, onsets: { kick: kicksFor(grid, duration) }, duration, id: 'test-' + bpm });
    assert.ok(plan.length > 10, 'targets ' + plan.length);
    for (const e of plan) {
      assert.equal(checkBubble(e), '', JSON.stringify(e));
      assert.ok(Math.abs(beatAt(grid, e.popAt).err) < 1e-3, 'it ripens on a beat (to the file\'s four places)');
      assert.ok(Math.abs(e.popAt - e.at - PLAY.leadS) < 1e-3, 'it appears PLAY.leadS before its kick');
      assert.ok(e.type === 'card' || KINDS.includes(e.kind));
      assert.equal(e.cards.length, e.kind === 'flash' ? PLAY.flashCards : e.type === 'card' ? 1 : 0);
      if (e.type === 'card') assert.ok(Math.abs(beatAt(grid, e.cards[0].cutAt).err) < 1e-3 && e.cards[0].cutAt - e.popAt >= PLAN.cardTravelS - 1e-3, 'a lone card arrives at the edge on a beat');
    }
    const s = planStats(plan, beatS);
    assert.equal(s.outside, 0);
    assert.ok(s.peakAir <= AIR.dense, 'never a wall: ' + s.peakAir);
    assert.ok(s.minGapS >= GAP.dense * beatS - KICK_NEAR_S - 2e-3, 'never two targets nearer than the dense gap: ' + s.minGapS);
    const bar = 4 * beatS;
    assert.ok(s.firstPopS >= 0.2 + PLAN.openBars * bar - 1e-3);
    for (const e of plan) {
      const k = sectionAt(grid.sections, e.popAt).kind;
      assert.notEqual(k, 'outro');
      if (k !== 'drop') for (const d of grid.sections.filter((x) => x.kind === 'drop')) assert.ok(!(d.t - e.popAt > 1e-3 && d.t - e.popAt <= bar + 1e-3), 'a target in the bar before a drop');
      assert.ok(e.at + spanOf(e, beatS) <= duration - PLAN.tailS + 1e-6, 'gone before the tail');
    }
  });
}

test('the kick slots: only kicks on the one or the three of a bar and strong enough, one a beat, the strongest; stand-ins where a bar has none', () => {
  const grid = makeGrid({ bpm: 120 });
  const beats = beatsOf(grid, 8);
  const slots = kickSlots(beats, { kick: [[0.5, 1], [1.01, 0.4], [1.02, 0.9], [1.25, 1], [1.5, 0.8], [2.0, 0.1], [2.03, 0.8]] });
  const near = slots.filter((x) => x.s !== STAND_IN);
  assert.deepEqual(near.map((x) => [x.t, x.s, x.n]), [[1.02, 0.9, 2], [2.03, 0.8, 4]], 'a backbeat kick (0.5, 1.5) is not taken');
  // bars 2 and 3 (from 4 s) hold no kick: their first and third beats stand in
  for (const t of [4, 5, 6, 7]) assert.ok(slots.some((x) => x.t === t && x.s === STAND_IN), 'a stand-in at ' + t);
  assert.ok(!slots.some((x) => x.t === 1.25), 'a kick between beats is never taken');
  assert.deepEqual(kickSlots(beats, null).map((x) => x.t), [0, 1, 2, 3, 4, 5, 6, 7], 'no kicks at all: the bars\' one and three');
});

test('targets ripen on the kick\'s beat, the strong ones first', () => {
  const grid = makeGrid({ bpm: 120, offset: 0, sections: [{ t: 0, kind: 'build', energy: 0.6 }] });
  const plan = makePlan({ grid, onsets: { kick: kicksFor(grid, 60) }, duration: 60, id: 'k' });
  const onOne = plan.filter((e) => Math.round(e.popAt / 0.5) % 4 === 0).length;
  assert.ok(onOne / plan.length > 0.9, 'on the strong kick of the bar: ' + onOne + ' of ' + plan.length);
});

test('the same track always gets the same plan; a drop is generous, a break nearly empty; every kind comes round, never twice running', () => {
  const grid = makeGrid({ bpm: 120, offset: 0, sections: sectionsFor(120) });
  const a = makePlan({ grid, duration: 80, id: 'x' }), b = makePlan({ grid, duration: 80, id: 'x' });
  assert.deepEqual(a, b);
  const rate = (kind) => {
    let n = 0, len = 0;
    const S = grid.sections;
    for (let i = 0; i < S.length; i++) if (S[i].kind === kind) len += (S[i + 1] ? S[i + 1].t : 80) - S[i].t;
    for (const e of a) if (sectionAt(S, e.popAt).kind === kind) n++;
    return n / len;
  };
  assert.ok(rate('drop') > 3 * rate('break'), 'drop ' + rate('drop').toFixed(2) + ' break ' + rate('break').toFixed(2));
  const kinds = a.filter((e) => e.type === 'bubble').map((e) => e.kind);
  for (const k of KINDS) assert.ok(kinds.includes(k), k + ' came round');
  for (let i = 1; i < kinds.length; i++) assert.notEqual(kinds[i], kinds[i - 1], 'twice running at ' + i);
  assert.ok(a.filter((e) => e.type === 'card').length >= a.length / 3, 'lone cards too');
  // each drop opens with a flash bubble on its first kick
  for (const d of grid.sections.filter((x) => x.kind === 'drop')) {
    const first = a.find((e) => e.popAt >= d.t - 1e-6);
    assert.ok(first && first.kind === 'flash' && first.popAt - d.t < 0.5 * 4, 'the drop at ' + d.t + ' opens with a flash');
  }
});

test('round 6: the places are the spread over the video\'s face, whatever the sound, and the times and kinds stay', () => {
  const grid = makeGrid({ bpm: 120, offset: 0, sections: [{ t: 0, kind: 'build', energy: 0.6 }] });
  const n = beatsOf(grid, 60).length;
  const right = makePlan({ grid, duration: 60, id: 'p', beat: { pan: new Array(n).fill(0.9), bright: new Array(n).fill(0.5) } });
  const left = makePlan({ grid, duration: 60, id: 'p', beat: { pan: new Array(n).fill(-0.9), bright: new Array(n).fill(0.5) } });
  assert.deepEqual(right.map((e) => [e.az, e.el]), left.map((e) => [e.az, e.el]), 'the stereo side no longer places a target');
  assert.deepEqual(right.map((e) => [e.at, e.popAt, e.type, e.kind]), left.map((e) => [e.at, e.popAt, e.type, e.kind]));
  const seed = seedOf('spread:p');
  right.forEach((e, i) => { const s = spreadPlace(i, seed); assert.equal(e.az, Math.round(s.az * 10) / 10); assert.equal(e.el, Math.round(s.el * 10) / 10); });
  assert.ok(right.some((e) => e.az > 0) && right.some((e) => e.az < 0));
});

test('a tune sets the density and bars that ask nothing', () => {
  const grid = makeGrid({ bpm: 120, offset: 0, sections: [{ t: 0, kind: 'drop', energy: 1 }] });
  const full = makePlan({ grid, duration: 60, id: 't' });
  const calm = makePlan({ grid, duration: 60, id: 't', tune: { density: { drop: 'sparse' } } });
  assert.ok(calm.length < full.length / 2, calm.length + ' against ' + full.length);
  const rest = makePlan({ grid, duration: 60, id: 't', tune: { rest: [4, 5, 6, 7] } });
  assert.ok(rest.every((e) => e.popAt < 8 - 1e-6 || e.popAt >= 16 - 1e-6));
  assert.deepEqual(makePlan({ grid: makeGrid({ bpm: 120 }), duration: 3, id: 'short' }), []);
});

// ---- the live follower, fed a made-up spectrum: a low thump on every beat over a steady bed -----------------------
function spectrum(bytes, binHz, kick) {
  for (let i = 0; i < bytes.length; i++) {
    const hz = i * binHz;
    bytes[i] = hz < 150 ? 60 + 170 * kick : hz < 2000 ? 110 : hz < 12000 ? 70 : 0;
  }
  return bytes;
}

test('the live follower finds a steady beat and its phase, and says nothing before', () => {
  // latencyS takes off this file's own lateness (the rise's lag and half a frame) so the test reads the phase alone
  const f = createFollower({ sampleRate: 48000, latencyS: -LIVE.riseLagS - 0.5 / 72 });
  const bytes = new Uint8Array(LIVE.fftSize / 2);
  const bpm = 124, first = 0.31, step = 60 / bpm;
  assert.equal(f.grid(), null);
  let changed = 0, foundAt = null;
  for (let t = 0; t < 24; t += 1 / 72) {
    const since = ((t - first) % step + step) % step;
    const kick = t >= first ? Math.exp(-since / 0.06) : 0;
    if (f.push(spectrum(bytes, 48000 / LIVE.fftSize, kick), t, 1 / 72)) { changed++; if (foundAt == null) foundAt = t; }
  }
  const g = f.grid();
  assert.ok(g, 'no grid after 24 s: ' + JSON.stringify(f.stats()));
  assert.equal(g.source, 'analysis');
  assert.ok(Math.abs(g.bpm - bpm) <= 1, 'bpm ' + g.bpm);
  assert.ok(foundAt > 4, 'a grid before there was anything to go on');
  // the phase: the grid's beat nearest a true beat late in the run is within 40 ms of it
  const truth = first + 40 * step;
  const err = Math.abs(beatAt(makeGrid(g), truth).err);
  assert.ok(err < 0.04, 'phase off by ' + err);
  assert.ok(changed >= 1 && changed <= 6, 'the grid was moved ' + changed + ' times');
  for (const k of ['level', 'kick', 'bass', 'mid', 'high']) assert.ok(f.energy[k] >= 0 && f.energy[k] <= 1);
});

test('the live follower offers no grid for a sound with no pulse, and knows silence', () => {
  const f = createFollower({ sampleRate: 48000, latencyS: 0 });
  const bytes = new Uint8Array(LIVE.fftSize / 2);
  let seed = 7;
  const rnd = () => { seed = (seed * 1103515245 + 12345) & 0x7fffffff; return seed / 0x7fffffff; };
  let next = 0.2, kick = 0;
  for (let t = 0; t < 20; t += 1 / 72) {
    if (t >= next) { kick = 1; next = t + 0.2 + rnd() * 0.9; } else kick *= 0.7;   // thumps at no steady interval
    f.push(spectrum(bytes, 48000 / LIVE.fftSize, kick), t, 1 / 72);
  }
  assert.equal(f.grid(), null, JSON.stringify(f.stats()));
  assert.equal(f.silent, false);
  bytes.fill(0);
  for (let t = 20; t < 22; t += 1 / 72) f.push(bytes, t, 1 / 72);
  assert.equal(f.silent, true);
});

test('a dev track is a local address only, and names its level', () => {
  const page = 'http://127.0.0.1:8789/dome/cut/index.html';
  assert.equal(devTrackUrl('http://127.0.0.1:8790/113466.mp4', page).href, 'http://127.0.0.1:8790/113466.mp4');
  assert.ok(devTrackUrl('http://localhost:8790/a.mp4', page));
  assert.equal(devTrackUrl('https://example.com/a.mp4', page), null);
  assert.equal(devTrackUrl('file:///c:/a.mp4', page), null);
  assert.equal(devTrackUrl('', page), null);
  assert.equal(devTrackId(new URL('http://127.0.0.1:8790/media/113466.mp4'), null), '113466');
  assert.equal(devTrackId(new URL('http://127.0.0.1:8790/clip.mp4'), null), 'dev');
  assert.equal(devTrackId(new URL('http://127.0.0.1:8790/clip.mp4'), '52730'), '52730');
});

test('the smooth clock carries the stepping media time forward, never far, and stands still when paused', () => {
  let now = 0;
  const c = createSmoothClock(() => now);
  c.step(10, false); now = 30;
  assert.ok(Math.abs(c.time() - 10.03) < 1e-9);
  c.step(10, false); now = 60;                       // the element has not stepped yet: carry on
  assert.ok(Math.abs(c.time() - 10.06) < 1e-9);
  c.step(10.066, false);                             // it stepped: anchor there
  assert.ok(Math.abs(c.time() - 10.066) < 1e-9);
  now = 5000;
  assert.ok(Math.abs(c.time() - (10.066 + MAX_CARRY_S)) < 1e-9);
  c.step(10.066, true);
  assert.equal(c.time(), 10.066);
});

test('the test level\'s plan is remade for the shooter: targets on its kicks, calm, every kind, no long empty stretch while it plays', () => {
  const level = JSON.parse(readFileSync(new URL('../levels/113466.json', import.meta.url), 'utf8'));
  const g = makeGrid(level.grid);
  const beatS = 60 / g.bpm;
  const s = planStats(level.plan, beatS);
  assert.ok(s.targets >= 35, 'targets ' + s.targets);
  assert.ok(s.peakAir <= AIR.dense, 'peak in the air ' + s.peakAir);
  for (const k of KINDS) assert.ok(s.kinds[k] >= 3, k + ': ' + s.kinds[k]);
  assert.ok(s.cards >= 15, 'lone cards ' + s.cards);
  const kicks = level.onsets.kick;
  let onKick = 0;
  for (const e of level.plan) {
    assert.equal(checkBubble(e), '');
    assert.ok(Math.abs(beatAt(g, e.popAt).err) < 1e-3);
    if (kicks.some((k) => Math.abs(k[0] - e.popAt) <= KICK_NEAR_S && k[1] >= 0.3)) onKick++;
  }
  // (the song has no steady beat after about 94 s, where the bars' ones stand in)
  assert.ok(onKick / level.plan.length > 0.7, 'on a kick of the level: ' + onKick + ' of ' + level.plan.length);
  // nothing is in the air for long only where the song rests (the floating tail and the stop after bar 50)
  const spans = level.plan.map((e) => [e.at, e.at + spanOf(e, beatS)]).sort((a, b) => a[0] - b[0]);
  let reach = spans[0][1], worst = 0;
  for (const sp of spans.slice(1)) {
    const kind = sectionAt(level.grid.sections, reach).kind;
    if (sp[0] > reach && kind !== 'break' && kind !== 'float' && kind !== 'outro') worst = Math.max(worst, sp[0] - reach);
    reach = Math.max(reach, sp[1]);
  }
  assert.ok(worst <= 1.5, 'longest empty air in a playing section: ' + worst.toFixed(2) + ' s');
});
