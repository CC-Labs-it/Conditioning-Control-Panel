import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';
import { stepOf, createFrameMeter, instrumentGl, uploadTexels, FRAMES } from '../core/frames.js';
import { createUploadQueue, texelsOf, UPLOAD } from '../feed/uploads.js';
import { createDealer } from '../feed/dealer.js';
import { createFlipbooks } from '../feed/flipbook.js';
import { restOrder, REST_ORDER, HERO_ORDER } from '../shell/tiles.js';
import { DENSITY_CHOICES } from '../shell/layout.js';

const threeUrl = pathToFileURL(path.join(path.dirname(fileURLToPath(import.meta.url)), '..', '..', 'dtrh', 'vendor', 'three', 'three.module.min.js')).href;
registerHooks({ resolve(spec, ctx, next) { return spec === 'three' ? next(threeUrl, ctx) : next(spec, ctx); } });

/* Wave 6, lane FRAMES: the tearing when things move. The emulator cannot show tearing; these pin what the code does:
 * the dome steps by the display's clock, the effects animate on the kit's frame clock, new pictures reach the GPU a
 * few a frame and before render, the resting tiles always draw under the near steam and the watched tile, and the
 * frame meter behind window.__dome.frames() counts what it says. */

const here = path.dirname(fileURLToPath(import.meta.url));
const read = (rel) => fs.readFileSync(path.join(here, '..', rel), 'utf8');
const code = (s) => s.replace(/\/\*[\s\S]*?\*\//g, '').replace(/\/\/[^\n]*/g, '');

// ---- 1. the display's clock --------------------------------------------------------------------------------------
test('stepOf: while presenting the step is the XR frame times\' difference, however late the callback ran', async () => {
  const S = await import('../../dtrh/engine/xr/session.js');
  let wall = 5000;
  const clock = S.createFrameClock({ wall: () => wall });
  const core = { frameDelta: (t, w) => clock.tick(t, w, true) };
  const period = 1000 / 72;
  const jitter = [0.002, 0.009, 0.001, 0.012, 0.004, 0.0, 0.011];   // seconds late the callback started
  const steps = [];
  let lastWall = 0;
  for (let k = 0; k < jitter.length; k++) {
    const xrTime = 100000 + k * period;                   // the display's own times, steady
    const callAt = k * (period / 1000) + jitter[k];        // when the callback really ran (wall seconds)
    const wallDt = k === 0 ? 1 / 72 : callAt - lastWall;
    lastWall = callAt;
    wall = 5000 + callAt * 1000;
    steps.push(stepOf(core, xrTime, wallDt, true));
  }
  assert.ok(Math.abs(steps[0] - 1 / 72) < 1e-9, 'the first frame of a session has no last XR time: the wall step');
  for (let k = 1; k < steps.length; k++) assert.ok(Math.abs(steps[k] - 1 / 72) < 1e-9, `frame ${k} steps exactly one display period, not the wall's ${steps[k]}`);
  // and the kit's xr.now() runs on the same clock (live once frameDelta has been called)
  const t0 = clock.now();
  clock.tick(100000 + 7 * period, 0.02, true);
  assert.ok(Math.abs(clock.now() - t0 - period) < 1e-6, 'now() moved by one display period');
});

test('stepOf: the wall step off a session, without a core, or when the core answers nonsense', () => {
  assert.equal(stepOf(null, 10, 0.02, true), 0.02);
  assert.equal(stepOf({ frameDelta: () => 0.5 }, 10, 0.02, false), 0.02, 'the flat page: the wall');
  assert.equal(stepOf({ frameDelta: () => NaN }, 10, 0.02, true), 0.02);
  assert.equal(stepOf({ frameDelta: () => -1 }, 10, 0.02, true), 0.02);
  assert.equal(stepOf({ frameDelta: () => 0.0139 }, 10, 0.02, true), 0.0139);
  assert.equal(stepOf(null, 10, -3, false), 0, 'never a negative step');
});

test('boot steps the loop by stepOf, hands the same delta to the kit, and books every frame in the meter', () => {
  const c = code(read('core/boot.js'));
  assert.ok(/const rawDt = stepOf\(core, time, clock\.getDelta\(\), presenting\)/.test(c), 'the loop\'s delta is the display\'s');
  assert.ok(/core\.beginFrame\(time, rawDt\)/.test(c), 'the kit\'s fade and sticks step by it too');
  assert.ok(/Math\.min\(rawDt, 0\.05\)/.test(c), 'the clamp stays 0.05 s');
  assert.equal((c.match(/clock\.getDelta\(\)/g) || []).length, 1, 'the wall clock is read once, only as the fallback');
  assert.ok(/meter\.begin\(time, presenting\)/.test(c) && /meter\.end\(\)/.test(c), 'every frame is timed');
  assert.ok(c.indexOf('meter.end()') > c.indexOf('renderer.render(scene, cam)'), 'after render');
});

test('the air\'s effects animate on the kit\'s frame clock (xr.now), unless a caller hands its own', () => {
  const c = code(read('air/index.js'));
  assert.ok(/const frameNow = typeof xr\.now === 'function' \? \(\) => xr\.now\(\) : nowMs/.test(c));
  assert.ok(/flashYield: visibleBubbleOnRay, now: frameNow, \.\.\.\(effectsOptions \|\| \{\}\)/.test(c), 'before the options spread, so a bench clock still wins');
});

// ---- 2. the frame meter ----------------------------------------------------------------------------------------------
function runFrames(meter, clk, periods, extras = {}) {
  let t = 0;
  for (let k = 0; k < periods.length; k++) {
    t += periods[k];
    clk.t += periods[k];
    meter.begin(t, true);
    const e = extras[k];
    if (e) { for (const px of e.up || []) meter.upload(px); for (let m = 0; m < (e.mips || 0); m++) meter.mipmap(); for (let m = 0; m < (e.comp || 0); m++) meter.compile(); }
    clk.t += e && e.cpu ? e.cpu : 4;
    meter.end();
    clk.t -= e && e.cpu ? e.cpu : 4;
  }
}

test('the frame meter: lateness against 1.5 periods of the rate, percentiles, the worst frame and what it carried', () => {
  const clk = { t: 0 };
  const meter = createFrameMeter({ now: () => clk.t });
  const p = 1000 / 72;
  const periods = [];
  for (let k = 0; k < 100; k++) periods.push(p);
  periods[40] = 2 * p;   // one repeated frame
  periods[70] = 3 * p;   // and one worse
  runFrames(meter, clk, periods, { 40: { up: [500000, 100000], mips: 1 }, 70: { up: [800000], comp: 2, cpu: 25 } });
  const r = meter.read({ hz: 72 });
  assert.equal(r.frames.window, 100);
  assert.equal(r.frames.total, 100);
  assert.equal(r.hz, 72);
  assert.equal(r.lateMs, 20.8);
  assert.equal(r.late, 2);
  assert.equal(r.lateShare, 0.02);
  assert.equal(r.periodMs.p50, 13.9);
  assert.equal(r.periodMs.worst, 41.7);
  assert.equal(r.cpuMs.worst, 25);
  assert.equal(r.uploads.n, 3);
  assert.equal(r.uploads.mpx, 1.4);
  assert.equal(r.uploads.mips, 1);
  assert.equal(r.uploads.worstN, 2);
  assert.equal(r.uploads.worstMpx, 0.8);
  assert.equal(r.compiles, 2);
  assert.deepEqual({ ...r.worst, agoS: undefined }, { periodMs: 41.7, cpuMs: 25, uploads: 1, mpx: 0.8, compiles: 2, agoS: undefined });
  // timed against 90 the same frames are not late either (none sits between 16.7 ms and 20.8 ms)
  assert.equal(meter.read({ hz: 90 }).late, 2);
});

test('the frame meter keeps only the last ten seconds, and a reset does not time the gap', () => {
  const clk = { t: 0 };
  const meter = createFrameMeter({ now: () => clk.t });
  const p = 1000 / 72;
  runFrames(meter, clk, new Array(72 * 15).fill(p), { 10: { up: [1000] } });   // 15 s of frames, an upload early on
  const r = meter.read({ hz: 72 });
  assert.ok(r.frames.window >= 72 * FRAMES.windowS - 2 && r.frames.window <= 72 * FRAMES.windowS + 1, `about ten seconds: ${r.frames.window}`);
  assert.equal(r.uploads.n, 0, 'the early upload left the window');
  assert.equal(r.totals.uploads, 1, 'but stays in the totals');
  meter.reset();
  clk.t += 5000;   // the session ended and started again five seconds later
  meter.begin(999999, true); clk.t += 3; meter.end();
  assert.equal(meter.read({ hz: 72 }).periodMs.worst, 13.9, 'the frame after a reset times nothing');
});

test('uploadTexels reads both shapes of each upload call', () => {
  assert.equal(uploadTexels('texImage2D', [0, 0, 0, 640, 480, 0, 0, 0, null]), 307200);
  assert.equal(uploadTexels('texImage2D', [0, 0, 0, 0, 0, { videoWidth: 1080, videoHeight: 1920 }]), 2073600);
  assert.equal(uploadTexels('texSubImage2D', [0, 0, 0, 0, 0, 0, { width: 768, height: 512 }]), 393216);
  assert.equal(uploadTexels('texSubImage2D', [0, 0, 0, 0, 256, 128, 0, 0, null]), 32768);
  assert.equal(uploadTexels('texSubImage3D', [0, 0, 0, 0, 3, 256, 256, 1, 0, 0, null]), 65536);
  assert.equal(uploadTexels('texImage3D', [0, 0, 0, 256, 256, 8, 0, 0, 0, null]), 524288);
});

test('instrumentGl books level-0 uploads, mipmaps and links, runs the real call on the context, and comes off again', () => {
  const calls = [];
  const gl = {
    texImage2D(...a) { calls.push(['texImage2D', this, a.length]); return 7; },
    texSubImage2D(...a) { calls.push(['texSubImage2D', this, a.length]); },
    texSubImage3D() { calls.push(['texSubImage3D', this]); },
    texImage3D() {},
    generateMipmap() { calls.push(['mip', this]); },
    linkProgram() { calls.push(['link', this]); },
  };
  const origImage = gl.texImage2D;
  const clk = { t: 0 };
  const meter = createFrameMeter({ now: () => clk.t });
  const off = instrumentGl(gl, meter);
  assert.equal(typeof instrumentGl(gl, meter), 'function', 'a second wrap is refused (and harmless)');
  meter.begin(0, true);
  assert.equal(gl.texImage2D(0, 0, 0, 0, 0, { width: 100, height: 100 }), 7, 'the real call\'s answer');
  gl.texImage2D(0, 1, 0, 50, 50, 0, 0, 0, null);              // a mip level: part of the same upload, not booked
  gl.texSubImage2D(0, 0, 0, 0, 0, 0, { width: 10, height: 10 });
  gl.texSubImage3D(0, 0, 0, 0, 2, 64, 64, 1, 0, 0, null);
  gl.generateMipmap(0);
  gl.linkProgram({});
  clk.t += 1;
  meter.end();
  assert.ok(calls.every((c) => c[1] === gl), 'every real call ran with the context as this');
  const r = meter.read({ hz: 72 });
  assert.equal(r.uploads.n, 3);
  assert.equal(r.uploads.mpx, 0.014);
  assert.equal(r.uploads.mips, 1);
  assert.equal(r.compiles, 1);
  off();
  assert.equal(gl.texImage2D, origImage, 'restored');
  assert.equal(gl.__domeFrames, undefined);
});

// ---- 3. the upload queue ---------------------------------------------------------------------------------------------------
function fakeTex(w, h, mips = false) {
  const l = new Set();
  return { image: { width: w, height: h }, generateMipmaps: mips, version: 1, up: 0,
    addEventListener(ev, f) { if (ev === 'dispose') l.add(f); }, removeEventListener(ev, f) { l.delete(f); },
    dispose() { for (const f of [...l]) f(); }, listeners: l };
}
function queue(budget) {
  const order = [];
  const q = createUploadQueue({ upload: (t) => { t.up++; order.push(t); }, isUploaded: (t) => t.up > 0, budget });
  return { q, order };
}

test('ready: at once when the texture is in the GPU, else in the frame that uploads it', () => {
  const { q } = queue();
  const a = fakeTex(10, 10); a.up = 1;
  let ran = 0;
  assert.equal(q.ready(a, () => ran++), true);
  assert.equal(ran, 1);
  const b = fakeTex(512, 512, true);
  assert.equal(q.ready(b, () => { ran++; assert.equal(b.up, 1, 'uploaded before the caller shows it'); }), false);
  assert.equal(ran, 1, 'not yet');
  assert.equal(q.frame(), 1);
  assert.equal(ran, 2);
  assert.equal(b.listeners.size, 0, 'its dispose listener is gone');
});

test('the budget: the first upload of a frame always goes, then no more than the texels and the count allow', () => {
  const { q } = queue();
  const big = [fakeTex(768, 512, true), fakeTex(768, 512, true), fakeTex(768, 512, true)];   // 0.52 M texels each
  for (const t of big) q.ready(t, () => {});
  assert.equal(texelsOf(big[0]), 524288);
  assert.equal(q.frame(), 1, 'two of them would pass the budget');
  assert.equal(q.frame(), 1);
  assert.equal(q.frame(), 1);
  const small = [0, 1, 2, 3, 4].map(() => fakeTex(256, 256));
  for (const t of small) q.ready(t, () => {});
  assert.equal(q.frame(), UPLOAD.maxPerFrame, 'small ones go a few at a time');
  assert.equal(q.frame(), 2);
  const huge = fakeTex(2048, 2048);
  q.ready(huge, () => {});
  assert.equal(q.frame(), 1, 'one bigger than the budget still goes, alone');
  const st = q.stats();
  assert.equal(st.uploaded, 9);
  assert.equal(st.worstFrameN, 3);
  assert.equal(st.waiting, 0);
});

test('warm uploads wait behind every texture a tile is waiting for, and a ready() promotes a warm one', () => {
  const { q, order } = queue({ maxPerFrame: 1, texelsPerFrame: 1e9 });
  const w1 = fakeTex(64, 64), w2 = fakeTex(64, 64), u = fakeTex(64, 64);
  q.warm(w1); q.warm(w2);
  q.ready(u, () => {});
  q.frame();
  assert.equal(order[0], u, 'the waited-for one first');
  let ran = false;
  q.ready(w2, () => { ran = true; });
  q.frame();
  assert.equal(order[1], w2, 'promoted ahead of the other warm one');
  assert.ok(ran);
  q.frame();
  assert.equal(order[2], w1);
  assert.equal(q.stats().warmed, 1);
});

test('a texture disposed while it waits is never uploaded (no leaked GPU texture), and whoever waited still runs', () => {
  const { q, order } = queue();
  const t = fakeTex(128, 128);
  let ran = 0;
  q.warm(t);
  const t2 = fakeTex(128, 128);
  q.ready(t2, () => ran++);
  t.dispose(); t2.dispose();
  q.frame();
  assert.equal(order.length, 0);
  assert.equal(ran, 1);
  assert.equal(q.stats().dropped, 2);
});

test('the dealer shows a dealt picture only in the frame that uploads it, and warms the next page ahead', async () => {
  const shows = [];
  const q = createUploadQueue({ upload: (t) => { t.up++; }, isUploaded: (t) => t.up > 0 });
  const media = {
    uploads: q,
    frame() { q.frame(); },
    hold() {}, drop() {}, pauseSoft() {},
    loadStill: async () => { const tex = fakeTex(512, 384, true); return { tex, aspect: 4 / 3, maxDim: 512, dispose() { tex.dispose(); } }; },
    stats: {},
  };
  const tiles = {
    tiles: [{ cur: { az: 0, el: 0 } }, { cur: { az: 1, el: 0 } }],
    show: (i, tex) => shows.push({ i, up: tex.up }), current: () => null, fading: () => false, replaceCurrent() {}, patchOf: () => null,
  };
  const cut = (id) => ({ asset: { id, domeKind: 'still', item: { id } }, surfaceKey: 's:' + id });
  let page = 0;
  const dfeed = { turn: () => [cut('n' + (++page)), cut('m' + page)], swap: () => null, peek: () => null };
  let t = 0;
  const dealer = createDealer({ media, dfeed, shell: null, dome: null, now: () => t });
  dealer.bind(tiles);
  dealer.dealPage([cut('a'), cut('b')], 0, 0, { wave: false });
  for (let k = 0; k < 5; k++) await new Promise((r) => setTimeout(r, 0));
  assert.equal(shows.length, 0, 'loaded, but not shown before its frame');
  media.frame();
  assert.equal(shows.length, 2, 'both small enough for one frame');
  assert.ok(shows.every((s) => s.up === 1), 'each texture was in the GPU when its tile took it');
  // the next page is prepared ahead (prefetchNext) and its textures uploaded on frames with room
  t = 100;
  dealer.frame(1 / 72, 0);
  for (let k = 0; k < 5; k++) await new Promise((r) => setTimeout(r, 0));
  assert.equal(q.stats().warm, 2, 'the next page waits to be warmed');
  media.frame();
  assert.equal(q.stats().warmed, 2);
  dealer.dispose();
});

test('a finished flipbook atlas goes up through the queue, alone in its frame when it is big', async () => {
  const q = createUploadQueue({ upload: (t) => { t.up = (t.up || 0) + 1; }, isUploaded: (t) => (t.up || 0) > 0 });
  let doneBook = null, nowUp = 0;
  const THREE = { SRGBColorSpace: 'srgb', LinearFilter: 1006,
    CanvasTexture: class { constructor(c) { this.image = c; this.version = 1; } addEventListener() {} removeEventListener() {} dispose() {} } };
  const canvas = { width: 800, height: 800 };
  const media = { uploads: q, gate: { reserve: () => ({ free() {} }) }, uploadNow: () => { nowUp++; return true; },
    makeVideo: () => ({ addEventListener() {} }), unload() {} };
  const books = createFlipbooks({ THREE, media, now: () => 0 });
  // a job reaches its end holding all its frames (start() hands back the job; its capture state is filled in here)
  const j = books.start({ item: { url: 'x' }, onDone: (b) => { doneBook = b; } });
  assert.ok(j);
  Object.assign(j, { k: 16, canvas, plan: { step: 0.2, frames: 16 }, dims: { bytes: 800 * 800 * 4, cw: 200, ch: 200, cols: 4, rows: 4 }, aspect: 1, win: null });
  books.yieldPartial();
  assert.equal(books.busy, false, 'the capture slot is free at once');
  assert.equal(doneBook, null, 'not handed over before its upload');
  q.frame();
  assert.ok(doneBook, 'handed over in the frame that uploaded it');
  assert.equal(nowUp, 0, 'and not uploaded a second time');
  assert.equal(canvas.width, 1, 'its CPU copy emptied once it is in the GPU');
  assert.deepEqual(doneBook.look.book.slice(0, 3), [4, 4, 16]);
});

// ---- 4. no program compiled as the first tile comes forward ------------------------------------------------------------
test('nothing compiles when it first shows: the depth copy at mount and each rebuild, the whole scene at each session start', async () => {
  const THREE = await import('three');
  const { createTileSet } = await import('../shell/tiles.js');
  const { ROOM } = await import('../core/state.js');
  const shared = { uTime: { value: 0 }, uMelt: { value: 1 }, uCentre: { value: new THREE.Vector3() }, uAccent: { value: new THREE.Color() },
    uFilmTint: { value: new THREE.Color() }, uDrift: { value: 1 }, drift: 'slow', uFogHaze: { value: 0 }, uFogA: { value: new THREE.Color() },
    uFogB: { value: new THREE.Color() }, fogOverlap: 0 };
  const parent = new THREE.Group();
  const set = createTileSet({ THREE, parent, room: ROOM, density: '56', shared });
  const compiled = [];
  const renderer = { compile: (obj, cam, scene) => { compiled.push({ name: obj.name, visible: obj.visible, cam: !!cam, scene: !!scene }); } };
  assert.equal(set.warm(renderer, new THREE.PerspectiveCamera(), parent), true);
  assert.deepEqual(compiled, [{ name: 'tile-depth', visible: false, cam: true, scene: true }], 'the hidden depth copy, left hidden');
  assert.equal(set.warm(null, null, null), false, 'no renderer: nothing, no throw');
  assert.equal(set.warm({ compile() { throw new Error('lost context'); } }, new THREE.PerspectiveCamera(), parent), false);
  set.dispose();
  const c = code(read('main.js'));
  assert.ok(/warmTiles\(tileSet\);\s*wire\(tileSet\)/.test(c), 'a rebuilt set is warmed before it is dealt');
  assert.ok(/warmTiles\(shell\.tiles\);/.test(c), 'at mount');
  assert.ok(/const warmScene = \(\) => \{ try \{ renderer\.compile\(scene, b\.activeCamera\(\)\);/.test(c), 'the whole scene, hidden things included');
  assert.ok(/xr\.on\('start', warmScene\)/.test(c), 'at each session start');
  assert.ok(c.indexOf("xr.on('start', warmScene)") > c.indexOf('m.mount({'), 'after every lane added its own start listener');
});

// ---- 5. draw order -------------------------------------------------------------------------------------------------------------
test('resting tiles draw far to near, always under the near steam (-45), the depth copy (-41) and the watched tile', () => {
  for (const d of DENSITY_CHOICES) {
    const n = Number(d);
    let last = -Infinity;
    for (let k = 0; k < n; k++) {
      const o = restOrder(k, n);
      assert.ok(o > last, `density ${d}: strictly far to near`);
      assert.ok(o >= REST_ORDER.from && o <= REST_ORDER.to, `density ${d}: inside the band`);
      assert.ok(o < -45, `density ${d}: under the near steam`);
      last = o;
    }
  }
  assert.ok(HERO_ORDER > -45 && HERO_ORDER > -41, 'the watched tile over the near steam and after its depth copy');
  assert.equal(restOrder(0, 1), REST_ORDER.from);
  const c = code(read('shell/tiles.js'));
  assert.ok(!/-100 \+ rank/.test(c), 'no order outside the band any more');
});
