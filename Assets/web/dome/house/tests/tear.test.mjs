// Lane TEAR: a help panel's buttons light without a redraw of the panel (help/hot.js), the kit's test switches and
// the frame numbers the page sends home (framelog.js). Node proves the wiring with the real three.js and a stub
// canvas; whether the shifting is gone can only be seen by the owner in the headset.
import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

const here = path.dirname(fileURLToPath(import.meta.url));
const webRoot = path.resolve(here, '..', '..', '..');
registerHooks({
  resolve(spec, ctx, next) {
    if (spec.startsWith('/dtrh/')) return { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true };
    return next(spec, ctx);
  },
});

const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const kit = await import('../../../dtrh/engine/xr/ui/index.js');
const { createHouse } = await import('../contract.js');
const { mountHelp } = await import('../help/index.js');
const { createHot, WARM_EVERY } = await import('../help/hot.js');
const { tearFlags, bucketKey, createPoseCheck, createFrameLog, FRAMELOG } = await import('../framelog.js');

function stubCanvas(w, h) {
  const ctx = {
    font: '10px x', fillStyle: '', strokeStyle: '', globalAlpha: 1, lineWidth: 1, textAlign: 'left', textBaseline: 'alphabetic', shadowColor: '', shadowBlur: 0, shadowOffsetY: 0, moves: [],
    measureText(s) { return { width: String(s).length * 30 }; },
    fillText() {}, drawImage() {}, stroke() {}, fill() {}, clearRect() {}, fillRect() {}, strokeRect() {}, strokeText() {},
    createLinearGradient() { return { addColorStop() {} }; }, createRadialGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arcTo() {}, arc() {}, closePath() {}, clip() {},
    quadraticCurveTo() {}, translate(x, y) { ctx.moves.push([x, y]); }, rotate() {}, scale() {}, setTransform() {}, resetTransform() {},
  };
  return { width: w, height: h, getContext: () => ctx };
}
function memStore() { const m = new Map(); return { getItem: (k) => (m.has(k) ? m.get(k) : null), setItem: (k, v) => m.set(k, String(v)) }; }
function fakeXr() {
  const subs = {};
  const rig = new THREE.Group(), head = new THREE.PerspectiveCamera(90, 1, 0.05, 100), headLocked = new THREE.Group(), rigLocked = new THREE.Group();
  rig.add(head); rig.add(headLocked); rig.add(rigLocked);
  const targets = new Set();
  return { presenting: true, rig, head, headLocked, rigLocked, targets,
    on(ev, fn) { (subs[ev] || (subs[ev] = new Set())).add(fn); return () => subs[ev].delete(fn); },
    addRayTarget(t) { targets.add(t); return () => targets.delete(t); } };
}
function helpRig(tear) {
  const c = { t: 100 };
  const xr = fakeXr();
  const house = createHouse({ storage: memStore() });
  const help = mountHelp({ THREE, kit, house, dome: { on: () => () => {} }, xr, camera: new THREE.PerspectiveCamera(), createCanvas: stubCanvas, now: () => c.t,
    onFrame: () => () => {}, keyTarget: null, flatPointer: false, session: null, userAgent: '', tear });
  const run = (s, dt = 0.05) => { for (let k = 0; k < Math.round(s / dt); k++) { c.t += dt; help.frame(dt); } };
  const panelOf = (name) => { let m = null; xr.rig.traverse((o) => { if (o.name === name) m = o; }); return m; };
  return { c, xr, house, help, run, panelOf };
}
/** The options menu open and faded in: its mesh. */
function openOptions(r) {
  r.house.go('drift');
  r.help.openOptions('test');
  r.run(0.5);
  return { mesh: r.panelOf('house-help-options') };
}

test('the kit switches: off on the website, read from the address on the kit', () => {
  assert.deepEqual(tearFlags('?frames=1&t=t2&tear=nogrey'), { frames: true, label: 't2', old: false, grey: false });
  assert.deepEqual(tearFlags('?frames=1&t=t0&tear=old'), { frames: true, label: 't0', old: true, grey: true });
  assert.deepEqual(tearFlags(''), { frames: false, label: null, old: false, grey: true });
  assert.deepEqual(tearFlags('?frames=1&t=t0&tear=old,nogrey', { site: true }), { frames: false, label: 't0', old: false, grey: true }, 'never on the website');
  assert.equal(tearFlags('?t=<script>alert(1)').label, 'scriptal', 'the label is letters and digits, eight at most');
  assert.equal(bucketKey({ where: 'drift', paused: true, options: true }), 'drift/-/options');
  assert.equal(bucketKey({ where: 'drift', paused: true, card: 'c2' }), 'drift/-/card');
  assert.equal(bucketKey({ where: 'doors', screen: 'niche', paused: true }), 'doors/niche/held');
  assert.equal(bucketKey({ where: 'play', screen: null, paused: false }), 'play/-/run');
});

test('a ray coming onto an options row lights a quad of its own and never redraws the panel', () => {
  const r = helpRig({ hot: true, grey: true });
  const { mesh } = openOptions(r);
  const s0 = r.help.stats();
  assert.equal(s0.hot, true);
  const target = [...r.xr.targets].find((x) => x.object3D === mesh);
  assert.ok(target, 'the menu takes rays');
  const draws0 = s0.draws;
  // sweep the ray down the middle of the panel: every row is crossed, with the gaps between them
  for (let k = 0; k <= 60; k++) { target.onRay({ phase: 'hover', pointerId: 0, uv: { x: 0.5, y: 1 - k / 60 } }); r.run(0.05); }
  assert.equal(r.help.stats().draws, draws0, 'no draw of any help panel while the ray swept the rows');
  const quads = mesh.children.filter((o) => o.name === 'house-help-hot');
  assert.ok(quads.length >= 4, 'each row has its lit quad: ' + quads.length);
  for (const q of quads) { const hits = []; q.raycast(new THREE.Raycaster(), hits); assert.equal(hits.length, 0, 'a lit quad takes no ray'); assert.ok(q.renderOrder > mesh.renderOrder); }
  // resting on a row: exactly one quad shows; off the panel: none
  target.onRay({ phase: 'hover', pointerId: 0, uv: { x: 0.5, y: 0.5 } }); r.run(0.05);
  const lit = quads.filter((q) => q.visible).length;
  assert.ok(lit <= 1);
  target.onRay({ phase: 'leave', pointerId: 0 }); r.run(0.05);
  assert.equal(quads.filter((q) => q.visible).length, 0);
});

test('the old way (the kit\'s /t0) redraws the whole panel on every hover change, which is what the quads replace', () => {
  const r = helpRig({ hot: false, grey: true });
  const { mesh } = openOptions(r);
  assert.equal(r.help.stats().hot, false);
  const target = [...r.xr.targets].find((x) => x.object3D === mesh);
  const draws0 = r.help.stats().draws;
  for (let k = 0; k <= 60; k++) { target.onRay({ phase: 'hover', pointerId: 0, uv: { x: 0.5, y: 1 - k / 60 } }); r.run(0.05); }
  assert.ok(r.help.stats().draws - draws0 >= 6, 'redraws: ' + (r.help.stats().draws - draws0));
  assert.equal(mesh.children.filter((o) => o.name === 'house-help-hot').length, 0);
});

test('the pause grey shows while the room is held, and tear.grey false leaves it out', () => {
  for (const grey of [true, false]) {
    const r = helpRig({ hot: true, grey });
    r.house.go('drift');
    r.help.openOptions('test');
    r.run(1.5);
    let g = null;
    r.xr.rig.traverse((o) => { if (o.name === 'house-help-grey') g = o; });
    assert.ok(g, 'the grey is built');
    assert.equal(g.visible, grey);
    assert.equal(r.house.paused, true, 'the room is held either way');
  }
});

test('createHot: one draw of the panel, lit pictures warmed one at a time, drawn again only when told', () => {
  const panel = kit.createPanel({ THREE, width: 800, height: 400, createCanvas: stubCanvas, renderOrder: 1016 });
  const drawn = [];
  const mk = (i) => { const wd = kit.button({ x: 100, y: 50 + i * 100, w: 600, h: 80, label: 'row ' + i, onPress: () => {} }); wd.draw = () => drawn.push([i, wd.state.hover]); return panel.add(wd); };
  const rows = [mk(0), mk(1), mk(2)];
  const sentToGpu = [];
  const hot = createHot({ THREE, panel, widgets: rows, pad: 40, createCanvas: stubCanvas, upload: (t) => sentToGpu.push(t) });
  rows[1].state.hover = true;   // a ray already rests on a row when the panel first draws
  hot.frame(0);
  assert.equal(panel.draws, 1);
  assert.deepEqual(sentToGpu, [panel.mesh.material.map], 'the panel\'s picture is uploaded as it is drawn, before render');
  assert.deepEqual(drawn, [[0, false], [1, false], [2, false]], 'the panel\'s own picture shows no row lit');
  assert.equal(rows[1].state.hover, true, 'the row keeps its flag');
  drawn.length = 0;
  hot.frame(16);
  assert.deepEqual(drawn, [[1, true]], 'the lit picture is the row\'s own draw with hover on');
  const quad = panel.mesh.children[0];
  assert.equal(quad.visible, true);
  assert.equal(quad.material.map.image.width, 680); assert.equal(quad.material.map.image.height, 160);
  assert.deepEqual(quad.material.map.image.getContext().moves[0], [40 - 100, 40 - 150], 'drawn at the row\'s own place');
  assert.ok(Math.abs(quad.position.y - (0.5 - 190 / 400) * panel.heightM) < 1e-9 && Math.abs(quad.position.x) < 1e-9);
  for (let k = 0; k < WARM_EVERY * 3; k++) hot.frame(32 + k);
  assert.equal(hot.stats().lit, 3, 'the other rows were warmed meanwhile');
  assert.equal(sentToGpu.length, 4, 'and each lit picture was uploaded as it was made');
  assert.equal(hot.stats().on, 1);
  assert.equal(panel.draws, 1, 'still one draw of the panel');
  rows[1].state.hover = false; hot.frame(500);
  assert.equal(hot.stats().on, 0);
  hot.invalidate(); hot.frame(600);
  assert.equal(panel.draws, 2, 'a real change draws the panel again');
  assert.equal(panel.mesh.children.length, 0, 'and the lit pictures are made again');
  panel.dispose();
  assert.equal(hot.stats().on, 0);
});

const M = (x = 0, y = 0, z = 0) => ({ elements: [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, x, y, z, 1] });
test('the pose check counts a head drawn with another pose, the grey off the head, one eye alone, a held room that moves', () => {
  const pc = createPoseCheck();
  const cam = (x) => ({ matrixWorld: M(x), cameras: [{ matrixWorld: M(x - 0.03) }, { matrixWorld: M(x + 0.03) }] });
  const head = (x) => ({ matrixWorld: M(x) });
  const grey = (x) => ({ visible: true, matrixWorld: M(x) });
  const card = { matrixWorld: M(0, 1, -1) };
  for (let k = 0; k < 10; k++) pc.check({ xrCam: cam(k * 0.01), head: head(k * 0.01), grey: grey(k * 0.01), world: { matrixWorld: M() }, held: true, roots: [{ key: 'card', o: card, open: true }] });
  assert.deepEqual(pc.drain(), { frames: 10, headStale: 0, greyOff: 0, eyeApart: 0, worldMoved: 0, panelMoved: 0 }, 'a clean turn of the head');
  pc.check({ xrCam: cam(0.2), head: head(0.19), grey: grey(0.19), world: { matrixWorld: M(0.01) }, held: true, roots: [{ key: 'card', o: { matrixWorld: M(0.1, 1, -1) }, open: true }] });
  const one = pc.drain();
  assert.equal(one.headStale, 1); assert.equal(one.worldMoved, 1); assert.equal(one.panelMoved, 1); assert.equal(one.greyOff, 0);
  pc.check({ xrCam: cam(0.2), head: head(0.2), grey: grey(0.25), world: { matrixWorld: M(0.02) }, held: false });
  assert.deepEqual(pc.drain(), { frames: 1, headStale: 0, greyOff: 1, eyeApart: 0, worldMoved: 0, panelMoved: 0 }, 'a running room may turn');
  pc.check({ xrCam: { matrixWorld: M(0.3), cameras: [{ matrixWorld: M(0.27) }, { matrixWorld: M(0.23) }] }, head: head(0.3) });
  assert.equal(pc.drain().eyeApart, 1);
});

function fakeBoot() {
  const calls = { tags: [], drains: 0, gpu: 0 };
  return { calls, frameTag: (k) => calls.tags.push(k), framesDrain: () => { calls.drains++; return { 'drift/-/run': { n: 288, period: [0, 0, 280, 2, 6, 0, 0, 0, 0] } }; },
    gpuTimer: () => { calls.gpu++; return false; }, xrInfo: () => ({ rate: 72, w: 4032, h: 2112, foveation: 1, depthIgnored: true }),
    turnState: () => ({ yaw: Math.PI / 6, by: 'gaze', motion: 'full' }) };
}
test('the frame log sends a line of numbers every few seconds while a session presents, and never without the switch', async () => {
  const sent = [];
  const boot = fakeBoot();
  let t = 1000;
  const st = { where: 'drift', screen: null, paused: false, options: false, card: null, speed: 1 };
  let draws = 3;
  const log = createFrameLog({ flags: tearFlags('?frames=1&t=t1'), boot, state: () => st, help: () => ({ draws, devices: 0, hot: true, grey: true }),
    post: (body) => { sent.push(JSON.parse(body)); return 204; }, now: () => t });
  assert.equal(log.on, true);
  log.frame(0.014, false);
  assert.equal(boot.calls.tags.length, 0, 'nothing on the flat page');
  for (let k = 0; k < 72 * 9; k++) { t += 13.9; if (k === 400) { st.paused = true; st.options = true; st.speed = 0; draws += 2; } log.frame(0.0139, true); }
  await new Promise((r) => setTimeout(r, 5));
  assert.equal(sent.length, 2, 'one line every ' + FRAMELOG.everyS + ' s');
  assert.equal(boot.calls.gpu, 1);
  assert.equal(boot.calls.tags[0], 'drift/-/run'); assert.equal(boot.calls.tags.at(-1), 'drift/-/options');
  const [a, b] = sent;
  assert.equal(a.t, 't1'); assert.equal(a.seq, 0); assert.equal(b.seq, 1); assert.equal(a.key, 'drift/-/run'); assert.equal(b.key, 'drift/-/options');
  assert.equal(a.xr.rate, 72); assert.equal(a.buckets['drift/-/run'].n, 288); assert.equal(a.room.yawDeg, 30); assert.equal(a.room.by, 'gaze'); assert.equal(b.room.speed, 0);
  assert.equal(a.help.draws, 3, 'the draws so far on the first line'); assert.equal(b.help.draws, 2, 'then the draws since the last line');
  assert.deepEqual(Object.keys(a.pose), ['frames', 'headStale', 'greyOff', 'eyeApart', 'worldMoved', 'panelMoved']);
  assert.equal(/https?:|\/\//.test(JSON.stringify(sent)), false, 'no address in a line');
  log.frame(0.014, false);   // the session ends: one last line
  await new Promise((r) => setTimeout(r, 5));
  assert.equal(sent.length, 3);
  assert.equal(boot.calls.tags.at(-1), null);

  const off = createFrameLog({ flags: tearFlags('?t=t1'), boot: fakeBoot(), state: () => st, post: () => { throw new Error('never'); } });
  assert.equal(off.on, false);
  for (let k = 0; k < 600; k++) off.frame(0.0139, true);
});

test('a server that does not know the path is asked twice and then left alone', async () => {
  let posts = 0, t = 0;
  const log = createFrameLog({ flags: tearFlags('?frames=1'), boot: fakeBoot(), state: () => ({ where: 'doors', screen: 'doors' }), post: () => { posts++; return 404; }, now: () => t });
  for (let k = 0; k < 72 * 30; k++) { t += 13.9; log.frame(0.0139, true); await null; await null; await null; }
  assert.equal(posts, FRAMELOG.giveUpAfter);
  assert.equal(log.stats().dead, true);
});
