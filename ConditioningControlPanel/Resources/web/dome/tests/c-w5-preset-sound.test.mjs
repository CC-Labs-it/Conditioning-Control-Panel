import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { createLofi, parseTracks, stationRing, nextInRing, urlsFor } from '../sound/lofi.js';
import { speechVoiceFor, shouldApplySound } from '../sound/index.js';
import { voiceList } from '../sound/speech.js';
import { presetOf, PRESET_IDS } from '../presets/table.js';
import { createDome } from '../core/state.js';
import { createMenuState, ROWS } from '../menu/state.js';
import { menuLook, mixPalette } from '../menu/index.js';
import { paletteFor, rgbOf } from '../core/palette.js';
import { fakeCtx } from './c-fakes.mjs';

/* Wave 5, lane P: sound by preset (the lo-fi station, the speech voice, when a pick applies them and when a hand
 * choice stands), the menu's Niche row and the menu's colours by palette role. Nothing here is heard: the numbers
 * and the wiring only. */

const here = path.dirname(fileURLToPath(import.meta.url));
const TRACKS = parseTracks(fs.readFileSync(path.join(here, '..', '..', 'fuzz', 'assets', 'lofi', 'tracks.js'), 'utf8'));

test('every preset\'s station has tracks in tracks.js; the ring keeps list order and falls back to every track', () => {
  for (const id of PRESET_IDS) {
    const st = presetOf(id).station;
    const ring = stationRing(TRACKS, st);
    assert.ok(ring.length >= 3 && ring.length < TRACKS.length, `${id} (${st}) has its own ring of ${ring.length}`);
    assert.ok(ring.every((i) => TRACKS[i].station === st));
  }
  assert.equal(stationRing(TRACKS, null).length, TRACKS.length);
  assert.equal(stationRing(TRACKS, 'no-such-station').length, TRACKS.length);
  assert.equal(nextInRing([2, 5, 9], 5, 1), 9);
  assert.equal(nextInRing([2, 5, 9], 9, 1), 2);
  assert.equal(nextInRing([2, 5, 9], 2, -1), 9);
  assert.equal(nextInRing([2, 5, 9], 6, 1), 9, 'from outside the ring: the next one after it');
  assert.equal(nextInRing([2, 5, 9], 10, 1), 2);
  assert.deepEqual(urlsFor({ id: 'h', src: 'x/h.mp3', url: '/app/lofi/h.mp3' }), ['/app/lofi/h.mp3'], 'a host track plays its own url');
});

function makeEls() {
  const els = [];
  const makeAudio = () => {
    const ls = {};
    const el = { ls, paused: true, src: '', currentTime: 0, duration: NaN, addEventListener: (t, f) => { ls[t] = f; },
      play() { this.paused = false; return Promise.resolve(); }, pause() { this.paused = true; }, removeAttribute() {}, load() {} };
    els.push(el);
    return el;
  };
  return { els, makeAudio };
}

test('the lo-fi layer plays inside the station, a hand step leaves it until the next setStation', () => {
  const ctx = fakeCtx();
  const { els, makeAudio } = makeEls();
  const tracks = [
    { id: 'a1', src: 'audio/a1.mp3', station: 'drone' }, { id: 'b1', src: 'audio/b1.mp3', station: 'goon' },
    { id: 'a2', src: 'audio/a2.mp3', station: 'drone' }, { id: 'b2', src: 'audio/b2.mp3', station: 'goon' },
    { id: 'a3', src: 'audio/a3.mp3', station: 'drone' },
  ];
  const lofi = createLofi({ ctx, bus: ctx.createGain(), tracks, station: 'drone', makeAudio, rand: () => 0 });
  lofi.setOn(true);
  assert.equal(lofi.current().id, 'a1');
  // the end of a track rolls on inside the station
  const roll = () => { const el = els.find((e) => e.src.endsWith(lofi.current().id + '.mp3') && !e.paused); el.duration = 100; el.currentTime = 99; lofi.tick(0.1); };
  roll(); assert.equal(lofi.current().id, 'a2');
  roll(); assert.equal(lofi.current().id, 'a3');
  roll(); assert.equal(lofi.current().id, 'a1');
  // a pick of another station crossfades to one of its tracks
  ctx.currentTime = 50;
  lofi.setStation('goon');
  assert.equal(lofi.station, 'goon');
  assert.ok(['b1', 'b2'].includes(lofi.current().id));
  // the hand steps through the whole list and the choice stands: the end rolls on through the whole list
  lofi.step(1);
  assert.equal(lofi.byHand, true);
  const handAt = lofi.current().id;
  roll();
  assert.equal(lofi.current().id, tracks[(tracks.findIndex((t) => t.id === handAt) + 1) % tracks.length].id);
  // the next pick takes it back to its station
  lofi.setStation('drone');
  assert.equal(lofi.byHand, false);
  assert.equal(tracks[lofi.index].station, 'drone');
  // the same station again with a track already on it: nothing restarts
  const started = lofi.stats().started;
  lofi.setStation('drone');
  assert.equal(lofi.stats().started, started);
  // a saved track off the station: the hand chose it last time, so it starts in hand mode
  const again = createLofi({ ctx, bus: ctx.createGain(), tracks, station: 'drone', startId: 'b2', makeAudio, rand: () => 0 });
  assert.equal(again.current().id, 'b2');
  assert.equal(again.byHand, true);
  // the host's own list replaces tracks.js
  lofi.setTracks([{ id: 'h1', url: '/app/h1.mp3', station: 'trance' }, { id: 'h2', url: '/app/h2.mp3', station: 'trance' }], 'trance');
  assert.ok(lofi.current().id.startsWith('h'));
  assert.equal(els.find((e) => !e.paused && e.src.startsWith('/app/')) != null, true);
  lofi.dispose(); again.dispose();
});

test('the voice: sissy is sissy, circe speaks the shared sissy backbone while her set is held back, null keeps the layer off', () => {
  const voices = voiceList();
  assert.equal(speechVoiceFor('sissy', voices), 'sissy');
  assert.equal(speechVoiceFor('circe', voices), voices.some((v) => v.key === 'circe') ? 'circe' : 'sissy');
  assert.equal(speechVoiceFor(null, voices), null);
  assert.equal(speechVoiceFor('circe', [{ key: 'cheshire' }]), 'cheshire', 'only the Cheshire left: still a voice');
});

test('when the preset\'s sound applies: every pick, and at start only when this device last applied another preset', () => {
  assert.equal(shouldApplySound({ first: false, pick: true, by: 'card' }, 'drone', 'drone'), true, 'a pick of the same preset resets the hand');
  assert.equal(shouldApplySound({ first: true, pick: false }, 'drone', 'drone'), false, 'a reload keeps the hand\'s choices');
  assert.equal(shouldApplySound({ first: true, pick: false }, 'drone', 'trance'), true);
  assert.equal(shouldApplySound({ first: true, pick: false }, 'drone', null), true, 'a first run takes the preset\'s sound');
  assert.equal(shouldApplySound({ first: false, pick: false, by: 'words' }, 'drone', 'trance'), false, 'a words change is not a pick');
  assert.equal(shouldApplySound(undefined, 'drone', null), false);
});

test('the Niche row: left and right step the presets, the trigger closes the menu and opens the card, closing commits', () => {
  const dome = createDome();
  const calls = [];
  let pending = null;
  const presets = {
    preset: { id: 'trance', name: 'trance' },
    get pending() { return pending; },
    list: () => PRESET_IDS.map((id) => ({ id, name: presetOf(id).name })),
    step: (d) => { calls.push(['step', d]); pending = d > 0 ? 'bimbo' : 'censored'; },
    commit: () => { calls.push(['commit']); pending = null; },
    openCard: (why) => { calls.push(['card', why]); return true; },
  };
  const m = createMenuState({ dome, presets: () => presets });
  m.onButton({ hand: 'right', name: 'a', pressed: true });
  assert.equal(ROWS[m.row].id, 'niche', 'the menu opens on the Niche row');
  assert.equal(m.view()[0].value, 'trance');
  m.onStick({ hand: 'right', dir: 'right' });
  assert.deepEqual(calls, [['step', 1]]);
  assert.equal(m.view()[0].value, 'bimbo', 'the stepped-to name shows at once');
  m.onButton({ hand: 'right', name: 'a', pressed: true });   // closing picks it
  assert.deepEqual(calls.at(-1), ['commit']);
  m.onButton({ hand: 'left', name: 'a', pressed: true });
  m.trigger(0);
  assert.equal(m.open, false, 'the card stands alone');
  assert.deepEqual(calls.at(-1), ['card', 'menu']);
  const bare = createMenuState({ dome: createDome() });
  bare.onButton({ hand: 'left', name: 'a', pressed: true });
  assert.equal(bare.view()[0].value, 'not here');
  assert.equal(bare.change(1), false);
});

test('the menu\'s colours come from the palette: trance sits on the kit\'s look, drone has no pink left', () => {
  const t = menuLook(paletteFor('trance'));
  assert.equal(t.pickRing, '#ff69b4', 'the kit\'s pink ring');
  assert.equal(t.bar, '#ff69b4');
  const [r, g, b] = t.bg.match(/\d+/g).map(Number);
  assert.ok(Math.abs(r - 9) <= 3 && Math.abs(g - 4) <= 3 && Math.abs(b - 15) <= 5, `the card near the kit's rgba(9, 4, 15): ${t.bg}`);
  const d = menuLook(paletteFor('drone'));
  const pinkish = (s) => { const m = s.match(/#([0-9a-f]{6})|rgba?\(([^)]+)\)/i); if (!m) return false;
    const [R, G, B] = m[1] ? rgbOf('#' + m[1]) : m[2].split(',').slice(0, 3).map(Number); return R > G + 30 && B > G; };
  for (const [k, v] of Object.entries(d)) assert.ok(!pinkish(v), `drone ${k} = ${v} is not pink`);
  const half = mixPalette(paletteFor('trance'), paletteFor('drone'), 0.5);
  assert.equal(half.accent, '#9ea39c');
  assert.deepEqual(mixPalette(paletteFor('trance'), paletteFor('drone'), 1), { ...paletteFor('drone') });
});
