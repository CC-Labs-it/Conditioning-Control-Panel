// node --test dome/tests/mine.test.mjs   pass 17, lane MINE: "Scrolller / my media" and "my words". The choice logic
// (what is offered when, the defaults, the hints), the media's pictures switch through the real feed/media.js, the
// dealer taking it the way it takes a niche switch, the words row through the real presets, and the switch reaching
// Play's shot bubbles through the real payload with the dome's own preset reader. How any of it looks in the
// headset is for the stills and the owner.
import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

const here = path.dirname(fileURLToPath(import.meta.url));
const webRoot = path.resolve(here, '..', '..');
registerHooks({
  resolve(spec, ctx, next) {
    if (spec.startsWith('/dtrh/')) return { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true };
    return next(spec, ctx);
  },
});

const M = await import('../core/mine.js');
const { createMedia } = await import('../feed/media.js');
const { createDealer } = await import('../feed/dealer.js');
const { createDome } = await import('../core/state.js');
const { installPresets } = await import('../presets/index.js');
const { packFor } = await import('../presets/table.js');
const { resetDomeHost, CONFIG_GLOBAL } = await import('../core/webhost.js');
const { fakeStorage } = await import('./c-fakes.mjs');
const THREE = await import('../../dtrh/vendor/three/three.module.min.js');

function useWindow(cfg) {
  globalThis.window = cfg ? { [CONFIG_GLOBAL]: cfg } : {};   // a page with no host config: the kit
  resetDomeHost();
}

// ---- the choice logic --------------------------------------------------------------------------------------------

test('a pictures choice lets the right items through: my media is the library, Scrolller the remote, both or none all', () => {
  const lib = { id: 'images/a.jpg', remote: false }, sc = { id: 'scrolller/x', remote: true };
  assert.deepEqual([M.sourceAllows('mine', lib), M.sourceAllows('mine', sc)], [true, false]);
  assert.deepEqual([M.sourceAllows('scrolller', lib), M.sourceAllows('scrolller', sc)], [false, true]);
  assert.deepEqual([M.sourceAllows('both', lib), M.sourceAllows('both', sc), M.sourceAllows(null, sc)], [true, true, true]);
  assert.equal(M.sourceAllows('both', null), false);
});

test('the kit\'s reading of the app: its own fields first, else the reasons and the ratio; why Scrolller is held back', () => {
  const st = (o) => ({ web: { scrolllerState: { wanted: true, switchOn: true, reason: 'media source online, consent given' }, ...o } });
  assert.deepEqual(M.readAppMedia(st({ source: 'mixed' })), { appSource: 'mixed', scrolller: { allowed: true, why: null } });
  assert.equal(M.readAppMedia(st({})).appSource, 'online', 'read from the reason');
  assert.equal(M.readAppMedia({}, null, { remotePct: 40 }).appSource, 'mixed', 'read from the tail\'s ratio');
  assert.equal(M.readAppMedia({}, null, { remotePct: 100 }).appSource, 'online');
  const local = M.readAppMedia({ web: { source: 'local', scrolllerState: { wanted: false, reason: 'the app media source is local only' } } });
  assert.deepEqual(local, { appSource: 'local', scrolller: { allowed: false, why: 'local' } });
  assert.equal(M.readAppMedia({ web: { source: 'online', consent: false, scrolllerState: { wanted: false, reason: 'remote media consent was never given' } } }).scrolller.why, 'consent');
  assert.equal(M.readAppMedia({ web: { source: 'online', consent: true, offline: true, scrolllerState: { wanted: false } } }).scrolller.why, 'offline');
  const off = M.readAppMedia(st({ source: 'online', scrolllerState: { wanted: true, switchOn: false } }));
  assert.deepEqual(off.scrolller, { allowed: false, why: 'switch' }, 'the server switch off: never offered');
  assert.equal(M.readAppMedia({}, { live: true, switchOn: true }).scrolller.allowed, true, 'the dome pool alone can say');
  assert.equal(M.readAppMedia({}, { live: false, switchOn: false }).scrolller.why, 'switch');
  assert.equal(M.readAppMedia({}, null, { site: true, remote: 4 }).scrolller.allowed, true, 'the site: what its host handed');
  assert.equal(M.readAppMedia({}, null, { site: true, remote: 0 }).scrolller.allowed, false);
});

test('what the pictures row offers and its default: the app\'s own source, else what is there', () => {
  const app = (appSource, allowed = true, why = null) => ({ appSource, scrolller: { allowed, why } });
  let o = M.picturesOffer({ own: 15, remote: 90, app: app('online') });
  assert.deepEqual([o.choices.scrolller.on, o.choices.mine.on, o.choices.both.on, o.def], [true, true, true, 'scrolller']);
  assert.equal(M.picturesOffer({ own: 15, remote: 90, app: app('mixed') }).def, 'both');
  assert.equal(M.picturesOffer({ own: 15, remote: 0, app: app('local', false, 'local') }).def, 'mine');
  o = M.picturesOffer({ own: 0, remote: 90, app: app('mixed') });
  assert.deepEqual([o.choices.mine, o.choices.both.on, o.def], [{ on: false, why: 'empty' }, false, 'scrolller'], 'an empty folder: my media not offered');
  o = M.picturesOffer({ own: 15, remote: 90, app: app('online', false, 'consent') });
  assert.deepEqual([o.choices.scrolller, o.choices.both.on, o.def], [{ on: false, why: 'consent' }, false, 'mine'], 'no consent: no Scrolller');
  o = M.picturesOffer({ own: 15, remote: 0, app: app('online') });
  assert.deepEqual(o.choices.scrolller, { on: false, why: 'empty' }, 'allowed but nothing arrived');
  o = M.picturesOffer({ own: 15, remote: 90, app: app('online'), site: true });
  assert.deepEqual([o.choices.mine, o.def], [{ on: false, why: 'site' }, 'scrolller'], 'the website has no own files');
  assert.equal(M.picturesOffer({ own: 0, remote: 0, app: app(null, false, 'none') }).def, null, 'nothing at all: no filter');
  assert.equal(M.pickValue('mine', M.picturesOffer({ own: 15, remote: 90, app: app('online') })), 'mine', 'a stored pick wins while offered');
  assert.equal(M.pickValue('mine', M.picturesOffer({ own: 0, remote: 90, app: app('online') })), 'scrolller', 'and falls back when not');
});

test('the words row: my words by default with a phrase on, never offered without one or on the website', () => {
  assert.deepEqual(M.wordsOffer({ own: 21 }), { choices: { preset: { on: true, why: null }, mine: { on: true, why: null } }, def: 'mine' });
  assert.deepEqual(M.wordsOffer({ own: 0 }).choices.mine, { on: false, why: 'empty' });
  assert.equal(M.wordsOffer({ own: 0 }).def, 'preset');
  assert.deepEqual(M.wordsOffer({ own: 21, site: true }).choices.mine, { on: false, why: 'site' });
  assert.equal(M.pickValue('preset', M.wordsOffer({ own: 21 })), 'preset', 'the player\'s pick of the niche words stands');
});

test('the rows: three and two choices, the first thing not offered named in the hint, the Deeper hint in a deeper session', () => {
  const app = { appSource: 'online', scrolller: { allowed: false, why: 'consent' } };
  const pictures = { value: 'mine', offer: M.picturesOffer({ own: 15, remote: 0, app }) };
  const words = { value: 'mine', offer: M.wordsOffer({ own: 21 }) };
  let rows = M.mineRows({ pictures, words, where: 'drift' });
  assert.deepEqual(rows.map((r) => r.key), ['pictures', 'words']);
  assert.deepEqual(rows[0].choices.map((c) => [c.id, c.on]), [['scrolller', false], ['mine', true], ['both', false]]);
  assert.equal(rows[0].hint, M.MINE_COPY.pictures.why.consent);
  assert.equal(rows[1].hint, M.MINE_COPY.words.about);
  rows = M.mineRows({ pictures, words, where: 'session', session: 'deeper' });
  assert.equal(rows[1].hint, M.MINE_COPY.words.deeper);
  assert.equal(M.mineRows({ pictures, words, where: 'session', session: 'plain' })[1].hint, M.MINE_COPY.words.about);
  assert.equal(M.mineRows({ words: { value: 'preset', offer: M.wordsOffer({ own: 0 }) } })[0].hint, M.MINE_COPY.words.mineWhy.empty);
  assert.deepEqual(M.mineRows({}), [], 'nothing handed: no rows');
});

test('the proposed words keep the house voice: no em-dash, no exclamation mark, the hints name the thing', () => {
  const all = [];
  const walk = (o) => { for (const v of Object.values(o)) { if (typeof v === 'string') all.push(v); else if (v && typeof v === 'object') walk(v); } };
  walk(M.MINE_COPY);
  assert.ok(all.length >= 16);
  for (const s of all) { assert.ok(!/[!—–]/.test(s), s); assert.ok(!/\bit\b/i.test(s), 'names the thing: ' + s); }
});

// ---- the media: the real feed/media.js ---------------------------------------------------------------------------

const lib = (n) => Array.from({ length: n }, (_, i) => ({ name: `own${i}.jpg`, url: `https://ccp.assets/images/own${i}.jpg` }));
const tail = (n) => Array.from({ length: n }, (_, i) => ({ name: `online100:hypno-t${i}.jpg`, url: `https://cdn.example.invalid/t${i}.jpg` }));
function kitFetch({ web, own = 3, remote = 4, live = true, switchOn = true, asks = [] } = {}) {
  return async (url) => {
    asks.push(url);
    if (url === '/__media/manifest.json') {
      return { ok: true, json: async () => ({ images: remote ? tail(remote) : lib(own), videos: [], localSteppedAside: !!remote,
        web: { source: 'online', consent: true, offline: false, scrolllerState: { wanted: live, switchOn, reason: 'media source online, consent given' },
          ...(remote && own ? { own: { images: lib(own), videos: [] } } : {}), ...web } }) };
    }
    const q = new URLSearchParams(url.split('?')[1]);
    const images = live ? [{ name: 'online100:hypno-p1.jpg', url: 'https://cdn.example.invalid/p1.jpg', niche: 'hypno' }] : [];
    return { ok: true, json: async () => ({ images, videos: [], seq: 1, state: { live, switchOn, asked: q.get('niches').split(',') } }) };
  };
}

test('the media starts where the app is, and a pick moves the dome between Scrolller, my media and both at once', async () => {
  useWindow(null);
  const asks = [];
  globalThis.fetch = kitFetch({ asks });
  const dome = createDome();
  const heard = [];
  dome.on('pictures', (r) => heard.push(r));
  const storage = fakeStorage();
  const media = createMedia({ THREE, renderer: {}, search: '?niches=hypno', dome, storage });
  await media.load();
  let p = media.pictures();
  assert.deepEqual([p.value, p.own, p.remote, p.appSource], ['scrolller', 3, 5, 'online'], 'online in the app: Scrolller, the stepped-aside library still counted');
  assert.ok(media.items.every((it) => it.remote));
  let r = media.setPictures('mine');
  assert.deepEqual([r.added.length, r.shed], [3, 5]);
  assert.ok(media.items.length === 3 && media.items.every((it) => !it.remote && it.url.startsWith('/__media/')));
  assert.equal(heard.length, 1, 'the dome heard the pick');
  assert.equal(storage.getItem(M.PICTURES_KEY), 'mine', 'remembered on this headset');
  const before = asks.length;
  assert.deepEqual(await media.topUp(100), [], 'no Scrolller asks while only the player\'s own show');
  assert.equal(asks.length, before);
  r = media.setPictures('both');
  assert.equal(media.items.length, 8);
  assert.equal(media.setPictures('both').same, true);
  r = media.setPictures('scrolller');
  assert.ok(media.items.every((it) => it.remote) && media.items.length === 5, 'the parked Scrolller pictures came back without a fetch');
  media.setPictures('mine');
  // a new page on the same headset starts with the pick
  const again = createMedia({ THREE, renderer: {}, search: '?niches=hypno', dome: createDome(), storage });
  await again.load();
  assert.equal(again.pictures().value, 'mine');
  assert.ok(again.items.every((it) => !it.remote));
  media.dispose(); again.dispose();
});

test('the media refuses what is not offered: Scrolller with the server switch off, my media with an empty folder', async () => {
  useWindow(null);
  globalThis.fetch = kitFetch({ live: false, switchOn: false, remote: 0, own: 2 });
  const m1 = createMedia({ THREE, renderer: {}, search: '?niches=hypno', dome: createDome(), storage: fakeStorage() });
  await m1.load();
  const p = m1.pictures();
  assert.deepEqual([p.value, p.offer.choices.scrolller.why], ['mine', 'switch']);
  assert.equal(m1.setPictures('scrolller').refused, true);
  assert.equal(m1.items.length, 2);
  globalThis.fetch = kitFetch({ own: 0, remote: 4 });
  const storage = fakeStorage();
  storage.setItem(M.PICTURES_KEY, 'mine');
  const m2 = createMedia({ THREE, renderer: {}, search: '?niches=hypno', dome: createDome(), storage });
  await m2.load();
  assert.deepEqual([m2.pictures().value, m2.pictures().offer.choices.mine.why], ['scrolller', 'empty'], 'a stored pick not offered falls back');
  assert.equal(m2.setPictures('mine').refused, true);
  m1.dispose(); m2.dispose();
});

test('the dealer takes a pictures pick the way it takes a niche switch: the feed and the deck told, the page turned over', () => {
  const dome = createDome();
  const calls = [];
  const media = { hold() {}, drop() {}, pauseSoft() {}, stats: {}, sizeOf: () => null, wanted: () => true,
    loadStill: async () => ({ tex: { dispose() {} }, aspect: 1, maxDim: 512, dispose() {} }) };
  const dfeed = { turn: () => { calls.push('turn'); return []; }, swap: () => null, peek: () => null,
    append: (l) => { calls.push(['append', l.length]); return l.length; }, retain: () => { calls.push('retain'); return 0; } };
  const tiles = { tiles: [{ cur: { az: 0, el: 0 } }], show() {}, current: () => null, fading: () => false, replaceCurrent() {},
    patchOf: () => ({ wDeg: 40, hDeg: 46, pa: 1 }) };
  const dealer = createDealer({ media, dfeed, shell: null, dome, now: () => 0 });
  dealer.bind(tiles);
  calls.length = 0;
  dome.emit('pictures', { pictures: 'mine', added: [{ id: 'a' }, { id: 'b' }], shed: 5, dropped: 0, ms: 0 });
  assert.deepEqual(calls, [['append', 2], 'retain', 'turn']);
  assert.equal(dealer.switchStats().pictures, 1);
  dome.emit('pictures', { refused: true });
  assert.equal(dealer.switchStats().pictures, 1, 'a refused pick moves nothing');
  dealer.dispose();
});

test('a pictures pick that leaves fewer pictures than tiles lets a picture show twice, so no tile keeps a left-out one', async () => {
  const dome = createDome();
  const loaded = [];
  const own = { id: 'images/own.jpg', kind: 'still', remote: false };
  const media = { hold() {}, drop() {}, pauseSoft() {}, stats: {}, sizeOf: () => null, wanted: () => true, showing: (it) => it === own, items: [own],
    loadStill: async (item) => { loaded.push(item.id); return { tex: { dispose() {} }, aspect: 1, maxDim: 512, dispose() {} }; } };
  const cut = () => ({ asset: { id: own.id, domeKind: 'still', item: own }, surfaceKey: 's' + Math.random() });
  const dfeed = { turn: () => [cut(), cut(), cut()], swap: () => null, peek: () => null, append: (l) => l.length, retain: () => 0 };
  const tiles = { tiles: [0, 1, 2].map((i) => ({ cur: { az: i * 0.5, el: 0 } })), show() {}, current: () => null, fading: () => false, replaceCurrent() {},
    patchOf: () => ({ wDeg: 40, hDeg: 46, pa: 1 }) };
  const dealer = createDealer({ media, dfeed, shell: null, dome, now: () => 0 });
  dealer.bind(tiles);
  loaded.length = 0;
  dome.emit('pictures', { pictures: 'mine', added: [own], shed: 40, dropped: 0, ms: 0 });
  for (let k = 0; k < 20; k++) await new Promise((r) => setTimeout(r, 0));
  assert.equal(dealer.switchStats().dealt, 3, 'every tile dealt the one picture');
  dealer.dispose();
});

// ---- the words: the real presets ---------------------------------------------------------------------------------

function fakeSwitches(values = {}) {
  const opts = new Map();
  return {
    option(name, choices, fb) { if (!opts.has(name)) opts.set(name, { value: values[name] || fb, ls: new Set() }); return opts.get(name).value; },
    optionValue: (n) => (opts.get(n) || {}).value || null,
    onOption(n, f) { const o = opts.get(n); o.ls.add(f); return () => o.ls.delete(f); },
    setOption(n, v) { const o = opts.get(n); if (o.value === v) return v; o.value = v; o.saved = v; for (const f of o.ls) f(v); return v; },
    saved: (n) => (opts.get(n) || {}).saved,
  };
}
const phrases = (list) => async () => ({ ok: true, json: async () => ({ phrases: list }) });

test('the words row: my words by default with a phrase on, a pick heard by every lane as a preset event and saved', async () => {
  useWindow(null);
  const dome = createDome();
  const sw = fakeSwitches();
  const p = await installPresets({ dome, switches: sw, search: '?preset=goon', storage: fakeStorage(), fetchFn: phrases(['ONE', 'TWO', 'THREE']), bridge: null });
  p.start();
  let w = p.words();
  assert.deepEqual([w.value, w.own, w.offer.choices.mine.on], ['mine', 3, true]);
  assert.deepEqual([...dome.preset.words], ['ONE', 'TWO', 'THREE']);
  const heard = [];
  dome.on('preset', (pr, meta) => heard.push(meta.by));
  assert.equal(p.setWords('preset'), true);
  assert.deepEqual([...dome.preset.words], packFor('goon').words);
  assert.deepEqual(heard, ['words']);
  assert.equal(sw.saved('words'), 'preset', 'saved through the words option, one value with the dome\'s A menu');
  assert.equal(p.words().value, 'preset');
  const none = await installPresets({ dome: createDome(), switches: fakeSwitches(), search: '?preset=goon', storage: fakeStorage(), fetchFn: phrases([]), bridge: null });
  assert.deepEqual([none.words().value, none.words().offer.choices.mine.why], ['preset', 'empty']);
  assert.equal(none.setWords('mine'), false, 'not offered: refused');
  // a "mine" stored from before, with no phrase on now: the row shows what plays, the niche words
  const stale = await installPresets({ dome: createDome(), switches: fakeSwitches({ words: 'mine' }), search: '', storage: fakeStorage(), fetchFn: phrases([]), bridge: null });
  assert.equal(stale.words().value, 'preset');
});

test('on the website the words row never offers my words, and the own set is never asked for', async () => {
  useWindow({ ownFiles: false });
  let asked = 0;
  const p = await installPresets({ dome: createDome(), switches: fakeSwitches(), search: '', storage: fakeStorage(), fetchFn: async () => { asked++; return { ok: false }; }, bridge: null });
  assert.equal(asked, 0);
  assert.deepEqual(p.words().offer.choices.mine, { on: false, why: 'site' });
  useWindow(null);
});

test('the words pick reaches Play: a shot bubble\'s word comes from the new set at once', async () => {
  useWindow(null);
  const { createCut } = await import('../cut/core/contract.js');
  const { createPayload } = await import('../cut/play/payload.js');
  const { readPreset } = await import('../air/index.js');
  const dome = createDome();
  const p = await installPresets({ dome, switches: fakeSwitches(), search: '?preset=bimbo', storage: fakeStorage(), fetchFn: phrases(['MINE A', 'MINE B']), bridge: null });
  p.start();
  const sets = [];
  const factory = () => ({ mount() {}, unmount() {}, tick() {}, setVeil() {}, setPalette() {}, setWords(w) { sets.push([...w]); },
    fire: (k) => k, sub: { showWord: () => true }, near: { live: () => false, end() {} }, source: { send() {} }, stats: () => ({ fired: {}, refused: {}, words: {} }) });
  const cut = createCut();
  const payload = createPayload({ xr: { rig: { visible: false }, head: {}, on: () => () => {} }, cut, dome, factory, read: readPreset,
    media: { counts: () => ({ items: 1, stills: 1, gifs: 0, videos: 0 }), items: [1] } });
  await new Promise((r) => setTimeout(r, 0));
  assert.deepEqual(sets.at(-1), ['MINE A', 'MINE B'], 'Play starts with my words');
  p.setWords('preset');
  assert.deepEqual(sets.at(-1), [...packFor('bimbo').words], 'and follows the pick without a reload');
  p.setWords('mine');
  assert.deepEqual(sets.at(-1), ['MINE A', 'MINE B']);
  payload.dispose();
});
