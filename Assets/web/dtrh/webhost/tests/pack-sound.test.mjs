// Node tests for the niche pack's sound in the browser host (VR wave 10, lane S): the voice choice, the website's
// voice subset and the drift chain's host seam, the word-to-clip map, the lo-fi station fallback and the music's
// lifecycle. Run with the rest: node --test "ConditioningControlPanel/Resources/web/dtrh/webhost/tests/*.test.mjs"
// These prove the logic and which files are asked for; nobody on the team can hear, so nothing here says how it sounds.
import test, { mock } from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

import { FALL_DRIFT } from '../../assets/barks/manifest.js';
import { VOICE_SUBSET, VOICE_SUBSET_CAP_BYTES, VOICE_SUBSET_BYTES, voiceAllow, subsetFiles } from '../voiceSubset.js';
import { WORD_CLIPS, phraseKey, dropSlug, dropsForPack, wordClipPath, packWordsOf } from '../packWords.js';
import { stationTracks, stationReport, shuffleOrder, musicLevel, createPackMusic, RADIO_URL, MUSIC_RANGE, FALLBACK_STATION } from '../packMusic.js';
import { voiceFor, applyDrops, createPackSound } from '../packSound.js';
import { PACKS, packById } from '../packs.js';
import { _reset as resetSwitches, rangeValue, setRange, listRanges } from '../../engine/xr/switches.js';

const here = path.dirname(fileURLToPath(import.meta.url));
const dtrh = path.join(here, '..', '..');
const read = (rel) => fs.readFileSync(path.join(dtrh, rel), 'utf8');
const keyOf = (e) => `${e.mod}/${e.file}`;
const POOLS = ['drift', 'sensory', 'descent', 'babble', 'resolve'];
const ALL = new Map(Object.values(FALL_DRIFT).flat().map((e) => [keyOf(e), e]));
const BIOMES = [...new Set(FALL_DRIFT.drift.filter((e) => e.biome).map((e) => e.biome))];

// ---- the voice choice ------------------------------------------------------------------------------------------

test('a pack voice of sissy or circe hands the chain that voice and its list; null speaks no line', () => {
  for (const v of ['sissy', 'circe']) {
    const r = voiceFor({ id: 'x', voice: v });
    assert.equal(r.voice, v);
    assert.deepEqual([...r.allow].sort(), [...VOICE_SUBSET[v]].sort());
  }
  for (const p of [{ id: 'x', voice: null }, { id: 'x' }, null, { id: 'x', voice: 'bambi' }]) {
    const r = voiceFor(p);
    assert.equal(r.voice, null);
    assert.equal(r.allow.size, 0);
  }
  // the table on this base: trance has no voice
  assert.equal(voiceFor(packById('trance')).voice, null);
});

// ---- the subset ------------------------------------------------------------------------------------------------

test('every clip the subset names is a FALL_DRIFT line whose file is in the tree, and each voice fits the cap', () => {
  for (const v of ['sissy', 'circe']) {
    let bytes = 0;
    for (const k of VOICE_SUBSET[v]) {
      assert.ok(ALL.has(k), `${k} is a drift line`);
      bytes += fs.statSync(path.join(dtrh, 'assets/barks', k)).size;
    }
    assert.equal(new Set(VOICE_SUBSET[v]).size, VOICE_SUBSET[v].length, `${v}: no duplicates`);
    assert.ok(bytes <= VOICE_SUBSET_CAP_BYTES, `${v}: ${bytes} bytes within ${VOICE_SUBSET_CAP_BYTES}`);
    assert.equal(bytes, VOICE_SUBSET_BYTES[v], `${v}: the header's byte count is current`);
  }
  assert.ok(VOICE_SUBSET_CAP_BYTES <= 24 * 1000 * 1000);
  const union = subsetFiles();
  assert.equal(union.reduce((n, k) => n + fs.statSync(path.join(dtrh, 'assets/barks', k)).size, 0), VOICE_SUBSET_BYTES.union);
});

test('each voice keeps every kind of line the drift chain asks for: each pool universal and per region, each biome', () => {
  for (const v of ['sissy', 'circe']) {
    const allow = voiceAllow(v);
    for (const pool of POOLS) {
      for (let r = 0; r <= 4; r++) {
        const have = FALL_DRIFT[pool].filter((e) => !e.biome && (e.region || 0) === r);
        if (!have.length) continue;
        const kept = have.filter((e) => allow.has(keyOf(e)));
        assert.ok(kept.length >= 2, `${v} ${pool} region ${r}: ${kept.length} kept`);
      }
    }
    for (const b of BIOMES) {
      const kept = FALL_DRIFT.drift.filter((e) => e.biome === b && (e.mod || 'sissy') === v && allow.has(keyOf(e)));
      assert.ok(kept.length >= 2, `${v} biome ${b}: ${kept.length} of its own lines kept`);
    }
    // the circe voice's list holds no sissy biome line and the reverse
    const other = v === 'sissy' ? 'circe' : 'sissy';
    assert.ok(![...allow].some((k) => ALL.get(k).biome && (ALL.get(k).mod || 'sissy') === other));
  }
  assert.ok(voiceAllow('sissy').has('sissy/fall_drift_001.mp3'), 'the listening room line (game/xrSound.js) ships');
});

// ---- the drift chain, loaded for real with its browser imports stubbed ---------------------------------------------

const data = (src) => 'data:text/javascript,' + encodeURIComponent(src);
async function loadDriftChain() {
  let src = read('engine/driftChain.js');
  const swap = (from, to) => { assert.ok(src.includes(from), `driftChain imports ${from}`); src = src.split(from).join(to); };
  swap("'/dtrh/assets/barks/manifest.js'", `'${pathToFileURL(path.join(dtrh, 'assets/barks/manifest.js')).href}'`);
  swap("'../modContent.js'", `'${data('export const modDrift = () => null;')}'`);
  swap("'../shared/audioMute.js'", `'${data('export const isMuted = () => false; export const onMuteChange = () => () => {};')}'`);
  swap("'../shared/audioSrc.js'", `'${data('export const audioUrl = (u) => u; export const altSrcFor = () => null;')}'`);
  swap("'./audioLevels.js'", `'${data('export const getLevel = () => 0.85; export const onLevels = () => () => {};')}'`);
  swap("'./audioBus.js'", `'${data('export const getAudioCtx = () => null; export const getMasterOut = () => null; export const makeSfxPlayer = () => ({ preload() {}, play() {} }); export const voiceBus = () => null;')}'`);
  const file = path.join(os.tmpdir(), `dtrh-drift-${process.pid}-${Date.now()}.mjs`);
  fs.writeFileSync(file, src);
  try { return await import(pathToFileURL(file).href); } finally { fs.rmSync(file, { force: true }); }
}

/** Runs one chain through `lines` lines across the four chambers and their biomes; returns every src it set. */
async function runChain(mod, { lines = 400, voice = 'sissy' } = {}) {
  const asked = [];
  const made = [];
  class FakeAudio {
    constructor() { this.paused = true; this._src = ''; this.currentTime = 0; this.onended = null; this.error = null; this.volume = 1; this.playbackRate = 1; made.push(this); }
    set src(v) { this._src = v; asked.push(v); }
    get src() { return this._src; }
    play() { this.paused = false; return Promise.resolve(); }
    pause() { this.paused = true; }
    removeAttribute() { this._src = ''; }
  }
  globalThis.Audio = FakeAudio;
  globalThis.document = { hidden: false, addEventListener() {}, removeEventListener() {} };
  mock.timers.enable({ apis: ['setTimeout', 'setInterval'] });
  try {
    const chain = mod.createDriftChain({ getDepth: () => 2000 });
    const el = made[made.length - 1];
    chain.setVoice(voice);
    chain.start();
    let played = 0;
    let lastLen = 0;
    for (let i = 0; i < lines * 4 && played < lines; i++) {
      const r = 1 + Math.floor((played / lines) * 4);
      chain.setRegion(r);
      chain.setBiome(BIOMES.filter((b) => FALL_DRIFT.drift.some((e) => e.biome === b && e.region === r))[played % 4] || null);
      mock.timers.tick(8000);
      await new Promise((res) => setImmediate(res));
      if (asked.length > lastLen) {
        lastLen = asked.length;
        played++;
        // the clip ends: the element's own handler advances the chain
        if (el && typeof el.onended === 'function') el.onended();
      }
    }
    chain.dispose();
    return asked;
  } finally {
    mock.timers.reset();
  }
}

test('in web mode the chain only asks for clips on the voice list; a null voice asks for none; desktop asks as before', async () => {
  const mod = await loadDriftChain();
  const m = mod;

  // desktop: nobody called setDriftHost
  assert.deepEqual(mod.driftHostState(), { voice: undefined, allowed: null });
  const desk = await runChain(m, { lines: 300 });
  assert.ok(desk.length >= 250, `desktop chain spoke ${desk.length} lines`);
  const deskKeys = desk.map((u) => u.replace('/dtrh/assets/barks/', ''));
  assert.ok(deskKeys.every((k) => ALL.has(k)));
  assert.ok(deskKeys.some((k) => !voiceAllow('sissy').has(k)), 'the desktop draws from the whole corpus');
  assert.ok(deskKeys.every((k) => !ALL.get(k).biome || ALL.get(k).mod === 'sissy'), 'the game\'s own pick stays sissy');

  for (const voice of ['sissy', 'circe']) {
    mod.setDriftHost({ voice, allow: voiceAllow(voice) });
    const asked = await runChain(m, { lines: 300 });
    assert.ok(asked.length >= 250, `${voice}: the chain spoke ${asked.length} lines`);
    const keys = asked.map((u) => u.replace('/dtrh/assets/barks/', ''));
    const outside = keys.filter((k) => !voiceAllow(voice).has(k));
    assert.deepEqual(outside, [], `${voice}: nothing outside the list`);
    const kinds = new Set(keys.map((k) => POOLS.find((p) => FALL_DRIFT[p].some((e) => keyOf(e) === k))));
    assert.deepEqual([...kinds].sort(), [...POOLS].sort(), `${voice}: every pool spoke`);
    if (voice === 'circe') assert.ok(keys.some((k) => k.startsWith('circe/')), 'circe lines speak in their biomes');
    else assert.ok(!keys.some((k) => k.startsWith('circe/')), 'no circe line for the sissy voice');
  }

  mod.setDriftHost({ voice: null, allow: new Set() });
  assert.deepEqual(await runChain(m, { lines: 20 }), [], 'a pack with no voice: not one line asked for');

  mod.setDriftHost({});
  assert.deepEqual(mod.driftHostState(), { voice: undefined, allowed: null }, 'an empty call puts the seam back at rest');
});

test('the drift chain seam is inert in the app: only the browser host calls it, and the app never loads that host', () => {
  const callers = [];
  for (const d of ['game', 'engine', 'shared', 'race']) {
    const dir = path.join(dtrh, d);
    if (!fs.existsSync(dir)) continue;
    for (const f of fs.readdirSync(dir, { recursive: true })) {
      if (!String(f).endsWith('.js')) continue;
      if (read(path.join(d, String(f))).includes('setDriftHost')) callers.push(path.join(d, String(f)).replace(/\\/g, '/'));
    }
  }
  assert.deepEqual(callers, ['engine/driftChain.js'], 'nothing in the game calls setDriftHost');
  assert.ok(read('webhost/packSound.js').includes('setDriftHost'));
  const bridge = read('bridge.js');
  assert.match(bridge, /if \(webParam\) \{\s*import\('\.\/webhost\/host\.js'\)/, 'host.js loads only in web mode');
  assert.match(bridge, /if \(!webview\) \{\s*try \{ webParam = /, 'web mode never inside WebView2');
  const mine = /(?:from\s*|import\(\s*)['"][^'"]*\/(?:packSound|packMusic|packWords|voiceSubset)\.js['"]/;
  for (const d of ['game', 'engine', 'shared']) {
    const dir = path.join(dtrh, d);
    for (const g of fs.readdirSync(dir, { recursive: true })) {
      if (!String(g).endsWith('.js')) continue;
      assert.ok(!mine.test(read(path.join(d, String(g)))), `${d}/${g} never imports a lane S module`);
    }
  }
  for (const f of ['boot.js', 'bridge.js', 'index.html']) assert.ok(!mine.test(read(f)), `${f} never imports a lane S module`);
});

// ---- the word clips ----------------------------------------------------------------------------------------------

test('the word map: every clip is in the tree, nothing stray, the right recorded set per pack', () => {
  const subAudio = new Set(['bambi-cum-and-collapse', 'bambi-does-as-shes-told', 'bambi-freeze', 'bambi-reset', 'bambi-sleep',
    'bambi-uniform-lock', 'bimbo-doll', 'cock-turns-my-brain-off', 'cock-zombie-now', 'dont-think-silly', 'drop-for-cock',
    'giggletime', 'good-girl', 'good-girls-dont-think', 'i-cant-resist-my-triggers', 'just-obey', 'primped-and-pampered',
    'snap-and-forget', 'theres-no-need-to-think', 'turn-your-brain-off', 'zap-cock-drain-obey']);
  const circe = new Set(['drop', 'relax', 'let-go', 'sink', 'deeper', 'empty', 'obey', 'softer', 'blank']);
  assert.deepEqual(Object.keys(WORD_CLIPS).sort(), ['bimbo', 'chastity', 'drone', 'goon', 'sissy', 'trance']);
  for (const [id, row] of Object.entries(WORD_CLIPS)) {
    const allowed = id === 'bimbo' || id === 'sissy' ? subAudio : id === 'trance' || id === 'chastity' ? circe : new Set();
    for (const [key, file] of Object.entries(row)) {
      assert.equal(phraseKey(key), key, `${id}: "${key}" is a phrase key`);
      assert.equal(file, key.replace(/ /g, '-') + '.mp3', `${id}: the file is the phrase slug`);
      assert.ok(allowed.has(file.replace(/\.mp3$/, '')), `${id}: ${file} comes from the set this pack may use`);
      const abs = path.join(dtrh, wordClipPath(id, file));
      assert.ok(fs.existsSync(abs), `${abs} exists`);
      const head = fs.readFileSync(abs).subarray(0, 3).toString('latin1');
      assert.notEqual(head, 'ID3', `${id}/${file}: tags stripped`);
    }
    const dir = path.join(dtrh, 'assets/packs', id, 'words');
    const onDisk = fs.existsSync(dir) ? fs.readdirSync(dir).sort() : [];
    assert.deepEqual(onDisk, Object.values(row).sort(), `${id}: the folder holds exactly the map's clips`);
  }
  assert.equal(Object.keys(WORD_CLIPS.drone).length + Object.keys(WORD_CLIPS.goon).length, 0, 'drone and goon speak no word');
});

test('every mapped phrase is a word of its pack in the table (a guard for the merge with lane P)', () => {
  for (const p of PACKS) {
    const row = WORD_CLIPS[p.id];
    assert.ok(row, `${p.id} has a row`);
    const keys = new Set(packWordsOf(p).map(phraseKey));
    for (const k of Object.keys(row)) assert.ok(keys.has(k), `${p.id}: "${k}" is one of its words or veil words`);
  }
});

test('the drops a pack hands bubbles.js: its words with a clip, by bubbles.js\'s own slug, resolving to the copy', () => {
  const trance = dropsForPack(packById('trance'));
  assert.deepEqual(Object.keys(trance).sort(), ['deeper', 'drop', 'empty', 'obey', 'relax']);
  const at = new URL(trance.relax, 'https://ccp.game/dtrh/assets/bubbles/drops/');
  assert.equal(at.pathname, '/dtrh/assets/packs/trance/words/relax.mp3');
  const bimbo = dropsForPack({ id: 'bimbo', words: ['Good girl', "BAMBI DOES AS SHE'S TOLD", 'BLONDE MOMENT'], veil: { spiral: 'BAMBI SLEEP' } });
  assert.deepEqual(bimbo, {
    good_girl: '../../packs/bimbo/words/good-girl.mp3',
    bambi_does_as_she_s_told: '../../packs/bimbo/words/bambi-does-as-shes-told.mp3',
    bambi_sleep: '../../packs/bimbo/words/bambi-sleep.mp3',
  });
  assert.equal(dropSlug("BAMBI DOES AS SHE'S TOLD"), 'bambi_does_as_she_s_told');
  assert.deepEqual(dropsForPack({ id: 'sissy', words: ['FREEZE', 'OBEY', 'GOOD GIRL'] }), { good_girl: '../../packs/sissy/words/good-girl.mp3' },
    'a clip of another phrase never stands in, and the Circe "obey" is not the sissy pack\'s');
  assert.deepEqual(dropsForPack({ id: 'drone', words: ['COMPLY', 'OBEY DIRECTIVE'] }), {});
  assert.deepEqual(dropsForPack({ id: 'goon', words: ['Submit', 'Edge'] }), {});
  assert.deepEqual(dropsForPack({ id: 'chastity', words: ['EMPTY', 'SINK', 'SINK DEEPER', 'OBEY HER'] }),
    { empty: '../../packs/chastity/words/empty.mp3', sink: '../../packs/chastity/words/sink.mp3' });
  // applyDrops replaces the whole table: the default whispers stand down for the pack's own
  const table = { obey: 'drop_obey.mp3', submit: 'drop_submit.mp3' };
  applyDrops(table, { id: 'goon', words: ['Submit'] });
  assert.deepEqual(table, {});
  applyDrops(table, packById('trance'));
  assert.equal(table.obey, '../../packs/trance/words/obey.mp3');
  assert.equal(table.submit, undefined);
});

// ---- the lo-fi station -------------------------------------------------------------------------------------------

// The shape and playlists of the live list read on 2026-12-06 (radio.json updated 2026-12-01), urls shortened to the same bucket path.
const t = (id, playlist) => ({ id, playlist, url: `https://media.cclabs.app/radio/v1/${id}.mp3`, duration: 150 });
const LIVE = { version: 1, tracks: [
  t('pretty-talk', 'bimbo'), t('pamper-day', 'bimbo'), t('pink-champagne', 'bimbo'), t('pretty-number', 'bimbo'),
  t('dead-air', 'censored'), t('ten-to-one', 'trance'), t('pendulum-swing', 'trance'), t('afternoon-drift', 'trance'),
  t('spiral-down', 'trance'), t('five-more-minutes', 'goon'), t('new-tab', 'goon'), t('under-the-tree', 'winter'),
] };

test('station fallback: a station with no track plays trance; trance empty is silence; only the bucket plays', () => {
  const rep = stationReport(LIVE, ['trance', 'bimbo', 'sissy', 'drone', 'goon', 'chastity']);
  assert.deepEqual(rep.map((r) => [r.station, r.live, r.plays, r.fellBack]), [
    ['trance', 4, 'trance', false], ['bimbo', 4, 'bimbo', false], ['sissy', 0, 'trance', true],
    ['drone', 0, 'trance', true], ['goon', 2, 'goon', false], ['chastity', 0, 'trance', true],
  ]);
  assert.equal(stationTracks(LIVE, null).station, FALLBACK_STATION);
  const noTrance = { tracks: LIVE.tracks.filter((x) => x.playlist !== 'trance') };
  assert.deepEqual(stationTracks(noTrance, 'sissy'), { station: null, tracks: [], fellBack: true });
  assert.equal(stationTracks(null, 'bimbo').station, null);
  const foreign = { tracks: [{ id: 'x', playlist: 'trance', url: 'https://elsewhere.example/x.mp3' }] };
  assert.equal(stationTracks(foreign, 'trance').station, null, 'a url off the bucket never plays');
});

test('shuffle: every track once per round, the next round never opens on the last track', () => {
  let s = 7;
  const rand = () => ((s = (s * 16807) % 2147483647) / 2147483647);
  for (let i = 0; i < 50; i++) {
    const o = shuffleOrder(4, rand, 2);
    assert.deepEqual([...o].sort(), [0, 1, 2, 3]);
    assert.notEqual(o[0], 2);
  }
  assert.deepEqual(shuffleOrder(1, rand, 0), [0]);
});

test('the music level sits under the voice and the stingers and ducks under both', () => {
  const base = musicLevel({ slider: MUSIC_RANGE.fallback, master: 32 });
  assert.ok(Math.abs(base - 0.35 * 0.32 * 0.6) < 1e-9, `default level ${base}`);
  assert.ok(base < 0.32 * 0.6, 'under a stinger at its usual scale (master x 0.6)');
  assert.ok(musicLevel({ slider: 1, master: 100 }) < 0.85, 'never at the drift voice\'s level');
  assert.ok(musicLevel({ slider: 0.35, master: 32, speaking: true }) < base * 0.5);
  assert.ok(musicLevel({ slider: 0.35, master: 32, stingerAgoMs: 200 }) < base);
  assert.equal(musicLevel({ slider: 0.35, master: 32, stingerAgoMs: 5000 }), base);
  assert.equal(musicLevel({ slider: 0, master: 32 }), 0);
  assert.equal(musicLevel({ slider: 0.35, master: 32, muted: true }), 0);
});

class FakeEl {
  constructor() { this.attrs = {}; this.paused = true; this.volume = 1; this.listeners = {}; this.loads = 0; }
  set src(v) { this.attrs.src = v; }
  get src() { return this.attrs.src || ''; }
  getAttribute(k) { return this.attrs[k] == null ? null : this.attrs[k]; }
  removeAttribute(k) { delete this.attrs[k]; }
  addEventListener(ev, fn) { (this.listeners[ev] = this.listeners[ev] || []).push(fn); }
  fire(ev) { for (const fn of this.listeners[ev] || []) fn(); }
  play() { this.paused = false; return Promise.resolve(); }
  pause() { this.paused = true; }
  load() { this.loads++; }
}
function fakeTimers() {
  const timers = new Map();
  let id = 0;
  return {
    timers,
    api: {
      setInterval: (f, ms) => { timers.set(++id, { f, ms, every: true }); return id; },
      clearInterval: (h) => timers.delete(h),
      setTimeout: (f, ms) => { timers.set(++id, { f, ms }); return id; },
      clearTimeout: (h) => timers.delete(h),
    },
    runOnce() { for (const [k, x] of [...timers]) { if (!x.every) timers.delete(k); x.f(); } },
  };
}

test('music: slider 0 fetches nothing; a run streams the station from the bucket; the session end stops it', async () => {
  const fetched = [];
  const els = [];
  let slider = 0;
  let station = 'sissy';
  const tm = fakeTimers();
  const music = createPackMusic({
    fetchImpl: async (u) => { fetched.push(u); return { ok: true, json: async () => JSON.parse(JSON.stringify(LIVE)) }; },
    makeAudio: () => { const e = new FakeEl(); els.push(e); return e; },
    station: () => station, slider: () => slider, master: () => 32, timers: tm.api, rand: () => 0.3,
  });
  assert.equal(await music.runStarted(), false);
  assert.deepEqual(fetched, [], 'off: nothing fetched');
  assert.equal(els.length, 0);

  slider = 0.35;
  music.setSlider(0.35);
  await new Promise((r) => setImmediate(r));
  assert.deepEqual(fetched, [RADIO_URL]);
  let s = music.state();
  assert.equal(s.station, 'trance', 'sissy has no track today: trance');
  assert.equal(s.fellBack, true);
  assert.ok(els[0].getAttribute('src').startsWith('https://media.cclabs.app/radio/v1/'));
  assert.ok(LIVE.tracks.find((x) => x.url === els[0].getAttribute('src')).playlist === 'trance');
  assert.equal(els[0].paused, false);
  for (let i = 0; i < 40; i++) music.tick();
  assert.ok(Math.abs(els[0].volume - 0.35 * 0.32 * 0.6) < 0.002, `eased to ${els[0].volume}`);

  // a track ends: the next of the shuffle; after a whole round every trance track has played
  const seen = new Set([els[0].getAttribute('src')]);
  for (let i = 0; i < 3; i++) { els[0].fire('ended'); seen.add(els[0].getAttribute('src')); }
  assert.equal(seen.size, 4);

  music.sessionEnded();
  assert.equal(els[0].paused, true);
  assert.equal(els[0].getAttribute('src'), null, 'the stream is let go');
  assert.equal(tm.timers.size, 0, 'no ticker left');

  station = 'bimbo';
  await music.runStarted();
  assert.deepEqual(fetched, [RADIO_URL], 'the list is fetched once a page');
  s = music.state();
  assert.equal(s.station, 'bimbo');
  assert.equal(LIVE.tracks.find((x) => x.url === els[0].getAttribute('src')).playlist, 'bimbo');
  assert.equal(els.length, 1, 'one element for the page');

  music.setSlider(0);
  assert.equal(els[0].getAttribute('src'), null, 'slider to 0 empties the element');
  music.setSlider(0.5);
  await new Promise((r) => setImmediate(r));
  assert.ok(els[0].getAttribute('src'), 'back up during a run: playing again');
});

test('music: a track that fails is skipped, and a station whose every track fails goes quiet', async () => {
  const el = new FakeEl();
  const tm = fakeTimers();
  const music = createPackMusic({
    fetchImpl: async () => ({ ok: true, json: async () => ({ tracks: [t('a', 'goon'), t('b', 'goon')] }) }),
    makeAudio: () => el, station: () => 'goon', slider: () => 0.35, timers: tm.api,
  });
  await music.runStarted();
  const first = el.getAttribute('src');
  el.fire('error');
  tm.runOnce();
  assert.notEqual(el.getAttribute('src'), first);
  el.fire('error');
  assert.equal(el.getAttribute('src'), null);
  assert.deepEqual(music.state().stops, ['every track failed']);
});

// ---- the whole lane through createPackSound ------------------------------------------------------------------------

function fakeWin() {
  const ls = {};
  return {
    ls,
    addEventListener(ev, fn) { (ls[ev] = ls[ev] || []).push(fn); },
    removeEventListener(ev, fn) { ls[ev] = (ls[ev] || []).filter((f) => f !== fn); },
    fire(ev, detail) { for (const fn of [...(ls[ev] || [])]) fn({ detail }); },
  };
}

test('packSound: the voice is set at install and read again at each run; words follow a choice at once', async () => {
  resetSwitches('');
  const calls = [];
  const drift = { setDriftHost: (v) => calls.push({ voice: v.voice, size: v.allow.size }), driftHostState: () => null, driftSpeaking: () => false };
  let current = { id: 'trance', voice: null, station: 'trance', words: ['Relax', 'Focus'], veil: {} };
  const subs = [];
  const drops = { obey: 'drop_obey.mp3' };
  const win = fakeWin();
  const fetched = [];
  const ps = createPackSound({
    loadDrift: async () => drift, loadSession: async () => ({ xr: { on() {} } }), drops,
    pack: () => current, onPackChange: (fn) => { subs.push(fn); return () => {}; }, win, gestured: () => true,
    musicDeps: { fetchImpl: async (u) => { fetched.push(u); return { ok: true, json: async () => LIVE }; }, makeAudio: () => new FakeEl(), timers: fakeTimers().api },
  });
  const records = [];
  ps.install({ record: (k, d) => records.push([k, d]), masterVolume: () => 32 });
  await new Promise((r) => setImmediate(r));
  assert.deepEqual(calls, [{ voice: null, size: 0 }], 'trance: no spoken line');
  assert.deepEqual(drops, { relax: '../../packs/trance/words/relax.mp3' }, 'the default whispers stand down for the pack\'s clips');
  assert.equal(rangeValue('music'), 0.35, 'the music slider is registered at its fallback');
  assert.ok(listRanges().some((r) => r.name === 'music' && r.min === 0 && r.max === 1));

  // a choice in the Warren: the words change now, the voice waits for the run
  current = { id: 'chastity', voice: 'circe', station: 'chastity', words: ['EMPTY', 'SINK DEEPER'], veil: { spiral: 'SINK' } };
  subs.forEach((fn) => fn(current));
  assert.deepEqual(drops, { empty: '../../packs/chastity/words/empty.mp3', sink: '../../packs/chastity/words/sink.mp3' });
  assert.equal(calls.length, 1);
  win.fire('dtrh:feel', { kind: 'phase', state: 'requesting' });
  win.fire('dtrh:feel', { kind: 'phase', state: 'countdown' });
  win.fire('dtrh:feel', { kind: 'phase', state: 'running' });
  await new Promise((r) => setImmediate(r));
  assert.deepEqual(calls[1], { voice: 'circe', size: VOICE_SUBSET.circe.length });
  assert.equal(calls.length, 2, 'once per run');
  assert.deepEqual(fetched, [RADIO_URL]);
  assert.equal(ps.state().music.station, 'trance', 'chastity has no track today: trance');
  win.fire('dtrh:feel', { kind: 'phase', state: 'recap' });
  win.fire('dtrh:feel', { kind: 'phase', state: 'warren' });
  current = { id: 'bimbo', voice: 'sissy', station: 'bimbo', words: ['GOOD GIRL'], veil: {} };
  subs.forEach((fn) => fn(current));
  win.fire('dtrh:feel', { kind: 'phase', state: 'requesting' });
  await new Promise((r) => setImmediate(r));
  assert.deepEqual(calls[2], { voice: 'sissy', size: VOICE_SUBSET.sissy.length });
  assert.equal(ps.state().music.station, 'bimbo');
  assert.equal(ps.init({ type: 'init', modId: 'builtin-ccp-default' }).modId, 'builtin-ccp-default', 'init goes out as it came');
});

test('packSound: no touch yet, no music until the first one; ?off=packsound leaves everything as the base had it', async () => {
  resetSwitches('');
  const win = fakeWin();
  const fetched = [];
  let touched = false;
  const ps = createPackSound({
    loadDrift: async () => ({ setDriftHost() {}, driftHostState: () => null }), loadSession: async () => ({}), drops: {},
    pack: () => ({ id: 'goon', voice: null, station: 'goon', words: [], veil: {} }), onPackChange: () => () => {}, win,
    gestured: () => touched,
    musicDeps: { fetchImpl: async (u) => { fetched.push(u); return { ok: true, json: async () => LIVE }; }, makeAudio: () => new FakeEl(), timers: fakeTimers().api },
  });
  ps.install({});
  win.fire('dtrh:feel', { kind: 'phase', state: 'running' });
  await new Promise((r) => setImmediate(r));
  assert.deepEqual(fetched, []);
  touched = true;
  win.fire('pointerdown', {});
  await new Promise((r) => setImmediate(r));
  assert.deepEqual(fetched, [RADIO_URL]);
  assert.equal(ps.state().music.station, 'goon');

  resetSwitches('?off=packsound');
  const calls = [];
  const drops = { obey: 'drop_obey.mp3' };
  const off = createPackSound({
    loadDrift: async () => ({ setDriftHost: () => calls.push(1) }), drops, pack: () => packById('trance'),
    onPackChange: () => () => {}, win: fakeWin(), gestured: () => true,
  });
  off.install({});
  await new Promise((r) => setImmediate(r));
  assert.deepEqual(calls, []);
  assert.deepEqual(drops, { obey: 'drop_obey.mp3' });
  assert.equal(off.state().off, true);
  resetSwitches('');
  void setRange;
});
