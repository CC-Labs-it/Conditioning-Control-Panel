// Lane TAKE (round 5): the way into record mode from the picker (stream/panels.js createPickPanel's optional
// onRecord), on the real UI kit with a fake THREE and a stub canvas (the pattern of stream-panels.test.mjs).
import test from 'node:test';
import assert from 'node:assert/strict';
import * as kit from '../../../dtrh/engine/xr/ui/index.js';
import { createPickPanel, COPY } from '../stream/panels.js';

class V3 { constructor(x = 0, y = 0, z = 0) { this.x = x; this.y = y; this.z = z; } set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; } }
class Euler { constructor() { this.x = 0; this.y = 0; this.z = 0; this.order = 'XYZ'; } set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; } }
class Object3D {
  constructor() { this.position = new V3(); this.rotation = new Euler(); this.scale = new V3(1, 1, 1); this.visible = true; this.userData = {}; this.children = []; this.parent = null; }
  add(o) { o.parent = this; this.children.push(o); }
  remove(o) { this.children = this.children.filter((c) => c !== o); o.parent = null; }
}
const THREE = {
  SRGBColorSpace: 'srgb', LinearMipmapLinearFilter: 1008,
  CanvasTexture: class { constructor(img) { this.image = img; } set needsUpdate(v) { /* not counted here */ } dispose() {} },
  MeshBasicMaterial: class { constructor(o) { Object.assign(this, { opacity: 1 }, o); } dispose() {} },
  PlaneGeometry: class { constructor(w, h) { this.parameters = { width: w, height: h }; } dispose() {} },
  Mesh: class extends Object3D { constructor(g, m) { super(); this.geometry = g; this.material = m; } },
  Group: class extends Object3D {},
};
function stubCanvas(w, h) {
  const texts = [];
  const ctx = {
    texts, font: '10px x', fillStyle: '', strokeStyle: '', lineWidth: 1, globalAlpha: 1, textAlign: 'left', textBaseline: 'alphabetic',
    shadowColor: '', shadowBlur: 0, shadowOffsetY: 0, filter: 'none', letterSpacing: '0px',
    measureText(s) { const px = Number((/(\d+)px/.exec(this.font) || [0, 10])[1]); return { width: String(s).length * px * 0.55 }; },
    fillText(s) { texts.push(String(s)); }, drawImage() {}, stroke() {}, fill() {}, clearRect() { texts.length = 0; },
    createLinearGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arcTo() {}, closePath() {}, clip() {}, translate() {}, rotate() {},
  };
  return { width: w, height: h, getContext: () => ctx };
}
const uvOf = (p, w) => ({ x: (w.x + w.w / 2) / p.width, y: 1 - (w.y + w.h / 2) / p.height });
const press = (p, w, id = 1) => { const uv = uvOf(p, w); p.onRay({ phase: 'down', uv, pointerId: id }); p.onRay({ phase: 'up', uv, pointerId: id }); };
const cards = [{ id: '1', title: 'One', duration: 135, mark: 'strong', bpm: 123, picked: true, pageUrl: 'p1' }];
const none = () => {};

test('the picker offers record mode with one press, and says so while recording', () => {
  let asked = 0;
  const pk = createPickPanel({ THREE, kit, createCanvas: stubCanvas, onPick: none, onLen: none, onRoll: none, onFree: none, onRecord: () => asked++ });
  pk.show({ cards, lengths: [null], len: null });
  assert.equal(pk.rec.visible, true);
  assert.equal(pk.rec.props.label, COPY.record);
  press(pk.panel, pk.rec);
  assert.equal(asked, 1);
  // a press on a card still picks it, the record button never covers one
  const top = pk.cells[0].b.y;
  assert.ok(pk.rec.y + pk.rec.h <= top, 'the button sits above the cards');

  const on = createPickPanel({ THREE, kit, createCanvas: stubCanvas, onPick: none, onLen: none, onRoll: none, onFree: none, onRecord: none, recording: true });
  on.show({ cards, lengths: [null], len: null });
  on.panel.redraw();
  assert.equal(on.rec.props.label, COPY.recordOff);
  assert.ok(on.panel.ctx.texts.includes(COPY.pickRecord), on.panel.ctx.texts.join('|'));
});

test('without onRecord the picker is as it was: no record button', () => {
  const pk = createPickPanel({ THREE, kit, createCanvas: stubCanvas, onPick: none, onLen: none, onRoll: none, onFree: none });
  pk.show({ cards, lengths: [null], len: null });
  assert.equal(pk.rec.visible, false);
  pk.panel.redraw();
  assert.ok(pk.panel.ctx.texts.includes(COPY.pickTitle));
});
