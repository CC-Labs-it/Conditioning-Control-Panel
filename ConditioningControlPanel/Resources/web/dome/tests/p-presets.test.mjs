import test from 'node:test';
import assert from 'node:assert/strict';
import { createDome } from '../core/state.js';
import { PACKS } from '../../dtrh/webhost/packs.js';
import { paletteFor, PALETTE_ROLES, hexNumber } from '../core/palette.js';
import { PRESET_IDS, DOME_NICHES, presetOf, presetList, stepPresetId, packFor } from '../presets/table.js';
import { NICHE_IDS } from '../feed/niches.js';
import { resolveInput, readStored, foldHost, cleanDomeBlock, listenHost, PRESET_KEY, DTRH_PACK_KEY, cleanNicheIds } from '../core/input.js';
import { installPresets, getPresets, STEP_SETTLE_S } from '../presets/index.js';
import { fakeStorage } from './c-fakes.mjs';

/* Wave 5, lane P: the table of seven presets, the one resolved input (host, address, stored, routes, table), the
 * host bridge and the runtime that sets dome.preset and emits 'preset'. Node only: nothing here says how a preset
 * looks or sounds in the headset. */

test('the table: DtRH\'s six packs by import plus Censored, each with its palette and a wider niche list', () => {
  assert.deepEqual(PRESET_IDS, ['trance', 'bimbo', 'sissy', 'drone', 'goon', 'chastity', 'censored']);
  for (const pack of PACKS) {
    const p = presetOf(pack.id);
    assert.equal(p.id, pack.id);
    assert.equal(p.name, pack.name, 'the pack names stay as DtRH has them');
    assert.equal(p.blurb, pack.blurb);
    assert.deepEqual([...p.words], pack.words, 'words are the pack\'s own, verbatim');
    assert.deepEqual({ ...p.veil }, pack.veil);
    assert.equal(p.voice, pack.voice);
    assert.equal(p.station, pack.station);
    assert.deepEqual([...p.bouncing], pack.thoughts);
    for (const n of pack.niches) assert.ok(p.niches.includes(n), `${pack.id} keeps the pack's niche ${n}`);
    assert.deepEqual({ ...p.palette }, { ...paletteFor(pack.id) });
  }
  const want = { trance: ['hypno', 'cosplay', 'amateur'], bimbo: ['bambisleep', 'bimbo', 'hypno'], sissy: ['sissy', 'beta', 'censored'],
    drone: ['hypno', 'censored', 'goon'], goon: ['goon', 'relapse', 'hentai'], chastity: ['beta', 'censored', 'relapse'], censored: ['censored', 'beta', 'hypno'] };
  for (const id of PRESET_IDS) {
    assert.deepEqual([...presetOf(id).niches], want[id], `${id}: the director's niche proposal`);
    for (const n of presetOf(id).niches) assert.ok(NICHE_IDS.includes(n), `${n} is a catalog id`);
    assert.deepEqual([...DOME_NICHES[id]], want[id]);
  }
  const c = presetOf('censored');
  const t = packFor('trance');
  assert.equal(c.name, 'censored');
  assert.match(c.blurb, /^[a-z0-9 ,.']+$/, 'lowercase, no exclamation marks');
  assert.ok(!/[!—–]/.test(c.blurb));
  assert.deepEqual([...c.words], t.words, 'the CCP Default words');
  assert.deepEqual([...c.bouncing], t.thoughts, 'the CCP Default bouncing text');
  assert.equal(c.voice, null);
  assert.equal(c.station, 'trance');
  assert.ok(Object.isFrozen(c) && Object.isFrozen(c.words) && Object.isFrozen(c.palette));
  assert.equal(hexNumber(presetOf('trance').palette.ink), 0x140a18, 'trance is the dome as it was');
  assert.equal(presetOf('nope').id, 'trance');
  assert.equal(presetList().length, 7);
  assert.equal(stepPresetId('censored', 1), 'trance');
  assert.equal(stepPresetId('trance', -1), 'censored');
  for (const p of PRESET_IDS.map((id) => presetOf(id))) for (const r of PALETTE_ROLES) assert.match(p.palette[r], /^#[0-9a-f]{6}$/i);
});

test('the input resolves in order: picked, host, address, stored dome, stored DtRH, table; only the table asks for the card', () => {
  const none = { id: null, from: null };
  let r = resolveInput({});
  assert.equal(r.preset.id, 'trance'); assert.equal(r.card, true); assert.equal(r.sources.preset, 'table');
  r = resolveInput({ stored: { id: 'goon', from: 'dtrh' } });
  assert.equal(r.preset.id, 'goon'); assert.equal(r.card, true, 'wave 12: the Descent\'s pick still asks the card'); assert.equal(r.sources.preset, 'stored-dtrh');
  r = resolveInput({ stored: { id: 'goon', from: 'dome' } });
  assert.equal(r.preset.id, 'goon'); assert.equal(r.card, false); assert.equal(r.sources.preset, 'stored');
  r = resolveInput({ search: '?preset=drone', stored: { id: 'goon', from: 'dome' } });
  assert.equal(r.preset.id, 'drone'); assert.equal(r.sources.preset, 'address');
  const host = foldHost(null, { type: 'init', dome: { preset: 'sissy' } });
  r = resolveInput({ host, search: '?preset=drone', stored: none });
  assert.equal(r.preset.id, 'sissy'); assert.equal(r.sources.preset, 'host');
  r = resolveInput({ host, picked: 'chastity', search: '?preset=drone' });
  assert.equal(r.preset.id, 'chastity'); assert.equal(r.sources.preset, 'picked');
  // the stored choice: the dome's own key wins over DtRH's
  const s = fakeStorage();
  assert.deepEqual(readStored(s), none);
  s.setItem(DTRH_PACK_KEY, 'bimbo');
  assert.deepEqual(readStored(s), { id: 'bimbo', from: 'dtrh' });
  s.setItem(PRESET_KEY, 'censored');
  assert.deepEqual(readStored(s), { id: 'censored', from: 'dome' });
  s.setItem(PRESET_KEY, 'junk');
  assert.deepEqual(readStored(s), { id: 'bimbo', from: 'dtrh' });
  // ?niches= sets the pictures for any preset; `own` stands for the host's selected niches
  r = resolveInput({ search: '?preset=drone&niches=goon,own,bad id' });
  assert.deepEqual([...r.preset.niches], ['goon', 'own']);
  const h2 = foldHost(null, { type: 'init', online: { niches: [{ id: 'sissy', selected: true }, { id: 'bbc', selected: false }, { id: 'futa', selected: true }] } });
  r = resolveInput({ host: h2, search: '?niches=hypno,own' });
  assert.deepEqual([...r.preset.niches], ['hypno', 'sissy', 'futa']);
  assert.deepEqual(cleanNicheIds('A, b ,a,'), ['a', 'b']);
});

test('words: the pack\'s by default, the owner\'s own set with words=mine, the host\'s list over both', () => {
  const own = ['ONE', 'TWO', '  TWO ', 'x'.repeat(60)];
  let r = resolveInput({ search: '?preset=drone', wordsMode: 'preset', ownWords: own });
  assert.deepEqual([...r.preset.words], packFor('drone').words); assert.equal(r.sources.words, 'table');
  r = resolveInput({ search: '?preset=drone', wordsMode: 'mine', ownWords: own });
  assert.deepEqual([...r.preset.words], ['ONE', 'TWO'], 'cleaned: trimmed, repeats and long ones dropped'); assert.equal(r.sources.words, 'route');
  r = resolveInput({ search: '?preset=drone', wordsMode: 'mine', ownWords: null });
  assert.deepEqual([...r.preset.words], packFor('drone').words, 'no own set: the pack\'s words stand');
  const host = foldHost(null, { type: 'init', dome: { words: ['MINE', 7, ''] } });
  r = resolveInput({ host, search: '?preset=drone', wordsMode: 'mine', ownWords: own });
  assert.deepEqual([...r.preset.words], ['MINE']); assert.equal(r.sources.words, 'host');
});

test('the host message: init and dome are folded, every field checked, junk dropped; palette laid over role by role', () => {
  assert.deepEqual(cleanDomeBlock({ preset: 'evil', words: 'no', palette: { accent: 'red', ink: '#010203', bogus: '#ffffff' }, audio: { voice: 'robot', station: 'drone' } }),
    { palette: { ink: '#010203' }, audio: { station: 'drone' } });
  let h = foldHost(null, { type: 'init', assets: [{ id: 'a' }], settings: { muted: true }, dome: { preset: 'goon', palette: { accent: '#00ff00' },
    audio: { voice: null, tracks: [{ id: 't1', title: 'T', station: 'goon', url: '/x/t1.mp3' }, { id: 'bad' }] } } });
  assert.equal(h.seen, 1);
  let r = resolveInput({ host: h });
  assert.equal(r.preset.id, 'goon');
  assert.equal(r.preset.palette.accent, '#00ff00');
  assert.equal(r.preset.palette.ink, paletteFor('goon').ink, 'the other roles stay the preset\'s');
  assert.equal(r.preset.voice, null);
  assert.equal(r.audio.tracks.length, 1);
  assert.equal(r.assets.length, 1);
  h = foldHost(h, { type: 'dome', dome: { audio: { station: 'trance' } } });
  r = resolveInput({ host: h });
  assert.equal(r.preset.station, 'trance');
  assert.equal(r.preset.voice, null, 'a later dome message merges over init');
  assert.equal(r.preset.id, 'goon');
  assert.equal(foldHost(h, { type: 'other' }), h);
});

test('the bridge: ready goes out once, init and dome come in (as objects or JSON), anything else is left alone', () => {
  const ls = {}; const posted = [];
  const bridge = { addEventListener: (t, f) => { ls[t] = f; }, removeEventListener: (t) => { delete ls[t]; }, postMessage: (m) => posted.push(m) };
  const got = [];
  const link = listenHost({ bridge, onMessage: (m) => got.push(m.type) });
  assert.deepEqual(posted, [{ type: 'ready', page: 'dome', v: 1 }]);
  ls.message({ data: { type: 'init', dome: {} } });
  ls.message({ data: JSON.stringify({ type: 'dome', dome: {} }) });
  ls.message({ data: { type: 'assets-append' } });
  ls.message({ data: 'not json' });
  assert.deepEqual(got, ['init', 'dome']);
  link.dispose();
  assert.equal(ls.message, undefined);
  assert.equal(listenHost({ bridge: null, onMessage() {} }), null);
});

function fakeSwitches(values = {}) {
  const opts = new Map();
  return {
    option(name, choices, fb) { if (!opts.has(name)) opts.set(name, { value: values[name] || fb, ls: new Set() }); return opts.get(name).value; },
    optionValue: (n) => (opts.get(n) || {}).value || null,
    onOption(n, f) { const o = opts.get(n); o.ls.add(f); return () => o.ls.delete(f); },
    set(n, v) { const o = opts.get(n); o.value = v; for (const f of o.ls) f(v); },
  };
}
function fakeTimers() {
  let id = 0; const q = new Map();
  return { setTimer: (f) => { q.set(++id, f); return id; }, clearTimer: (i) => q.delete(i), flush() { const fs = [...q.values()]; q.clear(); for (const f of fs) f(); }, get size() { return q.size; } };
}

test('the runtime: dome.preset before any lane, one first emit, a pick stores the dome\'s key and tells the host', async () => {
  const dome = createDome();
  const storage = fakeStorage();
  storage.setItem(DTRH_PACK_KEY, 'bimbo');
  const ls = {}; const posted = [];
  const bridge = { addEventListener: (t, f) => { ls[t] = f; }, removeEventListener() {}, postMessage: (m) => posted.push(m) };
  const timers = fakeTimers();
  const p = await installPresets({ dome, switches: fakeSwitches(), search: '', storage, fetchFn: null, bridge, ...timers });
  assert.equal(dome.preset.id, 'bimbo', 'DtRH\'s pick when the dome has none');
  assert.equal(p.needCard, true, 'wave 12: the Descent\'s pick colours the room but the card still asks');
  assert.equal(getPresets(dome), p);
  const heard = [];
  dome.on('preset', (pr, meta) => heard.push([pr.id, meta]));
  p.start(); p.start();
  assert.deepEqual(heard, [['bimbo', { first: true, pick: false, by: 'stored-dtrh' }]]);
  p.pick('drone', 'card');
  assert.equal(dome.preset.id, 'drone');
  assert.equal(dome.preset.palette.accent, paletteFor('drone').accent);
  assert.deepEqual(heard[1], ['drone', { first: false, pick: true, by: 'card' }]);
  assert.equal(storage.getItem(PRESET_KEY), 'drone');
  assert.equal(storage.getItem(DTRH_PACK_KEY), 'bimbo', 'DtRH\'s own key is never written');
  assert.deepEqual(posted.at(-1), { type: 'dome-preset', id: 'drone', by: 'card' });
  assert.equal(p.needCard, false, 'picked on the card: never asked again');
  // the next visit reads the dome's own key and skips the card
  const again = await installPresets({ dome: createDome(), switches: fakeSwitches(), search: '', storage, fetchFn: null, bridge: null });
  assert.equal(again.preset.id, 'drone'); assert.equal(again.needCard, false);
  again.dispose();
  // the menu's steps: shown at once, one pick after the quiet
  p.step(1); p.step(1);
  assert.equal(p.pending, 'chastity', 'drone, goon, chastity');
  assert.equal(dome.preset.id, 'drone', 'nothing picked while stepping');
  assert.equal(timers.size, 1, 'one timer, restarted by each step');
  timers.flush();
  assert.equal(dome.preset.id, 'chastity');
  assert.equal(heard.length, 3);
  assert.ok(STEP_SETTLE_S > 0.5 && STEP_SETTLE_S < 1.5);
  // stepping back to where it was picks nothing
  p.step(1); p.step(-1); p.commit();
  assert.equal(heard.length, 3);
  // a host init with its own preset, words and palette changes the running dome (not a page pick: no echo to the host)
  const before = posted.length;
  ls.message({ data: { type: 'init', dome: { preset: 'sissy', words: ['A WORD', 'ANOTHER'], palette: { accent: '#123456' } } } });
  assert.equal(dome.preset.id, 'sissy');
  assert.deepEqual([...dome.preset.words], ['A WORD', 'ANOTHER']);
  assert.equal(dome.preset.palette.accent, '#123456');
  assert.deepEqual(heard.at(-1)[1], { first: false, pick: true, by: 'host' });
  assert.equal(posted.length, before);
  // a later pick in the page beats the host's
  p.pick('goon', 'menu');
  assert.equal(dome.preset.id, 'goon');
  p.dispose();
  assert.equal(getPresets(dome), null);
});

test('the runtime: the card only on a true first entry; ?preset= and a host pick skip it; the own set is read once and is the default with a phrase on', async () => {
  const fresh = await installPresets({ dome: createDome(), switches: fakeSwitches(), search: '', storage: fakeStorage(), fetchFn: null, bridge: null });
  assert.equal(fresh.needCard, true);
  fresh.pick('drone', 'card');
  assert.equal(fresh.needCard, false, 'picked: never asked again');
  const byUrl = await installPresets({ dome: createDome(), switches: fakeSwitches(), search: '?preset=goon', storage: fakeStorage(), fetchFn: null, bridge: null });
  assert.equal(byUrl.needCard, false);
  assert.equal(byUrl.preset.id, 'goon');
  let fetched = 0;
  const fetchFn = async () => { fetched++; return { ok: true, json: async () => ({ phrases: ['MY WORD', 'MY OTHER'] }) }; };
  const sw = fakeSwitches();
  const dome = createDome();
  const p = await installPresets({ dome, switches: sw, search: '?preset=drone', storage: fakeStorage(), fetchFn, bridge: null });
  // lane MINE (pass 17): the route is asked once at the start, and with a phrase on, my words is the default
  assert.equal(fetched, 1, 'the own set is read once at the start');
  assert.deepEqual([...dome.preset.words], ['MY WORD', 'MY OTHER'], 'a phrase on: my words by default');
  const heard = [];
  dome.on('preset', (pr, meta) => heard.push([pr.words.length, meta]));
  p.start();
  sw.set('words', 'preset');
  assert.deepEqual([...dome.preset.words], packFor('drone').words);
  assert.deepEqual(heard.at(-1), [packFor('drone').words.length, { first: false, pick: false, by: 'words' }]);
  sw.set('words', 'mine');
  await new Promise((r) => setTimeout(r, 0));
  await new Promise((r) => setTimeout(r, 0));
  assert.equal(fetched, 1, 'never asked again');
  assert.deepEqual([...dome.preset.words], ['MY WORD', 'MY OTHER']);
  assert.deepEqual(heard.at(-1), [2, { first: false, pick: false, by: 'words' }]);
  const mine = await installPresets({ dome: createDome(), switches: fakeSwitches({ words: 'mine' }), search: '', storage: fakeStorage(),
    fetchFn: async () => ({ ok: false }), bridge: null });
  assert.equal(mine.stats().ownWords, null, 'a 404: the preset\'s words stand');
  assert.deepEqual([...mine.preset.words], packFor('trance').words);
  const empty = await installPresets({ dome: createDome(), switches: fakeSwitches({ words: 'mine' }), search: '?preset=goon', storage: fakeStorage(),
    fetchFn: async () => ({ ok: true, json: async () => ({ phrases: [] }) }), bridge: null });
  assert.deepEqual([...empty.preset.words], packFor('goon').words, 'an empty own list: the pack\'s words stand');
  assert.equal(empty.input.sources.words, 'table (no own set)');
});

test('emit hands every further argument to every listener, and data alone still calls fn(data)', () => {
  const dome = createDome();
  const seen = [];
  dome.on('preset', (...a) => seen.push(['a', a.length, a[1]]));
  dome.on('preset', (...a) => seen.push(['b', a.length, a[1], a[2]]));
  dome.on('depth', (...a) => seen.push(['d', a.length]));
  const meta = { first: true, pick: false, by: 'table' };
  assert.equal(dome.emit('preset', presetOf('trance'), meta, 'extra'), 2);
  dome.emit('depth', 0.3);
  assert.deepEqual(seen, [['a', 3, meta], ['b', 3, meta, 'extra'], ['d', 1]]);
});

test('a lane that hears \'preset\' gets the preset and the meta; the contract shape holds for every id', () => {
  const dome = createDome();
  const got = [];
  dome.on('preset', (p, meta) => got.push([p.id, meta && meta.first]));
  dome.emit('preset', presetOf('drone'), { first: false });
  dome.on('pop', (e, meta) => got.push([e, meta]));
  dome.emit('pop', 1);
  assert.deepEqual(got, [['drone', false], [1, undefined]]);
  for (const id of PRESET_IDS) {
    const p = presetOf(id);
    assert.deepEqual(Object.keys(p).sort(), ['blurb', 'bouncing', 'id', 'name', 'niches', 'palette', 'station', 'veil', 'voice', 'words'].sort());
    assert.deepEqual(Object.keys(p.veil).sort(), ['flash', 'glitch', 'pinkfilter', 'spiral']);
    assert.ok(p.voice === null || p.voice === 'sissy' || p.voice === 'circe');
    assert.ok(p.words.length > 10);
  }
});
