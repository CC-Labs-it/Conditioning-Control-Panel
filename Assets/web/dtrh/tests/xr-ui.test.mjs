import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

import {
  LEGIBILITY, PX_PER_M, textPx, degOfPx, metresPerDeg, COLORS,
  createPanel, text, icon, bar, button, list, fitText,
} from '../engine/xr/ui/index.js';

/* The headset UI kit (VR wave 1, lane C). A panel is a canvas texture on a quad: text keeps a designed angle,
 * the canvas redraws only on a real change, and a ray's uv lands on the widget under it. Proven here with a
 * fake THREE, a stub 2D context and a fake xr that only knows addRayTarget; no browser, no headset. */

const here = path.dirname(fileURLToPath(import.meta.url));
const read = (rel) => fs.readFileSync(path.join(here, '..', rel), 'utf8');

// ---- fakes ----
class V3 { constructor(x = 0, y = 0, z = 0) { this.x = x; this.y = y; this.z = z; } set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; } length() { return Math.hypot(this.x, this.y, this.z); } }
class Euler { constructor() { this.x = 0; this.y = 0; this.z = 0; this.order = 'XYZ'; } set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; } }
class Object3D {
  constructor() { this.position = new V3(); this.rotation = new Euler(); this.scale = new V3(1, 1, 1); this.visible = true; this.userData = {}; this.children = []; this.parent = null; }
  add(o) { o.parent = this; this.children.push(o); }
  remove(o) { this.children = this.children.filter((c) => c !== o); o.parent = null; }
}
const FakeTHREE = {
  SRGBColorSpace: 'srgb', LinearMipmapLinearFilter: 1008,
  CanvasTexture: class { constructor(img) { this.image = img; this.uploads = 0; this.colorSpace = ''; } set needsUpdate(v) { if (v) this.uploads++; } dispose() { this.disposed = true; } },
  MeshBasicMaterial: class { constructor(o) { Object.assign(this, { opacity: 1 }, o); } dispose() { this.disposed = true; } },
  PlaneGeometry: class { constructor(w, h) { this.parameters = { width: w, height: h }; } dispose() { this.disposed = true; } },
  Mesh: class extends Object3D { constructor(g, m) { super(); this.geometry = g; this.material = m; } },
  Group: class extends Object3D {},
};

function stubCanvas(w, h) {
  const ops = [];
  const ctx = {
    ops, font: '10px x', fillStyle: '', strokeStyle: '', lineWidth: 1, globalAlpha: 1, textAlign: 'left', textBaseline: 'alphabetic',
    shadowColor: '', shadowBlur: 0, shadowOffsetY: 0, filter: 'none', letterSpacing: '0px',
    measureText(s) { const px = Number((/(\d+)px/.exec(this.font) || [0, 10])[1]); return { width: String(s).length * px * 0.55 }; },
    fillText(s, x, y) { ops.push({ op: 'fillText', s, x, y, font: this.font, fillStyle: this.fillStyle }); },
    drawImage(...a) { ops.push({ op: 'drawImage', a }); },
    stroke() { ops.push({ op: 'stroke', style: this.strokeStyle }); },
    fill() { ops.push({ op: 'fill', style: this.fillStyle }); },
    clearRect() { ops.push({ op: 'clear' }); },
    createLinearGradient() { return { stops: [], addColorStop(o, c) { this.stops.push(c); } }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arcTo() {}, closePath() {}, clip() {}, translate() {}, rotate() {},
  };
  return { width: w, height: h, getContext: () => ctx };
}
const mk = (o = {}) => createPanel({ THREE: FakeTHREE, createCanvas: stubCanvas, width: 400, height: 200, ...o });
const uvAt = (p, x, y) => ({ x: x / p.width, y: 1 - y / p.height });   // canvas px -> three.js uv (origin bottom-left)

// ---- legibility ----
test('one place sets the legibility: body text 1.4 degrees, 48 texels a degree, about 2750 px a metre at 1 m', () => {
  assert.equal(LEGIBILITY.designDistanceM, 1);
  assert.equal(LEGIBILITY.textDeg.body, 1.4);
  assert.equal(LEGIBILITY.texelsPerDeg, 48);
  assert.ok(Math.abs(PX_PER_M - 48 / metresPerDeg(1)) < 1e-9);
  assert.ok(PX_PER_M > 2740 && PX_PER_M < 2760, `px per metre ${PX_PER_M}`);
  assert.equal(textPx('body'), 67);
  assert.ok(Math.abs(degOfPx(textPx('body')) - 1.4) < 0.02);
  assert.ok(textPx(0.5) >= textPx('small'), 'nothing renders under the minimum text angle');
  for (const d of [0.6, 1, 2]) assert.ok(Math.abs(degOfPx(textPx('small'), d) - 1.1) < 0.02, `small text keeps its angle at ${d} m`);
});

test('a panel quad is sized from its canvas and placed on the sphere, never nearer than 0.6 m', () => {
  const p = mk();
  assert.ok(Math.abs(p.mesh.geometry.parameters.width - 400 / PX_PER_M) < 1e-9);
  p.placeAt({ az: -22, el: -14, distanceM: 1 });
  assert.ok(Math.abs(p.mesh.position.length() - 1) < 1e-9);
  assert.ok(p.mesh.position.x < 0 && p.mesh.position.y < 0 && p.mesh.position.z < 0, 'left, low, in front');
  assert.equal(p.mesh.rotation.order, 'YXZ');
  p.placeAt({ az: 0, el: 0, distanceM: 0.3 });
  assert.ok(Math.abs(p.mesh.position.length() - 0.6) < 1e-9, 'clamped to 0.6 m');
  assert.ok(Math.abs(p.mesh.scale.x - 0.6) < 1e-9, 'scaled to keep its angle');
});

// ---- redraw only on change ----
test('the canvas redraws (and the texture re-uploads) only when a value changes', () => {
  const p = mk();
  const t = p.add(text({ x: 0, y: 0, w: 400, h: 80, text: 'LOOP 1/4' }));
  assert.equal(p.update(0), true);
  assert.equal(p.draws, 1);
  assert.equal(p.texture.uploads, 1);
  assert.equal(p.update(16), false, 'nothing changed');
  assert.equal(t.set({ text: 'LOOP 1/4' }), false);
  assert.equal(p.update(32), false);
  assert.equal(t.set({ text: 'LOOP 2/4' }), true);
  assert.equal(p.update(48), true);
  assert.equal(p.draws, 2);
  assert.equal(p.texture.uploads, 2);
  const drawn = p.ctx.ops.filter((o) => o.op === 'fillText').map((o) => o.s);
  assert.ok(drawn.includes('LOOP 2/4'));
});

test('maxHz holds a fast-changing panel to a calm redraw rate', () => {
  const p = mk({ maxHz: 20 });
  const b = p.add(bar({ x: 0, y: 0, w: 300, h: 20, value: 0 }));
  p.update(0);
  b.set({ value: 0.5 });
  assert.equal(p.update(10), false, 'too soon after the last draw');
  assert.equal(p.update(60), true);
});

test('a bar clamps and quantises its value so a slow drain does not redraw every frame', () => {
  const p = mk();
  const b = p.add(bar({ x: 0, y: 0, w: 300, h: 20, value: 2 }));
  assert.equal(b.props.value, 1);
  p.update(0);
  assert.equal(b.set({ value: 1.0001 }), false);
  assert.equal(b.set({ value: 0.501 }), true);
  assert.equal(b.props.value, 0.5);
  assert.equal(b.set({ value: 0.5012 }), false);
  b.set({ value: NaN });
  assert.equal(b.props.value, 0);
});

test('long text shrinks, then ends in an ellipsis inside its box', () => {
  const ctx = stubCanvas(10, 10).getContext();
  const short = fitText(ctx, 'hi', 60, 700, 400);
  assert.equal(short.text, 'hi');
  const long = fitText(ctx, 'the deep is busy and so very long tonight', 60, 700, 300);
  assert.ok(long.text.endsWith('…'));
  assert.ok(long.px >= 48, 'shrinks no further than 80 %');
  ctx.font = `700 ${long.px}px x`;
  assert.ok(ctx.measureText(long.text).width <= 300);
});

// ---- rays ----
test('a ray press on a button is captured and fires on release over it; empty panel space passes through', () => {
  const p = mk();
  let pressed = 0;
  const btn = p.add(button({ x: 100, y: 50, w: 200, h: 80, label: 'keep falling', onPress: () => pressed++ }));
  p.update(0);
  assert.equal(p.onRay({ phase: 'down', uv: uvAt(p, 20, 20), pointerId: 1 }), false, 'a miss is not captured');
  assert.equal(p.onRay({ phase: 'hover', uv: uvAt(p, 150, 90), pointerId: 1 }), false);
  assert.equal(btn.state.hover, true);
  assert.equal(p.dirty, true, 'hover redraws the button');
  p.update(10);
  assert.ok(p.ctx.ops.some((o) => o.op === 'stroke' && o.style === COLORS.pink), 'hover ring is the CSS pink');
  assert.equal(p.onRay({ phase: 'down', uv: uvAt(p, 150, 90), pointerId: 1 }), true, 'captured');
  assert.equal(btn.state.pressed, true);
  assert.equal(pressed, 0, 'nothing fires on down');
  assert.equal(p.onRay({ phase: 'up', uv: uvAt(p, 160, 95), pointerId: 1 }), true);
  assert.equal(pressed, 1);
  assert.equal(btn.state.pressed, false);
  // a press dragged off the button and released elsewhere does not fire
  p.onRay({ phase: 'down', uv: uvAt(p, 150, 90), pointerId: 2 });
  p.onRay({ phase: 'leave', pointerId: 2 });
  assert.equal(btn.state.pressed, true, 'a captured press stays pressed until its up');
  p.onRay({ phase: 'up', uv: uvAt(p, 20, 20), pointerId: 2 });
  assert.equal(pressed, 1);
  assert.equal(btn.state.pressed, false);
});

test('a disabled button and a hidden panel take no press', () => {
  const p = mk();
  let n = 0;
  const btn = p.add(button({ x: 0, y: 0, w: 400, h: 200, label: 'x', enabled: false, onPress: () => n++ }));
  assert.equal(p.onRay({ phase: 'down', uv: { x: 0.5, y: 0.5 }, pointerId: 0 }), false);
  btn.set({ enabled: true });
  p.setVisible(false);
  assert.equal(p.onRay({ phase: 'down', uv: { x: 0.5, y: 0.5 }, pointerId: 0 }), false);
  p.setVisible(true);
  assert.equal(p.onRay({ phase: 'down', uv: { x: 0.5, y: 0.5 }, pointerId: 0 }), true);
  p.onRay({ phase: 'up', uv: { x: 0.5, y: 0.5 }, pointerId: 0 });
  assert.equal(n, 1);
});

test('a list turns uv into a row and picks it', () => {
  const p = mk({ height: 400 });
  const picked = [];
  const l = p.add(list({ x: 0, y: 0, w: 400, h: 400, rowH: 80, gap: 0, items: [{ text: 'a' }, { text: 'b' }, { text: 'c' }],
    onPick: (i, it) => picked.push(it.text) }));
  assert.deepEqual(p.widgetAt(uvAt(p, 50, 170)), { widget: l, row: 2 });
  p.onRay({ phase: 'down', uv: uvAt(p, 50, 90), pointerId: 3 });
  p.onRay({ phase: 'up', uv: uvAt(p, 60, 100), pointerId: 3 });
  assert.deepEqual(picked, ['b']);
  // without onPick the list is a display and takes nothing
  const p2 = mk({ height: 400 });
  p2.add(list({ x: 0, y: 0, w: 400, h: 400, rowH: 80, items: [{ text: 'toast' }] }));
  assert.equal(p2.onRay({ phase: 'down', uv: uvAt(p2, 50, 40), pointerId: 0 }), false);
});

test('bindRays registers the quad through the ray-target contract and dispose removes it', () => {
  const targets = [];
  const xr = { addRayTarget(t) { targets.push(t); return () => { t.removed = true; }; } };
  const p = mk();
  p.add(button({ x: 0, y: 0, w: 400, h: 200, label: 'x', onPress: () => {} }));
  p.bindRays(xr);
  assert.equal(targets.length, 1);
  assert.equal(targets[0].object3D, p.mesh);
  assert.equal(typeof targets[0].onRay, 'function');
  assert.equal(targets[0].onRay({ phase: 'down', uv: { x: 0.5, y: 0.5 }, pointerId: 0 }), true);
  const parent = new FakeTHREE.Group();
  parent.add(p.mesh);
  p.dispose();
  assert.equal(targets[0].removed, true);
  assert.equal(p.mesh.parent, null);
  assert.equal(p.texture.disposed, true);
  assert.equal(p.material.disposed, true);
});

test('an icon draws its image when decoded and its glyph otherwise', () => {
  const p = mk();
  const ic = p.add(icon({ x: 0, y: 0, w: 100, h: 100, glyph: '◈', image: { complete: false, naturalWidth: 0 } }));
  p.update(0);
  assert.ok(p.ctx.ops.some((o) => o.op === 'fillText' && o.s === '◈'));
  ic.set({ image: { complete: true, naturalWidth: 64, naturalHeight: 64 } });
  p.ctx.ops.length = 0;
  p.update(1);
  assert.ok(p.ctx.ops.some((o) => o.op === 'drawImage'));
  assert.ok(!p.ctx.ops.some((o) => o.op === 'fillText' && o.s === '◈'));
});

test('HUD panels draw over the world without writing depth', () => {
  const p = mk();
  assert.equal(p.material.depthTest, false);
  assert.equal(p.material.depthWrite, false);
  assert.equal(p.material.transparent, true);
  assert.equal(mk({ overlay: false }).material.depthTest, true);
  p.setOpacity(0);
  assert.equal(p.mesh.visible, false, 'a fully faded panel is not drawn at all');
  p.setOpacity(0.5);
  assert.equal(p.mesh.visible, true);
  assert.equal(p.material.opacity, 0.5);
});

// ---- the look comes from the game's CSS ----
test('every colour the kit and the headset HUD use is a value from the game stylesheets', () => {
  const css = ['styles.css', 'feel-field.css', 'feel-hub.css'].map(read).join('\n').toLowerCase();
  const src = read('engine/xr/ui/theme.js') + read('game/xrHud.js');
  const colours = new Set(src.match(/#[0-9a-fA-F]{6}\b|#[0-9a-fA-F]{3}\b|rgba\([^)]*\)/g));
  assert.ok(colours.size > 30);
  for (const c of colours) assert.ok(css.includes(c.toLowerCase()), `${c} is not in the game CSS`);
  assert.match(read('index.html'), /font-family: 'Segoe UI', system-ui, -apple-system, sans-serif/);
  assert.match(read('engine/xr/ui/theme.js'), /export const FONT = "'Segoe UI', system-ui, -apple-system, sans-serif"/);
});
