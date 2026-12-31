/* ============================================================================
 * game/xrSound.js - the descent's sounds in space, in the headset (VR wave 9, lane S).
 *
 * While a session presents on the headset tier, engine/xr/audio/space.js
 * drives the listener from the head and this module places what has a place:
 *
 *   - a POP sample (chaosField's Pop / Pop2 / Pop3 through the shared sfx
 *     player) at the bubble that popped: the field fires its 'dtrh:field'
 *     pop event in the same task, just before the sample starts, so a pop
 *     sample within SOUND_PLACE.popWindowMs of a pop event belongs to it;
 *   - a recorded STINGER (webhost/sfxRouter.js) that lands within
 *     SOUND_PLACE.stingerWindowMs of a pop, a detonation or a hold's end,
 *     at that bubble; a stinger with no such moment (the Warren's clicks, the
 *     countdown, a chamber change) stays flat;
 *   - a VIDEO CARD's audio at its card: the spawner's per-card gain node is
 *     reached read-only through the card group's userData.rec (the handle
 *     spawner.js stamps for raycasts), moved from the master out to a panner
 *     while the card is audible and given back when it falls quiet, leaves
 *     the scene or the session ends; the spawner keeps fading it by distance,
 *     so its panner has rolloff 0 (direction only);
 *   - the DRIFT WHISPER beside one ear, 35 cm out, travelling round behind
 *     the head to the other ear over each line (engine/xr/audio/whisper.js);
 *     a new line is heard on the whisper's own bus (engine/audioBus.js
 *     voiceBus, bound by engine/driftChain.js) as sound after a pause.
 *
 * The drone, the music box, the pitched pop ladder (game/feelAudio.js), the
 * Cheshire's voice (its own context) and every stinger without a place stay
 * flat stereo, as planned. Nothing here changes a volume or a timing: a placed
 * voice keeps its flat level where it starts (space.js make-up gain), and a
 * sound is never delayed to be placed.
 *
 * Where a pop is: lane H's placeOf(bubbleId) from game/xrField.js when that
 * export exists and the event names a bubble; else the bubble's own field px
 * laid on the play shell (engine/xr/field/shell.js, the very mapping the
 * presenter draws with) at the shell radius; else the field's centre ahead.
 *
 * Family `space` (?off=space: nothing here mounts, today's flat stereo) and
 * option `hrtf` (on | pan), cycled live in the headset. ?room=sound opens the
 * listening room (engine/xr/audio/room.js) instead of leaving the Warren to
 * start a descent. Loaded only by webhost/sfxRouter.js, i.e. only on the web
 * page with the browser stand-in host; inside the desktop app this file is
 * never imported.
 * ==========================================================================*/

import { familyOff, option, onOption } from '../engine/xr/switches.js';
import { createSpace } from '../engine/xr/audio/space.js';
import { createWhisperPath, WHISPER } from '../engine/xr/audio/whisper.js';
import { getAudioCtx, getMasterOut, setSpatialTap, enableVoiceBuses, peekVoiceBus } from '../engine/audioBus.js';
import { pxToAngles, anglesToLocal, SHELL } from '../engine/xr/field/shell.js';

export const SOUND_PLACE = Object.freeze({
  popWindowMs: 40,        // a pop sample this soon after the field's pop event is that pop's body
  stingerWindowMs: 220,   // a stinger this soon after a pop, detonation or hold's end belongs to that bubble
  whisperRms: 0.004,      // the whisper bus is speaking above this
  whisperGapMs: 350,      // ...and a line is new after at least this much quiet
  cardScanMs: 1000,       // the scene is walked for audible video cards once a second, never per frame
  cardAudible: 0.004,     // a card gain above this is worth a panner
  cardQuietMs: 2000,      // a placed card this long under it goes back to the master out
});

const POP_SAMPLE_RE = /\/bubbles\/sfx\/Pop\d?\.mp3$/i;
const D2R = Math.PI / 180;

export const FAMILY = 'space';
export const OPTION = 'hrtf';
export const OPTION_CHOICES = Object.freeze(['on', 'pan']);

/**
 * createXrSound({ xr, ctx?, out?, win?, getView?, placeOf?, now?, model?, scene? })
 * Returns { mount(), unmount(), frame(dt), tap(node, info), space, stats() }.
 */
export function createXrSound({ xr, ctx = getAudioCtx(), out = getMasterOut(), win = (typeof window !== 'undefined' ? window : null),
  getView = () => ({ w: (win && win.innerWidth) || 1280, h: (win && win.innerHeight) || 720 }), placeOf = null,
  now = () => (typeof performance !== 'undefined' ? performance.now() : Date.now()), model = 'on' } = {}) {
  const space = createSpace({ ctx, out, xr, model });
  let mounted = false;
  const counts = { popsPlaced: 0, stingersPlaced: 0, flat: 0, cardsPlaced: 0, whisperLines: 0, placeOfHits: 0, pxHits: 0 };

  // ---- the last place a bubble left from (rig space), with its time ----
  const hit = { t: -1e9, x: 0, y: 0, z: 0 };
  const _a = { az: 0, el: 0 }, _l = { x: 0, y: 0, z: 0 };
  function lockedToRig(p, outP) {
    const m = xr && xr.rigLocked && xr.rigLocked.matrix && xr.rigLocked.matrix.elements;
    if (!m) { outP.x = p.x; outP.y = p.y; outP.z = p.z; return outP; }
    outP.x = m[0] * p.x + m[4] * p.y + m[8] * p.z + m[12];
    outP.y = m[1] * p.x + m[5] * p.y + m[9] * p.z + m[13];
    outP.z = m[2] * p.x + m[6] * p.y + m[10] * p.z + m[14];
    return outP;
  }
  function noteHit(d) {
    if (!d) return;
    let done = false;
    const id = d.id != null ? d.id : d.bubbleId;
    if (id != null && typeof placeOf === 'function') {
      try {
        const p = placeOf(id);
        if (p && typeof p.x === 'number') { hit.x = p.x; hit.y = p.y; hit.z = p.z; done = true; counts.placeOfHits++; }
      } catch (e) { /* fall back */ }
    }
    if (!done && typeof d.x === 'number' && typeof d.y === 'number') {
      const v = getView();
      pxToAngles(d.x, d.y, v.w, v.h, _a);
      anglesToLocal(_a.az, _a.el, SHELL.radiusM, _l);
      lockedToRig(_l, hit);
      done = true;
      counts.pxHits++;
    }
    if (!done) { anglesToLocal(0, SHELL.centreElevDeg * D2R, SHELL.radiusM, _l); lockedToRig(_l, hit); }
    hit.t = now();
  }
  function onField(e) { const d = e && e.detail; if (mounted && d && d.kind === 'pop') noteHit(d); }
  function onFeel(e) {
    const d = e && e.detail;
    if (!mounted || !d) return;
    if (d.kind === 'pop' || d.kind === 'detonate' || (d.kind === 'moment' && d.event === 'defused' && typeof d.x === 'number')) noteHit(d);
  }

  /** audioBus seam: place a pop sample or a stinger at the bubble it belongs to; false = flat as always. */
  function tap(node, info) {
    if (!mounted || !info) return false;
    const age = now() - hit.t;
    let isPop = false;
    if (info.kind === 'sfx') {
      if (!POP_SAMPLE_RE.test(String(info.src || '')) || age > SOUND_PLACE.popWindowMs) { counts.flat++; return false; }
      isPop = true;
    } else if (info.kind === 'stinger') {
      if (age > SOUND_PLACE.stingerWindowMs) { counts.flat++; return false; }
    } else return false;
    const h = space.place(node, { x: hit.x, y: hit.y, z: hit.z }, { level: info.level, endsWith: info.source, kind: info.kind });
    if (!h) return false;
    if (isPop) counts.popsPlaced++; else counts.stingersPlaced++;
    return true;
  }

  // ---- the drift whisper ----
  const path = createWhisperPath(space.pose);
  const wh = { bus: null, analyser: null, handle: null, buf: null, speaking: false, quietMs: 1e9 };
  function attachWhisper(bus) {
    try {
      const an = ctx.createAnalyser();
      an.fftSize = 256;
      bus.disconnect();
      bus.connect(an);
      wh.bus = bus; wh.analyser = an;
      wh.buf = new Float32Array(an.fftSize);
      wh.handle = space.place(an, (o) => path.point(o), { level: 2, kind: 'whisper' });
    } catch (e) { detachWhisper(); }
  }
  function detachWhisper() {
    if (wh.handle) { try { wh.handle.release(false); } catch (e) { /* ignore */ } }
    if (wh.analyser) { try { wh.analyser.disconnect(); } catch (e) { /* ignore */ } }
    if (wh.bus) {
      try { wh.bus.disconnect(); } catch (e) { /* ignore */ }
      try { wh.bus.connect(out); } catch (e) { /* ignore */ }
    }
    wh.bus = wh.analyser = wh.handle = wh.buf = null;
    wh.speaking = false; wh.quietMs = 1e9;
  }
  function tickWhisper(dt) {
    if (!wh.bus) { const bus = peekVoiceBus('whisper'); if (bus) attachWhisper(bus); }
    if (!wh.analyser) return;
    let rms = 0;
    try {
      wh.analyser.getFloatTimeDomainData(wh.buf);
      let s = 0;
      for (let i = 0; i < wh.buf.length; i++) s += wh.buf[i] * wh.buf[i];
      rms = Math.sqrt(s / wh.buf.length);
    } catch (e) { rms = 0; }
    if (rms > SOUND_PLACE.whisperRms) {
      if (!wh.speaking && wh.quietMs >= SOUND_PLACE.whisperGapMs) { path.newLine(WHISPER.lineS); counts.whisperLines++; }
      wh.speaking = true; wh.quietMs = 0;
    } else {
      wh.quietMs += dt * 1000;
      if (wh.quietMs >= SOUND_PLACE.whisperGapMs) wh.speaking = false;
    }
    path.tick(dt);
  }

  // ---- video cards ----
  const cards = new Map();   // rec -> { handle, quietMs }
  let scanMs = 0;
  function scanCards(elapsedMs) {
    const scene = xr && xr.rig && xr.rig.parent;
    if (!scene || !scene.children) return;
    for (const [rec, c] of cards) {
      if (!rec.group || rec.group.parent !== scene) { c.handle.drop(); cards.delete(rec); continue; }
      const g = Number(rec.gainNode && rec.gainNode.gain && rec.gainNode.gain.value) || 0;
      c.quietMs = g > SOUND_PLACE.cardAudible ? 0 : c.quietMs + elapsedMs;
      if (c.quietMs >= SOUND_PLACE.cardQuietMs) { c.handle.release(true); cards.delete(rec); }
    }
    for (const child of scene.children) {
      const rec = child && child.userData && child.userData.rec;
      if (!rec || !rec.gainNode || !rec.videoEl || cards.has(rec) || !child.visible) continue;
      const node = rec.gainNode;
      if (!((Number(node.gain && node.gain.value) || 0) > SOUND_PLACE.cardAudible)) continue;
      try { node.disconnect(); } catch (e) { continue; }
      const handle = space.place(node, rec.group, { keep: true, rolloff: 0, level: () => Number(node.gain.value) || 0, kind: 'card' });
      if (!handle) { try { node.connect(out); } catch (e) { /* ignore */ } continue; }
      cards.set(rec, { handle, quietMs: 0 });
      counts.cardsPlaced++;
    }
  }
  function releaseCards() {
    const scene = xr && xr.rig && xr.rig.parent;
    for (const [rec, c] of cards) {
      if (rec.group && rec.group.parent === scene) c.handle.release(true); else c.handle.drop();
    }
    cards.clear();
  }

  function mount() {
    if (mounted || !ctx) return false;
    mounted = true;
    space.mount();
    setSpatialTap(tap);
    if (win) { win.addEventListener('dtrh:field', onField); win.addEventListener('dtrh:feel', onFeel); }
    return true;
  }
  function frame(dt) {
    if (!mounted) return;
    const d = Math.max(0, Number(dt) || 0);
    tickWhisper(d);
    scanMs += d * 1000;
    if (scanMs >= SOUND_PLACE.cardScanMs) { const e = scanMs; scanMs = 0; scanCards(e); }
    space.frame(d);
  }
  function unmount() {
    if (!mounted) return;
    mounted = false;
    setSpatialTap(null);
    if (win) { win.removeEventListener('dtrh:field', onField); win.removeEventListener('dtrh:feel', onFeel); }
    detachWhisper();
    releaseCards();
    space.unmount();
  }
  function stats() { return Object.assign({ mounted, cards: cards.size, whisper: !!wh.bus, space: space.stats() }, counts); }

  return { mount, unmount, frame, tap, space, stats, path, get mounted() { return mounted; } };
}

/**
 * Wire the xr session: on 'start' (headset tier only, family `space` not off) switch the voice buses on and mount;
 * 'frame' drives it; 'end' gives every voice back to the flat mix and frees every node. ?room=sound adds the room.
 */
export function installXrSound({ xr, router = null, placeOf = null, isHeadset = () => true, search = null,
  loadRoom = null, win = (typeof window !== 'undefined' ? window : null), ...opts } = {}) {
  if (!xr || typeof xr.on !== 'function') return null;
  const off = familyOff(FAMILY);
  const roomOn = (() => {
    try { return new URLSearchParams(search != null ? search : (typeof location !== 'undefined' ? location.search : '')).get('room') === 'sound'; }
    catch (e) { return false; }
  })();
  let model = 'on';
  let offOpt = null;
  if (!off) {
    model = option(OPTION, OPTION_CHOICES, 'on');
    offOpt = onOption(OPTION, (v) => { model = v; if (sound) sound.space.setModel(v); });
  }
  let sound = null, room = null, offFrame = null, statTimer = 0, gen = 0, started = false;
  const onStart = () => {
    if (started || !isHeadset()) return;
    started = true;
    if (!off) {
      enableVoiceBuses(true);
      sound = createXrSound({ xr, placeOf, model, win, ...opts });
      sound.mount();
    }
    const myGen = gen;
    if (roomOn && typeof loadRoom === 'function') {
      Promise.resolve(loadRoom({ xr, space: sound ? sound.space : null, router })).then((r) => {
        if (!r || myGen !== gen) return;   // the session ended while the room loaded: it never mounts
        room = r;
        room.mount(xr.rigLocked);
      }).catch(() => null);
    }
    offFrame = xr.on('frame', (dt) => {
      if (sound) sound.frame(dt);
      if (room) room.frame(dt);
      statTimer += Number(dt) || 0;
      if (statTimer >= 1 && win && win.__dtrhVR) {
        statTimer = 0;
        try { win.__dtrhVR.sound = sound ? sound.stats() : { mounted: false, off }; } catch (e) { /* ignore */ }
      }
    });
  };
  const onEnd = () => {
    gen++;
    started = false;
    if (offFrame) { try { offFrame(); } catch (e) { /* ignore */ } offFrame = null; }
    if (room) { try { room.unmount(); } catch (e) { /* ignore */ } room = null; }
    if (sound) { sound.unmount(); sound = null; }
  };
  const offStart = xr.on('start', onStart);
  const offEnd = xr.on('end', onEnd);
  if (xr.presenting) onStart();
  return {
    get sound() { return sound; }, get room() { return room; }, off, roomOn,
    dispose() {
      onEnd();
      for (const f of [offStart, offEnd, offOpt]) { try { if (typeof f === 'function') f(); } catch (e) { /* ignore */ } }
    },
  };
}

/** The listening room's sources: the game's own pop samples, the first backbone drift line, a video of the owner's own. */
async function roomSources() {
  const out = { pops: ['/dtrh/assets/bubbles/sfx/Pop.mp3', '/dtrh/assets/bubbles/sfx/Pop2.mp3', '/dtrh/assets/bubbles/sfx/Pop3.mp3'], whisper: null, video: null };
  try {
    const m = await import('/dtrh/assets/barks/manifest.js');
    const pool = (m.FALL_DRIFT && m.FALL_DRIFT.drift) || [];
    const e = pool.find((x) => x && !x.region && !x.biome) || pool[0];
    if (e) out.whisper = '/dtrh/assets/barks/' + e.mod + '/' + e.file;
  } catch (e) { /* no drift corpus: the whisper panels say so */ }
  try {
    const r = await fetch('/__media/manifest.json', { cache: 'no-store' });
    const j = r.ok ? await r.json() : null;
    // only the owner's own library (ccp.assets); a Scrolller clip is never played without its picture and credit
    const v = j && (j.videos || []).find((x) => x && typeof x.url === 'string' && x.url.startsWith('https://ccp.assets/'));
    if (v) out.video = v.url;
  } catch (e) { /* no media: the card panel says so */ }
  return out;
}

function makeLoader(ctx, audioUrl, altAudioUrl) {
  const cache = new Map();
  const fetchDecode = (url) => fetch(url).then((r) => { if (!r.ok) throw new Error('HTTP ' + r.status); return r.arrayBuffer(); })
    .then((raw) => new Promise((res, rej) => ctx.decodeAudioData(raw, res, rej)));
  return (src) => {
    if (!cache.has(src)) {
      const primary = audioUrl(src);
      cache.set(src, fetchDecode(primary).catch(() => { const alt = altAudioUrl(primary); if (!alt) throw new Error('missing'); return fetchDecode(alt); }).catch(() => null));
    }
    return cache.get(src);
  };
}

let installed = null;
/** Loaded by webhost/sfxRouter.js on the web page only: bring in the session, then wait for 'start'. */
export async function autoInstall({ router = null } = {}) {
  if (installed) return installed;
  installed = (async () => {
    const [session, quality] = await Promise.all([import('../engine/xr/session.js'), import('../shared/quality.js')]);
    const xr = session && session.xr;
    if (!xr) return null;
    let placeOf = null;
    try { const f = await import('./xrField.js'); if (typeof f.placeOf === 'function') placeOf = f.placeOf; } catch (e) { /* lane H's export not here yet */ }
    const loadRoom = async ({ xr: x, space, router: rt }) => {
      const [THREE, kit, roomMod, src, levelsMod] = await Promise.all([
        import('three'), import('../engine/xr/ui/index.js'), import('../engine/xr/audio/room.js'),
        import('../shared/audioSrc.js'), import('../engine/audioLevels.js'),
      ]);
      const ctx = getAudioCtx();
      if (!ctx) return null;
      const sources = await roomSources();
      return roomMod.createSoundRoom({
        THREE, kit, xr: x, space, ctx, out: getMasterOut() || ctx.destination, router: rt, sources,
        loadBuffer: makeLoader(ctx, src.audioUrl, src.altAudioUrl),
        levels: { fx: () => levelsMod.getLevel('fx'), voice: () => levelsMod.getLevel('voice'), video: () => levelsMod.getLevel('video') },
        storage: (() => { try { return window.localStorage; } catch (e) { return null; } })(), win: window,
        createAudio: (url) => { const a = new Audio(); a.crossOrigin = 'anonymous'; a.preload = 'auto'; a.src = url; return a; },
      });
    };
    return installXrSound({ xr, router, placeOf, loadRoom, isHeadset: () => !!(quality.Q && quality.Q.xr) });
  })().catch(() => null);
  return installed;
}
