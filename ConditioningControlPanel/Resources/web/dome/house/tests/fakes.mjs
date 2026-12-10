// The house tests' fakes: a fake THREE and a stub canvas (the pattern of dome/cut/tests/stream-panels.test.mjs), a
// fake session object, a press on a kit panel widget, and a memory store.
class V3 { constructor(x = 0, y = 0, z = 0) { this.x = x; this.y = y; this.z = z; } set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; } }
class Euler { constructor() { this.x = 0; this.y = 0; this.z = 0; this.order = 'XYZ'; } set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; } }
class Object3D {
  constructor() { this.position = new V3(); this.rotation = new Euler(); this.scale = new V3(1, 1, 1); this.visible = true; this.userData = {}; this.children = []; this.parent = null; }
  add(o) { o.parent = this; this.children.push(o); }
  remove(o) { this.children = this.children.filter((c) => c !== o); o.parent = null; }
}
export const THREE = {
  SRGBColorSpace: 'srgb', LinearMipmapLinearFilter: 1008,
  CanvasTexture: class { constructor(img) { this.image = img; } set needsUpdate(v) { /* not counted here */ } dispose() {} },
  MeshBasicMaterial: class { constructor(o) { Object.assign(this, { opacity: 1 }, o); } dispose() {} },
  PlaneGeometry: class { constructor(w, h) { this.parameters = { width: w, height: h }; } dispose() {} },
  Mesh: class extends Object3D { constructor(g, m) { super(); this.geometry = g; this.material = m; } },
  Group: class extends Object3D {},
};
export function stubCanvas(w, h) {
  const texts = [];
  const ctx = {
    texts, font: '10px x', fillStyle: '', strokeStyle: '', lineWidth: 1, globalAlpha: 1, textAlign: 'left', textBaseline: 'alphabetic',
    shadowColor: '', shadowBlur: 0, shadowOffsetY: 0, filter: 'none', letterSpacing: '0px',
    measureText(s) { const px = Number((/(\d+)px/.exec(this.font) || [0, 10])[1]); return { width: String(s).length * px * 0.55 }; },
    fillText(s) { texts.push(String(s)); }, drawImage() {}, stroke() {}, fill() {}, fillRect() {}, clearRect() { texts.length = 0; },
    createLinearGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arc() {}, arcTo() {}, closePath() {}, clip() {}, translate() {}, rotate() {},
  };
  return { width: w, height: h, getContext: () => ctx };
}
/** Every text drawn on a panel's canvas at its last redraw. */
export const textsOf = (p) => { p.redraw(); return p.ctx.texts.slice(); };
/** Lane DOORS: the texts of a doors screen and of the small quads of its own that hang on it (doors.js, ownquads.js). */
export const screenTextsOf = (p) => [...textsOf(p), ...p.mesh.children.filter((c) => c.userData && c.userData.ownCanvas).flatMap((c) => c.userData.ownCanvas.getContext('2d').texts)];
export const uvOf = (p, w) => ({ x: (w.x + w.w / 2) / p.width, y: 1 - (w.y + w.h / 2) / p.height });
export const press = (p, w, id = 1) => { const uv = uvOf(p, w); p.onRay({ phase: 'down', uv, pointerId: id }); p.onRay({ phase: 'up', uv, pointerId: id }); };
export const memStore = () => { const m = new Map(); return { getItem: (k) => (m.has(k) ? m.get(k) : null), setItem: (k, v) => m.set(k, String(v)), m }; };

/** A session object as dtrh/engine/xr/session.js's xr: on(event, fn), addRayTarget, presenting, emit for the test. */
export function fakeXr() {
  const ls = new Map();
  const rays = new Set();
  const xr = {
    presenting: true,
    on(ev, fn) { if (!ls.has(ev)) ls.set(ev, new Set()); ls.get(ev).add(fn); return () => ls.get(ev).delete(fn); },
    addRayTarget(t) { rays.add(t); return () => rays.delete(t); },
    emit(ev, a) { for (const fn of [...(ls.get(ev) || [])]) fn(a); },
    count(ev) { return ls.has(ev) ? ls.get(ev).size : 0; },
    rays,
    head: { position: new V3(), quaternion: { x: 0, y: 0, z: 0, w: 1 } },
  };
  return xr;
}
