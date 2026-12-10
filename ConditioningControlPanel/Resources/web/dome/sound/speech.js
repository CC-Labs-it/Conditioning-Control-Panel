/* ============================================================================
 * dome/sound/speech.js - the DtRH speech layer (lane C point 3, family
 * `speech`). Recorded clips only; nothing here speaks by itself.
 *
 * Lines: the DtRH drift corpus (dtrh/assets/barks/manifest.js FALL_DRIFT),
 * picked the way dtrh/engine/driftChain.js picks them, with that file's gate
 * read for a room that has no chamber and no biome: a line tagged with a
 * region or a biome belongs to one chamber of a descent and never plays here,
 * so the dome speaks the universal backbone (96 lines). The pools are weighted
 * as driftChain weights them (drift 1, babble 0.5, descent 0.35, sensory 0.25
 * rising to 1.25 with depth), each pool rotates so a line never repeats back
 * to back, and every 4 to 8 lines one resolve line closes the cycle.
 *
 * Voices: the persona gate of dtrh/engine/audioLevels.js voiceSets() (today
 * only 'sissy', which Bambi Sleep shares; Circe's set stays out until her
 * backbone is rendered, CIRCE_VO_READY), plus the Cheshire, whose lines are
 * the Warren's own ambience pools (cheshire_script.js hub greeting and idle,
 * the eleven that carry a recording). Left and right in the menu step the voice.
 *
 * Placement: one line every 12 to 25 s, sooner and closer with depth; each
 * line starts beside one ear and wanders round behind the head to the other
 * (dtrh/engine/xr/audio/whisper.js), 0.55 m out when shallow and 0.3 m deep.
 * The files come from the content packs the installed app downloaded, served
 * read-only by the kit at /__content/; the page's own path is the fallback.
 * ==========================================================================*/

import { FALL_DRIFT } from '../../dtrh/assets/barks/manifest.js';
import { voiceSets } from '../../dtrh/engine/audioLevels.js';
import { createWhisperPath } from '../../dtrh/engine/xr/audio/whisper.js';
import { domeHost } from '../core/webhost.js';

export const SPEECH = Object.freeze({
  gapMinS: 12, gapMaxS: 25,      // one line every 12 to 25 s (the brief)
  firstS: 5,                     // the first line after the layer comes on
  nearM: 0.3, farM: 0.55,        // whisper distance deep / shallow
  blocksMin: 4, blocksMax: 8,    // driftChain: lines per cycle before the resolve
  failHoldS: 3,
  lineMaxS: 30,                  // a lost 'ended' never stalls the layer
});

// cheshire_script.js hub.greeting + hub.idle, the lines with a recording (b_* are text-only, vo: false)
export const CHESHIRE_LINES = Object.freeze(['h_gr1', 'h_gr2', 'h_gr3', 'h_gr4', 'h_gr5', 'h_gr6', 'h_id1', 'h_id2', 'h_id3', 'h_id4', 'h_id5']);
const POOLS = ['drift', 'sensory', 'descent', 'babble', 'resolve'];

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);

/** The voices this device may hear: the persona gate's sets, then the Cheshire. */
export function voiceList(sets = null) {
  let s = sets;
  if (!s) { try { s = voiceSets(); } catch (e) { s = [{ key: 'sissy' }]; } }
  const out = (s || []).filter((v) => v && (v.key === 'sissy' || v.key === 'circe'))
    .map((v) => ({ key: v.key, label: v.key === 'sissy' ? 'Sissy' : 'Circe' }));
  if (!out.length) out.push({ key: 'sissy', label: 'Sissy' });
  out.push({ key: 'cheshire', label: 'Cheshire' });
  return out;
}

/** driftChain's gate for a room with no chamber and no biome: only the universal backbone. */
export function inDome(line) {
  return !!line && !line.region && !line.biome;
}

/** The lines one pool offers a voice here. Circe's lines are all biome lines, so she falls back to the backbone,
 *  exactly as driftChain falls back when no circe line fits. */
export function eligible(poolId, voice, drift = FALL_DRIFT) {
  if (voice === 'cheshire') return [];
  return (drift[poolId] || []).filter(inDome);
}

/** driftChain's pool weights, with the dome's depth (0..1) in place of the fall depth. */
export function poolWeights(depth) {
  const t = clamp01(Number(depth) || 0);
  return { drift: 1.0, babble: 0.5, descent: 0.35, sensory: 0.25 + 1.0 * t };
}
export function pickPool(depth, r) {
  const w = poolWeights(depth);
  let x = r * (w.drift + w.babble + w.descent + w.sensory);
  if ((x -= w.drift) < 0) return 'drift';
  if ((x -= w.babble) < 0) return 'babble';
  if ((x -= w.descent) < 0) return 'descent';
  return 'sensory';
}

/** The gap before the next line: 25 s shallow down to 12 s deep, a little jitter, never outside 12..25. */
export function gapFor(depth, r = 0.5) {
  const base = SPEECH.gapMaxS - (SPEECH.gapMaxS - SPEECH.gapMinS) * clamp01(Number(depth) || 0);
  return Math.max(SPEECH.gapMinS, Math.min(SPEECH.gapMaxS, base * (0.88 + 0.24 * r)));
}
/** How far from the head the whisper sits: closer with depth. */
export function radiusFor(depth) {
  return SPEECH.farM - (SPEECH.farM - SPEECH.nearM) * clamp01(Number(depth) || 0);
}

export function urlsFor(line, voice) {
  if (voice === 'cheshire') return ['/__content/dtrh/assets/vn/vo/cheshire/' + line + '.mp3', '/dtrh/assets/vn/vo/cheshire/' + line + '.mp3'];
  const rel = 'dtrh/assets/barks/' + (line.mod || 'sissy') + '/' + line.file;
  return ['/__content/' + rel, '/' + rel];
}

/**
 * createSpeech({ ctx, bus, pose, getDepth, voice?, makeAudio?, rand? })
 * pose is the space's live head pose (rig space). Returns { setOn, setVoice, stepVoice, voice, voices, tick(dt),
 *   where(out) (the rig-space point to place the bus at), stats(), dispose() }.
 */
export function createSpeech({ ctx, bus, pose, getDepth = () => 0, voice = null, makeAudio = () => new Audio(), rand = Math.random, sets = null, host = domeHost() }) {
  const voices = voiceList(sets);
  let vi = Math.max(0, voices.findIndex((v) => v.key === voice));
  const el = makeAudio();
  el.preload = 'auto';
  el.crossOrigin = 'anonymous';
  let src = null;
  try { src = ctx.createMediaElementSource(el); src.connect(bus); } catch (e) { src = null; }
  const path = createWhisperPath(pose, { radiusM: 1 });   // unit path, scaled to radiusFor(depth) per frame
  let on = false;
  let wait = SPEECH.firstS;
  let speaking = false;
  let lineT = 0;
  let blocksLeft = SPEECH.blocksMin;
  let lastKey = null;
  let current = null;
  let radius = radiusFor(getDepth());
  const queues = {};
  const counts = { lines: 0, failed: 0, resolves: 0, fallbacks: 0 };

  const depth = () => { try { return clamp01(Number(getDepth()) || 0); } catch (e) { return 0; } };
  const rollBlocks = () => SPEECH.blocksMin + Math.floor(rand() * (SPEECH.blocksMax - SPEECH.blocksMin + 1));
  blocksLeft = rollBlocks();

  function pickFrom(poolId, list, keyOf) {
    const fresh = list.filter((x) => keyOf(x) !== lastKey);
    const pool = fresh.length ? fresh : list;
    if (!pool.length) return null;
    const q = queues[poolId] || (queues[poolId] = []);
    const notRecent = pool.filter((x) => !q.includes(keyOf(x)));
    const from = notRecent.length ? notRecent : pool;
    const pick = from[Math.floor(rand() * from.length)];
    q.push(keyOf(pick));
    while (q.length > Math.max(1, Math.floor(pool.length / 2))) q.shift();
    return pick;
  }

  function nextLine() {
    const v = voices[vi].key;
    if (v === 'cheshire') {
      const id = pickFrom('cheshire', CHESHIRE_LINES, (x) => x);
      return id ? { key: 'cheshire/' + id, urls: host.sound(urlsFor(id, v)), resolve: false } : null;
    }
    const isResolve = blocksLeft <= 0;
    const poolId = isResolve ? 'resolve' : pickPool(depth(), rand());
    // ship wave: on a host that carries a subset of the recordings (the site's /dtrh-vr/), only the lines it lists
    const allow = host.voiceAllow(v);
    const list = eligible(poolId, v).filter((b) => !allow || allow.has(b.mod + '/' + b.file));
    const line = pickFrom(poolId, list, (b) => b.mod + '/' + b.file);
    return line ? { key: line.mod + '/' + line.file, urls: host.sound(urlsFor(line, v)), resolve: isResolve, pool: poolId } : null;
  }

  function startLine() {
    const line = nextLine();
    if (!line) { wait = SPEECH.failHoldS; return; }
    current = line;
    lastKey = line.key;
    speaking = true;
    lineT = 0;
    playUrl(line.urls.slice());
  }

  function playUrl(urls) {
    const url = urls.shift();
    if (!url) { counts.failed++; endLine(SPEECH.failHoldS); return; }
    current.left = urls;
    el.src = url;
    const p = el.play();
    if (p && typeof p.catch === 'function') p.catch(() => {});
  }

  function endLine(gap) {
    if (!speaking) return;
    speaking = false;
    if (current && current.resolve) { counts.resolves++; blocksLeft = rollBlocks(); }
    else if (current && current.pool) blocksLeft--;
    current = null;
    wait = gap != null ? gap : gapFor(depth(), rand());
  }

  if (typeof el.addEventListener === 'function') {
    el.addEventListener('loadedmetadata', () => { if (speaking) { path.newLine(Number(el.duration) || 0); counts.lines++; } });
    el.addEventListener('ended', () => endLine());
    el.addEventListener('error', () => {
      if (!speaking || !current) return;
      if (current.left && current.left.length) { counts.fallbacks++; playUrl(current.left); } else { counts.failed++; endLine(SPEECH.failHoldS); }
    });
  }

  function tick(dt) {
    const s = Math.max(0, Number(dt) || 0);
    path.tick(s);
    radius += (radiusFor(depth()) - radius) * Math.min(1, s * 0.5);   // closer as the session deepens, never a jump
    if (!on) return;
    if (speaking) {
      lineT += s;
      if (lineT > SPEECH.lineMaxS) { try { el.pause(); } catch (e) { /* ignore */ } endLine(); }
      return;
    }
    wait -= s;
    if (wait <= 0) startLine();
  }

  /** The whisper's rig-space point now (the space reads it every frame). */
  function where(out) {
    path.point(out);
    out.x = pose.x + (out.x - pose.x) * radius;
    out.y = pose.y + (out.y - pose.y) * radius;
    out.z = pose.z + (out.z - pose.z) * radius;
    return out;
  }

  function setOn(v) {
    const next = !!v;
    if (next === on) return on;
    on = next;
    if (on) { if (!speaking) wait = Math.min(wait, SPEECH.firstS); }
    else if (speaking) setTimeout(() => { if (!on) { try { el.pause(); } catch (e) { /* ignore */ } endLine(SPEECH.firstS); } }, 600);
    return on;
  }

  function setVoice(key) {
    const i = voices.findIndex((v) => v.key === key);
    if (i < 0 || i === vi) return voices[vi].key;
    vi = i;
    lastKey = null;
    if (speaking) { try { el.pause(); } catch (e) { /* ignore */ } endLine(1.2); }   // the new voice speaks soon
    else wait = Math.min(wait, 1.2);
    return voices[vi].key;
  }

  return {
    setOn, setVoice, tick, where,
    stepVoice(dir) { return setVoice(voices[(((vi + (dir < 0 ? -1 : 1)) % voices.length) + voices.length) % voices.length].key); },
    get voice() { return voices[vi]; },
    voices,
    get speaking() { return speaking; },
    get radius() { return radius; },
    stats: () => ({ on, voice: voices[vi].key, voices: voices.map((v) => v.key), speaking, wait: +wait.toFixed(2), radius: +radius.toFixed(3),
      blocksLeft, side: path.side, ...counts }),
    dispose() {
      on = false;
      try { el.pause(); el.removeAttribute('src'); } catch (e) { /* ignore */ }
      try { if (src) src.disconnect(); } catch (e) { /* ignore */ }
    },
  };
}
