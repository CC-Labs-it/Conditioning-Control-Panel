/* ============================================================================
 * webhost/sfxRouter.js - the recorded stingers in web mode (VR wave 9, lane S).
 *
 * Inside the desktop app the page sends `sfx` { name, scale } and the C# host
 * plays Resources/sounds/chaos/<name>.mp3 through NAudio at
 * clamp(MasterVolume / 100 * scale) (Services/Chaos/ChaosSfx.Play, called
 * from DtrhHostService.OnPageMessage), except two cues that go through
 * fallback helpers with fixed levels (wave_clear 0.8, ripple_cast 0.6), and
 * nothing at all while the VN speaks (`vn-speaking`). The browser stand-in
 * (webhost/host.js) used to count those messages and drop them; this router
 * plays the same recorded files, served read-only by the kit server's
 * /__sfx/ mount (the installed app's sounds/chaos folder), through the page's
 * one AudioContext and master out (engine/audioBus.js), so the biome muffle
 * and the depth warmth apply to them as to every other in-page sound.
 *
 * RECORDED FILES ONLY. No synthetic speech and no generated tones: a name
 * with no file stays silent and is listed (SFX_SILENT, and any name the table
 * does not know is tried once as <name>.mp3, as ChaosSfx.Play would, then
 * counted silent). Every `bark` stays silent: in the app a bark goes to
 * BarkService, whose rule tables and the active mod's manifests pick a spoken
 * clip, and none of that lives in the browser, so barks are only counted.
 *
 * In the headset (game/xrSound.js) a stinger that lands right after a pop is
 * placed at that pop through the audioBus seam (tapSpatial); everything else
 * plays flat. Debug: window.__dtrhSfx.stats().
 * ==========================================================================*/

import { getAudioCtx, getMasterOut, tapSpatial } from '../engine/audioBus.js';
import { isMuted, isDucked } from '../shared/audioMute.js';

export const SFX_MOUNT = '/__sfx/';

/** Every name the game sends (game/, engine/, loomBoot.js, race/) that has a file in the app's sounds/chaos folder. */
export const SFX_FILES = Object.freeze({
  boon_pick: 'boon_pick.mp3',
  capstone_reached: 'capstone_reached.mp3',
  chain_pop: 'chain_pop.mp3',
  collar_save: 'collar_save.mp3',
  countdown_tick: 'countdown_tick.mp3',
  defuse_hiss: 'defuse_hiss.mp3',
  depth_change: 'depth_change.mp3',
  dvd_launch: 'dvd_launch.mp3',
  estim_zap: 'estim_zap.mp3',
  fall_in: 'fall_in.mp3',
  focus_empty: 'focus_empty.mp3',
  freeze_catch: 'freeze_catch.mp3',
  freeze_shatter: 'freeze_shatter.mp3',
  freeze_trigger: 'freeze_trigger.mp3',
  fx_drain: 'fx_drain.mp3',
  fx_rain_start: 'fx_rain_start.mp3',
  glass_shatter: 'glass_shatter.mp3',
  golden_pop: 'golden_pop.mp3',
  heartbeat: 'heartbeat.mp3',
  pb_fanfare: 'pb_fanfare.mp3',
  rabbit_spawn: 'rabbit_spawn.mp3',
  resist_absorb: 'resist_absorb.mp3',
  resist_crumble: 'resist_crumble.mp3',
  reveal_chime: 'reveal_chime.mp3',
  ripple_cast: 'ripple_cast.mp3',
  sin_accept: 'sin_accept.mp3',
  sink: 'sink.mp3',
  streak_milestone: 'streak_milestone.mp3',
  surface: 'surface.mp3',
  ticktock: 'ticktock.mp3',
  time_slow_in: 'time_slow_in.mp3',
  time_slow_out: 'time_slow_out.mp3',
  toy_denied: 'toy_denied.mp3',
  toy_ready: 'toy_ready.mp3',
  trigger: 'trigger.mp3',
  tunnel_powerup_collect: 'tunnel_powerup_collect.mp3',
  tunnel_zone: 'tunnel_zone.mp3',
  ui_click: 'ui_click.mp3',
  ui_deepen: 'ui_deepen.mp3',
  ui_denied: 'ui_denied.mp3',
  ui_equip: 'ui_equip.mp3',
  ui_unequip: 'ui_unequip.mp3',
  ui_unlock: 'ui_unlock.mp3',
  unlock_card: 'unlock_card.mp3',
  vibe_buzz: 'vibe_buzz.mp3',
});

/** Names the game sends that stay silent, and why (each is silent in the app too, or needs a file outside the mount). */
export const SFX_SILENT = Object.freeze({
  detonate_thud: 'no chaos/detonate_thud.mp3 ships; ChaosSfx.Play is a silent no-op for it in the app as well',
  dive: 'no chaos/dive.mp3 ships (engine/boonPick.js); silent in the app as well',
  wave_clear: 'no chaos/wave_clear.mp3 ships; the app falls back to sounds/lvup.mp3, outside the chaos folder the mount serves',
});

/** The two cues C# plays through helpers with their own fixed level (DtrhHostService: wave_clear, ripple_cast). */
export const SFX_FIXED_SCALE = Object.freeze({ wave_clear: 0.8, ripple_cast: 0.6 });

const NAME_RE = /^[a-z0-9_]{1,48}$/;
const DEFAULT_MASTER = 32;     // AppSettings.MasterVolume default (webhost/runConfig.js)
const LATE_MS = 250;           // a cue whose file arrives later than this after it was asked for is dropped, not played late

/** The file a name plays, or null (silent). Unknown well-formed names are tried as <name>.mp3, as ChaosSfx.Play does. */
export function fileFor(name) {
  const n = String(name || '');
  if (Object.prototype.hasOwnProperty.call(SFX_FILES, n)) return SFX_FILES[n];
  if (Object.prototype.hasOwnProperty.call(SFX_SILENT, n)) return null;
  return NAME_RE.test(n) ? n + '.mp3' : null;
}

/** ChaosSfx.Volume: clamp(master / 100 * scale, 0, 1), with the two fixed-level cues. */
export function levelFor(name, scale, masterVolume = DEFAULT_MASTER) {
  const fixed = SFX_FIXED_SCALE[name];
  const s = fixed != null ? fixed : (Number.isFinite(Number(scale)) && scale !== null ? Number(scale) : 0.6);
  const m = Number.isFinite(Number(masterVolume)) ? Number(masterVolume) / 100 : DEFAULT_MASTER / 100;
  return Math.min(1, Math.max(0, m * s));
}

/**
 * createSfxRouter({ getCtx?, getOut?, tap?, fetchImpl?, muted?, ducked?, masterVolume?, now?, loadHeadset?, win?, mount? })
 * Returns { message(o), play(name, scale, opts?), buffer(name), stats() }.
 * `mount` is where the files are served: the kit's /__sfx/ by default, the website's /dtrh-vr/__sfx/
 * when its host says so (webhost/config.js sfxBase).
 */
export function createSfxRouter({
  getCtx = getAudioCtx, getOut = getMasterOut, tap = tapSpatial,
  fetchImpl = (typeof fetch === 'function' ? (u) => fetch(u) : null),
  muted = isMuted, ducked = isDucked, masterVolume = () => DEFAULT_MASTER,
  now = () => (typeof performance !== 'undefined' ? performance.now() : Date.now()),
  loadHeadset = true, win = (typeof window !== 'undefined' ? window : null),
  mount = SFX_MOUNT,
} = {}) {
  const buffers = new Map();     // file -> AudioBuffer | Promise | 'failed'
  const st = { played: 0, placed: 0, muted: 0, vnHeld: 0, late: 0, silent: {}, failed: {}, barks: {}, names: {} };
  let vnSpeaking = false;

  function bump(map, k) { map[k] = (map[k] || 0) + 1; }

  function decode(raw) {
    const c = getCtx();
    if (!c) return Promise.reject(new Error('no audio context'));
    return new Promise((res, rej) => {
      try {
        const p = c.decodeAudioData(raw, res, rej);
        if (p && typeof p.then === 'function') p.then(res, rej);
      } catch (e) { rej(e); }
    });
  }

  /** The decoded buffer for a file (a promise; null when it is missing or undecodable). */
  function load(file) {
    const have = buffers.get(file);
    if (have === 'failed') return Promise.resolve(null);
    if (have && typeof have.then === 'function') return have;
    if (have) return Promise.resolve(have);
    if (!fetchImpl) return Promise.resolve(null);
    const p = Promise.resolve()
      .then(() => fetchImpl(mount + file))
      .then((r) => { if (!r || !r.ok) throw new Error('HTTP ' + (r && r.status)); return r.arrayBuffer(); })
      .then(decode)
      .then((buf) => { buffers.set(file, buf); return buf; })
      .catch(() => { buffers.set(file, 'failed'); return null; });
    buffers.set(file, p);
    return p;
  }

  function start(buf, name, level, opts) {
    const c = getCtx();
    if (!c || !buf) return false;
    try {
      const src = c.createBufferSource();
      src.buffer = buf;
      const gain = c.createGain();
      gain.gain.value = level;
      src.connect(gain);
      const info = { kind: 'stinger', name, level, source: src, at: opts && opts.at };
      const placed = !!(tap && tap(gain, info));
      if (!placed) gain.connect(getOut() || c.destination);
      src.start();
      st.played++;
      if (placed) st.placed++;
      return true;
    } catch (e) { return false; }
  }

  /** Play a named stinger as the C# host would. Returns what happened: played | pending | silent | muted | held. */
  function play(name, scale, opts = {}) {
    const n = String(name || '');
    bump(st.names, n);
    if ((muted && muted()) || (ducked && ducked())) { st.muted++; return 'muted'; }
    if (vnSpeaking) { st.vnHeld++; return 'held'; }   // VN owns the mix (DtrhHostService: _vnSpeaking)
    const file = fileFor(n);
    if (!file) { bump(st.silent, n || '(empty)'); return 'silent'; }
    const level = levelFor(n, scale, masterVolume ? masterVolume() : DEFAULT_MASTER);
    if (level <= 0.0005) return 'muted';
    const have = buffers.get(file);
    if (have && have !== 'failed' && typeof have.then !== 'function') return start(have, n, level, opts) ? 'played' : 'silent';
    if (have === 'failed') { bump(st.silent, n); bump(st.failed, n); return 'silent'; }
    const askedAt = now();
    load(file).then((buf) => {
      if (!buf) { bump(st.silent, n); bump(st.failed, n); return; }
      if (now() - askedAt > LATE_MS) { st.late++; return; }   // never fire a cue late: it belonged to its moment
      start(buf, n, level, opts);
    });
    return 'pending';
  }

  /** The page -> host message tee (webhost/host.js hands over every native-effect message). */
  function message(o) {
    if (!o || typeof o.type !== 'string') return;
    if (o.type === 'vn-speaking') { vnSpeaking = !!o.on; return; }
    if (o.type === 'bark') { bump(st.barks, String(o.event)); return; }   // spoken lines: no clip mapping in the browser, silent
    if (o.type === 'sfx') {
      if (!preloaded) preloadAll();
      play(o.name, o.scale);
    }
  }

  let preloaded = false;
  function preloadAll() {
    preloaded = true;
    for (const f of Object.values(SFX_FILES)) load(f);
  }

  const api = {
    message, play, fileFor, levelFor,
    /** A decoded stinger by name for the listening room (null when silent or missing). */
    buffer(name) { const f = fileFor(name); return f ? load(f) : Promise.resolve(null); },
    level(name, scale) { return levelFor(name, scale, masterVolume ? masterVolume() : DEFAULT_MASTER); },
    stats() { return JSON.parse(JSON.stringify(Object.assign({ vnSpeaking, loaded: [...buffers.values()].filter((b) => b && b !== 'failed' && typeof b.then !== 'function').length }, st))); },
  };
  if (win) { try { win.__dtrhSfx = api; } catch (e) { /* ignore */ } }

  // The headset's placed sound (game/xrSound.js): loaded only here, i.e. only in web mode with the stand-in host.
  if (loadHeadset) {
    import('../game/xrSound.js').then((m) => m.autoInstall({ router: api })).catch(() => null);
  }
  return api;
}
