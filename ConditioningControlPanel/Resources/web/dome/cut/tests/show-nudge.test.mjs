// Lane COLLAGE: the beat nudge (show/nudge.js), the floor spiral's morph (show/spiral.js) and the floor seam.
import test from 'node:test';
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { nudgeShape, nudgeTau, createNudge, NUDGE_CHOICES, NUDGE_DEFAULT, NUDGE_M } from '../show/nudge.js';
import { createSpiralMorph, barTurn, SPIRAL_REST, spiralLook } from '../show/spiral.js';
import { floorFrag, MORPH_REST } from '../../air/floor.js';

test('the nudge option: off, soft, strong, soft by default; a few millimetres to about a centimetre', () => {
  assert.deepEqual([...NUDGE_CHOICES], ['off', 'soft', 'strong']);
  assert.equal(NUDGE_DEFAULT, 'soft');
  assert.equal(NUDGE_M.off, 0);
  assert.ok(NUDGE_M.soft >= 0.002 && NUDGE_M.soft <= 0.006);
  assert.ok(NUDGE_M.strong > NUDGE_M.soft && NUDGE_M.strong <= 0.012);
});

test('one push: nothing at the kick, its peak at tau, settled before the next beat', () => {
  for (const bpm of [80, 100, 128, 160]) {
    const beat = 60 / bpm, tau = nudgeTau(beat);
    assert.equal(nudgeShape(0, tau), 0);
    assert.ok(Math.abs(nudgeShape(tau, tau) - 1) < 1e-12);
    assert.ok(nudgeShape(tau * 0.5, tau) < 1 && nudgeShape(tau * 2, tau) < 1);
    assert.ok(nudgeShape(beat * 0.9, tau) < 0.03, `settled by nine tenths of a beat at ${bpm} BPM`);
    assert.ok(tau >= 0.035 && tau <= 0.07);
  }
});

test('the push follows the kick, grows on a drop, and is nothing when off or in low motion', () => {
  const peak = (choice, strength, low = 0, drop = 0) => {
    const n = createNudge();
    n.kick(strength, 0.47, choice, low, drop);
    let m = 0;
    for (let f = 0; f < 60; f++) { n.step(1 / 120); m = Math.max(m, n.metres()); }
    return m;
  };
  const soft = peak('soft', 1), strong = peak('strong', 1);
  assert.ok(soft > 0.003 && soft <= 0.0041, `soft ${soft}`);
  assert.ok(strong > soft * 1.8);
  assert.ok(peak('soft', 0.5) < soft);
  assert.ok(peak('soft', 1, 0, 1) > soft * 1.5, 'larger on a drop');
  assert.ok(peak('strong', 1, 0, 1) <= 0.0145, 'never much past a centimetre');
  assert.equal(peak('off', 1), 0);
  assert.equal(peak('soft', 1, 1), 0, 'none at low motion');
  assert.equal(peak('soft', 0.05), 0, 'a ghost of a kick pushes nothing');
});

test('kicks in a row never pile up past the cap, and the room comes back to rest', () => {
  const n = createNudge();
  let m = 0;
  for (let k = 0; k < 16; k++) {
    n.kick(1, 0.2, 'strong', 0, 1);
    for (let f = 0; f < 12; f++) { n.step(1 / 60); m = Math.max(m, n.metres()); }
  }
  assert.ok(m <= 0.008 * 1.8 * 1.6 + 1e-9);
  for (let f = 0; f < 120; f++) n.step(1 / 60);
  assert.equal(n.metres(), 0);
});

test('the floor spiral morphs with the section, turns with the bar, swells on the kick and blooms on a drop', () => {
  const sp = createSpiralMorph();
  const E = { kick: 0, build: 0, drop: 0 };
  const inp = { energy: E, section: { kind: 'drop', energy: 0.95 }, barPos: 0, beatS: 0.47, choice: 'soft', collage: 1, motion: 1, playing: true };
  for (let f = 0; f < 60 * 6; f++) { inp.barPos = f / 60 / 1.875; sp.step(1 / 60, inp); }
  assert.equal(sp.u.uArmA, spiralLook('drop').arms, 'the drop has its arm count after the cross-fade');
  assert.ok(sp.u.uTurns > SPIRAL_REST.turns + 0.2 && sp.u.uDuty > SPIRAL_REST.duty);
  const spun = sp.u.uSpin;
  assert.ok(spun > 0, 'it turned with the bars');
  assert.ok(spun < (6 * 4 * Math.PI) / 180, 'a few degrees a bar, never a spin');
  // the kick swells it
  E.kick = 1; sp.step(1 / 60, inp);
  assert.ok(sp.u.uSwell > 0.3);
  E.kick = 0; sp.step(1 / 60, inp);
  assert.equal(sp.u.uSwell, 0);
  // the drop blooms: a ring runs out from the centre
  E.drop = 1; sp.step(1 / 60, inp);
  assert.ok(sp.u.uBloom > 0.9 && sp.u.uBloomR < 0.05);
  for (let f = 0; f < 60; f++) sp.step(1 / 60, inp);
  assert.ok(sp.u.uBloomR > 0.1 && sp.u.uBloomR < 1);
  // a seek (the bar position jumps back) never spins the floor
  const before = sp.u.uSpin;
  inp.barPos = 0.1; sp.step(1 / 60, inp);
  assert.equal(sp.u.uSpin, before);
});

test('react off or no song: the floor eases back to the Hypnodrome own spiral; low motion halves the morph', () => {
  const sp = createSpiralMorph();
  const inp = { energy: { kick: 1, build: 1, drop: 0 }, section: { kind: 'drop', energy: 1 }, barPos: 0, beatS: 0.5, choice: 'off', collage: 1, motion: 1, playing: true };
  for (let f = 0; f < 600; f++) sp.step(1 / 60, inp);
  assert.equal(sp.u.uArmA, SPIRAL_REST.arms);
  assert.ok(Math.abs(sp.u.uTurns - SPIRAL_REST.turns) < 0.02 && sp.u.uSwell === 0);
  const full = createSpiralMorph(), low = createSpiralMorph();
  const a = { energy: { kick: 0, build: 0, drop: 0 }, section: { kind: 'break', energy: 0.3 }, barPos: 0, beatS: 0.5, choice: 'soft', collage: 1, motion: 1, playing: true };
  const b = { ...a, motion: 0.5 };
  for (let f = 0; f < 3000; f++) { full.step(1 / 60, a); low.step(1 / 60, b); }
  const dFull = SPIRAL_REST.turns - full.u.uTurns, dLow = SPIRAL_REST.turns - low.u.uTurns;
  assert.ok(Math.abs(dLow - dFull / 2) < 0.01, 'half the change in low motion');
  assert.ok(barTurn(1.25) > 1 && barTurn(1.6) === 2, 'the turn happens in the first half of the bar');
});

test('the floor seam: the default shader is the Hypnodrome floor character for character, the morph adds its uniforms', () => {
  // the hash of the floor's fragment shader as it was before the seam (feat/vr-cut a19e9a40a7)
  const hash = createHash('sha256').update(floorFrag(false)).digest('hex');
  assert.equal(hash, 'e4145d085e11ce4f99c99fcdd5d73a8fa2d2f53757d0b46f9ec50715923a4315');
  const m = floorFrag(true);
  for (const k of Object.keys(MORPH_REST)) assert.ok(m.includes(k), k);
  assert.ok(!floorFrag(false).includes('uArmA'));
});
