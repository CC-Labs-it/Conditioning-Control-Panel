/* ============================================================================
 * dome/cut/play/bubbleLook.js - the cut game's bubbles as round objects that
 * show their kind (round 2, lane SOLID; round 4, lane TARGETS).
 *
 *   createBubbles({ THREE, palette, cut?, ... })   the same call and the same
 *                                                  kit as dome/air/bubbles.js,
 *                                                  which it wraps (play/index.js
 *                                                  imports it from here)
 *
 * THE FACES ARE BACK, WITHOUT THE SQUARE. The owner saw a square round every
 * bubble in round 1. Its cause (lane SOLID's note): the Descent's film shader
 * (dtrh/engine/xr/field/bubbleMaterial.js) reads the face sprite and the glyph
 * from MIPMAPPED atlas textures inside a branch that covers a square; a read
 * inside a branch that only some pixels of a 2 x 2 quad take has no defined
 * mip level, and a phone GPU like the Quest's picks a level from garbage along
 * the branch's edge, so the atlas's blurred average draws a faint square. Round
 * 2 switched both reads off. Round 4 keeps the shader as it is and removes the
 * mips instead: this kit's own sprite atlas and glyph atlas (both made per kit,
 * nothing else reads them) are set to one level, no mipmaps, linear filtering
 * both ways. With one level there is no level to choose, so the derivatives
 * along the branch's edge choose nothing and the read is the same on every GPU.
 * The faces are DtRH's 256 px sprites in a padded atlas, about 60 to 90 pixels
 * across on the Quest at four metres, so one level costs little shimmer.
 *
 * EACH BUBBLE WEARS ITS KIND (targetLook.js KIND_ROW onto dome/air/kinds.js):
 * the DtRH sprite of the bubble that does the same thing, its tint, its glyph,
 * the spiral's face turning. A bubble's kind comes from the contract's
 * cut.live.bubbles (matched by place), else from the 'spawn' event if it
 * carries one, else (the round 3 play lane, which deals no kinds) the four in
 * rotation. play/index.js writes the bubbles each frame; fill() then rewrites
 * each live slot's face cell, face turn, glyph and tint by its kind, keeping
 * the brightness index.js gave it (its ripening on the kick).
 *
 * A HIT (listen(cut), 'pop' with its point): the film bursts from the hit
 * point into droplets (small soap films of the same shader in the mesh's free
 * slots, no draw call), flying out across the film from the hit and away from
 * the player; the face flares in the kind's colour; the kind's own light
 * (cardFx.js burst: the whisper's rising motes, the spiral's arms, the
 * glitch's streaks, the flash's star), gold and a second ring on a PERFECT.
 * If the play lane stops drawing a shot bubble at once, a ghost of it swells
 * and fades here (targetLook.js flareLook) in a free slot; if it keeps drawing
 * its own pop, that slot is flared instead. Without listen(cut) (the round 3
 * play lane) a pop is noticed as before (its pictures fly, or its film fades
 * from full) and bursts at the bubble's front.
 *
 * VOLUME (round 2, kept): inside a bubble float the cards it will throw (in
 * round 4 only the flash bubble has any), small solid cards of the deck
 * (cards.js, same draw), on a slow carousel at real depth.
 *
 * PASS 23 (lane BUBBLE), the owner: "the bubbles ... are super bad and plain
 * as 2d assets ... should be animated". Unless the knob bubble=flat asks for
 * the look above, the same instanced mesh wears bubbleShell.js (a ray-traced
 * ball with two walls, a wide rim, swimming film bands, a lamp crescent, a
 * wobble, a birth bounce and a breath on the beat, a tear at the hit), and a
 * child mesh (bubbleCore.js, one instanced draw) puts a solid charm inside
 * each live bubble in its kind (heart, coil, slabs, star) and lets a ring go
 * at each pop. Per-frame motion is shader math on uniforms (uClock, uSpin,
 * uBreath); the instance arrays upload only when a value in them changed.
 *
 * PASS 24 (lane BUBBLE), the owner in the headset: "pretty bad on the 3d
 * bubbles, the ring around them is quite big, also the bubbles are quite big
 * - the gliphs inside are big too and honestly pretty basic". In 3D fill()
 * now draws each live ball at bubbleShell.js SHELL.seenK (two thirds) of the
 * size index.js wrote (the HIT ball: its rules and sizes are untouched), holds
 * a shot ball at its own size while it tears (index.js asks for 1.4 to 1.7
 * times, which read as a big ring), and everything that hangs off the ball's
 * radius follows the seen ball: the charm (bubbleCore.js, smaller and with
 * its own life), the pop's ring (thin, ends at 1.28 of the ball inside 0.3 s),
 * the droplets, the ghost, the burst's light (LOOK.fxK), the flash's cards.
 *
 * What it reads of play/index.js, each frame, after index.js wrote the bubbles
 * (cards.js end() calls fill(), solidLink.js): the live bubbles in instance
 * slots 0..n-1 with their opacity in aLook.x and a stable per-bubble phase in
 * aLook.y, the free slots after them with opacity 0. Nothing is allocated per
 * frame; the records are pooled.
 * ==========================================================================*/

import { createBubbles as createDomeBubbles, SLOTS, LABEL, faceTurn } from '../../air/bubbles.js';
import { KIND_LOOKS, cellOf } from '../../air/kinds.js';
import { DROPLETS } from '../../../dtrh/engine/xr/field/droplets.js';
import { HULL } from '../../../dtrh/engine/xr/field/bubbleMaterial.js';
import { motionK } from '../../core/motion.js';
import { linkOf } from './solidLink.js';
import { DECK } from './deck.js';
import { KINDS, KIND_ROW, TARGET, flareLook } from './targetLook.js';
import { bubbleKnob, createShellMaterial, breathAt, SHELL, popSwellAt } from './bubbleShell.js';
import { createCores, CORE, PART, ringLook } from './bubbleCore.js';

export { SLOTS };
export { bubbleKnob };

export const LOOK = Object.freeze({
  innerScale: 0.4,        // an inner card's half diagonal as a part of the film's radius
  ringK: 0.32,            // the carousel's radius, a part of the film's radius
  spinHz: 0.1,            // one turn of the carousel in about 10 s
  yawRad: 0.5,            // how far each inner card turns as it goes round (its side shows)
  innerGlow: 0.35,
  dropCap: 32,            // droplets alive at once
  dropSpin: 1.6,          // a droplet's own wobble (film phase drift a second)
  dropsPerHit: 9,         // droplets a shot bubble breaks into at full motion (a PERFECT half as many again)
  matchM: 0.6,            // a slot this near a live bubble of the contract's list is that bubble
  // pass 24 (BUBBLE), 3D only: the burst's light (cardFx.js burst, not this lane's file) opens its ring to 2.1 times the
  // radius it is given, so it is given this share of the seen ball's and its ring ends at 1.3 times the ball
  fxK: 0.62,
  innerScale3d: 0.27,     // the flash's cards inside the smaller ball: smaller, further out, clear of the star
  ringK3d: 0.46,
});

const CARD_DIAG = Math.hypot(DECK.hw, DECK.hh);   // the deck card's half diagonal (cards.js CARD)

/**
 * Where inner card k of m sits in its bubble, in the bubble's own frame (x right, y up, z toward the eye, metres):
 * { x, y, z, yaw, s } for a film of radius R at carousel angle spin. Pure.
 */
export function innerPlace(k, m, R, spin, out = { x: 0, y: 0, z: 0, yaw: 0, s: 0 }) {
  const th = spin + (k / Math.max(1, m)) * Math.PI * 2;
  out.x = Math.sin(th) * LOOK.ringK * R;
  out.z = Math.cos(th) * LOOK.ringK * R;
  out.y = (k - (m - 1) / 2) * 0.08 * R;
  out.yaw = LOOK.yawRad * Math.sin(th);
  out.s = (LOOK.innerScale * R) / CARD_DIAG;
  return out;
}

/** Pass 24 (BUBBLE): the size written for a live 3D ball whose hit ball has size w. Pure. */
export function seenSize(w) { return Number(w) * SHELL.seenK; }

/** The droplets one pop lets go (round 2, a pop seen from far): the Descent's count, 0.6 of it at low, none at 0. */
export function dropletCount(m) {
  if (!(m > 0)) return 0;
  return m >= 0.999 ? DROPLETS.perPop : Math.ceil(DROPLETS.perPop * 0.6);
}
/** The droplets a SHOT bubble breaks into: more than a pop seen from far, half as many again on a PERFECT. */
export function hitDropletCount(m, onBeat) {
  if (!(m > 0)) return 0;
  const n = LOOK.dropsPerHit * (onBeat ? 1.5 : 1);
  return Math.round(m >= 0.999 ? n : n * 0.6);
}

/** The atlas cell, glyph and payload row a game kind shows (kinds.js). */
export function faceOf(kind) {
  const row = KIND_ROW[kind] || 'flash';
  return { row, cell: Math.max(0, cellOf(row)), label: KIND_LOOKS[row] ? KIND_LOOKS[row].label : '', spin: !!(KIND_LOOKS[row] && KIND_LOOKS[row].spin) };
}

/** One level, no mipmaps, linear both ways: a read inside a branch then has no level to get wrong. */
export function oneLevel(THREE, tex) {
  if (!tex) return;
  tex.generateMipmaps = false;
  tex.minFilter = THREE.LinearFilter;
  tex.magFilter = THREE.LinearFilter;
  tex.needsUpdate = true;
}

export function createBubbles(opts) {
  const { THREE } = opts;
  const kit = createDomeBubbles(opts);
  const U = kit.uniforms;
  // the faces and glyphs, read from one-level atlases (see above), on once the sprites have loaded
  oneLevel(THREE, kit.sprites && kit.sprites.texture);
  oneLevel(THREE, kit.glyphs && kit.glyphs.texture);
  U.uLabelOn.value = LABEL.alpha;

  const geo = kit.mesh.geometry;
  const A = { bub: geo.getAttribute('aBub'), look: geo.getAttribute('aLook'), tint: geo.getAttribute('aTint'), label: geo.getAttribute('aLabel') };

  // ---- pass 23 (BUBBLE): the ball in 3D, unless bubble=flat (the pass 22 look, for comparison) -------------------
  const mode = opts.bubble === 'flat' || opts.bubble === '3d' ? opts.bubble : bubbleKnob(opts.params);
  const solid3d = mode !== 'flat';
  let shellMat = null, cores = null, aAnim = null, aHit = null;
  let hitW = null, outW = null;   // pass 24 (BUBBLE): per slot, the size index.js wrote and the size fill() wrote over it
  if (solid3d) {
    const nS = A.bub.count;
    aAnim = new THREE.InstancedBufferAttribute(new Float32Array(nS * 4), 4).setUsage(THREE.DynamicDrawUsage);
    aHit = new THREE.InstancedBufferAttribute(new Float32Array(nS * 4), 4).setUsage(THREE.DynamicDrawUsage);
    hitW = new Float32Array(nS); outW = new Float32Array(nS);
    for (let i = 0; i < nS; i++) aAnim.array[i * 4] = -99;   // no birth bounce until a bubble is seen
    geo.setAttribute('aAnim', aAnim);
    geo.setAttribute('aHit', aHit);
    shellMat = createShellMaterial(THREE, U);
    kit.mesh.material = shellMat;
    cores = createCores({ THREE, uniforms: U });
    kit.mesh.add(cores.mesh);                // the field adds the bubbles' mesh, and the objects inside come with it
    kit.cores = cores;
  }
  kit.bubbleMode = mode;
  kit.seenK = solid3d ? SHELL.seenK : 1;   // pass 24 (BUBBLE): the seen ball's share of the hit ball (index.js sizes its ripening ring by it)

  // ---- each kind's face, glyph and tone (the tones follow the preset) -------------------------------------------
  const FACES = {};
  for (const k of KINDS) {
    const f = faceOf(k);
    let lc = null;
    try { lc = f.label && kit.glyphs ? kit.glyphs.cellFor(f.label) : null; } catch (e) { lc = null; }
    FACES[k] = { ...f, labelCell: lc && lc.length === 4 ? lc.slice() : [0, 0, 0, 0] };
  }
  try { if (kit.glyphs) kit.glyphs.flush(); } catch (e) { /* no glyphs */ }
  const tone = {};
  function readTones() {
    const t = kit.tones();
    for (const k of KINDS) tone[k] = (t.kinds[FACES[k].row] || [1, 0.8, 0.9]).slice();
    tone.base = (t.kinds.flash || [1, 0.8, 0.9]).slice();
  }
  readTones();
  const baseSetPalette = kit.setPalette;
  kit.setPalette = (pal, instant) => { baseSetPalette(pal, instant); readTones(); };

  // ---- the bubbles this look has seen (pooled by phase) ---------------------------------------------------------
  const NR = 16;
  const recs = [];
  for (let i = 0; i < NR; i++) recs.push({ used: false, phase: 0, seen: 0, slot: -1, w0: 0, layers: [-1, -1, -1], nl: 0, popped: false, lastA: 0, x: 0, y: 0, z: 0, R: 0, tint: [1, 1, 1], kind: 'flash', kindSrc: '', flareAt: -1e9, born: 0, hx: 0, hy: 0, hz: 1 });
  const fresh = [];
  for (let i = 0; i < NR; i++) fresh.push(null);
  // ---- droplets and ghosts (pooled) -----------------------------------------------------------------------------
  const drops = [];
  for (let i = 0; i < LOOK.dropCap; i++) drops.push({ live: false, age: 0, x: 0, y: 0, z: 0, vx: 0, vy: 0, vz: 0, r: 0.02, phase: 0, tint: [1, 1, 1], born: 0 });
  const ghosts = [];
  for (let i = 0; i < 6; i++) ghosts.push({ live: false, age: 0, x: 0, y: 0, z: 0, R: 0.3, phase: 0, kind: 'flash', rec: null, covered: false, hx: 0, hy: 0, hz: 1, at: 0 });
  // pass 23 (BUBBLE): the pop's rings (one, two on a PERFECT), drawn by the objects' draw
  const rings = [];
  for (let i = 0; i < CORE.rings; i++) rings.push({ live: false, age: 0, x: 0, y: 0, z: 0, R: 0.3, tint: [1, 1, 1], gold: false });
  let beatAt = -1e9;
  const GOLD = [1, 0.86, 0.5];
  const spawns = [];
  for (let i = 0; i < 8; i++) spawns.push({ at: -1e9, x: 0, y: 0, z: 0, kind: '' });
  let spawnNext = 0;
  let seq = 0, rot = 0;
  const st = { fills: 0, bubbles: 0, inner: 0, pops: 0, hits: 0, beatHits: 0, drops: 0, dropsLive: 0, ghosts: 0, assigned: 0, unmatched: 0,
    kinds: { subliminal: 0, spiral: 0, glitch: 0, flash: 0 }, kindFrom: { live: 0, spawn: 0, rotation: 0, late: 0 }, listened: false };

  const inv = new THREE.Matrix4();
  const eyeW = new THREE.Vector3();
  const eye = { x: 0, y: 0, z: 0 };
  const P = { x: 0, y: 0, z: 0, yaw: 0, s: 0 };
  const C = { x: 0, y: 0, z: 0 }, cr = { x: 0, y: 0, z: 0 }, cu = { x: 0, y: 0, z: 0 };
  const _fl = { scale: 1, alpha: 1, bright: 1 };
  let lastClock = null, spin = 0, frame = 0, clock = 0;
  let drawScale = 1;   // a probe's preview of a bigger bubble (index.js sizes them; targetLook.js TARGET.bubbleR is the ask)
  let timeScale = 1;   // a probe's slow motion of this look's own clock (droplets, ghosts), never gameplay

  function recFor(phase) {
    for (const r of recs) if (r.used && r.phase === phase) return r;
    return null;
  }
  function freeRec() {
    let old = null;
    for (const r of recs) { if (!r.used) return r; if (!old || r.seen < old.seen) old = r; }
    return old;
  }

  // ---- hearing the game ------------------------------------------------------------------------------------------
  let heard = null, offs = [];
  /** Hear the game (the merge wires it: bubbleKit.solid.listen(cut), or createBubbles({ ..., cut })). */
  function listen(cut) {
    for (const o of offs) { try { o(); } catch (e) { /* ignore */ } }
    offs = [];
    heard = cut && typeof cut.on === 'function' ? cut : null;
    st.listened = !!heard;
    if (!heard) return () => {};
    offs.push(heard.on('pop', (e) => { if (e) onPop(e); }));
    offs.push(heard.on('spawn', (e) => {
      if (!e || !e.point) return;
      const s = spawns[spawnNext]; spawnNext = (spawnNext + 1) % spawns.length;
      s.at = clock; s.x = e.point.x; s.y = e.point.y; s.z = e.point.z; s.kind = KIND_ROW[e.kind] ? e.kind : '';
    }));
    if (solid3d) offs.push(heard.on('beat', () => { beatAt = clock; }));   // pass 23: the breath on the beat
    return () => listen(null);
  }

  /** A bubble was shot (the 'pop' event): its burst from the hit point, its flare, its droplets. */
  function onPop(e) {
    const pt = e.point || null;
    let best = null, bd = Infinity;
    if (pt) {
      for (const r of recs) {
        if (!r.used) continue;
        const d = Math.hypot(r.x - pt.x, r.y - pt.y, r.z - pt.z);
        if (d < bd && d < Math.max(0.6, r.R * 2.5)) { bd = d; best = r; }
      }
    }
    const kind = KIND_ROW[e.kind] ? e.kind : best ? best.kind : 'flash';
    if (best) {
      if (best.popped && clock - best.flareAt < 0.05) return;   // told twice
      best.popped = true; best.kind = kind;
      burstFrom(best.x, best.y, best.z, best.R, best.phase, kind, pt, !!e.onBeat, best);
    } else if (pt) {
      burstFrom(pt.x, pt.y, pt.z, 0.38 * (solid3d ? SHELL.seenK : 1) * HULL.filmR / 0.47, 0.5, kind, pt, !!e.onBeat, null);
    }
  }

  function burstFrom(x, y, z, R, phase, kind, pt, onBeat, rec) {
    const m = motionK();
    const link = linkOf(THREE);
    st.pops++; st.hits++; if (onBeat) st.beatHits++;
    if (st.kinds[kind] != null) st.kinds[kind]++;
    const tint = tone[kind] || tone.base;
    emitDrops(x, y, z, R, phase, tint, pt, hitDropletCount(m, onBeat));
    if (link.fx && typeof link.fx.burst === 'function') {
      // pass 24 (BUBBLE): in 3D the light is sized to the seen ball (LOOK.fxK), and noRing asks the burst for no ring of
      // its own (a patch request to cardFx.js: the ball's own thin ring is the pop's one ring)
      link.fx.burst({ x, y, z, R: solid3d ? R * LOOK.fxK : R, px: pt ? pt.x : null, py: pt ? pt.y : null, pz: pt ? pt.z : null, kind, tint, onBeat, m, eye, noRing: solid3d });
    }
    if (link.cards && typeof link.cards.notePop === 'function') link.cards.notePop(x, y, z);
    // the ghost: drawn here only while the play lane does not draw the shot bubble itself
    let g = null;
    for (const q of ghosts) { if (!q.live) { g = q; break; } if (!g || q.age > g.age) g = q; }
    g.live = true; g.age = 0; g.x = x; g.y = y; g.z = z; g.R = R; g.phase = phase; g.kind = kind; g.rec = rec; g.covered = false; g.at = clock;
    if (rec) rec.flareAt = clock;
    st.ghosts++;
    if (solid3d) {
      // pass 23 (BUBBLE): where the film tears from (the hit point, else the front), and the ring it lets go
      let hx = eye.x - x, hy = eye.y - y, hz = eye.z - z;
      if (pt) { const dx = pt.x - x, dy = pt.y - y, dz = pt.z - z; if (Math.hypot(dx, dy, dz) > 1e-4) { hx = dx; hy = dy; hz = dz; } }
      const hl = Math.hypot(hx, hy, hz) || 1;
      g.hx = hx / hl; g.hy = hy / hl; g.hz = hz / hl;
      if (rec) { rec.hx = g.hx; rec.hy = g.hy; rec.hz = g.hz; }
      ringAt(x, y, z, R, tint, false, 0);
      if (onBeat) ringAt(x, y, z, R, GOLD, true, -0.03);   // pass 24: both gone inside 0.3 s
      st.rings = (st.rings || 0) + (onBeat ? 2 : 1);
    }
  }

  function ringAt(x, y, z, R, tint, gold, age) {
    let q = null;
    for (const o of rings) { if (!o.live) { q = o; break; } if (!q || o.age > q.age) q = o; }
    q.live = true; q.age = age; q.x = x; q.y = y; q.z = z; q.R = Math.min(R, CORE.ringMaxR); q.gold = gold;
    q.tint[0] = Math.min(1, tint[0]); q.tint[1] = Math.min(1, tint[1]); q.tint[2] = Math.min(1, tint[2]);
  }

  /**
   * Droplets of film from the hit point: born on the film round the point (25 to 75 degrees from it), flying on
   * across the film away from it, outward, and away from the player; never toward the face.
   */
  function emitDrops(x, y, z, R, phase, tint, pt, n) {
    if (!n) return;
    const L = Math.hypot(x - eye.x, y - eye.y, z - eye.z) || 1;
    const ax = (x - eye.x) / L, ay = (y - eye.y) / L, az = (z - eye.z) / L;   // away from the player
    // the hit's direction from the middle (the front of the bubble when no point is known)
    let hx = -ax, hy = -ay, hz = -az;
    if (pt) { const dx = pt.x - x, dy = pt.y - y, dz = pt.z - z; const dl = Math.hypot(dx, dy, dz); if (dl > 1e-4) { hx = dx / dl; hy = dy / dl; hz = dz / dl; } }
    // two axes square to it
    let px = -hz, py = 0, pz = hx; if (Math.hypot(px, pz) < 1e-3) { px = 1; pz = 0; }
    const pl = Math.hypot(px, py, pz); px /= pl; py /= pl; pz /= pl;
    const qx = hy * pz - hz * py, qy = hz * px - hx * pz, qz = hx * py - hy * px;
    const m = Math.min(1, motionK());
    for (let i = 0; i < n; i++) {
      let d = null;
      for (const q of drops) { if (!q.live) { d = q; break; } if (!d || q.born < d.born) d = q; }
      const az2 = (i / n) * Math.PI * 2 + ((phase * 7.3 + i * 0.37) % 1) * 0.6;
      const th = (25 + 50 * ((i * 0.618 + phase) % 1)) * Math.PI / 180;
      const ca = Math.cos(az2), sa = Math.sin(az2), ct = Math.cos(th), stt = Math.sin(th);
      // the direction on the sphere: th from the hit, round it by az2
      const ox = hx * ct + (px * ca + qx * sa) * stt, oy = hy * ct + (py * ca + qy * sa) * stt, oz = hz * ct + (pz * ca + qz * sa) * stt;
      // on across the film away from the hit: the tangent pointing away from h
      let tx = ox * ct - hx, ty = oy * ct - hy, tz = oz * ct - hz;
      const tl = Math.hypot(tx, ty, tz) || 1; tx /= tl; ty /= tl; tz /= tl;
      d.x = x + ox * R; d.y = y + oy * R; d.z = z + oz * R;
      const j = 0.7 + ((i * 0.618 + phase) % 1) * 0.6;
      const across = DROPLETS.outMps * 2.2 * j * (0.5 + 0.5 * m), outw = DROPLETS.outMps * 0.8 * j, away = DROPLETS.awayMps * (0.7 + 0.6 * j);
      d.vx = tx * across + ox * outw + ax * away; d.vy = ty * across + oy * outw + ay * away + 0.05; d.vz = tz * across + oz * outw + az * away;
      // never toward the face
      const toward = -(d.vx * ax + d.vy * ay + d.vz * az);
      if (toward > 0) { d.vx += ax * toward * 1.2; d.vy += ay * toward * 1.2; d.vz += az * toward * 1.2; }
      d.r = Math.max(0.007, R * DROPLETS.sizeK * (0.8 + 0.6 * ((i * 0.31 + phase) % 1)));
      d.phase = (phase + i * 0.17) % 1;
      d.tint[0] = Math.min(1, tint[0]); d.tint[1] = Math.min(1, tint[1]); d.tint[2] = Math.min(1, tint[2]);
      d.age = 0; d.live = true; d.born = ++seq;
      st.drops++;
    }
  }

  /** The kind the contract's live list gives the bubble at r's place, or null. */
  function liveKind(r) {
    const live = heard && heard.live && heard.live.bubbles;
    if (!live || !(live.n > 0)) return null;
    let best = null, bd = LOOK.matchM;
    for (let i = 0; i < live.n; i++) {
      const b = live.list[i];
      if (!b || !b.pos) continue;
      const d = Math.hypot(b.pos.x - r.x, b.pos.y - r.y, b.pos.z - r.z);
      if (d < bd && KIND_ROW[b.kind]) { bd = d; best = b; }
    }
    return best ? best.kind : null;
  }
  /**
   * A new bubble's kind: from the contract's live list, else a recent 'spawn' near it, else the four in rotation. A
   * bubble whose kind did not come from the live list asks the list again each frame (the play lane may write the
   * list after this frame's fill), so at most its first frame, while it swells in from nothing, wears a stand-in.
   */
  function kindFor(r) {
    const lk = liveKind(r);
    if (lk) { st.kindFrom.live++; r.kindSrc = 'live'; return lk; }
    let sb = null, sd = LOOK.matchM;
    for (const s of spawns) {
      if (!s.kind || clock - s.at > 1.5) continue;
      const d = Math.hypot(s.x - r.x, s.y - r.y, s.z - r.z);
      if (d < sd) { sd = d; sb = s; }
    }
    if (sb) { st.kindFrom.spawn++; r.kindSrc = 'spawn'; return sb.kind; }
    st.kindFrom.rotation++;
    r.kindSrc = 'rotation';
    return KINDS[(rot++) % KINDS.length];
  }

  /** Write one slot's face, turn, glyph and tint by kind (bright: the brightness the play lane gave it). */
  function dress(slot, kind, phase, bright) {
    const look = A.look.array, tint = A.tint.array, lab = A.label.array;
    const F = FACES[kind] || FACES.flash;
    const o4 = slot * 4, o3 = slot * 3;
    look[o4 + 2] = F.cell;
    look[o4 + 3] = F.spin && !solid3d ? faceTurn(F.row, clock * Math.max(0.5, motionK()), phase) : 0;   // pass 23: no face turns in 3D
    const t = tone[kind] || tone.base;
    tint[o3] = Math.min(2, t[0] * bright); tint[o3 + 1] = Math.min(2, t[1] * bright); tint[o3 + 2] = Math.min(2, t[2] * bright);
    lab[o4] = F.labelCell[0]; lab[o4 + 1] = F.labelCell[1]; lab[o4 + 2] = F.labelCell[2]; lab[o4 + 3] = F.labelCell[3];
  }

  /**
   * Once a frame from cards.js end(), after play/index.js wrote this frame's bubbles: track them, dress each in its
   * kind, put each one's pictures inside it as small cards, notice a pop, and write the droplets and ghosts into the
   * free slots.
   */
  function fill(cards) {
    st.fills++; frame++;
    const link = linkOf(THREE);
    const pics = link.pictures;
    const bub = A.bub.array, look = A.look.array, tint = A.tint.array, lab = A.label.array;
    // the frame's step, from the bubble shader's own clock (index.js advances it by the frame's dt)
    const uclock = U.uTime.value;
    let dt = lastClock == null ? 0 : uclock - lastClock;
    if (dt < 0) dt += 4096;               // the clock wraps at 4096 s
    dt = (dt > 0 ? Math.min(0.1, dt) : 0) * timeScale;
    lastClock = uclock;
    clock += dt;
    const m = motionK();
    spin += dt * LOOK.spinHz * Math.PI * 2 * m;
    // the eye in the field (the mesh hangs in the field with no transform of its own)
    eyeW.copy(U.uOrigin.value);
    kit.mesh.updateWorldMatrix(true, false);
    inv.copy(kit.mesh.matrixWorld).invert();
    eyeW.applyMatrix4(inv);
    eye.x = eyeW.x; eye.y = eyeW.y; eye.z = eyeW.z;
    const bmax = Math.max(1e-3, tone.base[0], tone.base[1], tone.base[2]);

    // the live bubbles: slots 0..n-1 (index.js writes them first and clears the rest)
    let n = 0, nf = 0;
    const slots = look.length / 4;
    for (; n < slots; n++) {
      const a = look[n * 4];
      if (!(a > 0)) break;
      const ph = look[n * 4 + 1];
      let r = recFor(ph);
      r = r || null;
      const isNew = !r;
      if (isNew) {
        r = freeRec();
        r.used = true; r.phase = ph; r.nl = 0; r.popped = false; r.lastA = 0; r.flareAt = -1e9; r.born = clock; r.w0 = 0;
        if (nf < fresh.length) fresh[nf++] = r;
      }
      r.seen = frame; r.slot = n;
      r.x = bub[n * 4]; r.y = bub[n * 4 + 1]; r.z = bub[n * 4 + 2];
      if (solid3d) {
        // pass 24 (BUBBLE): the seen ball is SHELL.seenK of the hit ball index.js wrote; a shot ball keeps the size it
        // had at rest and swells only a little as it tears (index.js writes 1.38 to 1.68 times for its pop). A slot
        // that still holds what fill() wrote last was not rewritten this frame: its hit size is the one kept.
        let wv = bub[n * 4 + 3];
        if (wv === outW[n] && hitW[n] > 0) wv = hitW[n];
        else { if (drawScale !== 1) wv *= drawScale; hitW[n] = wv; }
        if (!r.popped) r.w0 = wv;
        else wv = (r.w0 > 0 ? r.w0 : wv / 1.5) * popSwellAt((clock - r.flareAt) / SHELL.tearS);
        bub[n * 4 + 3] = wv * SHELL.seenK;
        outW[n] = bub[n * 4 + 3];
      } else if (drawScale !== 1) bub[n * 4 + 3] *= drawScale;
      r.R = HULL.filmR * bub[n * 4 + 3];
      if (isNew) r.kind = kindFor(r);
      else if (r.kindSrc !== 'live' && heard && !r.popped) { const lk = liveKind(r); if (lk) { r.kind = lk; r.kindSrc = 'live'; st.kindFrom.late++; } }
      // the brightness the play lane gave it (its tint is the flash tone times that), worn in its own kind's tone
      const bright = Math.max(tint[n * 3], tint[n * 3 + 1], tint[n * 3 + 2]) / bmax;
      dress(n, r.kind, ph, bright);
      if (solid3d) {   // pass 23 (BUBBLE): its age (the birth bounce), its tear, where the tear starts, an object inside
        const an = aAnim.array, hi = aHit.array, o4 = n * 4;
        an[o4] = r.born; an[o4 + 1] = r.popped ? r.flareAt : 0; an[o4 + 2] = r.popped ? 1 : 0;
        hi[o4] = r.hx; hi[o4 + 1] = r.hy; hi[o4 + 2] = r.hz; hi[o4 + 3] = r.popped ? 0 : 1;
      }
      // a shot bubble the play lane still draws (its own pop): flared in its kind's colour while the ghost would be
      if (r.popped && clock - r.flareAt < TARGET.flareS) {
        flareLook((clock - r.flareAt) / TARGET.flareS, m, _fl);
        const t = tone[r.kind] || tone.base;
        const o3 = n * 3;
        tint[o3] = Math.min(2, Math.max(tint[o3], t[0] * _fl.bright)); tint[o3 + 1] = Math.min(2, Math.max(tint[o3 + 1], t[1] * _fl.bright)); tint[o3 + 2] = Math.min(2, Math.max(tint[o3 + 2], t[2] * _fl.bright));
      }
      r.tint[0] = Math.min(1, tint[n * 3]); r.tint[1] = Math.min(1, tint[n * 3 + 1]); r.tint[2] = Math.min(1, tint[n * 3 + 2]);
      // without the game's events (round 3's play lane): the pop is noticed, its pictures fly or its film fades from full
      if (!heard) {
        let flew = false;
        for (let k = 0; k < r.nl; k++) if (cards && cards.flying && cards.flying.has(r.layers[k])) flew = true;
        if (!r.popped && (flew || (r.lastA >= 0.98 && a < r.lastA - 0.02))) {
          r.popped = true;
          burstFrom(r.x, r.y, r.z, r.R, r.phase, r.kind, null, false, r);
        }
      }
      r.lastA = a;
    }
    if (drawScale !== 1 || solid3d) A.bub.needsUpdate = true;   // pass 23 (BUBBLE): look, tint and label are flagged at the end of fill(), on change only
    st.bubbles = n;
    // the new bubbles of this frame take the pictures this frame lent, in order
    if (nf && pics && pics.justLent && pics.justLent.length) {
      const L = pics.justLent.length;
      const per = Math.ceil(L / nf);
      for (let i = 0, k = 0; i < nf; i++) {
        const r = fresh[i];
        for (let j = 0; j < per && k < L && r.nl < r.layers.length; j++, k++) r.layers[r.nl++] = pics.justLent[k];
        st.assigned += r.nl;
      }
    } else if (nf) st.unmatched += nf;
    for (let i = 0; i < nf; i++) fresh[i] = null;
    // forget what has gone
    for (const r of recs) if (r.used && r.seen !== frame) { r.used = false; r.slot = -1; }

    // the cards inside: each bubble's own pictures on its slow carousel, until it pops
    st.inner = 0;
    if (cards && typeof cards.putInner === 'function') {
      for (const r of recs) {
        if (!r.used || r.popped || !r.nl || r.slot < 0) continue;
        const a = look[r.slot * 4];
        if (!(a > 0.05)) continue;
        // the bubble's frame, facing the eye
        let fx = eye.x - r.x, fy = eye.y - r.y, fz = eye.z - r.z;
        const fl = Math.hypot(fx, fy, fz) || 1; fx /= fl; fy /= fl; fz /= fl;
        let rx = fz, rz = -fx;
        const rl = Math.hypot(rx, rz) || 1; rx /= rl; rz /= rl;
        const ux = fy * rz, uy = fz * rx - fx * rz, uz = -fy * rx;
        let shown = 0;
        for (let k = 0; k < r.nl; k++) { if (!pics || pics.isLent(r.layers[k])) shown++; }
        let i = 0;
        for (let k = 0; k < r.nl; k++) {
          const layer = r.layers[k];
          if (pics && !pics.isLent(layer)) continue;
          innerPlace(i++, shown, r.R, spin + r.phase * Math.PI * 2, P);
          if (solid3d) { const kx = LOOK.ringK3d / LOOK.ringK; P.x *= kx; P.z *= kx; P.s *= LOOK.innerScale3d / LOOK.innerScale; }   // pass 24: clear of the star
          C.x = r.x + rx * P.x + ux * P.y + fx * P.z;
          C.y = r.y + uy * P.y + fy * P.z;
          C.z = r.z + rz * P.x + uz * P.y + fz * P.z;
          const cy = Math.cos(P.yaw), sy = Math.sin(P.yaw);
          cr.x = rx * cy + fx * sy; cr.y = fy * sy; cr.z = rz * cy + fz * sy;
          cu.x = ux; cu.y = uy; cu.z = uz;
          if (cards.putInner(C, cr, cu, P.s, layer, Math.min(1, a * 1.2), LOOK.innerGlow)) st.inner++;
        }
      }
    }

    // the free slots (n .. SLOTS-1): the ghosts of shot bubbles the play lane no longer draws, then the droplets
    let w = n;
    for (const g of ghosts) {
      if (!g.live) continue;
      g.age += dt;
      if (g.age >= TARGET.flareS) { g.live = false; continue; }
      // covered: the play lane still draws it (its record was seen this frame), and that slot was flared above
      if (g.rec && g.rec.used && g.rec.seen === frame && g.rec.phase === g.phase) continue;
      if (w >= slots) continue;
      flareLook(g.age / TARGET.flareS, m, _fl);
      const o4 = w * 4;
      bub[o4] = g.x; bub[o4 + 1] = g.y; bub[o4 + 2] = g.z; bub[o4 + 3] = (g.R * _fl.scale) / HULL.filmR;
      look[o4] = _fl.alpha; look[o4 + 1] = g.phase;
      dress(w, g.kind, g.phase, _fl.bright);
      if (solid3d) { const an = aAnim.array, hi = aHit.array; an[o4] = -99; an[o4 + 1] = g.at; an[o4 + 2] = 1; hi[o4] = g.hx; hi[o4 + 1] = g.hy; hi[o4 + 2] = g.hz; hi[o4 + 3] = 0; }
      w++;
    }
    let live = 0;
    for (const d of drops) {
      if (!d.live) continue;
      d.age += dt;
      if (d.age >= DROPLETS.lifeS) { d.live = false; continue; }
      d.vy -= DROPLETS.gravity * dt;
      d.x += d.vx * dt; d.y += d.vy * dt; d.z += d.vz * dt;
      live++;
      if (w >= slots) continue;
      const u = d.age / DROPLETS.lifeS;
      const alpha = Math.min(1, DROPLETS.alpha * 1.8) * (u < 0.15 ? u / 0.15 : 1 - (u - 0.15) / 0.85);
      const o4 = w * 4, o3 = w * 3;
      bub[o4] = d.x; bub[o4 + 1] = d.y; bub[o4 + 2] = d.z; bub[o4 + 3] = (d.r * (1 - 0.3 * u)) / HULL.filmR;
      look[o4] = alpha; look[o4 + 1] = (d.phase + d.age * LOOK.dropSpin) % 1; look[o4 + 2] = 0; look[o4 + 3] = 0;
      tint[o3] = d.tint[0]; tint[o3 + 1] = d.tint[1]; tint[o3 + 2] = d.tint[2];
      lab[o4] = 0; lab[o4 + 1] = 0; lab[o4 + 2] = 0; lab[o4 + 3] = 0;   // a droplet has no glyph
      if (solid3d) { const an = aAnim.array, hi = aHit.array; an[o4] = -99; an[o4 + 1] = 0; an[o4 + 2] = 0; hi[o4] = 0; hi[o4 + 1] = 0; hi[o4 + 2] = 1; hi[o4 + 3] = 0; }
      w++;
    }
    st.dropsLive = live;
    if (w > n) A.bub.needsUpdate = true;
    if (solid3d) drawCores(dt, m, look);
    flagChanged();
  }

  // pass 23 (BUBBLE, PERF finding): an instance array uploads only when a value in it changed since the last upload
  const shadows = new Map();
  function changed(attr) {
    if (!attr) return false;
    const cur = attr.array;
    let sh = shadows.get(attr);
    if (!sh || sh.length !== cur.length) { sh = new Float32Array(cur.length); sh.fill(NaN); shadows.set(attr, sh); }
    let d = false;
    for (let i = 0; i < cur.length; i++) if (cur[i] !== sh[i]) { sh[i] = cur[i]; d = true; }
    return d;
  }
  function flagChanged() {
    for (const at of [A.look, A.tint, A.label, aAnim, aHit]) if (at && changed(at)) { at.needsUpdate = true; st.uploads = (st.uploads || 0) + 1; }
  }

  /**
   * Pass 23 (BUBBLE): the objects inside the live bubbles, each in its kind's part, turning slowly, and the pop's
   * rings; the film's motion share and its breath on the beat.
   */
  let spinClock = 0;
  function drawCores(dt, m, look) {
    shellMat.uniforms.uMotion.value = m;
    shellMat.uniforms.uClock.value = clock;
    spinClock += dt * Math.max(0.15, m);
    cores.spin = spinClock;
    const breath = breathAt(clock - beatAt);
    shellMat.uniforms.uBreath.value = breath;
    cores.breath = breath * Math.min(1, m);   // pass 24: the charm glows a little with the breath
    cores.begin();
    let nc = 0;
    for (const r of recs) {
      if (!r.used || r.slot < 0) continue;
      const a = look[r.slot * 4];
      if (!(a > 0.002)) continue;
      let alpha = Math.min(1, a * 1.1), grow = 1, flare = 0;
      if (r.popped) {
        const u = (clock - r.flareAt) / CORE.popFadeS;
        if (u >= 1) continue;
        alpha *= (1 - u) * (1 - u); grow = 1 + 0.5 * u; flare = 0.8 * (1 - u);
      }
      const part = PART[r.kind] != null ? PART[r.kind] : PART.flash;
      const k = r.kind === 'flash' ? CORE.starK : CORE.sizeK;
      const phase = r.phase * Math.PI * 2;   // the turn itself is shader math (uSpin)
      const t = CORE.charm[r.kind] || CORE.charm.flash;
      if (cores.put(r.x, r.y, r.z, r.R * k * grow, part, alpha, phase, flare, t)) nc++;
    }
    for (const q of rings) {
      if (!q.live) continue;
      q.age += dt;
      if (q.age >= CORE.ringS) { q.live = false; continue; }
      if (q.age < 0) continue;
      ringLook(q.age / CORE.ringS, m, _rl);
      cores.put(q.x, q.y, q.z, q.R * _rl.scale, PART.ring, _rl.alpha * (q.gold ? 0.8 : 0.6), 0, q.gold ? 0.4 : 0.2, q.tint);
    }
    cores.end();
    st.cores = nc;
  }
  const _rl = { scale: 1, alpha: 0 };

  const link = linkOf(THREE);
  const look = {
    ownsFlags: true,   // pass 23 (BUBBLE): fill() flags look, tint and label for upload, on change only (index.js leaves them)
    fill, listen,
    stats: () => ({ ...st, kinds: { ...st.kinds }, kindFrom: { ...st.kindFrom }, mode,
      ghostsLive: ghosts.filter((g) => g.live).length, ringsLive: rings.filter((q) => q.live).length }),
    /** Pass 31 (FX16): the run is over, every droplet, ghost flare and ring of a pop goes now (the look of a pop is unchanged). */
    clear() {
      for (const d of drops) d.live = false;
      for (const g of ghosts) g.live = false;
      for (const q of rings) q.live = false;
      st.dropsLive = 0;
    },
    kindOf: (phase) => { const r = recFor(phase); return r ? r.kind : null; },
    get drawScale() { return drawScale; }, set drawScale(v) { drawScale = Number(v) > 0 ? Number(v) : 1; },
    get timeScale() { return timeScale; }, set timeScale(v) { timeScale = Number(v) > 0 ? Math.min(1, Number(v)) : 1; },
  };
  link.bubbles = look;
  const baseDispose = kit.dispose;
  kit.dispose = () => {
    listen(null); if (link.bubbles === look) link.bubbles = null;
    if (cores) cores.dispose();                       // pass 23 (BUBBLE)
    if (shellMat) shellMat.dispose();
    baseDispose();
  };
  kit.solid = look;
  if (opts.cut) listen(opts.cut);
  return kit;
}
