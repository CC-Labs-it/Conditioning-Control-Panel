// node --test dome/house/tests/own-late.test.mjs   lane OWNLATE (owner report 2026-12-11 on the live house page: "i
// entered and seems connected but i wanted to use my media and they arent showing"). On the website the CCP app's
// bridge mostly turns on after the page read its manifest and words, and nothing read them again. The real
// feed/media.js, presets/index.js and core/bridge.js against a site seam and a stand-in PC: the PC's own pictures and
// words arrive when the bridge comes on late, once per change, and leave when it goes. Counts only, never a phrase.
import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

const here = path.dirname(fileURLToPath(import.meta.url));
const webRoot = path.resolve(here, '..', '..', '..');
registerHooks({
  resolve(spec, ctx, next) {
    if (spec.startsWith('/dtrh/')) return { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true };
    return next(spec, ctx);
  },
});

const M = await import('../../core/mine.js');
const { createMedia } = await import('../../feed/media.js');
const { createDome } = await import('../../core/state.js');
const { installPresets } = await import('../../presets/index.js');
const { packFor } = await import('../../presets/table.js');
const { createBridge } = await import('../../core/bridge.js');
const { resetDomeHost, domeHost, CONFIG_GLOBAL } = await import('../../core/webhost.js');
const { followOwn } = await import('../ownLate.js');
const { fakeStorage } = await import('../../tests/c-fakes.mjs');
const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');

const PC = 'https://192.168.1.50:47820/';
const TOKEN = 'T'.repeat(40);
const OWN_PICS = 3, OWN_CLIPS = 1, PHRASES = ['ONE', 'TWO'];

/** The website's seam: an empty inner manifest, a live Scrolller pool of `remote` pictures, the relay, no own files. */
function useSite({ remote = 5, live = true } = {}) {
  globalThis.window = { [CONFIG_GLOBAL]: {
    manifest: async () => ({ images: [], videos: [] }),
    pool: async (q) => ({ seq: 1, videos: [], state: { live, switchOn: true, reason: 'consent given', asked: q.niches },
      images: live ? Array.from({ length: remote }, (_, i) => ({ name: `online100:hypno-p${i}.jpg`, url: `https://cdn.example.invalid/p${i}.jpg`, niche: 'hypno' })) : [] }),
    remote: (u) => '/relay?u=' + encodeURIComponent(u),
    ownFiles: false,
  } };
  resetDomeHost();
}
/** A stand-in CCP app on the PC: hello, its own pictures (opaque ids), its active words; every ask counted by route. */
function pcFetch(asks = {}) {
  return async (url) => {
    const u = new URL(url);
    asks[u.pathname] = (asks[u.pathname] || 0) + 1;
    if (u.searchParams.get('t') !== TOKEN) return { ok: false, status: 401, json: async () => null };
    const ok = (body) => ({ ok: true, status: 200, json: async () => body });
    if (u.pathname === '/__bridge/hello') return ok({ app: 'ccp', version: 'standin' });
    if (u.pathname === '/__media/manifest.json') {
      return ok({ images: Array.from({ length: OWN_PICS }, (_, i) => ({ url: `/__media/own/own${i}.jpg` })),
        videos: Array.from({ length: OWN_CLIPS }, (_, i) => ({ url: `/__media/own/clip${i}.mp4` })), web: { source: 'mixed', consent: true, offline: false } });
    }
    if (u.pathname === '/__dome/subliminals.json') return ok({ phrases: PHRASES });
    return { ok: false, status: 404, json: async () => null };
  };
}
function fakeSwitches(values = {}) {
  const opts = new Map();
  return {
    option(name, choices, fb) { if (!opts.has(name)) opts.set(name, { value: values[name] || fb, ls: new Set() }); return opts.get(name).value; },
    optionValue: (n) => (opts.get(n) || {}).value || null,
    onOption(n, f) { const o = opts.get(n); o.ls.add(f); return () => o.ls.delete(f); },
    setOption(n, v) { const o = opts.get(n); if (o.value === v) return v; o.value = v; for (const f of o.ls) f(v); return v; },
  };
}
const settle = async (n = 30) => { for (let k = 0; k < n; k++) await new Promise((r) => setTimeout(r, 0)); };

/** A house on the website, paired with the PC but the bridge not on yet, its media loaded and its words read. */
async function siteHouse({ stored = null, words = null, remote = 5, live = true } = {}) {
  useSite({ remote, live });
  const asks = {};
  const fetchFn = pcFetch(asks);
  const bridge = createBridge({ fetchFn, storage: fakeStorage(), permissions: null });
  domeHost().setBridge(bridge);
  assert.equal(bridge.set({ url: PC, token: TOKEN }, 'intent'), true);
  const dome = createDome();
  const heard = [];
  dome.on('pictures', (r) => heard.push(r));
  const storage = fakeStorage();
  if (stored) storage.setItem(M.PICTURES_KEY, stored);
  const presets = await installPresets({ dome, switches: fakeSwitches(words ? { words } : {}), search: '?preset=goon', storage: fakeStorage(), fetchFn, bridge: null });
  presets.start();
  const media = createMedia({ THREE, renderer: {}, search: '?niches=hypno', dome, storage });
  await media.load();
  return { bridge, media, presets, dome, heard, asks };
}

test('the diagnosis: the manifest read before the bridge was on has none of the PC\'s pictures, and turning it on alone adds none', async () => {
  const h = await siteHouse();
  let p = h.media.pictures();
  assert.deepEqual([p.own, p.remote, p.value, p.offer.choices.mine.on, p.offer.choices.mine.why], [0, 5, 'scrolller', false, 'site']);
  assert.equal(await h.bridge.connect({ pressed: true }), 'on');
  await settle();
  p = h.media.pictures();
  assert.equal(p.own, 0, 'nothing asked the PC for its pictures: the load had already run');
  assert.deepEqual([p.offer.choices.mine.on, p.offer.choices.mine.why], [false, 'empty'], 'my media stays off as "empty" with the PC connected');
  assert.equal(h.asks['/__media/manifest.json'] || 0, 0);
  h.media.dispose();
});

test('a late bridge on: the PC\'s pictures join once, my media and both are offered, the app\'s mix is the default', async () => {
  const h = await siteHouse();
  let offers = 0;
  const f = followOwn({ bridge: h.bridge, media: h.media, presets: h.presets, wordsOnAtStart: false, onOffer: () => offers++ });
  await f.check();
  assert.equal(h.asks['/__media/manifest.json'] || 0, 0, 'nothing asked before the bridge is on');
  await h.bridge.connect({ pressed: true });
  await settle();
  const p = h.media.pictures();
  assert.equal(p.own, OWN_PICS + OWN_CLIPS, 'own count > 0');
  assert.deepEqual([p.offer.choices.mine.on, p.offer.choices.both.on, p.offer.choices.scrolller.on], [true, true, true]);
  assert.equal(p.value, 'both', 'no pick stored: the CCP app\'s own mix (mixed) is the default, as at a load with the bridge on');
  assert.equal(h.media.items.filter((it) => !it.remote).length, OWN_PICS + OWN_CLIPS, 'the own pictures are on the dome\'s list');
  assert.ok(h.media.items.filter((it) => !it.remote).every((it) => it.id.startsWith('pc/') && it.url.startsWith('https://192.168.1.50:47820/__media/own/')));
  assert.equal(h.heard.length, 1, 'the dome heard the change as a pictures switch');
  assert.equal(h.heard[0].added.length, OWN_PICS + OWN_CLIPS);
  assert.equal(h.asks['/__media/manifest.json'], 1);
  assert.ok(offers >= 1, 'an open menu is told to draw the new offers');
  // a check running again while on is not a drop, and asks the PC for nothing more
  await h.bridge.connect();
  await settle();
  await f.check();
  assert.equal(h.asks['/__media/manifest.json'], 1, 'once per change to on, no fetch loop');
  assert.equal(h.media.pictures().own, OWN_PICS + OWN_CLIPS);
  f.dispose(); h.media.dispose();
});

test('a stored pick of my media takes effect when the bridge comes on, and then only the PC\'s pictures show', async () => {
  const h = await siteHouse({ stored: 'mine' });
  assert.equal(h.media.pictures().value, 'scrolller', 'not offered yet: the pick falls back');
  const f = followOwn({ bridge: h.bridge, media: h.media, presets: h.presets, wordsOnAtStart: false });
  await h.bridge.connect({ pressed: true });
  await settle();
  const p = h.media.pictures();
  assert.equal(p.value, 'mine');
  assert.ok(h.media.items.length === OWN_PICS + OWN_CLIPS && h.media.items.every((it) => !it.remote));
  assert.equal(h.heard.at(-1).shed, 5, 'the Scrolller pictures were turned over');
  assert.ok(h.media.showing(h.media.items[0]));
  f.dispose(); h.media.dispose();
});

test('the bridge drops: the PC\'s pictures leave, the pick falls back, no blank walls; a re-connect asks once more', async () => {
  const h = await siteHouse({ stored: 'mine' });
  const f = followOwn({ bridge: h.bridge, media: h.media, presets: h.presets, wordsOnAtStart: false });
  await h.bridge.connect({ pressed: true });
  await settle();
  assert.equal(h.media.pictures().own, OWN_PICS + OWN_CLIPS);
  h.bridge.forget();
  await settle();
  let p = h.media.pictures();
  assert.equal(p.own, 0, 'own items gone');
  assert.deepEqual([p.value, p.offer.choices.mine.on, p.offer.choices.mine.why], ['scrolller', false, 'site']);
  assert.equal(h.media.items.length, 5, 'the Scrolller pictures are back on the walls');
  assert.ok(h.media.items.every((it) => it.remote));
  assert.equal(h.heard.at(-1).shed, OWN_PICS + OWN_CLIPS);
  assert.equal(h.heard.at(-1).added.length, 5);
  // the next pairing (the app restarted, a fresh intent) asks the PC again, once
  h.bridge.set({ url: PC, token: TOKEN }, 'intent');
  await h.bridge.connect({ pressed: true });
  await settle();
  p = h.media.pictures();
  assert.deepEqual([p.own, p.value], [OWN_PICS + OWN_CLIPS, 'mine'], 'the stored pick is back in force');
  assert.equal(h.asks['/__media/manifest.json'], 2);
  f.dispose(); h.media.dispose();
});

test('a dome with no Scrolller at the load (no consent on the site) gets the PC\'s pictures as its first set', async () => {
  const h = await siteHouse({ live: false });
  assert.deepEqual([h.media.items.length, h.media.pictures().value], [0, null]);
  let told = null;
  const f = followOwn({ bridge: h.bridge, media: h.media, presets: h.presets, wordsOnAtStart: false, onPictures: (r) => { told = r; } });
  await h.bridge.connect({ pressed: true });
  await settle();
  assert.equal(h.media.items.length, OWN_PICS + OWN_CLIPS);
  assert.equal(h.media.pictures().value, 'mine', 'only my media is offered');
  assert.ok(told && told.added.length === OWN_PICS + OWN_CLIPS, 'the house is told, so it can deal a dome it never dealt');
  f.dispose(); h.media.dispose();
});

test('the words: my words offered when the bridge comes on late, a stored pick of them takes effect, gone when it drops', async () => {
  const h = await siteHouse({ words: 'mine' });
  let w = h.presets.words();
  assert.deepEqual([w.own, w.offer.choices.mine.on, w.offer.choices.mine.why, w.value], [0, false, 'site', 'preset']);
  assert.deepEqual([...h.dome.preset.words], packFor('goon').words);
  const by = [];
  h.dome.on('preset', (pr, meta) => by.push(meta.by));
  const f = followOwn({ bridge: h.bridge, media: h.media, presets: h.presets, wordsOnAtStart: false });
  await h.bridge.connect({ pressed: true });
  await settle();
  w = h.presets.words();
  assert.deepEqual([w.own, w.offer.choices.mine.on, w.value], [PHRASES.length, true, 'mine']);
  assert.deepEqual([...h.dome.preset.words], PHRASES, 'the stored pick of my words is in force');
  assert.deepEqual(by, ['words'], 'every lane heard the words change');
  assert.equal(h.asks['/__dome/subliminals.json'], 1);
  h.bridge.forget();
  await settle();
  w = h.presets.words();
  assert.deepEqual([w.own, w.offer.choices.mine.on, w.value], [0, false, 'preset']);
  assert.deepEqual([...h.dome.preset.words], packFor('goon').words, 'the preset\'s words are back');
  f.dispose(); h.media.dispose();
});

test('the words with no pick stored: my words offered, the preset\'s words kept until the player picks', async () => {
  const h = await siteHouse();
  const f = followOwn({ bridge: h.bridge, media: h.media, presets: h.presets, wordsOnAtStart: false });
  await h.bridge.connect({ pressed: true });
  await settle();
  const w = h.presets.words();
  assert.deepEqual([w.own, w.offer.choices.mine.on, w.value], [PHRASES.length, true, 'preset']);
  assert.equal(h.presets.setWords('mine'), true);
  assert.deepEqual([...h.dome.preset.words], PHRASES);
  f.dispose(); h.media.dispose();
});

test('a bridge on before the follower: the first check catches it; on the kit nothing is asked', async () => {
  const h = await siteHouse();
  await h.bridge.connect({ pressed: true });
  const f = followOwn({ bridge: h.bridge, media: h.media, presets: h.presets, wordsOnAtStart: false });
  await f.check();
  await settle();
  assert.equal(h.media.pictures().own, OWN_PICS + OWN_CLIPS);
  assert.equal(h.presets.words().own, PHRASES.length);
  f.dispose(); h.media.dispose();
  // the kit already is the PC: syncOwn moves nothing there
  globalThis.window = {};
  resetDomeHost();
  const kitMedia = createMedia({ THREE, renderer: {}, search: '?niches=hypno', dome: createDome(), storage: fakeStorage() });
  assert.deepEqual(await kitMedia.syncOwn(), { same: true });
  kitMedia.dispose();
  delete globalThis.window;
  resetDomeHost();
});
