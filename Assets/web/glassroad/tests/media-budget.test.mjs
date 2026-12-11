import test from 'node:test';
import assert from 'node:assert/strict';
import { registerHooks } from 'node:module';

const hooks = registerHooks({
  resolve(specifier, context, next) {
    const files = { 'three': 'three.webgpu.min.js', 'three/webgpu': 'three.webgpu.min.js', 'three/tsl': 'three.tsl.min.js' };
    return files[specifier] ? { url: new URL('../vendor/three/build/' + files[specifier], import.meta.url).href, shortCircuit: true } : next(specifier, context);
  },
});
const { Scene, PerspectiveCamera } = await import('three/webgpu');
const { mediaBudgetFor, isGifUrl, createMediaBudget } = await import('../render/mediaBudget.js');
const { createWebMediaScreens } = await import('../render/webMediaScreens.js');
const { createMediaSlots } = await import('../render/media.js');
hooks.deregister();

function makeRasterDoc({ taint = false } = {}) {
  const elements = [], listeners = {}, drawCalls = [];
  const doc = {
    elements, hidden: false, drawCalls,
    addEventListener(t, fn) { listeners[t] = fn; },
    removeEventListener(t) { delete listeners[t]; },
    createElement(tag) {
      const el = {
        tag, style: {}, children: [], width: 0, height: 0,
        complete: tag === 'img', naturalWidth: tag === 'img' ? 640 : 0, naturalHeight: tag === 'img' ? 360 : 0,
        paused: true, readyState: 0, playbackRate: 1, loads: 0, plays: 0,
        append(...xs) { this.children.push(...xs); },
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
        setAttribute() {},
        removeAttribute(key) { delete this[key]; },
        remove() { this.parentNode?.removeChild?.(this); this.removed = true; },
        play() { this.paused = false; this.plays++; return Promise.resolve(); },
        pause() { this.paused = true; },
        load() { this.loads++; },
        getContext() {
          return {
            clearRect() {},
            drawImage(src, x, y, w, h) { drawCalls.push({ src: src.src, w, h }); },
          };
        },
        toDataURL(mime = 'image/png') {
          if (taint) throw new Error('SecurityError');
          return `data:${mime};base64,STILL_${el.width}x${el.height}`;
        },
      };
      elements.push(el);
      return el;
    },
  };
  return doc;
}

test('mediaBudgetFor enforces strict tier and shmCompositor limits', () => {
  const high = mediaBudgetFor({ tier: 'high', shmCompositor: false });
  const mid = mediaBudgetFor({ tier: 'mid', shmCompositor: false });
  const shm = mediaBudgetFor({ tier: 'high', shmCompositor: true });
  const phone = mediaBudgetFor({ tier: 'phone', shmCompositor: false });

  assert.ok(high.maxVideos <= 4 && mid.maxVideos <= 4);
  assert.ok(shm.maxVideos <= 2 && phone.maxVideos <= 2);
  assert.equal(shm.maxSpareVideos, 0);
  assert.equal(phone.maxSpareVideos, 0);
  assert.ok(high.maxAnimGifs >= 8 && high.maxAnimGifs <= 12);
  assert.ok(shm.maxAnimGifs >= 2 && shm.maxAnimGifs <= 6);
  assert.ok(phone.maxAnimGifs <= 2);
  assert.equal(high.maxDomPanels, 64);
  assert.equal(mid.maxDomPanels, 48);
  assert.equal(shm.maxDomPanels, 36);
  assert.equal(phone.maxDomPanels, 24);
  assert.ok(isGifUrl('https://ccp.assets/ccp.race-folder/1/anim.gif?t=1'));
  assert.equal(isGifUrl('https://ccp.assets/ccp.race-folder/1/pic.jpg'), false);
});

test('mediaBudget rasterizes excess GIFs to cached stills, captures video posters, and handles tainted origins', () => {
  const doc = makeRasterDoc();
  const budget = createMediaBudget({ tier: 'high', shmCompositor: true, document: doc, maxCapturesPerTick: 2 });
  budget.beginFrame(0.016);
  // On shmCompositor, allowAnimate skips eager still warming until off-budget.
  const shmGif = { src: 'https://ccp.assets/a.gif', complete: true, naturalWidth: 1024, naturalHeight: 512 };
  const animRes = budget.resolveImage(shmGif, { allowAnimate: true });
  assert.equal(animRes.url, shmGif.src);
  assert.equal(animRes.animated, true);
  assert.equal(doc.drawCalls.length, 0, 'shmCompositor skips eager still warming while animated');

  // Off-budget call rasterizes to stillMaxEdge (256 on shm) and caches it
  const frozenRes = budget.resolveImage(shmGif, { allowAnimate: false });
  assert.equal(frozenRes.animated, false);
  assert.equal(frozenRes.frozen, true);
  assert.match(frozenRes.url, /^data:image\/webp;base64,STILL_256x128$/);
  assert.equal(doc.drawCalls.length, 1, 'cached still avoids redundant rasterization');

  // Video poster capture & cooldown enforcement
  const vid = { src: 'https://ccp.assets/clip.mp4', readyState: 2, videoWidth: 1280, videoHeight: 720 };
  const poster = budget.captureVideoPoster(vid, vid.src);
  assert.match(poster, /^data:image\/webp;base64,STILL_256x144$/);
  assert.equal(budget.posterFor(vid.src), poster);

  const slot = { src: '', lastSwapAt: -Infinity, freedAt: -Infinity };
  assert.equal(budget.canSwapVideo(slot, 'https://ccp.assets/v1.mp4'), true);
  budget.noteVideoOpen(slot, 'https://ccp.assets/v1.mp4');
  assert.equal(budget.canSwapVideo(slot, 'https://ccp.assets/v2.mp4'), false, 'cooldown blocks immediate src swap on shm');
  budget.beginFrame(2.5);
  assert.equal(budget.canSwapVideo(slot, 'https://ccp.assets/v2.mp4'), true, 'cooldown expires after 2.0s');
  budget.dispose();

  // Cross-origin tainted canvas does not throw
  const taintBudget = createMediaBudget({ tier: 'high', document: makeRasterDoc({ taint: true }) });
  taintBudget.beginFrame(0.016);
  const remoteGif = { src: 'https://images.scrolller.com/x.gif', complete: true, naturalWidth: 400, naturalHeight: 400 };
  const res = taintBudget.resolveImage(remoteGif, { allowAnimate: false });
  assert.equal(res.ready, false);
  assert.equal(res.taintedOrPending, true);
  taintBudget.dispose();
});

test('60-slot mixed GIF/MP4/JPG world never creates 50 video elements and caps animating GIFs on shmCompositor', () => {
  const scene = new Scene(), doc = makeRasterDoc();
  const canvas = { clientWidth: 1920, clientHeight: 1080, style: {}, parentNode: { insertBefore() {} } };
  const cam = new PerspectiveCamera(60, 16 / 9, 0.1, 1000);
  cam.updateMatrixWorld();

  const slots = Array.from({ length: 60 }, (_, i) => ({
    C: [((i % 5) - 2) * 5, 1, -12 - i * 4],
    X: [1, 0, 0], Y: [0, 1, 0], Z: [0, 0, 1], w: 3, h: 2,
  }));
  const gifs = Array.from({ length: 20 }, (_, i) => ({ src: `https://ccp.assets/g${i}.gif`, complete: true, naturalWidth: 500, naturalHeight: 500 }));
  const vids = Array.from({ length: 10 }, (_, i) => ({ tagName: 'VIDEO', src: `https://ccp.assets/v${i}.mp4`, readyState: 1 }));
  const jpgs = Array.from({ length: 5 }, (_, i) => ({ src: `https://ccp.assets/j${i}.jpg`, complete: true, naturalWidth: 640, naturalHeight: 360 }));
  const mixed = [...gifs, ...vids];
  const feed = {
    credit: '',
    get ready() { return mixed.length; },
    sourceFor: (i) => mixed[i % mixed.length],
    stillFor: (i) => jpgs[i % jpgs.length],
  };

  const screens = createWebMediaScreens({
    scene, slots, canvas, document: doc,
    tier: () => 'high',
    shmCompositor: () => true,
    maxPlaying: () => 2,
  });
  screens.setFeed(feed);
  // Step through multiple 7s turns to simulate driving and feed rotation
  for (let step = 0; step < 5; step++) screens.update(7.1, { camera: cam });

  const createdVideos = doc.elements.filter(e => e.tag === 'video');
  assert.ok(createdVideos.length <= 2, `expected <= 2 pooled <video> elements on shmCompositor, got ${createdVideos.length}`);
  const st = screens.stats();
  assert.ok(st.clips <= 2, `expected <= 2 active clips, got ${st.clips}`);
  assert.ok(st.animGifs <= 2, `expected <= 2 animating GIFs on shmCompositor, got ${st.animGifs}`);
  assert.ok(st.faces >= 30 && st.faces <= 36, `expected up to 36 visible DOM panels populated on shmCompositor, got ${st.faces}`);
  screens.dispose();
});

test('pickStillFallback scans beyond 4 consecutive GIFs when capture budget is exhausted', () => {
  const scene = new Scene(), doc = makeRasterDoc();
  const canvas = { clientWidth: 1920, clientHeight: 1080, style: {}, parentNode: { insertBefore() {} } };
  const cam = new PerspectiveCamera(60, 16 / 9, 0.1, 1000);
  cam.updateMatrixWorld();

  const slots = Array.from({ length: 8 }, (_, i) => ({
    C: [(i - 4) * 4, 1, -12 - i * 2],
    X: [1, 0, 0], Y: [0, 1, 0], Z: [0, 0, 1], w: 3, h: 2,
  }));
  // 8 GIFs followed by 1 JPG at index 8 (beyond the old 4-probe loop)
  const gifs = Array.from({ length: 8 }, (_, i) => ({ src: `https://ccp.assets/g${i}.gif`, complete: true, naturalWidth: 500, naturalHeight: 500 }));
  const jpg = { src: 'https://ccp.assets/non_gif.jpg', complete: true, naturalWidth: 640, naturalHeight: 360 };
  const stills = [...gifs, jpg];
  const videos = Array.from({ length: 8 }, (_, i) => ({ tagName: 'VIDEO', src: `https://ccp.assets/v${i}.mp4`, readyState: 1 }));
  const feed = {
    credit: '',
    get ready() { return videos.length; },
    get stillCount() { return stills.length; },
    sourceFor: (i) => videos[i % videos.length],
    stillFor: (i) => stills[i % stills.length],
  };
  const budget = createMediaBudget({ tier: 'high', shmCompositor: true, document: doc, maxCapturesPerTick: 0 });
  const screens = createWebMediaScreens({
    scene, slots, canvas, document: doc, budget,
    tier: () => 'high', shmCompositor: () => true, maxPlaying: () => 0,
  });
  screens.setFeed(feed);
  screens.update(0.1, { camera: cam });
  assert.equal(screens.stats().faces, 8, 'all 8 panels populate even with capture budget exhausted');
  assert.equal(screens.stats().animGifs, 2, 'first 2 slots use the shm animGif budget');
  const shownImgs = doc.elements.filter(e => e.tag === 'img' && e.src === jpg.src);
  assert.equal(shownImgs.length, 6, 'all 6 off-budget slots find the non-GIF beyond 4 consecutive GIFs');
  screens.dispose();
  budget.dispose();
});

test('media.js keeps errored or blankSource slots off visible mesh so Loom placeholder renders cleanly', () => {
  const gradient = { addColorStop() {} };
  const context = new Proxy({}, { get: (o, k) => (k in o ? o[k] : /Gradient/.test(k) ? () => gradient : () => {}) });
  const make = (width, height) => ({ width, height, getContext: () => context });
  const slot = { id: 'err-slot', frame: 'billboard', w: 8, h: 4, C: [0, 3, -10], X: [1, 0, 0], Y: [0, 1, 0], Z: [0, 0, 1], phone: true };
  const media = createMediaSlots(null, { id: 'test' }, { layout: { slots: [] }, extraSlots: [slot], make });

  const listeners = {};
  const badImg = {
    complete: true, naturalWidth: 0, naturalHeight: 0, error: { code: 4 },
    addEventListener(t, fn) { listeners[t] = fn; }, removeEventListener(t) { delete listeners[t]; },
  };
  media.setSource(slot.id, { kind: 'image', el: badImg });
  const mesh = media.object.getObjectByName('media-world-source-' + slot.id);
  assert.equal(mesh.visible, false, 'errored zero-dimension image stays hidden on Loom placeholder');

  // If a borrowed video errors AFTER an upload, it reverts off blankSource to Loom placeholder
  const clip = {
    readyState: 2, videoWidth: 640, videoHeight: 360, loop: true, paused: true, currentTime: 0, duration: 5,
    play() { this.paused = false; return Promise.resolve(); }, pause() { this.paused = true; },
    addEventListener() {}, removeEventListener() {}, removeAttribute() {}, load() {},
  };
  media.setSource(slot.id, { kind: 'video', el: clip, borrowed: true });
  media.update(1 / 60, { eye: [0, 3, 0] });
  assert.equal(mesh.visible, true);
  clip.error = { code: 3 };
  media.update(0.2, { eye: [0, 3, 0] });
  assert.equal(mesh.visible, false, 'post-upload video error reverts mesh visibility to Loom placeholder');
  // Errored or seeking non-shared video never sets needsUpdate=true or leaves mesh visible
  const badVid = {
    readyState: 2, seeking: true, videoWidth: 640, videoHeight: 360, loop: true, paused: true, currentTime: 0, duration: 5,
    play() { this.paused = false; return Promise.resolve(); }, pause() { this.paused = true; },
    addEventListener() {}, removeEventListener() {}, removeAttribute() {}, load() {},
  };
  media.setSource(slot.id, { kind: 'video', el: badVid, borrowed: true });
  media.update(1 / 60, { eye: [0, 3, 0] });
  assert.equal(mesh.visible, false, 'seeking video defers upload and keeps Loom placeholder');
  media.dispose();
});
