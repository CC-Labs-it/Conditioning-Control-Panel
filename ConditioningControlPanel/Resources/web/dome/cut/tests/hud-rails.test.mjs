// node --test dome/cut/tests/hud-rails.test.mjs   pass 23 (lane HUD): the ready signs he sees without looking: the
// charge rails on the picture's sides (hud/rails.js), the aim's ready tint and ring (play/readyAim.js) and the ready
// moment's one seam fork on that side (show/index.js through play/readyAim.js). No browser.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';
import { createCut, makeGrid } from '../core/contract.js';
import { STILL } from '../core/flow.js';
import { faceDeg } from '../sync/heart.js';
import { RAILS, railPlace, railLevel, pulseAt, floorCutEl, RAIL_BLUE, RAIL_ORANGE } from '../hud/rails.js';
import { READY_AIM, READY_SEAM, aimReady, readySeamAz, createReadyAim } from '../play/readyAim.js';
import { BOARD, boardPlace } from '../hud/board.js';

class Ctx2D {
  constructor(c) { this.canvas = c; this.font = ''; }
  measureText(s) { return { width: String(s).length * 20 }; }
  fillText() {}
}
for (const m of ['clearRect', 'fillRect', 'strokeText', 'drawImage', 'save', 'restore', 'beginPath', 'closePath', 'moveTo', 'lineTo', 'arc', 'arcTo', 'fill', 'stroke', 'clip']) Ctx2D.prototype[m] = function () {};
Ctx2D.prototype.createLinearGradient = () => ({ addColorStop() {} });
class FakeCanvas { constructor(w = 1, h = 1) { this.width = w; this.height = h; } getContext() { return new Ctx2D(this); } }
globalThis.OffscreenCanvas = FakeCanvas;
globalThis.document = globalThis.document || { createElement: () => new FakeCanvas() };

const here = path.dirname(fileURLToPath(import.meta.url));
const webRoot = path.resolve(here, '..', '..', '..');
registerHooks({ resolve(spec, ctx, next) { return spec.startsWith('/dtrh/') ? { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true } : next(spec, ctx); } });
const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const { mount } = await import('../hud/index.js');

// ---- where the rails hang ------------------------------------------------------------------------------------------
test('the rails hang just outside the picture\'s side edges, from its foot to its top edge, in front of its face', () => {
  for (const aspect of [9 / 16, 16 / 9]) {
    const f = faceDeg(aspect);
    const p = railPlace(f, 5);
    assert.ok(p.az - RAILS.wDeg / 2 > f.halfAz + 0.5, 'clear of the edge (aspect ' + aspect + ')');
    assert.ok(p.az < Math.max(f.halfAz + 2.5, RAILS.minAzDeg + 1e-9), 'and close beside it, or at the play field\'s side for a narrow picture');
    assert.ok(p.az >= RAILS.minAzDeg, 'pass 27: outside the cards\' play field');
    assert.ok(Math.abs((p.lo + p.hi) / 2 - (f.lo + f.hi) / 2) < 1e-9 && Math.abs(p.len - (f.hi - f.lo) * RAILS.lenShare) < 1e-9, 'pass 26: a short bar about the picture\'s middle');
    assert.equal(RAILS.lenShare, 0.65);   // pass 27: "lets make the bars on the side of the video larger"
    assert.ok(RAILS.wDeg >= 0.9 && RAILS.wDeg <= 1.1, 'pass 27 (the owner: "lets make the bars on the side of the video larger"): a degree wide (pass 26 half that)');
    // the bloom over the top stays beside the board (never over it) and the strip's foot stays clear of the waveform
    assert.ok(p.az - RAILS.quadDeg / 2 > BOARD.quadW / 2 + 0.5, 'beside the board: ' + (p.az - RAILS.quadDeg / 2).toFixed(2));
    assert.ok(RAILS.footPadDeg <= 0.5 && RAILS.topPadDeg <= 2.5);
    assert.ok(p.dist < 5 && p.dist > 4.6, 'in front of the picture, behind every target');
    // the board above and the rails beside never meet
    const b = boardPlace(f, 5);
    assert.ok(p.hi < b.el - BOARD.hDeg / 2);
  }
  assert.ok(Number.isFinite(railPlace(null, NaN).az), 'no face yet: the default picture');
});

// ---- what each rail shows ------------------------------------------------------------------------------------------
test('a rail fills with the charge, is full when ready, drains while its power-up runs; the laser\'s only once it exists', () => {
  const cut = { still: { ready: false, charge: 0.4, on: false, catching: false, left: 0 } };
  assert.deepEqual({ ...railLevel('left', cut, 0) }, { show: 1, fill: 0.4, ready: false, run: false });
  cut.still.charge = 1; cut.still.ready = true;
  assert.deepEqual({ ...railLevel('left', cut, 0) }, { show: 1, fill: 1, ready: true, run: false });
  cut.still.ready = false; cut.still.on = true; cut.still.left = STILL.beats / 2;
  assert.deepEqual({ ...railLevel('left', cut, 0) }, { show: 1, fill: 0.5, ready: false, run: true });
  cut.still.on = false; cut.still.catching = true; cut.still.charge = 0;
  assert.equal(railLevel('left', cut, 0).fill, 0, 'the catch-up: empty');
  assert.equal(railLevel('right', cut, 0).show, 0, 'no laser yet: no right rail');
  cut.laser = { ready: false, charge: 0.3, on: false, since: 0, until: 0 };
  assert.equal(railLevel('right', cut, 0).fill, 0.3);
  cut.laser.on = true; cut.laser.since = 10; cut.laser.until = 18;
  const r = railLevel('right', cut, 12);
  assert.equal(r.run, true); assert.equal(r.fill, 0.75);
  assert.equal(railLevel('right', cut, 18).fill, 0);
});

// ---- pass 25: the floor's cut --------------------------------------------------------------------------------------
test('pass 25: a bar starts where its line comes out of the dome floor, so its grip letter is never under the floor', () => {
  // the field's origin at the eye, 1.2 m over the floor (y 0), no tilt
  const m = new THREE.Matrix4().makeTranslation(0, 1.2, 0).elements;
  const want = Math.asin((0.05 - 1.2) / 4.95) * 180 / Math.PI;
  for (const side of [-1, 1]) {
    const k = floorCutEl(m, side, 16.8, -22, 32, 4.95, 0, 0.05);
    assert.ok(Math.abs(k - want) < 0.01, 'cut at ' + k.toFixed(2) + ' (want ' + want.toFixed(2) + ')');
  }
  assert.equal(floorCutEl(m, 1, 16.8, -5, 32, 4.95), -5, 'nothing hidden: the picture\'s foot');
  assert.equal(floorCutEl(m, 1, 16.8, -40, -30, 4.95), -30, 'all under: the top');
  assert.equal(floorCutEl(null, 1, 16.8, -22, 32, 4.95), -22, 'no room: the picture\'s foot');
  // a tilted field (the picture leans back): the cut moves with it
  const tilt = new THREE.Matrix4().makeTranslation(0, 1.2, 0).multiply(new THREE.Matrix4().makeRotationX(10 * Math.PI / 180)).elements;
  assert.ok(floorCutEl(tilt, 1, 16.8, -22, 32, 4.95) < want - 5, 'tilted up: more of the bar stands over the floor');
});

// ---- pass 25: the moment of ready ----------------------------------------------------------------------------------
test('pass 25: at the moment of ready a pulse climbs the bar, blooms at its top, and is done in about a second', () => {
  assert.deepEqual({ ...pulseAt(-1) }, { front: 0, band: 0, bloom: 0 });
  assert.ok(RAILS.pulseS >= 0.9 && RAILS.pulseS <= 1.3 && RAILS.climbS >= 0.3);
  let prev = -1, maxBloom = 0, bloomAt = 0;
  for (let a = 0; a <= RAILS.pulseS; a += 1 / 72) {
    const p = pulseAt(a);
    assert.ok(p.front >= prev - 1e-12, 'the front only climbs'); prev = p.front;
    if (p.bloom > maxBloom) { maxBloom = p.bloom; bloomAt = a; }
  }
  assert.ok(Math.abs(pulseAt(RAILS.climbS).front - 1) < 1e-9, 'at the top by climbS');
  assert.ok(pulseAt(0.1).band > 0.9 && pulseAt(0.1).bloom === 0, 'the band first');
  assert.ok(maxBloom > 0.95 && bloomAt >= RAILS.climbS - 0.1, 'then the bloom at the top');
  assert.equal(pulseAt(RAILS.pulseS + 0.01).bloom, 0); assert.ok(pulseAt(RAILS.pulseS - 1e-6).bloom < 0.01, 'and out smoothly');
  // the shader draws the grip letters and the drain's ghost, with no texture
  const src = fs.readFileSync(path.join(here, '..', 'hud', 'rails.js'), 'utf8');
  assert.ok(src.includes('glyphL(gp)') && src.includes('glyphR(gp)'), 'L and R at the foot');
  // the picture's sphere puts +az to the left (sync/heart.js PIC_VERT), so the letters' x must run against aU
  assert.ok(/vX = -aU \*/.test(src) && /float az = -aSide \* uAz \+ aU \* uHalfW/.test(src), 'the letters read the right way round');
  assert.ok(!/Texture|map:/.test(src.split('const VERT')[1]), 'no texture');
});

// ---- the aim -------------------------------------------------------------------------------------------------------
test('the aim: the left hand reads the Stillness, the right the Laser; the tint rises over 0.3 s and the colours are the rails\'', () => {
  const cut = { still: { ready: true, on: false, catching: false } };
  assert.equal(aimReady('left', cut), true);
  assert.equal(aimReady('right', cut), false, 'no laser: nothing');
  cut.laser = { ready: true, on: false };
  assert.equal(aimReady('right', cut), true);
  cut.laser.on = true; assert.equal(aimReady('right', cut), false, 'running: not ready any more');
  cut.still.on = true; assert.equal(aimReady('left', cut), false);
  cut.still.on = false; cut.laser.on = false;
  const a = createReadyAim();
  a.step(0.1, cut); assert.ok(a.k[0] > 0.3 && a.k[0] < 0.4, 'a third of the way at 0.1 s');
  a.step(0.25, cut); assert.equal(a.k[0], 1); assert.equal(a.k[1], 1);
  a.step(0.1, cut, false); assert.ok(a.k[0] < 1 && a.k[0] > 0.6, 'out of play: falls over 0.3 s');
  assert.ok(READY_AIM.riseS >= 0.3);
  // the colour (pass 24, lane CUES): toward blue for the left (the slow-mo), toward orange for the right (the Laser),
  // whatever the niche's second colour; the pointer takes the larger
  const out = [0, 0, 0], base = [255, 255, 255], laser = [140, 90, 255];
  a.step(1, cut);
  a.colour(0, laser, base, out); assert.ok(out[2] > 240 && out[0] < 120, 'blue');
  a.colour(1, laser, base, out); assert.ok(out[0] > 240 && out[2] < 100, 'orange, not the niche\'s second colour');
  // the rails' colours are the aim's (linear vs sRGB of the same hex, capped)
  assert.ok(RAIL_BLUE.b > RAIL_BLUE.g && RAIL_BLUE.g > RAIL_BLUE.r);
  assert.ok(RAIL_ORANGE.r > RAIL_ORANGE.g && RAIL_ORANGE.g > RAIL_ORANGE.b);
  assert.equal(READY_AIM.blue[2], 255); assert.equal(READY_AIM.orange[0], 255);
});

test('the aim ring sits at the aim point, its size an angle to the eye, steady when motion is low, and none when not ready', () => {
  const a = createReadyAim();
  const rings = [];
  const sprites = { ring: (...args) => rings.push(args) };
  const grid = makeGrid({ bpm: 120, offset: 0 });
  const eye = { x: 0, y: 0, z: 0 };
  assert.equal(a.ring(sprites, { x: 0, y: 0, z: -3 }, eye, 0, grid, 1, false), false, 'not ready: no ring');
  a.step(1, { still: { ready: true } });
  assert.equal(a.ring(sprites, { x: 0, y: 0, z: -3 }, eye, 0, grid, 1, true), true);
  assert.equal(a.ring(sprites, { x: 0, y: 0, z: -6 }, eye, 0, grid, 1, true), true);
  const deg = (r, d) => (Math.atan(r / d) * 180) / Math.PI;
  assert.ok(Math.abs(deg(rings[0][3], 3) - deg(rings[1][3], 6)) < 1e-6, 'the same angle near and far');
  assert.ok(deg(rings[0][3], 3) > 0.7 && deg(rings[0][3], 3) < 1.3, 'about a degree');
  assert.deepEqual(rings[0].slice(5, 8), READY_AIM.blue.slice(), 'blue for the left hand');
  // low motion: steady whatever the bar's phase
  const r1 = rings.length;
  a.ring(sprites, { x: 0, y: 0, z: -3 }, eye, 0, grid, 0.2, true); a.ring(sprites, { x: 0, y: 0, z: -3 }, eye, 0, grid, 1.1, true);
  assert.equal(rings[r1][3], rings[r1 + 1][3]);
});

// ---- the seam fork ---------------------------------------------------------------------------------------------------
test('the ready moment forks the seams once on that hand\'s side (left positive, as the shell\'s angles)', () => {
  const f = 0.3;
  assert.ok(readySeamAz(f, 'left') > f && readySeamAz(f, 'right') < f);
  assert.ok(Math.abs(readySeamAz(f, 'left') - f - (READY_SEAM.sideDeg * Math.PI) / 180) < 1e-12);
  assert.ok(READY_SEAM.strength < 1, 'soft: under a release strike');
  const src = fs.readFileSync(path.join(here, '..', 'show', 'index.js'), 'utf8');
  assert.ok(/\['charge', 'left'\], \['lasercharge', 'right'\]/.test(src), 'show/index.js hears both ready events');
  assert.ok(src.includes('flow.fork(READY_SEAM.strength, readySeamAz(frontAz(), hand)'), 'one fork, through the call');
});

test('the lines\' shader carries the tint per hand and the aim mark takes the ready colour (play/index.js, marked)', () => {
  const src = fs.readFileSync(path.join(here, '..', 'play', 'index.js'), 'utf8');
  assert.ok(src.includes('uniform vec4 uTint0; uniform vec4 uTint1; varying float vH;'));
  assert.ok(src.includes('lines.setReady(0, readyAim.k[0]'));
  assert.ok(src.includes('readyAim.colour(i, C.second, ac, _rac)'));
  assert.ok(src.includes("aimDot(h.dot, h.hand === 'left' ? 0 : 1)"));
});

// ---- mounted ---------------------------------------------------------------------------------------------------------
const dome = { preset: { palette: { accent: '#ff69b4', hot: '#ff1493', pale: '#ffe4f1', soft: '#e8c9ff', second: '#8a5cff' } }, on() { return () => {}; } };
const fakeSwitches = () => ({ option(n, c, f) { return f; }, onOption() { return () => {}; } });
async function setupHud(query = '', low = false) {
  const field = new THREE.Group();
  // pass 25: the room's world, its floor 1.2 m under the field's origin (the eye), the field leaning back 20 degrees
  const world = new THREE.Group(); world.add(field); field.position.y = 1.2; field.rotation.x = -20 * Math.PI / 180; world.updateMatrixWorld(true);
  const cut = createCut();
  const clock = { t: 0 };
  cut.setGrid(makeGrid({ bpm: 120, sections: [{ t: 0, kind: 'intro', energy: 0.4 }] }));
  cut.setTrack({ id: 'x', duration: 120, capS: null });
  cut.setClock(() => clock.t);
  const boot = { switches: fakeSwitches(), motion: { level: low ? 'low' : 'full' } };
  const h = await mount({ THREE, field, scene: field, world, dome, cut, boot, params: new URLSearchParams(query) });
  const run = (s, dt = 1 / 30) => { for (let i = 0; i < Math.round(s / dt); i++) { clock.t += dt; cut.tick(dt); h.frame(dt); } };
  return { h, cut, field, clock, run };
}

test('mounted: one draw for both rails in play, none out of play, none with board=off; the left fills, the ready pulse climbs', async () => {
  const { h, cut, run, field } = await setupHud();
  run(0.5);
  assert.equal(h.api.state().look.rails.draws, 0, 'out of play: nothing');
  cut.setPhase('play'); run(0.6);
  let r = h.api.state().look.rails;
  assert.equal(r.draws, 1); assert.equal(r.left.on, 1); assert.equal(r.right.on, 1, 'lane BLADE\'s cut.laser is there: the right rail too'); assert.equal(r.right.fill, 0);
  const mesh = field.getObjectByName('cut-hud-rails');
  assert.notEqual(mesh.material.blending, THREE.AdditiveBlending, 'never added light');
  assert.equal(r.tris, RAILS.rows * 2 * 2);
  assert.ok(r.place.footL >= 0 && Math.abs(r.place.footL - r.place.footR) < 0.01, 'pass 26: a short bar stands clear of the floor, both feet the same: ' + r.place.footL);
  cut.flowDev({ charge: true }); run(0.6);
  r = h.api.state().look.rails;
  assert.equal(r.left.fill, 1); assert.equal(r.left.ready, 1); assert.equal(r.readies, 1);
  assert.equal(r.moments, 1, 'pass 25: the moment of ready, once');
  assert.ok(r.left.moment >= 0 && r.left.moment < RAILS.pulseS, 'the pulse is running: ' + r.left.moment);
  run(0.6);
  r = h.api.state().look.rails;
  assert.equal(r.left.moment, -1, 'then a steady full bar'); assert.equal(r.left.fill, 1); assert.equal(r.moments, 1);
  // the slow-mo runs: the left bar drains from the top
  assert.equal(cut.stillStart('left'), true);
  run(0.3);
  const f0 = h.api.state().look.rails.left.fill;
  run(1.0);
  r = h.api.state().look.rails;
  assert.equal(r.left.run, 1); assert.ok(r.left.fill < f0 && r.left.fill > 0, 'draining: ' + f0 + ' -> ' + r.left.fill);
  cut.setMode('watch'); run(0.5);
  assert.equal(h.api.state().look.rails.draws, 0, 'no rails in a theater run');
  h.dispose();
  const off = await setupHud('board=off');
  off.cut.setPhase('play'); off.run(0.5);
  assert.equal(off.h.api.state().look.rails, null);
  assert.equal(off.field.getObjectByName('cut-hud-rails'), undefined);
  off.h.dispose();
});

// ---- PERF's finding: the board's words canvas uploads at most BOARD.textHz a second ---------------------------------
test('pass 23: while the score climbs every frame the board\'s words canvas is drawn at most 4 times a second, and not at all when nothing changes', async () => {
  const kit = await import('../../../dtrh/engine/xr/ui/index.js');
  const { createBoard } = await import('../hud/board.js');
  const clock = { ms: 0 };
  const parent = new THREE.Group();
  const b = createBoard({ THREE, kit, parent, createCanvas: (w, h) => new FakeCanvas(w, h), now: () => clock.ms });
  const cut = createCut();
  const v = { show: 1, size: 1, score: 0, t: 0, face: null, r: 5, tone: null, cut, low: 0, rate: 1, dev: {} };
  const step = (dt) => { clock.ms += dt * 1000; v.t += dt; b.frame(dt, v); };
  for (let i = 0; i < 30; i++) step(1 / 30);
  const r0 = b.stats().redraws;
  for (let i = 0; i < 90; i++) { v.score += 37; b.hit(true); if (i % 8 === 0) b.beat(v.t, true); step(1 / 30); }   // 3 s of hits
  const up = b.stats().redraws - r0;
  assert.equal(BOARD.textHz, 4);
  assert.ok(up <= 3 * BOARD.textHz + 1, 'uploads in 3 s: ' + up);
  assert.ok(up >= 3, 'the numbers still move: ' + up);
  for (let i = 0; i < 90; i++) step(1 / 30);   // the pour settles
  const r1 = b.stats().redraws;
  for (let i = 0; i < 90; i++) step(1 / 30);   // nothing changes
  assert.equal(b.stats().redraws, r1, 'no upload at rest');
  b.dispose();
});
