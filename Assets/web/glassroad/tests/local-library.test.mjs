// "My files" (host/localLibrary.js): own pictures as blob urls, never uploaded, revoked on change; Scrolller off meanwhile.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { pickFiles, createLocalLibrary, feedSwitch, sourceMode, nextSource, sourceLabel, loadFilesChoice, saveFilesChoice,
  MEDIA_SOURCE_KEY, MAX_LIBRARY_FILES, SOURCES, libraryRows, libraryOrigin, openFolderPicker } from '../host/localLibrary.js';
import { setDevice, setDeviceFlags } from '../render/deviceClass.js';

const src = (p) => readFileSync(new URL('../' + p, import.meta.url), 'utf8');
const file = (name, type, size = 10) => ({ name, type, size });
const fakeEl = (tagName) => ({ tagName, attrs: {}, loads: 0, complete: true, naturalWidth: 64, readyState: 1, error: null,
  removeAttribute(k) { if (k === 'src') this.src = ''; }, load() { this.loads++; } });

test('a pick keeps pictures and clips only, deduped, capped, sampled from a big folder', () => {
  const list = [file('a.jpg', 'image/jpeg'), file('a.jpg', 'image/jpeg'), file('b.mp4', 'video/mp4'), file('c.txt', 'text/plain'),
    file('empty.png', 'image/png', 0), file('d.gif', 'image/gif')];
  assert.deepEqual(pickFiles(list).map((f) => f.name), ['a.jpg', 'b.mp4', 'd.gif']);
  const many = Array.from({ length: 50 }, (_, i) => file('p' + i + '.jpg', 'image/jpeg'));
  const picked = pickFiles(many, { rng: () => 0.5 });
  assert.equal(picked.length, MAX_LIBRARY_FILES);
  assert.notDeepEqual(picked.map((f) => f.name), many.slice(0, MAX_LIBRARY_FILES).map((f) => f.name), 'a mix, not the first files');
  assert.equal(pickFiles(null).length, 0);
});

test('the library shows object urls and revokes every one on replace, clear and dispose', () => {
  const made = [], revoked = [];
  const lib = createLocalLibrary({ makeImage: () => fakeEl('IMG'), makeVideo: () => fakeEl('VIDEO'),
    createURL: (f) => { const u = 'blob:x/' + f.name; made.push(u); return u; }, revokeURL: (u) => revoked.push(u) });
  assert.equal(lib.credit, '', 'own files carry no Scrolller credit');
  assert.equal(lib.setFiles([file('a.jpg', 'image/jpeg'), file('b.mp4', 'video/mp4')]), 2);
  assert.equal(lib.count, 2); assert.equal(lib.ready, 2); assert.equal(lib.stillCount, 1);
  assert.equal(lib.stillFor(5).tagName, 'IMG', 'flash bursts get stills only');
  assert.match(lib.sourceFor(1).src, /^blob:/);
  lib.setFiles([file('c.png', 'image/png')]);
  assert.deepEqual(revoked, ['blob:x/a.jpg', 'blob:x/b.mp4']);
  lib.clear();
  assert.deepEqual(revoked, made); assert.equal(lib.count, 0); assert.equal(lib.sourceFor(0), null);
  lib.setFiles([file('d.png', 'image/png')]); lib.dispose();
  assert.deepEqual(revoked, made);
});

test('the feed switch follows the source and keeps the Scrolller credit only for Scrolller', () => {
  const scrolller = { ready: 3, count: 3, stillCount: 2, sourceFor: () => 'S', stillFor: () => 'SS' };
  const lib = { credit: '', ready: 1, count: 1, stillCount: 1, sourceFor: () => 'L', stillFor: () => 'LS' };
  let files = false;
  const feed = feedSwitch(() => (files ? lib : scrolller));
  assert.equal(feed.credit, 'via Scrolller'); assert.equal(feed.sourceFor(0), 'S'); assert.equal(feed.stillCount, 2);
  files = true;
  assert.equal(feed.credit, ''); assert.equal(feed.stillFor(0), 'LS'); assert.equal(feed.ready, 1);
  assert.equal(feedSwitch(() => null).ready, 0);
});

test('source choice: the local pick wins, else the stored Scrolller switch; only "files" is stored', () => {
  assert.equal(sourceMode({ files: true, consent: true }), 'files');
  assert.equal(sourceMode({ consent: true }), 'scrolller');
  assert.equal(sourceMode({}), 'off');
  assert.deepEqual(SOURCES.map(nextSource), ['files', 'off', 'scrolller']);
  assert.deepEqual(SOURCES.map(sourceLabel), ['Scrolller', 'My files', 'Off']);
  const box = new Map(), storage = { getItem: (k) => box.get(k) ?? null, setItem: (k, v) => box.set(k, v), removeItem: (k) => box.delete(k) };
  assert.equal(loadFilesChoice(storage), false);
  saveFilesChoice(true, storage); assert.equal(box.get(MEDIA_SOURCE_KEY), 'files'); assert.equal(loadFilesChoice(storage), true);
  saveFilesChoice(false, storage); assert.equal(box.has(MEDIA_SOURCE_KEY), false);
  const broken = { getItem() { throw Error('blocked'); }, setItem() { throw Error('blocked'); } };
  assert.equal(loadFilesChoice(broken), false); saveFilesChoice(true, broken);
});

test('own files never leave the page: no fetch, no bridge, no upload; Scrolller switched off while they show', () => {
  const lib = src('host/localLibrary.js');
  assert.doesNotMatch(lib, /\bfetch\(|XMLHttpRequest|sendBeacon|bridge\??\.|FormData|WebSocket/);
  const boot = src('boot.js');
  assert.doesNotMatch(boot, /bridge\.send\([^)]*(library|files)/i);
  assert.match(boot, /else if \(consentOn\(\)\) scrolller\.setConsent\(false\)/);
  assert.match(boot, /if \(!shared\.filesOn\) \{ library\.clear\(\)/);
  for (const l of [...lib.split('\n'), ...src('hud/cards.js').split('\n')].filter((x) => /My files|Your files|this device|'Choose'|'Change'/.test(x)))
    assert.doesNotMatch(l, /[—–!]/, l);
});

test('desktop library rows: only the host media origin, images and clips, deduped, sampled to the cap', () => {
  const O = 'https://ccp.assets';
  const msg = { v: 1, rows: [
    { url: O + '/images/a.jpg', kind: 'image' }, { url: O + '/images/a.jpg', kind: 'image' }, { url: O + '/videos/b.mp4', kind: 'video' },
    { url: 'https://scrolller.com/x.jpg', kind: 'image' }, { url: 'https://u:p@ccp.assets/c.jpg', kind: 'image' },
    { url: O + '/d.svg', kind: 'image' }, { url: O + '/e.jpg', kind: 'audio' }, { url: 42, kind: 'image' }, null] };
  assert.deepEqual(libraryRows(msg, O), [{ url: O + '/images/a.jpg', kind: 'image' }, { url: O + '/videos/b.mp4', kind: 'video' }]);
  assert.deepEqual(libraryRows({ ...msg, v: 2 }, O), []);
  assert.deepEqual(libraryRows(msg, 'http://ccp.assets'), [], 'https origins only');
  assert.deepEqual(libraryRows(null, O), []);
  const many = { v: 1, rows: Array.from({ length: 60 }, (_, i) => ({ url: O + '/p' + i + '.jpg', kind: 'image' })) };
  const picked = libraryRows(many, O, { rng: () => 0.5 });
  assert.equal(picked.length, MAX_LIBRARY_FILES);
  assert.notDeepEqual(picked, many.rows.slice(0, MAX_LIBRARY_FILES), 'a mix, not the first files');
});

test('library rows show as elements and are never revoked (they are the host files, not blobs)', () => {
  const revoked = [];
  const lib = createLocalLibrary({ makeImage: () => fakeEl('IMG'), makeVideo: () => fakeEl('VIDEO'), revokeURL: (u) => revoked.push(u) });
  assert.equal(lib.setRows([{ url: 'https://ccp.assets/a.jpg', kind: 'image' }, { url: 'https://ccp.assets/b.mp4', kind: 'video' }, { url: 'x', kind: 'audio' }]), 2);
  assert.equal(lib.stillCount, 1); assert.equal(lib.sourceFor(1).src, 'https://ccp.assets/b.mp4');
  lib.clear(); assert.deepEqual(revoked, []); assert.equal(lib.count, 0);
});


test('Avalonia own media stays on the hosted loopback origin', () => {
  const origin = 'http://127.0.0.1:43210';
  const msg = { v: 1, rows: [
    { url: origin + '/ccp.assets/images/a.jpg', kind: 'image' },
    { url: 'http://127.0.0.1:43211/ccp.assets/images/b.jpg', kind: 'image' },
    { url: 'http://user:pass@127.0.0.1:43210/a.jpg', kind: 'image' }
  ] };
  assert.equal(libraryOrigin(origin, origin), origin);
  assert.deepEqual(libraryRows(msg, origin, { pageOrigin: origin }), [msg.rows[0]]);
  assert.deepEqual(libraryRows(msg, origin, { pageOrigin: 'http://127.0.0.1:43211' }), []);
  assert.equal(libraryOrigin('http://localhost:43210', 'http://localhost:43210'), '');
  assert.equal(libraryOrigin('http://example.com:43210', 'http://example.com:43210'), '');
  assert.match(src('boot.js'), /libraryOrigin\(init\.caps\.ownMedia\.mediaOrigin, location\.origin\)/);
});

test('setRows bounds live <video> elements to prevent GStreamer deadlock and checks real videoWidth > 0', () => {
  let videosMade = 0, imagesMade = 0;
  const madeVideos = [];
  const makeImg = (ready = true) => ({ tagName: 'IMG', complete: ready, naturalWidth: ready ? 320 : 0, error: null, removeAttribute(k) { if (k === 'src') this.src = ''; } });
  const makeVid = () => {
    videosMade++;
    const v = { tagName: 'VIDEO', readyState: 0, videoWidth: 0, videoHeight: 0, error: null, paused: true,
      pause() { this.paused = true; }, removeAttribute(k) { if (k === 'src') this.src = ''; }, load() {} };
    madeVideos.push(v);
    return v;
  };
  const O = 'https://ccp.assets';
  const rows = [
    ...Array.from({ length: 40 }, (_, i) => ({ url: O + '/videos/v' + i + '.mp4', kind: 'video' })),
    ...Array.from({ length: 56 }, (_, i) => ({ url: O + '/images/p' + i + '.jpg', kind: 'image' })),
  ];
  const sampled = libraryRows({ v: 1, rows }, O, { max: 96 });
  assert.equal(sampled.length, 96);

  setDevice('desktop'); setDeviceFlags({ shmCompositor: false, swRender: false });
  const lib = createLocalLibrary({ makeImage: () => { imagesMade++; return makeImg(true); }, makeVideo: makeVid });
  assert.equal(lib.setRows(sampled, { max: 96 }), 96);
  assert.equal(lib.count, 96);
  assert.equal(videosMade, 4, 'desktop bounds live <video> pool to 4 even with 40 video rows');
  assert.equal(lib.videoPoolSize, 4);
  assert.equal(imagesMade, 56);
  // Real videos at readyState 1 with videoWidth 0 are NOT ready yet, while readyState 1 (preload='metadata') with videoWidth > 0 && videoHeight > 0 IS ready (and readyState 2 stays ready).
  madeVideos[0].readyState = 1; madeVideos[0].videoWidth = 0; madeVideos[0].videoHeight = 0;
  assert.equal(lib.ready, 56);
  madeVideos[0].readyState = 1; madeVideos[0].videoWidth = 1280; madeVideos[0].videoHeight = 720;
  assert.equal(lib.ready, 57);
  madeVideos[0].readyState = 2;
  assert.equal(lib.ready, 57);
  assert.equal(lib.stillFor(0).tagName, 'IMG');
  lib.clear();

  // shmCompositor / phone bounds video pool to 2
  videosMade = 0;
  setDeviceFlags({ shmCompositor: true, swRender: false });
  assert.equal(lib.setRows(sampled, { max: 96 }), 96);
  assert.equal(videosMade, 2, 'shmCompositor bounds live <video> pool to 2');
  lib.clear();
  setDevice('desktop'); setDeviceFlags({ shmCompositor: false, swRender: false });
});

test('openFolderPicker supports showDirectoryPicker (skipping dot dirs), webkitdirectory, and file picker fallback', async () => {
  const picked = [];
  const dirEntry = (name, entries) => ({ name, kind: 'directory', async *values() { yield* entries; } });
  const fileEntry = (name, type, size = 100) => ({ name, kind: 'file', async getFile() { return { name, type, size }; } });
  const rootDir = dirEntry('ccp media', [
    fileEntry('a.jpg', 'image/jpeg'),
    fileEntry('.hidden.jpg', 'image/jpeg'),
    dirEntry('.scrolller-cache', [fileEntry('cached.jpg', 'image/jpeg')]),
    dirEntry('sub', [fileEntry('b.mp4', 'video/mp4'), fileEntry('notes.txt', 'text/plain')]),
  ]);
  const ok = openFolderPicker((files) => picked.push(files), {
    win: { showDirectoryPicker: async () => rootDir },
    doc: null,
  });
  assert.equal(ok, true);
  await new Promise((r) => setTimeout(r, 10));
  assert.deepEqual(picked[0].map((f) => f.name), ['a.jpg', 'b.mp4']);

  // Fallback to webkitdirectory input filtering dot segments
  const wkPicked = [];
  const listeners = {};
  const wkInput = {
    webkitdirectory: false, style: {}, files: [
      { name: 'c.png', type: 'image/png', size: 10, webkitRelativePath: 'folder/c.png' },
      { name: 'x.jpg', type: 'image/jpeg', size: 10, webkitRelativePath: 'folder/.temp/x.jpg' },
    ],
    addEventListener(t, fn) { listeners[t] = fn; },
    click() { listeners.change?.(); },
    remove() {},
  };
  assert.equal(openFolderPicker((files) => wkPicked.push(files), {
    win: {}, doc: { createElement: () => wkInput, body: { append() {} } },
  }), true);
  assert.equal(wkInput.webkitdirectory, true);
  assert.deepEqual(wkPicked[0].map((f) => f.name), ['c.png']);

  // Fallback to openFilePicker when neither directory API exists
  const fpListeners = {};
  const fpInput = { style: {}, files: [{ name: 'd.webp', type: 'image/webp', size: 10 }],
    addEventListener(t, fn) { fpListeners[t] = fn; }, click() { fpListeners.change?.(); }, remove() {} };
  const fpPicked = [];
  assert.equal(openFolderPicker((files) => fpPicked.push(files), {
    win: {}, doc: { createElement: () => fpInput, body: { append() {} } },
  }), true);
  assert.equal(fpInput.multiple, true);
  assert.equal(fpPicked[0][0].name, 'd.webp');
});

test('lazy non-DOM mode stores normalized entries without spawning <img>, <video>, or blob URLs', () => {
  let imagesMade = 0, videosMade = 0, urlsMade = 0;
  const lib = createLocalLibrary({
    lazy: true,
    makeImage: () => { imagesMade++; return fakeEl('IMG'); },
    makeVideo: () => { videosMade++; return fakeEl('VIDEO'); },
    createURL: () => { urlsMade++; return 'blob:x'; },
  });
  assert.equal(lib.isLazy, true);
  const kept = lib.setRows([
    { url: 'https://ccp.assets/a.gif', kind: 'image' },
    { url: 'https://ccp.assets/b.mp4', kind: 'video', poster: 'https://ccp.assets/p.jpg' },
  ]);
  assert.equal(kept, 2);
  assert.equal(lib.count, 2);
  const firstEntries = lib.entries;
  assert.equal(lib.entries, firstEntries, 'entries getter returns cached array reference without re-allocating');
  assert.equal(firstEntries.length, 2);
  assert.deepEqual(firstEntries[1], { url: 'https://ccp.assets/b.mp4', kind: 'video', file: null, poster: 'https://ccp.assets/p.jpg' });
  assert.equal(imagesMade, 0);
  assert.equal(videosMade, 0);
  assert.equal(urlsMade, 0);

  const file = { name: 'c.gif', type: 'image/gif', size: 100 };
  assert.equal(lib.setFiles([file]), 1);
  assert.notEqual(lib.entries, firstEntries, 'setFiles invalidates cached entries');
  assert.equal(lib.entries[0].file, file);
  assert.equal(lib.entries[0].kind, 'image');
  assert.equal(imagesMade, 0);
  assert.equal(urlsMade, 0);
  lib.clear();
  assert.equal(lib.entries.length, 0);
});
