/* ============================================================================
 * engine/xr/field/fxLayer.js - the field's effects IN the play volume
 * (VR wave 7, effects with depth; it replaces wave 2's flat overlay canvas).
 *
 * On the flat page two layers carry the field's effects: fieldFx.js paints a
 * full-screen 2D canvas (lightning, the Wand's ink, the Bound's threads,
 * Aftermath residue, the vibe trail, rabbit sparkles, biome light pools and
 * ambient weather) and chaosField.js drops DOM bursts, shock rings, hold
 * rings, ripples and the emote rain. Since wave 6 the bubbles float at their
 * own depths (volume.js), so a flat sheet of effects no longer met the bubbles
 * it was about. Here every effect is placed in depth from the SAME data the
 * flat layers draw (fieldFx's buffers through its peek() seam, chaosField's
 * effect calls through the port's listen() seam): nothing is simulated twice
 * and no game rule or number changes.
 *
 * Where each family sits (the presenter hands `place`, which pins a px point
 * to the bubble or logo drawn there and reads the ray's eased hit depth):
 *  - lightning: a jagged ribbon path from its source's real position to its
 *    target bubble's real position, forks leaving it in all three axes,
 *    sparks flying off the strike point and falling away (bolt3d.js);
 *  - bursts: a soft bloom and a shock ring at the popped bubble's depth, and
 *    a few sparks thrown round it in 3D, never toward the player;
 *  - hold rings, variant rings and ripples: rings square to the eye at their
 *    bubble's depth (a ripple that starts off any bubble sits at the ray's
 *    depth), sized so they cover the angle they cover on the page;
 *  - the Bound's threads: a sagging ribbon between the two bound bubbles;
 *  - the Wand's ink and the vibe trail: at the depth the ray met when each
 *    point was laid (fxPool.js createTagger), so a stroke drawn across
 *    bubbles at different depths keeps that shape in space;
 *  - rabbit sparkles: a small cloud at the rabbit's depth that settles;
 *  - emote rain: motes thrown from the pop, falling at spread depths;
 *  - residue: a bloom and a ring at the pop's depth with motes crackling
 *    through the zone's sphere;
 *  - ambient weather: each mote at its own fixed depth between 1.7 and
 *    5.2 m, so the head moving through it gives parallax;
 *  - light pools: the pool itself stays on the 2.2 m reference shell (its
 *    meaning is a direction to aim at, and a disc at one depth reads as a
 *    pool), with a few slow motes in its cone at spread depths.
 *
 * Three draws for all of it: weather sprites under the bubbles (ambient,
 * pools, residue), one ribbon buffer and one sprite buffer over them (the
 * rest), all additive, all from fixed pools sized below; nothing is
 * allocated per frame. Calm by the trance rules: no white-hot cores, no
 * strobing (a bolt re-seeds at most 10 times a second and morphs between
 * shapes), every light capped (bolt3d.js BOLT), and the field-wide dim of a
 * detonation scales all of it (setLight).
 * ==========================================================================*/

import { pxToLocal } from './shell.js';
import { DEPTH, metresForPx } from './volume.js';
import { BOLT, newBoltRec, newAnchor, seedBolt, stepBolt, boltLevel, boltDone, buildBolt, forkPoints } from './bolt3d.js';
import { createSprites } from './fxSprites.js';
import { createRibbons } from './fxRibbons.js';
import { createParticlePool, createTagger, envelope } from './fxPool.js';

/** The budget and the numbers of the 3D effects. Change them here and nothing else. */
export const FX3D = Object.freeze({
  particles: 192,          // every free-flying mote of the field, one pool
  playSprites: 512,        // instances in the over-the-bubbles sprite draw
  weatherSprites: 256,     // instances in the under-the-bubbles sprite draw
  ribbonVerts: 4096,       // vertices in the ribbon draw (a bolt with forks and glow takes about 88)
  burstCap: 24,
  ringCap: 24,
  inkTags: 320,            // the field keeps at most 280 ink points
  trailTags: 96,
  sparkleTags: 192,
  residueTags: 16,
  ambientNearM: 1.7,       // ambient weather spreads through this band (never nearer than the HUD keep-out's 1.6 m)
  ambientFarM: 5.2,
  poolMotes: 4,            // slow motes in each light pool's cone
  residueMoteHz: 12,       // crackle motes a second per residue zone
  burstSparks: 6,          // full motion (reduced: 3, off: none)
  strikeM: 0.04,           // the soft bloom where a bolt lands
  inkGlowM: 0.09, inkCoreM: 0.028,
  tetherPts: 13,
  inkBreakPx: 40,          // a gap this wide in the ink starts a new stroke
});

const BURST_S = 0.5, SHOCK_S = 0.6;
const EMPTY = Object.freeze([]);
const PHI = 0.6180339887498949, TAU = Math.PI * 2;
const ease = (u) => 1 - (1 - u) * (1 - u);
const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);

// burst colours, chaosField burstColor()
const C_LIVE = [138, 255, 170], C_RICH = [255, 226, 122], C_PLAIN = [255, 159, 214];
function burstRgb(kind) {
  if (kind === 'live') return C_LIVE;
  if (kind === 'golden' || kind === 'droplet' || kind === 'heart' || kind === 'prism') return C_RICH;
  return C_PLAIN;
}
// the variant pop rings (feel-field.css --cf-var-col)
const VAR_RING = { golden: [255, 215, 110, 0.8], heart: [255, 170, 150, 0.75], darter: [255, 200, 240, 0.7],
  tease: [255, 140, 165, 0.6], prism: [190, 225, 255, 0.75] };
// the emote rain's eight feelings, as the hues its CSS filters land on
const EMO_RGB = [[255, 214, 90], [110, 170, 255], [255, 96, 80], [100, 235, 240], [255, 120, 200], [170, 130, 255], [80, 130, 255], [255, 140, 175]];
const HOLD_COL = [160, 232, 255], RIPPLE_COL = [122, 224, 255], SONAR_COL = [235, 245, 255];
const TETHER = [200, 180, 255], FRAY = [255, 80, 80], SPARKLE = [255, 120, 220], GOLD = [255, 233, 160], POOL = [255, 214, 150];
const PAL_DEFAULTS = Object.freeze({
  bolt: [66, 220, 230], boltCore: [191, 236, 255], vibe: [255, 176, 58], vibeCore: [255, 233, 160],
  residue: [122, 224, 255], residueCore: [190, 245, 255], ink: [255, 130, 225], inkCore: [255, 226, 250],
});

/** A CSS colour into out[0..2] (0..255); false when it does not parse. */
function parseRgbInto(s, out) {
  if (!s) return false;
  const m = /rgba?\(([\d.]+)\s*,\s*([\d.]+)\s*,\s*([\d.]+)/.exec(s);
  if (m) { out[0] = +m[1]; out[1] = +m[2]; out[2] = +m[3]; return true; }
  const h = /^#([0-9a-f]{6})$/i.exec(s);
  if (h) { const n = parseInt(h[1], 16); out[0] = (n >> 16) & 255; out[1] = (n >> 8) & 255; out[2] = n & 255; return true; }
  return false;
}

const NO_PLACE = Object.freeze({
  find(x, y, a) { a.ref = null; a.b = null; return false; },
  follow() { return false; },
  cursorDepth: () => DEPTH.refM,
});

/**
 * createFxLayer({ THREE, renderOrder, place, rand }) -> the field's effects in depth.
 * place = { find(x, y, anchor) -> bool, follow(anchor) -> bool, cursorDepth() -> metres } from the presenter.
 */
export function createFxLayer({ THREE, renderOrder = 10, place = null, rand = Math.random } = {}) {
  const P = place || NO_PLACE;
  const light = { value: 1 };
  const group = new THREE.Group();
  group.name = 'xr-field-fx';
  const weather = createSprites({ THREE, cap: FX3D.weatherSprites, renderOrder, name: 'xr-field-fx-weather', light });
  const ribbons = createRibbons({ THREE, maxVerts: FX3D.ribbonVerts, renderOrder: renderOrder + 0.98, name: 'xr-field-fx-ribbons', light });
  const play = createSprites({ THREE, cap: FX3D.playSprites, renderOrder: renderOrder + 0.985, name: 'xr-field-fx-sprites', light });
  group.add(weather.mesh, ribbons.mesh, play.mesh);
  const families = [weather, ribbons, play];

  const pool = createParticlePool(FX3D.particles);
  const inkTag = createTagger(FX3D.inkTags), trailTag = createTagger(FX3D.trailTags);
  const sparkTag = createTagger(FX3D.sparkleTags), resTag = createTagger(FX3D.residueTags);
  const boltRecs = [];
  for (let i = 0; i < BOLT.cap; i++) boltRecs.push(newBoltRec());
  const bursts = [], rings = [];
  for (let i = 0; i < FX3D.burstCap; i++) bursts.push({ live: false, born: 0, x: 0, y: 0, z: 0, d: 1, size: 0, col: [0, 0, 0], age: 0 });
  for (let i = 0; i < FX3D.ringCap; i++) {
    rings.push({ live: false, born: 0, x: 0, y: 0, z: 0, d: 1, r0: 0, r1: 0, life: 1, age: 0, col: [0, 0, 0], a: 0, w: 1, peakAt: 0, from: 0 });
  }
  const scratch = new Float32Array(Math.max(FX3D.inkTags, FX3D.tetherPts) * 3);
  const alphas = new Float32Array(FX3D.inkTags);
  const _a = newAnchor(), _b = newAnchor(), _pin = newAnchor();
  const _v = { x: 0, y: 0, z: 0 };
  const _col = [0, 0, 0];

  let W = 0, H = 0, seq = 0, boltSeq = 0, motionNow = 1, clock = 0, resAcc = 0;
  let hx = 0, hy = 0, hz = 0;
  let pal = PAL_DEFAULTS;
  let boltsSeeded = 0, boltReseeds = 0;

  const pxM = (px, d) => metresForPx(px, W, H, d);
  const at = (x, y, d, out) => pxToLocal(x, y, W, H, out, d);
  const lenOf = (p) => Math.hypot(p.x, p.y, p.z);
  /** The depth of the bubble or logo drawn at (x, y), or -1. */
  function depthAt(x, y) {
    if (!P.find(x, y, _pin)) return -1;
    _pin.ref = null; _pin.b = null;
    return lenOf(_pin);
  }
  const cursorDepth = () => { const d = P.cursorDepth(); return d > 0 ? d : DEPTH.refM; };
  const depthOrCursor = (it) => { const d = depthAt(it.x, it.y); return d > 0 ? d : cursorDepth(); };
  const depthOrRef = (it) => { const d = depthAt(it.x, it.y); return d > 0 ? d : DEPTH.refM; };
  const cursorOnly = () => cursorDepth();

  /** Size the layer to the field's px rectangle (call when the view size changes). */
  function resize(w, h) { W = Math.max(1, w); H = Math.max(1, h); }

  function takeRec(list) {
    let best = null;
    for (let i = 0; i < list.length; i++) {
      const r = list[i];
      if (!r.live) { best = r; break; }
      if (!best || r.born < best.born) best = r;
    }
    best.live = true; best.born = ++seq; best.age = 0;
    return best;
  }

  /** Pin (x, y) to what is drawn there, or lay it at depth `fallback` on its direction; writes out.x/y/z, returns the depth. */
  function pin(x, y, out, fallback) {
    if (P.find(x, y, _pin)) {
      out.x = _pin.x; out.y = _pin.y; out.z = _pin.z; _pin.ref = null; _pin.b = null;
      pinK = _pin.k > 0 ? _pin.k : 1; _pin.k = 1;
      return lenOf(out);
    }
    pinK = 1;
    at(x, y, fallback, out);
    return fallback;
  }
  let pinK = 1;   // how much smaller than its px the thing pin() last found is drawn (a far-plane bubble, wave 12)

  /**
   * n motes from (x, y, z): speed spMin..spMax m/s in a random direction folded away from the player, so
   * nothing ever flies at the face; gravity g, drag k, life, radius, colour, alpha, layer (0 over, 1 under).
   */
  function throwMotes(x, y, z, n, spMin, spMax, lifeMin, lifeMax, sMin, sMax, c, a, g, k, layer) {
    let ax = x - hx, ay = y - hy, az = z - hz;
    const al = Math.hypot(ax, ay, az) || 1;
    ax /= al; ay /= al; az /= al;
    for (let i = 0; i < n; i++) {
      const p = pool.take();
      let dx = rand() * 2 - 1, dy = rand() * 2 - 1, dz = rand() * 2 - 1;
      const dl = Math.hypot(dx, dy, dz) || 1;
      dx /= dl; dy /= dl; dz /= dl;
      const dd = dx * ax + dy * ay + dz * az;
      if (dd < 0) { dx -= 2 * dd * ax; dy -= 2 * dd * ay; dz -= 2 * dd * az; }
      const sp = spMin + rand() * (spMax - spMin);
      p.x = x; p.y = y; p.z = z;
      p.vx = dx * sp; p.vy = dy * sp; p.vz = dz * sp;
      p.g = g; p.drag = k;
      p.life = lifeMin + rand() * (lifeMax - lifeMin);
      p.size = sMin + rand() * (sMax - sMin);
      p.cr = c[0]; p.cg = c[1]; p.cb = c[2]; p.a = a; p.env = 0; p.layer = layer;
    }
  }

  // ---- what the field's effect calls become ----
  function addRing(x, y, z, d, r0, r1, life, col, a, w, peakAt, from) {
    const g = takeRec(rings);
    g.x = x; g.y = y; g.z = z; g.d = d; g.r0 = r0; g.r1 = r1; g.life = life;
    g.col[0] = col[0]; g.col[1] = col[1]; g.col[2] = col[2]; g.a = a; g.w = w; g.peakAt = peakAt; g.from = from;
  }

  function burst(x, y, kind, size = 110, tint = null) {
    if (!W) return;
    const rec = takeRec(bursts);
    const base = burstRgb(kind);
    if (kind === 'live' || !parseRgbInto(tint, rec.col)) { rec.col[0] = base[0]; rec.col[1] = base[1]; rec.col[2] = base[2]; }
    const sc = kind === 'live' ? 1.3 : base === C_RICH ? 1.2 : 1;
    rec.d = pin(x, y, rec, cursorDepth());
    rec.size = size * sc * pinK;
    const vr = VAR_RING[kind];
    if (vr) addRing(rec.x, rec.y, rec.z, rec.d, size * pinK * 0.46, size * pinK * 0.46 * 1.75, 0.38, vr, vr[3], 2, 0.36, 0.18);
    const n = motionNow >= 1 ? FX3D.burstSparks : motionNow > 0 ? Math.ceil(FX3D.burstSparks / 2) : 0;
    if (n) {
      const rm = pxM(rec.size / 2, rec.d);
      throwMotes(rec.x, rec.y, rec.z, n, rm * 1.2, rm * 2.2, 0.45, 0.65, 0.008, 0.014, rec.col, 0.5, 0.35, 2.5, 0);
    }
  }
  function holdRing(x, y, size, how, t) {
    if (!W) return;
    const d = pin(x, y, _v, cursorDepth());
    size *= pinK;
    const a = 0.25 + 0.45 * clamp01(t || 0);
    if (how === 'defused') addRing(_v.x, _v.y, _v.z, d, size / 2 * 1.45, size / 2 * 0.62, 0.62, HOLD_COL, a, 2, 0.3, 0);
    else addRing(_v.x, _v.y, _v.z, d, size / 2, size / 2 * 1.7, 0.62, HOLD_COL, a, 2, 0.14, 0);
  }
  function ripple(x, y, r, lifeMs, sonar) {
    if (!W) return;
    const d = pin(x, y, _v, cursorDepth());
    addRing(_v.x, _v.y, _v.z, d, 5, r, Math.max(0.1, (lifeMs || 520) / 1000),
      sonar ? SONAR_COL : RIPPLE_COL, sonar ? 0.55 : 0.7, sonar ? 2 : 3, 0, 0);
  }
  function emotes(x, y, count) {
    if (!W || !(motionNow > 0)) return;
    const n = Math.min(12, Math.max(0, count | 0));
    const d0 = pin(x, y, _v, cursorDepth());
    const cx = _v.x, cy = _v.y, cz = _v.z;
    const dl = Math.hypot(cx, cz) || 1;
    const rx = -cz / dl, rz = cx / dl;   // the right-hand direction square to the line of sight
    for (let i = 0; i < n; i++) {
      const p = pool.take();
      const life = 0.9 + rand() * 0.7;
      const dd = (rand() * 2 - 1) * 0.35;   // a little nearer or farther than the pop
      const k = (d0 + dd) / d0;
      p.x = cx * k; p.y = cy * k; p.z = cz * k;
      const side = pxM((rand() * 2 - 1) * 140, d0) / life;
      const away = (rand() * 2 - 1) * 0.15;
      p.vx = rx * side + (cx / d0) * away; p.vy = (cy / d0) * away; p.vz = rz * side + (cz / d0) * away;
      p.g = 2 * pxM(240 + rand() * 180, d0) / (life * life);
      p.drag = 0; p.life = life;
      p.size = pxM(5 + rand() * 4, d0);
      const c = EMO_RGB[(rand() * EMO_RGB.length) | 0];
      p.cr = c[0]; p.cg = c[1]; p.cb = c[2]; p.a = 0.18; p.env = 1; p.layer = 0;
    }
  }

  // ---- lightning ----
  function freeBolt(r) {
    r.live = false; r.src = null;
    r.a.ref = null; r.a.b = null; r.b.ref = null; r.b.b = null;
  }
  function spawnBolt(src) {
    // a free record, else the oldest one already fading; a bolt still easing in or holding is never cut short,
    // so past BOLT.cap a new bolt waits (the flat page's chain lightning can ask for more than the headset draws)
    let r = null;
    for (let i = 0; i < boltRecs.length; i++) {
      const q = boltRecs[i];
      if (!q.live) { r = q; break; }
      if (q.dyingAt >= 0 && (!r || q.born < r.born)) r = q;
    }
    if (!r) return null;
    freeBolt(r);
    r.live = true; r.src = src; r.born = ++boltSeq;
    r.a.ok = P.find(src.ax, src.ay, r.a);
    r.b.ok = P.find(src.ex, src.ey, r.b);
    const dA = r.a.ok ? lenOf(r.a) : -1, dB = r.b.ok ? lenOf(r.b) : -1;
    // an end with nothing drawn under it (the sky of a weather strike) takes the other end's depth
    if (!r.b.ok) at(src.ex, src.ey, dA > 0 ? dA : DEPTH.refM, r.b);
    if (!r.a.ok) at(src.ax, src.ay, dB > 0 ? dB : DEPTH.refM, r.a);
    seedBolt(r, rand);
    boltsSeeded++;
    return r;
  }
  function syncBolts(list) {
    for (let i = 0; i < boltRecs.length; i++) boltRecs[i].seen = false;
    for (let i = 0; i < list.length; i++) {
      const src = list[i];
      let r = null;
      for (let k = 0; k < boltRecs.length; k++) { if (boltRecs[k].live && boltRecs[k].src === src) { r = boltRecs[k]; break; } }
      if (!r) r = spawnBolt(src);
      if (!r) continue;
      r.seen = true;
      // the flat bolt holds hot for 60 % of its life, then fades: the ease out starts there
      if (r.dyingAt < 0 && src.total > 0 && src.life / src.total <= 0.4) r.dyingAt = r.age;
    }
    for (let i = 0; i < boltRecs.length; i++) {
      const r = boltRecs[i];
      if (r.live && !r.seen && r.dyingAt < 0) r.dyingAt = r.age;
    }
  }
  function drawBolts(dt, m) {
    const bc = pal.bolt || PAL_DEFAULTS.bolt, cc = pal.boltCore || PAL_DEFAULTS.boltCore;
    for (let i = 0; i < boltRecs.length; i++) {
      const r = boltRecs[i];
      if (!r.live) continue;
      if (r.dyingAt < 0 && r.age >= BOLT.holdMaxS) r.dyingAt = r.age;
      if (r.a.ok) P.follow(r.a);
      if (r.b.ok) P.follow(r.b);
      boltReseeds += stepBolt(r, dt, m, rand);
      if (boltDone(r)) { freeBolt(r); continue; }
      const lv = boltLevel(r);
      if (lv <= 0.002) continue;
      buildBolt(r);
      if (!r.sparked && lv >= 0.5) {
        r.sparked = true;
        const n = m >= 1 ? BOLT.sparks : m > 0 ? Math.ceil(BOLT.sparks / 2) : 0;
        if (n) throwMotes(r.b.x, r.b.y, r.b.z, n, BOLT.sparkMps[0], BOLT.sparkMps[1], BOLT.sparkLifeS[0], BOLT.sparkLifeS[1],
          BOLT.sparkM[0], BOLT.sparkM[1], cc, BOLT.sparkA, BOLT.sparkG, 1.2, 0);
      }
      ribbons.strand(r.pts, r.npts, BOLT.glowM, bc[0], bc[1], bc[2], BOLT.glowA * lv, null, 0);
      for (let q = 0; q < r.nForks; q++) {
        ribbons.strand(r.forkPts, forkPoints, BOLT.glowM * 0.75, bc[0], bc[1], bc[2], BOLT.glowA * 0.75 * lv, null, 0, q * forkPoints * 3);
      }
      ribbons.strand(r.pts, r.npts, BOLT.coreM, cc[0], cc[1], cc[2], BOLT.coreA * lv, null, 1);
      for (let q = 0; q < r.nForks; q++) {
        ribbons.strand(r.forkPts, forkPoints, BOLT.coreM * 0.8, cc[0], cc[1], cc[2], BOLT.coreA * 0.65 * lv, null, 1, q * forkPoints * 3);
      }
      play.dot(r.b.x, r.b.y, r.b.z, FX3D.strikeM, bc[0], bc[1], bc[2], BOLT.strikeA * lv);
      play.dot(r.a.x, r.a.y, r.a.z, FX3D.strikeM * 0.7, bc[0], bc[1], bc[2], BOLT.strikeA * 0.7 * lv);
    }
  }

  // ---- fieldFx's buffers, each at its depth ----
  function drawAmbient(amb) {
    if (!amb || !amb.parts) return;
    const def = amb.def || {};
    const parts = amb.parts;
    const ref = DEPTH.refM;
    for (let i = 0; i < parts.length; i++) {
      const p = parts[i];
      const c = p.col || POOL;
      // each mote keeps one depth for as long as the biome lasts, spread through the band
      const d = FX3D.ambientNearM + (FX3D.ambientFarM - FX3D.ambientNearM) * ((i * PHI + 0.5) % 1);
      at(p.x, p.y, d, _v);
      let a = (def.alpha || 0.3) * 0.6;
      if (def.life) a *= Math.sin(Math.PI * clamp01(p.life / (p.total || 1)));
      if (def.twinkle) a *= 0.6 + 0.4 * Math.sin(clock * 2.1 + (p.phase || 0) * 3);
      // its world size is its flat size at the reference distance, so a near mote looks bigger than a far one
      if (def.shape === 'ring') weather.ring(_v.x, _v.y, _v.z, pxM(p.size, ref), pxM(1, ref), c[0], c[1], c[2], a);
      else weather.dot(_v.x, _v.y, _v.z, pxM(p.size * 2, ref), c[0], c[1], c[2], a);
    }
  }
  function drawBeams(beams) {
    if (!beams) return;
    const ref = DEPTH.refM;
    for (let i = 0; i < beams.length; i++) {
      const b = beams[i];
      const c = b.color || POOL;
      at(b.x, b.y, ref, _v);
      const r = pxM(b.r, ref);
      weather.dot(_v.x, _v.y, _v.z, r * 1.35, c[0], c[1], c[2], 0.16);
      weather.dot(_v.x, _v.y, _v.z, r * 0.85, c[0], c[1], c[2], 0.24);
      weather.ring(_v.x, _v.y, _v.z, r, pxM(1.5, ref), c[0], c[1], c[2], 0.18);
      for (let k = 0; k < FX3D.poolMotes; k++) {
        const ang = (k / FX3D.poolMotes) * TAU + clock * 0.2 + i;
        const rr = b.r * 0.55 * (0.4 + 0.6 * ((k * PHI) % 1));
        const d = FX3D.ambientNearM + 2.8 * ((k * PHI + i * 0.37) % 1);
        at(b.x + Math.cos(ang) * rr, b.y + Math.sin(ang) * rr, d, _v);
        weather.dot(_v.x, _v.y, _v.z, 0.018, c[0], c[1], c[2], 0.2 * (0.6 + 0.4 * Math.sin(clock * 1.3 + k)));
      }
    }
  }
  function drawResidues(list, dt) {
    if (!list || !list.length) { resTag.sync(null, depthOrRef, rand); resAcc = 0; return; }
    const res = pal.residue || PAL_DEFAULTS.residue, rc = pal.residueCore || PAL_DEFAULTS.residueCore;
    const n = resTag.sync(list, depthOrCursor, rand);
    for (let i = 0; i < n; i++) {
      const z = list[i];
      const d = resTag.dep(i);
      const a = 0.28 * (z.life / (z.total || 1));
      at(z.x, z.y, d, _v);
      const rM = pxM(z.r, d);
      weather.dot(_v.x, _v.y, _v.z, rM, res[0], res[1], res[2], a * 0.9);
      weather.ring(_v.x, _v.y, _v.z, rM, pxM(2, d), res[0], res[1], res[2], a * 1.2);
    }
    // the crackle: motes born at random points inside a zone's sphere, at a fixed rate per zone
    if (!(motionNow > 0) || !n) return;
    resAcc += dt * FX3D.residueMoteHz * n;
    while (resAcc >= 1) {
      resAcc -= 1;
      const i = (rand() * n) | 0;
      const z = list[i];
      const d = resTag.dep(i);
      at(z.x, z.y, d, _v);
      const rM = pxM(z.r, d) * Math.cbrt(rand());
      let dx = rand() * 2 - 1, dy = rand() * 2 - 1, dz = rand() * 2 - 1;
      const dl = Math.hypot(dx, dy, dz) || 1;
      const p = pool.take();
      p.x = _v.x + dx / dl * rM; p.y = _v.y + dy / dl * rM; p.z = _v.z + dz / dl * rM;
      p.vx = (rand() * 2 - 1) * 0.04; p.vy = (rand() * 2 - 1) * 0.04; p.vz = (rand() * 2 - 1) * 0.04;
      p.g = 0; p.drag = 0; p.life = 0.6; p.size = 0.012;
      p.cr = rc[0]; p.cg = rc[1]; p.cb = rc[2]; p.a = 0.5 * (z.life / (z.total || 1)); p.env = 1; p.layer = 1;
    }
  }
  function drawTethers(list) {
    if (!list) return;
    const N = FX3D.tetherPts;
    for (let i = 0; i < list.length; i++) {
      const t = list[i];
      const dA = pin(t.ax, t.ay, _a, DEPTH.refM), dB = pin(t.bx, t.by, _b, DEPTH.refM);
      // a thread hangs: its middle sags (the flat page's 26 px control point, at the middle's depth)
      const sag = pxM(26, (dA + dB) / 2);
      const cx = (_a.x + _b.x) / 2, cy = (_a.y + _b.y) / 2 - sag, cz = (_a.z + _b.z) / 2;
      for (let k = 0; k < N; k++) {
        const u = k / (N - 1), p = (1 - u) * (1 - u), q = 2 * (1 - u) * u, s = u * u;
        scratch[k * 3] = p * _a.x + q * cx + s * _b.x;
        scratch[k * 3 + 1] = p * _a.y + q * cy + s * _b.y;
        scratch[k * 3 + 2] = p * _a.z + q * cz + s * _b.z;
      }
      const c = t.fraying ? FRAY : TETHER;
      ribbons.strand(scratch, N, t.fraying ? 0.034 : 0.028, c[0], c[1], c[2], 0.22, null, 0);
      ribbons.strand(scratch, N, t.fraying ? 0.011 : 0.008, c[0], c[1], c[2], 0.7, null, 1);
    }
  }
  function inkStroke(ink, s, e, ic, kc) {
    const n = e - s;
    if (n < 1) return;
    for (let j = 0; j < n; j++) {
      const p = ink[s + j];
      at(p.x, p.y, inkTag.dep(s + j), _v);
      scratch[j * 3] = _v.x; scratch[j * 3 + 1] = _v.y; scratch[j * 3 + 2] = _v.z;
      alphas[j] = Math.min(1, (p.lifeMs || 0) / 1400) * (0.8 + 0.2 * Math.sin(clock * 3 - (s + j) * 0.9));
    }
    if (n === 1) {
      play.dot(scratch[0], scratch[1], scratch[2], FX3D.inkGlowM / 2, ic[0], ic[1], ic[2], 0.14 * alphas[0]);
      return;
    }
    ribbons.strand(scratch, n, FX3D.inkGlowM, ic[0], ic[1], ic[2], 0.16, alphas, 0);
    ribbons.strand(scratch, n, FX3D.inkCoreM, kc[0], kc[1], kc[2], 0.45, alphas, 1);
  }
  function drawInk(ink) {
    const n = inkTag.sync(ink, cursorOnly, rand);
    if (!n) return;
    const ic = pal.ink || PAL_DEFAULTS.ink, kc = pal.inkCore || PAL_DEFAULTS.inkCore;
    let s0 = 0;
    for (let i = 1; i <= n; i++) {
      if (i === n || Math.hypot(ink[i].x - ink[i - 1].x, ink[i].y - ink[i - 1].y) > FX3D.inkBreakPx) { inkStroke(ink, s0, i, ic, kc); s0 = i; }
    }
  }
  function drawTrail(trail) {
    const n = trailTag.sync(trail, cursorOnly, rand);
    const vc = pal.vibe || PAL_DEFAULTS.vibe, wc = pal.vibeCore || PAL_DEFAULTS.vibeCore;
    const ref = DEPTH.refM;
    for (let i = 0; i < n; i++) {
      const p = trail[i];
      const a = p.life / 0.45, rad = 10 * a + 3;
      at(p.x, p.y, trailTag.dep(i), _v);
      play.dot(_v.x, _v.y, _v.z, pxM(rad * 1.8, ref), vc[0], vc[1], vc[2], 0.22 * a);
      play.dot(_v.x, _v.y, _v.z, pxM(rad, ref), vc[0], vc[1], vc[2], 0.45 * a);
      play.dot(_v.x, _v.y, _v.z, pxM(rad * 0.5, ref), wc[0], wc[1], wc[2], 0.5 * a);
    }
  }
  function drawSparkles(list, m) {
    const n = sparkTag.sync(list, depthOrRef, rand);
    for (let i = 0; i < n; i++) {
      const s = list[i];
      const a = clamp01(s.life / 0.5), u = 1 - a;
      at(s.x, s.y, sparkTag.dep(i), _v);
      // a small cloud round the rabbit in all three axes that opens and settles as it fades
      const j = m > 0 ? 0.03 + 0.05 * u : 0.03;
      _v.x += sparkTag.jx(i) * j; _v.y += sparkTag.jy(i) * j - (m > 0 ? 0.06 * u * u : 0); _v.z += sparkTag.jz(i) * j;
      play.dot(_v.x, _v.y, _v.z, 0.022 * a + 0.006, SPARKLE[0], SPARKLE[1], SPARKLE[2], 0.3 * a);
      play.dot(_v.x, _v.y, _v.z, 0.008 * a + 0.003, GOLD[0], GOLD[1], GOLD[2], 0.55 * a);
    }
  }

  // ---- the layer's own records ----
  function drawBursts(dt, m) {
    for (let i = 0; i < bursts.length; i++) {
      const b = bursts[i];
      if (!b.live) continue;
      b.age += dt;
      if (b.age >= SHOCK_S) { b.live = false; continue; }
      const u = Math.min(1, b.age / BURST_S);
      const rpx = (b.size * 0.95 / 2) * (m > 0 ? 0.35 + 0.85 * ease(u) : 0.8);
      play.dot(b.x, b.y, b.z, pxM(rpx, b.d), b.col[0], b.col[1], b.col[2], 0.4 * (1 - u) * (1 - u));
      if (m > 0) {
        const v = Math.min(1, b.age / SHOCK_S);
        play.ring(b.x, b.y, b.z, pxM((b.size * 1.9 / 2) * ease(v), b.d), pxM(2, b.d), b.col[0], b.col[1], b.col[2], 0.28 * (1 - v));
      }
    }
  }
  function drawRings(dt, m) {
    for (let i = 0; i < rings.length; i++) {
      const g = rings[i];
      if (!g.live) continue;
      g.age += dt;
      if (g.age >= g.life) { g.live = false; continue; }
      const u = Math.min(1, g.age / g.life);
      let a;
      if (u < g.from) a = 0;
      else if (g.peakAt > 0 && u < g.peakAt) a = g.a * (u - g.from) / Math.max(0.001, g.peakAt - g.from);
      else a = g.a * (1 - (u - Math.max(g.peakAt, g.from)) / Math.max(0.001, 1 - Math.max(g.peakAt, g.from)));
      const r = m > 0 ? g.r0 + (g.r1 - g.r0) * ease(u) : (g.r0 + g.r1) / 2;
      play.ring(g.x, g.y, g.z, pxM(r, g.d), pxM(g.w, g.d), g.col[0], g.col[1], g.col[2], a);
    }
  }
  function drawMotes() {
    const parts = pool.parts;
    for (let i = 0; i < parts.length; i++) {
      const p = parts[i];
      if (!p.live) continue;
      const u = p.age / p.life;
      const a = p.a * envelope(p.env, u);
      (p.layer ? weather : play).dot(p.x, p.y, p.z, p.size * (1 - 0.3 * u), p.cr, p.cg, p.cb, a);
    }
  }

  /**
   * One frame. pk = fieldFx.peek() or null; m = motion scale; head = the eye in the parent's space (the ribbons
   * turn to it and nothing is thrown toward it). Returns true when anything is drawn.
   */
  function frame(dt, pk, m = 1, head = null) {
    if (!W) return false;
    dt = Math.max(0, dt || 0);
    motionNow = m;
    if (head) { hx = head.x; hy = head.y; hz = head.z; }
    clock = pk && pk.clock != null ? pk.clock : clock + dt;
    if (pk && pk.pal) pal = pk.pal;
    pool.step(dt);
    weather.begin(); play.begin(); ribbons.begin(hx, hy, hz);
    if (pk) {
      drawAmbient(pk.ambient);
      drawBeams(pk.beams);
      drawResidues(pk.residues, dt);
      drawTethers(pk.tethers);
      syncBolts(pk.bolts || EMPTY);
      drawInk(pk.ink || EMPTY);
      drawTrail(pk.trail || EMPTY);
      drawSparkles(pk.sparkles || EMPTY, m);
    } else {
      for (let i = 0; i < boltRecs.length; i++) { const r = boltRecs[i]; if (r.live && r.dyingAt < 0) r.dyingAt = r.age; }
    }
    drawBolts(dt, m);
    drawBursts(dt, m);
    drawRings(dt, m);
    drawMotes();
    const n = weather.end() + play.end() + ribbons.end();
    return n > 0;
  }

  function clear() {
    for (let i = 0; i < bursts.length; i++) bursts[i].live = false;
    for (let i = 0; i < rings.length; i++) rings[i].live = false;
    for (let i = 0; i < boltRecs.length; i++) freeBolt(boltRecs[i]);
    pool.clear();
    inkTag.clear(); trailTag.clear(); sparkTag.clear(); resTag.clear();
    resAcc = 0;
    weather.begin(); play.begin(); ribbons.begin(); weather.end(); play.end(); ribbons.end();
  }

  function liveBolts() { let n = 0; for (let i = 0; i < boltRecs.length; i++) if (boltRecs[i].live) n++; return n; }
  function liveIn(list) { let n = 0; for (let i = 0; i < list.length; i++) if (list[i].live) n++; return n; }

  return {
    group, resize, frame, burst, holdRing, ripple, emotes, clear,
    /** The field-wide dim (a detonation subtracts): scales the layer's light. */
    setLight(v) { light.value = Math.max(0, Math.min(1, v)); },
    /** Draw calls this frame (0 to 3). */
    get draws() { let n = 0; for (const f of families) if (f.mesh.visible) n++; return n; },
    get uploads() { return weather.uploads + play.uploads + ribbons.uploads; },
    get counts() {
      return { bursts: liveIn(bursts), rings: liveIn(rings), motes: pool.live, bolts: liveBolts(),
        sprites: weather.count + play.count, ribbonVerts: ribbons.verts, particlesSpawned: pool.spawned };
    },
    /** Test seams: the live bolt records, the pool, the reseed and seed counters. */
    get bolts() { return boltRecs; },
    get pool() { return pool; },
    get boltStats() { return { seeded: boltsSeeded, reseeds: boltReseeds }; },
    families: { weather, play, ribbons },
    dispose() {
      clear();
      weather.dispose(); play.dispose(); ribbons.dispose();
      if (group.parent) group.parent.remove(group);
    },
  };
}
