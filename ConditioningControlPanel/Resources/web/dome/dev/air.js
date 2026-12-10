/* ============================================================================
 * dome/dev/air.js - lane B's bench for the dome's air (never loaded by the
 * desktop app, and not part of the dome page lane A builds).
 *
 * It stands in for what lane A's page provides: a renderer, a scene, the DtRH
 * headset session (engine/xr/session.js, imported where it sits) with a nav
 * that does nothing, createDome(), the `world` group the tilt turns, the "via
 * Scrolller" line (engine/xr/credit.js) and a small `media` that reads the kit
 * server's manifest. It mounts only ../air/index.js. Keys fake the other lanes'
 * events so the emulator probe can drive everything:
 *
 *   F focus a fake tile ahead (toggle)   D dim 0 / 0.64     [ ] depth -/+ 0.1
 *   arrows: a stick flick on the right hand, and the swap / page lane A would emit
 *   B a beat (strength 1)   P pop the bubble nearest the gaze   1-8 fire a payload
 *   O next floor look       T next tilt step                    S surface
 *
 * URL knobs: prefer=remote|local|any (which media the stand-in hands out first,
 * default remote), depth=<0..1> (start depth), arc=0 (hold the depth arc),
 * plus the switches' own off= and opt=. Wave 2: warm=0 mounts the effects
 * without their warm-up (to measure what a first use costs without it), and the
 * bench keeps the last 900 frame intervals (bench.frames, ms, with a marker
 * list bench.marks) so the probe can compare the frames round a spiral.
 * Wave 5: preset=<id> sets dome.preset before the air mounts (DtRH's pack of
 * that id with its palette from core/palette.js; censored, which has no pack,
 * takes the CCP default words), the clear colour follows the palette's ink,
 * and bench.preset(id) sends a later pick the way lane P's page does
 * (dome.emit('preset', preset, { first: false })). words=default is gone: the
 * words now come with the preset.
 * ==========================================================================*/

import * as THREE from 'three';
import { xr, installXR, installDebug, readKnobs, probeHeadset } from '../../dtrh/engine/xr/session.js';
import * as kit from '../../dtrh/engine/xr/ui/index.js';
import { installXrCredit } from '../../dtrh/engine/xr/credit.js';
import { routeRemote } from '../../dtrh/webhost/remoteMedia.js';
import { createDome, ROOM, TILT_STEPS } from '../core/state.js';
import { PALETTES, paletteFor, hexNumber } from '../core/palette.js';
import { PACKS, packById } from '../../dtrh/webhost/packs.js';
import { CCP_DEFAULT_POOL } from '../air/words.js';

const params = new URLSearchParams(location.search);
/** A stand-in for lane P's preset of an id (the contract shape of BRIEF-W5). */
function benchPreset(id) {
  const pid = PALETTES[id] ? id : 'trance';
  const pack = PACKS.some((p) => p.id === pid) ? packById(pid) : null;
  return { id: pid, name: pack ? pack.name : pid, blurb: '', niches: pack ? pack.niches.slice() : ['censored', 'beta', 'hypno'],
    words: pack ? pack.words.slice() : CCP_DEFAULT_POOL.slice(), veil: pack ? { ...pack.veil } : null,
    voice: pack ? pack.voice || null : null, station: pack ? pack.station || null : 'trance', palette: paletteFor(pid) };
}
const prefer = params.get('prefer') || 'remote';
const bench = window.__domeAirBench = { ready: false, errors: [], log: [] };
const note = (m) => { bench.log.push(String(m)); if (bench.log.length > 60) bench.log.shift(); };
window.addEventListener('error', (e) => bench.errors.push(String(e.message || e)));
window.addEventListener('unhandledrejection', (e) => bench.errors.push(String((e.reason && e.reason.message) || e.reason)));

// ---- the media stand-in: the kit manifest, Scrolller routed through the same-origin pass-through ----
async function makeMedia() {
  let m = { images: [], videos: [] };
  try { m = await (await fetch('/__media/manifest.json')).json(); } catch (e) { note('manifest: ' + e.message); }
  const routed = routeRemote(m);
  const local = (u) => (u.startsWith('https://ccp.assets/') ? '/__media/' + u.slice('https://ccp.assets/'.length) : u);
  const items = [];
  const add = (e, video) => items.push({ id: e.name + '#' + items.length, kind: video ? 'video' : (/\.gif$/i.test(e.name) ? 'gif' : 'still'),
    url: local(e.url), posterUrl: null, remote: /^online/.test(e.name) });
  for (const e of routed.images) add(e, false);
  for (const e of routed.videos) add(e, true);
  const out = new Set();
  return {
    items,
    async pick({ kind = 'any', count = 1 } = {}) {
      let pool = items.filter((it) => (kind === 'any' || it.kind === kind) && !out.has(it.id));
      if (!pool.length && kind === 'gif') pool = items.filter((it) => it.kind === 'still');
      const first = pool.filter((it) => prefer === 'any' || (prefer === 'remote') === it.remote);
      const from = first.length ? first : pool;
      const picks = [];
      for (let i = 0; i < count && from.length; i++) picks.push(from.splice((Math.random() * from.length) | 0, 1)[0]);
      for (const p of picks) out.add(p.id);
      return picks;
    },
    release(id) { out.delete(id); },
    stats: () => ({ items: items.length, remote: items.filter((i) => i.remote).length, out: out.size }),
  };
}

async function boot() {
  const canvas = document.getElementById('air-canvas');
  const renderer = new THREE.WebGLRenderer({ canvas, antialias: true });
  renderer.setPixelRatio(1);
  renderer.setSize(window.innerWidth, window.innerHeight, false);
  renderer.setClearColor(0x07040b, 1);
  const scene = new THREE.Scene();
  const camera = new THREE.PerspectiveCamera(70, window.innerWidth / window.innerHeight, 0.05, 200);
  camera.position.set(0, ROOM.centreY, 0);
  camera.lookAt(0, ROOM.centreY - 0.6, -4);
  const world = new THREE.Group();
  world.name = 'dome-world';
  scene.add(world);

  const dome = createDome({ depth: params.has('depth') ? Math.min(1, Math.max(0, Number(params.get('depth')))) : undefined });
  if (params.get('arc') === '0') dome.setDepth(dome.depth);
  if (params.has('preset')) dome.preset = benchPreset(params.get('preset'));
  let clear = hexNumber(dome.preset ? dome.preset.palette.ink : '#07040b');
  renderer.setClearColor(clear, 1);
  bench.preset = (id) => { const p = benchPreset(id); dome.preset = p; clear = hexNumber(p.palette.ink); renderer.setClearColor(clear, 1); dome.emit('preset', p, { first: false }); return p.id; };
  const media = await makeMedia();
  note('media ' + JSON.stringify(media.stats()));

  const knobs = readKnobs(location.search);
  const dbg = installDebug(knobs);
  let core = null;
  if (await probeHeadset()) {
    core = installXR({ renderer, scene, camera, nav: { mount() {}, getSpeed: () => 0 }, canvas, dbg, knobs: { ...knobs, vig: false },
      getSpeed: () => 0, onStart: () => renderer.setClearColor(clear, 1), onEnd: () => {} });
    installXrCredit({ THREE, kit, xr });
  } else note('no immersive-vr: flat view only');

  // the head sits at ROOM.centreY above the floor: the rig is lifted once the first pose is known
  let lifted = false;
  // the tilt turns the world about the head (lane A does this behind a dip to dark; the bench just turns it)
  const pivot = new THREE.Vector3(0, ROOM.centreY, 0), _p = new THREE.Vector3();
  dome.on('tilt', () => {
    world.rotation.set(dome.tiltRad, 0, 0);
    _p.copy(pivot).applyEuler(world.rotation);
    world.position.copy(pivot).sub(_p);
  });

  const mod = await import('../air/index.js');
  const air = await mod.mount({ THREE, renderer, scene, world, xr, dome, media,
    effectsOptions: params.get('warm') === '0' ? { warm: false } : null });
  // the subliminals the page would snap on (counts only; the bench never keeps a word)
  bench.subliminals = 0;
  dome.on('subliminal', () => { bench.subliminals++; });

  // ---- keys ----
  let focusOn = false, dimOn = false;
  const fakeFocus = () => {
    const d = new THREE.Vector3(0, 0.25, -1).normalize();
    return { id: 'bench-tile', kind: 'still', dir: { x: d.x, y: d.y, z: d.z }, distance: ROOM.heroDistance, pinned: true, media: null };
  };
  const keys = {
    f: () => { focusOn = !focusOn; dome.setFocus(focusOn ? fakeFocus() : null); },
    d: () => { dimOn = !dimOn; dome.setDim(dimOn ? 0.64 : 0); },
    '[': () => dome.setDepth(Math.round((dome.depth - 0.1) * 10) / 10),
    ']': () => dome.setDepth(Math.round((dome.depth + 0.1) * 10) / 10),
    b: () => dome.emit('beat', { strength: 1 }),
    p: () => air.api && air.api.popNearestGaze('ray', 'right'),
    o: () => air.api && air.api.cycleFloor(),
    t: () => dome.setTilt((dome.tiltStep + 1) % (TILT_STEPS + 1)),
    s: () => dome.surface(),
  };
  const stick = { ArrowLeft: 'left', ArrowRight: 'right', ArrowUp: 'up', ArrowDown: 'down' };
  window.addEventListener('keydown', (e) => {
    const k = e.key.length === 1 ? e.key.toLowerCase() : e.key;
    if (stick[k]) {
      const dir = stick[k];
      dome.emit('stick', { hand: 'right', dir });
      if (dir === 'left' || dir === 'right') dome.emit('swap', { id: 'bench-tile', dir });
      else dome.emit('page', { origin: { x: 0, y: 0, z: -1 } });
    } else if (/^[1-8]$/.test(k)) {
      if (air.api) air.api.fire(air.api.payloads[Number(k) - 1], 'bench');
    } else if (keys[k]) keys[k]();
  });

  // ---- the loop (lane A's boot does the same: beginFrame, tick, afterNav, render through the head) ----
  const clock = new THREE.Clock();
  const frames = new Float32Array(900);
  let frameN = 0, lastT = 0;
  bench.marks = [];
  bench.mark = (name) => { bench.marks.push({ name, at: frameN }); if (bench.marks.length > 40) bench.marks.shift(); return frameN; };
  /** Frame intervals (ms) from frame index a to b (absolute counts; the ring keeps the last 900). */
  bench.framesBetween = (a, b) => { const out = []; for (let i = Math.max(a, frameN - 900); i < Math.min(b, frameN); i++) out.push(Math.round(frames[i % 900] * 10) / 10); return out; };
  Object.defineProperty(bench, 'frameN', { get: () => frameN });
  renderer.setAnimationLoop((time) => {
    const tNow = performance.now();
    if (lastT) { frames[frameN % 900] = tNow - lastT; frameN++; }
    lastT = tNow;
    const raw = clock.getDelta();
    const dt = Math.min(raw, 0.05);
    const presenting = !!(core && core.presenting);
    if (presenting) {
      core.beginFrame(time, raw);
      if (!lifted && xr.head.position.lengthSq() > 0) {
        xr.rig.position.y = ROOM.centreY - xr.head.position.y;
        lifted = true;
        note('rig lifted by ' + xr.rig.position.y.toFixed(2) + ' m (head at ' + xr.head.position.y.toFixed(2) + ' in the local space)');
      }
    }
    dome.tick(dt);
    if (presenting) { core.afterNav(dt); renderer.render(scene, xr.head); }
    else renderer.render(scene, camera);
  });
  window.addEventListener('resize', () => {
    if (core && core.presenting) return;
    renderer.setSize(window.innerWidth, window.innerHeight, false);
    camera.aspect = window.innerWidth / window.innerHeight;
    camera.updateProjectionMatrix();
  });

  Object.assign(bench, { THREE, xr, core, dome, world, air, media, renderer, scene, camera, ready: true });
}

boot().catch((e) => { bench.errors.push('boot: ' + (e && (e.stack || e.message) || e)); console.error(e); });
