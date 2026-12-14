// Lane SYNC: the level file of the test video and the reading of a level (sync/level.js), no browser.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { PLAY, makeGrid, beatAt, createCut } from '../core/contract.js';
import { checkLevel, checkBubble, curveAt, kickShape, kickAt, energyAt, sectionState, KICK, LEVEL_FORMAT } from '../sync/level.js';
import { planStats, PLAN, FACE_LIMIT } from '../sync/plan.js';

const level = JSON.parse(readFileSync(new URL('../levels/113466.json', import.meta.url), 'utf8'));

test('the level of the test video is a level file the page accepts (cut-level/3 since pass 30)', () => {
  const r = checkLevel(level);
  assert.equal(r.ok, true, r.why);
  assert.equal(level.format, LEVEL_FORMAT);
  assert.equal(level.id, '113466');
  assert.equal(level.grid.source, 'file');
  assert.equal(level.grid.beatsPerBar, 4);
});

test('its grid is the measured one: 128 BPM, listed beats inside the track, rising', () => {
  const g = level.grid;
  assert.ok(Math.abs(g.bpm - 128) < 0.05, 'bpm ' + g.bpm);
  assert.ok(g.beats.length >= 280 && g.beats.length <= 292, 'beats ' + g.beats.length);
  assert.ok(g.beats[0] >= 0 && g.beats[g.beats.length - 1] < level.duration);
  const step = 60 / g.bpm;
  for (let i = 1; i < g.beats.length; i++) {
    const d = g.beats[i] - g.beats[i - 1];
    assert.ok(Math.abs(d - step) < 0.03, 'beat ' + i + ' is ' + d + ' s after the one before');   // a video cut moves the beat by about 20 ms at most
  }
  assert.equal(level.beat.kick.length, g.beats.length);
  assert.equal(level.beat.sure.length, g.beats.length);
});

test('its sections start on bar lines and name a drop, a break and an outro', () => {
  const g = level.grid;
  const kinds = new Set(g.sections.map((s) => s.kind));
  for (const k of ['intro', 'build', 'drop', 'break', 'outro']) assert.ok(kinds.has(k), 'no ' + k);
  for (const s of g.sections) {
    const n = g.beats.findIndex((b) => Math.abs(b - s.t) < 1e-3);
    assert.ok(n >= 0 && n % 4 === 0, 'a section starts off a bar line at ' + s.t);
    assert.ok(s.energy >= 0 && s.energy <= 1);
  }
});

test('its plan keeps the contract: every time on a beat, every place inside PLAY, one action a beat', () => {
  const g = makeGrid(level.grid);
  assert.ok(level.plan.length >= 30, 'bubbles ' + level.plan.length);
  let last = -1;
  for (const b of level.plan) {
    assert.equal(checkBubble(b), '');
    assert.ok(b.at >= last, 'not sorted by at'); last = b.at;
    assert.ok(Math.abs(beatAt(g, b.popAt).err) < 1e-3, 'a pop off the beat at ' + b.popAt);
    assert.ok(b.popAt - b.at >= PLAN.leadMinS - 1e-6, 'a bubble hangs too briefly before its beat');
    for (const c of b.cards) assert.ok(Math.abs(beatAt(g, c.cutAt).err) < 1e-3, 'a cut off the beat at ' + c.cutAt);
  }
  const s = planStats(level.plan);
  assert.equal(s.clashes, 0);
  assert.equal(s.outside, 0);
  assert.ok(s.firstPopS >= 3.5, 'the first pop comes too soon: ' + s.firstPopS);
  assert.ok(s.lastCutS <= level.duration - PLAN.tailS + 1e-6);
  assert.ok(s.peakPerS <= 2.5, 'too busy for a first-time player: ' + s.peakPerS);
});

test('the plan is sparse in a break and a burst on a drop', () => {
  const secs = level.grid.sections;
  const perS = (kind) => {
    let n = 0, dur = 0;
    secs.forEach((s, i) => {
      if (s.kind !== kind) return;
      const end = secs[i + 1] ? secs[i + 1].t : level.duration;
      dur += end - s.t;
      for (const b of level.plan) { if (b.popAt >= s.t && b.popAt < end) n += 1 + b.cards.length; }
    });
    return n / dur;
  };
  assert.ok(perS('drop') > 1.6 * perS('break'), 'drop ' + perS('drop') + ' against break ' + perS('break'));
  assert.ok(perS('drop') > perS('build'));
  assert.equal(perS('outro'), 0);
});

test('the contract takes the level: beats are emitted on its grid, bars from its first beat', () => {
  const cut = createCut();
  let now = 0;
  cut.setClock(() => now);
  cut.setGrid(level.grid);
  cut.setPlan(level.plan);
  cut.setPhase('play');
  const got = [];
  cut.on('beat', (b) => got.push(b));
  for (now = 0; now < 10; now += 1 / 72) cut.tick(1 / 72);
  assert.ok(got.length >= 19 && got.length <= 22, 'beats in 10 s: ' + got.length);
  assert.equal(got.filter((b) => b.downbeat).length, Math.ceil(got.length / 4) - (got[0].n % 4 === 0 ? 0 : 1) + (got[0].n % 4 === 0 ? 0 : 1));
  assert.equal(cut.plan.length, level.plan.length);
});

test('curveAt reads between two points and holds the ends', () => {
  assert.equal(curveAt([0, 100], 20, 0), 0);
  assert.equal(curveAt([0, 100], 20, 0.025), 0.5);
  assert.equal(curveAt([0, 100], 20, 5), 1);
  assert.equal(curveAt([], 20, 1), 0);
});

test('the kick pulse eases in before the beat, peaks on it and falls after', () => {
  assert.equal(kickShape(-KICK.riseS - 0.01), 0);
  assert.ok(kickShape(-KICK.riseS / 2) > 0.3 && kickShape(-KICK.riseS / 2) < 0.7);
  assert.equal(kickShape(0), 1);
  assert.ok(kickShape(0.05) < 1 && kickShape(0.05) > kickShape(0.2));
  const g = makeGrid({ bpm: 120, offset: 0.5 });
  const beat = { kick: [1, 0, 1, 0], sure: [1, 1, 0, 1] };
  assert.ok(Math.abs(kickAt(g, beat, 0.5) - 1) < 1e-9);                       // the first beat, a full kick
  assert.ok(Math.abs(kickAt(g, beat, 1.0) - KICK.floor) < 1e-9);              // no kick on it: the floor
  assert.ok(Math.abs(kickAt(g, beat, 1.5) - KICK.unsure) < 1e-9);             // a full kick the analyser was not sure of
  assert.ok(kickAt(g, beat, 0.5 - KICK.riseS / 2) > 0.3);                      // already rising before the beat
  assert.ok(kickAt(g, beat, 0.75) < 0.3);                                      // low between two beats
});

test('energyAt writes the five bands of cut.energy in 0..1 for the whole track', () => {
  const g = makeGrid(level.grid);
  const out = { level: 0, kick: 0, bass: 0, mid: 0, high: 0 };
  let peakKick = 0, sumLevel = 0, n = 0;
  for (let t = 0; t < level.duration; t += 0.011) {
    energyAt(level, g, t, out);
    for (const k of ['level', 'kick', 'bass', 'mid', 'high']) assert.ok(out[k] >= 0 && out[k] <= 1, k + ' at ' + t + ' is ' + out[k]);
    peakKick = Math.max(peakKick, out.kick); sumLevel += out.level; n++;
  }
  assert.ok(peakKick > 0.9);
  assert.ok(sumLevel / n > 0.3);
  // the quiet tail really is lower than the body in the file's own level
  const lv = (t) => energyAt(level, g, t, out).level;
  assert.ok(lv(70) > lv(132));
});

test('sectionState says where the time sits', () => {
  const secs = [{ t: 2, kind: 'intro', energy: 0.2 }, { t: 10, kind: 'drop', energy: 0.9 }];
  const o = {};
  sectionState(secs, 1, o); assert.equal(o.index, -1); assert.equal(o.next, 'intro'); assert.ok(Math.abs(o.until - 1) < 1e-9);
  sectionState(secs, 9, o); assert.equal(o.kind, 'intro'); assert.equal(o.next, 'drop'); assert.ok(Math.abs(o.until - 1) < 1e-9); assert.ok(Math.abs(o.since - 7) < 1e-9);
  sectionState(secs, 12, o); assert.equal(o.kind, 'drop'); assert.equal(o.until, Infinity); assert.equal(o.next, null);
});

test('checkLevel turns down what the page could not use', () => {
  assert.equal(checkLevel(null).ok, false);
  assert.equal(checkLevel({ format: 'other' }).ok, false);
  const copy = JSON.parse(JSON.stringify(level));
  copy.plan[0].az = FACE_LIMIT.azDeg + 1;   // round 6: a plan's own place may be anywhere on the video's face, no further
  assert.equal(checkLevel(copy).ok, false);
  const high = JSON.parse(JSON.stringify(level));
  high.plan[0].el = FACE_LIMIT.elDeg[1] + 1;
  assert.equal(checkLevel(high).ok, false);
  const c2 = JSON.parse(JSON.stringify(level));
  c2.grid.beats[5] = c2.grid.beats[4];
  assert.equal(checkLevel(c2).ok, false);
  const c3 = JSON.parse(JSON.stringify(level));
  c3.plan[0].cards[0].cutAt = c3.plan[0].popAt + 0.5;
  assert.equal(checkLevel(c3).ok, false);
});
