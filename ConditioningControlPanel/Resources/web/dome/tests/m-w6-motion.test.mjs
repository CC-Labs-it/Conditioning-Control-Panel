// Wave 6, lane MOTION: the low motion setting. Where the choice comes from, how it is stored, told and eased; the
// Motion row in the A-button menu; the gaze turn refused in low and the stick's step; and each family's low numbers
// against its full ones (the bubbles, the floor, the mist, the dust, the tiles, the watched tile, a swap, a page and
// the menu's own grow). The vendored three.js runs the scene graph and maths only; nothing is drawn, so nothing here
// can say how low motion feels inside the headset.
import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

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
const M = await import('../core/motion.js');
const { motionLevel, setMotionLevel } = await import('../../dtrh/shared/motion.js');
const { createDome, ROOM, DEPTH_START } = await import('../core/state.js');
const { createMenuState, ROWS } = await import('../menu/state.js');
const { itemsFor, openGrowFrom, MENU } = await import('../menu/index.js');
const T = await import('../core/turn.js');
const C = await import('../air/curves.js');
const { createBubbleField } = await import('../air/bubbles.js');
const { createFloor } = await import('../air/floor.js');
const { createMist } = await import('../air/mist.js');
const { createDust } = await import('../air/dust.js');
const { pictureDrift, HERO, HERO_LOW } = await import('../shell/tiles.js');

function memStore(init = {}) {
  const m = new Map(Object.entries(init));
  return { getItem: (k) => (m.has(k) ? m.get(k) : null), setItem: (k, v) => m.set(k, String(v)), map: m };
}
function seeded(seed = 7) { let s = seed >>> 0; return () => { s = (s * 1664525 + 1013904223) >>> 0; return s / 4294967296; }; }
const near = (a, b, eps = 1e-9) => Math.abs(a - b) <= eps;
const DEG = Math.PI / 180;

// ------------------------------------------------------------------ the choice
test('the resolve order: the address, then the stored choice, then the system\'s reduced motion, else full', () => {
  assert.deepEqual(M.resolveMotion({}), { level: 'full', by: 'default' });
  assert.deepEqual(M.resolveMotion({ systemReduced: true }), { level: 'low', by: 'system' });
  assert.deepEqual(M.resolveMotion({ stored: 'full', systemReduced: true }), { level: 'full', by: 'stored' }, 'a stored full beats the system');
  assert.deepEqual(M.resolveMotion({ stored: 'low' }), { level: 'low', by: 'stored' });
  assert.deepEqual(M.resolveMotion({ search: '?motion=full', stored: 'low', systemReduced: true }), { level: 'full', by: 'address' });
  assert.deepEqual(M.resolveMotion({ search: '?a=1&motion=LOW', stored: 'full' }), { level: 'low', by: 'address' });
  assert.deepEqual(M.resolveMotion({ search: '?motion=fast', stored: 'nonsense' }), { level: 'full', by: 'default' }, 'anything else is ignored');
  assert.deepEqual([...M.MOTION_CHOICES], ['full', 'low']);
  assert.equal(M.MOTION_KEY, 'dome.motion.v1');
  assert.deepEqual({ ...M.LEVEL_OF }, { full: 'full', low: 'reduced' });
});

test('createMotion sets the shared level, tells the first choice, stores a change at once and never stores the address', () => {
  const dome = createDome();
  const heard = [];
  dome.on('motion', (e) => heard.push(e));
  const store = memStore();
  const m = M.createMotion({ dome, search: '?motion=low', storage: store, systemReduced: false, now: () => 0 });
  assert.equal(m.level, 'low');
  assert.equal(motionLevel(), 'reduced', 'low sets the shared level reduced');
  assert.deepEqual(heard, [{ level: 'low', first: true, by: 'address' }]);
  assert.equal(store.map.size, 0, 'the address is never stored');
  assert.equal(m.set('low'), false, 'the same choice changes nothing');
  assert.equal(store.getItem(M.MOTION_KEY), 'low', '... but is stored, as the menu picked it');
  assert.equal(m.set('full', 'menu'), true);
  assert.equal(motionLevel(), 'full');
  assert.equal(store.getItem(M.MOTION_KEY), 'full');
  assert.deepEqual(heard.at(-1), { level: 'full', first: false, by: 'menu' });
  assert.equal(m.set('sideways'), false, 'an unknown choice is refused');
  // the next page load reads the stored choice
  const again = M.createMotion({ storage: store, search: '', systemReduced: true, now: () => 0 });
  assert.equal(again.level, 'full'); assert.equal(again.by, 'stored');
  setMotionLevel('full');
});

test('a switch eases every family over about a second along an S-curve, and a switch back mid-way starts from where it is', () => {
  let t = 0;
  const m = M.createMotion({ storage: null, search: '', systemReduced: false, now: () => t, setLevel: () => {} });
  assert.equal(m.k(), 1); assert.equal(m.low(), 0);
  m.set('low');
  assert.equal(m.k(), 1, 'no jump at the switch');
  t = 250; const q = m.k();
  t = 500; assert.ok(near(m.k(), 0.75), 'half way there at half a second: ' + m.k());
  assert.ok(q > 0.9 && q < 1, 'slow at first (an S-curve): ' + q);
  t = 1000; assert.equal(m.k(), M.LOW_SCALE, 'low after a second');
  assert.equal(M.LOW_SCALE, 0.5, '"less" is about half, never a fifth');
  t = 1500; m.set('full');
  t = 2000; const mid = m.low();
  m.set('low');
  assert.ok(near(m.low(), mid), 'switching back mid-way starts from where it was');
  t = 3000; assert.equal(m.low(), 1);
  setMotionLevel('full');
});

test('the module getters answer full when nothing is installed, and the installed instance when it is', () => {
  M.uninstallMotion();
  assert.equal(M.motionK(), 1); assert.equal(M.lowShare(), 0); assert.equal(M.isLow(), false); assert.equal(M.domeMotion(), null);
  const inst = M.installMotion({ storage: null, search: '?motion=low', systemReduced: false, now: () => 0, setLevel: () => {} });
  assert.equal(M.domeMotion(), inst);
  assert.equal(M.motionK(), 0.5); assert.equal(M.lowShare(), 1); assert.equal(M.isLow(), true);
  M.uninstallMotion();
});

// ------------------------------------------------------------------ the menu row
test('the Motion row sits after Tilt; the stick and the trigger both flip it, it is stored at once and told by menu', () => {
  assert.equal(ROWS.findIndex((r) => r.id === 'motion'), ROWS.findIndex((r) => r.id === 'tilt') + 1);
  const dome = createDome();
  const store = memStore();
  let t = 0;
  const heard = [];
  dome.on('motion', (e) => heard.push(e));
  const mo = M.createMotion({ dome, storage: store, search: '', systemReduced: false, now: () => t, setLevel: () => {} });
  const menu = createMenuState({ dome, motion: () => mo });
  menu.onButton({ hand: 'right', name: 'a', pressed: true });
  const R = ROWS.findIndex((r) => r.id === 'motion');
  menu.select(R);
  let item = itemsFor(menu.view())[R];
  assert.equal(item.text, 'Motion');
  assert.match(item.sub, /full/);
  assert.ok(menu.onStick({ hand: 'right', dir: 'right' }));
  assert.equal(mo.level, 'low'); assert.equal(store.getItem(M.MOTION_KEY), 'low');
  assert.deepEqual(heard.at(-1), { level: 'low', first: false, by: 'menu' });
  item = itemsFor(menu.view())[R];
  assert.match(item.sub, /low/);
  assert.ok(menu.onStick({ hand: 'right', dir: 'left' }), 'either way changes it: two choices in a ring');
  assert.equal(mo.level, 'full');
  assert.ok(menu.trigger(R), 'the trigger flips it too');
  assert.equal(mo.level, 'low'); assert.equal(store.getItem(M.MOTION_KEY), 'low');
  assert.equal(menu.open, true, 'and the menu stays open');
  const none = createMenuState({ dome: createDome(), motion: () => null });
  assert.equal(itemsFor(none.view())[R].sub, 'not here');
});

test('the menu\'s own grow as it opens is half as big in low', () => {
  assert.equal(openGrowFrom(1), MENU.growFrom);
  assert.ok(near(1 - openGrowFrom(0.5), (1 - MENU.growFrom) / 2));
});

// ------------------------------------------------------------------ the turn
test('in low the gaze turn is refused whatever the turn option says, and the stick turns in 30 degree steps', () => {
  assert.deepEqual(T.turnPlan('full'), { gaze: true, stick: 'glide' });
  assert.deepEqual(T.turnPlan('low'), { gaze: false, stick: 'step' });
  // the head turned 60 degrees left, held for 4 s: in full the room comes round, in low nothing moves
  const fwd = { x: -Math.sin(60 * DEG), y: 0, z: -Math.cos(60 * DEG) };
  for (const [motion, moves] of [['full', true], ['low', false]]) {
    for (const mode of ['slow', 'faster']) {
      const tr = T.createTurn();
      const plan = T.turnPlan(motion);
      for (let i = 0; i < 360; i++) tr.step(1 / 90, { fwd, tilt: 0, gazeOk: plan.gaze, stickOk: plan.stick === 'glide', mode, stick: { x: 1, y: 0 } });
      if (moves) assert.ok(Math.abs(tr.yaw) > 0.5, motion + ' ' + mode + ': it turns');
      else assert.equal(tr.yaw, 0, motion + ' ' + mode + ': nothing turns the view on its own, and the held stick does not glide');
    }
  }
  // one flick, one step
  const L = { hand: 'left', dir: 'left' }, Rr = { hand: 'left', dir: 'right' };
  assert.ok(near(T.flickStep(L, null, 'low'), 30 * DEG));
  assert.ok(near(T.flickStep(Rr, null, 'low'), -30 * DEG), 'a push right turns the view right');
  assert.equal(T.flickStep(L, null, 'full'), 0, 'in full the stick glides as before');
  assert.equal(T.flickStep(L, 'left', 'low'), 0, 'the left hand holding the menu: its stick is the menu\'s');
  assert.equal(T.flickStep({ hand: 'right', dir: 'left' }, null, 'low'), 0, 'the right stick never turns');
  assert.equal(T.flickStep({ hand: 'left', dir: 'up' }, null, 'low'), 0, 'up and down are the page turn');
  const tr = T.createTurn();
  tr.step(1 / 90, { stick: { x: 1, y: 0 }, stickOk: true });
  const y0 = tr.yaw;
  tr.snap(T.flickStep(L, null, 'low'));
  assert.ok(near(tr.yaw, y0 + 30 * DEG, 1e-9) && tr.rate === 0 && tr.state.by === 'step', 'a step lands whole and stops any glide');
  for (let i = 0; i < 12; i++) tr.snap(30 * DEG);
  assert.ok(near(tr.yaw, y0 + 30 * DEG, 1e-9), 'twelve more steps come all the way round, wrapped: ' + tr.yaw);
  assert.equal(T.STEP.deg, 30);
});

// ------------------------------------------------------------------ the air
test('motionShare reads the frame state\'s share, and moves fully without one', () => {
  assert.equal(C.motionShare({}), 1);
  assert.equal(C.motionShare(null), 1);
  assert.equal(C.motionShare({ motion: 0.5 }), 0.5);
  assert.equal(C.motionShare({ motion: 3 }), 1);
  assert.equal(C.motionShare({ motion: NaN }), 1);
});

test('the bubbles drift round, bob and breathe at half in low; they are born and pop exactly as in full', () => {
  const run = (motion) => {
    const f = createBubbleField({ rand: seeded(21) });
    const s = { depth: DEPTH_START, head: { x: 0, y: ROOM.centreY, z: 0 }, gaze: { x: 0, y: 0, z: -1 }, motion };
    for (let i = 0; i < 60 * 8; i++) f.step(1 / 60, s, () => {});   // the field fills first
    const az0 = f.list.map((b) => b.az), born0 = f.list.map((b) => b.born);
    const pops = [];
    for (let i = 0; i < 60 * 4; i++) f.step(1 / 60, s, (b, by) => pops.push(by));
    // only the bubbles that lived through the whole run (a slot can be reborn with a new place)
    return { f, moved: f.list.map((b, i) => (b.state === 'live' && b.born === born0[i] ? b.az - az0[i] : null)), pops };
  };
  const full = run(1), low = run(0.5);
  assert.deepEqual(low.pops, full.pops, 'the same pops at the same moments');
  assert.equal(low.f.stats().live, full.f.stats().live, 'the same bubbles');
  let n = 0;
  full.moved.forEach((d, i) => {
    if (d == null || low.moved[i] == null || Math.abs(d) < 1e-6) return;
    n++;
    assert.ok(near(low.moved[i] / d, 0.5, 1e-6), 'bubble ' + i + ' drifts round at half: ' + (low.moved[i] / d).toFixed(4));
  });
  assert.ok(n >= 5, 'measured on ' + n + ' bubbles');
  assert.ok(near(low.f.motionClock, full.f.motionClock / 2, 1e-9), 'the bob and the breathing run on a clock at half');
  assert.ok(near(low.f.clock, full.f.clock, 1e-9), 'the field\'s own clock (births, pops) does not');
});

test('the floor\'s arcs, the mist\'s sway and the dust\'s swirl and wobble run at half in low', () => {
  const pair = (make, read) => {
    const a = make(), b = make();
    for (let i = 0; i < 180; i++) { a.update(1 / 60, { depth: 0.4, dim: 0, t: i / 60, motion: 1 }); b.update(1 / 60, { depth: 0.4, dim: 0, t: i / 60, motion: 0.5 }); }
    return [read(a), read(b)];
  };
  const [fr, lr] = pair(() => createFloor({ THREE }), (f) => [f.uniforms.uRot.value, f.uniforms.uTunnelRot.value, f.uniforms.uClock.value]);
  fr.forEach((v, i) => assert.ok(near(lr[i], v / 2, 1e-9), 'floor ' + i + ': ' + lr[i] + ' against ' + v));
  const [fm, lm] = pair(() => createMist({ THREE }), (m) => m.uniforms.clock.value);
  assert.ok(near(lm, fm / 2, 1e-9), 'mist sway');
  const [fd, ld] = pair(() => createDust({ THREE, rand: seeded(4) }), (d) => [d.uniforms.uSwirl.value, d.uniforms.uWob.value, d.uniforms.uTime.value]);
  assert.ok(near(ld[0], fd[0] / 2, 1e-9), 'dust swirl');
  assert.equal(fd[1], 1); assert.equal(ld[1], 0.5, 'dust wobble at half');
  assert.equal(ld[2], fd[2], 'the dust clock (a pop\'s motes ride it) is not slowed');
});

// ------------------------------------------------------------------ the shell
test('the picture drift knobs give the drift at half for a still and for a clip alike, and exactly the old ones in full', () => {
  const amp = (still, drift) => 0.55 * still + drift * (0.35 + 0.45 * still);   // TILE_FRAG drift()
  for (const pic of [0, 0.5, 1, 1.4]) {
    const f = pictureDrift(1, pic), l = pictureDrift(0.5, pic);
    assert.equal(f.drift, pic); assert.equal(f.still, 1);
    assert.ok(near(amp(l.still, l.drift), amp(1, pic) / 2, 1e-9), 'a still at pic ' + pic);
    assert.ok(near(amp(0, l.drift), amp(0, pic) / 2, 1e-9), 'a clip at pic ' + pic);
  }
});

test('the mounted shell in low: the bands and the bob at half, the watched tile half the way forward, slower, and a swap that does not slide', async () => {
  const switches = await import('../../dtrh/engine/xr/switches.js');
  const { mountShell } = await import('../shell/index.js');
  const look = async (search) => {
    M.uninstallMotion();
    M.installMotion({ storage: null, search, systemReduced: false, setLevel: () => {} });
    switches._reset('?opt=density:24');
    const dome = createDome();
    const world = new THREE.Group();
    const shell = mountShell({ THREE, world, dome, switches });
    shell.frame(1 / 90);
    const ts = shell.tiles;
    const L = ts.layout[0];
    ts.setHero(0, true);
    for (let i = 0; i < Math.round(HERO.inS * 90); i++) shell.frame(1 / 90);
    const atIn = ts.tiles[0].heroT;
    for (let i = 0; i < 4 * 90; i++) shell.frame(1 / 90);
    const c = { ...ts.tiles[0].cur };
    const tex = new THREE.Texture();
    ts.show(1, tex, 1, { slide: 1, dur: 1 });
    const slide = ts.tiles[1].fade.slide;
    const uDrift = shell.shared.uDrift.value, motionK = shell.shared.motionK;
    // the setting flips while the swap runs: it finishes as it began
    M.domeMotion().set(search.includes('low') ? 'full' : 'low');
    shell.frame(1 / 90);
    assert.equal(ts.tiles[1].fade.slide, slide, 'a swap under way keeps its slide');
    return { shell, L, c, atIn, slide, uDrift, motionK };
  };
  const full = await look('?motion=full');
  const low = await look('?motion=low');
  assert.equal(full.motionK, 1); assert.equal(low.motionK, 0.5);
  assert.ok(near(full.atIn, 1, 1e-6), 'in full the watched tile arrives in ' + HERO.inS + ' s');
  assert.ok(low.atIn < 0.75 && low.atIn > 0.7, 'in low it takes ' + HERO_LOW.slower + ' times as long: ' + low.atIn.toFixed(3) + ' of the way at ' + HERO.inS + ' s');
  for (const k of ['r', 'w', 'h']) {
    const fullTravel = full.c[k] - full.L[k], lowTravel = low.c[k] - low.L[k];
    assert.ok(Math.abs(fullTravel) > 1e-3, k + ' moves in full');
    assert.ok(near(lowTravel, fullTravel * HERO_LOW.reach, 1e-6), k + ': half the travel and growth in low (' + lowTravel.toFixed(4) + ' against ' + fullTravel.toFixed(4) + ')');
  }
  assert.equal(full.slide, 1, 'a swap in full slides');
  assert.equal(low.slide, 0, 'a swap begun in low is a cross-fade in place');
  assert.ok(near(low.uDrift, full.uDrift / 2, 1e-9), 'the pictures drift in their frames at half');
  M.uninstallMotion();
});

test('a swap or a page under way finishes in the mode it started in; a page dealt in low is one cross-fade, no wave', () => {
  assert.deepEqual(M.pageDeal(0.9, 'full'), { wave: true, dur: 0.9 });
  assert.deepEqual(M.pageDeal(0.9, 'low'), { wave: false, dur: M.LOW_PAGE_FADE_S });
  // a swap's slide is read once, when it starts (shell/tiles.js show): nothing later rewrites t.fade.slide
  let t = 0;
  M.uninstallMotion();
  const inst = M.installMotion({ storage: null, search: '?motion=full', systemReduced: false, now: () => t, setLevel: () => {} });
  assert.equal(M.isLow(), false);
  inst.set('low');
  assert.equal(M.isLow(), true, 'what starts after the switch starts in low at once, while the ambient families ease');
  t = 300; assert.ok(M.motionK() > 0.5 && M.motionK() < 1);
  M.uninstallMotion();
});
