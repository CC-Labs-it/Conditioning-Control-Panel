/* ============================================================================
 * webhost/packSound.js - the chosen niche pack's voice, word clips and music.
 *
 * Lane S of wave 10 owns this file. webhost/host.js calls the three functions
 * below and their names and arguments are fixed (BRIEF-WAVE10.md):
 *
 *   installPackSound({ record, masterVolume })  once, when the page says ready
 *                                               and before init goes out
 *   packSoundInit(init)                         the init message on its way out:
 *                                               return it, or a changed copy
 *   packSoundMessage(o)                         every page -> host message the
 *                                               host does not answer itself
 *                                               (bark, sfx, fire-payload ...)
 *
 * What the pack in force (webhost/packs.js currentPack) sets:
 *
 *   voice    The fall's spoken lines (engine/driftChain.js) come from the pack's
 *            `voice`: 'sissy' or 'circe' speak that voice's lines, null speaks
 *            none. It is handed to the drift chain's own voice gate through its
 *            browser-host seam (setDriftHost) together with that voice's clip
 *            list (webhost/voiceSubset.js), so the chain never asks for a clip
 *            the website does not carry. Read at the start of every run, so a
 *            later choice takes effect at the next run. init.modId is left
 *            alone: it also dresses the guide's portraits, and the game's own
 *            voice pick (audioLevels.getVoice) holds circe back on purpose.
 *   words    A subliminal word the pack has a RECORDED clip of speaks with it,
 *            by the road the default words' whispers take (engine/bubbles.js
 *            reads SUBLIMINAL_DROPS); the table is the pack's alone, so a word
 *            with no clip of its own flashes silently (webhost/packWords.js).
 *            Follows a choice at once, as the words themselves do.
 *   music    The pack's lo-fi station, streamed from the bucket
 *            (webhost/packMusic.js), under the `music` slider.
 *
 * Recorded files only. A word or line with no recorded clip stays silent.
 * `?off=packsound` leaves all three as the base had them (for comparison).
 * Debug: window.__dtrhPackSound.state().
 * ==========================================================================*/

import { currentPack, onPack } from './packs.js';
import { voiceAllow } from './voiceSubset.js';
import { dropsForPack } from './packWords.js';
import { createPackMusic, MUSIC_RANGE } from './packMusic.js';
import { familyOff, range, rangeValue, onRange } from '../engine/xr/switches.js';
import { SUBLIMINAL_DROPS } from '../assets/bubbles/manifest.js';
import { isMuted, isDucked } from '../shared/audioMute.js';

/** Run-brain states that open a descent: the voice and the station are read here. */
const RUN_OPENING = new Set(['requesting', 'countdown', 'running']);
/** States that close it again. */
const RUN_CLOSED = new Set(['warren', 'recap', 'boot']);

/** The drift chain's settings for one pack: { voice, allow }. */
export function voiceFor(pack) {
  const v = pack ? pack.voice : null;
  if (v === 'sissy' || v === 'circe') return { voice: v, allow: voiceAllow(v) };
  return { voice: null, allow: new Set() };
}

/** Replace the drops table's contents with one pack's clips (the same object bubbles.js reads). */
export function applyDrops(table, pack) {
  for (const k of Object.keys(table)) delete table[k];
  Object.assign(table, dropsForPack(pack));
  return table;
}

/**
 * createPackSound(deps) -> { install(ctx), init(init), message(o), state() }. The exported functions below run one of
 * these built from the page's own modules; tests build their own with fakes.
 *   loadDrift()      resolves the drift chain module (setDriftHost, driftHostState, driftSpeaking)
 *   loadSession()    resolves the headset session module ({ xr }), for its 'end'
 *   drops            the SUBLIMINAL_DROPS object
 *   pack(), onPackChange(fn), win, gestured(), musicDeps (makeAudio, fetchImpl, timers, now, rand)
 */
export function createPackSound({
  loadDrift = () => import('../engine/driftChain.js'),
  loadSession = () => import('../engine/xr/session.js'),
  drops = SUBLIMINAL_DROPS,
  pack = currentPack,
  onPackChange = onPack,
  win = (typeof window !== 'undefined' ? window : null),
  muted = isMuted,
  ducked = isDucked,
  gestured = () => {
    try { return typeof navigator === 'undefined' || !navigator.userActivation || navigator.userActivation.hasBeenActive === true; }
    catch (e) { return true; }
  },
  musicDeps = {},
} = {}) {
  let record = () => {};
  let masterVolume = () => 32;
  let drift = null;
  let installed = false;
  let off = false;
  let inRun = false;
  let phase = 'boot';
  let voiceNow;
  let music = null;
  let sessionHooked = false;
  let waitingForTouch = null;
  const st = { runs: 0, voiceApplied: 0, packChanges: 0, stingers: 0 };

  function applyVoice() {
    const p = pack();
    const v = voiceFor(p);
    voiceNow = v.voice;
    st.voiceApplied++;
    const go = (m) => {
      drift = m;
      try { m.setDriftHost(v); } catch (e) { record('pack-voice-failed', { error: String(e && e.message || e) }); }
      record('pack-voice', { pack: p.id, voice: v.voice, clips: v.allow.size });
    };
    if (drift) { go(drift); return Promise.resolve(); }
    return Promise.resolve().then(loadDrift).then(go)
      .catch((e) => record('pack-voice-failed', { error: String(e && e.message || e) }));
  }

  function hookSession() {
    if (sessionHooked) return;
    sessionHooked = true;
    Promise.resolve().then(loadSession).then((m) => {
      const xr = m && m.xr;
      if (xr && typeof xr.on === 'function') xr.on('end', () => { if (music) music.sessionEnded(); });
    }).catch(() => { /* no headset module: the page's end stops it */ });
  }

  function startMusic() {
    if (!music) return;
    if (!gestured()) {
      // A browser refuses sound before the player touches the page: start at the first touch.
      if (waitingForTouch || !win || typeof win.addEventListener !== 'function') return;
      waitingForTouch = () => {
        for (const ev of ['pointerdown', 'keydown']) win.removeEventListener(ev, waitingForTouch, true);
        waitingForTouch = null;
        hookSession();
        music.runStarted();
      };
      for (const ev of ['pointerdown', 'keydown']) win.addEventListener(ev, waitingForTouch, true);
      return;
    }
    hookSession();
    music.runStarted();
  }

  function onPhase(e) {
    const d = e && e.detail;
    if (!d || d.kind !== 'phase' || typeof d.state !== 'string') return;
    phase = d.state;
    if (RUN_OPENING.has(phase) && !inRun) {
      inRun = true;
      st.runs++;
      applyVoice();
      startMusic();
    } else if (RUN_CLOSED.has(phase)) {
      inRun = false;
    }
  }

  function install(ctx = {}) {
    if (installed) return;
    installed = true;
    if (typeof ctx.record === 'function') record = ctx.record;
    if (typeof ctx.masterVolume === 'function') masterVolume = ctx.masterVolume;
    if (familyOff('packsound')) { off = true; record('pack-sound-off', {}); return; }
    applyVoice();
    applyDrops(drops, pack());
    range('music', MUSIC_RANGE);
    music = createPackMusic(Object.assign({
      station: () => { const p = pack(); return (p && p.station) || null; },
      slider: () => rangeValue('music'),
      master: () => masterVolume(),
      speaking: () => !!(ducked() || (drift && typeof drift.driftSpeaking === 'function' && drift.driftSpeaking())),
      muted,
      hidden: () => { try { return typeof document !== 'undefined' && !!document.hidden; } catch (e) { return false; } },
      record,
    }, musicDeps));
    onRange('music', (v) => music.setSlider(v));
    onPackChange((p) => {
      st.packChanges++;
      applyDrops(drops, p);
      record('pack-words', { pack: p.id, clips: Object.keys(drops).length });
    });
    if (win && typeof win.addEventListener === 'function') {
      win.addEventListener('dtrh:feel', onPhase);
      win.addEventListener('pagehide', () => { if (music) music.stop('page hidden'); });
    }
  }

  return {
    install,
    init(init) { return init; },
    message(o) {
      if (off || !o || !music) return;
      if (o.type === 'sfx') { st.stingers++; music.stinger(); }
    },
    state() {
      let host = null;
      try { host = drift && drift.driftHostState ? drift.driftHostState() : null; } catch (e) { host = null; }
      return {
        off, inRun, phase, pack: (pack() || {}).id || null, voice: voiceNow, driftHost: host,
        drops: Object.assign({}, drops), music: music ? music.state() : null, ...st,
      };
    },
  };
}

let page = null;
function pageSound() {
  if (!page) {
    page = createPackSound();
    try { if (typeof window !== 'undefined' && window) window.__dtrhPackSound = { state: () => page.state() }; } catch (e) { /* ignore */ }
  }
  return page;
}

export function installPackSound(ctx) { pageSound().install(ctx); }

export function packSoundInit(init) { return pageSound().init(init); }

export function packSoundMessage(o) { pageSound().message(o); }
