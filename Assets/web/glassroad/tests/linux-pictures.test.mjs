import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createBridge } from '../host/bridge.js';
import { createHostScrolllerFeed } from '../host/scrolllerFeed.js';

// src and poster assignments are browser requests too, even without fetch().
test('Linux init refuses early and late Scrolller stills, clips and posters', async t => {
  const requests = [], sent = [];
  t.mock.method(globalThis, 'fetch', async url => { requests.push(url); throw Error('unexpected fetch'); });
  for (const disabled of [true, false]) {
    let message;
    const win = { chrome: { webview: { postMessage: m => sent.push(m),
      addEventListener: (_, fn) => { message = fn; } } },
      setInterval: () => 1, clearInterval() {}, setTimeout: () => 2, clearTimeout() {} };
    const bridge = createBridge({ win });
    const media = () => ({ set src(url) { requests.push(url); }, set poster(url) { requests.push(url); },
      removeAttribute() {}, load() {} });
    const pending = createHostScrolllerFeed({ bridge, makeImage: media, makeVideo: media });
    const feed = { type: 'scrolller-feed', v: 1, rows: [
      { kind: 'image', url: 'https://images.scrolller.com/still.jpg' },
      { kind: 'video', url: 'https://iris.scrolller.com/clip.mp4', poster: 'https://images.scrolller.com/poster.jpg' }] };
    const emit = m => message({ data: m });
    emit(feed);
    assert.equal(requests.length, 0, 'no media before the capability arrives');
    emit({ type: 'init', caps: { scrolller: disabled ? false : { consent: true } } });
    const result = await pending;
    emit({ type: 'setting', key: 'media.remoteConsent', value: true });
    emit(feed);
    if (disabled) {
      assert.equal(result, null);
      assert.deepEqual(requests, [], 'Linux must request no Scrolller URL');
      assert.deepEqual(sent, [], 'no remote consent or niche requests');
    } else {
      assert.equal(requests.length, 8, 'positive control: early and late media really load (each poster is also a still)');
      result.dispose();
    }
    bridge.dispose();
  }
});

test('init timeout keeps pictures closed through a late Linux init', async t => {
  const requests = [], sent = [];
  t.mock.method(globalThis, 'fetch', async url => { requests.push(url); throw Error('unexpected fetch'); });
  let message, timeout;
  const win = { chrome: { webview: { postMessage: m => sent.push(m),
    addEventListener: (_, fn) => { message = fn; } } },
    setInterval: () => 1, clearInterval() {},
    setTimeout(fn, ms) { assert.equal(ms, 3000); timeout = fn; return 2; }, clearTimeout() {} };
  const bridge = createBridge({ win });
  t.after(() => bridge.dispose());
  const media = () => ({ set src(url) { requests.push(url); }, set poster(url) { requests.push(url); },
    removeAttribute() {}, load() {} });
  const pending = createHostScrolllerFeed({ bridge, makeImage: media, makeVideo: media });
  const emit = data => message({ data });
  const feed = { type: 'scrolller-feed', v: 1, rows: [
    { kind: 'image', url: 'https://images.scrolller.com/early.jpg' },
    { kind: 'video', url: 'https://iris.scrolller.com/clip.mp4', poster: 'https://images.scrolller.com/poster.jpg' }] };
  emit(feed);
  timeout(); // resolve bridge.init with browser defaults, with no Scrolller capability
  const result = await pending;
  t.after(() => result?.dispose());
  assert.deepEqual(requests, [], 'timeout must not load the buffered feed');
  const assertClosed = () => assert.deepEqual(requests, [], 'no src, poster or fetch requests');
  assertClosed();
  emit(feed); // media after timeout, before the disabling init
  emit({ type: 'init', caps: { scrolller: false } });
  emit({ type: 'setting', key: 'media.remoteConsent', value: true });
  emit(feed); // media after the late Linux init
  assertClosed();
  assert.equal(result, null);
  assert.equal(sent.some(m => m.type === 'set-setting' || m.type === 'scrolller-niches'), false);
});

test('a host init without caps grants no feed', async () => {
  assert.equal(await createHostScrolllerFeed({ bridge: { init: Promise.resolve({ type: 'init' }) } }), null);
});

test('boot uses the capability-gated feed', () => {
  const boot = readFileSync(new URL('../boot.js', import.meta.url), 'utf8');
  assert.match(boot, /shared.scrolllerFeedTask = createHostScrolllerFeed/);
  assert.match(boot, /shared.scrolllerFeed = await shared.scrolllerFeedTask/);
});
