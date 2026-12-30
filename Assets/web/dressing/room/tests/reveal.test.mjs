// Visibility transitions while maybeReveal() / smoothFrames() is in flight (../room.js).
// Run: node --test Assets/web/dressing/room/tests/reveal.test.mjs
import test from 'node:test';
import assert from 'node:assert/strict';
import { registerHooks } from 'node:module';

const bootUrl = new URL('../boot.js', import.meta.url).href;
const shopUrl = new URL('../shop.js', import.meta.url).href;

const stage = { current: null };

registerHooks({
  load(url, context, nextLoad) {
    if (url === bootUrl) {
      return {
        format: 'module',
        shortCircuit: true,
        source: `
          export const TINTS = [];
          export const HAIR_PRESETS = [{ id: 'black', label: 'Black', hex: '#111111' }];
          export const EYE_PRESETS = [{ id: 'blue', label: 'Blue', hex: '#3366cc' }];
          export const START_OUTFIT = 'pinup';
          export const timeline = [];
          export const mark = () => 0;
          export const breath = () => Promise.resolve();
          export async function bootStage() { return globalThis.__TEST_STAGE__.current; }
        `,
      };
    }
    if (url === shopUrl) {
      return {
        format: 'module',
        shortCircuit: true,
        source: `
          export function createShop() {
            return {
              ready: Promise.resolve(),
              known: false,
              savesFor: false,
              goalElsewhere: false,
              signedIn: false,
              prime: false,
              sp: 0,
              onChange() {},
              refresh: async () => {},
              mayKeep: () => true,
              owns: () => true,
              isOwned: () => true,
              isSold: () => false,
              locked: () => false,
              canBuy: () => false,
              primeOnly: () => false,
              priceOf: () => 0,
              label: () => null,
              setLabel: () => null,
              buyAll: async () => ({ ok: true }),
              saveFor: async () => ({ ok: true }),
              row: () => null,
              goalId: () => null,
            };
          }
          export const refusalText = () => '';
        `,
      };
    }
    return nextLoad(url, context);
  },
});

function makeEl(tag = 'div') {
  const classes = new Set();
  const listeners = new Map();
  const children = [];
  return {
    tagName: tag.toUpperCase(),
    className: '',
    hidden: false,
    disabled: false,
    innerHTML: '',
    textContent: '',
    title: '',
    width: 800,
    height: 600,
    clientWidth: 800,
    clientHeight: 600,
    children,
    dataset: {},
    style: { setProperty() {} },
    classList: {
      add: (...c) => c.forEach((x) => classes.add(x)),
      remove: (...c) => c.forEach((x) => classes.delete(x)),
      toggle: (c, on) => (on ? classes.add(c) : classes.delete(c)),
      contains: (c) => classes.has(c),
    },
    setAttribute() {},
    append(...kids) { for (const k of kids) if (k && typeof k === 'object') children.push(k); },
    replaceChildren(...kids) { children.length = 0; this.append(...kids); },
    querySelectorAll: () => [],
    remove() {},
    addEventListener(type, fn) {
      if (!listeners.has(type)) listeners.set(type, []);
      listeners.get(type).push(fn);
    },
    dispatch(type, ev = {}) {
      for (const fn of listeners.get(type) || []) fn(ev);
    },
  };
}

async function flushMicrotasks(rounds = 80) {
  for (let i = 0; i < rounds; i++) await Promise.resolve();
}

async function loadRoomHarness(t, tag) {
  t.mock.timers.enable({ apis: ['setTimeout'] });
  const elements = new Map();
  const getEl = (id) => {
    if (!elements.has(id)) elements.set(id, makeEl());
    return elements.get(id);
  };
  const docListeners = new Map();
  const winListeners = new Map();
  const body = makeEl('body');
  const rafQueue = [];
  let rafId = 0;
  let hostListener = null;
  const sent = [];

  const doc = {
    body,
    visibilityState: 'visible',
    getElementById: getEl,
    createElement: (tagName) => makeEl(tagName),
    querySelector: () => null,
    querySelectorAll: () => [],
    addEventListener(type, fn) {
      if (!docListeners.has(type)) docListeners.set(type, []);
      docListeners.get(type).push(fn);
    },
    setVisibility(state) {
      this.visibilityState = state;
      for (const fn of docListeners.get('visibilitychange') || []) fn({ type: 'visibilitychange' });
    },
  };

  const win = {
    addEventListener(type, fn) {
      if (!winListeners.has(type)) winListeners.set(type, []);
      winListeners.get(type).push(fn);
    },
    chrome: {
      webview: {
        postMessage(m) { sent.push(m); },
        addEventListener(type, fn) { if (type === 'message') hostListener = fn; },
        removeEventListener() {},
      },
    },
  };

  const runLog = [];
  let running = false;
  stage.current = {
    manifest: { outfits: [], hair: [], morphs: { body: [], face: [] } },
    hairIndex: { items: [], defaults: {} },
    wearIndex: { items: [], sets: [] },
    scene: { getObjectByName: () => null },
    controls: { addEventListener() {} },
    hooks: { add() {} },
    cam: { current: () => 'looks', go() {}, moving: () => false },
    morphs: { hasMorph: () => false, getMorph: () => 0, setMorph() {} },
    parts: {
      outfits: () => [],
      tintable: () => [],
      wearSet() {},
      setTint() {},
    },
    look: {
      setSkinTone() {},
      setNails() {},
      setLips() {},
      setBlush() {},
      setEyeshadow() {},
      setHairColor() {},
      setEyeColor() {},
      resetEyes() {},
    },
    addons: {
      hair: () => null,
      wear: () => [],
      loaded: () => ({ wear: [] }),
      tintable: () => false,
      setHair: async () => {},
      setWear: async () => {},
      setTint() {},
      preload: async () => {},
    },
    life: { setEmotion() {}, act() {}, giggle: () => null, playEmote() {}, sounds: () => ({}) },
    run(on) {
      on = !!on;
      running = on;
      runLog.push(on);
    },
    upload: async () => {},
    settle: async () => {},
    settleHeels() {},
    drawOnce() {},
    gpuIdle: async () => {},
    snapAsync: async () => null,
    turn() {},
    turning: () => false,
    zoomK: () => 1,
  };

  const prev = {
    __TEST_STAGE__: globalThis.__TEST_STAGE__,
    window: globalThis.window,
    document: globalThis.document,
    location: globalThis.location,
    matchMedia: globalThis.matchMedia,
    ResizeObserver: globalThis.ResizeObserver,
    Audio: globalThis.Audio,
    requestAnimationFrame: globalThis.requestAnimationFrame,
    CSS: globalThis.CSS,
    localStorage: globalThis.localStorage,
  };

  globalThis.__TEST_STAGE__ = stage;
  globalThis.window = win;
  globalThis.document = doc;
  globalThis.location = { search: '?reveal=core' };
  globalThis.matchMedia = () => ({ matches: false });
  globalThis.ResizeObserver = class { observe() {} };
  globalThis.Audio = class { cloneNode() { return { play: () => Promise.resolve() }; } };
  globalThis.requestAnimationFrame = (fn) => { const id = ++rafId; rafQueue.push({ id, fn }); return id; };
  globalThis.CSS = { escape: (s) => s };
  globalThis.localStorage = { getItem: () => null, setItem() {} };

  t.after(() => {
    for (const [k, v] of Object.entries(prev)) {
      if (v === undefined) delete globalThis[k];
      else globalThis[k] = v;
    }
  });

  await import(`../room.js?test=${tag}`);
  await flushMicrotasks();

  return {
    doc,
    sent,
    runLog,
    isRunning: () => running,
    sendInit: () => hostListener?.({ data: { type: 'init', gentle: false, look: null } }),
    sendPause: (on) => hostListener?.({ data: { type: 'pause', on } }),
    stepRaf(timestamp) {
      const batch = rafQueue.splice(0, rafQueue.length);
      for (const item of batch) item.fn(timestamp);
    },
    tickTimers: (ms) => t.mock.timers.tick(ms),
  };
}

test('visibilitychange hidden->visible during smoothFrames keeps the loop running and finishes reveal cleanly', async (t) => {
  const h = await loadRoomHarness(t, 'hidden-visible-mid-reveal');
  h.sendInit();
  await flushMicrotasks();

  // maybeReveal() has entered smoothFrames() and started the render loop.
  assert.equal(h.isRunning(), true);
  assert.equal(h.doc.body.dataset.ready, undefined);

  // Page hides during smoothFrames(): loop pauses immediately.
  h.doc.setVisibility('hidden');
  assert.equal(h.isRunning(), false);

  // Page becomes visible again while still inside smoothFrames() (revealing === true, revealed === false):
  // syncRun() must resume the render loop immediately rather than leaving it stopped.
  h.doc.setVisibility('visible');
  assert.equal(h.isRunning(), true);

  // Complete smoothFrames() with 7 fast rAF ticks (6 deltas < 24 ms).
  for (let i = 0; i < 7; i++) {
    h.stepRaf(100 + i * 16);
    await flushMicrotasks();
  }

  assert.equal(h.doc.body.dataset.ready, '1');
  assert.equal(h.isRunning(), true);
  assert.equal(h.runLog.at(-1), true);

  // Drain trailing UI hint/card timers cleanly under mocked timers.
  h.tickTimers(5000);
});

test('staying hidden past smoothFrames timeout aborts reveal and resumes cleanly when visible again', async (t) => {
  const h = await loadRoomHarness(t, 'stay-hidden-past-timeout');
  h.sendInit();
  await flushMicrotasks();
  assert.equal(h.isRunning(), true);

  // Hide during smoothFrames() and stay hidden until the 1500 ms smoothFrames fallback fires.
  h.doc.setVisibility('hidden');
  assert.equal(h.isRunning(), false);
  h.tickTimers(1500);
  await flushMicrotasks();

  assert.equal(h.isRunning(), false);
  assert.equal(h.doc.body.dataset.ready, undefined);

  // Returning to visible re-enters maybeReveal() and completes reveal cleanly.
  h.doc.setVisibility('visible');
  await flushMicrotasks();
  assert.equal(h.isRunning(), true);

  for (let i = 0; i < 7; i++) {
    h.stepRaf(200 + i * 16);
    await flushMicrotasks();
  }

  assert.equal(h.doc.body.dataset.ready, '1');
  assert.equal(h.isRunning(), true);
  h.tickTimers(5000);
});

test('host pause->resume during smoothFrames keeps the loop running and finishes reveal cleanly', async (t) => {
  const h = await loadRoomHarness(t, 'host-pause-mid-reveal');
  h.sendInit();
  await flushMicrotasks();
  assert.equal(h.isRunning(), true);

  h.sendPause(true);
  assert.equal(h.isRunning(), false);

  h.sendPause(false);
  assert.equal(h.isRunning(), true);

  for (let i = 0; i < 7; i++) {
    h.stepRaf(300 + i * 16);
    await flushMicrotasks();
  }

  assert.equal(h.doc.body.dataset.ready, '1');
  assert.equal(h.isRunning(), true);
  h.tickTimers(5000);
});
