/* ============================================================================
 * dome/sound/index.js - the sound of the FYP dome (lane C). Lane A's
 * dome/main.js mounts it with the shared contract:
 *
 *   mount({ THREE, renderer, scene, world, xr, dome, media }) -> { dispose() }
 *
 * One AudioContext, resumed on the Enter press (a capture listener on the
 * page's #enter-vr button) and again on the session's start and on any
 * controller button, in case the browser held it. The mixer (mixer.js), the
 * DtRH head-following listener and its 8 panners (dtrh/engine/xr/audio/
 * space.js, imported where it sits), and the layers and effects:
 *
 *   family     what                                               where it sits
 *   lofi       38 T&C lo-fi tracks, 2 s crossfades (lofi.js)      unplaced stereo
 *   speech     DtRH drift voices and the Cheshire (speech.js)     near one ear, wandering to the other
 *   binaural   two sines, 4 / 6 / 10 Hz presets (binaural.js)     raw stereo, never a panner
 *   clipsound  the focused video's own sound (clip.js)            one panner at the tile
 *   placed     pops at the bubble, swap and page cues             a panner each
 *   beat       dome 'beat' from currentTime, 84 to 60 a minute    no sound
 *   space      ?off=space puts every placed voice back to flat stereo
 *
 * Options (dtrh/engine/xr/switches.js, cycled with the stick-press picker):
 * `clip` under | duck | solo | off (under, the default from wave 3, keeps the
 * layers where they are and fades the watched clip in beneath them; the menu's
 * Clip sound row switches it on and off and Clip volume sets its level, both
 * saved with the layers), `hrtf` on | pan (the panning model, HRTF cost on
 * the Quest being unverified), `swapcue` and `pagecue` (off first, then the
 * candidate recordings; nothing is picked blind), and `snap` finger | ripple |
 * off (wave 2, lane B: the snap on each subliminal, see effects.js).
 *
 * Wave 5, sound by preset: the lo-fi layer plays the preset's station (the
 * tracks.js tag; lofi.js keeps the ring) and the speech layer takes the
 * preset's voice (null keeps the layer off; 'circe' speaks the shared sissy
 * backbone here, since Circe's own lines are all biome lines and her set is
 * still held back by the persona gate). They are applied on every pick and once
 * at start when the preset differs from the one last applied on this device
 * (SOUND_PRESET_KEY), so a hand choice in the menu (a track, a voice, a layer
 * on or off) stands until the next pick, across reloads too. A host that hands
 * its own track list (core/input.js audio.tracks) replaces tracks.js.
 *
 * The menu reaches the layers through dome/sound/controls.js. On 'surface'
 * every bus fades out over 3 s. Everything is freed in dispose() and when the
 * session ends. Nothing in the frame loop allocates. window.__domeSound gives
 * the bench and the probe the numbers.
 * ==========================================================================*/

import { familyOff, option, onOption, optionValue, setOption } from '../../dtrh/engine/xr/switches.js';
import { createSpace } from '../../dtrh/engine/xr/audio/space.js';
import { createMixer, LAYERS, AWAY_CHOICES, AWAY_DEFAULT, awayFactor } from './mixer.js';
import { createLofi, parseTracks, LOFI } from './lofi.js';
import { createSpeech } from './speech.js';
import { createBinaural, BINAURAL } from './binaural.js';
import { createClip, CLIP_MODES, CLIP_DEFAULT, CLIP_TABLE, modeOf, stepMode, stepLevel, percentOf, hasAudio } from './clip.js';
import { createEffects, createBeat, SWAP_CHOICES, PAGE_CHOICES, SNAP_CHOICES, SNAP_DEFAULT } from './effects.js';
import { setControls } from './controls.js';
import { ROOM } from '../core/state.js';
import { getPresets } from '../presets/index.js';
import { domeHost } from '../core/webhost.js';

export const FAMILIES = Object.freeze(['lofi', 'speech', 'binaural', 'clipsound', 'placed', 'beat', 'space']);
export const SOUND_PRESET_KEY = 'dome.sound.preset.v1';

/** The speech voice a preset's voice asks for, among the voices this device has: 'circe' falls to the first
 *  (the sissy backbone she shares here), null stays null (the layer stays off). */
export function speechVoiceFor(voice, voices) {
  if (voice == null) return null;
  const keys = (voices || []).map((v) => v.key);
  if (keys.includes(voice)) return voice;
  return keys.find((k) => k !== 'cheshire') || keys[0] || null;
}

/** Whether the preset's sound is applied now: on every pick, and at start only when this device last applied
 *  another preset (or none). */
export function shouldApplySound(meta, presetId, lastApplied) {
  if (!meta) return false;
  if (meta.pick) return true;
  return !!meta.first && lastApplied !== presetId;
}
export const OPTIONS = Object.freeze({ clip: CLIP_MODES, hrtf: ['on', 'pan'], swapcue: SWAP_CHOICES, pagecue: PAGE_CHOICES, snap: SNAP_CHOICES });

async function loadTracks() {
  // ship wave: a host's own lo-fi list (the site's radio bucket) in place of tracks.js (core/webhost.js lofiTracks)
  const hosted = await domeHost().lofiTracks();
  if (hosted) return hosted;
  try {
    const r = await fetch(LOFI.tracksUrl);
    return r.ok ? parseTracks(await r.text()) : [];
  } catch (e) { return []; }
}

export async function mount({ THREE, world, xr, dome } = {}) {
  const AC = typeof window !== 'undefined' ? (window.AudioContext || window.webkitAudioContext) : null;
  if (!AC || !xr || !dome || !THREE) return { dispose() {}, off: true };
  const off = Object.fromEntries(FAMILIES.map((f) => [f, familyOff(f)]));
  const clipMode = option('clip', OPTIONS.clip, CLIP_DEFAULT);
  const hrtf = option('hrtf', OPTIONS.hrtf, 'on');
  option('swapcue', OPTIONS.swapcue, 'off');
  option('pagecue', OPTIONS.pagecue, 'off');
  option('snap', OPTIONS.snap, SNAP_DEFAULT);   // wave 2 (lane B): the subliminal's snap
  option('window', AWAY_CHOICES, AWAY_DEFAULT, { label: 'sound under a window' });   // wave 8: dip, keep or mute the dome under a Quest window

  const ctx = new AC({ latencyHint: 'playback' });   // preview bug 44: the larger buffer, so passthrough never chops the mix
  const mixer = createMixer({ ctx });
  // wave 8: while a Quest window has focus (core/host.js 'away') the whole mix dips, keeps or mutes, per `window`
  let awayNow = false;
  const applyAway = () => mixer.setAway(awayFactor(optionValue('window'), awayNow));
  const space = off.space ? null : createSpace({ ctx, out: mixer.master, xr, model: hrtf });
  if (space) space.mount();
  const offs = [];
  let disposed = false;

  // ---- resume the context on the Enter press (and again whenever the user acts) ----
  const resume = () => { if (ctx.state !== 'running' && ctx.state !== 'closed') { try { ctx.resume(); } catch (e) { /* ignore */ } } };
  const onPress = (e) => { const t = e && e.target; if (t && t.id === 'enter-vr') resume(); };
  if (typeof document !== 'undefined') {
    document.addEventListener('pointerdown', onPress, true);
    document.addEventListener('click', onPress, true);
  }
  offs.push(() => { if (typeof document !== 'undefined') { document.removeEventListener('pointerdown', onPress, true); document.removeEventListener('click', onPress, true); } });
  offs.push(xr.on('start', resume));
  offs.push(dome.on('away', (c) => { awayNow = !!(c && c.away); applyAway(); }));
  offs.push(onOption('window', applyAway));
  offs.push(dome.on('button', resume));
  if (xr.presenting) resume();

  // ---- wave 5: the preset's sound (station, voice), applied as the top comment says ----
  const store = typeof localStorage !== 'undefined' ? localStorage : null;
  const readApplied = () => { try { return store ? store.getItem(SOUND_PRESET_KEY) : null; } catch (e) { return null; } };
  const preset0 = dome.preset || null;
  const fresh = !!preset0 && readApplied() !== preset0.id;
  const hostTracks = () => { const p = getPresets(dome); const t = p && p.input && p.input.audio ? p.input.audio.tracks : null; return Array.isArray(t) && t.length ? t : null; };
  let tracksFrom = hostTracks();

  // ---- lo-fi ----
  const tracks = off.lofi ? [] : (tracksFrom || await loadTracks());
  const lofi = tracks.length ? createLofi({ ctx, bus: mixer.bus('lofi'), tracks, station: preset0 ? preset0.station : null,
    startId: fresh ? null : mixer.pick('lofi'), onTrack: (t) => mixer.pick('lofi', t.id) }) : null;

  // ---- speech, placed by the ear ----
  const pose = space ? space.pose : { x: 0, y: 0, z: 0, fx: 0, fy: 0, fz: -1, rx: 1, ry: 0, rz: 0 };
  const speech = off.speech ? null : createSpeech({ ctx, bus: mixer.bus('speech'), pose, getDepth: () => dome.depth,
    voice: fresh && preset0 && preset0.voice ? preset0.voice : mixer.pick('speech') });
  let speechVoice = null;
  if (speech && space) {
    mixer.bus('speech').disconnect(mixer.master);
    speechVoice = space.place(mixer.bus('speech'), speech.where, { keep: true, level: 100, kind: 'speech' });
  }

  // ---- binaural, raw stereo ----
  const binaural = off.binaural ? null : createBinaural({ ctx, bus: mixer.bus('binaural'), preset: mixer.pick('binaural') || BINAURAL.fallback });

  // ---- the focused clip, placed at the tile (direction only: its level is the clip bus) ----
  let clip = null, clipVoice = null, clipAnchor = null;
  if (!off.clipsound) {
    clipAnchor = new THREE.Object3D();
    clipAnchor.name = 'dome-clip-anchor';
    clipAnchor.position.set(0, ROOM.centreY, -ROOM.heroDistance);
    world.add(clipAnchor);
    clipAnchor.updateMatrixWorld(true);
    clip = createClip({ ctx, bus: mixer.bus('clip'), mixer, anchor: clipAnchor, getMode: () => optionValue('clip') || clipMode,
      getOn: () => mixer.isOn('clip') });
    if (space) {
      mixer.bus('clip').disconnect(mixer.master);
      clipVoice = space.place(mixer.bus('clip'), clipAnchor, { keep: true, rolloff: 0, level: 50, kind: 'clip' });
    }
    offs.push(dome.on('focus', (f) => { clip.onFocus(f); clip.frame(f); }));
    offs.push(onOption('clip', () => { clip.onFocus(dome.focus); clip.frame(dome.focus); }));
    if (dome.focus) { clip.onFocus(dome.focus); clip.frame(dome.focus); }
  }

  // ---- placed effects and the pulse ----
  const effects = off.placed ? null : createEffects({ ctx, THREE, world, space, mixer, getCue: (w) => optionValue(w + 'cue') || 'off',
    getSnap: () => optionValue('snap') || SNAP_DEFAULT });
  if (effects) {
    offs.push(dome.on('pop', (e) => { effects.pop(e); }));
    offs.push(dome.on('subliminal', (e) => { effects.snap(e); }));   // wave 2 (lane B): a quiet snap at the word
    const tileAt = { x: 0, y: ROOM.centreY, z: -ROOM.heroDistance };
    offs.push(dome.on('swap', () => {
      const f = dome.focus;
      if (f && f.dir) { const d = Number(f.distance) || ROOM.heroDistance; tileAt.x = f.dir.x * d; tileAt.y = ROOM.centreY + f.dir.y * d; tileAt.z = f.dir.z * d; }
      effects.cue('swap', tileAt);
    }));
    offs.push(dome.on('page', (e) => {
      const o = (e && e.origin) || { x: 0, y: 0, z: -1 };
      const l = Math.hypot(o.x, o.y, o.z) || 1, r = ROOM.shellRadius * 0.9;
      effects.cue('page', { x: (o.x / l) * r, y: ROOM.centreY + (o.y / l) * r, z: (o.z / l) * r });
    }));
  }
  const beat = off.beat ? null : createBeat({ ctx, dome });

  if (space) offs.push(onOption('hrtf', (v) => space.setModel(v)));

  // ---- layers on and off follow the mixer's saved state ----
  const layer = { lofi, speech, binaural };
  function syncLayer(name) {
    const m = layer[name];
    if (m) m.setOn(mixer.isOn(name) && !mixer.surfacing);
  }
  for (const n of LAYERS) syncLayer(n);

  // ---- wave 5: sound by preset ----
  const presetCounts = { applied: 0, heard: 0, trackLists: 0 };
  let appliedId = readApplied();
  let voiceAsked = preset0 ? preset0.voice : null;
  function applyPresetSound(p) {
    presetCounts.applied++;
    if (lofi) {
      if (p.station) { lofi.setStation(p.station); mixer.setOn('lofi', true); }
      else mixer.setOn('lofi', false);
      syncLayer('lofi');
    }
    if (speech) {
      voiceAsked = p.voice;
      const key = speechVoiceFor(p.voice, speech.voices);
      if (key) { mixer.pick('speech', speech.setVoice(key)); mixer.setOn('speech', true); }
      else mixer.setOn('speech', false);
      syncLayer('speech');
    }
    appliedId = p.id;
    try { if (store) store.setItem(SOUND_PRESET_KEY, p.id); } catch (e) { /* private mode */ }
  }
  offs.push(dome.on('preset', (p, meta) => {
    if (!p || disposed) return;
    presetCounts.heard++;
    const t = hostTracks();
    if (lofi && t && t !== tracksFrom) { tracksFrom = t; presetCounts.trackLists++; lofi.setTracks(t, p.station); }
    if (shouldApplySound(meta, p.id, appliedId)) applyPresetSound(p);
  }));

  // ---- the menu's controls ----
  let lastClipMode = CLIP_TABLE[modeOf(clipMode)].heard ? modeOf(clipMode) : CLIP_DEFAULT;
  const modeNow = () => modeOf(optionValue('clip') || clipMode);
  const clipAgain = () => { if (clip) { clip.onFocus(dome.focus); clip.frame(dome.focus); } };
  const labelOf = {
    lofi: () => (lofi && lofi.current() ? lofi.current().title : 'no tracks'),
    speech: () => (speech ? speech.voice.label : 'off'),
    binaural: () => (binaural ? binaural.preset.label : 'off'),
  };
  setControls(dome, {
    layer(name) {
      if (!LAYERS.includes(name) || !layer[name]) return null;
      return { on: mixer.isOn(name), level: mixer.levelOf(name), value: labelOf[name]() };
    },
    toggle(name) { if (!layer[name]) return; mixer.toggle(name); syncLayer(name); },
    step(name, dir) {
      if (name === 'lofi' && lofi) { lofi.step(dir); if (!mixer.isOn('lofi')) { mixer.setOn('lofi', true); syncLayer('lofi'); } }
      else if (name === 'speech' && speech) mixer.pick('speech', speech.stepVoice(dir));
      else if (name === 'binaural' && binaural) mixer.pick('binaural', binaural.step(dir).key);
    },
    /** Clip sound: the mode, whether it is heard (the toggle and the mode), its level and what is routed now. */
    clip() {
      if (!clip) return null;
      const mode = modeNow();
      const on = mixer.isOn('clip') && CLIP_TABLE[mode].heard;
      return { mode, label: CLIP_TABLE[mode].label, on, level: mixer.levelOf('clip'), percent: percentOf(mixer.levelOf('clip')),
        routed: clip.routed, audio: clip.routed ? hasAudio(clip.element) : null };
    },
    /** Left and right on the Clip sound row: under, duck, solo (off stays with the picker and the trigger). */
    stepClip(dir) {
      if (!clip) return;
      const next = stepMode(modeNow(), dir);
      lastClipMode = next;
      if (!mixer.isOn('clip')) mixer.setOn('clip', true);
      setOption('clip', next);
      clipAgain();
    },
    /** The trigger on Clip sound (and on Clip volume): on or off, saved with the layers. */
    toggleClip() {
      if (!clip) return;
      const mode = modeNow();
      if (!CLIP_TABLE[mode].heard) { mixer.setOn('clip', true); setOption('clip', lastClipMode || CLIP_DEFAULT); }
      else { lastClipMode = mode; mixer.setOn('clip', !mixer.isOn('clip')); }
      clipAgain();
    },
    /** Left and right on Clip volume: 5 percent a step, saved with the layers. */
    stepClipLevel(dir) {
      if (!clip) return;
      mixer.setLevel('clip', stepLevel(mixer.levelOf('clip'), dir));
    },
  });

  // ---- surfacing: every bus out over 3 s, then the players stop ----
  offs.push(dome.on('surface', () => {
    mixer.surface();
    setTimeout(() => { if (!disposed) for (const n of LAYERS) syncLayer(n); }, 3200);
  }));

  // ---- the frame ----
  offs.push(xr.on('frame', (dt) => {
    if (space) space.frame(dt);
    if (lofi) lofi.tick(dt);
    if (speech) speech.tick(dt);
    if (binaural) binaural.tick(dt);
    if (clip) clip.frame(dome.focus);
    if (beat) beat.tick();
  }));

  function dispose() {
    if (disposed) return;
    disposed = true;
    setControls(dome, null);
    for (const f of offs) { try { f(); } catch (e) { /* ignore */ } }
    offs.length = 0;
    for (const m of [lofi, speech, binaural, clip, effects]) { if (m) { try { m.dispose(); } catch (e) { /* ignore */ } } }
    if (speechVoice) speechVoice.drop();
    if (clipVoice) clipVoice.drop();
    if (clipAnchor && clipAnchor.parent) clipAnchor.parent.remove(clipAnchor);
    if (space) space.unmount();
    mixer.dispose();
    try { ctx.close(); } catch (e) { /* ignore */ }
    if (typeof window !== 'undefined' && window.__domeSound === api) window.__domeSound = null;
  }
  offs.push(xr.on('end', () => dispose()));

  const api = {
    ctx, mixer, space, lofi, speech, binaural, clip, effects, beat,
    stats: () => ({
      ctx: ctx.state, off: Object.keys(off).filter((k) => off[k]),
      options: { clip: optionValue('clip'), hrtf: optionValue('hrtf'), swapcue: optionValue('swapcue'), pagecue: optionValue('pagecue'), snap: optionValue('snap'), window: optionValue('window') },
      mixer: mixer.stats(), space: space ? space.stats() : null,
      lofi: lofi ? lofi.stats() : null, speech: speech ? speech.stats() : null, binaural: binaural ? binaural.stats() : null,
      clip: clip ? clip.stats() : null, effects: effects ? effects.stats() : null, beat: beat ? beat.stats() : null,
      preset: { applied: appliedId, voiceAsked, voiceGot: speech ? speech.voice.key : null, speechOn: mixer.isOn('speech'),
        station: lofi ? lofi.station : null, byHand: lofi ? lofi.byHand : null, hostTracks: !!tracksFrom, ...presetCounts },
    }),
    dispose,
  };
  if (typeof window !== 'undefined') window.__domeSound = api;
  return api;
}
