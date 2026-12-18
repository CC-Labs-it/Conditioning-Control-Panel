/* The lo-fi radio's track list (T&C 1.0, 2026-12-01): assets/lofi/tracks.js and waveforms.js are written by the
 * rerunnable build in the private audio folder (hypno-audio-craft/lofi/expansion-1/ship/build.py). Censored's six
 * tracks sit behind that build's --censored switch, off by default: while they are out, player.js lends the Censored
 * station the trance set, and when they are in, the loan goes. Every station plays something either way. */
import assert from 'node:assert/strict';
import { existsSync, readFileSync } from 'node:fs';
import test from 'node:test';
import vm from 'node:vm';

const here = (p) => new URL(p, import.meta.url);
const load = (file) => {
  const sandbox = { window: {}, globalThis: {} };
  sandbox.globalThis = sandbox;
  vm.runInNewContext(readFileSync(here(file), 'utf8'), sandbox);
  return sandbox;
};
const TRACKS = load('../assets/lofi/tracks.js').window.FUZZ_TRACKS;
const WAVES = load('../assets/lofi/waveforms.js').FUZZ_WAVES;
/* lane X (Christmas, 2026-12-16): the seasonal rows' envelopes live in their own file, fetched only in season. */
const XMAS_WAVES = load('../assets/lofi/christmas-waves.js').FUZZ_XMAS_WAVES;
const ALL_WAVES = { ...WAVES.tracks, ...XMAS_WAVES.tracks };
const player = readFileSync(here('../assets/lofi/player.js'), 'utf8');
const SKINS = JSON.parse(player.match(/const skinIds = (\[[^\]]*\]);/)[1]);
const HOME = Function(`return (${player.match(/const homeSets = (\{[^}]*\});/)[1]});`)();
/* The staging folder the hosts copy the radio from (outside git; only on the machine that built it). */
/* lane X: C:/tc-stage/xmas-lofi holds the 38 shipped files and the 12 Christmas songs, so it is the default while it exists. */
const STAGE = process.env.TC_LOFI_ROOT || (existsSync('C:/tc-stage/xmas-lofi') ? 'C:/tc-stage/xmas-lofi' : 'C:/Projects/hypno-audio-craft/lofi/expansion-1/ship/audio');

const count = (station) => TRACKS.filter((t) => t.station === station && !t.season).length;

test('every station plays its own tracks or a set it is lent, and goon has its own', () => {
  for (const skin of SKINS) {
    const home = HOME[skin] || skin;
    assert.ok(count(home) > 0, `${skin} plays ${home}, which has tracks`);
    if (HOME[skin]) assert.equal(count(skin), 0, `${skin} borrows only while it has none of its own`);
  }
  assert.equal(HOME.goon, undefined, 'goon no longer borrows infection');
  assert.ok(count('goon') >= 6);
});

test('Censored rows ship only with the switch on, and then the loan to trance goes', () => {
  if (HOME.censored) assert.equal(count('censored'), 0, 'switch off: no Censored row');
  else assert.ok(count('censored') > 0, 'switch on: Censored has its own tracks');
});

test('ids are unique and match the waveform envelopes one to one', () => {
  const ids = TRACKS.map((t) => t.id);
  assert.equal(new Set(ids).size, ids.length);
  assert.deepEqual([...ids].sort(), Object.keys(ALL_WAVES).sort());
  assert.equal(WAVES.rate, 30);
  assert.equal(XMAS_WAVES.rate, 30);
  assert.deepEqual(Object.keys(XMAS_WAVES.tracks).sort(), [...TRACKS].filter((t) => t.season).map((t) => t.id).sort(), 'the seasonal file holds the seasonal rows only');
  for (const t of TRACKS) {
    assert.match(t.id, /^[a-z0-9]+(-[a-z0-9]+)*$/, t.id);
    assert.equal(t.src, `audio/${t.id}.mp3`, t.id);
    assert.equal(t.peaks.length, 160, t.id);
    const frames = Buffer.from(ALL_WAVES[t.id], 'base64').length;
    assert.ok(Math.abs(frames / WAVES.rate - t.duration) < 0.05, `${t.id}: ${frames} frames for ${t.duration} s`);
  }
});

test('the stations take turns: the new stations never play two of their own back to back', () => {
  /* A station's queue is its own tracks, then every other track in file order, so a block of new tracks at the end
   * would play back to back. The shipped rows keep their order and the new rows sit between them. */
  for (let i = 0; i < TRACKS.length; i++) {
    const t = TRACKS[i];
    if (!['goon', 'censored'].includes(t.station)) continue;
    assert.notEqual(TRACKS[i - 1]?.station, t.station, t.id);
    assert.notEqual(TRACKS[i + 1]?.station, t.station, t.id);
  }
  assert.notEqual(TRACKS.at(-1).station, 'goon', 'not all at the end');
});

test('every src exists in the staging folder', { skip: !existsSync(STAGE) && `no staging folder at ${STAGE}` }, () => {
  for (const t of TRACKS) assert.ok(existsSync(`${STAGE}/${t.src.replace(/^audio\//, '')}`), t.src);
});

/* lane X (Christmas, 2026-12-16): the twelve songs the CCP radio plays in winter, two a station, none for Goon or Censored. */
const PLAYER = (() => { const sb = { globalThis: {} }; sb.globalThis = sb; vm.runInNewContext(player, sb); return sb.FuzzFM; })();
const XMAS = TRACKS.filter((t) => t.season);

test('Christmas: twelve rows, two for each of six stations, all marked season christmas', () => {
  assert.equal(XMAS.length, 12);
  for (const t of XMAS) assert.equal(t.season, 'christmas', t.id);
  for (const s of ['bimbo', 'sissy', 'drone', 'trance', 'chastity', 'infection']) assert.equal(XMAS.filter((t) => t.station === s).length, 2, s);
  assert.equal(XMAS.filter((t) => ['goon', 'censored'].includes(t.station)).length, 0);
  assert.equal(TRACKS.filter((t) => !t.season).length, 38, 'the shipped 38 are untouched');
});

test('Christmas: off season no queue holds a seasonal row, and the queue is the old one', () => {
  for (const skin of SKINS) {
    const q = [...PLAYER.queueFor(skin, TRACKS, null)];
    assert.equal(q.filter((t) => t.season).length, 0, skin);
    const home = HOME[skin] || skin;
    const plain = TRACKS.filter((t) => !t.season);
    assert.deepEqual(q.map((t) => t.id), [...plain.filter((t) => t.station === home), ...plain.filter((t) => t.station !== home)].map((t) => t.id), skin);
  }
});

test('Christmas: in season a station opens on its own first track, the first seasonal song follows it, the second sits in the middle of its own set, never in another set', () => {
  for (const skin of SKINS) {
    const q = [...PLAYER.queueFor(skin, TRACKS, 'christmas')];
    const gifts = q.filter((t) => t.season);
    const home = HOME[skin] || skin;
    if (HOME[skin] || skin === 'goon') { assert.equal(gifts.length, 0, `${skin} gets none`); continue; }
    assert.equal(gifts.length, 2, skin);
    for (const g of gifts) assert.equal(g.station, home, skin);
    const plainQ = [...PLAYER.queueFor(skin, TRACKS, null)];
    assert.equal(q[0].season, undefined, `${skin} opens on a song that ships`);
    assert.equal(q[0].id, plainQ[0].id, `${skin} opens on the same track as off season`);
    assert.equal(q[1], gifts[0], `${skin}: the first seasonal song comes second`);
    assert.deepEqual(q.filter((t) => !t.season).map((t) => t.id), plainQ.map((t) => t.id), `${skin}: the rest of the order is unchanged`);
    assert.equal(q.slice(0, q.indexOf(gifts[1])).filter((t) => !t.season).length, Math.ceil((plainQ.filter((t) => t.station === home).length) / 2), `${skin}: the second follows half the own set, as before`);
    const own = q.filter((t) => t.station === home).length;
    const second = q.indexOf(gifts[1]);
    assert.ok(second > 1 && second < own - 1, `${skin}: the second sits inside its own set (${second} of ${own})`);
    assert.equal(q.slice(own).filter((t) => t.station === home).length, 0, `${skin}: its set is one block`);
    assert.equal(q.length, TRACKS.length - XMAS.length + 2, skin);
  }
});

test('Christmas: the radio asks the season switch once and fetches the seasonal envelopes only in season', () => {
  const src = readFileSync(here('../ui/unlocks/lofi-player.js'), 'utf8');
  assert.match(src, /import \{ isChristmas \} from '..\/..\/sim\/season.js'/);
  assert.match(src, /\.\.\.\(season \? \['christmas-waves\.js'\] : \[\]\)/);
  assert.match(src, /niche: ctx\.pick\('f5'\),\r?\n\s+season,/);
});
