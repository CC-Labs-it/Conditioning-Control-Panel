// Node tests for the web host's mounts-and-sources seam (webhost/config.js) in both of its modes: the kit server on
// the owner's PC (no config: every path stays the kit's root path) and the website's /dtrh-vr/ copy (a production
// host sets window.__dtrhWebHostConfig). Covers the config itself, the worker's mount table, the worker url, the
// stinger mount, the pass-through naming and one whole `ready` answered by createWebHost in each mode.
// Plain data and stubs only: nothing here can say a picture drew or a sound played.
import test from 'node:test';
import assert from 'node:assert/strict';
import vm from 'node:vm';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { resolveConfig, webhostConfig, KIT_DEFAULTS, CONFIG_GLOBAL, kitRemote, isSameOriginPath, isSameOriginTarget } from '../config.js';
import { routeRemote, passThroughUrl, REMOTE_PATH } from '../remoteMedia.js';
import { workerUrl } from '../vhost.js';

const RELAY = (u) => '/api/backroom/m?u=' + encodeURIComponent(u);
const CDN_IMG = 'https://images.scrolller.com/abc/def-1280x720.webp';
const CDN_LOOP = 'https://v.scrolller.com/ghi/jkl-640x360.mp4';

test('no config is the kit: root mounts, the two kit fetches, the kit pass-through', async () => {
  const asked = [];
  const cfg = resolveConfig(null, { fetchJson: async (u) => { asked.push(u); return { from: u }; } });
  assert.equal(cfg.mode, 'kit');
  assert.equal(cfg.mountBase, '');
  assert.equal(cfg.sfxBase, '/__sfx/');
  assert.deepEqual(await cfg.info(), { from: '/__kit/dtrh-info.json' });
  assert.deepEqual(await cfg.manifest(), { from: '/__media/manifest.json' });
  assert.deepEqual(asked, [KIT_DEFAULTS.infoUrl, KIT_DEFAULTS.manifestUrl]);
  assert.equal(cfg.remote(CDN_IMG), passThroughUrl(CDN_IMG), 'byte for byte the kit server path');
  assert.equal(kitRemote(CDN_IMG), REMOTE_PATH + encodeURIComponent(CDN_IMG));
  const off = cfg.onManifest(() => assert.fail('the kit never sends a later manifest'));
  assert.equal(typeof off, 'function');
  // the global is read when present and ignored when absent
  globalThis.window = {};
  assert.equal(webhostConfig().mode, 'kit');
  globalThis.window[CONFIG_GLOBAL] = { mountBase: '/dtrh-vr' };
  assert.equal(webhostConfig().mountBase, '/dtrh-vr');
  delete globalThis.window;
});

test('a production config moves the mounts, hands over info and manifest without a fetch, and names its relay', async () => {
  const listeners = [];
  const cfg = resolveConfig({
    mountBase: '/dtrh-vr/',
    sfxBase: '/dtrh-vr/__sfx/',
    info: () => ({ content: false, art: true }),
    manifest: async () => ({ images: [{ name: 'online100:a.webp', url: CDN_IMG }], videos: [] }),
    remote: RELAY,
    onManifest: (fn) => { listeners.push(fn); return () => listeners.splice(listeners.indexOf(fn), 1); },
  }, { fetchJson: async () => assert.fail('a production host never makes the page fetch the kit records') });
  assert.equal(cfg.mode, 'site');
  assert.equal(cfg.mountBase, '/dtrh-vr', 'one trailing slash is trimmed');
  assert.equal(cfg.sfxBase, '/dtrh-vr/__sfx/');
  assert.deepEqual(await cfg.info(), { content: false, art: true });
  assert.equal((await cfg.manifest()).images.length, 1);
  assert.equal(cfg.remote(CDN_IMG), '/api/backroom/m?u=' + encodeURIComponent(CDN_IMG));
  let got = null;
  const off = cfg.onManifest((m) => { got = m; });
  listeners[0]({ images: [], videos: [] });
  assert.deepEqual(got, { images: [], videos: [] });
  off();
  assert.equal(listeners.length, 0);
});

test('every bad field falls back to the kit, and nothing can point off the page\'s origin', async () => {
  for (const bad of ['//evil.example', 'https://evil.example', '../up', '/a/../b', 'dtrh-vr', '/a b', '/a%2e%2e', '/a\\b', 7, null]) {
    assert.equal(resolveConfig({ mountBase: bad }).mountBase, '', `mountBase ${JSON.stringify(bad)}`);
  }
  for (const bad of ['/dtrh-vr/__sfx', '//x/', 'https://x/', '/a/../', 5]) {
    assert.equal(resolveConfig({ sfxBase: bad }).sfxBase, '/__sfx/', `sfxBase ${JSON.stringify(bad)}`);
  }
  // info and manifest that throw, reject or answer a non-object read as null (the host then boots with an empty pool)
  const cfg = resolveConfig({ info: () => { throw new Error('x'); }, manifest: async () => 'nope' });
  assert.equal(await cfg.info(), null);
  assert.equal(await cfg.manifest(), null);
  assert.equal(await resolveConfig({ manifest: () => Promise.reject(new Error('x')) }).manifest(), null);
  // a pass-through that answers off the origin, or throws, routes nothing
  assert.equal(resolveConfig({ remote: (u) => 'https://evil.example/m?u=' + u }).remote(CDN_IMG), null);
  assert.equal(resolveConfig({ remote: () => '//evil.example/x' }).remote(CDN_IMG), null);
  assert.equal(resolveConfig({ remote: () => { throw new Error('x'); } }).remote(CDN_IMG), null);
  assert.equal(resolveConfig({ remote: () => '/m?u=a#frag' }).remote(CDN_IMG), null);
  assert.ok(isSameOriginTarget(RELAY(CDN_IMG)));
  assert.ok(isSameOriginTarget(passThroughUrl(CDN_IMG)));
  assert.ok(isSameOriginPath('/dtrh-vr/__art'));
  assert.ok(!isSameOriginPath('/dtrh-vr/../x'));
});

test('routeRemote on the relay: same names, relay urls, the user\'s own files untouched, an unroutable entry dropped', () => {
  const manifest = {
    images: [{ name: 'mine.png', url: 'https://ccp.assets/images/mine.png' }, { name: 'online100:a.webp', url: CDN_IMG }],
    videos: [{ name: 'online100:loop:b.mp4', url: CDN_LOOP }],
  };
  const site = routeRemote(manifest, RELAY);
  assert.equal(site.routed, 2);
  assert.equal(site.dropped, 0);
  assert.equal(site.images[0].url, 'https://ccp.assets/images/mine.png');
  assert.equal(site.images[1].url, '/api/backroom/m?u=' + encodeURIComponent(CDN_IMG));
  assert.equal(new URLSearchParams(site.images[1].url.split('?')[1]).get('u'), CDN_IMG, 'the relay reads back the exact url');
  assert.equal(site.videos[0].name, 'online100:loop:b.mp4', 'the online and loop marks survive');
  const kit = routeRemote(manifest);
  assert.equal(kit.images[1].url, passThroughUrl(CDN_IMG), 'the default is still the kit pass-through');
  const bad = routeRemote(manifest, (u) => u);
  assert.equal(bad.routed, 0);
  assert.equal(bad.dropped, 2, 'a CDN url is never handed on in place of a same-origin one');
  assert.equal(bad.images.length, 1);
  assert.equal(bad.videos.length, 0);
});

/** Run webhost/sw.js in a bare worker scope at `scriptUrl`; returns where a request for `reqUrl` would go. */
async function swTarget(scriptUrl, reqUrl) {
  const src = readFileSync(fileURLToPath(new URL('../sw.js', import.meta.url)), 'utf8');
  const handlers = {};
  const fetched = [];
  const self = { location: new URL(scriptUrl), addEventListener: (t, fn) => { handlers[t] = fn; }, skipWaiting() {}, clients: { claim: async () => {} } };

  const ctx = vm.createContext({ self, URL, URLSearchParams, Headers, Response, fetch: async (t) => { fetched.push(t); return new Response(''); } });
  vm.runInContext(src, ctx);
  let responded = null;
  handlers.fetch({ request: new Request(reqUrl), respondWith: (p) => { responded = p; } });
  if (!responded) return null;
  await responded;
  return fetched[0];
}

test('the worker maps the ccp.* hosts onto the kit root, or onto the mounts its url names', async () => {
  const kit = 'http://localhost:8765/dtrh/webhost/sw.js';
  assert.equal(await swTarget(kit, 'https://ccp.art/bubbles/a.png'), 'http://localhost:8765/__art/bubbles/a.png');
  assert.equal(await swTarget(kit, 'https://ccp.assets/images/b.png?x=1'), 'http://localhost:8765/__media/images/b.png?x=1');
  assert.equal(await swTarget(kit, 'https://ccp.game/dtrh/c.js'), 'http://localhost:8765/dtrh/c.js');
  const site = 'https://app.example/dtrh-vr/webhost/sw.js?mounts=' + encodeURIComponent('/dtrh-vr');
  assert.equal(await swTarget(site, 'https://ccp.art/bubbles/a.png'), 'https://app.example/dtrh-vr/__art/bubbles/a.png');
  assert.equal(await swTarget(site, 'https://ccp.content/dtrh-vr/x.mp3'), 'https://app.example/dtrh-vr/__content/dtrh-vr/x.mp3');
  assert.equal(await swTarget(site, 'https://ccp.game/dtrh-vr/c.js'), 'https://app.example/dtrh-vr/c.js', 'ccp.game stays the web root');
  assert.equal(await swTarget(site, 'https://app.example/dtrh-vr/d.js'), null, 'the page\'s own files are left alone');
  for (const bad of ['//evil.example', '/a/../b', 'https://evil.example', '/a%2Fb']) {
    const u = 'https://app.example/dtrh-vr/webhost/sw.js?mounts=' + encodeURIComponent(bad);
    assert.equal(await swTarget(u, 'https://ccp.art/a.png'), 'https://app.example/__art/a.png', `a bad base ${bad} is the root`);
  }
});

test('the worker url is the kit\'s own without a base and carries the base with one', () => {
  const plain = workerUrl('');
  assert.ok(plain.endsWith('/webhost/sw.js'));
  assert.ok(!plain.includes('?'));
  assert.equal(workerUrl(), plain);
  const site = workerUrl('/dtrh-vr');
  assert.equal(site, plain + '?mounts=%2Fdtrh-vr');
  assert.equal(new URLSearchParams(site.split('?')[1]).get('mounts'), '/dtrh-vr');
});

test('the stinger router asks its own mount', async () => {
  globalThis.window = new EventTarget();
  const { createSfxRouter } = await import('../sfxRouter.js');
  const asked = [];
  const ctx = { decodeAudioData: (raw, res) => { res({}); }, createBufferSource: () => ({ connect() {}, start() {} }), createGain: () => ({ gain: {}, connect() {} }), destination: {} };
  const r = createSfxRouter({ getCtx: () => ctx, getOut: () => null, tap: () => false, loadHeadset: false, win: null, muted: () => false, ducked: () => false,
    fetchImpl: async (u) => { asked.push(u); return { ok: true, arrayBuffer: async () => new ArrayBuffer(4) }; }, mount: '/dtrh-vr/__sfx/' });
  await r.buffer('golden_pop');
  assert.deepEqual(asked, ['/dtrh-vr/__sfx/golden_pop.mp3']);
  const r2 = createSfxRouter({ getCtx: () => ctx, loadHeadset: false, win: null, fetchImpl: async (u) => { asked.push(u); return { ok: false, status: 404 }; } });
  await r2.buffer('ui_click');
  assert.equal(asked[1], '/__sfx/ui_click.mp3', 'the default is the kit mount');
  delete globalThis.window;
});

/** One `ready` answered by createWebHost under a stub browser; returns what it posted, fetched and registered. */
async function bootHost(config, kitAnswers = {}) {
  const win = new EventTarget();
  win.localStorage = { getItem: () => null, setItem() {}, removeItem() {} };
  if (config) win[CONFIG_GLOBAL] = config;
  const registered = [];
  const fetched = [];
  const prev = { window: globalThis.window, location: globalThis.location, fetch: globalThis.fetch, nav: Object.getOwnPropertyDescriptor(globalThis, 'navigator'), document: globalThis.document };
  globalThis.window = win;
  globalThis.location = { search: '?host=web', reload() {} };
  globalThis.document = { querySelector: () => null };
  Object.defineProperty(globalThis, 'navigator', { configurable: true, value: { serviceWorker: {
    controller: {}, register: async (u, o) => { registered.push([u, o && o.scope]); return {}; }, addEventListener() {},
  } } });
  globalThis.fetch = async (u) => {
    fetched.push(String(u));
    const body = kitAnswers[String(u)];
    return body ? { ok: true, json: async () => JSON.parse(JSON.stringify(body)) } : { ok: false, status: 404, json: async () => null };
  };
  try {
    const { createWebHost } = await import('../host.js');
    const out = [];
    const host = createWebHost({ deliver: (m) => out.push(m) });
    host.receive({ type: 'ready' });
    for (let i = 0; i < 100 && !out.some((m) => m.type === 'loom-list'); i++) await new Promise((r) => setTimeout(r, 5));
    return { out, fetched, registered, dbg: win.__dtrhHost, content: win.CCP_CONTENT_READY };
  } finally {
    globalThis.window = prev.window; globalThis.location = prev.location; globalThis.fetch = prev.fetch; globalThis.document = prev.document;
    if (prev.nav) Object.defineProperty(globalThis, 'navigator', prev.nav);
  }
}

test('ready under the kit: the two kit records are fetched and Scrolller rides /__remote/', async () => {
  const r = await bootHost(null, {
    '/__kit/dtrh-info.json': { content: true },
    '/__media/manifest.json': { images: [{ name: 'online100:a.webp', url: CDN_IMG }], videos: [], web: { scrolllerState: { wanted: true } } },
  });
  assert.deepEqual(r.out.map((m) => m.type), ['init', 'meta', 'manifest', 'loom-list']);
  assert.ok(r.registered[0][0].endsWith('/webhost/sw.js'), 'the plain worker url');
  assert.ok(r.fetched.includes('/__kit/dtrh-info.json') && r.fetched.includes('/__media/manifest.json'));
  const m = r.out.find((x) => x.type === 'manifest');
  assert.equal(m.images[0].url, passThroughUrl(CDN_IMG));
  assert.equal(m.images[0].name, 'online100:a.webp');
  assert.equal(r.content, true);
  assert.equal(r.dbg.config.mode, 'kit');
  assert.equal(r.dbg.media.tubeAllScrolller, true);
});

test('ready on the website: no kit fetch, the worker names its mounts, rows ride the relay, a later manifest goes out', async () => {
  let later = null;
  const r = await bootHost({
    mountBase: '/dtrh-vr', sfxBase: '/dtrh-vr/__sfx/',
    info: () => ({ content: false }),
    manifest: async () => ({ images: [{ name: 'online100:a.webp', url: CDN_IMG }], videos: [{ name: 'online100:loop:b.mp4', url: CDN_LOOP }] }),
    remote: RELAY,
    onManifest: (fn) => { later = fn; return () => {}; },
  });
  assert.deepEqual(r.out.map((m) => m.type), ['init', 'meta', 'manifest', 'loom-list']);
  assert.ok(!r.fetched.some((u) => u.startsWith('/__')), 'nothing at the kit root is asked');
  assert.ok(r.registered[0][0].endsWith('/webhost/sw.js?mounts=%2Fdtrh-vr'));
  const m = r.out.find((x) => x.type === 'manifest');
  assert.equal(m.images[0].url, RELAY(CDN_IMG));
  assert.equal(m.videos[0].url, RELAY(CDN_LOOP));
  assert.equal(m.videos[0].name, 'online100:loop:b.mp4');
  assert.equal(r.content, false);
  assert.deepEqual(r.dbg.config, { mode: 'site', mountBase: '/dtrh-vr', sfxBase: '/dtrh-vr/__sfx/' });
  assert.equal(r.dbg.media.scrolller, 2);
  assert.equal(typeof later, 'function');
  const before = r.out.length;
  later({ images: [{ name: 'online100:c.webp', url: 'https://images.scrolller.com/c.webp' }], videos: [] });
  await new Promise((res) => setTimeout(res, 10));
  const again = r.out.slice(before).find((x) => x.type === 'manifest');
  assert.ok(again, 'a later manifest is posted');
  assert.equal(again.images[0].url, RELAY('https://images.scrolller.com/c.webp'));
});
