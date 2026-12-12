import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

/* Lane quest2 (2026-12-12): the Descent stopped after about 15 minutes on a Quest 2. The emulated soak found no
 * texture that is made and never freed, but the headset panels are the largest live memory of a run (the HUD, the
 * voice cards and the Warren hold about 80 MB of canvas and texture from the first second), and the recap card adds
 * a 1926 x 2370 canvas (about 50 MB with its texture) at the very moment a run ends, about minute 16 on a headset.
 * The kit draws every panel at 48 texels a degree; a Quest 2 shows about 20 pixels a degree and its eye buffer at
 * the softer sharpness resolves about 12, so the GPU reads those panels two mip levels down and the top level is
 * never seen. A Quest 2 backs each panel's canvas at half its design size; every other device keeps it whole. The
 * layout, the quad's size in metres and the ray's hit test stay in design pixels everywhere. */

const here = path.dirname(fileURLToPath(import.meta.url));
const read = (rel) => fs.readFileSync(path.join(here, '..', rel), 'utf8');
const { panelDensityFor, QUEST2_PANEL_DENSITY } = await import('../engine/deviceProfile.js');
const ui = await import('../engine/xr/ui/index.js');
const { createPanel, setPanelDensity, panelDensity, PX_PER_M, text, button } = ui;

const Q2 = 'Mozilla/5.0 (X11; Linux x86_64; Quest 2) AppleWebKit/537.36 (KHTML, like Gecko) OculusBrowser/36.2.0.4.53 SamsungBrowser/4.0 Chrome/130.0.6723.170 VR Safari/537.36';
const Q3 = Q2.replace('Quest 2', 'Quest 3');
const Q3S = Q2.replace('Quest 2', 'Quest 3S');
const WOLVIC = 'Mozilla/5.0 (Android 10; Mobile VR; rv:121.0) Gecko/121.0 Firefox/121.0 Wolvic/1.6';
const PC = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36';

class Object3D {
  constructor() { this.position = { set() {} }; this.rotation = { set() {} }; this.scale = { set() {} }; this.visible = true; this.userData = {}; this.parent = null; }
}
const FakeTHREE = {
  SRGBColorSpace: 'srgb', LinearMipmapLinearFilter: 1008,
  CanvasTexture: class { constructor(img) { this.image = img; this.uploads = 0; } set needsUpdate(v) { if (v) this.uploads++; } dispose() {} },
  MeshBasicMaterial: class { constructor(o) { Object.assign(this, { opacity: 1 }, o); } dispose() {} },
  PlaneGeometry: class { constructor(w, h) { this.parameters = { width: w, height: h }; } dispose() {} },
  Mesh: class extends Object3D { constructor(g, m) { super(); this.geometry = g; this.material = m; } },
};
function stubCanvas(w, h) {
  const ops = [];
  const ctx = {
    ops, font: '10px x', fillStyle: '', strokeStyle: '', lineWidth: 1, globalAlpha: 1, textAlign: 'left', textBaseline: 'alphabetic',
    shadowColor: '', shadowBlur: 0, shadowOffsetY: 0, filter: 'none', letterSpacing: '0px',
    measureText(s) { const px = Number((/(\d+)px/.exec(this.font) || [0, 10])[1]); return { width: String(s).length * px * 0.55 }; },
    setTransform(a, b, c, d, e, f) { ops.push({ op: 'setTransform', m: [a, b, c, d, e, f] }); },
    fillText(s, x, y) { ops.push({ op: 'fillText', s, x, y }); },
    clearRect(x, y, w2, h2) { ops.push({ op: 'clear', r: [x, y, w2, h2] }); },
    drawImage() {}, stroke() {}, fill() {}, fillRect() {}, strokeRect() {},
    createLinearGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arcTo() {}, closePath() {}, clip() {}, translate() {}, rotate() {}, rect() {}, arc() {},
  };
  return { width: w, height: h, getContext: () => ctx };
}
const mk = (o = {}) => createPanel({ THREE: FakeTHREE, createCanvas: stubCanvas, width: 1926, height: 2370, ...o });

test('only a Quest 2 gets the half density; a Quest 3, a 3S, Wolvic and a PC keep the whole canvas', () => {
  assert.equal(QUEST2_PANEL_DENSITY, 0.5);
  assert.equal(panelDensityFor(Q2), 0.5);
  for (const ua of [Q3, Q3S, WOLVIC, PC, '', null, undefined]) assert.equal(panelDensityFor(ua), 1, String(ua));
});

test('the kit draws at full density unless it is told otherwise (a Quest 3 sees the panels it always had)', () => {
  setPanelDensity(1);
  assert.equal(panelDensity(), 1);
  const p = mk();
  assert.deepEqual([p.canvas.width, p.canvas.height], [1926, 2370], 'the canvas is the design size');
  p.redraw();
  assert.equal(p.ctx.ops.filter((o) => o.op === 'setTransform').length, 0, 'no transform at full density');
  assert.equal(p.density, 1);
});

test('at half density the canvas is a quarter of the texels, and the quad, the layout and the hits do not move', () => {
  setPanelDensity(1);
  const whole = mk();
  setPanelDensity(0.5);
  try {
    const p = mk();
    assert.deepEqual([p.canvas.width, p.canvas.height], [963, 1185], 'half each way');
    assert.equal(p.density, 0.5);
    assert.deepEqual([p.width, p.height], [1926, 2370], 'the panel still reports its design size');
    assert.equal(p.widthM, whole.widthM);
    assert.equal(p.heightM, whole.heightM);
    assert.ok(Math.abs(p.mesh.geometry.parameters.width - 1926 / PX_PER_M) < 1e-9, 'the quad keeps its size in metres');
    // widgets are laid out and drawn in design pixels: one scale transform maps them onto the smaller canvas
    let pressed = 0;
    p.add(text({ x: 40, y: 40, w: 800, h: 90, text: 'you surface...' }));
    p.add(button({ x: 600, y: 1900, w: 700, h: 160, label: 'fall again', onPress: () => { pressed++; } }));
    p.redraw();
    const t = p.ctx.ops.find((o) => o.op === 'setTransform');
    assert.ok(t, 'the redraw sets the scale');
    assert.deepEqual(t.m, [0.5, 0, 0, 0.5, 0, 0]);
    const clear = p.ctx.ops.find((o) => o.op === 'clear');
    assert.deepEqual(clear.r, [0, 0, 1926, 2370], 'the clear covers the whole design area');
    const uv = { x: 950 / 1926, y: 1 - 1980 / 2370 };   // the middle of the button, in design pixels
    assert.ok(p.widgetAt(uv), 'the ray finds the button where it was designed');
    p.onRay({ phase: 'down', uv, pointerId: 1 });
    p.onRay({ phase: 'up', uv, pointerId: 1 });
    assert.equal(pressed, 1, 'and pressing it works');
  } finally { setPanelDensity(1); }
});

test('the density stays between a quarter and whole, and a bad value leaves it whole', () => {
  try {
    setPanelDensity(0.1); assert.equal(panelDensity(), 0.25);
    setPanelDensity(3); assert.equal(panelDensity(), 1);
    setPanelDensity(NaN); assert.equal(panelDensity(), 1);
    setPanelDensity('x'); assert.equal(panelDensity(), 1);
  } finally { setPanelDensity(1); }
});

test('the Descent sets the density from the device before the headset kit builds a panel', () => {
  const scene = read('engine/scene.js');
  const set = scene.indexOf('setPanelDensity(panelDensityFor(');
  const install = scene.indexOf('xrMod.installXR(');
  assert.ok(set > 0, 'scene.js sets the panel density');
  assert.ok(install > 0 && set < install, 'before installXR');
});
