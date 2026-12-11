// Ship wave, lane TREE: the dome's one seam to a production host (core/webhost.js). With no config the page asks for
// exactly the addresses it asked for before the seam (string by string, through the real media, speech, effects and
// words code); with a site config it asks the host for the pool and the manifest, sends every picture through the
// host's pass-through, moves its sounds to the host's mounts, plays only the voice lines the host carries, and never
// asks for the owner's own files. Fake fetches only: nothing here touches the network. Test urls use reserved names.
import test from 'node:test';
import assert from 'node:assert/strict';
import { resolveDomeHost, poolQuery, kitRemote, mapSounds, cleanSounds, cleanTrack, domeHost, resetDomeHost, KIT, CONFIG_GLOBAL } from '../core/webhost.js';
import { itemOf, itemsOf, createMedia } from '../feed/media.js';
import { fetchOwnWords } from '../presets/index.js';
import { OWN_WORDS_ROUTE } from '../core/input.js';
import { createSpeech, eligible } from '../sound/speech.js';
import { createEffects, POP_BASES, POPS, SNAP_FILES } from '../sound/effects.js';
import { createMixer } from '../sound/mixer.js';
import { voiceAllow } from '../../dtrh/webhost/voiceSubset.js';
import { fakeCtx, fakeStorage } from './c-fakes.mjs';

const THREE = await import('../../dtrh/vendor/three/three.module.min.js');
const CDN = 'https://cdn.example.invalid/a/b-640x360.mp4';
const CDN_POSTER = 'https://cdn.example.invalid/a/b-720.jpg';
const RELAY = (u) => '/api/backroom/m?u=' + encodeURIComponent(u);
const SITE_SOUNDS = {
  '/__content/dtrh/assets/bubbles/sfx/': '/dtrh-vr/assets/bubbles/sfx/',
  '/__sfx/snap.mp3': '/dome-vr/__sounds/snap.mp3',
  '/__sfx/': '/dtrh-vr/__sfx/',
  '/__sounds/chaos/': '/dome-vr/__sounds/',
  '/__dome/sfx/': '/dome-vr/__sounds/',
  '/__content/dtrh/assets/vn/vo/cheshire/': '/dtrh-vr/assets/vn/vo/cheshire/',
  '/__content/dtrh/assets/barks/': '/dtrh-vr/assets/barks/',
};
function useWindow(cfg) {
  globalThis.window = cfg ? { [CONFIG_GLOBAL]: cfg } : undefined;
  if (!cfg) delete globalThis.window;
  resetDomeHost();
}

test('with no config the seam is the kit: its pool query, pass-through, routes and sounds are the old strings', async () => {
  useWindow(null);
  const h = domeHost();
  assert.equal(h.mode, 'kit');
  assert.equal(poolQuery({ niches: ['own', 'hypno'], since: 0, want: 0 }), '/__dome/pool.json?niches=own%2Chypno&since=0');
  assert.equal(poolQuery({ niches: ['goon'], since: 41, want: 300 }), '/__dome/pool.json?niches=goon&since=41&want=300');
  assert.equal(poolQuery({ niches: ['goon', 'relapse'], since: 0, want: 0, fill: 60, wait: 8000 }), '/__dome/pool.json?niches=goon%2Crelapse&since=0&fill=60&wait=8000');
  assert.equal(poolQuery({ niches: ['goon'], since: 0, want: 0, fill: 0, wait: 8000 }), '/__dome/pool.json?niches=goon&since=0&fill=0&wait=8000');
  assert.equal(h.remote(CDN), '/__remote/' + encodeURIComponent(CDN));
  assert.equal(kitRemote(CDN), h.remote(CDN));
  assert.equal(h.statsUrl, '/__dome/fyp_stats.json');
  assert.equal(h.wordsUrl, OWN_WORDS_ROUTE);
  assert.equal(h.voiceAllow('sissy'), null, 'no limit on the voice lines');
  assert.equal(await h.lofiTracks(), null, 'tracks.js as ever');
  const urls = ['/__content/dtrh/assets/bubbles/sfx/Pop.mp3', '/__sounds/bubbles/Pop.mp3', '/__dome/sfx/finger-snap.mp3', '/dtrh/assets/barks/sissy/x.mp3'];
  assert.deepEqual(h.sound(urls), urls, 'every sound url unchanged, the page-own fallbacks included');
  assert.equal(KIT.lofiTracks, '/fuzz/assets/lofi/tracks.js');
});

test('kit mode through the real media code: the manifest, the first pool, a top-up and a switch ask the old addresses', async () => {
  useWindow(null);
  const asks = [];
  let seq = 0;
  globalThis.fetch = async (url) => {
    asks.push(url);
    if (url === '/__media/manifest.json') return { ok: true, json: async () => ({ images: [], videos: [] }) };
    const q = new URLSearchParams(url.split('?')[1]);
    const list = q.get('niches').split(',');
    seq += 2;
    const images = [{ name: `online100:${list[0]}-${seq}.jpg`, url: `https://cdn.example.invalid/${seq}.jpg`, niche: list[0] }];
    const videos = [{ name: `online100:loop:${list[0]}-${seq + 1}.mp4`, url: CDN, poster: CDN_POSTER, niche: list[0] }];
    return { ok: true, json: async () => ({ images, videos, seq, state: { live: true, asked: list } }) };
  };
  const media = createMedia({ THREE, renderer: {}, search: '?niches=hypno,goon' });
  await media.load();
  await media.topUp(300);
  await media.switchNiches(['bimbo'], { fill: 60, waitMs: 8000 });
  assert.deepEqual(asks, [
    '/__media/manifest.json',
    '/__dome/pool.json?niches=hypno%2Cgoon&since=0',
    '/__dome/pool.json?niches=hypno%2Cgoon&since=2&want=300',
    '/__dome/pool.json?niches=bimbo&since=0&fill=60&wait=8000',
  ]);
  const clip = media.items.find((i) => i.kind === 'video');
  assert.equal(clip.url, '/__remote/' + encodeURIComponent(CDN));
  assert.equal(clip.posterUrl, '/__remote/' + encodeURIComponent(CDN_POSTER));
  media.dispose();
});

test('kit mode: the owner\'s words are asked of the kit route, the sounds of the kit mounts, the voice of every line', async () => {
  useWindow(null);
  const asked = [];
  await fetchOwnWords(async (u) => { asked.push(u); return { ok: false }; });
  assert.deepEqual(asked, [OWN_WORDS_ROUTE]);
  const got = [];
  globalThis.fetch = async (u) => { got.push(u); return { ok: true, arrayBuffer: async () => new ArrayBuffer(8) }; };
  const ctx = fakeCtx();
  const fx = createEffects({ ctx, THREE: { Object3D: class { constructor() { this.position = { set() {} }; } updateMatrixWorld() {} } }, world: { add() {} }, space: null, mixer: createMixer({ ctx, storage: fakeStorage() }) });
  await fx.ready; await fx.snapsReady;
  for (const f of POPS) assert.ok(got.includes(POP_BASES[0] + f), 'the first pop base is asked');
  assert.ok(got.includes(SNAP_FILES.finger[0][0]));
});

test('site mode: the pool and the manifest come from the host, every picture through its relay, nothing fetched', async () => {
  const fetched = [];
  globalThis.fetch = async (u) => { fetched.push(String(u)); return { ok: false, status: 404 }; };
  const pools = [];
  let n = 0;
  useWindow({
    manifest: async () => ({ images: [], videos: [] }),
    pool: async (q) => {
      pools.push(q);
      n += 2;
      return { images: [{ name: `online100:s-${n}.jpg`, url: `https://cdn.example.invalid/${n}.jpg`, niche: q.niches[0] }],
        videos: [{ name: `online100:loop:s-${n + 1}.mp4`, url: CDN, poster: CDN_POSTER, niche: q.niches[0] }],
        seq: n, state: { live: true, asked: q.niches.slice() } };
    },
    remote: RELAY,
  });
  assert.equal(domeHost().mode, 'site');
  const media = createMedia({ THREE, renderer: {}, search: '?niches=hypno,cosplay' });
  await media.load();
  await media.switchNiches(['goon'], { fill: 60, waitMs: 8000 });
  assert.deepEqual(fetched, [], 'the kit routes are never asked on the site');
  assert.deepEqual(pools[0], { niches: ['hypno', 'cosplay'], since: 0, want: 0, fill: null, wait: null });
  assert.deepEqual(pools[1], { niches: ['goon'], since: 0, want: 0, fill: 60, wait: 8000 });
  const clip = media.items.find((i) => i.kind === 'video');
  assert.equal(clip.url, RELAY(CDN), 'contract 3');
  assert.equal(clip.posterUrl, RELAY(CDN_POSTER));
  assert.equal(clip.niche, 'goon');
  assert.ok(media.items.every((i) => i.url.startsWith('/api/backroom/m?u=')));
  media.dispose();
  useWindow(null);
});

test('site mode: a pass-through that is not a same-origin path drops the picture instead of handing on its CDN url', () => {
  const h = resolveDomeHost({ remote: (u) => u });
  assert.equal(h.remote(CDN), null);
  assert.equal(itemOf({ name: 'online100:x.mp4', url: CDN }, false, h.remote), null);
  const h2 = resolveDomeHost({ remote: () => '//elsewhere.example.invalid/x' });
  assert.equal(h2.remote(CDN), null);
  const h3 = resolveDomeHost({ remote: RELAY });
  const it = itemOf({ name: 'online100:loop:x.mp4', url: CDN, poster: 'http://plain.example.invalid/p.jpg' }, false, h3.remote);
  assert.equal(it.url, RELAY(CDN));
  assert.equal(it.posterUrl, undefined, 'a poster that is not https is left off, as before');
  assert.equal(itemsOf({ images: [], videos: [{ name: 'online100:a.mp4', url: CDN }] }).length, 1, 'the default is the seam (kit here)');
});

test('site mode: sounds move to the host\'s mounts, a kit url under no mount is not asked, the snap file maps alone', () => {
  const h = resolveDomeHost({ sounds: SITE_SOUNDS });
  assert.deepEqual(h.sound(POP_BASES.map((b) => b + 'Pop2.mp3')), ['/dtrh-vr/assets/bubbles/sfx/Pop2.mp3'], 'the app folder fallback is not on the site');
  assert.deepEqual(h.sound(SNAP_FILES.ripple[0]), ['/dome-vr/__sounds/snap.mp3'], 'two kit urls, one site file, asked once');
  assert.deepEqual(h.sound(SNAP_FILES.finger[0]), ['/dome-vr/__sounds/finger-snap.mp3']);
  assert.deepEqual(h.sound(['/__sfx/sink.mp3']), ['/dtrh-vr/__sfx/sink.mp3']);
  assert.deepEqual(h.sound(['/__content/dtrh/assets/barks/sissy/a.mp3', '/dtrh/assets/barks/sissy/a.mp3']), ['/dtrh-vr/assets/barks/sissy/a.mp3']);
  assert.deepEqual(h.sound(['/__lofi/x.mp3']), [], 'no mount, no request');
  // a bad table entry is dropped, never followed off the origin
  const bad = cleanSounds({ '/__sfx/': 'https://elsewhere.example.invalid/', '/__x/': '/ok', 'nope': '/a/', '/__y/': null });
  assert.deepEqual(bad.map((r) => r[0]), ['/__y/']);
  assert.deepEqual(mapSounds(['/__y/a.mp3'], bad, true), []);
});

test('site mode: the owner\'s own files are never asked for, and `words: mine` keeps the preset\'s words', async () => {
  const h = resolveDomeHost({ remote: RELAY });
  assert.equal(h.statsUrl, null);
  assert.equal(h.wordsUrl, null);
  const asked = [];
  const got = await fetchOwnWords(async (u) => { asked.push(u); return { ok: true, json: async () => ({ phrases: ['X'] }) }; }, 200, h.wordsUrl);
  assert.equal(got, null);
  assert.deepEqual(asked, []);
});

test('site mode: the speech layer draws only lines the voice subset lists, from the host\'s mount', () => {
  const host = resolveDomeHost({ sounds: SITE_SOUNDS, voiceSubset: true });
  const allow = voiceAllow('sissy');
  assert.equal(host.voiceAllow('sissy').size, allow.size);
  for (const pool of ['drift', 'sensory', 'descent', 'babble', 'resolve']) {
    assert.ok(eligible(pool, 'sissy').some((b) => allow.has(b.mod + '/' + b.file)), pool + ': the site carries at least one line');
  }
  const ctx = fakeCtx();
  const played = [];
  const listeners = {};
  const el = { addEventListener: (t, f) => { listeners[t] = f; }, play() { played.push(this.src); return Promise.resolve(); }, pause() {}, removeAttribute() {}, duration: 3 };
  let seed = 7;
  const rand = () => { seed = (seed * 16807) % 2147483647; return (seed - 1) / 2147483646; };
  const sp = createSpeech({ ctx, bus: ctx.createGain(), pose: { x: 0, y: 1.2, z: 0, fx: 0, fy: 0, fz: -1 }, getDepth: () => 0.5, makeAudio: () => el, rand, sets: [{ key: 'sissy' }], host });
  sp.setOn(true);
  for (let i = 0; i < 4000 && played.length < 40; i++) {
    sp.tick(0.5);
    if (sp.speaking && listeners.loadedmetadata) { listeners.loadedmetadata(); listeners.ended(); }
  }
  assert.ok(played.length >= 30, 'lines keep coming: ' + played.length);
  assert.ok(sp.stats().resolves >= 2, 'the resolve pool has lines on the site too');
  for (const u of played) {
    assert.ok(u.startsWith('/dtrh-vr/assets/barks/'), u);
    assert.ok(allow.has(u.slice('/dtrh-vr/assets/barks/'.length)), 'a line the site carries');
  }
  sp.stepVoice(1);
  for (let i = 0; i < 20; i++) sp.tick(0.5);
  assert.match(played[played.length - 1], /^\/dtrh-vr\/assets\/vn\/vo\/cheshire\/h_(gr|id)\d\.mp3$/);
  const before = played.length;
  listeners.error();
  assert.equal(played.length, before, 'no second url on the site: the page-own fallback is not there');
  sp.dispose();
});

test('site mode: the lo-fi list is the host\'s, https or same-origin mp3 only', async () => {
  const h = resolveDomeHost({ lofiTracks: async () => [
    { id: 'a', title: 'A', station: 'trance', url: 'https://media.example.invalid/radio/v1/a.mp3', duration: 120 },
    { id: 'b', title: 'B', station: 'goon', url: 'http://media.example.invalid/radio/v1/b.mp3' },
    { id: 'c', station: 'goon', url: 'javascript:alert(1)' },
    { id: 'd', station: 'bimbo', url: '/dome-vr/__sounds/d.mp3' },
  ] });
  const t = await h.lofiTracks();
  assert.deepEqual(t.map((x) => x.id), ['a', 'd']);
  assert.equal(t[0].url, t[0].src);
  assert.equal(cleanTrack(null), null);
  const broken = resolveDomeHost({ lofiTracks: async () => { throw new Error('x'); } });
  assert.deepEqual(await broken.lofiTracks(), [], 'a failed list is an empty one: the layer stays quiet');
});

test('site mode: a pool or manifest that is not an object is an empty answer or a counted failure', async () => {
  const h = resolveDomeHost({ manifest: async () => 'x', pool: async () => null });
  assert.deepEqual(await h.manifest(), { images: [], videos: [] });
  await assert.rejects(h.pool({ niches: ['hypno'] }));
  const none = resolveDomeHost({});
  assert.deepEqual(await none.manifest(), { images: [], videos: [] });
  await assert.rejects(none.pool({ niches: ['hypno'] }));
  assert.equal(none.remote(CDN), null);
});
