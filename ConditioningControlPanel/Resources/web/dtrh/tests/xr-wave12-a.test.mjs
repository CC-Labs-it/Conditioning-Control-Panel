// Node tests for VR wave 12, lane A (the Descent in the headset): the fall speed past 4x, and the rest of the lane's
// items as they land. Plain data and fakes only; nothing here can say how anything looks or feels in a headset.
import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

const here = path.dirname(fileURLToPath(import.meta.url));
const read = (rel) => fs.readFileSync(path.join(here, '..', rel), 'utf8');
const webRoot = path.join(here, '..', '..');
const threeUrl = pathToFileURL(path.join(here, '..', 'vendor', 'three', 'three.module.min.js')).href;
registerHooks({
  resolve(spec, ctx, next) {
    if (spec === 'three') return next(threeUrl, ctx);
    if (spec.startsWith('/dtrh/')) return next(pathToFileURL(path.join(webRoot, spec)).href, ctx);
    return next(spec, ctx);
  },
});
const fakeWindow = new EventTarget();
Object.assign(fakeWindow, { innerWidth: 1280, innerHeight: 720, devicePixelRatio: 1,
  setTimeout: () => 0, clearTimeout: () => {}, setInterval: () => 0, clearInterval: () => {} });
globalThis.window = fakeWindow;
try { Object.defineProperty(globalThis, 'localStorage', { value: { getItem: () => null, setItem() {}, removeItem() {} }, configurable: true, writable: true }); } catch (e) { /* ignore */ }

const THREE = await import('three');
const S = await import('../engine/xr/session.js');
const switches = await import('../engine/xr/switches.js');

test('wave 12: the fall speed reaches 6x in the slider, the thumbstick and the ?speed= knob; the default stays 1.5', () => {
  assert.equal(S.SPEED.max, 6);
  assert.equal(S.SPEED.min, 0.5);
  assert.equal(S.SPEED.fallback, 1.5);
  assert.equal(S.clampSpeed(9), 6, 'the knob clamps at six');
  assert.equal(S.clampSpeed(5.5), 5.5);
  switches._reset('?speed=6');
  assert.equal(S.readKnobs('?speed=6').speed, 6);
  assert.equal(S.readKnobs('?speed=6').speedFromUrl, true);
  switches._reset('?opt=speed:5.75');
  assert.equal(S.readKnobs('').speed, 5.75, 'the slider holds a value past four');
  const r = switches.listRanges().find((x) => x.name === 'speed');
  assert.equal(r.max, 6);
  assert.equal(r.stops, 23, 'half to six in quarter stops');
  // the thumbstick steps 15 % at a time and stops at the top
  let v = 4;
  for (let i = 0; i < 6; i++) v = S.clampSpeed(v * 1.15);
  assert.equal(v, 6);
  switches._reset('');
});

// ---- the ripple card and every headset line that names a mouse gesture ----
const { headsetWords, matchCase } = await import('../engine/xr/ui/words.js');
const catalog = await import('../game/catalog.js');

test('wave 12: the ripple card names the grip in the headset, the desktop copy keeps right-click', () => {
  const ripple = catalog.DIARY_VERBS.find((v) => v.glyph === '\u{1F30A}');
  assert.equal(ripple.name, 'right-click · the ripple', 'the desktop copy is untouched');
  assert.equal(headsetWords(ripple.name), 'grip · the ripple');
  assert.ok(!/click|cursor/i.test(headsetWords(ripple.desc)), headsetWords(ripple.desc));
  assert.equal(headsetWords('\u{1F30A} try it now \u2014 right-click the water'), '\u{1F30A} try it now \u2014 squeeze grip at the water');
  assert.equal(headsetWords('RIGHT-CLICK'), 'GRIP');
  assert.equal(headsetWords('LEFT-CLICK'), 'TRIGGER');
  assert.equal(headsetWords('Right-click'), 'Grip');
  assert.equal(headsetWords('a click is enough. they feed your streak.'), 'a trigger pull is enough. they feed your streak.');
  assert.equal(matchCase('Click', 'trigger'), 'Trigger');
  assert.equal(headsetWords(null), null);
});

test('wave 12: no verb, codex line or HUD tip the headset can show still says click, cursor or mouse', () => {
  const lines = [];
  for (const v of catalog.DIARY_VERBS) lines.push(v.name, v.desc);
  for (const t of Object.values(catalog.HUD_TIPS)) if (t) lines.push(t.name, t.desc);
  for (const c of catalog.DIARY_CODEX) lines.push(c.name, c.desc);
  const left = lines.map(headsetWords).filter((s) => /\bclick|right-click|left-click|cursor|\bmouse\b/i.test(String(s)));
  assert.deepEqual(left, []);
});

test('wave 12: the headset modules draw the copy through headsetWords (lesson, story, announcer, toasts, rules, hint)', () => {
  const voice = read('game/xrVoice.js'), hud = read('game/xrHud.js'), warren = read('game/xrWarren.js');
  for (const s of ['hw(c.name', 'hw(c.desc', 'hw(c.text', 'hw(c.sub']) assert.ok(voice.includes(s), s);
  for (const s of ['text: hw(data.text)', "hw(String(data == null ? '' : data))"]) assert.ok(hud.includes(s), s);
  for (const s of ['headsetWords(r.verb)', 'headsetWords(r.head)', 'headsetWords(r.rest)', 'return headsetWords(out)',
    'headsetWords(ch.dropHint.label)']) assert.ok(warren.includes(s), s);
  // and nothing the desktop loads imports it
  for (const f of ['game/catalog.js', 'game/chaosRun.js', 'game/lessonCard.js', 'game/warren.js', 'game/happyPath.js']) {
    assert.ok(!read(f).includes('ui/words.js'), f);
  }
});

// ---- the seat and the beam, through the real session wiring ----
class FakeEl {
  constructor(tag) {
    this.tagName = String(tag).toUpperCase(); this.children = []; this.parentNode = null; this.textContent = ''; this.listeners = {};
    const style = { setProperty(k, v) { style[k] = String(v); } };
    this.style = style;
  }
  appendChild(c) { c.parentNode = this; this.children.push(c); return c; }
  remove() { if (this.parentNode) this.parentNode.children = this.parentNode.children.filter((x) => x !== this); this.parentNode = null; }
  addEventListener(t, f) { (this.listeners[t] ||= []).push(f); }
  removeEventListener() {}
  blur() {}
  getContext() { return { clearRect() {}, drawImage() {}, fillRect() {}, fillText() {}, strokeRect() {} }; }
}
const beamMod = await import('../engine/xr/hands/beam.js');

function rigUp() {
  const hadDoc = Object.getOwnPropertyDescriptor(globalThis, 'document');
  globalThis.document = { createElement: (t) => new FakeEl(t), documentElement: new FakeEl('html'), body: new FakeEl('body'), hidden: false,
    addEventListener() {}, removeEventListener() {}, querySelectorAll: () => [], querySelector: () => null, getElementById: () => null };
  fakeWindow.requestAnimationFrame = () => 1;
  fakeWindow.cancelAnimationFrame = () => {};
  const knobs = S.readKnobs('');
  const dbg = S.installDebug(knobs);
  clearInterval(dbg._timer);
  const rl = {};
  const ctrls = [new THREE.Group(), new THREE.Group()];
  const renderer = { xr: {
    enabled: false, getController: (i) => ctrls[i], getControllerGrip: () => { const g = new THREE.Group(); g.visible = false; return g; },
    getSession: () => ({ inputSources: [], end: async () => {} }), setReferenceSpaceType() {}, setSession() {}, updateCamera() {},
    addEventListener(t, f) { rl[t] = f; }, removeEventListener(t) { delete rl[t]; },
  } };
  // the fall puts the rig on its line every frame, as fallNav.placeMount does
  const line = new THREE.Vector3(3, -2, -40);
  const nav = { rig: null, mount(rig) { this.rig = rig; }, place() { if (this.rig) this.rig.position.copy(line); } };
  const scene = new THREE.Scene();
  const core = S.installXR({ renderer, scene, camera: new THREE.PerspectiveCamera(), nav, canvas: new FakeEl('canvas'), dbg, knobs });
  let t = 0;
  const frames = (n, dt = 1 / 72) => { for (let i = 0; i < n; i++) { t += dt * 1000; core.beginFrame(t, dt); nav.place(); core.afterNav(dt); } };
  const done = () => {
    try { rl.sessionend && rl.sessionend(); } catch (e) { /* ignore */ }
    core.dispose();
    delete fakeWindow.requestAnimationFrame; delete fakeWindow.cancelAnimationFrame;
    if (hadDoc) Object.defineProperty(globalThis, 'document', hadDoc); else delete globalThis.document;
    switches._reset('');
  };
  return { core, rl, ctrls, nav, line, frames, dbg, done, scene };
}

test('wave 12: the seat drops the rig below the fall\'s line (centre by default), eases, never piles up, and the field rides along', () => {
  assert.deepEqual(S.SEAT_CHOICES, ['centre', 'low', 'lower']);
  assert.equal(S.seatDropM('centre'), 0);
  assert.equal(S.seatDropM('nonsense'), 0);
  assert.ok(S.seatDropM('lower') > S.seatDropM('low') && S.seatDropM('lower') < 2.75, 'well inside the tunnel\'s 5.5 m radius');
  switches._reset('');
  const R = rigUp();
  try {
    const opt = switches.listOptions().find((o) => o.name === 'seat');
    assert.deepEqual(opt, { name: 'seat', choices: ['centre', 'low', 'lower'], value: 'centre', label: 'seat' });
    R.rl.sessionstart();
    R.frames(30);
    assert.ok(S.xr.rig.position.distanceTo(R.line) < 1e-9, 'centre: the rig rides the line exactly as before');
    switches.setOption('seat', 'lower');
    R.frames(1);
    const oneFrame = R.line.y - S.xr.rig.position.y;
    assert.ok(oneFrame > 0 && oneFrame < 0.1, `eased in, not a jump (${oneFrame} m in one frame)`);
    R.frames(200);
    const drop = S.seatDropM('lower');
    // the rig's own down: the test rig is level, so straight down
    assert.ok(Math.abs(R.line.y - S.xr.rig.position.y - drop) < 1e-6, 'it lands one seat below the line');
    assert.ok(Math.abs(S.xr.rig.position.x - R.line.x) < 1e-9 && Math.abs(S.xr.rig.position.z - R.line.z) < 1e-9);
    R.frames(200);
    assert.ok(Math.abs(R.line.y - S.xr.rig.position.y - drop) < 1e-6, 'and stays there: the offset never piles up frame on frame');
    // a frame where the fall does not move the rig (a pause) keeps the same seat too
    R.core.beginFrame(99999, 1 / 72); R.core.afterNav(1 / 72);
    assert.ok(Math.abs(R.line.y - S.xr.rig.position.y - drop) < 1e-6);
    // what the player reaches and reads rides the rig, so it keeps its place in view
    assert.equal(S.xr.rigLocked.parent, S.xr.rig);
    assert.equal(S.xr.headLocked.parent, S.xr.rig);
    switches.setOption('seat', 'centre');
    R.frames(300);
    assert.ok(S.xr.rig.position.distanceTo(R.line) < 1e-5, 'and eases back out to centre');
  } finally { R.done(); }
});

test('wave 12: the pointer is the dome\'s soft cone beam, over the HUD, while the cast and its length stay the line\'s', () => {
  assert.equal(beamMod.BEAM.widthM, 0.006, 'the dome\'s width');
  assert.equal(beamMod.BEAM.tipM, 0.0015);
  assert.equal(beamMod.BEAM.alpha, 0.5);
  assert.equal(beamMod.BEAM_ORDER, 45, 'over the HUD (20), voice cards (to 32) and the picker (40)');
  assert.deepEqual([0, 1, 2].map((k) => beamMod.beamAlpha(k, true)), [0.275, 0.4, 0]);
  switches._reset('');
  const R = rigUp();
  try {
    R.rl.sessionstart();
    R.ctrls[1].dispatchEvent({ type: 'connected', data: { handedness: 'right', targetRayMode: 'tracked-pointer' } });
    R.ctrls[1].position.set(0.2, -0.3, -0.2);
    R.frames(2);
    const mesh = S.xr.rig.children.find((c) => c.name === 'xr-pointer-beams');
    assert.ok(mesh, 'the beam lives in the rig');
    assert.equal(mesh.renderOrder, 45);
    assert.equal(mesh.visible, true, 'one controller connected: the beam shows');
    const line = R.ctrls[1].children.find((c) => c.isLine);
    assert.ok(line, 'the session still makes its line');
    assert.equal(line.visible, false, 'and hides it');
    assert.equal(line.scale.z, 6, 'nothing hit: the full ray length, as before');
    // the beam runs from the controller along its -Z to the line's length
    const pos = mesh.geometry.getAttribute('position').array;
    const v0 = 6 * 3;   // controller 1's first vertex (3 points x 2 sides per beam)
    const mid = (k) => [(pos[v0 + k * 6] + pos[v0 + k * 6 + 3]) / 2, (pos[v0 + k * 6 + 1] + pos[v0 + k * 6 + 4]) / 2, (pos[v0 + k * 6 + 2] + pos[v0 + k * 6 + 5]) / 2];
    const h = mid(0), tip = mid(2);
    assert.ok(Math.abs(h[0] - 0.2) < 1e-5 && Math.abs(h[1] + 0.3) < 1e-5 && Math.abs(h[2] + 0.2) < 1e-5, 'starts at the controller');
    assert.ok(Math.abs(tip[2] - (-0.2 - 6)) < 1e-4, 'ends where the ray rests');
    const w0 = Math.hypot(pos[v0] - pos[v0 + 3], pos[v0 + 1] - pos[v0 + 4], pos[v0 + 2] - pos[v0 + 5]);
    assert.ok(Math.abs(w0 - 0.012) < 1e-5, 'twice the dome\'s 6 mm half-width at the hand');
    // off the session: the rig is hidden, so is everything in it
    R.rl.sessionend();
    assert.equal(S.xr.rig.visible, false);
  } finally { R.done(); }
});
