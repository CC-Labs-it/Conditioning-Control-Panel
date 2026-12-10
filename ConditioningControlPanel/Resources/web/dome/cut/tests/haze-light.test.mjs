// Lane HAZE: the light in the steam (haze/light.js) and the shell's share of it (sync/lights.js), no browser.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createLightPlay, restLight, lightAt, pulseAt, pulseR, slew, LIGHTS_CHOICES, LIGHTS_DEFAULT, LIGHTS, PULSE, SECTOR, FULL_RISE_S, HEAT } from '../haze/light.js';
import { hazeBus, heartPoint, HEART_DEFAULT } from '../haze/bus.js';
import { SCREENS } from '../sync/heart.js';

const E = (o = {}) => ({ level: 0.5, kick: 0, bass: 0, mid: 0, high: 0, snare: 0, hat: 0, build: 0, drop: 0, beatPhase: 0, barPhase: 0, section: 0.5, ...o });
const run = (p, seconds, e, opts = {}, fps = 90) => { for (let k = 0; k < seconds * fps; k++) p.step(1 / fps, e, opts); return p.L; };

test('the options: soft and rich, rich the default', () => {
  assert.deepEqual([...LIGHTS_CHOICES], ['soft', 'rich']);
  assert.equal(LIGHTS_DEFAULT, 'rich');
  assert.ok(LIGHTS.soft < LIGHTS.rich);
});

test('the kick: a pulse leaves the video and runs out past the player, then is gone', () => {
  const p = createLightPlay();
  run(p, 0.5, E());
  p.kick(1);
  const L = p.L;
  // at the start the light is at the video, not at the player 5 m away
  run(p, 0.02, E());
  assert.ok(pulseAt(L, 0.1) > pulseAt(L, 5));
  run(p, 5 / PULSE.speed - 0.02, E());
  assert.ok(pulseAt(L, 5) > 0.3, 'it reaches the player');
  assert.ok(pulseAt(L, 5) > pulseAt(L, 1));
  run(p, PULSE.life, E());
  assert.equal(pulseAt(L, 5), 0);
  assert.ok(Math.abs(pulseR(1) - PULSE.speed) < 1e-9);
});

test('the kick\'s refractory time: a second kick at once tops the first up instead of a new band', () => {
  const p = createLightPlay();
  run(p, 0.5, E());
  p.kick(0.4);
  run(p, 0.05, E());
  p.kick(0.9);
  const live = p.L.pulseAge.filter((a, i) => a < PULSE.life && p.L.pulseAmp[i] > 0).length;
  assert.equal(live, 1);
  assert.ok(Math.max(...p.L.pulseAmp) >= 0.9 - 1e-9);
});

test('the bass: a clear bright, then a dark recovery below rest, then rest', () => {
  const p = createLightPlay();
  run(p, 2, E({ bass: 0 }));
  const rest = lightAt(p.L, 3, 0.2, 1.5);
  run(p, 0.6, E({ bass: 1 }));
  assert.ok(p.L.bright > 0.6, 'bright ' + p.L.bright);
  const lit = lightAt(p.L, 3, 0.2, 1.5);
  assert.ok(lit > rest + 0.2);
  run(p, 0.5, E({ bass: 0 }));
  assert.ok(p.L.dark > 0.2, 'dark ' + p.L.dark);
  assert.ok(lightAt(p.L, 3, 0.2, 1.5) < rest, 'the recovery dips under rest');
  run(p, 6, E({ bass: 0 }));
  assert.ok(Math.abs(lightAt(p.L, 3, 0.2, 1.5) - rest) < 0.02, 'and settles');
});

test('no strobe: whole-field light rises no faster than the full range in 0.3 s', () => {
  const p = createLightPlay();
  run(p, 1, E());
  const dt = 1 / 90;
  let prev = { ...p.L };
  for (let k = 0; k < 90; k++) {
    p.step(dt, E({ bass: 1, build: 1, drop: 1, section: 1 }));
    for (const f of ['bright', 'gather', 'bloom', 'warm']) assert.ok(p.L[f] - prev[f] <= dt / FULL_RISE_S + 1e-9, f);
    prev = { ...p.L };
  }
  assert.ok(Math.abs(slew(0, 1, 0.1, 0.3) - 1 / 3) < 1e-9);
});

test('the hats light glints, a new set each hit; the snare lights one side, the next the other', () => {
  const p = createLightPlay();
  run(p, 0.5, E());
  const s0 = p.L.glintSeed;
  p.hat(1);
  assert.equal(p.L.glint, 1);
  assert.notEqual(p.L.glintSeed, s0);
  run(p, 0.5, E());
  assert.ok(p.L.glint < 0.05, 'the glint falls fast');
  p.snare(1);
  run(p, 0.1, E());
  const a1 = p.L.sectorAz;
  assert.ok(p.L.sector > 0.8);
  assert.ok(lightAt(p.L, 3, 0, a1) > lightAt(p.L, 3, 0, -a1) + 0.2, 'one side, not the other');
  run(p, 1.5, E());
  assert.ok(p.L.sector < 0.01);
  p.snare(1);
  assert.ok(Math.sign(p.L.sectorAz) === -Math.sign(a1), 'the next snare, the other side');
  assert.ok(Math.abs(a1) > SECTOR.width * 0.9, 'off the middle of the view');
});

test('a build gathers the light toward the video, a drop blooms the whole field and settles over a few bars', () => {
  const p = createLightPlay();
  run(p, 1, E());
  const nearRest = lightAt(p.L, 0.5, 1, 0), farRest = lightAt(p.L, 5, 0, 1);
  run(p, 2, E({ build: 1 }));
  assert.ok(lightAt(p.L, 0.5, 1, 0) > nearRest + 0.3, 'near the video brighter');
  assert.ok(lightAt(p.L, 5, 0, 1) < farRest - 0.1, 'far from it dimmer');
  run(p, 2, E({ build: 0 }));
  p.drop(1);
  run(p, 0.5, E({ drop: 1 }));
  assert.ok(p.L.bloom > 0.9);
  assert.ok(lightAt(p.L, 5, 0, 1) > farRest + 0.5);
  run(p, 0.3, E({ drop: 0.8 }));
  run(p, 1.2, E({ drop: 0.3 }));
  assert.ok(p.L.bloom > 0.25, 'still settling after a bar');
  run(p, 6, E({ drop: 0 }));
  assert.ok(p.L.bloom < 0.01);
});

test('the section moves the colours; low motion and soft lights halve the play; nothing moves before play', () => {
  const p = createLightPlay();
  run(p, 4, E(), { sectionKind: 'drop' });
  assert.ok(p.L.heat > 0.95);
  run(p, 4, E(), { sectionKind: 'break' });
  assert.ok(Math.abs(p.L.heat - HEAT.break) < 0.02);
  const full = createLightPlay(), low = createLightPlay(), soft = createLightPlay();
  for (const q of [full, low, soft]) run(q, 0.5, E());
  full.drop(1); low.drop(1); soft.drop(1);
  run(full, 0.4, E({ drop: 1 }));
  run(low, 0.4, E({ drop: 1 }), { motion: 0.5 });
  run(soft, 0.4, E({ drop: 1 }), { choice: 'soft' });
  const rest = lightAt(restLight(), 3, 0, 1);
  const up = (q) => lightAt(q.L, 3, 0, 1) - rest;
  assert.ok(Math.abs(up(low) - 0.5 * up(full)) < 0.06 * up(full) + 0.05, `low ${up(low)} full ${up(full)}`);
  assert.ok(up(soft) < up(full));
  const idle = createLightPlay();
  run(idle, 2, E({ bass: 1, build: 1, drop: 1 }), { playing: false });
  assert.equal(idle.L.bright, 0);
  assert.equal(idle.L.bloom, 0);
});

test('the bar breathes the shafts, fullest on the one', () => {
  const p = createLightPlay();
  p.step(0.01, E({ barPhase: 0 }));
  assert.ok(p.L.breath > 0.99);
  p.step(0.01, E({ barPhase: 0.5 }));
  assert.ok(p.L.breath < 0.01);
});

test('the bus: the default heart is the far screen, and the shell reads the same pulses (one picture)', () => {
  assert.equal(HEART_DEFAULT.r, SCREENS.far.r);
  assert.ok(Math.abs(HEART_DEFAULT.el - SCREENS.far.elDeg * Math.PI / 180) < 1e-9);
  const pt = heartPoint(HEART_DEFAULT);
  assert.ok(Math.abs(Math.hypot(pt.x, pt.y, pt.z) - 5) < 1e-9 && pt.z < 0 && pt.y > 0);
  assert.equal(hazeBus.light, null);
  const lights = readFileSync(new URL('../sync/lights.js', import.meta.url), 'utf8');
  assert.match(lights, /import \{ hazeBus \} from '\.\.\/haze\/bus\.js';/);
  assert.match(lights, /import \{ PULSE, SECTOR \} from '\.\.\/haze\/light\.js';/);
  assert.match(lights, /hazeBus\.video\.tex = /);
  assert.match(lights, /PULSE\.speed/);
  const look = readFileSync(new URL('../sync/look.js', import.meta.url), 'utf8');
  assert.match(look, /lights\.setHeart\(heart\.spans\.el, heart\.spans\.halfAz, heart\.spans\.halfEl, heart\.spans\.r, heart\.spans\.drop\);\s+\/\/ HAZE:/);
});

test('the shafts stand to the sides and overhead, never down over the strike zone, and fan out at the far steam', async () => {
  const { SHAFTS } = await import('../haze/shafts.js');
  assert.equal(SHAFTS.angles.length, SHAFTS.n);
  for (const a of SHAFTS.angles) for (const sw of [-1, 0, 1]) {
    assert.ok(Math.sin(a + SHAFTS.sway * sw) > -0.75, 'a beam pointing down at ' + a);
  }
  assert.ok(SHAFTS.endR >= 3, 'the beams end out in the far steam, not at the player');
  assert.ok(SHAFTS.w0 < 0.1, 'a beam leaves the picture as a point (no cap to see)');
});
