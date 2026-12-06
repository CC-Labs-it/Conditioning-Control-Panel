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
const player = readFileSync(here('../assets/lofi/player.js'), 'utf8');
const SKINS = JSON.parse(player.match(/const skinIds = (\[[^\]]*\]);/)[1]);
const HOME = Function(`return (${player.match(/const homeSets = (\{[^}]*\});/)[1]});`)();
/* The staging folder the hosts copy the radio from (outside git; only on the machine that built it). */
const STAGE = process.env.TC_LOFI_ROOT || 'C:/Projects/hypno-audio-craft/lofi/expansion-1/ship/audio';

const count = (station) => TRACKS.filter((t) => t.station === station).length;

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
  assert.deepEqual([...ids].sort(), Object.keys(WAVES.tracks).sort());
  assert.equal(WAVES.rate, 30);
  for (const t of TRACKS) {
    assert.match(t.id, /^[a-z0-9]+(-[a-z0-9]+)*$/, t.id);
    assert.equal(t.src, `audio/${t.id}.mp3`, t.id);
    assert.equal(t.peaks.length, 160, t.id);
    const frames = Buffer.from(WAVES.tracks[t.id], 'base64').length;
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
