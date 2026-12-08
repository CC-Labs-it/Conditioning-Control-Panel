import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

import { createCloud } from '../race/cloud.js';

function makeAudioStub({ duration = 120, failMeta = false, delayMeta = false, throwOnPause = false } = {}) {
  const ops = [];
  const attrs = new Map();
  const listeners = new Map();
  let srcVal = '';
  const stub = {
    ops,
    paused: false,
    currentTime: 0,
    duration: delayMeta ? NaN : duration,
    onended: () => {},
    get src() { return srcVal; },
    set src(v) {
      srcVal = String(v);
      attrs.set('src', srcVal);
      ops.push('src=' + srcVal);
    },
    pause() {
      ops.push('pause');
      stub.paused = true;
      if (throwOnPause) throw new Error('already gone');
    },
    play() {
      ops.push('play');
      stub.paused = false;
      return Promise.resolve();
    },
    removeAttribute(k) {
      attrs.delete(k);
      if (k === 'src') { srcVal = ''; ops.push('removeAttribute:src'); }
    },
    getAttribute(k) { return attrs.has(k) ? attrs.get(k) : null; },
    load() {
      ops.push('load');
      if (failMeta && srcVal) {
        queueMicrotask(() => stub.dispatch('error'));
      }
    },
    addEventListener(ev, fn) {
      if (!listeners.has(ev)) listeners.set(ev, []);
      listeners.get(ev).push(fn);
    },
    dispatch(ev) {
      for (const fn of (listeners.get(ev) || []).slice()) fn();
    },
  };
  return stub;
}

function assertReleased(audio, label) {
  const iPause = audio.ops.lastIndexOf('pause');
  const iRm = audio.ops.lastIndexOf('removeAttribute:src');
  const iLoad = audio.ops.lastIndexOf('load');
  assert.ok(iPause >= 0, `${label}: expected pause(), got ${JSON.stringify(audio.ops)}`);
  assert.ok(iRm >= 0, `${label}: expected removeAttribute('src'), got ${JSON.stringify(audio.ops)}`);
  assert.ok(iLoad > iRm, `${label}: expected load() after removeAttribute('src'), got ${JSON.stringify(audio.ops)}`);
  assert.equal(audio.getAttribute('src'), null, `${label}: src must be cleared`);
}

test('dtrh race/cloud dropEl calls pause, removeAttribute("src"), and load() on dispose', async () => {
  const created = [];
  const cloud = createCloud({
    settings: { cloud: true },
    makeAudio: () => {
      const a = makeAudioStub({ duration: 90, throwOnPause: true });
      created.push(a);
      return a;
    },
    hooks: {
      chart: async (info) => ({ id: info.id, durationSec: info.durationSec }),
    },
  });
  assert.ok(cloud, 'expected cloud controller');

  cloud.addTracks([{ id: 't1', url: 'https://cdn.example/track1.mp3', title: 'Track 1' }]);
  await new Promise((r) => setTimeout(r, 20));
  assert.equal(created.length, 1);

  cloud.dispose();
  assertReleased(created[0], 'cloud dispose');
});

test('dtrh race/cloud releases in-flight audio element when disposed before metadata resolves', async () => {
  const created = [];
  const cloud = createCloud({
    settings: { cloud: true },
    makeAudio: () => {
      const a = makeAudioStub({ delayMeta: true });
      created.push(a);
      return a;
    },
    hooks: {
      chart: async (info) => ({ id: info.id, durationSec: info.durationSec }),
    },
  });
  assert.ok(cloud, 'expected cloud controller');

  cloud.addTracks([{ id: 't2', url: 'https://cdn.example/track2.mp3', title: 'Track 2' }]);
  assert.equal(created.length, 1);

  cloud.dispose();
  created[0].duration = 60;
  created[0].dispatch('loadedmetadata');
  await new Promise((r) => setTimeout(r, 20));

  assertReleased(created[0], 'cloud in-flight audio on dispose');
});

test('dtrh engine/driftChain dispose calls pause, clears onended, removeAttribute("src"), and load()', () => {
  const code = readFileSync(new URL('../engine/driftChain.js', import.meta.url), 'utf8');
  const start = code.indexOf('  function dispose() {');
  const end = code.indexOf('\n  // Is a voice line playing', start);
  assert.ok(start > 0 && end > start, 'expected dispose() block in driftChain.js');

  for (const throwOnPause of [false, true]) {
    const el = makeAudioStub({ duration: 10, throwOnPause });
    el.src = 'https://cdn.example/voice.mp3';
    let stopped = 0, cleared = 0, unmuted = 0, unleveled = 0, unvis = 0;
    const ctx = {
      el,
      disposed: false,
      watchdog: 42,
      stop: () => { stopped++; },
      clearInterval: (id) => { if (id === 42) cleared++; },
      offMute: () => { unmuted++; },
      offLevels: () => { unleveled++; },
      onVisibility: () => {},
      document: { removeEventListener: (ev) => { if (ev === 'visibilitychange') unvis++; } },
    };
    vm.runInNewContext(code.slice(start, end) + '\ndispose();', ctx);
    assert.equal(stopped, 1);
    assert.equal(cleared, 1);
    assert.equal(unmuted, 1);
    assert.equal(unleveled, 1);
    assert.equal(unvis, 1);
    assert.equal(el.onended, null);
    assertReleased(el, `driftChain dispose (throwOnPause=${throwOnPause})`);
  }
});
