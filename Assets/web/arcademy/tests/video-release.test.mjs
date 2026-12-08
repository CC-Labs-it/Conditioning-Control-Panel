import test from 'node:test';
import assert from 'node:assert/strict';

import { mediaEl, createTimers, liveVideoCount, resetVideoBudget } from '../engine/util.js';
import { createMediaBroker } from '../emi/takeover.js';
import { paintFace, createMontage, releaseVideo } from '../games/instant-recall/montage.js';
import misdirection, { setTimeScale as setMdTimeScale } from '../games/misdirection/index.js';
import anomaly, { setTimeScale as setAnTimeScale } from '../games/anomaly/index.js';
import dejaVu from '../games/deja-vu/index.js';

function createFakeDom() {
  const videos = [];
  function makeNode(tag) {
    const attrs = new Map();
    const listeners = new Map();
    const classes = new Set();
    const styles = new Map();
    const children = [];
    const ops = [];
    let srcVal = '';
    const node = {
      tagName: String(tag).toUpperCase(),
      parentNode: null,
      children,
      childNodes: children,
      ops,
      attrs,
      listeners,
      throwOnPause: false,
      style: {
        setProperty(k, v) { styles.set(k, String(v)); },
        removeProperty(k) { styles.delete(k); },
        getPropertyValue(k) { return styles.get(k) || ''; },
      },
      classList: {
        add(...cs) { for (const c of cs) if (c) classes.add(c); },
        remove(...cs) { for (const c of cs) classes.delete(c); },
        toggle(c, on) { if (on === undefined) { if (classes.has(c)) classes.delete(c); else classes.add(c); } else if (on) classes.add(c); else classes.delete(c); },
        contains(c) { return classes.has(c); },
      },
      get className() { return Array.from(classes).join(' '); },
      set className(v) { classes.clear(); for (const c of String(v || '').split(/\s+/)) if (c) classes.add(c); },
      get textContent() { return ''; },
      set textContent(v) {
        if (v === '') {
          for (const c of children) c.parentNode = null;
          children.length = 0;
        }
      },
      get firstChild() { return children[0] || null; },
      get src() { return srcVal; },
      set src(v) {
        srcVal = String(v);
        attrs.set('src', srcVal);
        ops.push('src=' + srcVal);
      },
      setAttribute(k, v) {
        attrs.set(k, String(v));
        if (k === 'src') { srcVal = String(v); ops.push('setAttribute:src=' + srcVal); }
      },
      getAttribute(k) { return attrs.has(k) ? attrs.get(k) : null; },
      removeAttribute(k) {
        attrs.delete(k);
        if (k === 'src') { srcVal = ''; ops.push('removeAttribute:src'); }
      },
      appendChild(c) {
        if (c.parentNode && c.parentNode.removeChild) c.parentNode.removeChild(c);
        c.parentNode = node;
        children.push(c);
        return c;
      },
      insertBefore(c, ref) {
        if (c.parentNode && c.parentNode.removeChild) c.parentNode.removeChild(c);
        c.parentNode = node;
        const i = children.indexOf(ref);
        if (i >= 0) children.splice(i, 0, c);
        else children.push(c);
        return c;
      },
      replaceChild(next, cur) {
        const i = children.indexOf(cur);
        if (i < 0) return node.appendChild(next);
        cur.parentNode = null;
        next.parentNode = node;
        children[i] = next;
        return cur;
      },
      removeChild(c) {
        const i = children.indexOf(c);
        if (i >= 0) children.splice(i, 1);
        c.parentNode = null;
        return c;
      },
      remove() {
        ops.push('remove');
        if (node.parentNode) node.parentNode.removeChild(node);
      },
      addEventListener(ev, fn) {
        if (!listeners.has(ev)) listeners.set(ev, []);
        listeners.get(ev).push(fn);
      },
      removeEventListener(ev, fn) {
        const arr = listeners.get(ev);
        if (!arr) return;
        const i = arr.indexOf(fn);
        if (i >= 0) arr.splice(i, 1);
      },
      dispatch(ev, payload) {
        for (const fn of (listeners.get(ev) || []).slice()) fn(payload || {});
      },
      querySelector(sel) { return node.querySelectorAll(sel)[0] || null; },
      querySelectorAll(sel) {
        const wantTag = String(sel || '').toUpperCase();
        const out = [];
        const walk = (n) => {
          for (const c of n.children || []) {
            if (wantTag === c.tagName || (sel.startsWith('.') && c.classList.contains(sel.slice(1)))) out.push(c);
            walk(c);
          }
        };
        walk(node);
        return out;
      },
      focus() {},
      getBoundingClientRect() { return { left: 0, top: 0, width: 800, height: 600 }; },
    };
    if (node.tagName === 'VIDEO') {
      node.pause = () => {
        ops.push('pause');
        if (node.throwOnPause) throw new Error('detached');
      };
      node.play = () => {
        ops.push('play');
        return Promise.resolve();
      };
      node.load = () => {
        ops.push('load');
      };
      videos.push(node);
    }
    return node;
  }

  const head = makeNode('head');
  const body = makeNode('body');
  const documentElement = makeNode('html');
  const doc = {
    head,
    body,
    documentElement,
    hidden: false,
    createElement: makeNode,
    getElementById: () => null,
    addEventListener() {},
    removeEventListener() {},
    dispatchEvent() {},
  };
  return { doc, videos, makeNode };
}

function withFakeDom(fn) {
  const prevDoc = globalThis.document;
  const prevWin = globalThis.window;
  const dom = createFakeDom();
  globalThis.document = dom.doc;
  globalThis.window = {
    addEventListener() {},
    removeEventListener() {},
    matchMedia: () => ({ matches: false }),
    innerWidth: 1280,
    innerHeight: 720,
  };
  const restore = () => {
    if (prevDoc === undefined) delete globalThis.document;
    else globalThis.document = prevDoc;
    if (prevWin === undefined) delete globalThis.window;
    else globalThis.window = prevWin;
  };
  try {
    const res = fn(dom);
    if (res && typeof res.then === 'function') return res.finally(restore);
    restore();
    return res;
  } catch (e) {
    restore();
    throw e;
  }
}

function assertReleased(video, label) {
  const iPause = video.ops.indexOf('pause');
  const iRm = video.ops.indexOf('removeAttribute:src');
  const iLoad = video.ops.lastIndexOf('load');
  assert.ok(iPause >= 0, `${label}: expected pause(), got ${JSON.stringify(video.ops)}`);
  assert.ok(iRm >= 0, `${label}: expected removeAttribute('src'), got ${JSON.stringify(video.ops)}`);
  assert.ok(iLoad > iRm, `${label}: expected load() after removeAttribute('src'), got ${JSON.stringify(video.ops)}`);
  assert.equal(video.getAttribute('src'), null, `${label}: src attribute must be cleared`);
}

function makeGameCtx(doc, poolNext) {
  const root = doc.createElement('div');
  const noop = () => {};
  const pool = {
    next: poolNext,
    markBroken: noop,
    release: noop,
    onReady: () => noop,
    warmManifest: noop,
    warmCursor: noop,
  };
  return {
    root,
    dev: false,
    hideTutorial: true,
    audioAudible: false,
    platform: { isTouch: false, coarse: false, reduced: false },
    settings: { reducedMotion: false, motionLevel: 2 },
    gameSettings: {},
    lexicon: (k, fb) => (fb == null ? k : fb),
    log: noop,
    sfx: noop,
    endClass: noop,
    assets: { claim: () => Promise.resolve(pool), catalog: () => ({ remoteMediaEnabled: false }) },
    engine: {
      fire: noop,
      sustain: () => ({ stop: noop, retune: noop }),
      stop: noop,
      stopAll: noop,
      caps: () => ({ bgIntensity: 0, flashOpacity: 0 }),
    },
    ceremonies: { streakMeter: noop, stamp: noop, confetti: noop },
    mood: { note: noop, hold: noop },
    peek: { holding: false, hold: noop, release: noop, bind: () => noop },
    store: { gameMeta: () => ({ howtoTiers: [1, 2, 3, 4] }), mergeGameMeta: noop },
  };
}

test('engine/util forgetVideo releases decoder on timers.release and timers.kill, even if pause throws', () => {
  withFakeDom(({ doc }) => {
    resetVideoBudget();
    const parent = doc.createElement('div');
    const timers = createTimers();

    const v1 = mediaEl('https://example.test/clip1.mp4');
    parent.appendChild(v1);
    timers.own(v1);
    assert.equal(liveVideoCount(), 1);

    timers.release(v1);
    assert.equal(liveVideoCount(), 0);
    assertReleased(v1, 'timers.release');
    assert.equal(v1.parentNode, null);

    const v2 = mediaEl('https://example.test/clip2.webm');
    v2.throwOnPause = true;
    const img = mediaEl('https://example.test/still.jpg');
    parent.appendChild(v2);
    parent.appendChild(img);
    timers.own(v2);
    timers.own(img);
    assert.equal(liveVideoCount(), 1);

    timers.kill();
    assert.equal(liveVideoCount(), 0);
    assertReleased(v2, 'timers.kill with throwing pause');
    assert.equal(v2.parentNode, null);
    assert.equal(img.parentNode, null);
    timers.dispose();
  });
});

test('emi/takeover createMediaBroker releases video with removeAttribute+load instead of src=""', async () => {
  const dom = createFakeDom();
  const broker = createMediaBroker({
    doc: dom.doc,
    settings: { localAssets: { gifs: ['https://example.test/clip.mp4'], stills: [] } },
    rand: () => 0,
  });

  const pickP = broker.pick({ still: false, budgetMs: 500 });
  assert.equal(dom.videos.length, 1);
  const v = dom.videos[0];
  v.dispatch('loadeddata');

  const item = await pickP;
  assert.ok(item, 'expected picked item');
  item.release();

  assertReleased(v, 'takeover item.release');
  assert.ok(!v.ops.includes('src='), `must not assign src="", got ${JSON.stringify(v.ops)}`);
  assert.ok(v.ops.includes('remove'), 'expected remove()');
  broker.destroy();
});

test('emi/takeover createMediaBroker releases video that misses load deadline and ignores late loadeddata', async () => {
  const dom = createFakeDom();
  const broker = createMediaBroker({
    doc: dom.doc,
    settings: { localAssets: { gifs: ['https://example.test/slow.mp4'], stills: [] } },
    rand: () => 0,
  });

  const item = await broker.pick({ still: false, budgetMs: 120 });
  assert.equal(item, null);
  assert.equal(dom.videos.length, 1);
  const v = dom.videos[0];
  assertReleased(v, 'takeover timed-out video');

  const playsBefore = v.ops.filter((op) => op === 'play').length;
  v.dispatch('loadeddata');
  const playsAfter = v.ops.filter((op) => op === 'play').length;
  assert.equal(playsAfter, playsBefore, 'late loadeddata must not call play()');
  broker.destroy();
});

test('emi/takeover createMediaBroker releases video on error', async () => {
  const dom = createFakeDom();
  const broker = createMediaBroker({
    doc: dom.doc,
    settings: { localAssets: { gifs: ['https://example.test/bad.mp4'], stills: [] } },
    rand: () => 0,
  });

  const pickP = broker.pick({ still: false, budgetMs: 500 });
  assert.equal(dom.videos.length, 1);
  const v = dom.videos[0];
  v.dispatch('error');

  const item = await pickP;
  assert.equal(item, null);
  assertReleased(v, 'takeover errored video');
  broker.destroy();
});

test('instant-recall montage paintFace and destroy release video decoders', async () => {
  await withFakeDom(async ({ doc, videos }) => {
    const face = doc.createElement('div');
    const v1 = paintFace(face, 'https://example.test/a.mp4');
    assert.equal(v1.tagName, 'VIDEO');

    // Swapping video to still releases the old video before removing it.
    const img = paintFace(face, 'https://example.test/b.jpg');
    assert.equal(img.tagName, 'IMG');
    assertReleased(v1, 'paintFace video->img');

    // Clearing a video face releases the video before removing it.
    const v2 = paintFace(face, 'https://example.test/c.webm');
    assert.equal(v2.tagName, 'VIDEO');
    paintFace(face, '');
    assertReleased(v2, 'paintFace clear');

    // releaseVideo ignores non-videos safely.
    assert.doesNotThrow(() => releaseVideo(null));
    assert.doesNotThrow(() => releaseVideo(img));

    // createMontage().destroy() (via clearContainers) releases all wall videos.
    const mount = doc.createElement('div');
    let idx = 0;
    const urls = ['https://example.test/m1.mp4', 'https://example.test/m2.webm'];
    const pool = {
      next(kind) {
        if (kind === 'loop') return { url: urls[idx++ % urls.length] };
        return { url: 'https://example.test/still.jpg' };
      },
    };
    const montage = createMontage({
      mount,
      seed: 'video-release-test',
      tier: 1,
      coarse: false,
      reduced: false,
      timeScale: 0.001,
    });
    const beforeCount = videos.length;
    try {
      montage.build();
      montage.dress(pool);
      await new Promise((r) => setTimeout(r, 40));
      const wallVideos = videos.slice(beforeCount);
      assert.ok(wallVideos.length > 0, 'expected montage wall to create at least one video');

      montage.destroy();
      for (const v of wallVideos) assertReleased(v, 'montage destroy');
    } finally {
      montage.destroy();
    }
  });
});

test('misdirection destroy and clearFace release shell video decoders', async () => {
  await withFakeDom(async ({ doc, videos }) => {
    const ctx = makeGameCtx(doc, (kind) => (
      kind === 'target'
        ? { url: 'https://example.test/target.mp4' }
        : { url: 'https://example.test/decoy.jpg' }
    ));
    setMdTimeScale(0.01);
    const inst = misdirection.create(ctx);
    try {
      inst.start({ seed: 'md-test', tier: 1 });
      await new Promise((r) => setTimeout(r, 80));
      assert.ok(videos.length > 0, 'expected misdirection to create a target video');

      inst.destroy();
      for (const v of videos) assertReleased(v, 'misdirection destroy');
    } finally {
      inst.destroy();
      setMdTimeScale(1);
    }
  });
});

test('anomaly destroy releases grid tile video decoders', async () => {
  await withFakeDom(async ({ doc, videos }) => {
    const ctx = makeGameCtx(doc, () => ({ url: 'https://example.test/tile.mp4' }));
    setAnTimeScale(0.01);
    const inst = anomaly.create(ctx);
    try {
      inst.start({ seed: 'an-test', tier: 1 });
      await new Promise((r) => setTimeout(r, 80));
      assert.ok(videos.length > 0, 'expected anomaly to create grid videos');

      inst.destroy();
      for (const v of videos) assertReleased(v, 'anomaly destroy');
    } finally {
      inst.destroy();
      setAnTimeScale(1);
    }
  });
});

test('deja-vu destroy releases card face video decoders', async () => {
  await withFakeDom(async ({ doc, videos }) => {
    let n = 0;
    const ctx = makeGameCtx(doc, () => ({ url: `https://example.test/pair-${++n}.mp4` }));
    const inst = dejaVu.create(ctx);
    try {
      inst.start({ seed: 'dv-test', tier: 1 });
      await new Promise((r) => setTimeout(r, 40));
      assert.ok(videos.length > 0, 'expected deja-vu to create card face videos');

      inst.destroy();
      for (const v of videos) assertReleased(v, 'deja-vu destroy');
    } finally {
      inst.destroy();
    }
  });
});
