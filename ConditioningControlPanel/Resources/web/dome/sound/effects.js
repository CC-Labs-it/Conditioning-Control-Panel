/* ============================================================================
 * dome/sound/effects.js - placed effects and the pulse (lane C point 6,
 * families `placed` and `beat`, options `swapcue` and `pagecue`).
 *
 * Pops: on dome 'pop' one of CCP's own bubble pops (Pop.mp3, Pop2.mp3,
 * Pop3.mp3; 0.24 to 0.31 s; the same bytes as Resources/sounds/bubbles in the
 * installed app, served from the DtRH content pack at
 * /__content/dtrh/assets/bubbles/sfx/) plays at the pop's point through a
 * panner of its own. Never Burst.mp3, which sits in the same folder and is a
 * 7 s spoken clip. The level is DtRH's flat pop (chaosField playPop: 0.25 x
 * 0.6) times the mixer's fx level, and the space's make-up gain keeps that
 * loudness at the distance the pop happens.
 *
 * Swap and page cues: no file is chosen blind. Each cue is an option the owner
 * cycles in the headset, `off` first; the candidates are existing recorded
 * files (the sound sheet lists their lengths and where the app plays them).
 * A swap cue sits at the focused tile, a page cue out on the shell in the
 * direction the turn starts from.
 *
 * The pulse: dome.emit('beat', { strength }) from a clock on
 * AudioContext.currentTime, 84 a minute at depth 0 slowing to 60 at depth 1.
 * It makes no sound; lane B's hands feel it.
 *
 * The snap (wave 2, lane B, option `snap`): the owner asked for "a little snap
 * sound" on each subliminal. On dome 'subliminal' one recorded snap plays,
 * quietly, at the word's place through the same placed path as a pop. Both
 * candidates are the app's own files, decoded when the sound mounts so the
 * first snap lands with its word: `finger` (the default, Breakout's
 * finger-snap.mp3, 0.27 s, the snap Breakout plays at 0.45 with the word BLANK,
 * served by the kit server at /__dome/sfx/) and `ripple` (Chaos's snap.mp3,
 * 1.0 s, the Ripple cast's fallback at 0.6, at /__sfx/snap.mp3). `off` is
 * silent. Which one, and how loud, is the owner's ear (SOUND-SHEET.md).
 * ==========================================================================*/

import { ROOM } from '../core/state.js';
import { domeHost } from '../core/webhost.js';

export const POPS = Object.freeze(['Pop.mp3', 'Pop2.mp3', 'Pop3.mp3']);
export const POP_BASES = Object.freeze(['/__content/dtrh/assets/bubbles/sfx/', '/__sounds/bubbles/']);
export const POP_LEVEL = 0.25 * 0.6;        // game/chaosField.js playPop, before the fx level
export const CUE_LEVEL = 0.5 * 0.5;         // webhost/sfxRouter.js: scale 0.5 x 0.5, before the fx level
export const ANCHORS = 6;                   // pooled pop anchors in the world group

// Candidates for the swap and page cues, short and soft, every one an existing recorded file. [url, seconds, where the app plays it]
export const CUE_FILES = Object.freeze({
  chime1: ['/__content/dtrh/assets/bubbles/sfx/chime1.mp3', 1.46, 'DtRH drift chain resolve chime, field chimes'],
  chime2: ['/__content/dtrh/assets/bubbles/sfx/chime2.mp3', 1.96, 'DtRH drift chain resolve chime, field chimes'],
  chime3: ['/__content/dtrh/assets/bubbles/sfx/chime3.mp3', 1.63, 'DtRH drift chain resolve chime, field chimes'],
  ui_click: ['/__sfx/ui_click.mp3', 0.48, 'DtRH Warren button click (warren.js)'],
  reveal_chime: ['/__sfx/reveal_chime.mp3', 1.20, 'DtRH Warren reveal (warren.js)'],
  ui_deepen: ['/__sfx/ui_deepen.mp3', 1.48, 'DtRH Warren deepen (warren.js)'],
  tunnel_zone: ['/__sfx/tunnel_zone.mp3', 1.60, 'DtRH biome and zone change (chaosRun.js, biomeMech.js)'],
  time_slow_in: ['/__sfx/time_slow_in.mp3', 2.00, 'DtRH slow-motion start (chaosRun.js)'],
  depth_change: ['/__sfx/depth_change.mp3', 3.00, 'DtRH chamber depth change (chaosRun.js)'],
  sink: ['/__sfx/sink.mp3', 3.00, 'DtRH countdown GO and forced boon (chaosRun.js)'],
});
// The subliminal snap (wave 2): [urls, seconds, where the app plays it, level before the fx level]
export const SNAP_FILES = Object.freeze({
  finger: [['/__dome/sfx/finger-snap.mp3'], 0.27, 'Breakout: the word BLANK snaps (backroom/stations/breakout/audio.js snap(), gain 0.45)', 0.45 * 0.5],
  ripple: [['/__sfx/snap.mp3', '/__sounds/chaos/snap.mp3'], 1.0, 'Chaos: the Ripple cast fallback (Services/Chaos/ChaosSfx.cs, volume 0.6)', 0.6 * 0.4],
});
export const SNAP_CHOICES = Object.freeze(['finger', 'ripple', 'off']);
export const SNAP_DEFAULT = 'finger';
export const SWAP_CHOICES = Object.freeze(['off', 'chime1', 'chime2', 'chime3', 'ui_click', 'reveal_chime', 'tunnel_zone']);
export const PAGE_CHOICES = Object.freeze(['off', 'ui_deepen', 'depth_change', 'sink', 'time_slow_in', 'tunnel_zone', 'chime2']);

// ---- the pulse --------------------------------------------------------------
export const BEAT = Object.freeze({ bpmShallow: 84, bpmDeep: 60 });
export function bpmFor(depth) {
  const d = Math.max(0, Math.min(1, Number(depth) || 0));
  return BEAT.bpmShallow - (BEAT.bpmShallow - BEAT.bpmDeep) * d;
}
export const strengthFor = (depth) => 0.35 + 0.65 * Math.max(0, Math.min(1, Number(depth) || 0));

/** createBeat({ ctx, dome }) -> { tick(), stats() }: emits 'beat' each time currentTime passes the next beat. */
export function createBeat({ ctx, dome }) {
  let next = null;
  let beats = 0;
  return {
    tick() {
      const t = Number(ctx.currentTime) || 0;
      if (ctx.state && ctx.state !== 'running') return;
      const period = 60 / bpmFor(dome.depth);
      if (next == null || t - next > 1) next = t + period;   // the first beat, or a clock that jumped (tab hidden)
      if (t >= next) {
        beats++;
        dome.emit('beat', { strength: strengthFor(dome.depth), bpm: bpmFor(dome.depth), at: next });
        next += period;
      }
    },
    stats: () => ({ beats, bpm: +bpmFor(dome.depth).toFixed(1), next }),
  };
}

// ---- one-shots ----------------------------------------------------------------
async function loadBuffer(ctx, urls) {
  // ship wave: the kit's sound mounts, moved by the page's seam where a host moved them (core/webhost.js sound)
  for (const u of domeHost().sound(urls)) {
    try {
      const r = await fetch(u);
      if (!r.ok) continue;
      const ab = await r.arrayBuffer();
      return await new Promise((res, rej) => { const p = ctx.decodeAudioData(ab, res, rej); if (p && p.then) p.then(res, rej); });
    } catch (e) { /* the next url */ }
  }
  return null;
}

/**
 * createEffects({ ctx, THREE, world, space, mixer, getCue: (which) => choice })
 * Returns { ready (a promise), pop(evt), cue(which, point), stats(), dispose() }.
 */
export function createEffects({ ctx, THREE, world, space, mixer, getCue = () => 'off', getSnap = () => SNAP_DEFAULT }) {
  const pops = [];
  const cueBuffers = new Map();
  const snapBuffers = new Map();
  const anchors = [];
  let nextAnchor = 0;
  const counts = { pops: 0, placed: 0, flat: 0, cues: 0, missing: 0, snaps: 0 };
  for (let i = 0; i < ANCHORS; i++) {
    const a = new THREE.Object3D();
    a.name = 'dome-sound-anchor';
    world.add(a);
    anchors.push(a);
  }

  const ready = Promise.all(POPS.map((f) => loadBuffer(ctx, POP_BASES.map((b) => b + f)))).then((list) => {
    for (const b of list) if (b) pops.push(b);
    return pops.length;
  });
  // the snaps are decoded up front, so the first one lands on its word's frames
  const snapsReady = Promise.all(Object.keys(SNAP_FILES).map((k) => loadBuffer(ctx, SNAP_FILES[k][0]).then((b) => { snapBuffers.set(k, b); })));

  function anchorAt(p) {
    const a = anchors[nextAnchor];
    nextAnchor = (nextAnchor + 1) % anchors.length;
    a.position.set(Number(p.x) || 0, Number(p.y) || ROOM.centreY, Number(p.z) || 0);
    a.updateMatrixWorld(true);
    return a;
  }

  function playAt(buffer, level, point, kind) {
    const src = ctx.createBufferSource();
    src.buffer = buffer;
    const g = ctx.createGain();
    src.connect(g);
    const fx = mixer.gainOf('fx');
    const handle = space && space.mounted ? space.place(g, anchorAt(point), { endsWith: src, level: level * fx, kind }) : null;
    if (handle) { g.gain.value = level * fx; counts.placed++; }
    else { g.gain.value = level; g.connect(mixer.bus('fx')); counts.flat++; }   // the flat path rides the fx bus itself
    src.addEventListener('ended', () => { try { g.disconnect(); } catch (e) { /* ignore */ } });
    src.start();
    return handle;
  }

  function pop(evt) {
    if (!pops.length || !evt || !evt.point || mixer.gainOf('fx') <= 0) return null;
    counts.pops++;
    return playAt(pops[Math.floor(Math.random() * pops.length)], POP_LEVEL, evt.point, 'pop');
  }

  async function cue(which, point) {
    const name = getCue(which);
    if (!name || name === 'off' || !CUE_FILES[name] || mixer.gainOf('fx') <= 0) return null;
    let buf = cueBuffers.get(name);
    if (buf === undefined) {
      buf = await loadBuffer(ctx, [CUE_FILES[name][0]]);
      cueBuffers.set(name, buf);
    }
    if (!buf) { counts.missing++; return null; }
    counts.cues++;
    return playAt(buf, CUE_LEVEL, point, 'cue');
  }

  /** A subliminal showed: its quiet snap at the word's place (dome 'subliminal' { point }). */
  function snap(evt) {
    const name = getSnap();
    if (!name || name === 'off' || !SNAP_FILES[name] || !evt || !evt.point || mixer.gainOf('fx') <= 0) return null;
    const buf = snapBuffers.get(name);
    if (!buf) { counts.missing++; return null; }
    counts.snaps++;
    return playAt(buf, SNAP_FILES[name][3], evt.point, 'snap');
  }

  return {
    ready, snapsReady, pop, cue, snap,
    stats: () => ({ popBuffers: pops.length, snapBuffers: [...snapBuffers.values()].filter(Boolean).length, ...counts }),
    dispose() { for (const a of anchors) if (a.parent) a.parent.remove(a); anchors.length = 0; },
  };
}
