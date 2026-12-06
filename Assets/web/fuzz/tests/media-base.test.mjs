// CCP 7.4.3 (ui/media-base.js): caps.media hands the game a remote home for lo-fi and podcast files the desktop host
// keeps off disk. Without caps.media every player behaves exactly as before.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { mediaBaseOk, readMedia, remoteFile } from '../ui/media-base.js';
import { mountPodcast, manifestFiles } from '../ui/unlocks/podcast-player.js';
import { createMuseumMusic } from '../audio/museum-music.js';

const BASE = 'https://media.cclabs.app/tc/lofi/v1/';
const POD = 'https://media.cclabs.app/tc/podcast/s2/';

test('a media base is https, has no login part and ends in a slash', () => {
  assert.equal(mediaBaseOk(BASE), true);
  for (const bad of ['http://media.cclabs.app/x/', 'https://media.cclabs.app/x', 'https://u:p@media.cclabs.app/x/',
    'https://media.cclabs.app/x/?a=1', 'assets/lofi/audio/', '', null, 42]) assert.equal(mediaBaseOk(bad), false, String(bad));
});

test('readMedia: no caps.media is unknown; an object without bases is known with nothing remote', () => {
  assert.deepEqual({ ...readMedia(undefined) }, { known: false, lofi: null, podcast: null });
  assert.deepEqual({ ...readMedia({}) }, { known: false, lofi: null, podcast: null });
  assert.deepEqual({ ...readMedia({ media: {} }) }, { known: true, lofi: null, podcast: null });
  assert.deepEqual({ ...readMedia({ media: { lofi: BASE, podcast: 'ftp://x/' } }) }, { known: true, lofi: BASE, podcast: null });
});

test('remoteFile takes the basename and refuses odd names', () => {
  assert.equal(remoteFile(BASE, 'audio/ten-to-one.mp3'), BASE + 'ten-to-one.mp3');
  assert.equal(remoteFile(null, 'audio/ten-to-one.mp3'), null);
  assert.equal(remoteFile(BASE, 'audio/a b.mp3'), null);
});

/* ---------- the lo-fi radio (assets/lofi/player.js) ---------- */

function fakeEl() {
  const kids = new Map();
  return Object.assign(new EventTarget(), {
    style: { setProperty() {} }, dataset: {}, classList: { toggle() {}, add() {} }, textContent: '', title: '', firstChild: null,
    width: 144, height: 48, disabled: false,
    setAttribute() {}, append() {}, replaceChildren() {}, remove() {}, cloneNode: () => fakeEl(),
    getContext: () => ({ clearRect() {}, drawImage() {}, fillRect() {} }),
    querySelector(sel) { if (!kids.has(sel)) kids.set(sel, fakeEl()); return kids.get(sel); },
  });
}

async function radio(options) {
  globalThis.Image ??= class { set src(_) {} };
  globalThis.FUZZ_TRACKS = ['a', 'b', 'c'].map(id => ({ id, title: id, station: 'trance', src: `audio/${id}.mp3` }));
  globalThis.FUZZ_WAVES = { rate: 30, tracks: {} };
  globalThis.FUZZ_ART = { trance: { poses: {}, loops: [] } };
  await import('../assets/lofi/player.js');
  const doc = { createElement: () => fakeEl() };
  const host = Object.assign(fakeEl(), { ownerDocument: doc });
  const opened = [];
  const player = globalThis.FuzzFM.mount(host, {
    niche: 'trance', base: 'assets/lofi/', autoplay: true, ...options,
    openStream(url) {
      const s = { url, el: new EventTarget(), played: 0, stopped: false, play() { s.played++; return Promise.resolve(); }, pause() {}, stop() { s.stopped = true; } };
      opened.push(s);
      return s;
    },
  });
  const fail = s => s.el.dispatchEvent(new Event('error'));
  return { opened, player, fail, urls: () => opened.map(s => s.url) };
}

test('radio without caps.media: a track that fails stops there, as it always did', async () => {
  const r = await radio({});
  r.fail(r.opened[0]);
  assert.deepEqual(r.urls(), ['assets/lofi/audio/a.mp3']);
  r.player.destroy();
});

test('radio with a remote base: a missing shipped file plays from the remote folder, then a miss there moves on', async () => {
  const r = await radio({ remote: t => BASE + t.id + '.mp3', skipMissing: true });
  r.fail(r.opened[0]);
  assert.deepEqual(r.urls(), ['assets/lofi/audio/a.mp3', BASE + 'a.mp3']);
  assert.equal(r.opened[0].stopped, true);
  assert.ok(r.opened[1].played >= 1, 'the remote copy keeps playing');
  r.fail(r.opened[1]);
  assert.equal(r.urls()[2], 'assets/lofi/audio/b.mp3');
  r.player.destroy();
});

test('radio in Offline Mode (caps.media, no base): missing tracks are skipped, at most once round the queue', async () => {
  const r = await radio({ remote: null, skipMissing: true });
  r.fail(r.opened[0]);
  r.fail(r.opened[1]);
  r.fail(r.opened[2]);
  assert.deepEqual(r.urls(), ['a', 'b', 'c'].map(id => `assets/lofi/audio/${id}.mp3`));
  r.player.destroy();
});

/* ---------- the podcast station ---------- */

function element() {
  return Object.assign(new EventTarget(), { style: {}, dataset: {}, classList: { toggle() {} }, setAttribute() {} });
}

async function station(t, files, caps, store = { heard: 1 }) {
  const asked = [];
  t.mock.method(globalThis, 'fetch', async url => { asked.push(url); const m = files[url]; return { ok: !!m, json: async () => m }; });
  const streams = [];
  const ctx = {
    item: { id: 'tr_pod' }, state: { order: ['tr_pod'], clock: 0 }, rng: () => 0, caps,
    store: { get: k => store[k], set: (k, v) => { store[k] = v; } },
    css() {}, dock: element, el: element, say() {}, frame() {}, on() {}, every() {},
    audio: { stream(path) { const s = { path, el: element(), stop() {}, setGain() {}, play() {} }; streams.push(s); return s; } },
  };
  mountPodcast(ctx, { theme: 'trance', show: 'Going Under with...' });
  await new Promise(resolve => setImmediate(resolve));
  return { streams, asked, store, end: s => s.el.dispatchEvent(new Event('ended')) };
}

const S1 = { episodes: [{ id: 'ep1', file: 'ep1.mp3' }], clips: { closer: [] } };
const S2 = { episodes: [{ id: 'ep1', file: 'ep1.mp3' }, { id: 'ep4', file: 'ep4.mp3' }], clips: { closer: [] } };

test('podcast with caps.media.podcast: the remote manifest wins, shipped files play from disk, new ones remotely', async t => {
  const s = await station(t, { 'assets/audio/podcast/trance/manifest.json': S1, [POD + 'trance/manifest.json']: S2 },
    { media: { podcast: POD } });
  assert.equal(s.streams[0].path, 'assets/audio/podcast/trance/ep1.mp3');
  s.end(s.streams[0]);
  assert.equal(s.streams[1].path, POD + 'trance/ep4.mp3');
  assert.ok(s.asked.includes(POD + 'trance/waves.json'));
});

test('podcast with the remote manifest unreachable keeps the shipped season', async t => {
  const s = await station(t, { 'assets/audio/podcast/trance/manifest.json': S1 }, { media: { podcast: POD } });
  assert.equal(s.streams[0].path, 'assets/audio/podcast/trance/ep1.mp3');
  s.end(s.streams[0]);
  assert.equal(s.streams[1].path, 'assets/audio/podcast/trance/ep1.mp3');
});

test('podcast without caps.media never asks the remote folder', async t => {
  const s = await station(t, { 'assets/audio/podcast/trance/manifest.json': S1 }, {});
  assert.equal(s.asked.some(u => u.startsWith('https:')), false);
  assert.equal(s.streams[0].path, 'assets/audio/podcast/trance/ep1.mp3');
});

test('manifestFiles names every episode and clip file', () => {
  assert.deepEqual([...manifestFiles({ episodes: [{ file: 'ep1.mp3' }], clips: { opener: [{ file: 'o.mp3' }], x: null } })], ['ep1.mp3', 'o.mp3']);
  assert.equal(manifestFiles(null).size, 0);
});

/* ---------- the museum music ---------- */

function museum(remoteRoot) {
  const made = [];
  const music = createMuseumMusic({}, {
    tracks: [{ id: 'breathe-in', title: 'Breathe In', duration: 10 }, { id: 'sealed', title: 'Sealed', duration: 10 }],
    level: .4, speechLevel: .1, document: null, ready: Promise.resolve(), remoteRoot,
    root: 'https://ccp.game/fuzz/assets/lofi/audio/', setTimer: () => 0, clearTimer() {},
    createStream(url) { const s = { url, el: Object.assign(new EventTarget(), { paused: true, currentTime: 0 }), play() {}, pause() {}, stop() {}, setGain() {} }; made.push(s); return s; },
  });
  return { music, made, fail: s => s.el.dispatchEvent(new Event('error')) };
}

test('museum music tries the remote home once before skipping a missing track', async () => {
  const m = museum(BASE);
  await m.music.ready;
  m.fail(m.made[0]);
  m.fail(m.made[1]);
  assert.deepEqual(m.made.map(s => s.url), [
    'https://ccp.game/fuzz/assets/lofi/audio/breathe-in.mp3', BASE + 'breathe-in.mp3', 'https://ccp.game/fuzz/assets/lofi/audio/sealed.mp3']);
  m.music.dispose();
});

test('museum music without a remote home skips a missing track as before', async () => {
  const m = museum(null);
  await m.music.ready;
  m.fail(m.made[0]);
  assert.deepEqual(m.made.map(s => s.url.split('/').pop()), ['breathe-in.mp3', 'sealed.mp3']);
  m.music.dispose();
});
