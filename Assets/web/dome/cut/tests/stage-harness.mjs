// Lane STAGE (round 9): the PLAY lane mounted in node, the harness of play-smoke.test.mjs shared by the stage-* tests (not a test file itself).
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';
import { createCut } from '../core/contract.js';

import { createAudio } from '../core/audio.js';


// ---- stand-ins: a 2D canvas that draws nothing, a fetch and an image decoder that hand back a picture -------------
class Ctx2D {
  constructor(c) { this.canvas = c; this.font = ''; }
  measureText(s) { return { width: String(s).length * 40 }; }
  getImageData(x, y, w, h) { return { data: new Uint8ClampedArray(w * h * 4).fill(128) }; }
}
for (const m of ['clearRect', 'fillRect', 'fillText', 'strokeText', 'drawImage', 'save', 'restore', 'beginPath', 'closePath', 'moveTo', 'lineTo', 'arc', 'arcTo', 'quadraticCurveTo', 'fill', 'stroke', 'scale', 'translate', 'rotate', 'setTransform', 'putImageData', 'rect', 'clip']) Ctx2D.prototype[m] = function () {};
Ctx2D.prototype.createLinearGradient = () => ({ addColorStop() {} });
Ctx2D.prototype.createRadialGradient = () => ({ addColorStop() {} });
globalThis.OffscreenCanvas = class { constructor(w, h) { this.width = w; this.height = h; } getContext() { return new Ctx2D(this); } };
globalThis.fetch = async () => ({ ok: true, status: 200, blob: async () => ({}), arrayBuffer: async () => new ArrayBuffer(8), headers: { get: () => 'image/jpeg' } });
globalThis.createImageBitmap = async () => ({ width: 800, height: 1000, close() {} });

// the DtRH settings module imports from the web root ('/dtrh/...'), as the page serves it
const webRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..', '..');
registerHooks({ resolve(spec, ctx, next) { return spec.startsWith('/dtrh/') ? { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true } : next(spec, ctx); } });
const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
export const { mount } = await import('../play/index.js');

/** A canvas that only keeps its listeners, 1280 by 720 CSS pixels. */
export function fakeCanvas() {
  const on = {};
  return {
    addEventListener(n, f) { (on[n] || (on[n] = [])).push(f); },
    removeEventListener(n, f) { if (on[n]) on[n] = on[n].filter((g) => g !== f); },
    getBoundingClientRect() { return { left: 0, top: 0, width: 1280, height: 720 }; },
    fire(n, e) { for (const f of on[n] || []) f(e); },
  };
}

export function stage(query = '', { canvas = null, presenting = false, controllers = null } = {}) {
  const cut = createCut();
  cut.audio = createAudio({ AudioContextCtor: null });
  const scene = new THREE.Scene();
  const head = new THREE.PerspectiveCamera();
  const xr = { presenting, on: () => () => {}, addRayTarget: () => () => {}, haptics: [], head, rig: new THREE.Group(), hands: {} };
  xr.haptic = (hand) => { xr.haptics.push(hand); return 1; };
  const renderer = { xr: { getController: (i) => (controllers ? controllers[i] : null) }, domElement: canvas, info: { render: { calls: 0 } }, initTexture() {} };
  const field = new THREE.Group();
  scene.add(field);
  const camera = new THREE.PerspectiveCamera(75, 16 / 9, 0.05, 60);
  scene.add(camera);
  let picked = 0, released = 0;
  const media = { items: [{ id: 'x' }], pick: async () => [{ id: 'p' + (++picked), url: '/still', remote: true }], release: () => { released++; } };
  const dome = { preset: null, on: () => () => {} };
  const events = { spawn: [], shot: [], pop: [], cut: [], wordcut: [], miss: [], payload: [], score: 0 };
  for (const k of ['spawn', 'shot', 'pop', 'cut', 'wordcut', 'miss', 'payload']) cut.on(k, (e) => events[k].push({ ...e, now: cut.time() }));
  cut.on('score', () => { events.score++; });
  return { cut, xr, renderer, field, scene, camera, media, dome, events, canvas, counts: () => ({ picked, released }),
    params: new URLSearchParams(query), boot: { camera, motion: { level: 'full' } } };
}
export async function mountIt(s) {
  const h = await mount({ THREE, renderer: s.renderer, scene: s.scene, world: new THREE.Group(), field: s.field, xr: s.xr, dome: s.dome, media: s.media, cut: s.cut, boot: s.boot, params: s.params });
  s.cut.setPhase('play');
  return h;
}
/** Steps the clock and the lane; before(t) runs after the clock moved and before the lane's frame. */
export async function frames(s, h, seconds, before = null, dt = 1 / 60) {
  const steps = Math.round(seconds / dt);
  for (let i = 0; i < steps; i++) {
    s.cut.tick(dt);
    if (before) before(s.cut.time(), dt);
    h.frame(dt);
    if (i % 30 === 0) await new Promise((r) => setImmediate(r));   // the picture loads resolve between frames
  }
}
export const far = (p) => Math.hypot(p.x, p.y, p.z);
export const HAND = { x: 0.17, y: -0.3, z: -0.28 };
export { THREE };
