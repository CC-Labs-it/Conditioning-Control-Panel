// Lane HOUSE (round 9): the room's own cues of the Deeper performance. The envelopes and the toy patterns
// (haze/cue.js), the steam's slew that keeps them soft (haze/light.js), the shake as a push of the room with one large
// seam strike (show/shake.js, show/bolt.js strike), the pink hold of the room's tone (sync/tone.js), and the drain's
// cap (sync/heart.js). Made-up cues only.
import test from 'node:test';
import assert from 'node:assert/strict';
import { createCueBank, bandEnv, hapticWave, PATTERNS, pinkIsWash, patternOf, CUE } from '../haze/cue.js';
import { createLightPlay, FULL_RISE_S, lightAt, restLight } from '../haze/light.js';
import { createShake, SHAKE } from '../show/shake.js';
import { createToneRoom, PINK_WHEEL, WHEEL, WHEEL_LIN, crossS } from '../sync/tone.js';
import { sharpShare } from '../sync/heart.js';
import { THEATER } from '../core/contract.js';
import { computeLayout, bandsOf } from '../../shell/layout.js';
import { ROOM } from '../../core/state.js';
import { createCut } from '../core/contract.js';
import { seamGraph, createSeamFlow } from '../show/seams.js';

const cue = (o) => ({ id: 's1', cue: 'drain', t: 10, at: 10, end: 20, k: 1, ramp: 0, text: null, pattern: null, ...o });
const stepFor = (bank, s, dt = 1 / 60) => { for (let i = 0; i < Math.round(s / dt); i++) bank.step(dt); };

test('a band eases in over its ramp (never quicker than 0.8 s), holds, and eases out after its cueend', () => {
  assert.equal(bandEnv(0, null, 0.8, 0.9), 0);
  assert.ok(bandEnv(0.4, null, 0.8, 0.9) > 0.3 && bandEnv(0.4, null, 0.8, 0.9) < 0.7);
  assert.equal(bandEnv(5, null, 0.8, 0.9), 1);
  assert.equal(bandEnv(5, 0.9, 0.8, 0.9), 0);
  const bank = createCueBank();
  bank.cue(cue({ ramp: 0 }));
  stepFor(bank, 0.4);
  assert.ok(bank.level('drain') < 0.75, 'no snap in: ' + bank.level('drain'));
  stepFor(bank, 0.5);
  assert.ok(bank.level('drain') > 0.99);
  const slow = createCueBank();
  slow.cue(cue({ ramp: 3, k: 0.5 }));
  stepFor(slow, 1.5);
  assert.ok(Math.abs(slow.level('drain') - 0.25) < 0.03, 'the authored ramp: half way at half its ramp ' + slow.level('drain'));
  stepFor(slow, 2);
  assert.ok(Math.abs(slow.level('drain') - 0.5) < 1e-6, 'k is the authored strength');
  bank.end({ id: 's1' });
  stepFor(bank, 0.45);
  const mid = bank.level('drain');
  assert.ok(mid > 0.2 && mid < 0.8, 'a fade, not a cut: ' + mid);
  stepFor(bank, 0.5);
  assert.equal(bank.level('drain'), 0);
  assert.equal(bank.count, 0, 'gone once faded');
});

test('a lane keeps only its own cues, under its own names; a long pink is a wash, a short one a pulse', () => {
  const bank = createCueBank({ take: (e) => (e.cue === 'pink' ? (pinkIsWash(e) ? 'wash' : 'pulse') : null) });
  assert.equal(bank.cue(cue({ cue: 'shake' })), null);
  assert.equal(bank.cue(cue({ id: 'a', cue: 'pink', t: 5, at: 5, end: 6.4 })).name, 'pulse');
  assert.equal(bank.cue(cue({ id: 'b', cue: 'pink', t: 5, at: 5, end: 6.5 })).name, 'wash');
  assert.equal(CUE.pink.washS, 1.5);
  bank.endAll();
  stepFor(bank, 2);
  assert.equal(bank.count, 0, 'a seek or a new run lets every cue fade');
});

test('the toy patterns: seven different simple envelopes, each 0..1; pulse beats no faster than 1.25 a second; climax climbs', () => {
  assert.equal(patternOf('Throb'), 'throb');
  assert.equal(patternOf('my own'), 'custom');
  const sample = (p) => Array.from({ length: 80 }, (_, i) => +hapticWave(p, i * 0.1, 8).toFixed(3));
  const shapes = PATTERNS.map(sample);
  for (const s of shapes) assert.ok(s.every((v) => v >= 0 && v <= 1));
  for (let i = 0; i < shapes.length; i++) for (let j = i + 1; j < shapes.length; j++) assert.notDeepEqual(shapes[i], shapes[j], PATTERNS[i] + ' vs ' + PATTERNS[j]);
  // pulse: count its peaks over ten seconds
  let peaks = 0;
  for (let t = 0.01; t < 10; t += 0.01) { const a = hapticWave('pulse', t - 0.01), b = hapticWave('pulse', t), c = hapticWave('pulse', t + 0.01); if (b > a && b >= c && b > 0.9) peaks++; }
  assert.ok(peaks <= 13, 'pulse peaks in 10 s: ' + peaks);
  assert.ok(hapticWave('climax', 7.5, 8) > hapticWave('climax', 1, 8) + 0.4, 'climax climbs to the end of its span');
  assert.equal(hapticWave('steady', 3), 0.8);
  const bank = createCueBank();
  bank.cue(cue({ cue: 'haptic', pattern: 'Steady', k: 0.5 }));
  stepFor(bank, 1);
  assert.ok(Math.abs(bank.level('haptic') - 0.4) < 1e-6, 'k times the envelope times the pattern');
});

test('the steam takes the cues through its slew: a haptic pulse can never strobe the field', () => {
  const play = createLightPlay();
  const E = { bass: 0, level: 0.5 };
  const bank = createCueBank();
  bank.cue(cue({ cue: 'haptic', pattern: 'throb', k: 1, end: 30 }));
  let worst = 0, top = 0, prev = 0;
  const dt = 1 / 72;
  for (let i = 0; i < 72 * 6; i++) {
    bank.step(dt);
    play.room({ glow: bank.level('haptic'), pink: 0, swell: 0 });
    const L = play.step(dt, E, { playing: true });
    worst = Math.max(worst, Math.abs(L.glow - prev) / dt);
    top = Math.max(top, L.glow);
    prev = L.glow;
  }
  assert.ok(worst <= 1 / FULL_RISE_S + 1e-6, 'the glow moves at most the full range in 0.3 s: ' + worst.toFixed(2));
  assert.ok(top > 0.4, 'and it still swells: ' + top.toFixed(2));
  // the light on the steam rises with the glow and a swell, and rests as it was with neither
  const rest = restLight();
  const base = lightAt(rest, 2, 0.5, 0);
  assert.ok(lightAt({ ...rest, glow: 1 }, 2, 0.5, 0) > base + 0.5);
  assert.ok(lightAt({ ...rest, swell: 1 }, 2, 0.5, 0) > base);
  assert.equal(lightAt({ ...rest, pink: 1 }, 2, 0.5, 0), base, 'pink is a colour, not more light');
  // nothing moves outside play
  play.room({ glow: 1, pink: 1, swell: 1 });
  for (let i = 0; i < 200; i++) play.step(dt, E, { playing: false });
  assert.equal(play.L.glow + play.L.pink + play.L.swell, 0);
});

test('the shake: the room pushed once, sized by k; a run inside two beats is one push; nothing in low motion', () => {
  const sh = createShake();
  assert.equal(sh.cue(1, 10, 0.5), 'push');
  let top = 0;
  for (let i = 0; i < 20; i++) top = Math.max(top, sh.step(1 / 72) && sh.metres());
  assert.ok(Math.abs(top - SHAKE.m) < SHAKE.m * 0.05, 'a full shake pushes about ' + SHAKE.m + ' m: ' + top);
  assert.equal(sh.cue(1, 10.4, 0.5), 'merged');
  assert.equal(sh.cue(0.5, 10.9, 0.5), 'merged', 'still inside two beats of the push');
  assert.equal(sh.cue(0.5, 11.01, 0.5), 'push', 'past two beats: a new push');
  assert.equal(sh.pushes, 2);
  assert.equal(sh.merged, 2);
  for (let i = 0; i < 120; i++) sh.step(1 / 72);
  assert.equal(sh.metres(), 0, 'it settles to nothing');
  const soft = createShake();
  soft.cue(0.2, 0, 0.5);
  let st = 0;
  for (let i = 0; i < 20; i++) { soft.step(1 / 72); st = Math.max(st, soft.metres()); }
  assert.ok(st < top * 0.5 && st >= SHAKE.m * SHAKE.floorK * 0.95, 'a weak shake pushes less, never nothing: ' + st);
  const low = createShake();
  assert.equal(low.cue(1, 0, 0.5, 1), null, 'low motion: no push');
  low.step(0.1);
  assert.equal(low.metres(), 0);
  low.clear();
  assert.equal(low.cue(1, 0.1, 0.5), 'push', 'a seek forgets the run');
});

test('one large seam strike fires with a shake, even right after a kick struck', () => {
  const cut = createCut();
  cut.energy.section = 0.8;
  const flow = createSeamFlow({ seed: 5, cut, centreY: ROOM.centreY });
  flow.setGraph(seamGraph(computeLayout('56', ROOM), bandsOf('56')));
  flow.step(1 / 72, { bandOff: () => 0, amount: 1, motion: 1, beatS: 0.47 });
  assert.ok(flow.kick(1, 0, 1, 0) > 0, 'a kick strikes');
  assert.equal(flow.stats().strike, 1);
  const made = flow.strike(1, 0, 1);
  assert.ok(made > 20, 'the shake\'s strike is a large one: ' + made);
  assert.equal(flow.stats().strike, 2, 'never refused by the kick gap');
});

test('a long pink band holds the room on the pink pair, crossing over its ramp, and lets go back to the section', () => {
  const tone = { index: -1, a: { r: 1, g: 0.41, b: 0.71 }, b: { r: 0.62, g: 0.36, b: 1 }, k: 1, since: 0 };
  const room = createToneRoom(tone);
  room.setSections([{ t: 0, kind: 'intro', energy: 0.2 }, { t: 30, kind: 'drop', energy: 1 }], 7);
  room.step(0, 0, 0.5);
  for (let t = 0; t < 2; t += 0.05) room.step(0, t, 0.5);
  const own = room.wheel();
  assert.notEqual(own, PINK_WHEEL, 'the made-up intro is not pink');
  assert.equal(WHEEL[PINK_WHEEL].id, 'pink');
  room.hold(PINK_WHEEL, 2);
  const ev = room.step(0, 3, 0.5);
  assert.ok(ev && ev.hold, 'a tone event marked hold');
  assert.equal(tone.index, 0, 'the section in force is unchanged');
  room.step(0, 4, 0.5);
  assert.ok(tone.k > 0.4 && tone.k < 0.6, 'half way through its two second ramp: ' + tone.k);
  room.step(0, 5.1, 0.5);
  assert.deepEqual(tone.a, WHEEL_LIN[PINK_WHEEL].a);
  room.step(1, 30, 0.5);   // a new section under the hold: still pink, no new event
  assert.equal(room.wheel(), PINK_WHEEL);
  assert.equal(tone.index, 1);
  room.hold(-1);
  const back = room.step(1, 31, 0.5);
  assert.ok(back && !back.hold, 'let go: back to the section\'s own pair');
  room.step(1, 32.1, 0.5);
  assert.notEqual(room.wheel(), PINK_WHEEL);
  assert.equal(crossS(1, 2), 0.5);
  // a faint band leans only a little: a fifth of the way from the section's own pair to pink
  const own1 = WHEEL_LIN[room.wheel()];
  room.hold(PINK_WHEEL, 1, 0.2);
  assert.ok(room.step(1, 40, 0.5), 'a lean is a new tone');
  room.step(1, 41.5, 0.5);
  const want = own1.a.r + (WHEEL_LIN[PINK_WHEEL].a.r - own1.a.r) * 0.2;
  assert.ok(Math.abs(tone.a.r - want) < 1e-9, 'leaned ' + tone.a.r + ' want ' + want);
  assert.equal(room.share, 0.2);
  room.hold(-1);
  room.step(1, 42, 0.5); room.step(1, 44, 0.5);
  assert.deepEqual(tone.a, own1.a, 'and back');
});

test('the drain and the melt never take more than the theater cap of the picture', () => {
  const bank = createCueBank();
  bank.cue(cue({ id: 'a', cue: 'drain', k: 1 }));
  bank.cue(cue({ id: 'b', cue: 'melt', k: 0.6 }));
  stepFor(bank, 3);
  const soften = THEATER.bandCap * Math.max(bank.level('drain'), bank.level('melt'));
  assert.ok(Math.abs(soften - THEATER.bandCap) < 1e-9);
  assert.ok(sharpShare(soften) >= 1 - THEATER.bandCap - 1e-9, 'the picture stays at least ' + (1 - THEATER.bandCap) + ' sharp');
  assert.ok(Math.abs(bank.level('melt') - 0.6) < 1e-9, 'melt warps by its own strength');
});

test('the contract\'s own cue payload (its start is t, not at) tells a long pink from a short one', () => {
  const cut = createCut();
  let t = 0;
  cut.setClock(() => t);
  cut.setShow([{ id: 'long', at: 1, end: 5, cue: 'pink', k: 0.5 }, { id: 'short', at: 6, end: 6.5, cue: 'pink', k: 0.5 }]);
  const bank = createCueBank({ take: (e) => (e.cue === 'pink' ? (pinkIsWash(e) ? 'wash' : 'pulse') : null) });
  const names = [];
  cut.on('cue', (e) => { const x = bank.cue(e); if (x) names.push(x.name); });
  cut.setPhase('play');
  for (t = 0; t <= 7; t += 0.1) cut.tick(0.1);
  assert.deepEqual(names, ['wash', 'pulse']);
});
