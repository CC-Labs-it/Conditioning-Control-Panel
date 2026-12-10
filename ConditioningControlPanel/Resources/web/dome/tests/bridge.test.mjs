// Lane PAGE (the CCP home bridge, 2026-12-10): core/bridge.js and the seam's third mode (core/webhost.js). The page
// talks to ONE origin besides its own (the PC's private address the CCP app sent), for exactly the bridge's routes,
// token added; anything else is refused. Fake fetches only: nothing here touches the network. Test hosts are private
// addresses that nothing answers.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readPair, routeAllowed, bridgeUrl, ownsUrl, htIdOf, mapManifest, mergeManifest, pairFromSearch, searchWithoutPair,
  privateHost, createBridge, BRIDGE } from '../core/bridge.js';
import { resolveDomeHost, cutRoutes, domeHost, resetDomeHost, CONFIG_GLOBAL, STATIC_LEVELS } from '../core/webhost.js';
import { itemOf } from '../feed/media.js';
import { fakeStorage } from './c-fakes.mjs';

const TOKEN = 'tok_' + 'a'.repeat(40);
const PC = 'https://192.168.1.50:47820/';
const pair = readPair({ url: PC, token: TOKEN });
const res = (status, body) => ({ ok: status >= 200 && status < 300, status, json: async () => body, headers: { get: () => null } });

test('a pairing is https on a private home address with a long url-safe token, and nothing else', () => {
  assert.deepEqual(pair, { origin: 'https://192.168.1.50:47820', base: 'https://192.168.1.50:47820/', token: TOKEN });
  assert.ok(readPair({ url: 'https://10.0.0.2:47821', token: TOKEN }));
  assert.ok(readPair({ url: 'https://172.20.1.1:47820/', token: TOKEN }));
  for (const url of ['http://192.168.1.50:47820/', 'https://8.8.8.8:47820/', 'https://172.32.0.1/', 'https://app.cclabs.app/',
    'https://192.168.1.50:47820/x', 'https://u:p@192.168.1.50/', 'https://192.168.1.50/?a=1', 'https://127.0.0.1:47820/', 'https://192.168.1.300/', 'nope']) {
    assert.equal(readPair({ url, token: TOKEN }), null, url);
  }
  assert.ok(readPair({ url: 'https://127.0.0.1:8605/', token: TOKEN }, { loopback: true }), 'loopback only when asked (the kit on this PC)');
  for (const token of ['short', 'a'.repeat(31), 'has space ' + 'a'.repeat(40), 'a'.repeat(129)]) assert.equal(readPair({ url: PC, token }), null);
  assert.equal(readPair(null), null);
  assert.equal(privateHost('192.168.0.1'), true);
  assert.equal(privateHost('11.0.0.1'), false);
});

test('only the bridge routes are addressed, each with the token; anything else is null', () => {
  for (const p of ['/__bridge/hello', '/__bridge/accept', '/__cut/resolve', '/__cut/media/107110', '/__cut/poster/9', '/__media/manifest.json',
    '/__media/own/a1B2_c-3', '/__media/own/abc123.gif', '/__dome/subliminals.json', '/__dome/fyp_stats.json']) assert.ok(routeAllowed(p), p);
  for (const p of ['/', '/__cut/pool.json', '/__cut/tracks.json', '/__cut/take', '/__remote/x', '/__dome/pool.json', '/__cut/media/abc',
    '/__media/own/../settings.json', '/__media/own/a/b', '/__media/images/x.jpg', '/api/vr/intent', '/__cut/media/1234567890']) assert.equal(routeAllowed(p), false, p);
  assert.equal(bridgeUrl(pair, '/__cut/resolve', { id: '107110' }), `https://192.168.1.50:47820/__cut/resolve?id=107110&t=${TOKEN}`);
  assert.equal(bridgeUrl(pair, '/__cut/media/5'), `https://192.168.1.50:47820/__cut/media/5?t=${TOKEN}`);
  assert.equal(bridgeUrl(pair, '/__cut/resolve', { t: 'other', id: '1' }), `https://192.168.1.50:47820/__cut/resolve?id=1&t=${TOKEN}`, 'a query never overrides the token');
  assert.equal(bridgeUrl(pair, '/__cut/pool.json'), null);
  assert.equal(bridgeUrl(null, '/__cut/resolve'), null);
  assert.ok(ownsUrl(pair, bridgeUrl(pair, '/__media/own/abc.jpg')));
  assert.equal(ownsUrl(pair, 'https://192.168.1.51:47820/__media/own/abc.jpg'), false, 'another address');
  assert.equal(ownsUrl(pair, 'https://192.168.1.50:47820/__cut/pool.json'), false, 'another route');
});

test('a video is resolved on the bridge by its id, from a bare id or a HypnoTube page address', () => {
  assert.equal(htIdOf('107110'), '107110');
  assert.equal(htIdOf('https://hypnotube.com/video/pink-static-107110.html'), '107110');
  assert.equal(htIdOf('https://www.hypnotube.com/video/107110/'), '107110');
  assert.equal(htIdOf('https://example.com/video/pink-static-107110.html'), null);
  assert.equal(htIdOf(''), null);
});

test('the address can carry a pairing; the page takes it out of its address', () => {
  const s = `?x=1&bridge=${encodeURIComponent(PC)}&bt=${TOKEN}&y=2`;
  assert.deepEqual(pairFromSearch(s), pair);
  assert.equal(searchWithoutPair(s), '?x=1&y=2');
  assert.equal(searchWithoutPair(`?bridge=${encodeURIComponent(PC)}&bt=${TOKEN}`), '');
  assert.equal(pairFromSearch('?x=1'), null);
  assert.equal(pairFromSearch(`?bridge=${encodeURIComponent('https://8.8.8.8/')}&bt=${TOKEN}`), null);
});

test('the PC manifest keeps only its own files, addressed on the bridge with no name; merged ahead of the site pictures', () => {
  const m = mapManifest(pair, {
    images: [{ name: 'C:/Users/x/secret.jpg', url: '/__media/own/abc.jpg' }, { name: 'x', url: 'https://cdn.example.invalid/a.jpg' }, { url: '/__media/images/a.jpg' }],
    videos: [{ name: 'v', url: '/__media/own/v1.mp4' }],
    web: { source: 'mixed', consent: true, offline: false, own: { images: [{ url: '/__media/own/o1.png' }], videos: [] }, extra: 'dropped' },
  });
  assert.deepEqual(m.images, [{ name: '', url: `https://192.168.1.50:47820/__media/own/abc.jpg?t=${TOKEN}` }]);
  assert.equal(m.videos.length, 1);
  assert.deepEqual(m.web, { source: 'mixed', consent: true, offline: false, own: { images: [{ name: '', url: `https://192.168.1.50:47820/__media/own/o1.png?t=${TOKEN}` }], videos: [] } });
  assert.equal(mapManifest(pair, null), null);
  const site = { images: [{ name: 's', url: '/api/backroom/m?u=1' }], videos: [], web: { scrolller: 3 } };
  const all = mergeManifest(site, m);
  assert.deepEqual(all.images.map((e) => e.url.slice(0, 20)), [m.images[0].url.slice(0, 20), '/api/backroom/m?u=1']);
  assert.equal(all.web.scrolller, 3);
  assert.equal(all.web.source, 'mixed');
  assert.equal(mergeManifest(site, null), site);
});

test('connect: on with the CCP app, refused (and forgotten) on a 401, unreached when nothing answers, wrong for anything else', async () => {
  const calls = [];
  let answer = () => res(200, { app: 'ccp', version: '7.5.0', routes: [] });
  const storage = fakeStorage();
  const b = createBridge({ fetchFn: async (url, init) => { calls.push({ url, init }); return answer(); }, storage, permissions: null });
  assert.equal(b.state, 'none');
  assert.equal(await b.connect(), 'none', 'no pairing, no request');
  assert.equal(calls.length, 0);
  assert.equal(b.set({ url: PC, token: TOKEN }), true);
  assert.equal(b.state, 'paired');
  assert.ok(JSON.parse(storage.getItem(BRIDGE.storeKey)).token === TOKEN);
  assert.equal(await b.connect({ pressed: true }), 'on');
  assert.equal(calls[0].url, `https://192.168.1.50:47820/__bridge/hello?t=${TOKEN}`);
  assert.equal(calls[0].init.headers.Authorization, 'Bearer ' + TOKEN);
  assert.equal(calls[0].init.credentials, 'omit');
  assert.equal(b.stats().version, '7.5.0');
  assert.equal(b.stats().presses, 1);
  answer = () => res(401, null);
  assert.equal(await b.fetchJson('/__dome/subliminals.json'), null);
  assert.equal(b.state, 'refused');
  assert.equal(b.pair, null);
  assert.equal(storage.getItem(BRIDGE.storeKey), null, 'a 401 drops the stored pairing');
  b.set({ url: PC, token: TOKEN });
  answer = () => { throw new TypeError('Failed to fetch'); };
  assert.equal(await b.connect({ pressed: true }), 'unreached');
  answer = () => res(200, { app: 'other' });
  assert.equal(await b.connect(), 'wrong');
  assert.equal(b.set({ url: 'https://8.8.8.8/', token: TOKEN }), false, 'a public address is never taken');
});

test('a stored pairing lasts a day; the page tries by itself only when the browser already allows it', async () => {
  let t = 1000;
  const storage = fakeStorage();
  const a = createBridge({ storage, now: () => t, fetchFn: async () => res(200, { app: 'ccp' }) });
  a.set({ url: PC, token: TOKEN });
  const b = createBridge({ storage, now: () => t });
  assert.equal(b.restore(), true);
  assert.equal(b.state, 'paired');
  t += BRIDGE.keepMs + 1;
  assert.equal(createBridge({ storage, now: () => t }).restore(), false);
  const perm = (state) => ({ query: async ({ name }) => { if (name !== 'local-network-access') throw new TypeError('no'); return { state }; } });
  assert.equal(await createBridge({ permissions: perm('granted') }).mayTryAlone(), true);
  assert.equal(await createBridge({ permissions: perm('prompt') }).mayTryAlone(), false);
  assert.equal(await createBridge({ permissions: perm('denied') }).mayTryAlone(), false);
  assert.equal(await createBridge({ permissions: { query: async () => { throw new TypeError('unknown'); } } }).mayTryAlone(), true, 'no such permission here: no prompt to wait for');
});

test('whenSettled waits for a connect check that is running, and the accept page carries the token and the return', async () => {
  let release;
  const b = createBridge({ fetchFn: () => new Promise((r) => { release = () => r(res(200, { app: 'ccp' })); }) });
  b.set({ url: PC, token: TOKEN });
  const p = b.connect();
  assert.equal(b.state, 'trying');
  const w = b.whenSettled(5000);
  release();
  assert.equal(await w, 'on');
  await p;
  assert.equal(b.acceptUrl('https://app.cclabs.app/dome-vr/dome/house/index.html'),
    `https://192.168.1.50:47820/__bridge/accept?return=${encodeURIComponent('https://app.cclabs.app/dome-vr/dome/house/index.html')}&t=${TOKEN}`);
});

// ---- the seam's third mode -------------------------------------------------------------------------------------
const fakeBridge = (on = true, own = null) => ({ on, url: (p, q) => bridgeUrl(pair, p, q), owns: (u) => ownsUrl(pair, u), headers: () => ({ Authorization: 'Bearer ' + TOKEN }),
  manifest: async () => own, whenSettled: async () => 'on' });

test('the site with no bridge: the levels are static files beside the page, no pool, no hand levels, no video', () => {
  const c = cutRoutes('site');
  assert.ok(c.tracks().endsWith('/dome/' + STATIC_LEVELS.index));
  assert.ok(c.track('107110').endsWith('/dome/cut/tracks/107110.json'));
  assert.equal(c.track('../x'), null);
  assert.equal(c.pool(), null);
  assert.equal(c.hand('107110'), null);
  assert.equal(c.resolve('107110'), null);
  assert.equal(c.poster('107110'), null);
  assert.equal(c.canResolve(), false);
  const k = cutRoutes('kit');
  assert.equal(k.tracks(), '/__cut/tracks.json');
  assert.equal(k.track('5'), '/__cut/track/5.json');
  assert.equal(k.hand('5'), '/__cut/hand/5.json');
  assert.equal(k.pool(), '/__cut/pool.json');
  assert.equal(k.resolve('https://hypnotube.com/video/a-5.html'), '/__cut/resolve?u=' + encodeURIComponent('https://hypnotube.com/video/a-5.html'));
  assert.equal(k.media('/__cut/media/5'), '/__cut/media/5');
  assert.equal(k.poster('5'), '/__cut/poster/5');
});

test('mode bridge: the video, words, stats and own pictures come from the PC; the rest keeps the host rules', async () => {
  const site = resolveDomeHost({ manifest: async () => ({ images: [{ name: 's', url: '/relay/1' }], videos: [] }), ownFiles: false });
  assert.equal(site.mode, 'site');
  assert.equal(site.wordsUrl, null);
  assert.equal(site.statsUrl, null);
  assert.equal(site.ownFiles, false);
  const own = mapManifest(pair, { images: [{ url: '/__media/own/abc.jpg' }], videos: [], web: { source: 'mixed', consent: true, offline: false } });
  site.setBridge(fakeBridge(false, own));
  assert.equal(site.mode, 'site', 'paired but not on: still the site');
  assert.equal(site.cut.resolve('107110'), null);
  site.setBridge(fakeBridge(true, own));
  assert.equal(site.mode, 'bridge');
  assert.equal(site.base, 'site');
  assert.equal(site.ownFiles, true);
  assert.equal(site.wordsUrl, `https://192.168.1.50:47820/__dome/subliminals.json?t=${TOKEN}`);
  assert.equal(site.statsUrl, `https://192.168.1.50:47820/__dome/fyp_stats.json?t=${TOKEN}`);
  assert.equal(site.cut.resolve('https://hypnotube.com/video/pink-static-107110.html'), `https://192.168.1.50:47820/__cut/resolve?id=107110&t=${TOKEN}`);
  assert.equal(site.cut.media('/__cut/media/107110'), `https://192.168.1.50:47820/__cut/media/107110?t=${TOKEN}`);
  assert.equal(site.cut.media('https://media.hypnotube.com/x.mp4'), null, 'never a HypnoTube address handed on');
  assert.equal(site.cut.media('/__cut/pool.json'), null);
  assert.equal(site.cut.poster('107110'), `https://192.168.1.50:47820/__cut/poster/107110?t=${TOKEN}`);
  assert.ok(site.cut.tracks().endsWith('/dome/cut/tracks/index.json'), 'the levels stay static');
  assert.deepEqual(site.cut.headers(), { Authorization: 'Bearer ' + TOKEN });
  const m = await site.manifest();
  assert.deepEqual(m.images.map((e) => e.url.split('?')[0]), ['https://192.168.1.50:47820/__media/own/abc.jpg', '/relay/1']);
  assert.equal(m.web.source, 'mixed');
  assert.equal(site.bridgeOwnId(m.images[0].url), 'pc/abc.jpg');
  assert.equal(site.bridgeOwnId('https://192.168.1.50:47820/__cut/media/1?t=' + TOKEN), null);
  site.setBridge(null);
  assert.equal(site.mode, 'site');
  assert.equal(site.bridgeOwnId(m.images[0].url), null);
});

test('the kit with a bridge on: the video comes from the PC, the manifest stays the kit (it already is the PC)', async () => {
  const urls = [];
  const kit = resolveDomeHost(null, { fetchImpl: async (u) => { urls.push(u); return res(200, { images: [], videos: [] }); } });
  kit.setBridge(fakeBridge(true, { images: [{ name: '', url: 'x' }], videos: [], web: {} }));
  assert.equal(kit.mode, 'bridge');
  assert.equal(kit.base, 'kit');
  assert.ok(kit.cut.resolve('107110').startsWith('https://192.168.1.50:47820/__cut/resolve?id=107110'));
  assert.equal(kit.cut.tracks(), '/__cut/tracks.json');
  assert.deepEqual(await kit.manifest(), { images: [], videos: [] });
  assert.deepEqual(urls, ['/__media/manifest.json']);
});

test('the feed takes an own picture on the bridge by its opaque id, and nothing else off the page origin', () => {
  resetDomeHost();
  globalThis.window = { [CONFIG_GLOBAL]: { ownFiles: false } };
  try {
    const h = domeHost();
    h.setBridge(fakeBridge(true));
    const url = bridgeUrl(pair, '/__media/own/abc.gif');
    const it = itemOf({ name: '', url }, true);
    assert.equal(it.id, 'pc/abc.gif');
    assert.equal(it.url, url);
    assert.equal(it.remote, false);
    assert.equal(it.kind, 'gif');
    assert.equal(itemOf({ name: '', url: 'https://192.168.1.50:47820/__cut/media/1?t=' + TOKEN }, false), null);
    assert.equal(itemOf({ name: '', url: 'https://192.168.1.99:47820/__media/own/abc.gif' }, true), null);
    h.setBridge(fakeBridge(false));
    assert.equal(itemOf({ name: '', url }, true), null, 'not on: not taken');
  } finally { delete globalThis.window; resetDomeHost(); }
});
