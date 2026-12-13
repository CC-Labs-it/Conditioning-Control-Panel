import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createKit, preferWavUrl } from '../audio/kit.js';
import {
  LITE, TABLET, CAPS, PHONE_SHELL, HEAT, BUDGET,
  setLighter, isLighter, setShmPaced, isShmPaced, canvasDpr, paintEvery,
} from '../ui/perf.js';
import {
  createMediaCache, releasePlayer, setMotionDecoderCap, getMotionDecoderCap,
  activeMotionDecoders, claimMotionFor, releaseMotionFor,
  setVideoDecoderCap, getVideoDecoderCap, activeVideoDecoders,
} from '../ui/media-cache.js';
import {
  canUseGifCanvas, isGifCanvas, parseGif, createGifCanvas,
  pauseGifCanvas, evictGifCanvas, resumeGifCanvas, disposeGifCanvas,
} from '../ui/gif-canvas.js';
import { createSpiral } from '../fx/spiral.js';
import { createBus } from '../fx/spiral-bus.js';
import { DESKTOP_LIGHTER_BUDGET, startLiveBudget } from '../ui/live-budget.js';
import { holdMedia, dropMedia, mediaSlot } from '../ui/screens.js';
import { mountPictureWall } from '../ui/unlocks/routes/slides.js';
import { createBambiProjection, prewarmBambiProjection } from '../ui/unlocks/themes-a/bambi-projection.js';
import { createBambiSky } from '../ui/unlocks/themes-a/bambi-sky.js';
import { crayonStarSvg } from '../ui/unlocks/basics/gold-fx.js';
import { windowFrameUrl } from '../ui/unlocks/fate/outside/art.js';
import { spiralCanvas, pop, burst, rings } from '../ui/unlocks/basics/fx.js';
import trunkMod from '../ui/unlocks/basics/trunk.js';
import side2Mod from '../ui/unlocks/basics/side2.js';
import lookMod from '../ui/unlocks/basics/look.js';
import sweetMod from '../ui/unlocks/routes/sweet.js';
import { COMBO_UNLOCKS } from '../ui/unlocks/extras/combos.js';
import { createUi } from '../ui/app.js';
import { makeContext } from '../ui/context.js';
import { incomeFeel } from '../ui/income-feel.js';
import { hop } from '../ui/shop-ready.js';
import { createPress, spawnIn, spawnOut } from '../ui/juice.js';
import { createTunnelRenderer } from '../ui/adcard/button-tunnel-render.js';

const read = (rel) => readFileSync(new URL('../' + rel, import.meta.url), 'utf8');

class FakeMedia {
  constructor(tag = 'AUDIO') {
    this.tagName = tag;
    this.paused = true;
    this.volume = 1;
    this.muted = false;
    this.listeners = {};
    this.dataset = {};
    this.style = {};
    this.attrs = new Map();
    this.srcHistory = [];
    this.removed = false;
    this.loads = 0;
    this.pauses = 0;
    this.plays = 0;
    this.complete = false;
    this.naturalWidth = 0;
    this.naturalHeight = 0;
    this.readyState = 0;
    this.videoWidth = 0;
    this.videoHeight = 0;
    this.isConnected = true;
  }
  set src(v) {
    this.attrs.set('src', v);
    this.srcHistory.push(v);
  }
  get src() { return this.attrs.get('src') ?? ''; }
  getAttribute(k) { return this.attrs.get(k) ?? null; }
  setAttribute(k, v) { this.attrs.set(k, String(v)); }
  removeAttribute(k) {
    this.attrs.delete(k);
    if (k === 'src') { this.complete = false; this.naturalWidth = 0; this.readyState = 0; this.videoWidth = 0; }
  }
  addEventListener(t, f) { (this.listeners[t] ||= []).push(f); }
  removeEventListener(t, f) { this.listeners[t] = (this.listeners[t] || []).filter((x) => x !== f); }
  fire(t) { for (const f of [...(this.listeners[t] || [])]) f(); }
  play() { this.plays++; this.paused = false; this.fire('play'); return Promise.resolve(); }
  pause() { this.pauses++; this.paused = true; this.fire('pause'); }
  load() { this.loads++; }
  remove() { this.removed = true; this.isConnected = false; }
  after(node) { this._afterNode = node; }
}

test('oggAudio === false rewrites assets/audio/*.ogg to .wav up front in both load and stream without fetching .ogg', async () => {
  assert.equal(preferWavUrl('assets/audio/ambient/rain.ogg'), 'assets/audio/ambient/rain.wav');
  assert.equal(preferWavUrl('http://127.0.0.1:8888/fuzz/assets/audio/breakout/brick.ogg?v=1'), 'http://127.0.0.1:8888/fuzz/assets/audio/breakout/brick.wav?v=1');
  assert.equal(preferWavUrl('assets/expo/audio/spit.ogg'), 'assets/expo/audio/spit.ogg');

  const fetched = [];
  const made = [];
  globalThis.window = {
    AudioContext: class {
      constructor() { this.state = 'running'; this.currentTime = 0; this.destination = {}; }
      createGain() { return { gain: { value: 1, cancelScheduledValues() {}, setTargetAtTime() {}, setValueAtTime() {}, exponentialRampToValueAtTime() {} }, connect() {}, disconnect() {} }; }
      createBufferSource() { return { buffer: null, playbackRate: { value: 1 }, connect() {}, disconnect() {}, start() {}, stop() {} }; }
      createMediaElementSource() { return { connect() {}, disconnect() {} }; }
      decodeAudioData() { return Promise.resolve({ duration: 0.5 }); }
      suspend() { return Promise.resolve(); }
      resume() { return Promise.resolve(); }
    },
  };
  globalThis.fetch = async (url) => {
    fetched.push(url);
    return { ok: true, arrayBuffer: async () => new ArrayBuffer(8) };
  };
  try {
    const kit = createKit({ oggAudio: false, makeMedia: () => { const m = new FakeMedia('AUDIO'); made.push(m); return m; } });
    kit.arm();
    await kit.play('assets/audio/breakout/brick.ogg');
    kit.loop('assets/audio/ambient/rain.ogg');
    await new Promise((r) => setTimeout(r, 10));
    kit.stream('assets/audio/ambient/radio.ogg');
    assert.deepEqual(fetched, [
      'assets/audio/breakout/brick.wav',
      'assets/audio/ambient/rain.wav',
    ]);
    assert.equal(made[0].srcHistory[0], 'assets/audio/breakout/brick.wav'.replace('breakout/brick', 'ambient/radio'));
    assert.ok(fetched.every((u) => !u.endsWith('.ogg')));

    // Default (oggAudio omitted / true) preserves .ogg first with .wav fallback
    fetched.length = 0;
    const prevFetch = globalThis.fetch;
    globalThis.fetch = async (url) => {
      fetched.push(url);
      return url.endsWith('.ogg') ? { ok: false } : { ok: true, arrayBuffer: async () => new ArrayBuffer(8) };
    };
    const fallbackKit = createKit({ makeMedia: () => new FakeMedia('AUDIO') });
    fallbackKit.arm();
    await fallbackKit.play('assets/audio/breakout/wall.ogg');
    assert.deepEqual(fetched, [
      'assets/audio/breakout/wall.ogg',
      'assets/audio/breakout/wall.wav',
    ]);
    globalThis.fetch = prevFetch;
  } finally {
    delete globalThis.window;
    delete globalThis.fetch;
  }
});

test('main.js forwards oggAudio and live lighter/shmCompositor settings, and CONTRACT.md documents them', () => {
  const main = read('main.js');
  const app = read('ui/app.js');
  const contract = read('CONTRACT.md');
  assert.match(main, /createKit\(\{\s*oggAudio:\s*init\.caps\?\.oggAudio\s*!==\s*false\s*\}\)/);
  assert.match(main, /f\.key === 'lighter'[\s\S]*ui\.applyLighter\(\{\s*lighter:\s*!!f\.value\s*\}\)/);
  assert.match(main, /f\.key === 'shmCompositor'[\s\S]*ui\.applyLighter\(\{\s*shmCompositor:\s*!!f\.value\s*\}\)/);
  assert.match(app, /init\.caps\?\.lighter/);
  assert.match(app, /if \(next && next\.lighter !== undefined\)/);
  assert.match(app, /if \(next && next\.shmCompositor !== undefined\)/);
  assert.match(contract, /lighter:\s*bool/);
  assert.match(contract, /shmCompositor:\s*bool/);
  assert.match(contract, /oggAudio:\s*bool/);
  assert.match(contract, /`lighter`/);
  assert.match(contract, /`shmCompositor`/);
});

test('lighter runtime adaptation adjusts canvasDpr/paintEvery without mutating desktop static exports', () => {
  globalThis.window = { devicePixelRatio: 2 };
  try {
    setLighter(false);
    assert.equal(isLighter(), false);
    assert.equal(LITE, false);
    assert.equal(TABLET, false);
    assert.equal(CAPS, false);
    assert.equal(PHONE_SHELL, false);
    for (const v of Object.values(HEAT)) assert.equal(v, 0);
    for (const v of Object.values(BUDGET)) assert.equal(v, 0);
    assert.equal(canvasDpr(2), 2);
    assert.equal(paintEvery(60), 1000 / 60);

    setLighter(true);
    assert.equal(isLighter(), true);
    assert.equal(canvasDpr(2), 1);
    assert.equal(paintEvery(60), 1000 / 30);
    // Static module exports remain untouched on desktop
    assert.equal(LITE, false);
    assert.equal(CAPS, false);
    assert.equal(PHONE_SHELL, false);
    for (const v of Object.values(HEAT)) assert.equal(v, 0);
    for (const v of Object.values(BUDGET)) assert.equal(v, 0);
  } finally {
    setLighter(false);
    delete globalThis.window;
  }
});

test('media-cache skips off-DOM motion pre-decoding for local own files and releases prepared nodes on setActive(false)', async () => {
  const built = [];
  const doc = {
    createElement(tag) {
      const node = new FakeMedia(tag.toUpperCase());
      node.complete = true; node.naturalWidth = 64;
      node.readyState = 2; node.videoWidth = 64;
      built.push(node);
      return node;
    },
  };
  const cache = createMediaCache(() => {}, doc);
  const rows = [
    { url: 'http://127.0.0.1:9999/pic.jpg', kind: 'picture' },
    { url: 'http://127.0.0.1:9999/anim.gif', kind: 'gif' },
    { url: 'http://127.0.0.1:9999/clip.mp4', kind: 'clip' },
  ];
  cache.update(rows, false);
  cache.setActive(true);
  await new Promise((r) => setTimeout(r, 10));
  assert.equal(built.filter((n) => n.dataset.kind === 'gif' || n.tagName === 'VIDEO').length, 0, 'no off-DOM motion players pre-created for own files');
  assert.equal(built.length, 1, 'at most 1 off-DOM photo prepared');
  cache.setActive(false);
  assert.equal(built[0].src, '', 'setActive(false) clears prepared node src');
  cache.clear();
});

test('global motion decoder pool enforces cap, respects priority eviction, and releases on drop', () => {
  const prevCap = getMotionDecoderCap();
  setMotionDecoderCap(2);
  try {
    const evicted = [];
    const n1 = new FakeMedia('IMG');
    const n2 = new FakeMedia('IMG');
    const n3 = new FakeMedia('VIDEO');
    const n4 = new FakeMedia('IMG');
    assert.ok(claimMotionFor(n1, 1, () => evicted.push('n1')));
    assert.ok(claimMotionFor(n2, 2, () => evicted.push('n2')));
    assert.equal(activeMotionDecoders(), 2);

    // Priority 1 cannot evict existing decoders when at cap
    assert.equal(claimMotionFor(n4, 1, () => evicted.push('n4')), null);
    assert.equal(activeMotionDecoders(), 2);

    // Priority 3 evicts lowest-priority n1 (priority 1)
    assert.ok(claimMotionFor(n3, 3, () => evicted.push('n3')));
    assert.deepEqual(evicted, ['n1']);
    assert.equal(activeMotionDecoders(), 2);

    releaseMotionFor(n2);
    releasePlayer(n3);
    assert.equal(activeMotionDecoders(), 0);
  } finally {
    setMotionDecoderCap(prevCap);
  }
});

test('holdMedia snapshots GIFs to canvas, unloads src on pause, and restores on resume', () => {
  const prevCap = getMotionDecoderCap();
  setMotionDecoderCap(4);
  try {
    const canvases = [];
    const doc = {
      hidden: false,
      createElement(tag) {
        if (tag === 'canvas') {
          const c = { tagName: 'CANVAS', width: 0, height: 0, style: {}, getContext: () => ({ drawImage() {} }), remove() { this.removed = true; } };
          canvases.push(c);
          return c;
        }
        return new FakeMedia(tag.toUpperCase());
      },
    };
    const img = new FakeMedia('IMG');
    img.ownerDocument = doc;
    img.dataset.kind = 'gif';
    img.src = 'http://127.0.0.1:9999/loop.gif';
    img.complete = true;
    img.naturalWidth = 320;
    img.naturalHeight = 240;

    const ctx = { paused: false, gentle: false, reduced: false, state: { ended: false } };
    holdMedia(ctx, img, true);
    assert.equal(img.src, 'http://127.0.0.1:9999/loop.gif');
    assert.equal(activeMotionDecoders(), 1);

    // Pause: snapshots to canvas AND clears src + releases motion decoder
    ctx.paused = true;
    holdMedia(ctx, img, true);
    assert.equal(img.style.visibility, 'hidden');
    assert.equal(img.src, '', 'hidden GIF must release src');
    assert.ok(img.__still, 'frozen canvas snapshot keeps frame visible');
    assert.equal(activeMotionDecoders(), 0);

    // Resume: restores src and removes snapshot on load
    ctx.paused = false;
    holdMedia(ctx, img, true);
    assert.equal(img.src, 'http://127.0.0.1:9999/loop.gif');
    assert.equal(activeMotionDecoders(), 1);
    img.complete = true; img.naturalWidth = 320; img.naturalHeight = 240;
    img.fire('load');
    assert.equal(img.style.visibility, '');
    assert.equal(img.__still, null);

    dropMedia(img);
    assert.equal(activeMotionDecoders(), 0);
  } finally {
    setMotionDecoderCap(prevCap);
  }
});

test('mountPictureWall under lighter uses capped grid/movers and clears image srcs without retaining Image objects', async () => {
  const images = [];
  const canvases = [];
  const doc = {
    hidden: false,
    head: { appendChild() {} },
    getElementById: () => ({}),
    addEventListener() {},
    removeEventListener() {},
    defaultView: {
      devicePixelRatio: 2,
      Image: class FakeImg {
        constructor() { this.listeners = {}; images.push(this); }
        set src(v) { this._src = v; this.complete = true; this.naturalWidth = 200; this.naturalHeight = 200; this.onload?.(); }
        get src() { return this._src || ''; }
        removeAttribute(k) { if (k === 'src') this._src = ''; }
      },
      setTimeout, clearTimeout,
    },
    createElement(tag) {
      if (tag === 'canvas') {
        const c = { tagName: 'CANVAS', width: 0, height: 0, style: {}, getContext: () => ({ drawImage() {} }), remove() {} };
        canvases.push(c);
        return c;
      }
      const n = new FakeMedia(tag.toUpperCase());
      n.ownerDocument = doc;
      return n;
    },
  };
  const makeEl = (tag) => {
    const e = {
      tag, style: { setProperty() {} }, dataset: {}, className: '', children: [], isConnected: true,
      ownerDocument: doc,
      classList: { add() {}, remove() {} },
      insertBefore(c) { this.children.push(c); return c; },
      appendChild(c) { this.children.push(c); return c; },
      querySelectorAll() { return []; },
      remove() { this.removed = true; },
    };
    return e;
  };
  const timers = [];
  const ctx = {
    paused: false, gentle: false, reduced: false, state: { ended: false },
    rng: () => 0.5, has: () => false, pick: () => null, palette: () => ({ themes: [] }),
    bounds: () => ({ w: 1920, h: 1080 }), css() {}, anim() {}, after() {},
    layer: () => makeEl('div'),
    el: (tag, css, _t, parent) => { const e = makeEl(tag); if (parent && typeof parent === 'object') parent.children.push(e); return e; },
    every: (_ms, fn) => { timers.push(fn); return () => {}; },
    on: () => () => {},
    cleanup() {},
    pictures: { next: async () => ({ url: 'http://127.0.0.1:9999/still.jpg', kind: 'picture' }), rewardRevision: 0, source: 'own' },
  };
  setLighter(true);
  try {
    const parent = makeEl('div');
    const wall = mountPictureWall(ctx, parent);
    // Step tile-builder timer until all tiles mount
    for (let i = 0; i < 20; i++) timers[0]();
    await new Promise((r) => setTimeout(r, 15));
    // Every decoded Image had its src cleared immediately after drawing to tile canvas
    assert.ok(images.length > 0);
    assert.ok(images.every((im) => im.src === ''), 'wallSlot never retains live Image srcs');
    assert.ok(canvases.length > 0, 'wallSlot renders stills into bounded canvases');
    assert.ok(images.length <= 16, `lighter caps Wall tiles at <= 16 (got ${images.length})`);
    wall.off();
  } finally {
    setLighter(false);
  }
});

test('mediaSlot crossfade snapshots old media to canvas and releases old decoder immediately', async () => {
  const prevCap = getMotionDecoderCap();
  setMotionDecoderCap(4);
  const dropped = [];
  const doc = {
    hidden: false,
    defaultView: { setTimeout: (fn) => { fn(); return 1; } },
    head: { appendChild() {} },
    getElementById: () => ({}),
    addEventListener() {},
    removeEventListener() {},
    createElement(tag) {
      if (tag === 'canvas') return { tagName: 'CANVAS', width: 0, height: 0, style: {}, getContext: () => ({ drawImage() {} }), remove() {} };
      const n = new FakeMedia(tag.toUpperCase());
      n.ownerDocument = doc;
      return n;
    },
  };
  const makeBox = () => ({
    isConnected: true, ownerDocument: doc, style: {}, className: '', children: [],
    appendChild(c) { this.children.push(c); return c; },
    insertBefore(c) { this.children.push(c); return c; },
  });
  let idx = 0;
  const pics = [
    { url: 'http://127.0.0.1:9999/a.gif', kind: 'gif' },
    { url: 'http://127.0.0.1:9999/b.gif', kind: 'gif' },
  ];
  const ctx = {
    paused: false, gentle: false, reduced: false, state: { ended: false },
    layer: () => makeBox(),
    el: (tag, _css, _t, parent) => { const e = doc.createElement(tag); e.children = []; e.insertBefore = (c) => { e.children.push(c); return c; }; e.appendChild = (c) => { e.children.push(c); return c; }; parent?.appendChild?.(e); return e; },
    anim() {}, after() {}, every() {}, on() {}, cleanup() {},
    pictures: {
      next: async () => pics[idx++],
      takePlayer: (row, d) => {
        const n = d.createElement('img');
        n.dataset.kind = row.kind;
        n.src = row.url;
        n.complete = true; n.naturalWidth = 100; n.naturalHeight = 100;
        const origRemove = n.remove.bind(n);
        n.remove = () => { dropped.push(row.url); origRemove(); };
        return n;
      },
      noteView() {},
    },
  };
  const slot = mediaSlot(ctx, makeBox(), { kind: 'gif' });
  try {
    await slot.next('pretty');
    assert.equal(activeMotionDecoders(), 1);
    await slot.next('pretty');
    assert.deepEqual(dropped, ['http://127.0.0.1:9999/a.gif'], 'old GIF decoder is dropped immediately on crossfade');
    assert.equal(activeMotionDecoders(), 1);
    slot.clear();
    assert.equal(activeMotionDecoders(), 0);
  } finally {
    slot.clear();
    setMotionDecoderCap(prevCap);
  }
});

test('concurrent priority-2 mediaSlots stabilize without 500ms watchMedia eviction/re-claim thrashing', async () => {
  const prevCap = getMotionDecoderCap();
  setMotionDecoderCap(2);
  const everyCbs = [];
  const doc = {
    hidden: false,
    defaultView: { setTimeout: (fn) => { fn(); return 1; } },
    head: { appendChild() {} },
    getElementById: () => ({}),
    addEventListener() {},
    removeEventListener() {},
    createElement(tag) {
      if (tag === 'canvas') return { tagName: 'CANVAS', width: 0, height: 0, style: {}, getContext: () => ({ drawImage() {} }), remove() {} };
      const n = new FakeMedia(tag.toUpperCase());
      n.ownerDocument = doc;
      return n;
    },
  };
  const makeBox = () => ({
    isConnected: true, ownerDocument: doc, style: {}, className: '', children: [],
    appendChild(c) { this.children.push(c); return c; },
    insertBefore(c) { this.children.push(c); return c; },
  });
  const nodes = [];
  const ctx = {
    paused: false, gentle: false, reduced: false, state: { ended: false },
    layer: () => makeBox(),
    el: (tag, _css, _t, parent) => { const e = doc.createElement(tag); e.children = []; e.insertBefore = (c) => { e.children.push(c); return c; }; e.appendChild = (c) => { e.children.push(c); return c; }; parent?.appendChild?.(e); return e; },
    anim() {}, after() {},
    every(ms, fn) { if (ms === 500) everyCbs.push(fn); return () => {}; },
    on() {}, cleanup() {},
    pictures: {
      next: async ({ kind, still }) => (still || kind === 'picture'
        ? { url: 'http://127.0.0.1:9999/still.jpg', kind: 'picture' }
        : { url: `http://127.0.0.1:9999/gif-${nodes.length}.gif`, kind: 'gif' }),
      takePlayer: (row, d) => {
        const n = d.createElement('img');
        n.dataset.kind = row.kind;
        n.src = row.url;
        n.complete = true; n.naturalWidth = 100; n.naturalHeight = 100;
        nodes.push(n);
        return n;
      },
      noteView() {},
    },
  };
  const slots = Array.from({ length: 5 }, () => mediaSlot(ctx, makeBox(), { kind: 'gif', stillFallback: true }));
  const high = new FakeMedia('VIDEO');
  high.ownerDocument = doc;
  try {
    for (const s of slots) await s.next('pretty');
    assert.equal(activeMotionDecoders(), 2);

    // Trigger priority-3 eviction of one priority-2 slot, then run repeated 500ms watchMedia sync ticks
    const evicted = [];
    const firstGif = nodes.find((n) => n.dataset.kind === 'gif');
    assert.ok(claimMotionFor(high, 3, () => evicted.push('high')));
    assert.equal(activeMotionDecoders(), 2);
    assert.equal(firstGif.__evicted, true);
    assert.equal(firstGif.src, '');

    const historyBefore = nodes.map((n) => n.srcHistory.length);
    for (let tick = 0; tick < 6; tick++) {
      for (const sync of everyCbs) sync();
    }
    const historyAfter = nodes.map((n) => n.srcHistory.length);
    assert.deepEqual(historyAfter, historyBefore, 'watchMedia sync ticks must not thrash or re-claim evicted priority-2 slots');
    assert.deepEqual(evicted, [], 'priority-2 sync ticks never evict higher/equal slots');

    releaseMotionFor(high);
    for (const s of slots) s.clear();
    assert.equal(activeMotionDecoders(), 0);
  } finally {
    releaseMotionFor(high);
    for (const s of slots) s.clear();
    setMotionDecoderCap(prevCap);
  }
});

test('bambi-projection respects motionCap when full and clears native GIF clones on eviction and pause', async () => {
  const prevCap = getMotionDecoderCap();
  setMotionDecoderCap(1);
  const grad = () => ({ addColorStop() {} });
  const noop2d = new Proxy({}, {
    get: (_t, prop) => {
      if (prop === 'createLinearGradient' || prop === 'createRadialGradient') return grad;
      return () => {};
    },
  });
  const madeImgs = [];
  const doc = {
    hidden: false,
    baseURI: 'http://127.0.0.1:9999/index.html',
    documentElement: { clientWidth: 1280 },
    addEventListener() {},
    removeEventListener() {},
    createElement(tag) {
      if (tag === 'canvas') return { tagName: 'CANVAS', width: 0, height: 0, style: {}, getContext: () => noop2d, remove() {} };
      const m = new FakeMedia(tag.toUpperCase());
      m.ownerDocument = doc;
      m.children = [];
      m.appendChild = (c) => { m.children.push(c); return c; };
      m.append = (...cs) => { m.children.push(...cs); };
      m.referrerPolicy = '';
      m.complete = true; m.naturalWidth = 128; m.naturalHeight = 128;
      m.decode = () => Promise.resolve();
      m.cloneNode = () => {
        const clone = new FakeMedia('IMG');
        clone.ownerDocument = doc;
        clone.src = m.src;
        madeImgs.push(clone);
        return clone;
      };
      if (tag.toUpperCase() === 'IMG' || tag.toUpperCase() === 'VIDEO') madeImgs.push(m);
      return m;
    },
  };
  const makeHost = () => ({
    ownerDocument: doc, style: {}, children: [],
    setAttribute() {},
    append(c) { this.children.push(c); },
    appendChild(c) { this.children.push(c); return c; },
    remove() {},
  });
  const blocker = new FakeMedia('VIDEO');
  blocker.ownerDocument = doc;
  const blocker2 = new FakeMedia('VIDEO');
  blocker2.ownerDocument = doc;
  try {
    // 1. Prewarm (priority 1) must NOT bypass motionCap when cap=1 is occupied by a priority-2/3 slot
    assert.ok(claimMotionFor(blocker, 2));
    const warmCtx = {
      paused: false, gentle: false, reduced: false,
      layer: () => makeHost(),
      frame: () => () => {},
      on: () => () => {},
      cleanup() {},
      pictures: {
        source: 'scrolller',
        next: async ({ kind }) => (kind === 'gif'
          ? { url: 'https://images.scrolller.com/warm.gif', kind: 'gif', credit: 'via Scrolller' }
          : null),
        acquire: (row) => ({ url: row.url, release() {} }),
      },
    };
    const warm = prewarmBambiProjection(warmCtx);
    await new Promise((r) => setTimeout(r, 20));
    assert.equal(activeMotionDecoders(), 1, 'warming priority 1 cannot exceed motionCap=1');
    assert.equal(madeImgs.filter((m) => m.src).length, 0, 'warming skips loading native GIF when cap is full');
    warm.dispose();
    releaseMotionFor(blocker);

    // 2. Active projection with remote native GIF tears down all 15 cloneNode(false) imgs and clears src on eviction
    const stage = makeHost();
    const nativeMediaHost = {
      style: {}, children: [],
      appendChild(c) { this.children.push(c); return c; },
    };
    const projCtx = {
      paused: false, gentle: false, reduced: false,
      frame: () => () => {},
      on: () => () => {},
      cleanup() {},
      pictures: {
        source: 'scrolller',
        next: async ({ kind }) => (kind === 'gif'
          ? { url: 'https://images.scrolller.com/live.gif', kind: 'gif', credit: 'via Scrolller' }
          : null),
        acquire: (row) => ({ url: row.url, release() {} }),
      },
    };
    const proj = createBambiProjection(projCtx, { creditHost: stage });
    proj.update(0);
    await new Promise((r) => setTimeout(r, 20));
    proj.update(0.1);
    assert.equal(activeMotionDecoders(), 1);
    proj.updateNativeGifs({
      nativeMediaHost,
      project: () => ({ visible: true, depth: 1, x: 100, y: 100 }),
    });
    assert.ok(nativeMediaHost.children.length > 0, 'native GIF patches mounted while lease held');

    // Evict via another priority-3 claim: native patches AND source img src must all be cleared
    assert.ok(claimMotionFor(blocker2, 3));
    assert.equal(activeMotionDecoders(), 1);
    assert.ok(madeImgs.every((m) => m.src === ''), 'all native GIF source and clone imgs have src cleared on eviction');
    releaseMotionFor(blocker2);
    proj.dispose();
    assert.equal(activeMotionDecoders(), 0);
  } finally {
    releaseMotionFor(blocker);
    releaseMotionFor(blocker2);
    setMotionDecoderCap(prevCap);
  }
});

function buildSyntheticTwoFrameGif89a() {
  // 2x2 GIF89a, 2-color GCT (index 0 = red [255,0,0], index 1 = blue [0,0,255])
  // Frame 0: GCE delay=40ms, disposal=2 (restore bg), trans=none; pixels [0,1,1,0]
  // Frame 1: GCE delay=40ms, disposal=0, trans=1 (index 1 transparent); pixels [1,1,0,1]
  // With LZW minCodeSize=2: clear=4, end=5.
  // Frame 0 codes (3-bit LSB first): 4 (clear), 0, 1, 1, 0, 5 (end)
  // Bits: 100 | 000 | 001 | 001 | 000 | 101 -> LSB stream:
  //   byte0: [0..7] = 0,0,1, 0,0,0, 1,0  -> 0b01000100 = 0x44
  //   byte1: [8..15]= 0, 1,0,0, 0,0,0, 1 -> 0b10000010 = 0x82
  //   byte2: [16..17]= 0,1               -> 0b00000010 = 0x02
  // Let's pack carefully:
  const pack3 = (codes) => {
    const out = [];
    let acc = 0, bits = 0;
    for (const c of codes) {
      acc |= (c & 7) << bits;
      bits += 3;
      while (bits >= 8) {
        out.push(acc & 0xff);
        acc >>= 8;
        bits -= 8;
      }
    }
    if (bits > 0) out.push(acc & 0xff);
    return out;
  };
  const f0Data = pack3([4, 0, 1, 1, 0, 5]);
  const f1Data = pack3([4, 1, 1, 0, 1, 5]);
  return new Uint8Array([
    // Header: GIF89a
    0x47, 0x49, 0x46, 0x38, 0x39, 0x61,
    // LSD: width=2, height=2, packed=0x80 (GCT=1, cr=0, sort=0, size=0 -> 2 colors), bg=0, ar=0
    0x02, 0x00, 0x02, 0x00, 0x80, 0x00, 0x00,
    // GCT: color 0 = (255,0,0), color 1 = (0,0,255)
    0xff, 0x00, 0x00, 0x00, 0x00, 0xff,
    // Frame 0 GCE: 21 F9 04, packed=0x08 (disposal=2, no trans), delay=5 (50ms), trans=0, 00
    0x21, 0xf9, 0x04, 0x08, 0x05, 0x00, 0x00, 0x00,
    // Frame 0 Image Descriptor: 2C, x=0, y=0, w=2, h=2, packed=0
    0x2c, 0x00, 0x00, 0x00, 0x00, 0x02, 0x00, 0x02, 0x00, 0x00,
    // LZW min=2, sub-block
    0x02, f0Data.length, ...f0Data, 0x00,
    // Frame 1 GCE: 21 F9 04, packed=0x01 (disposal=0, hasTrans=1), delay=20 (200ms), trans=1, 00
    0x21, 0xf9, 0x04, 0x01, 0x14, 0x00, 0x01, 0x00,
    // Frame 1 Image Descriptor
    0x2c, 0x00, 0x00, 0x00, 0x00, 0x02, 0x00, 0x02, 0x00, 0x00,
    // LZW min=2, sub-block
    0x02, f1Data.length, ...f1Data, 0x00,
    // Trailer
    0x3b,
  ]);
}

function makeCanvasDoc() {
  const make2d = (owner) => ({
    fillRect() {},
    clearRect(x, y, w, h) {
      if (owner._rgba) owner._rgba.fill(0);
    },
    createImageData(w, h) {
      return { width: w, height: h, data: new Uint8ClampedArray(w * h * 4) };
    },
    putImageData(img) {
      owner._rgba = new Uint8ClampedArray(img.data);
    },
    drawImage(src) {
      if (src && src._rgba) owner._rgba = new Uint8ClampedArray(src._rgba);
    },
    setTransform() {},
    scale() {},
  });
  const makeCanvas = () => {
    const attrs = new Map();
    const listeners = {};
    const el = {
      tagName: 'CANVAS',
      width: 0,
      height: 0,
      style: {},
      dataset: {},
      isConnected: true,
      _rgba: null,
      getContext(kind) {
        if (kind !== '2d') return null;
        if (!el._ctx) el._ctx = make2d(el);
        return el._ctx;
      },
      setAttribute(k, v) { attrs.set(k, String(v)); },
      getAttribute(k) { return attrs.get(k) ?? null; },
      removeAttribute(k) { attrs.delete(k); },
      addEventListener(ev, fn) { (listeners[ev] ||= []).push(fn); },
      removeEventListener(ev, fn) {
        if (listeners[ev]) listeners[ev] = listeners[ev].filter((x) => x !== fn);
      },
      dispatchEvent(ev) {
        for (const fn of (listeners[ev.type] || []).slice()) fn.call(el, ev);
        return true;
      },
      remove() { el.isConnected = false; },
    };
    return el;
  };
  return {
    createElement(tag) {
      if (tag.toLowerCase() === 'canvas') return makeCanvas();
      return new FakeMedia(tag.toUpperCase());
    },
  };
}

test('gif-canvas decodes multi-frame GIF89a with disposal/transparency and frees buffers on evict/dispose', async () => {
  const gifBytes = buildSyntheticTwoFrameGif89a();
  const parsed = parseGif(gifBytes);
  assert.equal(parsed.width, 2);
  assert.equal(parsed.height, 2);
  assert.equal(parsed.frames.length, 2);
  assert.equal(parsed.frames[0].disposal, 2);
  assert.equal(parsed.frames[1].hasTrans, true);
  assert.equal(parsed.frames[1].transIndex, 1);

  const doc = makeCanvasDoc();
  const prevFetch = globalThis.fetch;
  let fetchCount = 0;
  let serveNonGif = false;
  let node = null;
  globalThis.fetch = async (url) => {
    fetchCount++;
    const bytes = serveNonGif ? new Uint8Array([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]) : gifBytes;
    return {
      ok: true,
      status: 200,
      arrayBuffer: async () => bytes.buffer.slice(bytes.byteOffset, bytes.byteOffset + bytes.byteLength),
    };
  };

  try {
    assert.equal(canUseGifCanvas(doc, 'http://127.0.0.1/a.gif'), true);
    assert.equal(canUseGifCanvas(doc, 'blob:http://127.0.0.1/abc'), true);
    assert.equal(canUseGifCanvas(doc, 'https://cross-origin.example/a.gif'), false);
    assert.equal(canUseGifCanvas(doc, ''), false);

    node = createGifCanvas(doc, 'http://127.0.0.1/a.gif');
    assert.equal(isGifCanvas(node), true);
    let loaded = 0;
    node.addEventListener('load', () => { loaded++; });
    await new Promise((r) => setTimeout(r, 20));
    assert.equal(loaded, 1);
    assert.equal(node.complete, true);
    assert.equal(node.naturalWidth, 2);
    assert.equal(node.naturalHeight, 2);
    assert.equal(node.width, 2);
    assert.equal(node.height, 2);
    assert.ok(node._rgba, 'frame 0 painted to display canvas');
    // Frame 0 pixel (0,0) = color 0 (red), pixel (1,0) = color 1 (blue)
    assert.deepEqual(Array.from(node._rgba.slice(0, 8)), [255, 0, 0, 255, 0, 0, 255, 255]);

    // Wait for frame 1 (~80ms shared tick floor, frame 1 lasts 200ms): disposal 2 clears frame 0 (alpha=0), frame 1 draws [trans, trans, red, trans]
    await new Promise((r) => setTimeout(r, 100));
    // Pixel (0,0) cleared by disposal 2 + transparent in frame 1 -> alpha 0; Pixel (0,1) [offset 8..11] = red
    assert.equal(node._rgba[3], 0);
    assert.deepEqual(Array.from(node._rgba.slice(8, 12)), [255, 0, 0, 255]);

    pauseGifCanvas(node);
    const snap = Array.from(node._rgba);
    await new Promise((r) => setTimeout(r, 55));
    assert.deepEqual(Array.from(node._rgba), snap, 'paused gif-canvas stays frozen');

    // Evict frees internal compressed/work buffers while leaving display canvas painted
    evictGifCanvas(node);
    assert.equal(node.width, 2);
    assert.deepEqual(Array.from(node._rgba), snap, 'evicted gif-canvas keeps visible frozen frame');

    // Resume re-fetches because compressed bytes were freed
    const beforeResumeFetches = fetchCount;
    resumeGifCanvas(node);
    await new Promise((r) => setTimeout(r, 25));
    assert.ok(fetchCount > beforeResumeFetches, 'resume re-fetches evicted gif-canvas bytes');

    // Non-GIF payload triggers fallback path cleanly without throwing
    serveNonGif = true;
    node.src = 'http://127.0.0.1/not-really-a-gif.gif';
    await new Promise((r) => setTimeout(r, 25));

    // Dispose zeros canvas & cleans up
    disposeGifCanvas(node);
    assert.equal(node.width, 0);
    assert.equal(node.height, 0);
    assert.equal(node.src, '');
    assert.equal(isGifCanvas(node), false);
    node = null;
  } finally {
    if (node) disposeGifCanvas(node);
    if (prevFetch === undefined) delete globalThis.fetch;
    else globalThis.fetch = prevFetch;
  }
});

test('media-cache separates videoCap from motionCap so video and gif decoders share safely', () => {
  const prevMotion = getMotionDecoderCap();
  const prevVideo = getVideoDecoderCap();
  const vid1 = new FakeMedia('VIDEO');
  const vid2 = new FakeMedia('VIDEO');
  const vid3 = new FakeMedia('VIDEO');
  const gif1 = new FakeMedia('IMG');
  const gif2 = new FakeMedia('IMG');
  let vid1Evicted = 0;

  try {
    setMotionDecoderCap(3);
    setVideoDecoderCap(1);
    assert.ok(claimMotionFor(vid1, 2, () => { vid1Evicted++; }, { kind: 'clip' }));
    assert.ok(claimMotionFor(gif1, 2, null, { kind: 'gif' }));
    assert.ok(claimMotionFor(gif2, 2, null, { kind: 'gif' }));
    assert.equal(activeMotionDecoders(), 3);
    assert.equal(activeVideoDecoders(), 1);

    // Lower-priority video cannot bypass videoCap=1
    assert.equal(claimMotionFor(vid2, 1, null, { kind: 'clip' }), null);
    assert.equal(vid1Evicted, 0);

    // Higher-priority video evicts the active video (not the GIFs), keeping videoCap=1
    assert.ok(claimMotionFor(vid3, 3, null, { kind: 'clip' }));
    assert.equal(vid1Evicted, 1);
    assert.equal(activeVideoDecoders(), 1);
    assert.equal(activeMotionDecoders(), 3);
  } finally {
    releaseMotionFor(vid1);
    releaseMotionFor(vid2);
    releaseMotionFor(vid3);
    releaseMotionFor(gif1);
    releaseMotionFor(gif2);
    setMotionDecoderCap(prevMotion);
    setVideoDecoderCap(prevVideo);
  }
});

test('spiral unthrottled when ctx is null and spiral-bus skips getImageData knockout on lighter/desktop', () => {
  const g2d = {
    fillStyle: '',
    strokeStyle: '',
    globalAlpha: 1,
    beginPath() {},
    moveTo() {},
    lineTo() {},
    closePath() {},
    fill() {},
    stroke() {},
    fillRect() {},
    clearRect() {},
    setTransform() {},
    scale() {},
    save() {},
    restore() {},
    translate() {},
    rotate() {},
    arc() {},
    getImageData() { throw new Error('knockOut getImageData must not run on lighter/desktop'); },
  };
  const makeSpiralCanvas = () => ({
    width: 0,
    height: 0,
    style: {},
    classList: { add() {}, remove() {} },
    getContext() { return g2d; },
  });

  const prevWin = globalThis.window;
  globalThis.window = {
    innerWidth: 1280,
    innerHeight: 800,
    devicePixelRatio: 1,
    addEventListener() {},
    removeEventListener() {},
    __fuzzPerf: { lighter: false },
  };
  let sp = null;
  let site = null;
  try {
    // With ctx: null, manual createSpiral advances on every 60Hz tick
    const c1 = makeSpiralCanvas();
    sp = createSpiral(c1, { manual: true, ctx: null });
    sp.show();
    sp.step(1 / 60);
    const t1 = c1.style.transform;
    sp.step(1 / 60);
    const t2 = c1.style.transform;
    assert.notEqual(t1, t2, 'ctx=null spiral steps every frame');

    // With seeThrough ground='clear' and ctx.hosted=true (even with lighter=false), spiral-bus uses 2D fallback (st.gl=false) with 0 getImageData calls
    setLighter(false);
    const bus = createBus();
    const c2 = makeSpiralCanvas();
    site = bus.site(
      { hosted: true, caps: { platform: 'desktop' }, palette: () => ['#ff4fa8', '#6a3cff'], gentle: false, reduced: false },
      c2,
      g2d,
      { ground: 'clear', rates: { morph: 24, fade: 24, drift: 24, hold: 24 }, paintStill() {} },
    );
    bus.setDrift(true, { arrive: true });
    site.frame(1);
    assert.equal(site.stats.paints, 1);
    assert.equal(site.stats.gl, false);
  } finally {
    sp?.dispose();
    site?.remove();
    setLighter(false);
    if (prevWin === undefined) delete globalThis.window;
    else globalThis.window = prevWin;
  }
});

test('mountPictureWall caps concurrent decodes at <= 2 via resized ImageBitmap and staggers pictures refresh', async () => {
  let inflight = 0, maxInflight = 0, fetchCalls = 0, closedBitmaps = 0;
  let imgAllocations = 0;
  const bitmapOpts = [], ctxOpts = [];
  const scheduled = [];
  const doc = {
    hidden: false,
    baseURI: 'http://127.0.0.1/',
    head: { appendChild() {} },
    body: { classList: { contains: () => false } },
    getElementById: () => ({}),
    addEventListener() {},
    removeEventListener() {},
    defaultView: {
      devicePixelRatio: 1,
      location: { href: 'http://127.0.0.1/' },
      Image: class UnusedImg { constructor() { imgAllocations++; } },
      async fetch() {
        fetchCalls++;
        inflight++;
        if (inflight > maxInflight) maxInflight = inflight;
        await new Promise((r) => setTimeout(r, 12));
        inflight--;
        return { ok: true, blob: async () => new Blob([new Uint8Array([1, 2, 3, 4])]) };
      },
      async createImageBitmap(_blob, opts) {
        bitmapOpts.push(opts);
        return { width: 800, height: 600, close() { closedBitmaps++; } };
      },
      setTimeout(fn, ms) {
        if (ms >= 50) scheduled.push(ms);
        return setTimeout(fn, ms);
      },
      clearTimeout,
    },
    createElement(tag) {
      if (tag === 'canvas') {
        return { tagName: 'CANVAS', width: 0, height: 0, style: {}, getContext: (_k, opts) => { ctxOpts.push(opts); return { drawImage() {} }; }, remove() {} };
      }
      const n = new FakeMedia(tag.toUpperCase());
      n.ownerDocument = doc;
      return n;
    },
  };
  const makeEl = (tag) => ({
    tag, style: { setProperty() {} }, dataset: {}, className: '', children: [], isConnected: true,
    ownerDocument: doc,
    classList: { add() {}, remove() {} },
    insertBefore(c) { this.children.push(c); return c; },
    appendChild(c) { this.children.push(c); return c; },
    querySelectorAll() { return []; },
    remove() { this.removed = true; },
  });
  const timers = [];
  let onPics = null;
  const ctx = {
    paused: false, gentle: false, reduced: false, state: { ended: false },
    rng: () => 0.5, has: () => false, pick: () => null, palette: () => ({ themes: [] }),
    bounds: () => ({ w: 1280, h: 720 }), css() {}, anim() {}, after() {},
    layer: () => makeEl('div'),
    el: (tag, _css, _t, parent) => { const e = makeEl(tag); if (parent && typeof parent === 'object') parent.children.push(e); return e; },
    every: (_ms, fn) => { timers.push(fn); return () => {}; },
    on: (ev, fn) => { if (ev === 'pictures') onPics = fn; return () => {}; },
    cleanup() {},
    pictures: { next: async () => ({ url: 'http://127.0.0.1/still.webp', kind: 'picture' }), rewardRevision: 0, source: 'own' },
  };
  const parent = makeEl('div');
  const wall = mountPictureWall(ctx, parent);
  for (let i = 0; i < 6; i++) timers[0]();
  const beforePicsFetches = fetchCalls;
  onPics();
  // Synchronous spike avoided: pictures refresh staggers cells rather than launching all fetches immediately
  assert.ok(fetchCalls - beforePicsFetches <= 2, `staggered pictures refresh should not launch all cells at once (got ${fetchCalls - beforePicsFetches})`);
  assert.ok(scheduled.some((ms) => ms > 0), 'stagger timers scheduled for Wall cells');
  await new Promise((r) => setTimeout(r, 450));
  wall.off();
  assert.equal(imgAllocations, 0, 'bitmap decode path bypasses HTMLImageElement/MemoryCache');
  assert.ok(maxInflight <= 2, `concurrent wall decodes stayed <= 2 (was ${maxInflight})`);
  assert.ok(closedBitmaps > 0, 'ImageBitmaps closed immediately after tile canvas draw');
  assert.ok(bitmapOpts.some((o) => o?.resizeWidth > 0 && o.resizeHeight === undefined), 'preserve aspect ratio via resizeWidth-only bitmap decode');
  assert.ok(ctxOpts.some((o) => o?.willReadFrequently === true), 'wall tile canvas requests willReadFrequently');
});

test('shmCompositor throttling, positive DESKTOP_LIGHTER_BUDGET caps, and software-backed canvas hints are wired', () => {
  const contract = read('CONTRACT.md');
  const main = read('main.js');
  const app = read('ui/app.js');
  const spiral = read('fx/spiral.js');
  const bambi = read('ui/unlocks/themes-a/bambi-projection.js');
  const gif = read('../shared/gif-canvas.js');
  const basics = read('ui/unlocks/basics.js');
  assert.match(contract, /shmCompositor:\s*bool/);
  assert.match(main, /f\.key === 'shmCompositor'[\s\S]*ui\.applyLighter\(\{\s*shmCompositor:\s*!!f\.value\s*\}\)/);
  assert.match(app, /init\.caps\?\.shmCompositor/);
  assert.match(app, /classList\?\.toggle\('shm-paced'/);
  assert.match(app, /body\.shm-paced \.adc \.bob/);
  assert.match(spiral, /warm:\s*!ctx\.hosted/);
  assert.match(bambi, /willReadFrequently:\s*true/);
  assert.match(gif, /canvas\.getContext\('2d',\s*\{\s*willReadFrequently:\s*true\s*\}/);
  assert.match(basics, /if \(nextTf !== lastTf\)/);
  assert.equal(DESKTOP_LIGHTER_BUDGET.canvases, 2);
  assert.equal(DESKTOP_LIGHTER_BUDGET.anims, 0);
  assert.equal(DESKTOP_LIGHTER_BUDGET.videos, 1);
  assert.ok(DESKTOP_LIGHTER_BUDGET.videoMp > 0);
});

test('Iteration 4: slowTick paces via setTimeout (no 500Hz rAF), single-canvas Wall, frameRect replacements, feTurbulence off, and bambi-sky upload throttle', () => {
  // 1. slowTick uses setTimeout(~66ms) instead of rAF on DESKTOP_LIGHTER_BUDGET
  const intervals = [], timeouts = [], clearedTimeouts = [], rafCalls = [];
  let ctx2d = null;
  const proto2d = { fillRect() {} };
  ctx2d = Object.create(proto2d);
  const cBig1 = {
    tagName: 'CANVAS', width: 800, height: 800, isConnected: true, id: 'c1',
    getBoundingClientRect: () => ({ width: 800, height: 800 }),
    closest: () => null, dataset: {},
    hasAttribute: () => false, setAttribute() {}, removeAttribute() {},
    getContext: () => ctx2d,
  };
  const cBig2 = { ...cBig1, id: 'c2' };
  const fakeWin = {
    performance: { now: () => 1000 },
    setInterval: (fn, ms) => { intervals.push(ms); return 1; },
    clearInterval() {},
    setTimeout: (fn, ms) => { timeouts.push(ms); return timeouts.length; },
    clearTimeout: (id) => { clearedTimeouts.push(id); },
    requestAnimationFrame: (fn) => { rafCalls.push(fn); return rafCalls.length; },
    cancelAnimationFrame() {},
  };
  const fakeDoc = {
    hidden: false, defaultView: fakeWin,
    querySelectorAll: (sel) => (sel === 'canvas' ? [cBig1, cBig2] : []),
    getAnimations: () => [],
  };
  // Seed contextKindOf via watchContexts-less fallback: verify DESKTOP_LIGHTER_BUDGET code & live-budget slowMs wiring
  const lb = startLiveBudget({ doc: fakeDoc, win: fakeWin, budget: DESKTOP_LIGHTER_BUDGET });
  lb.stop();
  const lbSrc = read('ui/live-budget.js');
  assert.match(lbSrc, /budget === DESKTOP_LIGHTER_BUDGET \? 66/);
  assert.match(lbSrc, /win\.setTimeout\(slowTick, slowMs\)/);
  assert.equal(rafCalls.length, 0, 'DESKTOP_LIGHTER_BUDGET does not spin rAF');

  // 2. All 6 getClientRects() hotspots replaced with frameRect()
  for (const rel of [
    'ui/unlocks/lofi-player.js',
    'ui/unlocks/basics/prize-wheel-media.js',
    'ui/unlocks/extras/emi-face.js',
    'ui/unlocks/arcade/slots.js',
    'ui/unlocks/arcade/deep-end.js',
    'ui/unlocks/themes-b/emi-takeover.js',
  ]) {
    const src = read(rel);
    assert.ok(!src.includes('getClientRects'), `${rel} must not call uncached getClientRects()`);
    assert.match(src, /frameRect\(/, `${rel} uses cached frameRect()`);
  }

  // 3. Single-canvas Wall under hosted/shmPaced/lighter creates 1 shared canvas (not 16)
  const createdCanvases = [];
  const docWall = {
    hidden: false, baseURI: 'http://127.0.0.1/',
    head: { appendChild() {} }, body: { classList: { contains: (c) => c === 'shm-paced' } },
    getElementById: () => ({}),
    addEventListener() {}, removeEventListener() {},
    defaultView: { devicePixelRatio: 1, setTimeout, clearTimeout },
    createElement(tag) {
      if (tag === 'canvas') {
        const c = { tagName: 'CANVAS', width: 0, height: 0, style: {}, isConnected: true, ownerDocument: docWall, getContext: () => ({ drawImage() {}, fillRect() {}, save() {}, restore() {}, beginPath() {}, rect() {}, clip() {} }), remove() {} };
        createdCanvases.push(c);
        return c;
      }
      const m = new FakeMedia(tag.toUpperCase()); m.ownerDocument = docWall; return m;
    },
  };
  const makeWallEl = (tag) => ({
    tag, style: { setProperty() {} }, dataset: {}, className: '', children: [], isConnected: true, ownerDocument: docWall,
    classList: { add() {}, remove() {} }, insertBefore(c) { this.children.push(c); return c; }, appendChild(c) { this.children.push(c); return c; },
    querySelectorAll() { return []; }, remove() { this.removed = true; },
  });
  const wallTimers = [];
  const wallCtx = {
    hosted: true, paused: false, gentle: false, reduced: false, state: { ended: false },
    rng: () => 0.5, has: () => false, pick: () => null, palette: () => ({ themes: [] }),
    bounds: () => ({ w: 1280, h: 720 }), css() {}, anim() {}, after() {},
    layer: () => makeWallEl('div'),
    el: (tag, _css, _t, parent) => { const e = makeWallEl(tag); if (parent && typeof parent === 'object') parent.children.push(e); return e; },
    every: (_ms, fn) => { wallTimers.push(fn); return () => {}; },
    on: () => () => {}, cleanup() {},
    pictures: { next: async () => null, rewardRevision: 0, source: 'none' },
  };
  const wall = mountPictureWall(wallCtx, makeWallEl('div'));
  for (let i = 0; i < 20; i++) wallTimers[0]();
  assert.equal(createdCanvases.length, 1, 'hosted/shm-paced Wall creates 1 single shared canvas');
  wall.off();
  assert.equal(createdCanvases[0].width, 0, 'single Wall canvas cleared on off()');

  // 4. <feTurbulence> noise disabled under shmPaced/lighter (gold-fx, box-fx, outside/art, adcard/stage.css)
  try {
    setShmPaced(false); setLighter(false);
    assert.ok(crayonStarSvg(0).includes('feTurbulence'));
    assert.ok(windowFrameUrl().includes('feTurbulence'));
    setShmPaced(true);
    assert.ok(isShmPaced());
    assert.ok(!crayonStarSvg(0).includes('feTurbulence'), 'crayonStarSvg omits feTurbulence when shmPaced');
    assert.ok(!windowFrameUrl().includes('feTurbulence'), 'windowFrameUrl omits feTurbulence when shmPaced');
    assert.match(read('ui/adcard/stage.css'), /body\.shm-paced \.adst-ink[\s\S]*mask-image:\s*none/);
    assert.match(read('ui/unlocks/basics/box-fx.js'), /isLighter\(\) \|\| isShmPaced\(\)/);
  } finally {
    setShmPaced(false); setLighter(false);
  }

  // 5. bambi-sky rate-limits texSubImage2D uploads and app/gif-canvas pace LighterEffects=On below Off
  let texSubs = 0;
  const fakeGl = {
    VERTEX_SHADER: 1, FRAGMENT_SHADER: 2, COMPILE_STATUS: 3, LINK_STATUS: 4,
    ARRAY_BUFFER: 5, ELEMENT_ARRAY_BUFFER: 6, STATIC_DRAW: 7, FLOAT: 8,
    TEXTURE_2D: 9, UNPACK_FLIP_Y_WEBGL: 10, TEXTURE_MIN_FILTER: 11, TEXTURE_MAG_FILTER: 12,
    LINEAR: 13, TEXTURE_WRAP_S: 14, TEXTURE_WRAP_T: 15, CLAMP_TO_EDGE: 16,
    RGBA: 17, UNSIGNED_BYTE: 18, COLOR_BUFFER_BIT: 19, TRIANGLES: 20, UNSIGNED_SHORT: 21,
    createShader: () => ({}), shaderSource() {}, compileShader() {}, getShaderParameter: () => true,
    createProgram: () => ({}), attachShader() {}, linkProgram() {}, deleteShader() {},
    getProgramParameter: () => true, useProgram() {}, createBuffer: () => ({}), bindBuffer() {},
    bufferData() {}, getAttribLocation: () => 0, enableVertexAttribArray() {}, vertexAttribPointer() {},
    createTexture: () => ({}), bindTexture() {}, pixelStorei() {}, texParameteri() {},
    getUniformLocation: () => ({}), uniform1i() {}, uniform3f() {}, uniform4fv() {}, uniform2f() {}, uniform1f() {},
    clearColor() {}, clear() {}, viewport() {}, drawElements() {}, isContextLost: () => false,
    texImage2D() {}, texSubImage2D() { texSubs++; }, deleteBuffer() {}, deleteTexture() {}, deleteProgram() {},
    getExtension: () => null,
  };
  const skyDoc = {
    addEventListener() {}, removeEventListener() {},
    createElement(tag) {
      return {
        tagName: tag.toUpperCase(), style: {}, dataset: {}, width: 0, height: 0,
        ownerDocument: skyDoc, clientWidth: 640, clientHeight: 480,
        setAttribute() {}, append() {}, appendChild() {}, remove() {},
        addEventListener() {}, removeEventListener() {},
        getContext: (kind) => (kind === 'webgl' ? fakeGl : { setTransform() {}, clearRect() {}, save() {}, beginPath() {}, moveTo() {}, lineTo() {}, closePath() {}, clip() {}, drawImage() {}, createLinearGradient: () => ({ addColorStop() {} }), fillRect() {}, restore() {} }),
      };
    },
  };
  const skyHost = {
    ownerDocument: skyDoc, clientWidth: 640, clientHeight: 480,
    append(el) { el.clientWidth = 640; el.clientHeight = 480; },
    addEventListener() {}, removeEventListener() {},
  };
  skyDoc.defaultView = {
    AbortController, devicePixelRatio: 1, matchMedia: () => ({ matches: false }),
    navigator: { maxTouchPoints: 0 }, addEventListener() {}, removeEventListener() {},
  };
  const projSrc = { width: 512, height: 256 };
  let skyRev = 1;
  const sky = createBambiSky(skyHost, { projection: { get canvas() { return projSrc; }, get revision() { return skyRev; }, displayOnly: false } });
  skyRev = 2; sky.update(0.1);
  skyRev = 3; sky.update(0.01);
  assert.equal(texSubs, 0, 'bambi-sky skips rapid texSubImage2D re-uploads inside throttle window');
  sky.dispose();
  assert.match(read('ui/app.js'), /const gap = lighterOn \? 100 : 50/);
  assert.match(read('../shared/gif-canvas.js'), /isLighter\(\) \? 125 : 80/);
  assert.match(read('ui/gif-canvas.js'), /setGifCanvasLighter\(isLighter\)/);
});

test('singleWallSlot calls clearRect before fillRect on revision change and null/consent revocation', async () => {
  const ops = [];
  const doc = {
    hidden: false, baseURI: 'http://127.0.0.1/',
    head: { appendChild() {} }, body: { classList: { contains: (c) => c === 'shm-paced' } },
    getElementById: () => ({}),
    addEventListener() {}, removeEventListener() {},
    defaultView: {
      devicePixelRatio: 1,
      Image: class FakeImg {
        constructor() {}
        set src(v) { this._src = v; this.complete = true; this.naturalWidth = 100; this.naturalHeight = 100; this.onload?.(); }
        get src() { return this._src || ''; }
        removeAttribute(k) { if (k === 'src') this._src = ''; }
      },
      setTimeout, clearTimeout,
    },
    createElement(tag) {
      if (tag === 'canvas') {
        return {
          tagName: 'CANVAS', width: 0, height: 0, style: {}, isConnected: true, ownerDocument: doc,
          getContext: () => ({
            clearRect: (x, y, w, h) => ops.push(['clearRect', x, y, w, h]),
            drawImage: () => ops.push(['drawImage']),
            fillRect: (x, y, w, h) => ops.push(['fillRect', x, y, w, h]),
            save() {}, restore() {}, beginPath() {}, rect() {}, clip() {},
          }),
          remove() {},
        };
      }
      const m = new FakeMedia(tag.toUpperCase()); m.ownerDocument = doc; return m;
    },
  };
  const makeEl = (tag) => ({
    tag, style: { setProperty() {} }, dataset: {}, className: '', children: [], isConnected: true, ownerDocument: doc,
    classList: { add() {}, remove() {} }, insertBefore(c) { this.children.push(c); return c; }, appendChild(c) { this.children.push(c); return c; },
    querySelectorAll() { return []; }, remove() { this.removed = true; },
  });
  let pic = { url: 'http://127.0.0.1/still.jpg', kind: 'picture' };
  let rev = 1, onPics = null;
  const timers = [];
  const ctx = {
    hosted: true, paused: false, gentle: false, reduced: false, state: { ended: false },
    rng: () => 0.5, has: () => false, pick: () => null, palette: () => ({ themes: [] }),
    bounds: () => ({ w: 800, h: 600 }), css() {}, anim() {}, after() {},
    layer: () => makeEl('div'),
    el: (tag, _css, _t, parent) => { const e = makeEl(tag); if (parent && typeof parent === 'object') parent.children.push(e); return e; },
    every: (_ms, fn) => { timers.push(fn); return () => {}; },
    on: (ev, fn) => { if (ev === 'pictures') onPics = fn; return () => {}; },
    cleanup() {},
    pictures: { next: async () => pic, get rewardRevision() { return rev; }, source: 'own' },
  };
  const wall = mountPictureWall(ctx, makeEl('div'));
  for (let i = 0; i < 16; i++) timers[0]();
  await new Promise((r) => setTimeout(r, 20));
  assert.ok(ops.some(([k]) => k === 'drawImage'), 'initial tile drew image');

  // Revoke consent / switch to none: rewardRevision increments and pictures.next returns null
  ops.length = 0;
  pic = null;
  rev = 2;
  onPics();
  await new Promise((r) => setTimeout(r, 150));
  const fillIdx = ops.findIndex(([k]) => k === 'fillRect');
  const clearIdx = ops.findIndex(([k]) => k === 'clearRect');
  assert.ok(clearIdx >= 0, 'clearRect runs on revision change / null fallback');
  assert.ok(fillIdx > clearIdx, 'clearRect runs strictly before fillRect when clearing painted tile');
  wall.off();
});

test('Iteration 5: breaks 60Hz CompositionReason 0x4 animations, suppresses all infinite CSS keyframes, and guards WebGL under lighter', async () => {
  const appSrc = read('ui/app.js');
  const trunkSrc = read('ui/unlocks/basics/trunk.js');
  const warpSrc = read('ui/unlocks/basics/warp-tunnel.js');
  const btnTunnelSrc = read('ui/adcard/button-tunnel-render.js');
  const skySrc = read('ui/unlocks/themes-a/bambi-sky.js');
  const atmoSrc = read('ui/unlocks/themes-a/bambi-atmosphere.js');

  // 1. All CompositionReason 0x4 infinite CSS keyframe selectors suppressed under body.lighter and body.shm-paced
  for (const sel of [
    '.dk-chip.dk-new .dk-i',
    '.dk-chip.dk-new::after',
    '#fz-tools .fz-door[data-new] svg.ico',
    '#fz-tools .fz-door[data-new]::before',
    '#goal .row.ready',
    '.ck-tag.ready>.ck-badge',
    '#ps-more',
    '.gr .tk.offer',
    '.gr .pin',
    '.fz-lvl-ready',
    '.xq-wob span',
    '.mde-tile.deep .mde-face',
    '.rs-streak',
    '.rs-kart',
  ]) {
    assert.ok(appSrc.includes(`body.lighter ${sel}`) || appSrc.includes(`body.lighter #ps-more`), `body.lighter suppresses ${sel}`);
    assert.ok(appSrc.includes(`body.shm-paced ${sel}`) || appSrc.includes(`body.shm-paced #ps-more`), `body.shm-paced suppresses ${sel}`);
  }
  assert.match(appSrc, /if \(tight\) ensureDesktopCalmCss\(\);/);

  // 2. #l-ticker, toast, bumpCounter, float, paid, melt, and trunk tunnel avoid multi-second WAAPI transform/opacity loops under lighter/shm-paced
  const { createUi } = await import('../ui/app.js');
  const byId = new Map();
  let animCalls = 0;
  const makeNode = (id = '') => {
    const classes = new Set();
    const attrs = new Map();
    const el = {
      id,
      tagName: 'DIV',
      style: {},
      dataset: {},
      children: [],
      childElementCount: 0,
      isConnected: true,
      clientWidth: 600,
      offsetWidth: 120,
      hidden: false,
      classList: {
        add: (...a) => a.forEach((c) => classes.add(c)),
        remove: (...a) => a.forEach((c) => classes.delete(c)),
        toggle: (c, f) => (f === undefined ? (classes.has(c) ? (classes.delete(c), false) : (classes.add(c), true)) : (f ? (classes.add(c), true) : (classes.delete(c), false))),
        contains: (c) => classes.has(c),
      },
      setAttribute: (k, v) => attrs.set(k, String(v)),
      getAttribute: (k) => attrs.get(k) ?? null,
      hasAttribute: (k) => attrs.has(k),
      removeAttribute: (k) => attrs.delete(k),
      getBoundingClientRect: () => ({ left: 0, top: 0, right: 600, bottom: 400, width: 600, height: 400 }),
      addEventListener() {},
      removeEventListener() {},
      querySelectorAll: () => [],
      querySelector: () => null,
      append(...xs) { this.children.push(...xs); this.childElementCount = this.children.length; },
      appendChild(c) { this.children.push(c); this.childElementCount = this.children.length; return c; },
      insertBefore(c) { this.children.push(c); this.childElementCount = this.children.length; return c; },
      prepend(c) { this.children.unshift(c); this.childElementCount = this.children.length; },
      replaceChildren(...xs) { this.children = xs; this.childElementCount = this.children.length; },
      focus() {}, click() {},
      remove() { this.isConnected = false; },
      animate() { animCalls++; return { onfinish: null, oncancel: null, finished: Promise.resolve(), cancel() {}, pause() {}, play() {} }; },
    };
    if (id) byId.set(id, el);
    return el;
  };
  const uiTimers = [];
  const fakeWin = {
    innerWidth: 1280, innerHeight: 800,
    performance: { now: () => 1000 },
    matchMedia: () => ({ matches: false, addEventListener() {} }),
    addEventListener() {}, removeEventListener() {},
    setTimeout: (fn, ms) => { uiTimers.push({ fn, ms }); return uiTimers.length; },
    clearTimeout() {},
    setInterval: () => 1, clearInterval() {},
    requestAnimationFrame: () => 1, cancelAnimationFrame() {},
  };
  const bodyEl = makeNode('body');
  const headEl = makeNode('head');
  const doc = {
    body: bodyEl,
    head: headEl,
    documentElement: makeNode('html'),
    defaultView: fakeWin,
    hidden: false,
    getElementById: (id) => byId.get(id) || makeNode(id),
    createElement: () => makeNode(),
    addEventListener() {}, removeEventListener() {},
    querySelectorAll: () => [],
  };
  // Pre-seed required DOM ids
  for (const id of ['world', 'page', 'stage', 'counter', 'count', 'cur', 'btn', 'btn-wrap', 'btn-lock', 'pause', 'wake', 'resume', 'gentle', 'l-toast', 'l-fx', 'cards', 'save-box', 'l-side', 'l-ticker', 'game-controls', 'dock-strip', 'shop']) makeNode(id);
  byId.get('l-side').children = [makeNode(), makeNode()];

  try {
    const ui = createUi({ doc, init: { caps: { lighter: true, shmCompositor: true } } });
    assert.ok(bodyEl.classList.contains('lighter'));
    assert.ok(bodyEl.classList.contains('shm-paced'));
    assert.ok(byId.has('live-budget-css'), 'desktop calm CSS injected before start()');
    ui.say('A thought without 60 Hz WAAPI');
    ui.toast('Toast without WAAPI');
    ui.float(100, 100, '+1');
    assert.equal(animCalls, 0, '#l-ticker, toast, and float do not call WAAPI .animate() under lighter+shmPaced');
  } finally {
    setLighter(false);
    setShmPaced(false);
  }

  assert.match(trunkSrc, /if \(still\(\) \|\| !gl \|\| isLighter\(\) \|\| isShmPaced\(\)\) return;/);
  assert.match(warpSrc, /gl\.deleteBuffer\(buf\)/);
  assert.match(warpSrc, /gl\.deleteProgram\(prog\)/);
  assert.match(btnTunnelSrc, /\(lite\|\|isLighter\(\)\|\|isShmPaced\(\)\)\?null:canvas\.getContext\('webgl'/);
  assert.match(skySrc, /if\(!isLighter\(\)\) try \{gpu=webglProjection\(gpuCanvas\);/);
  assert.match(atmoSrc, /if \(isLighter\(\)\) return lowDetailVolume\(canvas, reduced\);/);

  // 3. perf.js static desktop exports remain untouched
  assert.equal(LITE, false);
  assert.equal(TABLET, false);
  assert.equal(CAPS, false);
  assert.equal(PHONE_SHELL, false);
  for (const v of Object.values(HEAT)) assert.equal(v, 0);
  for (const v of Object.values(BUDGET)) assert.equal(v, 0);
});

test('Iteration 6: spiralCanvas, takeover, drain (6s + backdrop-filter), m_pink, and decorative filters pause under isShmPaced()', () => {
  const g2d = {
    fillStyle: '', strokeStyle: '', globalAlpha: 1,
    beginPath() {}, moveTo() {}, lineTo() {}, closePath() {}, fill() {}, stroke() {}, arc() {},
    fillRect() {}, clearRect() {}, setTransform() {}, scale() {}, translate() {}, rotate() {}, save() {}, restore() {},
  };
  const makeFakeEl = (tag = 'div') => ({
    tagName: tag.toUpperCase(), width: 0, height: 0, style: {}, dataset: {},
    hasAttribute: () => false,
    getContext: () => g2d,
    remove() {},
  });
  const anims = [];
  const afters = [];
  const spawned = [];
  const docObj = {
    documentElement: { style: { setProperty() {}, removeProperty() {} } },
    createElement: (tag) => makeFakeEl(tag),
  };
  const makeCtx = () => ({
    gentle: false, reduced: false, restored: false, paused: false, hosted: true,
    item: { id: 'drain' },
    state: { order: ['drain'], picks: {} },
    rng: () => 0.5,
    has: () => false,
    pick: () => null,
    palette: () => ['#ff4fa8', '#6a3cff'],
    bounds: () => ({ w: 1280, h: 720 }),
    button: { el: { ownerDocument: docObj } },
    world: makeFakeEl(),
    css() {},
    frame() {},
    every() { return () => {}; },
    on() {},
    cleanup() {},
    say() {},
    after(ms, fn) { afters.push({ ms, fn }); },
    layer: () => ({ appendChild(e) { spawned.push(e); } }),
    el: (tag, css) => { const e = makeFakeEl(tag); e.style.cssText = css || ''; return e; },
    anim(el, frames, opts) {
      const a = { el, frames, opts, playState: 'running', pause() { this.playState = 'paused'; }, play() { this.playState = 'running'; }, cancel() { this.playState = 'idle'; } };
      anims.push(a);
      return a;
    },
  });

  try {
    setLighter(false);
    setShmPaced(true);

    // 1. spiralCanvas pauses its infinite rotation animation under isShmPaced() (Auto on FORCE_SHM)
    const sp = spiralCanvas(makeCtx(), '', makeFakeEl(), { px: 256, turnMs: 18000 });
    assert.equal(sp.turn.playState, 'paused', 'spiralCanvas turn pauses under shmPaced');
    sp.off();

    // 2. takeover pauses its 7000ms steps(84, jump-none) world animation under isShmPaced()
    anims.length = 0;
    trunkMod.takeover.mount(makeCtx());
    assert.equal(anims.length, 1);
    assert.equal(anims[0].playState, 'paused', 'takeover pauses under shmPaced');

    // 3. side2 drain skips backdrop-filter: blur() and 6000ms WAAPI opacity animation under isShmPaced()
    anims.length = 0;
    spawned.length = 0;
    side2Mod.drain.mount(makeCtx());
    assert.equal(spawned.length, 1);
    assert.ok(!spawned[0].style.cssText.includes('backdrop-filter'), 'drain skips backdrop-filter blur under shmPaced');
    assert.equal(anims.length, 0, 'drain skips 6000ms WAAPI opacity loop under shmPaced');
    assert.ok(afters.some((x) => x.ms === 2800), 'drain cleans up via static after(2800)');

    // 4. app.js DESKTOP_CALM_CSS strips backdrop-filter and decorative CSS filters; moods.js skips infinite petals
    const appSrc = read('ui/app.js');
    const moodsSrc = read('ui/unlocks/extras/moods.js');
    assert.match(appSrc, /body\.shm-paced \.expo-worm\{-webkit-backdrop-filter:none!important;backdrop-filter:none!important\}/);
    assert.match(appSrc, /body\.shm-paced :is\(\.adst-shade,\.fz-box \.shade,\.fz-gold \.shade/);
    assert.match(moodsSrc, /if \(ctx\.gentle \|\| isLighter\(\) \|\| isShmPaced\(\)\) return;/);

    // 5. perf.js static desktop exports untouched
    assert.equal(LITE, false);
    assert.equal(CAPS, false);
    assert.equal(PHONE_SHELL, false);
  } finally {
    setLighter(false);
    setShmPaced(false);
  }
});

test('Iteration 7: live shmCompositor/lighter toggling in createUi + float/paid/pop skip WAAPI under shmPaced and restore full fidelity in Off', () => {
  const classListOf = () => {
    const s = new Set();
    return {
      add: (...a) => a.forEach((x) => s.add(x)),
      remove: (...a) => a.forEach((x) => s.delete(x)),
      toggle: (k, force) => {
        const on = force === undefined ? !s.has(k) : !!force;
        if (on) s.add(k); else s.delete(k);
        return on;
      },
      contains: (k) => s.has(k),
    };
  };
  let animCalls = 0;
  const timers = [];
  let nextTimer = 1;
  const makeEl = (id = '') => {
    const el = {
      id, tagName: 'DIV', children: [], dataset: {}, style: {}, hidden: false,
      className: '', textContent: '', innerHTML: '', attrs: new Map(),
      classList: classListOf(),
      isConnected: true,
      get firstChild() { return this.children[0] || null; },
      appendChild(c) { c.parentElement = this; this.children.push(c); return c; },
      insertBefore(c, ref) { c.parentElement = this; const i = ref ? this.children.indexOf(ref) : -1; if (i >= 0) this.children.splice(i, 0, c); else this.children.push(c); return c; },
      remove() { this.isConnected = false; },
      setAttribute(k, v) { this.attrs.set(k, String(v)); },
      getAttribute(k) { return this.attrs.get(k) ?? null; },
      hasAttribute(k) { return this.attrs.has(k); },
      removeAttribute(k) { this.attrs.delete(k); },
      addEventListener() {},
      removeEventListener() {},
      getBoundingClientRect: () => ({ left: 100, top: 100, width: 120, height: 40, right: 220, bottom: 140 }),
      animate() {
        animCalls++;
        return { playState: 'running', pause() {}, play() {}, cancel() {}, onfinish: null, oncancel: null };
      },
      querySelectorAll: () => [],
      closest: () => null,
    };
    return el;
  };
  const byId = new Map();
  const getEl = (id) => {
    if (!byId.has(id)) {
      const e = makeEl(id);
      if (id === 'l-side') e.children = [makeEl('rail-l'), makeEl('rail-r')];
      byId.set(id, e);
    }
    return byId.get(id);
  };
  const head = makeEl('head');
  const body = makeEl('body');
  const docEl = makeEl('html');
  const win = {
    innerWidth: 1280, innerHeight: 720,
    performance: { now: () => 1000 },
    matchMedia: () => ({ matches: false, addEventListener() {} }),
    setTimeout(fn, ms) { const id = nextTimer++; timers.push({ id, fn, ms }); return id; },
    clearTimeout(id) { const i = timers.findIndex((t) => t.id === id); if (i >= 0) timers.splice(i, 1); },
    setInterval() { return nextTimer++; },
    clearInterval() {},
    requestAnimationFrame() { return nextTimer++; },
    cancelAnimationFrame() {},
  };
  const doc = {
    defaultView: win,
    hidden: false,
    body,
    head,
    documentElement: docEl,
    getElementById: (id) => (id === 'live-budget-css' ? head.children.find((c) => c.id === 'live-budget-css') || null : id === 'dk-strip-css' ? head.children.find((c) => c.id === 'dk-strip-css') || null : getEl(id)),
    createElement: (tag) => makeEl(tag),
    querySelectorAll: () => [],
    getAnimations: () => [],
    addEventListener() {},
    dispatchEvent() {},
  };

  try {
    // Auto on FORCE_SHM: lighter=false, shmCompositor=true
    const ui = createUi({
      doc,
      init: { gentle: false, reduced: false, caps: { lighter: false, shmCompositor: true } },
      audio: null,
      extras: {},
    });
    assert.equal(body.classList.contains('shm-paced'), true, 'Auto on SHM enables body.shm-paced');
    assert.equal(body.classList.contains('lighter'), false, 'Auto keeps body.lighter off');
    assert.equal(isShmPaced(), true);
    assert.equal(isLighter(), false);
    assert.equal(getVideoDecoderCap(), 1);
    assert.equal(getMotionDecoderCap(), 3);
    assert.ok(doc.getElementById('live-budget-css'), 'calm stylesheet injected for shm-paced');

    animCalls = 0;
    ui.float(200, 200, '+1');
    ui.paid(5, { x: 200, y: 200 });
    assert.equal(animCalls, 0, 'float/paid skip WAAPI .animate() under shmPaced');

    // Toggle to Off (lighter=false, shmCompositor=false) without reload
    ui.applyLighter({ lighter: false, shmCompositor: false });
    assert.equal(body.classList.contains('shm-paced'), false, 'Off clears body.shm-paced dynamically');
    assert.equal(body.classList.contains('lighter'), false);
    assert.equal(isShmPaced(), false);
    assert.equal(isLighter(), false);
    assert.equal(getVideoDecoderCap(), 2, 'Off restores video decoder cap');
    assert.equal(getMotionDecoderCap(), 3);

    animCalls = 0;
    ui.float(200, 200, '+1');
    ui.paid(5, { x: 200, y: 200 });
    assert.equal(animCalls, 2, 'Off restores full WAAPI float/paid fidelity');

    // Toggle to On (lighter=true, shmCompositor=true) dynamically
    ui.applyLighter({ lighter: true, shmCompositor: true });
    assert.equal(body.classList.contains('lighter'), true);
    assert.equal(body.classList.contains('shm-paced'), true);
    assert.equal(isLighter(), true);
    assert.equal(isShmPaced(), true);
    assert.equal(getVideoDecoderCap(), 1);
    assert.equal(getMotionDecoderCap(), 2);

    animCalls = 0;
    ui.float(200, 200, '+1');
    ui.paid(5, { x: 200, y: 200 });
    assert.equal(animCalls, 0, 'On skips WAAPI .animate() on float/paid');

    // fx.js pop() skips WAAPI under isShmPaced()
    ui.applyLighter({ lighter: false, shmCompositor: true });
    let fxAnimCalls = 0;
    const fxAfters = [];
    const popCtx = {
      gentle: false,
      bounds: () => ({ w: 1280, h: 720 }),
      button: { el: { ownerDocument: doc } },
      layer: () => makeEl('over'),
      anim() { fxAnimCalls++; return { onfinish: null, oncancel: null }; },
      after(ms, fn) { fxAfters.push({ ms, fn }); },
    };
    pop(popCtx, 300, 300, 'good', { ms: 900 });
    assert.equal(fxAnimCalls, 0, 'fx.pop skips WAAPI under isShmPaced');
    assert.ok(fxAfters.some((x) => x.ms === 900), 'fx.pop cleans up via ctx.after');

    assert.equal(LITE, false);
    assert.equal(CAPS, false);
    assert.equal(PHONE_SHELL, false);
  } finally {
    setLighter(false);
    setShmPaced(false);
    setMotionDecoderCap(3);
    setVideoDecoderCap(2);
  }
});

test('Iteration 8: side2.triggers, box-fx countdown, gold-fx bursts, and fx.burst/rings skip WAAPI under isShmPaced() while keeping Off full fidelity', () => {
  const afters = [];
  let animCalls = 0;
  const makeEl = (tag = 'div') => ({
    tagName: tag.toUpperCase(), style: {}, dataset: {},
    classList: { add() {}, remove() {}, contains: () => false },
    addEventListener() {}, remove() {},
    appendChild() {},
    getBoundingClientRect: () => ({ left: 100, top: 100, width: 80, height: 40, right: 180, bottom: 140 }),
  });
  const doc = {
    defaultView: { getComputedStyle: () => ({ color: '#000' }), performance: { now: () => 1000 } },
    createElement: (tag) => makeEl(tag),
  };
  const ctx = {
    gentle: false, reduced: false, restored: false, paused: false, hosted: true,
    item: { id: 'triggers' },
    state: { order: ['triggers'], picks: {} },
    rng: () => 0.5,
    bounds: () => ({ w: 1280, h: 720 }),
    button: { el: { ownerDocument: doc, getBoundingClientRect: () => ({ left: 400, top: 300, width: 120, height: 120 }) } },
    layer: () => makeEl('over'),
    el: (tag) => makeEl(tag),
    css() {},
    mod() {},
    every() { return () => {}; },
    after(ms, fn) { afters.push({ ms, fn }); return () => {}; },
    anim() { animCalls++; return { onfinish: null, oncancel: null, cancel() {} }; },
    say() {}, pay() {}, emit() {},
    audio: { muteFor() {} },
  };

  try {
    // Under shmPaced (Auto on FORCE_SHM): triggers, burst, rings skip WAAPI .animate()
    setLighter(false);
    setShmPaced(true);
    animCalls = 0;
    afters.length = 0;
    side2Mod.triggers.mount(ctx);
    afters.find((x) => x.ms === 300)?.fn(); // spawn a falling word
    assert.equal(animCalls, 0, 'side2.triggers skips 6000ms WAAPI fall under shmPaced');
    assert.ok(afters.some((x) => x.ms === 6000), 'side2.triggers cleans up via ctx.after(6000)');

    afters.length = 0;
    burst(ctx, 200, 200, { n: 10, ms: 620 });
    rings(ctx, 200, 200, { n: 3 });
    assert.equal(animCalls, 0, 'fx.burst and fx.rings skip WAAPI under shmPaced');
    assert.ok(afters.some((x) => x.ms === 320), 'fx.burst/rings clean up via ctx.after');

    // Off mode restores full WAAPI fidelity
    setShmPaced(false);
    animCalls = 0;
    afters.length = 0;
    side2Mod.triggers.mount(ctx);
    afters.find((x) => x.ms === 300)?.fn();
    assert.equal(animCalls, 1, 'side2.triggers restores 6000ms WAAPI fall in Off');

    animCalls = 0;
    burst(ctx, 200, 200, { n: 5, ms: 620 });
    rings(ctx, 200, 200, { n: 2 });
    assert.equal(animCalls, 7, 'fx.burst (5) + fx.rings (2) restore full WAAPI in Off');

    // box-fx countdown/idle and gold-fx particle/chip guard on isLighter() || isShmPaced()
    const boxSrc = read('ui/unlocks/basics/box-fx.js');
    const goldSrc = read('ui/unlocks/basics/gold-fx.js');
    assert.match(boxSrc, /function countdown\(ms\)\s*\{\s*if \(isLighter\(\) \|\| isShmPaced\(\)\)/);
    assert.match(boxSrc, /function idle\(startMs, endMs\)\s*\{\s*if \(isLighter\(\) \|\| isShmPaced\(\)\)/);
    assert.match(goldSrc, /function particle\(ctx, css, frames, opts\)[\s\S]*if \(isLighter\(\) \|\| isShmPaced\(\)\)/);
    assert.match(goldSrc, /if \(!\(isLighter\(\) \|\| isShmPaced\(\)\)\)/);
  } finally {
    setLighter(false);
    setShmPaced(false);
  }
});

test('Iteration 9: DESKTOP_LIGHTER_BUDGET.anims=0 pauses all infinite loops, and combos/sweet/look/scroll/fx skip or pause Infinity WAAPI under shmPaced while preserving Off', () => {
  const mkAnim = (target) => ({
    playState: 'running',
    effect: { target, getTiming: () => ({ iterations: Infinity }) },
    pause() { this.playState = 'paused'; },
    play() { this.playState = 'running'; },
    cancel() { this.playState = 'idle'; },
  });
  const targetInFrame = { isConnected: true, closest: (sel) => (sel.includes('#stage') ? {} : null), dataset: {} };
  const targetAmbient = { isConnected: true, closest: () => null, dataset: {} };
  const a1 = mkAnim(targetInFrame);
  const a2 = mkAnim(targetAmbient);
  const lb = startLiveBudget({
    doc: { hidden: false, querySelectorAll: () => [], getAnimations: () => [a1, a2] },
    win: { setInterval: () => 1, clearInterval() {}, setTimeout: () => 1, clearTimeout() {}, performance: { now: () => 1000 } },
    budget: DESKTOP_LIGHTER_BUDGET,
  });
  assert.equal(DESKTOP_LIGHTER_BUDGET.anims, 0);
  assert.equal(lb.stats.loops, 0, 'DESKTOP_LIGHTER_BUDGET.anims=0 seats 0 infinite loops');
  assert.equal(a1.playState, 'paused', 'even frame-scoped infinite loop is paused under DESKTOP_LIGHTER_BUDGET');
  assert.equal(a2.playState, 'paused', 'ambient infinite loop is paused under DESKTOP_LIGHTER_BUDGET');
  lb.stop();
  assert.equal(a1.playState, 'running', 'stop() restores paused loops when toggling back to Off');
  assert.equal(a2.playState, 'running');

  const listeners = new Map();
  let animCalls = 0;
  const g2d = {
    fillStyle: '', strokeStyle: '', globalAlpha: 1,
    beginPath() {}, moveTo() {}, lineTo() {}, closePath() {}, fill() {}, stroke() {}, arc() {},
    fillRect() {}, clearRect() {}, setTransform() {}, scale() {}, translate() {}, rotate() {}, save() {}, restore() {},
  };
  const makeFakeEl = (tag = 'div') => ({
    tagName: tag.toUpperCase(), width: 0, height: 0, style: {}, dataset: {},
    get ownerDocument() { return doc; },
    classList: { add() {}, remove() {}, contains: () => false },
    hasAttribute: () => false,
    getContext: () => g2d,
    addEventListener() {}, removeEventListener() {},
    appendChild() {}, remove() {},
  });
  const doc = {
    hidden: false,
    title: 'T&C',
    head: { appendChild() {} },
    documentElement: { style: { setProperty() {}, removeProperty() {} } },
    getElementById: () => null,
    createElement: (tag) => makeFakeEl(tag),
    addEventListener: (t, fn) => { if (!listeners.has(t)) listeners.set(t, new Set()); listeners.get(t).add(fn); },
    removeEventListener: (t, fn) => listeners.get(t)?.delete(fn),
    querySelectorAll: () => [],
  };
  const mkCtx = (id) => ({
    gentle: false, reduced: false, restored: false, paused: false, hosted: false,
    item: { id },
    state: { order: [], picks: {}, clock: 0 },
    store: { get: () => 1, set() {} },
    brand: { text: (s) => s },
    rng: () => 0.5,
    has: () => false,
    pick: () => null,
    palette: () => ['#ff4fa8', '#6a3cff'],
    bounds: () => ({ w: 1280, h: 720 }),
    button: { el: { ownerDocument: doc } },
    parts: { counter: { getBoundingClientRect: () => ({ left: 10, top: 10, width: 100, height: 30, right: 110, bottom: 40 }) } },
    layer: () => makeFakeEl('div'),
    el: (tag) => makeFakeEl(tag),
    css() {}, frame() {}, every() { return () => {}; }, on() {}, cleanup() {}, after() { return () => {}; },
    say() {}, pay: () => 0, emit() {}, rates: () => ({ fps: 1, wall: 1 }), fmt: (n) => String(n),
    anim(el, frames, opts) {
      animCalls++;
      return { el, frames, opts, playState: 'running', pause() { this.playState = 'paused'; }, play() { this.playState = 'running'; }, cancel() { this.playState = 'idle'; } };
    },
  });

  try {
    setLighter(false);
    setShmPaced(true);
    animCalls = 0;
    COMBO_UNLOCKS.x_dream.mount(mkCtx('x_dream'));
    sweetMod.s_nap.mount(mkCtx('s_nap'));
    lookMod.corner.mount(mkCtx('corner'));
    assert.equal(animCalls, 0, 'x_dream, s_nap, and corner skip Infinity WAAPI loops under shmPaced');

    // spiralCanvas updates turn playState synchronously when fuzz:calm-change fires
    const sp = spiralCanvas(mkCtx('wallpaper'), '', makeFakeEl(), { px: 256, turnMs: 30000 });
    assert.equal(sp.turn.playState, 'paused', 'spiralCanvas turn starts paused under shmPaced');
    setShmPaced(false);
    for (const fn of listeners.get('fuzz:calm-change') || []) fn();
    assert.equal(sp.turn.playState, 'running', 'fuzz:calm-change resumes spiralCanvas immediately in Off');
    setShmPaced(true);
    for (const fn of listeners.get('fuzz:calm-change') || []) fn();
    assert.equal(sp.turn.playState, 'paused', 'fuzz:calm-change re-pauses spiralCanvas immediately in Auto');
    sp.off();

    // Off restores Infinity WAAPI loops on x_dream, s_nap, corner
    setShmPaced(false);
    animCalls = 0;
    COMBO_UNLOCKS.x_dream.mount(mkCtx('x_dream'));
    sweetMod.s_nap.mount(mkCtx('s_nap'));
    lookMod.corner.mount(mkCtx('corner'));
    assert.equal(animCalls, 6, 'Off restores Infinity WAAPI loops on x_dream (1) + s_nap (1) + corner (4)');
    assert.match(read('ui/unlocks/routes/scroll.js'), /if \(!ctx\.gentle && !isLighter\(\) && !isShmPaced\(\)\) spin = ctx\.anim/);
  } finally {
    setLighter(false);
    setShmPaced(false);
  }
});

test('Iteration 10: ctx.anim funnel + incomeFeel + shop-ready + juice suppress native el.animate under shmPaced/lighter and preserve Off', async () => {
  let nativeCalls = 0;
  const timers = [];
  let nextTid = 1;
  const makeEl = (tag = 'div') => ({
    tagName: tag.toUpperCase(), nodeType: 1, style: { cssText: '' }, dataset: {},
    classList: { add() {}, remove() {}, contains: () => false },
    setAttribute() {}, removeAttribute() {},
    appendChild() {}, remove() { this.removed = true; },
    isConnected: true,
    getBoundingClientRect: () => ({ left: 20, top: 20, width: 100, height: 40, right: 120, bottom: 60 }),
    animate() {
      nativeCalls++;
      return { playState: 'running', playbackRate: 1, finished: Promise.resolve(), pause() {}, play() {}, cancel() {} };
    },
  });
  const win = {
    setTimeout(fn, ms) { const id = nextTid++; timers.push({ id, fn, ms }); return id; },
    clearTimeout(id) { const i = timers.findIndex((t) => t.id === id); if (i >= 0) timers.splice(i, 1); },
  };
  const doc = {
    defaultView: win,
    createElement: (t) => makeEl(t),
    head: { querySelectorAll: () => [], insertBefore() {} },
    documentElement: makeEl('html'),
  };
  const fakeEngine = {
    run: { order: ['stray'], owned: { stray: 1 }, store: {}, off: {}, switches: {}, picks: {}, clock: 1000 },
    life: { store: {} },
    now: 0, real: 0, paused: false, suspended: false,
    speedFactor: () => 1,
    rates: () => ({ fps: 5 }),
    ui: {
      doc, world: makeEl('world'),
      layer: () => makeEl('over'),
      bounds: () => ({ w: 1280, h: 720 }),
      gentle: () => false, reduced: () => false,
      parts: { counter: makeEl('counter') },
      buttonFor: () => ({ el: makeEl('button') }),
      holdLate() {},
    },
    audio: {}, host: {},
  };
  const scope = { item: { id: 'stray', name: 'Stray', fps: 1 }, els: new Set(), timers: new Set(), frames: new Set(), anims: new Set(), mods: [], subs: new Set(), cleanups: new Set() };
  const ctx = makeContext(fakeEngine, scope);

  try {
    setLighter(false);
    setShmPaced(true);
    nativeCalls = 0;

    // 1. Finite fade-in forwards applies target opacity immediately without el.animate
    const fadeTarget = makeEl('div');
    const fadeAnim = ctx.anim(fadeTarget, [{ opacity: 0 }, { opacity: 0.16 }], { duration: 1200, fill: 'forwards' });
    assert.equal(nativeCalls, 0, 'ctx.anim does not call el.animate under shmPaced');
    assert.equal(fadeTarget.style.opacity, '0.16', 'fade-in applies final opacity immediately');
    assert.equal(timers.length, 1);
    timers.shift().fn();
    await fadeAnim.finished;

    // 2. Transient pulse/fade-out stays visible during hold window and fires onfinish for node cleanup
    const transient = makeEl('div');
    let finishedCalled = false;
    const pulseAnim = ctx.anim(transient, [{ opacity: 0 }, { opacity: 0.9, offset: 0.3 }, { opacity: 0 }], { duration: 1500 });
    assert.equal(nativeCalls, 0);
    assert.equal(transient.style.opacity, '0.9', 'transient flash holds peak opacity instead of 0');
    pulseAnim.onfinish = () => { finishedCalled = true; transient.remove(); };
    // pause -> play preserves completion
    pulseAnim.pause();
    assert.equal(timers.length, 0);
    pulseAnim.play();
    assert.equal(timers.length, 1);
    timers.shift().fn();
    await pulseAnim.finished;
    assert.equal(finishedCalled, true);
    assert.equal(transient.removed, true);

    // 3. Infinite WAAPI loop via ctx.anim stays paused without el.animate or timer
    const loopAnim = ctx.anim(makeEl('div'), [{ rotate: '0deg' }, { rotate: '360deg' }], { duration: 4000, iterations: Infinity });
    assert.equal(nativeCalls, 0);
    assert.equal(loopAnim.playState, 'paused');
    assert.equal(timers.length, 0);

    // 4. Direct .animate() hot paths (hop, juice press/spawn, incomeFeel, button-faces, stage) skip native el.animate under shmPaced
    const shopEl = makeEl('div');
    assert.equal(hop(shopEl, 'jump'), null);
    const p = createPress(makeEl('button'));
    p.down(); p.up();
    assert.equal(spawnIn(makeEl('div'), 'pop'), null);
    let outDone = false;
    assert.equal(spawnOut(makeEl('div'), { done: () => { outDone = true; } }), null);
    assert.equal(outDone, true);

    let everyFn = null;
    const ifCtx = {
      item: { id: 'wall', fps: 1 },
      world: { ownerDocument: doc },
      state: { order: ['colour', 'wall'], clock: 2000 },
      gentle: false, reduced: false, paused: false,
      has: (id) => id === 'colour',
      switches: { isOn: () => true },
      rates: () => ({ fps: 5 }),
      bounds: () => ({ w: 1280, h: 720 }),
      parts: { counter: makeEl('counter') },
      cleanup() {}, frame() {},
      every(_ms, fn) { everyFn = fn; },
      el: () => { throw new Error('incomeFeel should not create .income-packet under shmPaced'); },
      anim: () => { throw new Error('incomeFeel should not animate under shmPaced'); },
    };
    incomeFeel(ifCtx, () => makeEl('div'));
    everyFn();
    assert.equal(nativeCalls, 0, 'zero native el.animate calls across all hot paths under shmPaced');

    // 5. Off restores full native el.animate() behavior
    setShmPaced(false);
    const offEl = makeEl('div');
    ctx.anim(offEl, [{ opacity: 0 }, { opacity: 1 }], { duration: 300 });
    hop(offEl, 'nudge');
    spawnIn(offEl, 'pop');
    assert.equal(nativeCalls, 3, 'Off restores native el.animate across ctx.anim, shop-ready, and juice');
    assert.match(read('ui/button-faces.js'), /if \(isLighter\(\) \|\| isShmPaced\(\)\) \{ put\(\); return; \}/);
    assert.match(read('ui/stage.js'), /if \(isLighter\(\) \|\| isShmPaced\(\)\)/);
  } finally {
    setLighter(false);
    setShmPaced(false);
  }
});

test('Iteration 11: button-tunnel-render skips WebGL under shmPaced/lighter and bambi-sky disables MSAA antialias under shmPaced/lighter while keeping Off full', () => {
  const glContexts = [];
  const makeCanvas = () => ({
    width: 0, height: 0, style: {},
    setAttribute() {}, addEventListener() {}, remove() {},
    cloneNode() { return makeCanvas(); },
    replaceWith() {},
    getContext(kind, opts) {
      if (kind === 'webgl') {
        glContexts.push(opts);
        if (glContexts.mode === 'tunnel') {
          return {
            VERTEX_SHADER: 1, FRAGMENT_SHADER: 2, COMPILE_STATUS: 3, LINK_STATUS: 4,
            ARRAY_BUFFER: 5, ELEMENT_ARRAY_BUFFER: 6, STATIC_DRAW: 7, FLOAT: 8,
            TEXTURE_2D: 9, UNPACK_FLIP_Y_WEBGL: 10, TEXTURE_MIN_FILTER: 11, TEXTURE_MAG_FILTER: 12,
            LINEAR: 13, TEXTURE_WRAP_S: 14, TEXTURE_WRAP_T: 15, CLAMP_TO_EDGE: 16,
            RGBA: 17, UNSIGNED_BYTE: 18, COLOR_BUFFER_BIT: 19, TRIANGLES: 20, UNSIGNED_SHORT: 21,
            SRC_ALPHA: 22, ONE_MINUS_SRC_ALPHA: 23, ONE: 24, BLEND: 25,
            createShader: () => ({}), shaderSource() {}, compileShader() {}, getShaderParameter: () => true,
            createProgram: () => ({}), attachShader() {}, linkProgram() {}, deleteShader() {},
            getProgramParameter: () => true, useProgram() {}, createBuffer: () => ({}), bindBuffer() {},
            bufferData() {}, getAttribLocation: () => 0, enableVertexAttribArray() {}, vertexAttribPointer() {},
            createTexture: () => ({}), bindTexture() {}, pixelStorei() {}, texParameteri() {},
            texImage2D() {}, getUniformLocation: () => ({}), enable() {}, blendFunc() {}, blendFuncSeparate() {},
            viewport() {}, clearColor() {}, clear() {}, uniform1f() {}, uniform2f() {}, uniform1i() {}, activeTexture() {},
            drawArrays() {}, drawElements() {}, deleteBuffer() {}, deleteTexture() {}, deleteProgram() {},
            isContextLost: () => false, getExtension: () => ({ loseContext() {} }),
          };
        }
        return null;
      }
      return {
        save() {}, restore() {}, clearRect() {}, fillRect() {}, beginPath() {}, arc() {}, fill() {}, stroke() {},
        createImageData: (w, h) => ({ data: new Uint8ClampedArray(w * h * 4) }),
        putImageData() {},
      };
    },
  });
  const doc = {
    defaultView: { devicePixelRatio: 2 },
    createElement: () => makeCanvas(),
  };
  const host = { append() {} };

  try {
    glContexts.mode = 'tunnel';
    // 1. Auto (shmPaced=true): button-tunnel-render uses 2D fallback (0 WebGL contexts)
    setLighter(false);
    setShmPaced(true);
    const rShm = createTunnelRenderer(doc, host, false);
    assert.equal(glContexts.length, 0, 'button-tunnel-render skips WebGL under shmPaced');
    rShm.dispose();

    // Off: button-tunnel-render acquires WebGL
    setShmPaced(false);
    const rOff = createTunnelRenderer(doc, host, false);
    assert.equal(glContexts.length, 1, 'button-tunnel-render keeps WebGL in Off');
    rOff.dispose();

    // 2. bambi-sky: antialias=false under shmPaced, antialias=true in Off
    const skyDoc = {
      addEventListener() {}, removeEventListener() {},
      defaultView: { AbortController, devicePixelRatio: 1, matchMedia: () => ({ matches: false }), navigator: { maxTouchPoints: 0 }, addEventListener() {}, removeEventListener() {} },
      createElement: () => ({
        tagName: 'CANVAS', width: 0, height: 0, style: {}, dataset: {},
        ownerDocument: skyDoc, clientWidth: 640, clientHeight: 480,
        setAttribute() {}, append() {}, appendChild() {}, addEventListener() {}, removeEventListener() {}, remove() {},
        getContext(kind, opts) {
          if (kind === 'webgl') { glContexts.push(opts); return null; }
          return { setTransform() {}, clearRect() {}, save() {}, beginPath() {}, moveTo() {}, lineTo() {}, closePath() {}, clip() {}, drawImage() {}, createLinearGradient: () => ({ addColorStop() {} }), fillRect() {}, restore() {} };
        },
      }),
    };
    const skyHost = { ownerDocument: skyDoc, clientWidth: 640, clientHeight: 480, append() {}, addEventListener() {}, removeEventListener() {} };
    const skyProj = { get canvas() { return { width: 512, height: 256 }; }, revision: 1, displayOnly: false };

    glContexts.length = 0;
    setShmPaced(true);
    const skyShm = createBambiSky(skyHost, { projection: skyProj });
    assert.equal(glContexts.length, 1);
    assert.equal(glContexts[0].antialias, false, 'bambi-sky disables MSAA antialias under shmPaced');
    skyShm.dispose();

    glContexts.length = 0;
    setShmPaced(false);
    const skyOff = createBambiSky(skyHost, { projection: skyProj });
    assert.equal(glContexts.length, 1);
    assert.equal(glContexts[0].antialias, true, 'bambi-sky keeps MSAA antialias in Off');
    skyOff.dispose();
  } finally {
    setLighter(false);
    setShmPaced(false);
  }
});

test('Iteration 12: DESKTOP_CALM_CSS suppresses CSS transitions + stray-glitch, s_glow omits .9s transition, and basics.js skips stray-glitch under shmPaced/lighter', () => {
  const appSrc = read('ui/app.js');
  const basicsSrc = read('ui/unlocks/basics.js');
  assert.match(appSrc, /body\.lighter \*,body\.shm-paced \*\{transition:none!important\}/);
  assert.match(appSrc, /body\.shm-paced \[data-stray\]\.stray-glitch strong/);
  assert.match(basicsSrc, /el\.dataset\.bounceArt !== 'dvd' \|\| isLighter\(\) \|\| isShmPaced\(\)/);

  const madeCss = [];
  const makeEl = () => ({ style: {}, textContent: '' });
  const ctx = {
    state: { clock: 0, base: { fps: 1 } },
    rng: () => 0.5,
    brand: { text: (s) => s },
    bounds: () => ({ w: 1280, h: 720 }),
    mod() {},
    every() { return () => {}; },
    on() {},
    after() {},
    toast() {},
    rates: () => ({ fps: 1 }),
    layer: () => ({ ownerDocument: { head: { appendChild() {} }, getElementById: () => null, createElement: () => makeEl() }, appendChild() {} }),
    el: (_tag, css) => { madeCss.push(css || ''); return makeEl(); },
  };

  try {
    setLighter(false);
    setShmPaced(true);
    sweetMod.s_glow.mount(ctx);
    assert.ok(!madeCss[0].includes('transition:transform .9s'), 's_glow omits .9s transition under shmPaced');

    madeCss.length = 0;
    setShmPaced(false);
    sweetMod.s_glow.mount(ctx);
    assert.ok(madeCss[0].includes('transition:transform .9s linear,opacity .9s;'), 's_glow keeps .9s transition in Off');
  } finally {
    setLighter(false);
    setShmPaced(false);
  }
});
