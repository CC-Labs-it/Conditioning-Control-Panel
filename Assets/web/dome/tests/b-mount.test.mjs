import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

/* Lane B (the air), the door: dome/air/index.js mount() with the vendored three.js (scene graph and maths only,
 * nothing drawn), a fake of the engine/xr/session.js contract, the real createDome() and a small media stand-in.
 * It proves the lifecycle (built on mount, freed on 'end' and dispose, built again on 'start'), the family
 * switches, the pop event and its haptic tick, the focus cap on payloads and the surfacing. Nothing here can say
 * how any of it looks or feels inside a headset. */

const here = path.dirname(fileURLToPath(import.meta.url));
const webRoot = path.resolve(here, '..', '..');
registerHooks({
  resolve(spec, ctx, next) {
    if (spec.startsWith('/dtrh/')) return { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true };
    return next(spec, ctx);
  },
});
if (!globalThis.window) { const w = new EventTarget(); Object.assign(w, { innerWidth: 1280, innerHeight: 720 }); globalThis.window = w; }
if (!globalThis.document) {
  const el = () => ({ style: { setProperty() {}, removeProperty() {} }, classList: { add() {}, remove() {}, toggle() {}, contains: () => false },
    appendChild(c) { return c; }, setAttribute() {}, addEventListener() {}, removeEventListener() {}, querySelector: () => null });
  globalThis.document = { createElement: el, documentElement: el(), body: el(), addEventListener() {}, querySelectorAll: () => [] };
}

const THREE = await import('../../dtrh/vendor/three/three.module.min.js');
const switches = await import('../../dtrh/engine/xr/switches.js');
const { createDome, ROOM } = await import('../core/state.js');
const { mount, FAMILIES } = await import('../air/index.js');

function stubCanvas(w, h) {
  const ctx = {
    font: '10px x', fillStyle: '', strokeStyle: '', globalAlpha: 1, lineWidth: 1, letterSpacing: '0px',
    measureText(s) { return { width: String(s).length * 6 }; },
    fillText() {}, drawImage() {}, stroke() {}, fill() {}, clearRect() {}, fillRect() {}, strokeRect() {},
    createLinearGradient() { return { addColorStop() {} }; }, createRadialGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arcTo() {}, arc() {}, closePath() {}, clip() {}, translate() {}, rotate() {}, scale() {},
    getImageData: () => ({ data: new Uint8ClampedArray(4) }), putImageData() {},
  };
  return { width: w, height: h, getContext: () => ctx };
}
const clock = { t: 1000, now: () => clock.t };

function fakeXr() {
  const subs = { start: new Set(), end: new Set(), frame: new Set(), button: new Set() };
  const rig = new THREE.Group();
  const head = new THREE.PerspectiveCamera(90, 1, 0.05, 100);
  head.position.set(0, ROOM.centreY, 0);
  const headLocked = new THREE.Group(), rigLocked = new THREE.Group();
  rig.add(head); rig.add(headLocked); rig.add(rigLocked);
  const hands = { left: new THREE.Group(), right: new THREE.Group() };
  for (const s of ['left', 'right']) { hands[s].userData.tracked = true; hands[s].userData.speed = 0; rig.add(hands[s]); }
  hands.left.position.set(-0.3, 1.0, -0.4); hands.right.position.set(0.3, 1.0, -0.4);
  const targets = [], buzz = [];
  return {
    presenting: true, rig, head, headLocked, rigLocked, hands, targets, buzz,
    on(ev, fn) { subs[ev].add(fn); return () => subs[ev].delete(fn); },
    emit(ev, arg) { for (const f of [...subs[ev]]) f(arg); },
    addRayTarget(t) { targets.push(t); return () => { const i = targets.indexOf(t); if (i >= 0) targets.splice(i, 1); }; },
    haptic(hand, intensity, ms) { buzz.push({ hand, intensity, ms }); return 1; },
    subs,
  };
}
function fakeRenderer() {
  const ctrls = [0, 1].map(() => { const g = new THREE.Group(); const line = new THREE.Line(new THREE.BufferGeometry(), new THREE.LineBasicMaterial()); line.scale.z = 2; g.add(line); return g; });
  return { xr: { getController: (i) => ctrls[i] }, ctrls };
}
function fakeMedia() {
  const out = new Set();
  let n = 0;
  return {
    out,
    async pick({ kind, count = 1 } = {}) { const r = []; for (let i = 0; i < count; i++) { const id = 'm' + (n++); out.add(id); r.push({ id, kind, url: 'https://ccp.assets/x/' + id + '.png', posterUrl: null, remote: false }); } return r; },
    release(id) { out.delete(id); },
  };
}
async function setup(search = '') {
  switches._reset(search);
  const scene = new THREE.Scene();
  const world = new THREE.Group();
  scene.add(world);
  const xr = fakeXr();
  scene.add(xr.rig);
  const renderer = fakeRenderer();
  const dome = createDome();
  const media = fakeMedia();
  const air = await mount({ THREE, renderer, scene, world, xr, dome, media, rand: (() => { let s = 5; return () => ((s = (s * 16807) % 2147483647) / 2147483647); })(),
    wordsRoute: false,
    effectsOptions: { createCanvas: stubCanvas, loadImage: (url, done) => done({ naturalWidth: 800, naturalHeight: 600, width: 800, height: 600 }),
      fieldFactory: () => ({ render() {} }), now: clock.now,
      bubbleOptions: { createCanvas: stubCanvas, loadImage: (url, done) => done({ naturalWidth: 256, naturalHeight: 256, width: 256, height: 256 }) } } });
  const run = (sec, dt = 1 / 60) => { for (let t = 0; t < sec; t += dt) { clock.t += dt * 1000; scene.updateMatrixWorld(true); xr.emit('frame', dt); } };
  return { scene, world, xr, renderer, dome, media, air, run };
}
const countMeshes = (root) => { let n = 0; root.traverse((o) => { if (o.isMesh) n++; }); return n; };

test('mount builds one instanced draw per family, hides the white rays, and frees everything on end and dispose', async () => {
  const s = await setup('');
  assert.equal(s.world.children.length, 5, 'floor, mist, dust, breath, bubbles under the world');
  assert.equal(s.xr.targets.length, 2, 'the bubbles are a ray target, and so are the flash pictures');
  s.run(0.5);
  assert.equal(s.renderer.ctrls[0].children[0].visible, false, 'the session ray drawn as a soft beam instead');
  const st = s.air.api.stats();
  assert.deepEqual(st.families, [...FAMILIES]);
  assert.equal(st.bubbles.live >= 1, true);
  s.xr.emit('end');
  assert.equal(s.world.children.length, 0);
  assert.equal(s.xr.targets.length, 0);
  assert.equal(s.renderer.ctrls[0].children[0].visible, true, 'the plain ray is handed back');
  s.xr.emit('start');
  assert.equal(s.world.children.length, 5, 'built again on a later start');
  s.air.dispose();
  assert.equal(s.world.children.length, 0);
  assert.equal(countMeshes(s.xr.rig), 0, 'nothing of the air is left in the rig');
  s.xr.emit('start');
  assert.equal(s.world.children.length, 0, 'a disposed air never comes back');
});

test('?off= switches a family off and the floor option is registered with its three looks', async () => {
  const s = await setup('?off=dust,bubbles,effects&opt=floor:rings');
  assert.equal(s.world.children.length, 3);
  assert.equal(s.xr.targets.length, 0);
  const opt = switches.listOptions().find((o) => o.name === 'floor');
  assert.deepEqual(opt.choices, ['weave', 'well', 'rings']);
  assert.equal(opt.value, 'rings');
  assert.equal(s.air.api.cycleFloor(), 'weave');
  s.air.dispose();
});

test('a pop emits the contract event with its point, payload and hand, and ticks that hand', async () => {
  const s = await setup('');
  s.run(4);
  const heard = [];
  s.dome.on('pop', (d) => heard.push(d));
  s.air.api.popNearestGaze('ray', 'left');
  assert.equal(heard.length, 1);
  const d = heard[0];
  assert.ok(Number.isFinite(d.point.x) && Number.isFinite(d.point.y) && Number.isFinite(d.point.z));
  assert.equal(d.by, 'ray');
  assert.equal(d.hand, 'left');
  assert.ok(typeof d.payload === 'string');
  assert.ok(s.xr.buzz.some((b) => b.hand === 'left'), 'the popping hand ticks');
  // swap and page tick softer, in the stick's hand
  const n = s.xr.buzz.length;
  s.dome.emit('stick', { hand: 'right', x: 1, y: 0 });
  s.dome.emit('swap', { id: 'a', dir: 1 });
  s.dome.emit('page', { origin: 'x' });
  assert.equal(s.xr.buzz.length, n + 2);
  assert.ok(s.xr.buzz.at(-1).hand === 'right' && s.xr.buzz.at(-1).intensity < 0.3);
  // the beat only past 0.6
  s.dome.setDepth(0.4); s.dome.emit('beat', { strength: 1 });
  assert.equal(s.xr.buzz.length, n + 2);
  s.dome.setDepth(0.8); s.dome.emit('beat', { strength: 1 });
  assert.equal(s.xr.buzz.length, n + 3);
  assert.equal(s.xr.buzz.at(-1).hand, 'both', 'one call for both hands');
  s.air.dispose();
});

test('a hand pushed into a bubble pops it', async () => {
  const s = await setup('');
  s.run(4);
  const b = s.air.api.parts.bubbles.field.list.find((x) => x.state === 'live');
  s.xr.hands.right.position.set(b.x, b.y, b.z);   // world and rig share their frame here
  const heard = [];
  s.dome.on('pop', (d) => heard.push(d));
  s.run(1 / 30);
  assert.ok(heard.some((d) => d.by === 'touch' && d.hand === 'right'));
  s.air.dispose();
});

test('every payload fires, a wash is one at a time, a watched tile caps the layer at half, and the surfacing quiets it', async () => {
  const s = await setup('?off=bubbles');   // no bubbles: no pop of its own takes a wash's place half way through
  s.run(0.2);
  const fx = s.air.api.parts.effects;
  for (const p of s.air.api.payloads) {
    for (let i = 0; i < 40 && fx.washBusy(); i++) s.run(0.5);   // a pop of its own may have started a wash
    s.run(1.2);                                                 // past the comfort clock's large-area window
    const got = s.air.api.fire(p);
    assert.equal(got, p);
    await new Promise((r) => setTimeout(r, 0));
    s.run(0.1);
  }
  const st = fx.stats();
  for (const p of s.air.api.payloads) assert.ok(st.fired[p] >= 1, p + ' fired: ' + JSON.stringify(st.fired));
  // one big effect at a time: the next one takes the last one's place, so a pop always fires the kind it showed
  s.run(1.2);
  assert.equal(s.air.api.fire('pink'), 'pink');
  s.run(1.2);
  assert.equal(s.air.api.fire('spiral'), 'spiral', 'a spiral over a pink wash');
  assert.equal(fx.presenter.state.holds.pink.ch.to, 0, 'the pink eases out under the spiral');
  assert.ok(fx.near.live() && fx.near.stats().look === 'near', 'the near spiral is up');
  s.run(1.2);
  assert.equal(s.air.api.fire('melt'), 'melt', 'a melt over the spiral');
  s.run(1.5);
  assert.ok(!fx.near.live(), 'the spiral has eased out under the melt');
  assert.ok(fx.presenter.state.holds.pink.ch.to > 0 && fx.presenter.state.holds.pink.melt, 'the melt holds');
  s.dome.setFocus({ id: 't1', kind: 'still', dir: { x: 0, y: 0, z: -1 }, distance: 6, pinned: false, media: null });
  s.run(2);
  assert.ok(Math.abs(fx.mul - 0.5) < 0.02, 'half strength while a tile is watched: ' + fx.mul);
  // wave 4: the layer's one door carries the pictures' strength (all of it by default), and the cap is put back on
  // what has no picture: the melt that holds here shows at half of its 0.5
  const pinkNow = () => fx.presenter.world.shells.pink.uniforms.uOpacity.value;
  assert.ok(Math.abs((1 - 0.85 * fx.presenter.state.surf.drain) - 1) < 0.03, 'the payload layer\'s door stays open for the pictures');
  assert.ok(Math.abs(pinkNow() - 0.25) < 0.02, 'and the melt keeps the cap: ' + pinkNow());
  switches.setOption('poppics', 'faint');
  s.run(2);
  assert.ok(Math.abs((1 - 0.85 * fx.presenter.state.surf.drain) - 0.5) < 0.03, 'poppics faint is wave 3: the whole layer at half');
  assert.ok(Math.abs(pinkNow() - 0.25) < 0.02, 'and the melt is where it was: ' + pinkNow());
  switches.setOption('poppics', 'plain');
  s.dome.setFocus(null);
  s.dome.surface();
  s.run(3.5);
  assert.ok(fx.mul < 0.02, 'gone with the surfacing');
  assert.equal(s.air.api.fire('subword'), null, 'nothing fires after the surfacing');
  s.air.dispose();
  assert.equal(s.media.out.size, 0, 'every picture is handed back');
});
