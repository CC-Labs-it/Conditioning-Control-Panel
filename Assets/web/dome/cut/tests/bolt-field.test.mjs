// Lane BOLT: the strikes (show/bolt.js): with the music, coloured by the room's tone, in a fixed ring of segments.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { computeLayout, bandsOf } from '../../shell/layout.js';
import { ROOM } from '../../core/state.js';
import { createCut } from '../core/contract.js';
import { seamGraph, createSeamFlow, SEAMS, SEAM_R, toneColours, intensity } from '../show/seams.js';
import { makeToneState } from '../show/bolt.js';

const graph = () => seamGraph(computeLayout('56', ROOM), bandsOf('56'));
const INP = { bandOff: (b) => 0.05 * b, amount: 1, motion: 1, beatS: 0.47 };
function field(seed = 7, section = 0.8) {
  const cut = createCut();
  cut.energy.section = section;
  const flow = createSeamFlow({ seed, cut, centreY: ROOM.centreY });
  flow.setGraph(graph());
  flow.step(1 / 72, INP);
  return { cut, flow };
}
const segsOf = (flow) => {
  const out = [];
  const { head, tail, look } = flow.arrays;
  for (let s = 0; s < flow.used; s++) {
    const i = s * 4;
    out.push({ hx: head[i], hy: head[i + 1], hz: head[i + 2], w: head[i + 3], tx: tail[i], ty: tail[i + 1], tz: tail[i + 2], hue: tail[i + 3], start: look[i], bright: look[i + 1], decay: look[i + 2], life: look[i + 3] });
  }
  return out;
};

test('each voice of the music strikes its own kind: hats crackle, a snare forks, a kick strikes, a drop storms', () => {
  const { flow } = field(3, 0.9);
  let hats = 0;
  for (let k = 0; k < 40; k++) { hats += flow.trickle(0.8, 0, 1) > 0 ? 1 : 0; flow.step(0.12, INP); }
  assert.ok(hats >= 10, 'hats that crackled: ' + hats);
  assert.ok(hats < 40, 'a hat sparks now and then, not every time');
  assert.equal(flow.stats().crackle, hats);
  const forkSegs = flow.pulse(0.9, 0, 1, 0);
  assert.ok(forkSegs > 10 && flow.stats().fork === 1, 'a fork: ' + forkSegs);
  flow.step(0.1, INP);
  assert.ok(flow.kick(0.9, 0, 1, 0) > 10 && flow.stats().strike === 1, 'a strike');
  // a strike runs farther than a fork, and a fork than a crackle (the segments each writes, over many seeds)
  const mean = (kind) => {
    let sum = 0;
    for (let s = 0; s < 12; s++) {
      const f = field(100 + s, 0.9).flow;
      sum += kind === 'kick' ? f.kick(1, 0, 1, 0) : kind === 'pulse' ? f.pulse(1, 0, 1, 0) : (f.trickle(1, 0, 1) || f.trickle(1, 0, 1) || f.trickle(1, 0, 1));
    }
    return sum / 12;
  };
  const mk = mean('kick'), mp = mean('pulse'), mt = mean('trickle');
  assert.ok(mk > mp && mp > mt, 'segments: strike ' + mk + ', fork ' + mp + ', crackle ' + mt);
  for (let k = 0; k < 120; k++) flow.step(1 / 60, INP);
  const before = flow.stats().strike;
  flow.flood(1, 1);
  for (let k = 0; k < 30; k++) flow.step(1 / 60, INP);
  assert.equal(flow.stats().storm, 1);
  assert.ok(flow.stats().strike - before >= SEAMS.storm[1] - 1, 'a drop sends several strikes: ' + (flow.stats().strike - before));
});

test('a snare forks and a kick branches: branches leave the main channel and die out', () => {
  const { flow } = field(5, 0.9);
  flow.kick(1, 0, 1, 0);
  const st = flow.stats();
  assert.ok(st.branches >= SEAMS.kinds.strike.forks[0], 'branches ' + st.branches);
  const segs = segsOf(flow);
  const top = Math.max(...segs.map((s) => s.bright));
  // the tips of the branches fade to almost nothing
  assert.ok(segs.some((s) => s.bright < 0.15 * top), 'tips die out');
  // the leader runs out from the root: later segments are reached later, within the kind's leader time and a bit
  const starts = segs.map((s) => s.start - flow.now);
  assert.ok(Math.min(...starts) >= -1e-9 && Math.max(...starts) <= SEAMS.kinds.strike.leader * 2.2 + 1e-6);
});

test('a strike strikes harder and more often in an intense section, and less at the low motion', () => {
  const count = (section, motion) => {
    const { flow } = field(9, section);
    const inp = { ...INP, motion };
    for (let k = 0; k < 40; k++) { flow.kick(0.8, 0, 1, 0); for (let f = 0; f < 18; f++) flow.step(1 / 72, inp); }
    return flow.stats();
  };
  const calm = count(0.55, 1), intense = count(0.95, 1), low = count(0.95, 0.5);
  assert.ok(intense.strike > calm.strike * 1.5, 'strikes calm ' + calm.strike + ', intense ' + intense.strike);
  assert.ok(low.segments < intense.segments * 0.8, 'low motion draws less: ' + low.segments + ' against ' + intense.segments);
  assert.equal(intensity(0.5), 0); assert.equal(intensity(0.95), 1);
});

test('a weak kick or a snare too soon after the last crackles instead', () => {
  const { flow } = field(2, 0.9);
  flow.kick(0.2, 0, 1, 0);
  assert.equal(flow.stats().strike, 0);
  flow.pulse(1, 0, 1, 0);
  flow.pulse(1, 0, 1, 0);
  assert.equal(flow.stats().fork, 1, 'the second snare in the same moment does not fork');
});

test('colours come from the room\'s tone and cross over as it changes, never cut', () => {
  const { cut, flow } = field(4);
  cut.tone = { index: 0, a: { r: 1, g: 0, b: 0 }, b: { r: 0, g: 0, b: 1 }, k: 1, since: 0 };
  flow.step(0.01, INP);
  assert.deepEqual(flow.colours.a, { r: 1, g: 0, b: 0 });
  assert.deepEqual(flow.colours.b, { r: 0, g: 0, b: 1 });
  cut.tone = { index: 1, a: { r: 0, g: 1, b: 0 }, b: { r: 1, g: 1, b: 0 }, k: 0, since: 1 };
  flow.step(0.01, INP);
  assert.deepEqual(flow.colours.a, { r: 1, g: 0, b: 0 }, 'k 0: still the old tone');
  cut.tone.k = 0.5;
  flow.step(0.01, INP);
  assert.ok(Math.abs(flow.colours.a.r - 0.5) < 1e-9 && Math.abs(flow.colours.a.g - 0.5) < 1e-9, 'halfway');
  cut.tone.k = 1;
  flow.step(0.01, INP);
  assert.deepEqual(flow.colours.a, { r: 0, g: 1, b: 0 });
  assert.deepEqual(flow.colours.b, { r: 1, g: 1, b: 0 });
  // a tone written in place (no new index) is followed as it moves
  cut.tone.a.r = 0.25;
  flow.step(0.01, INP);
  assert.equal(flow.colours.a.r, 0.25);
  // the contract's stand-in tone is the room's pink, so the bolts are pink before the tone lane writes one
  const s = toneColours(makeToneState(), createCut().tone);
  assert.deepEqual(s.a, createCut().tone.a);
  // and along a bolt the share runs from the a end toward the b end
  flow.kick(1, 0, 1, 0);
  const segs = segsOf(flow);
  assert.ok(segs.every((x) => x.hue >= 0 && x.hue <= 1));
  assert.ok(Math.min(...segs.map((x) => x.hue)) < 0.1 && Math.max(...segs.map((x) => x.hue)) > 0.6, 'the gradient runs along it');
});

test('the segments lie on the sphere just inside the tiles, and the shader times them from the strike', () => {
  const { flow } = field(6);
  flow.pulse(1, 0, 1, 0);
  for (const s of segsOf(flow)) {
    for (const [x, y, z] of [[s.hx, s.hy, s.hz], [s.tx, s.ty, s.tz]]) {
      assert.ok(Math.abs(Math.hypot(x, y - ROOM.centreY, z) - SEAM_R) < 1e-3);
    }
    assert.ok(s.life > s.decay && s.w > 0 && s.w <= 0.03);
  }
  assert.ok(flow.lit);
  for (let k = 0; k < 120; k++) flow.step(1 / 60, INP);
  assert.equal(flow.lit, false, 'dark again once the afterglow is gone');
  assert.equal(flow.alive(), 0);
});

test('the same seed and the same calls give the same bolts; another seed gives others', () => {
  const play = (seed) => {
    const { flow } = field(seed);
    flow.kick(1, 0, 1, 0); flow.step(0.2, INP); flow.pulse(0.9, 0, 1, 0); flow.trickle(1, 0, 1); flow.flood(1, 1);
    for (let k = 0; k < 20; k++) flow.step(1 / 60, INP);
    return Array.from(flow.arrays.head.slice(0, flow.used * 4));
  };
  assert.deepEqual(play(12), play(12));
  assert.notDeepEqual(play(12), play(13));
});

test('nothing allocates per frame: one fixed ring of segments, and no object, array or closure made in step', () => {
  const { flow } = field(8, 0.95);
  const { head, tail, look } = flow.arrays;
  for (let k = 0; k < 400; k++) { flow.kick(1, 0, 1, 0); flow.pulse(1, 0, 1, 0); flow.trickle(1, 0, 1); if (k % 50 === 0) flow.flood(1, 1); flow.step(1 / 72, INP); }
  assert.equal(flow.arrays.head, head); assert.equal(flow.arrays.tail, tail); assert.equal(flow.arrays.look, look);
  assert.equal(head.length, SEAMS.max * 4);
  assert.ok(flow.used <= SEAMS.max);
  // the frame's code makes nothing new: scan step's body (after its signature) and the draw's write
  const body = (fn) => { const src = fn.toString(); return src.slice(src.indexOf('{', src.indexOf('=>') > 0 ? src.indexOf('=>') : 0) + 1); };
  const makes = (src) => /\bnew\s|=>|\bfunction\b|[=(,:]\s*\{|[=(,:]\s*\[/.test(src.replace(/\/\/[^\n]*/g, ''));
  assert.equal(makes(body(flow.step)), false, 'step allocates');
  const draw = readFileSync(new URL('../show/boltDraw.js', import.meta.url), 'utf8');
  const write = draw.slice(draw.indexOf('function write(flow) {') + 22, draw.indexOf('\n  return {', draw.indexOf('function write(flow) {')));
  assert.ok(write.length > 200);
  assert.equal(makes(write), false, 'the draw\'s write allocates');
});

test('the old motes are gone: no mote, train or ring of the straight seams is left', () => {
  const src = readFileSync(new URL('../show/seams.js', import.meta.url), 'utf8') + readFileSync(new URL('../show/bolt.js', import.meta.url), 'utf8');
  assert.equal(/trainChoice|makeRandom|motes\b|kindOf/.test(src.replace(/\/\*[\s\S]*?\*\//g, '').replace(/\/\/[^\n]*/g, '')), false);
});
