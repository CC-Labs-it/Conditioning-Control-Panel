import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

/* The headset's video uploads (VR wave 8, lane N): engine/xr/video/videoGate.js lets a clip's frame reach its
 * texture only when a new frame was presented, never mid-seek, never before data, never in a loop's last
 * moments and at most once a rendered frame; a card wears its poster until a live frame is in and again when
 * the clip stalls; a retired element is unloaded only on the next frame; the page holds one decoder budget.
 * Proven with the vendored three.js (no renderer), fake <video> elements and a fake clock. Nothing here can
 * show whether the Quest's decoder still hands a broken buffer to a gated upload: only the headset can. */

const here = path.dirname(fileURLToPath(import.meta.url));
const webRoot = path.join(here, '..', '..');
const threeUrl = pathToFileURL(path.join(here, '..', '..', 'vendor', 'three', 'three.module.min.js')).href;
registerHooks({
  resolve(spec, ctx, next) {
    if (spec === 'three') return next(threeUrl, ctx);
    if (spec.startsWith('/dtrh/')) return next(pathToFileURL(path.join(webRoot, spec)).href, ctx);
    return next(spec, ctx);
  },
});
const read = (rel) => fs.readFileSync(path.join(here, '..', rel), 'utf8');

// ---- a small fake page ----
const draws = [];
function stubCtx(canvas) {
  const noop = () => {};
  return {
    fillStyle: '', strokeStyle: '', globalAlpha: 1, font: '', textAlign: '', textBaseline: '', lineWidth: 1,
    shadowColor: '', shadowBlur: 0, globalCompositeOperation: '', imageSmoothingQuality: '',
    createRadialGradient: () => ({ addColorStop: noop }), createLinearGradient: () => ({ addColorStop: noop }),
    fillRect: noop, beginPath: noop, moveTo: noop, arcTo: noop, arc: noop, closePath: noop, fill: noop, stroke: noop,
    fillText: noop, clearRect: noop, measureText: (s) => ({ width: String(s).length * 10 }),
    drawImage: (src) => { draws.push({ canvas, src }); },
  };
}
const makeCanvas = (w = 0, h = 0) => { const c = { width: w, height: h, style: {} }; c.getContext = () => stubCtx(c); return c; };

/** A <video> the test drives: present() fires the frame callbacks; clock() is its currentTime. */
class FakeVideo {
  constructor({ rvfc = true, readyState = 0, clock = null } = {}) {
    this.l = {}; this.readyState = readyState; this.paused = true; this.seeking = false; this.loop = true;
    this.videoWidth = 640; this.videoHeight = 360; this.duration = 3; this.style = {}; this._ct = 0; this.clock = clock;
    this.cbs = new Map(); this.nextId = 1;
    if (rvfc) {
      this.requestVideoFrameCallback = (f) => { const id = this.nextId++; this.cbs.set(id, f); return id; };
      this.cancelVideoFrameCallback = (id) => { this.cbs.delete(id); };
    }
  }
  get currentTime() { return this.clock ? this.clock(this) : this._ct; }
  set currentTime(v) { this._ct = v; }
  present() { const fs2 = [...this.cbs.values()]; this.cbs.clear(); for (const f of fs2) f(0, { mediaTime: this.currentTime }); }
  addEventListener(t, f) { (this.l[t] || (this.l[t] = [])).push(f); }
  removeEventListener(t, f) { this.l[t] = (this.l[t] || []).filter((x) => x !== f); }
  fire(t) { for (const f of (this.l[t] || []).slice()) f(); }
  setAttribute(k, v) { if (k === 'src') this.src = v; }
  getAttribute(k) { return k === 'src' ? (this.src || null) : null; }
  removeAttribute(k) { if (k === 'src') this.src = ''; }
  load() { if (!this.src) { this.readyState = 0; return; } setTimeout(() => { this.readyState = 2; this.fire('loadedmetadata'); this.fire('loadeddata'); }, 1); }
  play() { this.paused = false; if (!this.t0) this.t0 = performance.now(); return Promise.resolve(); }
  pause() { this.paused = true; }
}
const store = new Map();
globalThis.localStorage = { getItem: (k) => (store.has(k) ? store.get(k) : null), setItem: (k, v) => store.set(k, String(v)), removeItem: (k) => store.delete(k) };
const fakeWindow = new EventTarget();
Object.assign(fakeWindow, { innerWidth: 1280, innerHeight: 720, devicePixelRatio: 1, location: { search: '' } });
globalThis.window = fakeWindow;
globalThis.location = fakeWindow.location;
if (!globalThis.navigator || !globalThis.navigator.userAgent) {
  Object.defineProperty(globalThis, 'navigator', { value: { platform: 'Win32', userAgent: 'node test Chrome' }, configurable: true });
}
// spawner clips advance with real time while they play, so the gate's clock fallback sees new frames
const realClock = (v) => (v.paused || !v.t0 ? v._ct : ((performance.now() - v.t0) / 1000) % v.duration);
globalThis.document = {
  hidden: false,
  createElement: (tag) => (tag === 'canvas' ? makeCanvas()
    : tag === 'video' ? new FakeVideo({ rvfc: false, clock: realClock }) : { style: {}, addEventListener() {}, removeEventListener() {} }),
  createElementNS: () => ({ style: {}, addEventListener() {}, removeEventListener() {} }),
  documentElement: { dataset: {} }, addEventListener() {}, removeEventListener() {}, querySelectorAll: () => [],
};
globalThis.fetch = async () => ({ blob: async () => ({ type: 'image/webp' }), arrayBuffer: async () => new ArrayBuffer(8) });
globalThis.createImageBitmap = async () => ({ width: 1200, height: 900, close() {} });

const THREE = await import('three');
const quality = await import('../shared/quality.js');
const VG = await import('../engine/xr/video/videoGate.js');
const { createSpawner } = await import('../engine/spawner.js');
const { buildLoopLayout } = await import('../engine/tunnel.js');
const cards = await import('../engine/xr/cards/wallCards.js');
const VB = quality.XR_BUDGET.video;
const C = VG.counters;

/** A gate on a fake clock; upload() records what it was handed and says it landed. */
function rig(pathName = 'rvfc', maxDecoders = VB.maxDecoders) {
  VG.resetVideoGate({ path: pathName, maxDecoders });
  const clock = { t: 1000 };
  const uploads = [];
  const gate = VG.createVideoGate({ THREE, upload: (tex) => { uploads.push(tex); return true; }, now: () => clock.t, createCanvas: makeCanvas });
  // one rendered frame at 90 Hz: the gate's frame first, then each card's tick
  const frame = (entries, playing = true, iv = 1 / 20) => {
    clock.t += 1000 / 90;
    gate.frame();
    for (const e of entries) e.tick(iv, playing);
  };
  return { gate, clock, uploads, frame };
}

test('video gate: the vtex flag picks the path, rvfc by default', () => {
  assert.equal(VG.readVtexFlag(''), 'rvfc');
  assert.equal(VG.readVtexFlag('?host=web&vtex=direct'), 'direct');
  assert.equal(VG.readVtexFlag('?vtex=canvas'), 'canvas');
  assert.equal(VG.readVtexFlag('?vtex=rvfc'), 'rvfc');
  assert.equal(VG.readVtexFlag('?vtex=bogus'), 'rvfc');
  VG.resetVideoGate({ path: 'canvas' });
  assert.equal(C.path, 2);
  VG.resetVideoGate({ path: 'direct' });
  assert.equal(C.path, 0);
  for (const [k, v] of Object.entries(C)) assert.equal(typeof v, 'number', `counter ${k} is a number`);
  for (const k of ['live', 'uploads', 'skippedNoFrame', 'skippedSeeking', 'stalls', 'fallbacks']) assert.ok(k in C, `the brief's counter ${k}`);
});

test('video gate: no new presented frame means no upload; a new one means exactly one, at most one a frame', () => {
  const { gate, uploads, frame } = rig();
  const v = new FakeVideo({ readyState: 2 });
  v.paused = false;
  const e = gate.attach(v, VG.reserveSlot());
  assert.ok(e.poster, 'the first decoded frame became the poster at once');
  assert.equal(e.shown, e.poster, 'the card wears the poster first');
  for (let i = 0; i < 45; i++) frame([e]);
  assert.equal(uploads.length, 0, 'half a second of playing with no presented frame: nothing uploaded');
  v.present();
  frame([e]);
  assert.equal(uploads.length, 1, 'a presented frame: one upload');
  assert.equal(uploads[0], e.live);
  assert.equal(e.shown, e.live, 'the card wears the live texture once a frame is really in it');
  e.tick(1 / 20, true);
  assert.equal(uploads.length, 1, 'a second tick in the same rendered frame uploads nothing');
  // three presented frames inside one rendered frame are still one upload
  for (let i = 0; i < 6; i++) frame([e]);   // let the interval pass
  v.present(); v.present(); v.present();
  frame([e]);
  e.tick(0, true);
  assert.equal(uploads.length, 2, 'one upload for three presentations in one frame');
  const before = C.skippedNoFrame;
  for (let i = 0; i < 30; i++) frame([e]);
  assert.equal(uploads.length, 2, 'no new frame, no upload');
  assert.ok(C.skippedNoFrame > before, 'the uploads the old cadence would have made are counted as skipped');
  assert.equal(C.uploads, 2);
});

test('video gate: never while seeking, never below HAVE_CURRENT_DATA, never in a loop\'s last moments', () => {
  const { gate, uploads, frame } = rig();
  const v = new FakeVideo({ readyState: 2 });
  v.paused = false;
  const e = gate.attach(v, VG.reserveSlot());
  for (let i = 0; i < 6; i++) frame([e]);
  v.present(); v.seeking = true;
  frame([e]);
  assert.equal(uploads.length, 0, 'seeking: no upload');
  assert.equal(C.skippedSeeking, 1);
  v.seeking = false;
  // a seek that starts after the frame was presented drops it: the next upload waits for a post-seek frame
  v.present(); v.fire('seeking');
  for (let i = 0; i < 6; i++) frame([e]);
  assert.equal(uploads.length, 0, 'a frame from before the seek is never uploaded');
  v.present(); v.readyState = 1;
  frame([e]);
  assert.equal(uploads.length, 0, 'below HAVE_CURRENT_DATA: no upload');
  assert.equal(C.skippedNotReady, 1);
  v.readyState = 2;
  for (let i = 0; i < 6; i++) frame([e]);
  v.currentTime = v.duration - VB.endGuardS / 2;
  v.present();
  frame([e]);
  assert.equal(uploads.length, 0, 'in the last moments before the wrap: no upload');
  assert.equal(C.skippedWrap, 1);
  v.currentTime = 0.04;
  for (let i = 0; i < 6; i++) frame([e]);
  v.present();
  frame([e]);
  assert.equal(uploads.length, 1, 'the first frame after the wrap goes up');
});

test('video gate: a card wears its poster until a live frame is in, and again when its clip stalls', () => {
  const { gate, uploads, frame } = rig();
  const v = new FakeVideo({ readyState: 2 });
  const e = gate.attach(v, VG.reserveSlot());
  assert.equal(e.shown, e.poster);
  v.paused = false;
  for (let i = 0; i < 10; i++) frame([e]);
  v.present(); frame([e]);
  assert.equal(e.shown, e.live);
  // the decoder stops presenting while the clip is meant to play
  const n = Math.ceil(VB.stallMs / (1000 / 90)) + 3;
  for (let i = 0; i < n; i++) frame([e]);
  assert.equal(C.stalls, 1, 'one stall');
  assert.equal(C.fallbacks, 1, 'one fall back to the poster');
  assert.equal(e.shown, e.poster, 'the poster shows while it stalls');
  for (let i = 0; i < n; i++) frame([e]);
  assert.equal(C.stalls, 1, 'a long stall is counted once');
  v.present(); frame([e]);
  assert.equal(e.shown, e.live, 'the first new frame brings the clip back');
  assert.equal(uploads.length, 2);
  // a clip parked far away (paused on purpose) is no stall
  v.paused = true;
  for (let i = 0; i < n * 2; i++) frame([e], false);
  assert.equal(C.stalls, 1, 'paused is not stalled');
  // an element with no data yet has no poster, so its card stays hidden until it has one
  const w = new FakeVideo({ readyState: 0 });
  const f = gate.attach(w, VG.reserveSlot());
  assert.equal(f.shown, null);
  w.readyState = 2;
  frame([f], false);
  assert.equal(f.shown, f.poster, 'the poster is taken on the first safe tick');
});

test('video gate: when the frame callback stays silent the clip\'s clock stands in, and a wrap holds the upload', () => {
  const { gate, uploads, frame } = rig();
  const v = new FakeVideo({ rvfc: false, readyState: 2 });
  v.paused = false;
  const e = gate.attach(v, VG.reserveSlot());
  for (let i = 0; i < 20; i++) { v.currentTime = (v._ct + 1 / 90) % 3; frame([e]); }
  assert.ok(uploads.length >= 2 && uploads.length <= 5, `uploads follow the interval (${uploads.length} in 20 frames at 1/20 s)`);
  assert.ok(C.polledFrames > 0);
  // the clock wraps: the next two ticks upload nothing
  for (let i = 0; i < 6; i++) frame([e]);
  const k = uploads.length;
  v.currentTime = 0.01; frame([e]);
  v.currentTime = 0.02; frame([e]);
  assert.equal(uploads.length, k, 'no upload on the wrap itself or the tick after');
  // an element WITH the callback that never fires inside the session falls back after rvfcSilentMs
  const w = new FakeVideo({ rvfc: true, readyState: 2 });
  w.paused = false;
  const f = gate.attach(w, VG.reserveSlot());
  const silent = Math.ceil(VB.rvfcSilentMs / (1000 / 90)) + 10;
  const before = C.polledFrames;
  for (let i = 0; i < silent; i++) { w.currentTime = (w._ct + 1 / 90) % 3; frame([f]); }
  assert.ok(C.polledFrames > before, 'a silent callback hands over to the clock');
  assert.ok(f.confirmed, 'and the card gets its live frames');
});

test('video gate: an element is never handed to a second card, and is unloaded only the frame after its card let go', () => {
  const { gate, frame } = rig();
  const v = new FakeVideo({ readyState: 2 });
  v.src = '/clip';
  const e = gate.attach(v, VG.reserveSlot());
  assert.equal(C.live, 1);
  assert.equal(gate.attach(v, VG.reserveSlot()), null, 'a live element is refused to a second card');
  assert.equal(C.handoverRefused, 1);
  assert.equal(C.live, 1, 'the refused slot went back');
  v.present(); v.paused = false; frame([e]);
  let disposed = 0;
  e.live.addEventListener('dispose', () => disposed++);
  e.poster.addEventListener('dispose', () => disposed++);
  e.retire();
  assert.equal(v.paused, true, 'paused at once');
  assert.equal(v.src, '/clip', 'but still loaded while its card may draw this frame');
  assert.equal(C.live, 1);
  assert.equal(e.tick(0, true), false, 'a retired entry never uploads again');
  frame([]);
  assert.equal(v.src, '', 'unloaded on the next frame');
  assert.equal(disposed, 2, 'both textures freed');
  assert.equal(C.live, 0, 'its decoder slot given back');
  // and after that the element could be attached again (not that the game does)
  const again = gate.attach(v, VG.reserveSlot());
  assert.ok(again, 'a finished element is free again');
});

test('video gate: the page holds one decoder budget; a clip the game asks for outright always gets one', () => {
  rig('rvfc', 3);
  const a = VG.reserveSlot(), b = VG.reserveSlot(), c = VG.reserveSlot();
  assert.ok(a && b && c);
  assert.equal(VG.canReserve(), false);
  assert.equal(VG.reserveSlot(), null, 'the fourth is refused');
  assert.equal(C.capRefused, 1);
  const forced = VG.reserveSlot(true);
  assert.ok(forced, 'forced');
  assert.equal(C.live, 4); assert.equal(C.peakLive, 4);
  a.free(); a.free();
  assert.equal(C.live, 3, 'free is once only');
  forced.free();
  assert.equal(VG.canReserve(), true);
  assert.equal(VB.maxDecoders, 3, 'the headset budget');
  // the direct path is the old behaviour: no cap
  rig('direct', 1);
  for (let i = 0; i < 6; i++) assert.ok(VG.reserveSlot(), 'direct never refuses');
  assert.equal(C.capRefused, 0);
});

test('video gate: vtex=canvas copies each gated frame through a small canvas, vtex=direct only counts the old flags', () => {
  const { gate, uploads, frame } = rig('canvas');
  const v = new FakeVideo({ readyState: 2 });
  v.videoWidth = 1920; v.videoHeight = 1080; v.paused = false;
  const e = gate.attach(v, VG.reserveSlot());
  draws.length = 0;
  for (let i = 0; i < 6; i++) frame([e]);
  v.present(); frame([e]);
  assert.equal(uploads.length, 1);
  assert.ok(e.live.isCanvasTexture, 'the live texture is a canvas');
  assert.ok(Math.max(e.live.image.width, e.live.image.height) <= VB.canvasMaxDim, 'and small');
  assert.ok(draws.some((d) => d.canvas === e.live.image && d.src === v), 'the frame was drawn into it before the upload');
  assert.ok(e.live.isVideoTexture && e.poster.isVideoTexture, 'poster and live share the video decode, so the shader stays the same');
  // direct: the old timer flags are counted with the hazards they ran into
  const d = rig('direct');
  assert.equal(d.gate.gated, false);
  const w = new FakeVideo({ readyState: 2 });
  w.seeking = true;
  d.gate.noteDirect(w);
  w.seeking = false; w.readyState = 1;
  d.gate.noteDirect(w);
  assert.equal(C.uploads, 2);
  assert.equal(C.riskySeeking, 1);
  assert.equal(C.riskyNotReady, 1);
  assert.equal(C.riskyNoFrame, 1, 'the second flag came with no presented frame since the first');
});

// ---- the spawner, end to end ----

function seeded(fn) {
  let seed = 777;
  const real = Math.random;
  Math.random = () => { seed = (seed * 1103515245 + 12345) % 2147483648; return seed / 2147483648; };
  try { return fn(); } finally { Math.random = real; }
}
const tick = () => new Promise((r) => setTimeout(r, 3));
function fakeMedia(n = 12) {
  const take = (kind, i) => ({ kind, name: `${kind}-${i}.${kind === 'image' ? 'webp' : 'mp4'}`, acquire: async () => ({ url: `/x/${kind}${i}`, release() {} }) });
  let si = 0, li = 0, ci = 0;
  return {
    hasUserMedia: () => true,
    stats: () => ({ images: n, videos: n, skipped: 0 }),
    draw: () => take('image', si++ % n),
    drawKind: (k) => (k === 'image' ? take('image', si++ % n) : take('video', ci++ % n)),
    drawLoop: () => ({ ...take('loop', li++ % n), kind: 'loop' }),
    loopCount: () => n,
  };
}
async function fall({ xrLink = false, videoLink = false, v = 20, seconds = 40, media = fakeMedia(), onFrame = null }) {
  const scene = new THREE.Scene();
  const camera = new THREE.PerspectiveCamera(90, 1, 0.1, 400);
  const layout = seeded(() => buildLoopLayout());
  const sp = createSpawner({ scene, layout, media, renderer: null, camera, xrLink, videoLink });
  const dt = 1 / 30;
  let depth = 40;
  sp.reset(depth);
  const frames = Math.round(seconds / dt);
  for (let i = 0; i < frames; i++) {
    depth += v * dt;
    const f = layout.frameAtDepth(depth);
    camera.position.copy(f.pos);
    camera.lookAt(f.pos.clone().add(f.tangent));
    camera.updateMatrixWorld(true);
    seeded(() => sp.update(camera, depth, dt, i * dt, 1, 15 + i * dt));
    if (onFrame) onFrame({ i, scene, sp });
    if (i % 3 === 0) await tick();
  }
  return { sp, scene };
}
const isThreeVideoTexture = (t) => !!t && t instanceof THREE.VideoTexture;

test('video gate: off the headset tier the spawner never builds a gate, even when handed one', async () => {
  assert.equal(quality.Q.xr, false);
  VG.resetVideoGate({ path: 'rvfc' });
  let gated = 0;
  await fall({ videoLink: VG, seconds: 25, onFrame: ({ scene }) => scene.traverse((o) => { const r = o.userData && o.userData.rec; if (r && r.vgate) gated++; }) });
  assert.equal(gated, 0);
  assert.equal(C.live, 0);
});

// ---- from here on the headset tier is set ----

test('video gate: on the headset every clip and moving picture goes through the gate, within the decoder budget', async () => {
  quality.setQuality('xr');
  VG.resetVideoGate({ path: 'rvfc', maxDecoders: 3 });
  const xr = { presenting: true, on() { return () => {}; } };
  const moving = new Set();
  let checked = 0, liveShown = 0;
  await fall({ xrLink: { xr, createWallCardsXR: cards.createWallCardsXR }, videoLink: VG, v: 30, seconds: 80,
    onFrame: ({ scene }) => {
      assert.ok(C.live <= 3, `never more than three decoders (${C.live})`);
      scene.traverse((o) => {
        const r = o.userData && o.userData.rec;
        if (!r || o !== r.group || !(r.videoEl || r.loopEl)) return;
        moving.add(r);
        assert.ok(r.vgate, 'a moving card carries a gate');
        assert.ok(!isThreeVideoTexture(r.contentMat.map), 'never a three.js VideoTexture (its own frame callback would flag uploads)');
        if (!o.visible) return;
        checked++;
        const m = r.contentMat.map;
        assert.ok(m === r.vgate.poster || m === r.vgate.live || r.mirrorSaved, 'a shown card wears its poster or its gated live texture');
        if (m === r.vgate.live) { liveShown++; assert.ok(r.vgate.confirmed, 'live only once a frame is really in'); }
      });
    } });
  assert.ok(moving.size >= 2, `moving pictures came (${moving.size})`);
  assert.ok(checked > 50 && liveShown > 0, `shown moving cards were checked (${checked}, ${liveShown} live)`);
  assert.ok(C.uploads > 0 && C.posters >= moving.size - 1, `uploads ${C.uploads}, posters ${C.posters}`);
  assert.ok(C.retired > 0, 'cards that passed gave their clips back');
  assert.ok(C.peakLive <= 3);
  assert.equal(C.handoverRefused, 0, 'every prefetched clip reached its card with its own gate');
});

test('video gate: vtex=direct on the headset is the old path (three.js VideoTexture, timer flags), counted', async () => {
  quality.setQuality('xr');
  VG.resetVideoGate({ path: 'direct' });
  const xr = { presenting: true, on() { return () => {}; } };
  let old = 0, gated = 0;
  await fall({ xrLink: { xr, createWallCardsXR: cards.createWallCardsXR }, videoLink: VG, v: 30, seconds: 60,
    onFrame: ({ scene }) => scene.traverse((o) => {
      const r = o.userData && o.userData.rec;
      if (!r || o !== r.group || !(r.videoEl || r.loopEl)) return;
      if (r.vgate) gated++;
      if (isThreeVideoTexture(r.vtex || r.loopTex)) old++;
    }) });
  assert.equal(gated, 0, 'no gate on the direct path');
  assert.ok(old > 0, 'the old VideoTexture cards');
  assert.ok(C.uploads > 0, `the old timer flags were counted (${C.uploads})`);
});

test('video gate: the module reaches the page only by dynamic import on the headset tier, never in the app', () => {
  const sp = read('engine/spawner.js'), wp = read('engine/wallPosters.js');
  assert.ok(!/^import .*xr\/video/m.test(sp) && !/^import .*xr\/video/m.test(wp), 'no static import');
  assert.equal((sp.match(/import\('\.\/xr\/video\/videoGate\.js'\)/g) || []).length, 1);
  assert.ok(/else if \(videoLink == null && !isHosted && XC\) \{\s*\n\s*import\('\.\/xr\/video\/videoGate\.js'\)/.test(sp), 'behind isHosted and the headset tier');
  assert.ok(/if \(XP\) import\('\.\/xr\/video\/videoGate\.js'\)/.test(wp), 'the posters only on the headset tier (XP is null in the app)');
  assert.ok(/const XP = Q\.xr \? XR_BUDGET\.posters : null;/.test(wp));
  // nothing else in the page imports it
  const walk = (dir) => fs.readdirSync(dir, { withFileTypes: true }).flatMap((d) => (d.isDirectory()
    ? (['vendor', 'tests', 'node_modules'].includes(d.name) ? [] : walk(path.join(dir, d.name)))
    : d.name.endsWith('.js') ? [path.join(dir, d.name)] : []));
  const users = walk(path.join(here, '..')).filter((f) => fs.readFileSync(f, 'utf8').includes("/videoGate.js'") && !f.endsWith('videoGate.js'));
  assert.deepEqual(users.map((f) => path.basename(f)).sort(), ['spawner.js', 'wallPosters.js']);
  // and the module itself writes no address anywhere: its only window write is the numbers object
  const g = read('engine/xr/video/videoGate.js');
  assert.equal((g.match(/window\./g) || []).length, 2, 'reads __dtrhVR and sets its video member, nothing else');
});
