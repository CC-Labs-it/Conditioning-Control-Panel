// tests/juice.test.mjs - the spring press and the spawn IN/OUT (ui/juice.js), owner 2026-11-30 phone beta.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
globalThis.CSS ??= { supports: (p) => p === "scale" };
import {
  springAt, settleTime, springSamples, pressFrames, spawnFrames, outFrames, createPress, spawnKindFor, gentleLook,
  PRESS_DOWN, PRESS_UP, SPAWN_SPRING, GENTLE_DIM, GENTLE_SPAWN_MS, PRESS_CSS,
} from '../ui/juice.js';

const close = (a, b, eps = 1e-6) => assert.ok(Math.abs(a - b) < eps, `${a} vs ${b}`);
const sy = (f) => Number(String(f.scale).split(' ')[1] ?? f.scale);

test('a spring starts where it is told and ends on its target', () => {
  for (const sp of [PRESS_DOWN, PRESS_UP, SPAWN_SPRING]) {
    const s = { from: 0.3, v0: -2, to: 1, ...sp };
    const a = springAt(s, 0);
    close(a.x, 0.3); close(a.v, -2);
    const end = springAt(s, settleTime(s));
    assert.ok(Math.abs(end.x - 1) < 0.01);
  }
});

test('the closed form agrees with a small-step integration (velocity included)', () => {
  for (const sp of [PRESS_DOWN, PRESS_UP]) {
    const s = { from: 1, v0: 3, to: 0, ...sp };
    let x = s.from, v = s.v0;
    const dt = 1e-5;
    for (let t = 0; t < 0.2; t += dt) { const a = -sp.omega * sp.omega * (x - s.to) - 2 * sp.zeta * sp.omega * v; v += a * dt; x += v * dt; }
    const c = springAt(s, 0.2);
    assert.ok(Math.abs(c.x - x) < 1e-3, `${c.x} vs ${x}`);
    assert.ok(Math.abs(c.v - v) < 1e-2, `${c.v} vs ${v}`);
  }
});

test('the press: a quick squash down, an elastic release that overshoots once and settles', () => {
  const down = pressFrames({ to: 1 });
  const at70 = springAt(down.spring, 0.07).x;
  assert.ok(at70 > 0.85, `squash at 70 ms ${at70}`);
  assert.ok(down.ms <= 180, `down settles in ${down.ms} ms`);
  assert.ok(Math.max(...down.frames.map((f) => 1 - sy(f))) <= 0.1 + 1e-9, 'critically damped: never past the squash');
  const up = pressFrames({ from: 1, to: 0 });
  const stretch = Math.max(...up.frames.map(sy));
  assert.ok(stretch > 1.01 && stretch < 1.05, `stretch ${stretch}`);
  assert.ok(up.ms >= 250 && up.ms <= 600, `release ${up.ms} ms`);
  assert.equal(sy(up.frames.at(-1)), 1);
  assert.equal(up.frames.at(-1).translate, '0px 0px');
});

test('rapid presses blend: each leg starts from where the spring is, never from rest', () => {
  let t = 0;
  const made = [];
  const el = { animate(frames, opts) { const a = { frames, opts, cancel() { a.cancelled = true; } }; made.push(a); return a; } };
  const p = createPress(el, { now: () => t });
  p.down(); t = 40; p.up(); t = 83; p.down();
  assert.equal(made.length, 3);
  assert.ok(made[0].cancelled && made[1].cancelled && !made[2].cancelled, 'only the newest leg plays');
  // the third leg starts at the depth the second one had reached at 83 ms, not at 0 or 1
  const startDepth = (1 - sy(made[2].frames[0])) / 0.1;
  assert.ok(startDepth > 0.05 && startDepth < 0.99, `third leg starts at depth ${startDepth}`);
  assert.equal(made[2].opts.fill, 'forwards');
});

test('gentle visuals: a press is a dim, nothing moves, nothing bounces', () => {
  for (const [from, to] of [[0, 1], [1, 0], [0.4, 1]]) {
    const f = pressFrames({ from, to, gentle: true });
    for (const k of f.frames) {
      assert.deepEqual(Object.keys(k), ['opacity']);
      assert.ok(k.opacity >= GENTLE_DIM - 1e-9 && k.opacity <= 1);
    }
  }
  assert.equal(gentleLook(-0.3).opacity, 1, 'an overshoot below rest never brightens past 1');
  let t = 0;
  const made = [];
  const el = { animate(frames, opts) { const a = { frames, opts, cancel() {} }; made.push(a); return a; } };
  const p = createPress(el, { gentle: () => true, now: () => t });
  p.down(); t = 30; p.up();
  for (const a of made) for (const k of a.frames) assert.deepEqual(Object.keys(k), ['opacity']);
});

test('gentle visuals: a spawn and an out are fades only, the IN at least 300 ms', () => {
  for (const kind of ['pop', 'fade', 'rise']) {
    const f = spawnFrames(kind, { gentle: true });
    for (const k of f.frames) assert.deepEqual(Object.keys(k), ['opacity']);
    assert.ok(f.ms >= 300 && f.ms === GENTLE_SPAWN_MS);
  }
  for (const k of outFrames({ gentle: true }).frames) assert.deepEqual(Object.keys(k), ['opacity']);
});

test('a spawn pops from 0.6 with one overshoot and lands on 1, fully opaque', () => {
  const f = spawnFrames('pop');
  assert.equal(Number(f.frames[0].scale), 0.6);
  assert.equal(f.frames[0].opacity, 0);
  const peak = Math.max(...f.frames.map((k) => Number(k.scale)));
  assert.ok(peak > 1.02 && peak < 1.1, `peak ${peak}`);
  assert.equal(Number(f.frames.at(-1).scale), 1);
  assert.equal(f.frames.at(-1).opacity, 1);
  assert.ok(f.ms < 700);
  const bg = spawnFrames('fade');
  assert.deepEqual(bg.frames.map((k) => Object.keys(k).join()), ['opacity', 'opacity']);
});

test('the IN kind is read from the inline style alone', () => {
  assert.equal(spawnKindFor('div', 'position:fixed;inset:0;pointer-events:none;'), 'fade');
  assert.equal(spawnKindFor('canvas', 'position:absolute; width:100%; height:100%'), 'fade');
  assert.equal(spawnKindFor('div', 'position:absolute;left:20px;top:40px;width:60px;'), 'pop');
  assert.equal(spawnKindFor('div', 'position:absolute;left:0;top:0;transform:translate(30px,40px)'), 'fade');
  assert.equal(spawnKindFor('style', ''), null);
  assert.equal(spawnKindFor('audio', ''), null);
});

test('only transform-free properties move: keyframes carry scale, translate and opacity, never layout', () => {
  const all = [pressFrames({ to: 1 }), pressFrames({ from: 1, to: 0 }), spawnFrames('pop'), spawnFrames('rise'), spawnFrames('fade'), outFrames()];
  for (const f of all) for (const k of f.frames) for (const key of Object.keys(k)) assert.ok(['scale', 'translate', 'opacity', 'offset'].includes(key), key);
});

test('the main button hands its pressed movement to the spring', () => {
  assert.match(PRESS_CSS, /#btn\.down[^{]*\{ transform: none !important; \}/);
  const app = readFileSync(new URL('../ui/app.js', import.meta.url), 'utf8');
  assert.match(app, /mainPress\?\.down\(\)/);
  assert.match(app, /const release = \(\) => \{ el\.btn\.classList\.remove\('down'\); mainPress\?\.up\(\); \};/);
  assert.ok(!/getBoundingClientRect|offsetWidth/.test(app.slice(app.indexOf('function wireJuice'), app.indexOf('/** ctx.openLink only works'))), 'no layout read in the press wiring');
  assert.ok(springSamples({ from: 0, to: 1, ...PRESS_DOWN }).xs.length < 20);
});

test('ctx.el gives a fresh buy its IN on the default layer and on a named one, never inside its own parts or on reload', () => {
  const ctx = readFileSync(new URL('../ui/context.js', import.meta.url), 'utf8');
  assert.match(ctx, /if \(scope\.mounting && !scope\.restored && !\(parent && typeof parent === 'object'\)\) \{/);
});
