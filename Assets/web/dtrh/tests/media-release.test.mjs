import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

import { createCloud } from '../race/cloud.js';

function makeAudioStub({ duration = 120, failMeta = false, delayMeta = false, throwOnPause = false, supportRemoveListener = true } = {}) {
  const ops = [];
  const attrs = new Map();
  const listeners = new Map();
  let srcVal = '';
  const stub = {
    ops,
    listeners,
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
  if (supportRemoveListener) {
    stub.removeEventListener = (ev, fn) => {
      const arr = listeners.get(ev);
      if (!arr) return;
      const i = arr.indexOf(fn);
      if (i >= 0) arr.splice(i, 1);
    };
  }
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

test('dtrh race/cloud immediately releases in-flight audio and aborts metadata wait on dispose', async () => {
  const created = [];
  let chartCalls = 0;
  const cloud = createCloud({
    settings: { cloud: true },
    makeAudio: () => {
      const a = makeAudioStub({ delayMeta: true });
      created.push(a);
      return a;
    },
    hooks: {
      chart: async (info) => { chartCalls++; return { id: info.id, durationSec: info.durationSec }; },
    },
  });
  assert.ok(cloud, 'expected cloud controller');

  cloud.addTracks([{ id: 't2', url: 'https://cdn.example/track2.mp3', title: 'Track 2' }]);
  assert.equal(created.length, 1);

  // Dispose MUST release immediately without waiting for loadedmetadata or the 15s timer.
  cloud.dispose();
  assertReleased(created[0], 'cloud immediate in-flight audio on dispose');
  assert.equal((created[0].listeners.get('loadedmetadata') || []).length, 0);
  assert.equal((created[0].listeners.get('error') || []).length, 0);

  // A late loadedmetadata event must be ignored and must not double-release or chart.
  const loadsAfterDispose = created[0].ops.filter((op) => op === 'load').length;
  created[0].duration = 60;
  created[0].dispatch('loadedmetadata');
  await new Promise((r) => setTimeout(r, 20));
  assert.equal(chartCalls, 0);
  assert.equal(created[0].ops.filter((op) => op === 'load').length, loadsAfterDispose);
});

test('dtrh race/cloud detaches ended listener on dropEl and suppresses post-dispose ended events', async () => {
  for (const supportRemoveListener of [true, false]) {
    const created = [];
    let endedCalls = 0;
    let toastCalls = 0;
    const cloud = createCloud({
      settings: { cloud: true },
      makeAudio: () => {
        const a = makeAudioStub({ duration: 90, supportRemoveListener });
        created.push(a);
        return a;
      },
      hooks: {
        chart: async (info) => ({ id: info.id, durationSec: info.durationSec }),
        ended: () => { endedCalls++; },
        toast: () => { toastCalls++; },
      },
    });
    assert.ok(cloud, 'expected cloud controller');

    cloud.addTracks([
      { id: 't1', url: 'https://cdn.example/track1.mp3', title: 'Track 1' },
      { id: 't2', url: 'https://cdn.example/track2.mp3', title: 'Track 2' },
    ]);
    await new Promise((r) => setTimeout(r, 20));
    assert.equal(created.length, 1);
    assert.equal((created[0].listeners.get('ended') || []).length, 1);

    cloud.dispose();
    if (supportRemoveListener) {
      assert.equal((created[0].listeners.get('ended') || []).length, 0, 'dropEl must detach ended listener');
    }

    // Even if an ended event still fires after dispose (e.g. queued event or stub without removeEventListener),
    // onEnded must be a no-op and must not roll over to track 2.
    created[0].dispatch('ended');
    await new Promise((r) => setTimeout(r, 20));
    assert.equal(endedCalls, 0);
    assert.equal(toastCalls, 0);
    assert.equal(created.length, 1, 'post-dispose ended must not load next track');
  }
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
      // WPF 7.4.7's headset seam: dispose takes the chain off the live list (driftSpeaking).
      api: {},
      liveChains: new Set(),
    };
    ctx.liveChains.add(ctx.api);
    vm.runInNewContext(code.slice(start, end) + '\ndispose();', ctx);
    assert.equal(ctx.liveChains.size, 0, 'dispose takes the chain off the live list');
    assert.equal(stopped, 1);
    assert.equal(cleared, 1);
    assert.equal(unmuted, 1);
    assert.equal(unleveled, 1);
    assert.equal(unvis, 1);
    assert.equal(el.onended, null);
    assertReleased(el, `driftChain dispose (throwOnPause=${throwOnPause})`);
  }
});
