// Node tests for the niche packs (wave 10, lane P): the table in webhost/packs.js, the words seam in
// engine/settings.js (setHostWords) and webhost/packApply.js (words in force, niches handed to the website's host,
// bouncing text in every dealt run). Plain data and stubs only: nothing here can say how a word looks in a headset.
import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { execFileSync } from 'node:child_process';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

const here = path.dirname(fileURLToPath(import.meta.url));
const dtrh = path.resolve(here, '..', '..');          // .../Resources/web/dtrh
const webRoot = path.resolve(dtrh, '..');             // .../Resources/web, served as /
registerHooks({
  resolve(spec, ctx, next) {
    if (spec.startsWith('/dtrh/')) return { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true };
    return next(spec, ctx);
  },
});

// ---- a small browser: an EventTarget window with its own localStorage ----
function memStorage() {
  const m = new Map();
  return { getItem: (k) => (m.has(k) ? m.get(k) : null), setItem: (k, v) => m.set(k, String(v)), removeItem: (k) => m.delete(k), clear: () => m.clear(), map: m };
}
const win = new EventTarget();
win.localStorage = memStorage();
globalThis.window = win;
globalThis.localStorage = win.localStorage;   // engine/settings.js reads the bare global

const packs = await import('../packs.js');
const { PACKS, PACK_KEY, DEFAULT_PACK_ID, packById, choosePack, currentPack } = packs;
const settings = await import('../../engine/settings.js');
const { WORD_PACKS, S, allWords, activeWords, getVeilWords, setHostWords, setWordPack, onSettings } = settings;
const apply = await import('../packApply.js');
const { CONFIG_GLOBAL } = await import('../config.js');

const flush = () => new Promise((r) => setTimeout(r, 0));

/** The website campus provider's catalog ids (scripts/arcademy-web-ext/host/provider.js CATALOG, which is the
 *  desktop FypOnlineCoordinator.Catalog verbatim). A pack may only name these. */
const CATALOG_IDS = ['hypno', 'bimbo', 'sissy', 'hentai', 'censored', 'bbc', 'goon', 'amateur', 'relapse', 'bambisleep', 'futa', 'cosplay', 'beta'];

// ---------------------------------------------------------------- the table

test('six packs in the fixed order, each one complete', () => {
  assert.deepEqual(PACKS.map((p) => p.id), ['trance', 'bimbo', 'sissy', 'drone', 'goon', 'chastity']);
  assert.equal(new Set(PACKS.map((p) => p.id)).size, PACKS.length, 'no duplicate ids');
  assert.equal(DEFAULT_PACK_ID, 'trance');
  for (const p of PACKS) {
    assert.deepEqual(Object.keys(p).sort(), ['blurb', 'drops', 'id', 'name', 'niches', 'station', 'thoughts', 'veil', 'voice', 'words'], p.id);
    assert.equal(p.station, p.id, `${p.id}: the station is the id`);
    assert.ok(p.name && p.name === p.name.toLowerCase(), `${p.id}: name lower case`);
    assert.ok(typeof p.blurb === 'string' && p.blurb.length > 0 && p.blurb.length <= 70, `${p.id}: one short blurb`);
    assert.equal(p.blurb, p.blurb.toLowerCase(), `${p.id}: blurb lower case`);
    assert.ok(!/[!–—]/.test(p.blurb + p.name), `${p.id}: no exclamation mark, no en or em dash in the copy`);
    assert.deepEqual(p.drops, {}, `${p.id}: drops stays {} (lane S keeps its own map)`);
    assert.ok(Array.isArray(p.words) && p.words.length > 0, `${p.id}: words`);
    assert.ok(Array.isArray(p.thoughts) && p.thoughts.length > 0, `${p.id}: thoughts`);
    assert.ok(p.words.every((w) => typeof w === 'string' && w.trim() === w && w.length > 0));
    assert.equal(new Set(p.words.map((w) => w.toLowerCase())).size, p.words.length, `${p.id}: no word twice`);
    assert.ok(p.thoughts.every((w) => typeof w === 'string' && w === w.toUpperCase()), `${p.id}: thoughts upper case`);
    assert.ok(Array.isArray(p.niches) && p.niches.length > 0, `${p.id}: niches never empty`);
    for (const n of p.niches) assert.ok(CATALOG_IDS.includes(n), `${p.id}: niche ${n} is in the catalog`);
    assert.deepEqual(Object.keys(p.veil).sort(), ['flash', 'glitch', 'pinkfilter', 'spiral'], `${p.id}: four veil words`);
    for (const w of Object.values(p.veil)) assert.ok(p.words.includes(w), `${p.id}: veil word ${w} is one of its words`);
  }
});

test('niches, voices and stations are the ones the brief names', () => {
  const by = Object.fromEntries(PACKS.map((p) => [p.id, p]));
  assert.deepEqual(by.trance.niches, ['hypno']);
  assert.deepEqual(by.bimbo.niches, ['bambisleep', 'bimbo']);
  assert.deepEqual(by.sissy.niches, ['sissy']);
  assert.deepEqual(by.drone.niches, ['hypno']);
  assert.deepEqual(by.goon.niches, ['goon', 'relapse']);
  assert.deepEqual(by.chastity.niches, ['beta']);
  assert.deepEqual(PACKS.map((p) => p.voice), [null, 'sissy', 'sissy', null, null, 'circe']);
  assert.equal(packById('nope').id, 'trance', 'an unknown id is the default pack');
});

/** The lists of BuiltInMods.cs, parsed the plain way (a `{ "X", true }` row or a `"X",` row) from `Field = new` to its `}`. */
function modLists(src) {
  const lines = src.split(/\r?\n/);
  const out = {};
  let mod = null;
  for (let i = 0; i < lines.length; i++) {
    const fn = /private static ModManifest (Create\w+)\(\)/.exec(lines[i]);
    if (fn) { mod = fn[1]; out[mod] = {}; continue; }
    const f = /^\s*(SubliminalPool|CustomTriggers|BouncingTextPool) = new/.exec(lines[i]);
    if (!mod || !f) continue;
    const items = [];
    let j = i + 1;
    for (; j < lines.length && !/^\s*\}[,;]?\s*$/.test(lines[j]); j++) {
      const m = /^\s*\{\s*"((?:[^"\\]|\\.)*)"\s*,\s*true\s*\},?\s*$/.exec(lines[j]) || /^\s*"((?:[^"\\]|\\.)*)",?\s*$/.exec(lines[j]);
      if (m) items.push(m[1]);
    }
    out[mod][f[1]] = { items, from: i + 1, to: j + 1 };
    i = j;
  }
  return out;
}
function builtInModsSource() {
  const onDisk = path.resolve(dtrh, '..', '..', '..', 'Models', 'BuiltInMods.cs');
  if (fs.existsSync(onDisk)) return fs.readFileSync(onDisk, 'utf8');
  try {
    return execFileSync('git', ['show', 'HEAD:ConditioningControlPanel/Models/BuiltInMods.cs'], { cwd: dtrh, encoding: 'utf8', maxBuffer: 8 << 20, stdio: ['ignore', 'pipe', 'ignore'] });
  } catch (e) { return null; }
}

test('every word list is the built-in mod\'s own, verbatim, at the lines the table names', (t) => {
  const src = builtInModsSource();
  if (!src) { t.skip('BuiltInMods.cs is neither on disk nor in git here'); return; }
  const L = modLists(src);
  const join = (...lists) => { const seen = new Set(); const out = []; for (const l of lists) for (const w of l) { if (seen.has(w.toLowerCase())) continue; seen.add(w.toLowerCase()); out.push(w); } return out; };
  const SOURCE = { trance: 'CreateCCPDefault', bimbo: 'CreateBambiSleep', sissy: 'CreateSissyHypno', drone: 'CreateDronification', goon: 'CreateInfectionControl', chastity: 'CreateLocked' };
  const table = fs.readFileSync(path.join(dtrh, 'webhost', 'packs.js'), 'utf8');
  for (const p of PACKS) {
    const m = L[SOURCE[p.id]];
    assert.ok(m && m.SubliminalPool && m.CustomTriggers, `${p.id}: ${SOURCE[p.id]} has a pool and triggers`);
    assert.deepEqual(p.words, join(m.SubliminalPool.items, m.CustomTriggers.items), `${p.id}: words = subliminal pool + triggers`);
    const bounce = m.BouncingTextPool && m.BouncingTextPool.items.length ? m.BouncingTextPool.items : m.SubliminalPool.items.map((w) => w.toUpperCase());
    assert.deepEqual(p.thoughts, bounce, `${p.id}: thoughts = the bouncing text pool, or the subliminal pool in upper case`);
    for (const w of Object.values(p.veil)) assert.ok(m.SubliminalPool.items.includes(w), `${p.id}: veil word ${w} from the subliminal pool`);
    // the source lines named in the table's comment are where the lists really are
    for (const field of ['SubliminalPool', 'CustomTriggers']) {
      const { from, to } = m[field];
      assert.ok(table.includes(`${field} ${from}-${to}`), `${p.id}: the comment names ${field} ${from}-${to}`);
    }
  }
});

// ---------------------------------------------------------------- the seam

test('with no pack the word readers are the desktop\'s, byte for byte', () => {
  setHostWords(null);
  S.customWords = ['Mine too'];
  S.wordsOff = [];
  for (const wp of WORD_PACKS) {
    S.wordPack = wp.id;
    assert.deepEqual(allWords(), [...wp.words, 'Mine too']);
    assert.equal(getVeilWords(), wp.veil, 'the very veil object of the crafted pack');
  }
  S.wordPack = 'bimbo_classic';
  assert.deepEqual(WORD_PACKS.map((p) => p.id), ['bimbo_classic', 'good_girl', 'blank_slate'], 'the crafted packs are untouched');
  assert.equal(settings.getHostWords(), null, 'no pack in force');
  S.customWords = [];
});

test('a pack\'s words stand in, custom words join them, the veil follows, and a change is heard at once', () => {
  const heard = [];
  const off = onSettings((k) => heard.push(k));
  S.customWords = ['My word', 'good pet'];
  S.wordsOff = ['KNEEL'];
  const chastity = packById('chastity');
  setHostWords(chastity);
  assert.deepEqual(heard, ['words'], 'the word-card consumers are told');
  assert.deepEqual(allWords(), [...chastity.words, 'My word'], 'pack words, then the player\'s own (a pack word is not listed twice)');
  assert.ok(!activeWords().includes('KNEEL') && activeWords().includes('MINE'), 'a word the player switched off stays off');
  assert.deepEqual(getVeilWords(), chastity.veil);
  const got = settings.getHostWords();
  assert.deepEqual(got, { words: chastity.words, veil: chastity.veil, thoughts: chastity.thoughts });
  got.words.push('x');
  assert.equal(settings.getHostWords().words.length, chastity.words.length, 'a copy: a reader cannot change what is in force');
  setHostWords(packById('drone'));
  assert.equal(allWords()[0], 'UNIT FREEZE', 'a later pack replaces the earlier one with no reload');
  setWordPack('good_girl');
  assert.equal(allWords()[0], 'UNIT FREEZE', 'in web mode the pack wins over the crafted pick');
  setHostWords({ words: ['A'], veil: { spiral: 'A' } });
  assert.deepEqual(getVeilWords(), { spiral: 'A', pinkfilter: 'Good girl', glitch: 'Submit', flash: 'Pretty' }, 'a missing veil word falls back to the crafted pack\'s');
  setHostWords({ words: [] });
  assert.deepEqual(allWords().slice(0, WORD_PACKS[1].words.length), WORD_PACKS[1].words, 'an empty pack is no pack');
  setWordPack('bimbo_classic');
  S.customWords = [];
  S.wordsOff = [];
  off();
});

test('the seam is called by webhost/packApply.js alone, and packApply is loaded by the web host alone', () => {
  const files = [];
  const walk = (d) => {
    for (const e of fs.readdirSync(d, { withFileTypes: true })) {
      const p = path.join(d, e.name);
      if (e.isDirectory()) { if (e.name !== 'vendor' && e.name !== 'tests' && e.name !== 'node_modules') walk(p); }
      else if (/\.(m?js|html)$/.test(e.name)) files.push(p);
    }
  };
  walk(dtrh);
  const rel = (p) => path.relative(dtrh, p).split(path.sep).join('/');
  const callers = files.filter((f) => fs.readFileSync(f, 'utf8').includes('setHostWords')).map(rel).sort();
  assert.deepEqual(callers, ['engine/settings.js', 'webhost/packApply.js']);
  const importers = files.filter((f) => /packApply\.js['"]/.test(fs.readFileSync(f, 'utf8'))).map(rel).sort();
  assert.deepEqual(importers, ['webhost/host.js']);
  // and the host itself only ever comes in through the web-mode door of bridge.js
  const hostImporters = files.filter((f) => /webhost\/host\.js['"]/.test(fs.readFileSync(f, 'utf8'))).map(rel);
  assert.deepEqual(hostImporters, ['bridge.js']);
  const bridge = fs.readFileSync(path.join(dtrh, 'bridge.js'), 'utf8');
  assert.match(bridge, /import\('\.\/webhost\/host\.js'\)/, 'a dynamic import, not a static one');
});

// ---------------------------------------------------------------- packApply

test('install puts the current pack\'s words in force, a choice switches words at once and hands the website its niches', async () => {
  apply._resetPacksForTest();
  win.localStorage.clear();
  const calls = [];
  win[CONFIG_GLOBAL] = { setNiches: (ids) => { calls.push(ids); return Promise.resolve({ key: 'media.niches', value: ids }); } };
  const log = [];
  apply.installPacks({ record: (k, d) => log.push([k, d]), post() {} });
  await flush(); await flush();
  assert.deepEqual(allWords(), packById('trance').words, 'a player who never chose falls back to trance');
  assert.deepEqual(calls, [], 'a boot sends no niches');
  choosePack('bimbo');
  assert.equal(allWords()[0], 'BAMBI FREEZE', 'the next word is already the new pack\'s');
  assert.deepEqual(getVeilWords(), packById('bimbo').veil);
  await flush();
  assert.deepEqual(calls, [['bambisleep', 'bimbo']], 'the website host is handed the pack\'s niches');
  assert.ok(log.some(([k, d]) => k === 'pack-niches' && d.applied === true && d.id === 'bimbo'));
  assert.equal(win.localStorage.getItem(PACK_KEY), 'bimbo');
  assert.ok(!win.localStorage.map.has('arc-web:niches'), 'the game never writes the website\'s niche key itself');
  delete win[CONFIG_GLOBAL];
});

test('on the kit a choice changes the words and only records the niches', async () => {
  apply._resetPacksForTest();
  delete win[CONFIG_GLOBAL];
  const log = [];
  apply.installPacks({ record: (k, d) => log.push([k, d]) });
  await flush(); await flush();
  choosePack('goon');
  assert.equal(allWords()[0], 'Resistance is futile');
  const n = log.find(([k]) => k === 'pack-niches');
  assert.ok(n && n[1].applied === false && /installed app/.test(n[1].why));
  // a host whose door throws never breaks the choice
  win[CONFIG_GLOBAL] = { setNiches: () => { throw new Error('boom'); } };
  choosePack('sissy');
  assert.equal(allWords()[0], 'FREEZE');
  assert.ok(log.some(([k]) => k === 'pack-niches-failed'));
  delete win[CONFIG_GLOBAL];
});

test('every dealt run carries the pack in force as its bouncing text, and nothing else changes', () => {
  win.localStorage.clear();
  const rc = { durationSec: 300, thoughtTexts: ['GIVE IN'], craftedItems: { a: 1 } };
  const out = apply.packRunConfig(rc);
  assert.deepEqual(out.thoughtTexts, packById('trance').thoughts);
  assert.equal(out.durationSec, 300);
  assert.equal(out.craftedItems, rc.craftedItems);
  assert.deepEqual(rc.thoughtTexts, ['GIVE IN'], 'the dealt object is not changed in place');
  choosePack('chastity');
  assert.deepEqual(apply.packRunConfig(rc).thoughtTexts, packById('chastity').thoughts, 'the next run follows the new choice');
  assert.notEqual(apply.packRunConfig(rc).thoughtTexts, packById('chastity').thoughts, 'a copy, never the table itself');
  assert.equal(apply.packRunConfig(null), null);
  const init = { type: 'init', modId: 'builtin-ccp-default' };
  assert.equal(apply.packInit(init), init);
  assert.equal(currentPack().id, 'chastity');
});
