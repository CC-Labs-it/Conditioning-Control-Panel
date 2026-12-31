// Exercise the copied kit without opening an engine or downloading anything.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, mkdir, writeFile, readFile, rm, symlink } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';
import vm from 'node:vm';
import { createSpikeServer, scanMediaDir } from './rt-spike/bench-server.mjs';
import { pickHorizontalDisplay, centerBoundsForDisplay, shouldForceX11Ozone } from './rt-spike/electron-main.js';

const kit = fileURLToPath(new URL('./rt-spike/', import.meta.url));
for (const [name, change, verdict] of [
  ['full look', {}, 'MEETS BAR'],
  ['mean below bar', { fpsMean: 56 }, 'BELOW BAR: mean 56'],
  ['worst second below bar', { worst1sFps: 49 }, 'BELOW BAR: worst 1 s 49'],
  ['shader stall', { hitches100: 1 }, 'BELOW BAR: 1 frames > 100 ms'],
  ['quality reduced', { tier: 'low' }, 'BELOW BAR: tier low'],
]) {
  test(`spike report: ${name}`, async () => {
    const out = await mkdtemp(join(tmpdir(), 'ccp-spike-test-'));
    try {
      await mkdir(join(out, 'runs'));
      await writeFile(join(out, 'runs', 'sample.json'), JSON.stringify({
        run: 'sample', hashes: { match: true },
        race: { fpsMean: 57, worst1sFps: 50, hitches100: 0, tier: 'high', ...change },
      }));
      const result = spawnSync(process.execPath, [join(kit, 'make-report.mjs'), out], { encoding: 'utf8' });
      assert.equal(result.status, 0, result.stderr);
      assert.ok((await readFile(join(out, 'report.md'), 'utf8')).includes(verdict));
    } finally {
      await rm(out, { recursive: true, force: true });
    }
  });
}

for (const [name, hashes] of [
  ['absent hashes', undefined], ['null hashes', null], ['missing match', {}],
  ['null match', { match: null }], ['mismatch', { match: false }],
  ['string match', { match: 'true' }], ['numeric match', { match: 1 }],
]) {
  test(`spike report refuses unverified course parity: ${name}`, async () => {
    const out = await mkdtemp(join(tmpdir(), 'ccp-spike-test-'));
    try {
      await mkdir(join(out, 'runs'));
      await writeFile(join(out, 'runs', 'sample.json'), JSON.stringify({
        run: 'sample', hashes,
        race: { fpsMean: 60, worst1sFps: 60, hitches100: 0, tier: 'high' },
      }));
      const result = spawnSync(process.execPath, [join(kit, 'make-report.mjs'), out], { encoding: 'utf8' });
      assert.equal(result.status, 0, result.stderr);
      const report = await readFile(join(out, 'report.md'), 'utf8');
      assert.ok(report.includes('BELOW BAR: course hash not verified'));
      assert.ok(!report.includes('MEETS BAR'));
      const row = report.split('\n').find(line => line.startsWith('| sample |'));
      assert.equal(row.split('|')[17].trim(), hashes ? 'NO' : '-');
    } finally {
      await rm(out, { recursive: true, force: true });
    }
  });
}

test('bench-server: scanMediaDir excludes dot-folders, non-media, and symlink escapes; computes countsByExt', async () => {
  const root = await mkdtemp(join(tmpdir(), 'ccp-spike-media-'));
  const outside = await mkdtemp(join(tmpdir(), 'ccp-spike-outside-'));
  try {
    const mediaDir = join(root, 'ccp media');
    await mkdir(join(mediaDir, 'sub folder'), { recursive: true });
    await mkdir(join(mediaDir, '.scrolller-cache'), { recursive: true });
    await mkdir(join(mediaDir, '.temp'), { recursive: true });

    await writeFile(join(mediaDir, 'anim.gif'), 'GIF89a');
    await writeFile(join(mediaDir, 'pic.JPG'), 'jpgdata');
    await writeFile(join(mediaDir, 'sub folder', 'clip one.mp4'), '0123456789abcdef');
    await writeFile(join(mediaDir, 'sub folder', 'still.webp'), 'webpdata');
    await writeFile(join(mediaDir, 'sub folder', 'photo.png'), 'pngdata');
    await writeFile(join(mediaDir, 'sub folder', 'loop.webm'), 'webmdata');
    await writeFile(join(mediaDir, 'sub folder', 'clip.mov'), 'movdata');
    await writeFile(join(mediaDir, 'sub folder', 'clip.m4v'), 'm4vdata');
    // excluded files
    await writeFile(join(mediaDir, '.hidden.png'), 'hidden');
    await writeFile(join(mediaDir, '.scrolller-cache', 'cached.jpg'), 'cached');
    await writeFile(join(mediaDir, '.temp', 'tmp.mp4'), 'tmp');
    await writeFile(join(mediaDir, 'meta.json'), '{}');
    await writeFile(join(mediaDir, 'icon.svg'), '<svg/>');
    await writeFile(join(mediaDir, 'song.mp3'), 'mp3');
    await writeFile(join(outside, 'escape.png'), 'secret');
    await symlink(join(outside, 'escape.png'), join(mediaDir, 'escape-link.png'));

    const catalog = scanMediaDir(mediaDir);
    assert.equal(catalog.dir, mediaDir);
    assert.equal(catalog.total, 8);
    assert.deepEqual(catalog.countsByExt, {
      gif: 1, jpg: 1, mp4: 1, webp: 1, png: 1, webm: 1, mov: 1, m4v: 1,
    });
    assert.ok(catalog.rows.every((r) => !r.rel.startsWith('.') && !r.rel.includes('/.')));
    assert.ok(!catalog.rows.some((r) => r.rel.includes('escape-link')));
    const mp4 = catalog.rows.find((r) => r.rel === 'sub folder/clip one.mp4');
    assert.equal(mp4.kind, 'video');
    assert.equal(mp4.url, '/__spike/media-files/sub%20folder/clip%20one.mp4');
  } finally {
    await rm(root, { recursive: true, force: true });
    await rm(outside, { recursive: true, force: true });
  }
});

test('bench-server: /__spike/media and /__spike/media-files support HTTP Range and block traversal/dotfiles', async () => {
  const work = await mkdtemp(join(tmpdir(), 'ccp-spike-srv-'));
  const gameDir = join(work, 'glassroad');
  const outDir = join(work, 'out');
  const mediaDir = join(work, 'ccp media');
  await mkdir(gameDir, { recursive: true });
  await mkdir(join(mediaDir, '.scrolller-cache'), { recursive: true });
  await mkdir(join(mediaDir, 'videos'), { recursive: true });
  await writeFile(join(gameDir, 'index.html'), '<!doctype html><head><title>x</title></head><body></body>');
  await writeFile(join(mediaDir, 'videos', 'test clip.mp4'), '0123456789ABCDEF');
  await writeFile(join(mediaDir, '.scrolller-cache', 'secret.jpg'), 'secret');
  await writeFile(join(mediaDir, 'notes.txt'), 'not media');

  const server = await createSpikeServer({ root: gameDir, out: outDir, mediaDir });
  await new Promise((res) => server.listen(0, '127.0.0.1', res));
  const { port } = server.address();
  const base = `http://127.0.0.1:${port}`;
  try {
    const mediaRes = await fetch(`${base}/__spike/media`);
    assert.equal(mediaRes.status, 200);
    const catalog = await mediaRes.json();
    assert.equal(catalog.total, 1);
    assert.deepEqual(catalog.countsByExt, { mp4: 1 });
    assert.equal(catalog.rows[0].url, '/__spike/media-files/videos/test%20clip.mp4');

    const fullRes = await fetch(`${base}${catalog.rows[0].url}`);
    assert.equal(fullRes.status, 200);
    assert.equal(fullRes.headers.get('accept-ranges'), 'bytes');
    assert.equal(fullRes.headers.get('content-type'), 'video/mp4');
    assert.equal(fullRes.headers.get('cross-origin-resource-policy'), 'same-origin');
    assert.equal(fullRes.headers.get('x-content-type-options'), 'nosniff');
    assert.equal(await fullRes.text(), '0123456789ABCDEF');

    const r1 = await fetch(`${base}${catalog.rows[0].url}`, { headers: { Range: 'bytes=2-5' } });
    assert.equal(r1.status, 206);
    assert.equal(r1.headers.get('content-range'), 'bytes 2-5/16');
    assert.equal(await r1.text(), '2345');

    const r2 = await fetch(`${base}${catalog.rows[0].url}`, { headers: { Range: 'bytes=12-' } });
    assert.equal(r2.status, 206);
    assert.equal(r2.headers.get('content-range'), 'bytes 12-15/16');
    assert.equal(await r2.text(), 'CDEF');

    const r3 = await fetch(`${base}${catalog.rows[0].url}`, { headers: { Range: 'bytes=-4' } });
    assert.equal(r3.status, 206);
    assert.equal(r3.headers.get('content-range'), 'bytes 12-15/16');
    assert.equal(await r3.text(), 'CDEF');

    const rBad = await fetch(`${base}${catalog.rows[0].url}`, { headers: { Range: 'bytes=99-120' } });
    assert.equal(rBad.status, 416);

    const dotRes = await fetch(`${base}/__spike/media-files/.scrolller-cache/secret.jpg`);
    assert.equal(dotRes.status, 403);

    const txtRes = await fetch(`${base}/__spike/media-files/notes.txt`);
    assert.equal(txtRes.status, 403);

    const travRes = await fetch(`${base}/__spike/media-files/%2e%2e%2fglassroad%2findex.html`);
    assert.equal(travRes.status, 403);

    const normTravRes = await fetch(`${base}/__spike/media-files/%2e%2e/glassroad/index.html`);
    assert.ok(normTravRes.status === 403 || normTravRes.status === 404);

    const idxRes = await fetch(`${base}/index.html`);
    assert.ok((await idxRes.text()).includes('<script src="/__spike/spike.js"></script>'));
  } finally {
    await new Promise((res) => server.close(res));
    await rm(work, { recursive: true, force: true });
  }
});

async function runSpikeSandbox({ search, slotsFactory, cardMediaOverride = null, extraDebug = null }) {
  const spikeSource = await readFile(join(kit, 'spike.js'), 'utf8');
  const listeners = new Map();
  const posted = [];
  let title = '';
  let perfMs = 0;

  const makeSlotDom = (s) => {
    const imgEl = {
      tagName: 'IMG',
      style: { display: s.imgDisplay ?? 'none' },
      src: s.imgSrc ?? '',
      complete: s.imgComplete ?? true,
      naturalWidth: s.naturalWidth ?? 0,
      naturalHeight: s.naturalHeight ?? 0,
      getAttribute(k) { return k === 'src' ? this.src : null; },
    };
    const vidEl = {
      tagName: 'VIDEO',
      style: { display: s.vidDisplay ?? 'none' },
      src: s.vidSrc ?? '',
      error: s.vidError ?? null,
      readyState: s.readyState ?? 0,
      videoWidth: s.videoWidth ?? 0,
      videoHeight: s.videoHeight ?? 0,
      paused: s.paused ?? false,
      ended: s.ended ?? false,
      getAttribute(k) { return k === 'src' ? this.src : null; },
      canPlayType() { return 'probably'; },
    };
    return {
      style: { display: s.slotDisplay ?? 'block' },
      children: [imgEl, vidEl],
      querySelector(sel) { return sel === 'img' ? imgEl : sel === 'video' ? vidEl : null; },
    };
  };

  let currentSlots = slotsFactory(0).map(makeSlotDom);
  const webMediaRoot = {
    get children() { return currentSlots; },
    querySelectorAll(sel) {
      const wantImg = sel.includes('img');
      const wantVid = sel.includes('video');
      const out = [];
      for (const slot of currentSlots) {
        for (const k of slot.children) {
          if ((wantImg && k.tagName === 'IMG') || (wantVid && k.tagName === 'VIDEO')) out.push(k);
        }
      }
      return out;
    },
  };

  const sandbox = {
    URL,
    URLSearchParams,
    Math,
    Number,
    String,
    Array,
    Object,
    Set,
    Map,
    Promise,
    JSON,
    Uint8Array,
    atob: (b) => Buffer.from(b, 'base64').toString('binary'),
    Blob: class { constructor(parts, opts) { this.parts = parts; this.type = opts?.type; } },
    createImageBitmap: async () => ({ width: 1, height: 1 }),
    console: { log() {}, error() {}, warn() {} },
    performance: { now: () => perfMs },
    localStorage: { setItem() {}, getItem() { return null; } },
    location: { search, origin: 'http://127.0.0.1:8791' },
    screen: { availWidth: 2560, availHeight: 1440 },
    innerWidth: 1920,
    innerHeight: 1080,
    outerWidth: 1920,
    outerHeight: 1080,
    screenX: 320,
    screenY: 180,
    devicePixelRatio: 1,
    navigator: { userAgent: 'MockEngine/1.0', hardwareConcurrency: 16, gpu: null, getGamepads: () => [] },
    requestAnimationFrame(cb) { return setTimeout(() => cb(perfMs), 1); },
    setTimeout: (fn, _ms) => {
      // Advance simulated clock quickly when spike.js sleeps during sampling
      perfMs += 100;
      if (sandbox.__glassroad) {
        sandbox.__tickCount = (sandbox.__tickCount || 0) + 1;
        currentSlots = slotsFactory(sandbox.__tickCount).map(makeSlotDom);
      }
      return setTimeout(fn, 0);
    },
    clearTimeout,
    queueMicrotask,
    addEventListener(type, fn) {
      if (!listeners.has(type)) listeners.set(type, []);
      listeners.get(type).push(fn);
    },
    document: {
      readyState: 'loading',
      createElement(tag) {
        if (tag === 'canvas') return { getContext: () => null };
        if (tag === 'video') return { canPlayType: () => 'probably' };
        return {};
      },
      querySelector(sel) {
        if (sel === '.gr-web-media') return webMediaRoot;
        return null;
      },
      get title() { return title; },
      set title(v) { title = v; },
    },
    fetch: async (url, init = {}) => {
      const u = String(url);
      if (u.startsWith('/__spike/media')) {
        return {
          ok: true,
          json: async () => ({
            dir: '/home/mich/ccp media',
            total: 3,
            countsByExt: { gif: 1, mp4: 1, png: 1 },
            rows: [
              { url: '/__spike/media-files/a.gif', kind: 'image', ext: 'gif', rel: 'a.gif' },
              { url: '/__spike/media-files/b.mp4', kind: 'video', ext: 'mp4', rel: 'b.mp4' },
              { url: '/__spike/media-files/c.png', kind: 'image', ext: 'png', rel: 'c.png' },
            ],
          }),
        };
      }
      if (u.startsWith('/__spike/result')) {
        posted.push(JSON.parse(init.body));
        return { ok: true };
      }
      if (u.startsWith('/__spike/mark')) return { ok: true };
      if (u.startsWith('/__spike/hashes')) return { ok: true, json: async () => ({ threshold: 'abc' }) };
      return { ok: false };
    },
  };
  sandbox.window = sandbox;
  sandbox.globalThis = sandbox;

  vm.createContext(sandbox);
  vm.runInContext(spikeSource, sandbox);

  // Bridge shim MUST already exist before DOMContentLoaded
  assert.ok(sandbox.chrome && sandbox.chrome.webview, 'window.chrome.webview shim installed before DOMContentLoaded');

  const received = [];
  sandbox.chrome.webview.addEventListener('message', (e) => received.push(e.data));
  await new Promise((r) => setTimeout(r, 10));
  const initMsg = received.find((m) => m.type === 'init');
  assert.ok(initMsg, 'shim must emit init message');
  assert.equal(initMsg.caps.ownMedia.library, true);
  assert.equal(initMsg.caps.ownMedia.mediaOrigin, 'http://127.0.0.1:8791');

  sandbox.chrome.webview.postMessage({ type: 'own-media-list' });
  await new Promise((r) => setTimeout(r, 10));
  const ownMediaMsg = received.find((m) => m.type === 'own-media');
  assert.ok(ownMediaMsg, 'shim must reply with own-media');
  assert.equal(ownMediaMsg.rows.length, 3);
  assert.equal(ownMediaMsg.rows[0].url, 'http://127.0.0.1:8791/__spike/media-files/a.gif');

  // Simulate game reaching racing state
  sandbox.__glassroad = {
    phase: 'racing',
    timeS: 2,
    backend: 'webgpu',
    gpu: 'NVIDIA RTX 4080',
    tier: 'high',
    renderScale: 1,
    drawCalls: 120,
    triangles: 45000,
    art: { loaded: 18, wanted: 18, failed: [] },
    scrolller: { consent: false, files: true, pictures: 3, ready: 3, device: null },
    cardMedia: cardMediaOverride || { webPictures: { faces: 6, turn: 1, clips: 2, playing: 2 } },
    loading: { startedAt: 0, totalMs: 500, milestones: [{ stage: 'garage', ms: 200 }, { stage: 'lights', ms: 400 }] },
    ...(extraDebug || {}),
  };

  // Trigger DOMContentLoaded
  sandbox.document.readyState = 'complete';
  for (const fn of listeners.get('DOMContentLoaded') || []) fn();

  for (let i = 0; i < 80 && title !== 'SPIKE-DONE'; i++) {
    await new Promise((r) => setTimeout(r, 10));
  }
  assert.equal(title, 'SPIKE-DONE');
  assert.equal(posted.length, 1);
  return { report: posted[0], initMsg };
}

test('spike.js: shim, assetReport, maxFaces, and healthy DOM media telemetry', async () => {
  const { report } = await runSpikeSandbox({
    search: '?spikeRun=test-healthy&spikeSec=2&track=threshold',
    slotsFactory: () => [
      { slotDisplay: 'block', imgDisplay: 'block', imgSrc: '/__spike/media-files/a.gif', imgComplete: true, naturalWidth: 320, naturalHeight: 240 },
      { slotDisplay: 'block', vidDisplay: 'block', vidSrc: '/__spike/media-files/b.mp4', readyState: 4, videoWidth: 1280, videoHeight: 720, paused: false },
      { slotDisplay: 'none', imgDisplay: 'none' },
    ],
  });
  assert.equal(report.race.maxFaces, 6);
  assert.equal(report.race.minFaces, 6);
  assert.equal(report.race.maxPlayingVideos, 2);
  assert.equal(report.race.blackFaceSamples, 0);
  assert.equal(report.assetReport.mediaPoolTotal, 3);
  assert.deepEqual(report.assetReport.countsByExt, { gif: 1, mp4: 1, png: 1 });
  assert.equal(report.assetReport.mediaRowsSent, 3);
  assert.equal(report.assetReport.trackArtLoaded, 18);
  assert.equal(report.assetReport.trackArtWanted, 18);
  assert.equal(report.assetReport.scrolllerReady, 3);
  assert.equal(report.assetReport.maxFaces, 6);
  assert.equal(report.assetReport.domHealth.maxHealthyVisibleFaces, 2);
  assert.equal(report.assetReport.domHealth.blackFaceSamples, 0);
});

test('spike.js: flags empty/black/errored visible media face and passes simProfile=phone', async () => {
  const { report, initMsg } = await runSpikeSandbox({
    search: '?spikeRun=test-black&spikeSec=2&quality=phone&simProfile=phone',
    slotsFactory: () => [
      { slotDisplay: 'block', imgDisplay: 'block', imgSrc: '/__spike/media-files/a.gif', imgComplete: true, naturalWidth: 0, naturalHeight: 0 },
      { slotDisplay: 'block', vidDisplay: 'block', vidSrc: '/__spike/media-files/b.mp4', readyState: 1, videoWidth: 0, videoHeight: 0, vidError: { code: 4 } },
    ],
  });
  assert.equal(initMsg.caps.platform, 'phone');
  assert.equal(report.profile.quality, 'phone');
  assert.equal(report.profile.simProfile, 'phone');
  assert.ok(report.race.blackFaceSamples > 0);
  assert.ok(report.assetReport.domHealth.badSamples.length > 0);
  assert.ok(report.errors.some((e) => e.includes('black/empty visible media face')));
});

test('spike.js: atlas mediaMode validates atlasFaces and atlasLayersReady without requiring DOM overlays', async () => {
  const { report } = await runSpikeSandbox({
    search: '?spikeRun=test-atlas&spikeSec=2&mediaMode=atlas',
    slotsFactory: () => [],
    cardMediaOverride: {
      mediaMode: 'atlas',
      slots: 129,
      atlasFaces: 129,
      atlasLayersReady: 32,
      atlasLayersTotal: 32,
      webPictures: { faces: 0, turn: 0, clips: 0, playing: 0 },
    },
  });
  assert.equal(report.errors.length, 0, JSON.stringify(report.errors));
  assert.equal(report.race.mediaMode, 'atlas');
  assert.equal(report.race.atlasFaces, 129);
  assert.equal(report.race.atlasLayersReady, 32);
  assert.equal(report.race.atlasLayersTotal, 32);
  assert.equal(report.race.maxFaces, 129);
  assert.equal(report.race.blackFaceSamples, 0);
  assert.equal(report.assetReport.mediaMode, 'atlas');
  assert.equal(report.assetReport.atlasFaces, 129);
  assert.equal(report.assetReport.atlasLayersReady, 32);
  assert.equal(report.assetReport.domHealth.skipped, 'atlas-mode');
});

test('spike.js: atlas mediaMode reads boot.js mediaReady/mediaCount fallback when atlasLayersReady is omitted', async () => {
  const { report } = await runSpikeSandbox({
    search: '?spikeRun=test-atlas-boot-contract&spikeSec=2&mediaMode=atlas',
    slotsFactory: () => [],
    cardMediaOverride: {
      slots: 260,
      atlasFaces: 248,
      webPictures: { faces: 0, turn: 0, clips: 0, playing: 0 },
    },
    extraDebug: {
      mediaMode: 'atlas',
      atlasFaces: 248,
      mediaReady: 32,
      mediaCount: 96,
    },
  });
  assert.equal(report.errors.length, 0, JSON.stringify(report.errors));
  assert.equal(report.race.mediaMode, 'atlas');
  assert.equal(report.race.atlasFaces, 248);
  assert.equal(report.race.atlasLayersReady, 32);
  assert.equal(report.race.atlasLayersTotal, 96);
  assert.equal(report.race.maxFaces, 248);
  assert.equal(report.assetReport.atlasLayersReady, 32);
  assert.equal(report.assetReport.atlasLayersTotal, 96);
});

test('spike.js: atlas mediaMode flags Loom-only fallback when media is active but atlasFaces is 0', async () => {
  const { report } = await runSpikeSandbox({
    search: '?spikeRun=test-atlas-empty&spikeSec=2&mediaMode=atlas',
    slotsFactory: () => [],
    cardMediaOverride: {
      mediaMode: 'atlas',
      slots: 129,
      atlasFaces: 0,
      atlasLayersReady: 0,
      atlasLayersTotal: 32,
    },
  });
  assert.ok(report.errors.some((e) => e.includes('atlasFaces remained 0')));
  assert.ok(report.errors.some((e) => e.includes('atlasLayersReady remained 0')));
});

test('spike.js: atlas mediaMode validates populatedLayers/zeroLayers/darkLayers health', async () => {
  const healthy = await runSpikeSandbox({
    search: '?spikeRun=test-atlas-health-ok&spikeSec=2&mediaMode=atlas',
    slotsFactory: () => [],
    cardMediaOverride: {
      mediaMode: 'atlas',
      slots: 129,
      atlasFaces: 129,
      atlasLayersReady: 32,
      atlasLayersTotal: 32,
      populatedLayers: 32,
      zeroLayers: 0,
      darkLayers: 2,
    },
  });
  assert.equal(healthy.report.errors.length, 0, JSON.stringify(healthy.report.errors));
  assert.deepEqual(healthy.report.assetReport.atlasHealth, {
    populatedLayers: 32,
    zeroLayers: 0,
    darkLayers: 2,
  });

  const zeroFail = await runSpikeSandbox({
    search: '?spikeRun=test-atlas-zero&spikeSec=2&mediaMode=atlas',
    slotsFactory: () => [],
    cardMediaOverride: {
      mediaMode: 'atlas',
      slots: 129,
      atlasFaces: 129,
      atlasLayersReady: 32,
      atlasLayersTotal: 32,
      populatedLayers: 32,
      zeroLayers: 4,
      darkLayers: 4,
    },
  });
  assert.ok(zeroFail.report.errors.some((e) => e.includes('atlas zero-layer health failed')));

  const darkFail = await runSpikeSandbox({
    search: '?spikeRun=test-atlas-dark&spikeSec=2&mediaMode=atlas',
    slotsFactory: () => [],
    cardMediaOverride: {
      mediaMode: 'atlas',
      slots: 129,
      atlasFaces: 129,
      atlasLayersReady: 32,
      atlasLayersTotal: 32,
      populatedLayers: 32,
      zeroLayers: 0,
      darkLayers: 32,
    },
  });
  assert.ok(darkFail.report.errors.some((e) => e.includes('atlas dark-layer health failed')));
});

test('spike report: formats mediaMode and atlasFaces/atlasLayersReady for atlas vs dom comparison', async () => {
  const out = await mkdtemp(join(tmpdir(), 'ccp-spike-media-report-'));
  try {
    await mkdir(join(out, 'runs'));
    await writeFile(join(out, 'runs', 'atlas-run.json'), JSON.stringify({
      run: 'atlas-run',
      hashes: { match: true },
      race: {
        fpsMean: 60, worst1sFps: 59, hitches100: 0, tier: 'high',
        mediaMode: 'atlas', maxFaces: 129, atlasFaces: 129, atlasLayersReady: 32, atlasLayersTotal: 32,
      },
      assetReport: {
        mediaMode: 'atlas', mediaRowsSent: 96, mediaPoolTotal: 148,
        countsByExt: { gif: 85, mp4: 32, jpg: 14, png: 9, webp: 8 },
        maxFaces: 129, atlasFaces: 129, atlasLayersReady: 32, atlasLayersTotal: 32,
      },
    }));
    await writeFile(join(out, 'runs', 'dom-run.json'), JSON.stringify({
      run: 'dom-run',
      hashes: { match: true },
      race: {
        fpsMean: 58, worst1sFps: 52, hitches100: 0, tier: 'high',
        mediaMode: 'dom', maxFaces: 12,
      },
      assetReport: {
        mediaMode: 'dom', mediaRowsSent: 96, mediaPoolTotal: 148, maxFaces: 12,
      },
    }));
    const result = spawnSync(process.execPath, [join(kit, 'make-report.mjs'), out], { encoding: 'utf8' });
    assert.equal(result.status, 0, result.stderr);
    const report = await readFile(join(out, 'report.md'), 'utf8');
    const atlasRow = report.split('\n').find((line) => line.startsWith('| atlas-run |'));
    const domRow = report.split('\n').find((line) => line.startsWith('| dom-run |'));
    assert.ok(atlasRow && atlasRow.includes('| atlas | 129 (32/32) | MEETS BAR |'), atlasRow);
    assert.ok(domRow && domRow.includes('| dom | 12 | MEETS BAR |'), domRow);
    assert.ok(report.includes('- media: mode=atlas, maxFaces=129, atlasFaces=129, atlasLayers=32/32'));
  } finally {
    await rm(out, { recursive: true, force: true });
  }
});

test('electron-main: pickHorizontalDisplay prefers horizontal primary else top-right horizontal and centers', () => {
  const dp1Vert = { id: 'DP-1', bounds: { x: 0, y: 485, width: 1440, height: 2560 }, workArea: { x: 0, y: 485, width: 1440, height: 2560 } };
  const dp2TopRight = { id: 'DP-2', bounds: { x: 1440, y: 0, width: 2496, height: 1404 }, workArea: { x: 1440, y: 0, width: 2496, height: 1404 } };
  const dp3BottomRight = { id: 'DP-3', bounds: { x: 1440, y: 1404, width: 3328, height: 1872 }, workArea: { x: 1440, y: 1404, width: 3328, height: 1833 } };

  // Horizontal primary (DP-3) wins even when DP-2 is higher
  const pickedPrim = pickHorizontalDisplay([dp1Vert, dp2TopRight, dp3BottomRight], dp3BottomRight);
  assert.equal(pickedPrim.id, 'DP-3');
  const boundsPrim = centerBoundsForDisplay(pickedPrim, 1920, 1080);
  assert.equal(boundsPrim.x, 1440 + Math.round((3328 - 1920) / 2));
  assert.equal(boundsPrim.y, 1404 + Math.round((1833 - 1080) / 2));

  // Vertical left primary (DP-1) falls back to top-right horizontal (DP-2), never DP-1
  const dp2TopLeftHoriz = { id: 'DP-L', bounds: { x: 0, y: 0, width: 1920, height: 1080 }, workArea: { x: 0, y: 0, width: 1920, height: 1080 } };
  const pickedFallback = pickHorizontalDisplay([dp1Vert, dp3BottomRight, dp2TopLeftHoriz, dp2TopRight], dp1Vert);
  assert.equal(pickedFallback.id, 'DP-2');

  // Ozone X11 enforcement: forces x11 when DISPLAY or SPIKE_WEBGPU=1, honors explicit --ozone-platform, preserves pure Wayland
  assert.equal(shouldForceX11Ozone(['electron', 'electron-main.js'], { DISPLAY: ':0' }), true);
  assert.equal(shouldForceX11Ozone(['electron', 'electron-main.js'], { WAYLAND_DISPLAY: 'wayland-1', SPIKE_WEBGPU: '1' }), true);
  assert.equal(shouldForceX11Ozone(['electron', 'electron-main.js'], { WAYLAND_DISPLAY: 'wayland-1', SPIKE_WEBGPU: '0' }), false);
  assert.equal(shouldForceX11Ozone(['electron', 'electron-main.js', '--ozone-platform=wayland'], { DISPLAY: ':0', SPIKE_WEBGPU: '1' }), false);
  assert.equal(shouldForceX11Ozone(['electron', 'electron-main.js', '--ozone-platform', 'wayland'], { DISPLAY: ':0' }), false);
});

test('rt-spike runners: centered windows, no 0,0 placement, default SPIKE_MEDIA_DIR, and wk-bench Gst/throttle helpers', async () => {
  const electronMain = await readFile(join(kit, 'electron-main.js'), 'utf8');
  assert.ok(!/new BrowserWindow\(\{[^}]*\bx:\s*0\b/.test(electronMain));
  assert.ok(electronMain.includes('x: centered.x'));
  assert.ok(electronMain.includes('pickHorizontalDisplay'));
  assert.ok(electronMain.includes("appendSwitch('ozone-platform', 'x11')"));
  assert.ok(electronMain.includes('win.focus()'));

  const runSh = await readFile(join(kit, 'run.sh'), 'utf8');
  assert.ok(!runSh.includes('--window-position=0,0'));
  assert.ok(runSh.includes('--ozone-platform=x11'));
  assert.ok(runSh.includes('SPIKE_MEDIA_DIR="/home/mich/ccp media"'));
  assert.ok(runSh.includes('SPIKE_MEDIA_MODE="${SPIKE_MEDIA_MODE:-atlas}"'));
  assert.ok(runSh.includes('SPIKE_GDK_BACKEND'));
  assert.ok(runSh.includes('${SPIKE_MEDIA_DIR+x}'));

  const wkBench = await readFile(join(kit, 'wk-bench.py'), 'utf8');
  assert.ok(!wkBench.includes('win.move(0, 0)'));
  assert.ok(wkBench.includes('pick_horizontal_monitor'));
  assert.ok(wkBench.includes('map-event'));

  const pyTest = spawnSync('/usr/bin/python3', [
    '-c',
    `import importlib.util, sys
spec = importlib.util.spec_from_file_location('wk_bench', sys.argv[1])
mod = importlib.util.module_from_spec(spec)
spec.loader.exec_module(mod)

# Horizontal monitor selection: vertical primary falls back to top-right horizontal
dp1 = {'index': 0, 'x': 0, 'y': 485, 'width': 1440, 'height': 2560, 'primary': True}
dp2 = {'index': 1, 'x': 1440, 'y': 0, 'width': 2496, 'height': 1404, 'primary': False}
dp3 = {'index': 2, 'x': 1440, 'y': 1404, 'width': 3328, 'height': 1833, 'primary': False}
assert mod.pick_horizontal_monitor_rect([dp1, dp3, dp2])['index'] == 1

# Horizontal primary wins over top-right
dp3_prim = dict(dp3, primary=True)
dp1_non = dict(dp1, primary=False)
assert mod.pick_horizontal_monitor_rect([dp1_non, dp2, dp3_prim])['index'] == 2

# Throttle divisor helpers
assert mod.choose_high_rate_throttle_fps(500, 61) == 100
assert mod.choose_high_rate_throttle_fps(144, 61) == 72
assert mod.choose_high_rate_throttle_fps(60, 61) is None

# Wayland 500 Hz + NVIDIA SHM picks 100
env_wl = {'GDK_BACKEND': 'wayland'}
mod.apply_webkit_env(env=env_wl, exists=lambda p: p == '/proc/driver/nvidia/version', mon_refresh_mhz=500000)
assert env_wl['WEBKIT_DMABUF_RENDERER_FORCE_SHM'] == '1'
assert env_wl['WEBKIT_GST_DISABLE_GL_SINK'] == '1'
assert env_wl['WEBKIT_GST_ALLOW_PLAYBACK_OF_INVISIBLE_VIDEOS'] == '1'
assert env_wl['WEBKIT_GST_USE_PLAYBIN3'] == '1'
assert 'nvh264dec:1' in env_wl['GST_PLUGIN_FEATURE_RANK']
assert env_wl['WEBKIT_DISPLAY_REFRESH_THROTTLE_FPS'] == '100'

# GDK_BACKEND=x11 leaves WEBKIT_DISPLAY_REFRESH_THROTTLE_FPS unset by default (avoids 60fps rejection)
env_x11 = {'GDK_BACKEND': 'x11'}
mod.apply_webkit_env(env=env_x11, exists=lambda p: p == '/proc/driver/nvidia/version', mon_refresh_mhz=350551, drm_hz=500)
assert 'WEBKIT_DISPLAY_REFRESH_THROTTLE_FPS' not in env_x11

# SPIKE_THROTTLE_FPS=auto with <= 60000 mHz or 0 leaves throttle unset
for mhz in (0, 60000):
    env_auto_60 = {'SPIKE_THROTTLE_FPS': 'auto'}
    mod.apply_webkit_env(env=env_auto_60, exists=lambda p: p == '/proc/driver/nvidia/version', mon_refresh_mhz=mhz)
    assert 'WEBKIT_DISPLAY_REFRESH_THROTTLE_FPS' not in env_auto_60

env_auto_500 = {'SPIKE_THROTTLE_FPS': 'auto'}
mod.apply_webkit_env(env=env_auto_500, exists=lambda p: p == '/proc/driver/nvidia/version', mon_refresh_mhz=500000)
assert env_auto_500['WEBKIT_DISPLAY_REFRESH_THROTTLE_FPS'] == '100'

env_off = {'SPIKE_THROTTLE_FPS': '0'}
mod.apply_webkit_env(env=env_off, exists=lambda p: p == '/proc/driver/nvidia/version', mon_refresh_mhz=500000)
assert 'WEBKIT_DISPLAY_REFRESH_THROTTLE_FPS' not in env_off
`,
    join(kit, 'wk-bench.py'),
  ], { encoding: 'utf8' });
  assert.equal(pyTest.status, 0, pyTest.stderr);
});
