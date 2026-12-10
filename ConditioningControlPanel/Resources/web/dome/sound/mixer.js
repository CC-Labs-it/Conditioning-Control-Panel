/* ============================================================================
 * dome/sound/mixer.js - the one mixer of the FYP dome (headset page, lane C).
 *
 * One AudioContext (handed in), five buses and a master:
 *
 *   lofi      stereo, never placed            -> master
 *   speech    the whisper; the sound module places this bus at the ear
 *   binaural  raw stereo, never through a panner -> master
 *   clip      the focused tile's own sound; placed at the tile
 *   fx        unplaced one-shots; a placed one-shot carries fxGain() in its
 *             own gain, because each one needs a panner of its own
 *   master    -> a gentle limiter (the Graded Intake limiter numbers) -> out
 *
 * The three LAYERS (lofi, speech, binaural) each have a level and on/off and
 * can play together. Every level change is eased over at least MIX.easeS
 * (300 ms, the headset's floor for any change); the binaural layer eases over
 * MIX.binauralFadeS (2 s). The clip ducks the layers: 'duck' takes them down
 * by MIX.duckDb (12 dB) over MIX.duckEaseS (400 ms) and back up the same way,
 * 'solo' takes them to silence over the same ease, 'none' leaves them. On
 * surface() every bus fades to silence over MIX.surfaceS (3 s).
 *
 * Layers, their levels and the small per-layer picks (track, voice, preset)
 * are saved per device in localStorage under SAVE_KEY. Pure maths is exported
 * for the node tests; nothing here imports three.js or the DOM.
 *
 * Wave 3: the clip bus is the menu's Clip sound (on / off) and Clip volume
 * (its level, 35 percent at the start), saved like the layers. A save written
 * before wave 3 (no `v`, or v 1) carries a clip level nobody chose (0.8, the
 * old default, with no control to change it), so its clip entry is not read
 * back and the new defaults stand; the layers' entries are kept as saved.
 * ==========================================================================*/

export const MIX = Object.freeze({
  easeS: 0.3,            // the floor for every level change
  duckDb: -12,           // the clip duck
  duckEaseS: 0.4,
  surfaceS: 3,           // every bus out on 'surface'
  binauralFadeS: 2,      // the binaural layer fades in and out over 2 s
  limiter: Object.freeze({ threshold: -6, knee: 6, ratio: 12, attack: 0.003, release: 0.25 }),   // intake/render/audio.js
  awayEaseS: 1,          // wave 8: the whole mix under a Quest window, eased over 1 s each way
});

export const LAYERS = Object.freeze(['lofi', 'speech', 'binaural']);
export const BUSES = Object.freeze(['lofi', 'speech', 'binaural', 'clip', 'fx']);
export const SAVE_KEY = 'dome.sound.v1';
export const SAVE_VERSION = 2;       // wave 3: the clip entry is the user's own from this version on

// Start values. lofi takes the DtRH music level (engine/audioLevels.js 0.5), speech its voice level (0.85),
// fx its fx level (0.48). The binaural bed starts OFF: generated beds are off by default (owner, 2026-12-01).
export const DEFAULTS = Object.freeze({
  lofi: Object.freeze({ on: true, level: 0.5 }),
  speech: Object.freeze({ on: true, level: 0.85 }),
  binaural: Object.freeze({ on: false, level: 0.5 }),
  clip: Object.freeze({ on: true, level: 0.35 }),   // wave 3: under the mix at about 35 percent (owner, 2026-12-06)
  fx: Object.freeze({ on: true, level: 0.48 }),
});

export const dbToGain = (db) => Math.pow(10, db / 20);

/** Wave 8: how far the whole mix goes while a Quest window has focus, per the `window` option. */
export const AWAY_CHOICES = Object.freeze(['dip', 'keep', 'mute']);
export const AWAY_DEFAULT = 'dip';
export const AWAY_DIP_DB = -12;
export function awayFactor(mode, away) {
  if (!away) return 1;
  if (mode === 'keep') return 1;
  if (mode === 'mute') return 0;
  return dbToGain(AWAY_DIP_DB);
}
const clamp01 = (v) => { const n = Number(v); return n > 0 ? (n < 1 ? n : 1) : 0; };

/** How far the clip state takes a layer: 'duck' -12 dB, 'solo' silence, anything else full. */
export function duckFactor(duck) {
  if (duck === 'duck') return dbToGain(MIX.duckDb);
  if (duck === 'solo') return 0;
  return 1;
}

/** The gain a bus should sit at. Layers follow the duck; clip and fx never duck. */
export function busTarget(name, entry, { duck = 'none', surfacing = false } = {}) {
  if (surfacing || !entry || !entry.on) return 0;
  const lv = clamp01(entry.level);
  return LAYERS.includes(name) ? lv * duckFactor(duck) : lv;
}

/** The ease a change of this bus takes: never under MIX.easeS. */
export function easeFor(name, why) {
  if (why === 'surface') return MIX.surfaceS;
  if (name === 'binaural' && why !== 'duck') return MIX.binauralFadeS;
  if (why === 'duck') return Math.max(MIX.easeS, MIX.duckEaseS);
  return MIX.easeS;
}

function readSaved(storage) {
  try {
    const raw = storage && storage.getItem(SAVE_KEY);
    const o = raw ? JSON.parse(raw) : null;
    return o && typeof o === 'object' ? o : {};
  } catch (e) { return {}; }
}

/** Merge a saved object over the defaults, keeping only known keys with sane values. */
export function loadState(storage) {
  const saved = readSaved(storage);
  const current = Number(saved.v) >= SAVE_VERSION;
  const st = {};
  for (const name of BUSES) {
    const d = DEFAULTS[name];
    const s = saved[name] && typeof saved[name] === 'object' && (current || name !== 'clip') ? saved[name] : {};
    st[name] = {
      on: typeof s.on === 'boolean' ? s.on : d.on,
      level: Number.isFinite(Number(s.level)) && s.level !== null ? clamp01(s.level) : d.level,
      pick: s.pick == null ? null : String(s.pick).slice(0, 80),
    };
  }
  return st;
}

/** Ease an AudioParam from where it is now to `to` over `sec`, never allocating a node. */
export function easeParam(ctx, param, to, sec) {
  if (!param) return;
  const t = (ctx && ctx.currentTime) || 0;
  const s = Math.max(MIX.easeS, Number(sec) || 0);
  try {
    if (typeof param.cancelScheduledValues === 'function') param.cancelScheduledValues(t);
    if (typeof param.setValueAtTime === 'function') param.setValueAtTime(param.value, t);
    if (typeof param.linearRampToValueAtTime === 'function') { param.linearRampToValueAtTime(to, t + s); return; }
  } catch (e) { /* fall through */ }
  try { param.value = to; } catch (e) { /* ignore */ }
}

/**
 * createMixer({ ctx, out?, storage? }) -> { ctx, master, bus(name), state, setLevel, setOn, toggle, isOn,
 *   levelOf, gainOf, setDuck, duck, surface, pick(name, value?), save(), stats(), dispose() }
 * out defaults to ctx.destination. storage defaults to localStorage when there is one.
 */
export function createMixer({ ctx, out = null, storage = (typeof localStorage !== 'undefined' ? localStorage : null) } = {}) {
  if (!ctx) throw new Error('mixer: no AudioContext');
  const state = loadState(storage);
  let duck = 'none';
  let surfacing = false;
  let away = 1;   // wave 8: the master's factor while a Quest window has focus
  const counts = { eases: 0, saves: 0, aways: 0 };

  const master = ctx.createGain();
  master.gain.value = 1;
  let limiter = null;
  try {
    limiter = ctx.createDynamicsCompressor();
    const L = MIX.limiter;
    limiter.threshold.value = L.threshold; limiter.knee.value = L.knee; limiter.ratio.value = L.ratio;
    limiter.attack.value = L.attack; limiter.release.value = L.release;
    master.connect(limiter);
    limiter.connect(out || ctx.destination);
  } catch (e) {
    limiter = null;
    master.connect(out || ctx.destination);
  }

  const buses = {};
  for (const name of BUSES) {
    const g = ctx.createGain();
    g.gain.value = 0;              // every bus comes up from silence on mount
    g.connect(master);
    buses[name] = g;
  }

  function apply(name, why) {
    const target = busTarget(name, state[name], { duck, surfacing });
    easeParam(ctx, buses[name].gain, target, easeFor(name, why));
    counts.eases++;
  }
  function applyAll(why) { for (const name of BUSES) apply(name, why); }

  function save() {
    if (!storage) return;
    try {
      const o = { v: SAVE_VERSION };
      for (const name of BUSES) o[name] = { on: state[name].on, level: state[name].level, pick: state[name].pick };
      storage.setItem(SAVE_KEY, JSON.stringify(o));
      counts.saves++;
    } catch (e) { /* private mode: the session keeps it */ }
  }

  const known = (name) => BUSES.includes(name);

  applyAll('mount');

  return {
    ctx, master, limiter,
    bus: (name) => buses[name] || null,
    get state() { return state; },
    get duckState() { return duck; },
    get surfacing() { return surfacing; },
    setLevel(name, v) {
      if (!known(name)) return null;
      state[name].level = clamp01(v);
      save(); apply(name, 'level');
      return state[name].level;
    },
    setOn(name, on) {
      if (!known(name)) return null;
      state[name].on = !!on;
      save(); apply(name, 'on');
      return state[name].on;
    },
    toggle(name) { return known(name) ? this.setOn(name, !state[name].on) : null; },
    isOn: (name) => !!(state[name] && state[name].on),
    levelOf: (name) => (state[name] ? state[name].level : 0),
    /** The gain this bus is easing toward now (a placed one-shot multiplies its own gain by it). */
    gainOf: (name) => busTarget(name, state[name], { duck, surfacing }),
    /** 'none' | 'duck' | 'solo': what the focused clip does to the layers. */
    setDuck(next) {
      const d = next === 'duck' || next === 'solo' ? next : 'none';
      if (d === duck) return duck;
      duck = d;
      for (const name of LAYERS) apply(name, 'duck');
      return duck;
    },
    /** A per-layer pick saved with the layer (the track id, the voice, the preset). */
    pick(name, value) {
      if (!known(name)) return null;
      if (value !== undefined) { state[name].pick = value == null ? null : String(value).slice(0, 80); save(); }
      return state[name].pick;
    },
    /** Wave 8: the whole mix to this factor (1 = full), eased over MIX.awayEaseS. */
    setAway(factor) {
      const f = clamp01(factor);
      if (f === away) return away;
      away = f; counts.aways++;
      easeParam(ctx, master.gain, away, MIX.awayEaseS);
      return away;
    },
    get away() { return away; },
    surface() {
      if (surfacing) return;
      surfacing = true;
      applyAll('surface');
    },
    save,
    stats: () => ({ duck, surfacing, away, aways: counts.aways, eases: counts.eases, saves: counts.saves,
      buses: Object.fromEntries(BUSES.map((n) => [n, { on: state[n].on, level: state[n].level, target: busTarget(n, state[n], { duck, surfacing }), pick: state[n].pick }])) }),
    dispose() {
      for (const name of BUSES) { try { buses[name].disconnect(); } catch (e) { /* ignore */ } }
      try { master.disconnect(); } catch (e) { /* ignore */ }
      if (limiter) { try { limiter.disconnect(); } catch (e) { /* ignore */ } }
    },
  };
}
