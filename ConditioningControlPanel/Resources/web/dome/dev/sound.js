/* ============================================================================
 * dome/dev/sound.js - lane C's test bench for the sound and the menu.
 *
 * Lane A builds the real page; this bench stands in for it just enough to
 * mount dome/sound/index.js and dome/menu/index.js with the shared contract
 * (dome/core/state.js): a renderer, a scene, the DtRH session (a stand-in nav
 * that never moves the rig), createDome(), a `world` group and a small
 * stand-in for lane A's media picker reading the kit server's manifest.
 *
 * In the room: a dark shell, a few real Scrolller pictures on an arc (with the
 * "via Scrolller" line from dtrh/engine/xr/credit.js) and one muted <video>
 * from the kit server's media, which is what `focus.media` hands the sound
 * lane. The keyboard and window.__domeDev fake what lane A will send:
 *
 *   Q / P        the left / right lower face button ('a', X on the left)
 *   W A S D      left stick flicks      arrows   right stick flicks
 *   Z / M        hold the left / right grip (both for 1.2 s surfaces)
 *   F / G        focus the video tile / release it
 *   B            a bubble pop at a random point     N  a swap     H  a page turn
 * ==========================================================================*/

import * as THREE from 'three';
import { xr, installXR, installDebug, readKnobs, probeHeadset } from '../../dtrh/engine/xr/session.js';
import * as kit from '../../dtrh/engine/xr/ui/index.js';
import { installXrCredit } from '../../dtrh/engine/xr/credit.js';
import { sourceCredit } from '../../dtrh/shared/sourceCredit.js';
import { createDome, ROOM } from '../core/state.js';

const logEl = document.getElementById('bench-log');
const lines = [];
function log(s) { lines.push(String(s)); while (lines.length > 14) lines.shift(); if (logEl) logEl.textContent = lines.join('\n'); }

// ---- the stand-in for lane A's media picker (contract: pick({ kind, count }) and release(id)) ----
async function makeMedia() {
  let mf = { images: [], videos: [] };
  try { mf = await (await fetch('/__media/manifest.json')).json(); } catch (e) { log('no media manifest'); }
  const urlOf = (u) => (u.startsWith('https://ccp.assets/') ? '/__media/' + u.slice('https://ccp.assets/'.length) : '/__remote/' + encodeURIComponent(u));
  const items = [];
  (mf.images || []).forEach((e, i) => items.push({ id: 'i' + i, kind: /\.gif$/i.test(e.name) ? 'gif' : 'still', url: urlOf(e.url), posterUrl: null, remote: /^online\d+:/.test(e.name) }));
  (mf.videos || []).forEach((e, i) => items.push({ id: 'v' + i, kind: 'video', url: urlOf(e.url), posterUrl: null, remote: /^online\d+:/.test(e.name) }));
  return {
    items,
    async pick({ kind = 'any', count = 1, remote = null } = {}) {
      const pool = items.filter((m) => (kind === 'any' || m.kind === kind) && (remote == null || m.remote === remote));
      for (let i = pool.length - 1; i > 0; i--) { const j = Math.floor(Math.random() * (i + 1)); [pool[i], pool[j]] = [pool[j], pool[i]]; }
      return pool.slice(0, Math.max(0, count | 0));
    },
    release() {},
  };
}

const renderer = new THREE.WebGLRenderer({ antialias: true });
renderer.setPixelRatio(1);
renderer.setSize(window.innerWidth, window.innerHeight);
renderer.outputColorSpace = THREE.SRGBColorSpace;
document.body.appendChild(renderer.domElement);
const scene = new THREE.Scene();
scene.background = new THREE.Color(0x05020a);
const camera = new THREE.PerspectiveCamera(70, window.innerWidth / window.innerHeight, 0.05, 200);
camera.position.set(0, ROOM.centreY, 0);
const world = new THREE.Group();
world.name = 'dome-world';
scene.add(world);
const dome = createDome();

// a plain dark shell so frames are not a black void (not the dome's backdrop, which is lane A's)
const shell = new THREE.Mesh(new THREE.SphereGeometry(ROOM.shellRadius, 32, 16), new THREE.MeshBasicMaterial({ color: 0x160a22, side: THREE.BackSide }));
shell.position.y = ROOM.centreY;
world.add(shell);

const media = await makeMedia();
log(`media: ${media.items.length} items, ${media.items.filter((m) => m.remote).length} Scrolller`);

// real Scrolller pictures on an arc in front, the credit with them
const loader = new THREE.TextureLoader();
const stills = await media.pick({ kind: 'still', count: 5, remote: true });
stills.forEach((m, i) => {
  const az = (-36 + i * 18) * Math.PI / 180, el = (8 + (i % 2) * 10) * Math.PI / 180, r = ROOM.tileFar - 0.4;
  const tex = loader.load(m.url, (t) => {
    const a = (t.image.width || 1) / (t.image.height || 1);
    plane.scale.set(Math.min(1.6, a), Math.min(1, 1 / a), 1);
  });
  tex.colorSpace = THREE.SRGBColorSpace;
  const plane = new THREE.Mesh(new THREE.PlaneGeometry(2.2, 2.2), new THREE.MeshBasicMaterial({ map: tex }));
  plane.position.set(r * Math.cos(el) * Math.sin(az), ROOM.centreY + r * Math.sin(el), -r * Math.cos(el) * Math.cos(az));
  plane.lookAt(0, ROOM.centreY, 0);
  world.add(plane);
});
if (stills.length) sourceCredit.hold('dome-sound-bench');

// the focus video: one muted <video> from the kit server's media, Scrolller first
const vids = (await media.pick({ kind: 'video', count: 1, remote: true })).concat(await media.pick({ kind: 'video', count: 1, remote: false }));
let video = null, videoPlane = null;
if (vids[0]) {
  video = document.createElement('video');
  video.muted = true; video.loop = true; video.playsInline = true; video.crossOrigin = 'anonymous'; video.preload = 'auto';
  video.src = vids[0].url;
  const vt = new THREE.VideoTexture(video);
  vt.colorSpace = THREE.SRGBColorSpace;
  videoPlane = new THREE.Mesh(new THREE.PlaneGeometry(2.4, 1.5), new THREE.MeshBasicMaterial({ map: vt }));
  videoPlane.position.set(0, ROOM.centreY + 0.3, -ROOM.heroDistance);
  videoPlane.visible = false;
  world.add(videoPlane);
  if (vids[0].remote) sourceCredit.hold('dome-sound-bench-video');
  video.play().catch(() => {});
  log(`video: ${vids[0].remote ? 'Scrolller' : 'library'}`);
}

// ---- the session ----
const knobs = readKnobs(location.search);
const dbg = installDebug(knobs);
let core = null;
if (await probeHeadset()) {
  core = installXR({ renderer, scene, camera, nav: { mount() {} }, canvas: renderer.domElement, dbg, knobs, getSpeed: () => 0 });
  installXrCredit({ THREE, kit, xr });
  log('session ready: press Enter VR');
} else log('no immersive-vr here: the bench needs the emulator or a headset');
xr.on('button', (e) => dome.emit('button', { hand: e.hand, name: e.name, pressed: e.pressed }));
let placed = false;
xr.on('start', () => { placed = false; });
xr.on('frame', () => {
  if (!placed) { placed = true; world.position.y = xr.head.position.y - ROOM.centreY; }   // the eye at the dome centre
});

// ---- the modules under test ----
const mounted = {};
for (const [name, path] of [['sound', '../sound/index.js'], ['menu', '../menu/index.js']]) {
  try {
    const m = await import(path);
    mounted[name] = await m.mount({ THREE, renderer, scene, world, xr, dome, media });
    log(`mounted ${name}`);
  } catch (e) { log(`skipped ${name}: ${e && e.message}`); }
}

// ---- fake lane A input ----
const press = (hand, name) => { dome.emit('button', { hand, name, pressed: true }); dome.emit('button', { hand, name, pressed: false }); };
const stick = (hand, dir) => dome.emit('stick', { hand, dir });
const grip = (hand, on) => dome.emit('button', { hand, name: 'grip', pressed: !!on });
function focus() {
  if (!video) return false;
  const d = new THREE.Vector3(0, 0.3, -ROOM.heroDistance).normalize();
  videoPlane.visible = true;
  dome.setFocus({ id: 'bench-video', kind: 'video', dir: { x: d.x, y: d.y, z: d.z }, distance: ROOM.heroDistance, pinned: false, media: video });
  return true;
}
function unfocus() { if (videoPlane) videoPlane.visible = false; dome.setFocus(null); }
function pop() {
  const az = (Math.random() * 2 - 1) * Math.PI * 0.6, r = ROOM.bubbleNear + Math.random() * (ROOM.bubbleFar - ROOM.bubbleNear);
  const point = { x: r * Math.sin(az), y: ROOM.centreY + (Math.random() - 0.3) * 0.8, z: -r * Math.cos(az) };
  dome.emit('pop', { point, payload: 'none', by: 'self', hand: null });
  return point;
}
const swap = () => dome.emit('swap', { id: 'bench-video', dir: 'right' });
const page = () => dome.emit('page', { origin: { x: 0, y: 0, z: -1 } });
const keys = {
  KeyQ: () => press('left', 'a'), KeyP: () => press('right', 'a'),
  KeyW: () => stick('left', 'up'), KeyS: () => stick('left', 'down'), KeyA: () => stick('left', 'left'), KeyD: () => stick('left', 'right'),
  ArrowUp: () => stick('right', 'up'), ArrowDown: () => stick('right', 'down'), ArrowLeft: () => stick('right', 'left'), ArrowRight: () => stick('right', 'right'),
  KeyF: focus, KeyG: unfocus, KeyB: pop, KeyN: swap, KeyH: page,
};
window.addEventListener('keydown', (e) => {
  if (e.repeat) return;
  if (e.code === 'KeyZ') return grip('left', true);
  if (e.code === 'KeyM') return grip('right', true);
  const f = keys[e.code];
  if (f) { e.preventDefault(); f(); }
});
window.addEventListener('keyup', (e) => { if (e.code === 'KeyZ') grip('left', false); if (e.code === 'KeyM') grip('right', false); });

window.__domeDev = {
  dome, xr, media, mounted, world, renderer,
  press, stick, grip, focus, unfocus, pop, swap, page,
  state: () => ({
    presenting: xr.presenting, depth: dome.depth, dim: dome.dim, menuHand: dome.menuHand, tilt: dome.tiltStep, surfacing: dome.surfacing,
    focus: dome.focus ? { id: dome.focus.id, kind: dome.focus.kind } : null,
    menu: mounted.menu && mounted.menu.state ? { open: mounted.menu.state.open, hand: mounted.menu.state.hand, row: mounted.menu.state.row, alpha: mounted.menu.alpha } : null,
    sound: mounted.sound && mounted.sound.stats ? mounted.sound.stats() : null,
  }),
};

// ---- the frame loop ----
let last = performance.now();
renderer.setAnimationLoop((time) => {
  const now = performance.now();
  const raw = (now - last) / 1000;
  last = now;
  const dt = Math.min(raw, 0.05);
  const presenting = !!(core && core.presenting);
  if (presenting) core.beginFrame(time, raw);
  dome.tick(dt);
  if (presenting) core.afterNav(dt);
  renderer.render(scene, presenting ? xr.head : camera);
});
window.addEventListener('resize', () => {
  if (xr.presenting) return;
  renderer.setSize(window.innerWidth, window.innerHeight);
  camera.aspect = window.innerWidth / window.innerHeight;
  camera.updateProjectionMatrix();
});
