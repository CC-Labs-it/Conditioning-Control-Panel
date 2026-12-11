import test from 'node:test';
import assert from 'node:assert/strict';
import { registerHooks } from 'node:module';
import { readFileSync } from 'node:fs';
const hooks = registerHooks({ resolve(specifier, context, next) {
  const files = { 'three/webgpu': 'three.webgpu.min.js', 'three/tsl': 'three.tsl.min.js' };
  return files[specifier] ? { url: new URL('../vendor/three/build/' + files[specifier], import.meta.url).href, shortCircuit: true } : next(specifier, context);
} });
const { Scene, PerspectiveCamera, Vector3, Matrix4, Vector4, NoBlending } = await import('three/webgpu');
const { panelTransform, createWebMediaScreens } = await import('../render/webMediaScreens.js');
const { programPalette } = await import('../render/media.js');
const slot = { C: [0, 0, -10], X: [1, 0, 0], Y: [0, 1, 0], Z: [0, 0, 1], w: 4, h: 2 };
const camera = new PerspectiveCamera(60, 2, .1, 100); camera.updateMatrixWorld();

test('display-only panel homography exactly matches all world corners under chase tilt', () => {
  const cam = camera.clone(); cam.position.set(2, 4, 7); cam.lookAt(0, 0, -10); cam.updateMatrixWorld();
  const matrix = panelTransform(slot, cam, 1600, 800);
  for (const [x, y] of [[0,0], [1,0], [0,1], [1,1], [.2,.7]]) {
    const actual = new Vector4(x,y,0,1).applyMatrix4(matrix);
    const world = new Vector3(slot.C[0] + (x - .5) * slot.w, (.5 - y) * slot.h, -10).project(cam);
    assert.ok(Math.abs(actual.x / actual.w - (world.x + 1) * 800) < 1e-9);
    assert.ok(Math.abs(actual.y / actual.w - (1 - world.y) * 400) < 1e-9);
  }
});

function fakeDocument() {
  const elements = [];
  return { elements, createElement(tag) {
    const el = { tag, style: {}, children: [], complete: tag === 'img', naturalWidth: tag === 'img' ? 640 : 0,
      append(...xs) { this.children.push(...xs); }, setAttribute() {}, removeAttribute(key) { delete this[key]; }, remove() { this.removed = true; } };
    elements.push(el); return el;
  } };
}

test('world windows have real depth, no GPU pictures, freeze on pause and close on source-off', () => {
  const scene = new Scene(), doc = fakeDocument(), canvas = { clientWidth: 1600, clientHeight: 800,
    style: {}, parentNode: { insertBefore() {} } };
  let on = true, visible = true;
  const source = { src: 'https://images.scrolller.com/a.jpg', complete: true, naturalWidth: 640 };
  const feed = { get ready() { return on ? 1 : 0; }, sourceFor: () => on ? source : null };
  const screens = createWebMediaScreens({ scene, slots: [slot], canvas, document: doc, isVisible: () => visible });
  const mesh = screens.object.children[0];
  assert.equal(mesh.material.depthTest, true); assert.equal(mesh.material.depthWrite, true);
  assert.equal(mesh.material.transparent, false); assert.equal(mesh.material.blending, NoBlending);
  assert.equal(mesh.material.map, null);
  screens.update(.1, { camera }); assert.equal(screens.stats().faces, 0);
  screens.setFeed(feed); screens.update(.1, { camera });
  assert.equal(screens.stats().faces, 1); assert.equal(screens.stats().turn, 0);
  screens.update(20, { camera, paused: true }); assert.equal(screens.stats().turn, 0);
  screens.update(7, { camera }); assert.equal(screens.stats().turn, 1);
  visible = false; screens.update(0, { camera }); assert.equal(screens.stats().faces, 0);
  visible = true; screens.update(0, { camera }); assert.equal(screens.stats().faces, 1);
  on = false; screens.update(0, { camera, paused: true });
  assert.equal(screens.stats().faces, 0);
  const m = new Matrix4(); mesh.getMatrixAt(0,m); assert.equal(m.elements[0], 0);
  assert.equal(doc.elements.filter(e => e.tag === 'img').every(e => !e.src), true);
  screens.dispose(); assert.equal(scene.children.length, 0); assert.equal(canvas.style.zIndex, undefined);
});

test('course palette preserves six visibly distinct Loom inks instead of one forced tint', () => {
  const palettes = Array.from({ length: 6 }, (_, i) => programPalette(['#bd006e','#fff9ff'], i));
  assert.equal(new Set(palettes.map(p => p[0])).size, 6);
  assert.equal(new Set(palettes.map(p => p[1])).size, 6);
  assert.equal(programPalette(null, 2), null);
});

test('post preserves premultiplied depth windows and suppresses them during full-screen effects', () => {
  const src = readFileSync(new URL('../render/post.js', import.meta.url), 'utf8');
  assert.match(src, /vec4\(out\.mul\(alpha\), alpha\)/);
  for (const effect of ['whiteFade', 'submerged', 'fog?.k', 'prevK']) assert.ok(src.includes(effect));
  const display = readFileSync(new URL('../render/webMediaScreens.js', import.meta.url), 'utf8');
  assert.doesNotMatch(display, /new (CanvasTexture|Texture)|drawImage|getImageData|toDataURL|\bfetch\(/);
});

function clipDocument() {
  const elements = [], listeners = {};
  const doc = { elements, hidden: false, addEventListener(t, fn) { listeners[t] = fn; }, removeEventListener(t) { delete listeners[t]; },
    fire(t) { listeners[t]?.(); }, listeners,
    createElement(tag) {
      const el = { tag, style: {}, children: [], complete: tag === 'img', naturalWidth: tag === 'img' ? 640 : 0,
        paused: true, readyState: 0, playbackRate: 1, loads: 0, plays: 0,
        append(...xs) { this.children.push(...xs); }, setAttribute() {}, removeAttribute(key) { delete this[key]; }, remove() { this.removed = true; },
        play() { this.paused = false; this.plays++; return Promise.resolve(); }, pause() { this.paused = true; }, load() { this.loads++; } };
      elements.push(el); return el;
    } };
  return doc;
}

test('clips: nearest faces play under the cap, the rest show posters; pause, hidden tab, Gentle, off-screen and consent-off', () => {
  const scene = new Scene(), doc = clipDocument(), canvas = { clientWidth: 1600, clientHeight: 800, style: {}, parentNode: { insertBefore() {} } };
  const slots = [0, 1, 2].map(k => ({ C: [k * 3 - 3, 0, -10 - k * 5], X: [1, 0, 0], Y: [0, 1, 0], Z: [0, 0, 1], w: 2, h: 1 }));
  const clips = [0, 1, 2].map(k => ({ tagName: 'VIDEO', src: `https://iris.scrolller.com/c${k}.mp4`, poster: `https://images.scrolller.com/c${k}.jpg`, readyState: 1 }));
  let on = true; const visible = new Set([0, 1, 2]);
  const feed = { get ready() { return on ? 3 : 0; }, sourceFor: (s) => on ? clips[s % 3] : null };
  const screens = createWebMediaScreens({ scene, slots, canvas, document: doc, maxPlaying: () => 2, isVisible: (sl) => visible.has(slots.indexOf(sl)) });
  screens.setFeed(feed); screens.update(.1, { camera });
  const vids = doc.elements.filter(e => e.tag === 'video'), imgs = doc.elements.filter(e => e.tag === 'img');
  assert.equal(vids.length, 3);
  assert.deepEqual(vids.map(v => !!v.src), [true, true, false], 'the two nearest faces hold a clip, the far one its poster');
  assert.equal(imgs[2].src, clips[2].poster);
  assert.equal(screens.stats().playing, 2);
  assert.equal(screens.stats().faces, 3, 'posters stand in while clips buffer');
  vids[0].readyState = 2; vids[1].readyState = 2; screens.update(.1, { camera });
  assert.equal(vids[0].style.display, 'block'); assert.equal(imgs[0].src, undefined, 'the poster steps aside for the first frame');
  screens.update(.1, { camera, paused: true });
  assert.equal(screens.stats().playing, 0, 'race pause pauses every clip');
  screens.update(.1, { camera }); assert.equal(screens.stats().playing, 2);
  doc.hidden = true; doc.fire('visibilitychange');
  assert.equal(screens.stats().playing, 0, 'a hidden tab pauses at once');
  screens.update(.1, { camera }); assert.equal(screens.stats().playing, 0);
  doc.hidden = false; screens.update(.1, { camera, gentle: true });
  assert.equal(vids[0].playbackRate, .5, 'Gentle slows clips'); assert.equal(screens.stats().playing, 2);
  visible.delete(0); screens.update(1, { camera });
  assert.equal(vids[0].paused, true); assert.ok(vids[0].src, 'a face just off screen keeps its clip, paused');
  assert.equal(vids[2].src, clips[2].src, 'its decoder goes to the next nearest face');
  screens.update(5, { camera });
  assert.equal(vids[0].src, undefined, 'and lets go after a moment'); assert.ok(vids[0].loads >= 1);
  on = false; screens.update(0, { camera });
  assert.ok(vids.every(v => !v.src), 'consent off frees every clip');
  assert.equal(screens.stats().faces, 0);
  screens.dispose(); assert.equal(doc.listeners.visibilitychange, undefined);
  const display = readFileSync(new URL('../render/webMediaScreens.js', import.meta.url), 'utf8');
  assert.doesNotMatch(display, /crossOrigin|captureStream|requestVideoFrameCallback/);
});

test('windows renderOrder sits after afterimageBackdrop (0.1), rejects videoWidth=0, guards near-plane, falls back to stillFor, and skips unchanged writes', () => {
  const scene = new Scene(), doc = clipDocument(), canvas = { clientWidth: 1600, clientHeight: 800, style: {}, parentNode: { insertBefore() {} } };
  const slots = [
    { C: [0, 0, -10], X: [1, 0, 0], Y: [0, 1, 0], Z: [0, 0, 1], w: 4, h: 2 },
    { C: [5, 0, -12], X: [1, 0, 0], Y: [0, 1, 0], Z: [0, 0, 1], w: 4, h: 2 },
    { C: [0, 0, -0.3], X: [1, 0, 0], Y: [0, 1, 0], Z: [0, 0, 1], w: 4, h: 2 },
  ];
  const vidZeroDim = { tagName: 'VIDEO', src: 'https://ccp.assets/v0.mp4', readyState: 2, videoWidth: 0, videoHeight: 0 };
  const vidNoPoster = { tagName: 'VIDEO', src: 'https://ccp.assets/v1.mp4', readyState: 1, videoWidth: 640, videoHeight: 360 };
  const stillImg = { src: 'https://ccp.assets/still.jpg', complete: true, naturalWidth: 640, naturalHeight: 360 };
  const feed = {
    credit: '',
    get ready() { return 2; },
    sourceFor: (i) => (i % 2 === 0 ? vidZeroDim : vidNoPoster),
    stillFor: () => stillImg,
  };
  const screens = createWebMediaScreens({ scene, slots, canvas, document: doc, maxPlaying: () => 1 });
  const mesh = screens.object.children[0];
  assert.equal(mesh.renderOrder, 0.15);
  screens.setFeed(feed);
  screens.update(0.1, { camera });
  // Slot 0 has videoWidth=0 -> falls back to stillFor; Slot 1 exceeds maxPlaying(1) without poster -> falls back to stillFor;
  // Slot 2 straddles near-plane (nearestZ > -(0.1 + 0.5)) -> hidden!
  assert.equal(screens.stats().faces, 2);
  const vids = doc.elements.filter(e => e.tag === 'video');
  assert.equal(vids[0].style.display, 'none', 'videoWidth=0 never displays clip');
  const nearMat = new Matrix4();
  mesh.getMatrixAt(2, nearMat);
  assert.equal(nearMat.elements[0], 0, 'near-plane straddler closes window matrix');

  // Stationary frame: no redundant transform writes or instanceMatrix uploads
  const panel0 = doc.elements.find(e => e.tag === 'div' && e.style.display === 'block');
  let txWrites = 0;
  let txVal = panel0.style.transform;
  Object.defineProperty(panel0.style, 'transform', {
    get: () => txVal,
    set: (v) => { txWrites++; txVal = v; },
    configurable: true,
  });
  const verBefore = mesh.instanceMatrix.version;
  screens.update(0.1, { camera });
  assert.equal(txWrites, 0, 'unchanged transform does not mutate DOM style');
  assert.equal(mesh.instanceMatrix.version, verBefore, 'unchanged slots do not bump instanceMatrix version');
  screens.dispose();
});

test('pooled panel reuse never leaves orphaned display:none video elements inside panel.el', () => {
  const scene = new Scene(), elements = [];
  const doc = {
    elements, hidden: false, addEventListener() {}, removeEventListener() {},
    createElement(tag) {
      const el = {
        tag, style: {}, children: [], parentNode: null,
        complete: tag === 'img', naturalWidth: tag === 'img' ? 640 : 0, naturalHeight: tag === 'img' ? 360 : 0,
        paused: true, readyState: 0, videoWidth: 1280, videoHeight: 720, playbackRate: 1,
        append(...xs) { for (const c of xs) { if (c) { c.parentNode = this; this.children.push(c); } } },
        insertBefore(node, ref) {
          if (node.parentNode && Array.isArray(node.parentNode.children)) {
            const old = node.parentNode.children.indexOf(node);
            if (old >= 0) node.parentNode.children.splice(old, 1);
          }
          const idx = this.children.indexOf(ref);
          if (idx >= 0) this.children.splice(idx, 0, node); else this.children.push(node);
          node.parentNode = this;
        },
        removeChild(node) {
          const idx = this.children.indexOf(node);
          if (idx >= 0) this.children.splice(idx, 1);
          if (node.parentNode === this) node.parentNode = null;
        },
        setAttribute() {}, removeAttribute(key) { delete this[key]; },
        remove() { this.parentNode?.removeChild?.(this); this.removed = true; },
        play() { this.paused = false; return Promise.resolve(); },
        pause() { this.paused = true; }, load() {},
      };
      elements.push(el);
      return el;
    },
  };
  const canvas = { clientWidth: 1600, clientHeight: 800, style: {}, parentNode: { insertBefore() {} } };
  const slots = Array.from({ length: 6 }, (_, i) => ({
    C: [i * 2 - 5, 0, -10 - i * 3], X: [1, 0, 0], Y: [0, 1, 0], Z: [0, 0, 1], w: 3, h: 2,
  }));
  const visible = new Set([0, 1, 2, 3, 4, 5]);
  const vidA = { tagName: 'VIDEO', src: 'https://ccp.assets/a.mp4', readyState: 2, videoWidth: 1280, videoHeight: 720 };
  const vidB = { tagName: 'VIDEO', src: 'https://ccp.assets/b.mp4', readyState: 2, videoWidth: 1280, videoHeight: 720 };
  const still = { src: 'https://ccp.assets/still.jpg', complete: true, naturalWidth: 640, naturalHeight: 360 };
  let useVideo = true;
  const feed = {
    credit: '',
    get ready() { return 2; },
    sourceFor: (i) => (useVideo ? (i % 2 === 0 ? vidA : vidB) : still),
    stillFor: () => still,
  };
  const screens = createWebMediaScreens({
    scene, slots, canvas, document: doc,
    maxPlaying: () => 2, poolVideos: true,
    isVisible: (sl) => visible.has(slots.indexOf(sl)),
  });
  screens.setFeed(feed);
  screens.update(0.1, { camera });
  for (const v of elements.filter(e => e.tag === 'video')) v.readyState = 2;
  screens.update(0.1, { camera });

  // Move slots 0 & 1 offscreen briefly (keep=true), then swap remaining slots to stills and bring slots back.
  visible.delete(0); visible.delete(1);
  screens.update(0.2, { camera });
  useVideo = false;
  screens.update(0.2, { camera });
  visible.add(0); visible.add(1);
  screens.update(0.2, { camera });

  const panels = elements.filter(e => e.tag === 'div' && e.children.some(c => c.tag === 'img'));
  for (const p of panels) {
    const vidsInPanel = p.children.filter(c => c.tag === 'video');
    assert.ok(vidsInPanel.length <= 1, `panel should have at most 1 video child, got ${vidsInPanel.length}`);
    for (const v of vidsInPanel) {
      assert.equal(v.style.display, 'block', 'any attached video in a panel must be the active displayed one');
    }
  }
  screens.dispose();
});

test('turn rotation keeps previous decoded still visible while replacement stillUrl is decoding', () => {
  const scene = new Scene(), elements = [];
  const doc = {
    elements, hidden: false, addEventListener() {}, removeEventListener() {},
    createElement(tag) {
      const el = {
        tag, style: {}, children: [], parentNode: null,
        complete: tag === 'img', naturalWidth: tag === 'img' ? 640 : 0, naturalHeight: tag === 'img' ? 360 : 0,
        paused: true, readyState: 0, playbackRate: 1,
        append(...xs) { for (const c of xs) { if (c) { c.parentNode = this; this.children.push(c); } } },
        insertBefore(node, ref) {
          const idx = this.children.indexOf(ref);
          if (idx >= 0) this.children.splice(idx, 0, node); else this.children.push(node);
          node.parentNode = this;
        },
        setAttribute() {}, removeAttribute(key) { delete this[key]; },
        remove() { this.removed = true; },
        play() { this.paused = false; return Promise.resolve(); }, pause() { this.paused = true; }, load() {},
      };
      elements.push(el);
      return el;
    },
  };
  const canvas = { clientWidth: 1600, clientHeight: 800, style: {}, parentNode: { insertBefore() {} } };
  const stillA = { src: 'https://ccp.assets/a.jpg', complete: true, naturalWidth: 640, naturalHeight: 360 };
  const stillB = { src: 'https://ccp.assets/b.jpg', complete: true, naturalWidth: 640, naturalHeight: 360 };
  const feed = {
    credit: '',
    get ready() { return 2; },
    sourceFor: (i) => (i % 2 === 0 ? stillA : stillB),
    stillFor: () => stillA,
  };
  const screens = createWebMediaScreens({ scene, slots: [slot], canvas, document: doc });
  const mesh = screens.object.children[0];
  screens.setFeed(feed);
  screens.update(0.1, { camera });

  const imgs = elements.filter(e => e.tag === 'img');
  const visibleImg = imgs.find(i => i.src === stillA.src);
  assert.ok(visibleImg, 'panel creates a display img');

  // Simulate async decode pending on newly created preloadImg when turn rotates to stillB
  let nextReady = false;
  const origCreate = doc.createElement.bind(doc);
  doc.createElement = (tag) => {
    const el = origCreate(tag);
    if (tag === 'img') {
      Object.defineProperty(el, 'complete', { get: () => nextReady, configurable: true });
      Object.defineProperty(el, 'naturalWidth', { get: () => (nextReady ? 640 : 0), configurable: true });
      Object.defineProperty(el, 'naturalHeight', { get: () => (nextReady ? 360 : 0), configurable: true });
    }
    return el;
  };

  screens.update(7.0, { camera });
  const preloadImg = elements.find(e => e.tag === 'img' && e !== visibleImg);
  assert.ok(preloadImg, 'lazy preload img created on turn rotation');
  assert.equal(screens.stats().faces, 1, 'screen stays populated during preload');
  assert.equal(visibleImg.src, stillA.src, 'previous still remains visible while replacement decodes');
  assert.equal(preloadImg.src, stillB.src, 'preload img starts loading replacement');
  const m = new Matrix4();
  mesh.getMatrixAt(0, m);
  assert.ok(m.elements[0] !== 0, 'window matrix stays open');

  nextReady = true;
  screens.update(0.05, { camera });
  assert.equal(visibleImg.src, stillB.src, 'swaps to replacement once decoded');
  screens.dispose();
});

test.after(() => hooks.deregister());
