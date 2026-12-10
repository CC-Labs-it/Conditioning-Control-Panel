/* ============================================================================
 * dome/cut/words/draw.js - the 3D words and how they break (lane WORDFX,
 * round 2, wave 2; lane WORDSHOT, round 4). The seam the words lane draws
 * through: its timing, its target boxes and its events stay in
 * words/index.js; this file only draws, and breaks a word when it hears
 * 'wordcut' (the play lane's shot) or a 'cut' that carried it.
 *
 *   const draw = createWordDraw({ THREE, parent, slots, tint, cut?, dome? })
 *   draw.begin(); draw.put(key, text, strong, pose, opacity, grow, onVideo); draw.end();
 *   draw.stats(); draw.dispose()
 *
 * A word's life, after Afterimage ("give meaning a physical consequence"):
 *   - at showAt it is PRINTED on the video picture, flat, plain and legible;
 *   - at flyAt, PLAY.leadS before its kick, it peels off the picture (a turn
 *     about its lower edge that settles), leaves a fading imprint, gains its
 *     thickness and trades its ink for its material, whole on the kick, and
 *     drifts slowly out to where it hangs, turning a little so its depth
 *     shows (fx/flight.js: turns only, so the drawing stays on the target box);
 *   - it is made of what it means (fx/materials.js: gel, glass, chrome, ember,
 *     neon, hologram, plastic), the same word always of the same material; a
 *     trigger wears the richest look, a soft halo and motes shed from its own
 *     letters;
 *   - a shot SHATTERS it from the hit point (round 4, an impact, not a
 *     slice): solid pieces, wedges round the hit or a hologram's bands, fly
 *     outward and away from the player, tumbling and falling with weight,
 *     each material its own way, and each sheds its own debris
 *     (fx/breakGeom.js); a perfect (on-beat) hit breaks into more pieces,
 *     faster, with a gold ring and a glint; a word nobody shot melts;
 *   - a word riding a picture card is raised lettering on the card's face and
 *     breaks with the card;
 *   - a shot word leaves a trace, its hollow outline drifting back toward the
 *     video or sinking into the fog for a few seconds, calm and few.
 *
 * The music, one voice per effect: the word is whole on its kick; the sheen
 * across the faces is the hats; a trigger's halo breathes with the bass; the
 * motes it sheds follow the mids (where the voice sings); a shot on the beat
 * (cut.judge, in the event) breaks richer; the traces breathe on the bar.
 *
 * Option `wordfx` ("3D words": plain, rich, lush; default rich), fx/materials.js LEVELS. The brief named it
 * `words`; that name is already the Hypnodrome presets' option, see materials.js.
 * Cost: two draws for every word, piece, imprint and trace on screen (the
 * bodies in one instanced mesh, the particles in one), one 1024 x 1344 byte
 * texture of letters; nothing allocated in the frame loop.
 * ==========================================================================*/

import { motionK } from '../../core/motion.js';
import { option, onOption } from '../../../dtrh/engine/xr/switches.js';
import { paletteFor, DEFAULT_PALETTE_ID } from '../../core/palette.js';
import { PATH, facing } from './cursor.js';
import { MAT_ID, WORDS_OPTION, levelOf, materialFor, lookOf } from './fx/materials.js';
import { BREAK, hitLocal, shatterOf, shatterPieces, makePieceRec, roomBehind, burstOf, atmosphereOf, SHAPE } from './fx/breakGeom.js';
import { createRing } from './fx/pools.js';
import { flightU, flightShape, liftOff, sideOfKey, meltOf, LIFT } from './fx/flight.js';
import { createAtlas, ATLAS } from './fx/atlas.js';
import { createWordBody } from './fx/body.js';
import { createSparks } from './fx/sparks.js';

export const DRAW = Object.freeze({ traceDelayS: 0.35, traceAlpha: 0.4, traceBackM: 3.3, traceSinkM: 0.6, riderDepthK: 0.45,
  imprintAlpha: 0.55, glowBeat: 1.0, glowOff: 0.55, haloK: 0.78, nearH: 0.07, fadeS: 0.35, strongDepthK: 1.25,
  pieceSlicesK: 0.67, gold: Object.freeze([1, 0.82, 0.42]) });

const ZERO_ENERGY = Object.freeze({ level: 0, kick: 0, bass: 0, mid: 0, high: 0, snare: 0, hat: 0, build: 0, drop: 0, beatPhase: 0, barPhase: 0, section: 0 });
const NO_CLIP = Object.freeze([0, 0, 0, 0]);
const smooth = (u) => (u <= 0 ? 0 : u >= 1 ? 1 : u * u * (3 - 2 * u));

export function createWordDraw({ THREE, parent, slots = 4, tint = null, cut = null, dome = null }) {
  const env = () => cut || (typeof window !== 'undefined' && window.__cut && window.__cut.cut) || null;
  const domeOf = () => dome || (typeof window !== 'undefined' && window.__cut && window.__cut.dome) || null;

  let levelName = option(WORDS_OPTION.name, WORDS_OPTION.choices, WORDS_OPTION.fallback, { label: WORDS_OPTION.label }) || WORDS_OPTION.fallback;
  let level = levelOf(levelName);
  const offOpt = onOption(WORDS_OPTION.name, (v) => { levelName = v; level = levelOf(v); });

  const atlas = createAtlas(THREE);
  const body = createWordBody(THREE, { map: atlas.tex, texel: atlas.texel, spreadPx: ATLAS.spread, parent });
  const sparks = createSparks(THREE, { parent });

  // ---- scratch, made once ------------------------------------------------------------------------------------------
  const V = () => new THREE.Vector3();
  const m4 = new THREE.Matrix4(), mb = new THREE.Matrix4();
  const qa = new THREE.Quaternion(), qb = new THREE.Quaternion();
  const va = V(), vb = V(), vc = V(), vs = V();
  const X = new THREE.Vector3(1, 0, 0), Y = new THREE.Vector3(0, 1, 0), Z = new THREE.Vector3(0, 0, 1);
  const pnt = { x: 0, y: 0 }, shp = {}, lift = {};
  const pieceRecs = []; for (let i = 0; i < BREAK.maxPieces; i++) pieceRecs.push(makePieceRec());
  const tintCol = [1, 1, 1], inkCol = [1, 0.96, 0.98];
  let seedState = 0x2f6b1d;
  const rnd = () => { seedState = (Math.imul(seedState, 1664525) + 1013904223) >>> 0; return seedState / 4294967296; };

  // ---- records: one per word on screen, made once ------------------------------------------------------------------
  // a piece: pos is its own middle (it tumbles about it), off that middle in the word's frame
  const makePiece = () => ({ pos: V(), ctr: V(), vel: V(), quat: new THREE.Quaternion(), axis: V(), off: V(), spin: 0, twist: 0, gravity: 1, clip: [0, 0, 0, 0], clip2: [0, 0, 0, 0] });
  const makePieces = () => { const a = []; for (let i = 0; i < BREAK.maxPieces; i++) a.push(makePiece()); return a; };
  const makePoseRec = () => ({ pos: { x: 0, y: 0, z: 0 }, right: { x: 1, y: 0, z: 0 }, up: { x: 0, y: 1, z: 0 }, normal: { x: 0, y: 0, z: 1 }, h: 0.1 });
  const ring = createRing(ATLAS.rows, () => ({
    key: null, text: '', strong: false, row: -1, kind: 'gel', look: null, plainLook: null, side: 1, seed: 0,
    state: 'new', touched: false, rider: false, passing: false, opacity: 0,
    pose: makePoseRec(), printPose: makePoseRec(), flyT: -99, imprintT: -99,
    dpos: V(), dquat: new THREE.Quaternion(), dR: V(), dU: V(), dN: V(), qW: 0.1, qH: 0.05, aspect: 2, thick: 0, drawn: false,
    brokenT: 0, glow: 0, flickS: 0, onBeat: false, ink: inkCol, fadeT: 0, fadeFrom: 1, pc: makePieces(), np: 0, room: 1, drip: 0, heat: 0, atmoAcc: 0, atmoN: 0,
    hit: { pos: null, right: null, up: null, normal: null, hw: 0, hh: 0 },
  }));
  for (const r of ring.items) { r.hit.pos = r.dpos; r.hit.right = r.dR; r.hit.up = r.dU; r.hit.normal = r.dN; }
  const byKey = new Map();

  // ---- traces: the receding memories of cut words --------------------------------------------------------------------
  const traces = createRing(4, () => ({ row: -1, from: V(), to: V(), pose: makePoseRec(), quat: new THREE.Quaternion(), h: 0.07, t0: 0, life: 4,
    sink: false, tint: [1, 1, 1], seed: 0, dist0: 1 }));

  let now = 0, lastT = null, frameNo = 0, frameDt = 0;
  let energy = ZERO_ENERGY;
  let mk = 1;
  let words = null, wordById = new Map();
  let subscribed = false;
  const offs = [];
  const st = { opened: 0, breaks: 0, beatBreaks: 0, riderBreaks: 0, traces: 0, melts: 0, instances: 0, particles: 0, refused: 0 };

  function palette() {
    const d = domeOf();
    const p = d && d.preset;
    const base = (p && p.palette) || paletteFor((p && p.id) || DEFAULT_PALETTE_ID);
    if (tint && tint.isColor) return { ...base, hot: '#' + tint.getHexString() };
    return base;
  }

  function wordOf(key) {
    const c = env();
    if (c && c.words !== words) {
      words = c.words; wordById = new Map();
      if (Array.isArray(words)) for (const w of words) wordById.set(w.id, w);
    }
    return wordById.get(key) || null;
  }

  function subscribe() {
    const c = env();
    if (subscribed || !c || typeof c.on !== 'function') return;
    subscribed = true;
    offs.push(c.on('wordcut', (ev) => { const r = ev && byKey.get(ev.id); if (r) shatter(r, ev.point, ev.dir, !!ev.onBeat); }));
    offs.push(c.on('cut', (ev) => {
      if (!ev || !ev.word) return;
      const want = String(ev.word).toUpperCase();
      let best = null, bd = Infinity;
      for (const r of ring.items) {
        if (!r.busy || !r.rider || r.state === 'broken' || r.state === 'print' || r.text !== want) continue;
        const p = ev.point || r.dpos;
        const d = (p.x - r.dpos.x) ** 2 + (p.y - r.dpos.y) ** 2 + (p.z - r.dpos.z) ** 2;
        if (d < bd) { bd = d; best = r; }
      }
      if (best) { st.riderBreaks++; shatter(best, ev.point, ev.dir, !!ev.onBeat); }
    }));
    offs.push(c.on('wordpass', (ev) => { const r = ev && byKey.get(ev.id); if (r) { r.passing = true; st.melts++; } }));
  }

  function open(key, text, strong) {
    const row = atlas.acquire(text);
    if (row < 0) { st.refused++; return null; }
    const { item: r, wasBusy } = ring.take();
    if (wasBusy) retire(r, true);
    r.key = key; r.text = String(text).toUpperCase(); r.strong = !!strong; r.row = row;
    const pal = palette();
    r.kind = materialFor(text, strong).kind;
    r.look = lookOf(r.kind, pal); r.plainLook = lookOf('plain', pal);
    r.side = sideOfKey(key);
    let h = 0; for (let i = 0; i < r.text.length; i++) h = (h * 31 + r.text.charCodeAt(i)) >>> 0;
    r.seed = (h % 1000) / 1000;
    r.state = 'new'; r.touched = false; r.rider = false; r.passing = false; r.drawn = false;
    r.flyT = -99; r.imprintT = -99; r.glow = 0; r.flickS = 0; r.atmoAcc = 0; r.atmoN = 0;
    const ink = strong ? lookOf('gel', pal).tint : null;
    r.ink = ink ? [Math.min(1, ink[0] * 1.1), Math.min(1, ink[1] * 1.1), Math.min(1, ink[2] * 1.1)] : inkCol;
    byKey.set(key, r);
    st.opened++;
    return r;
  }

  function retire(r, reused = false) {
    if (r.key != null && byKey.get(r.key) === r) byKey.delete(r.key);
    if (r.row >= 0) atlas.release(r.row);
    r.row = -1; r.key = null; r.state = 'new';
    if (!reused) ring.free(r);
  }

  const copyP = (a, b) => { b.x = a.x; b.y = a.y; b.z = a.z; };
  function copyPose(src, dst) { copyP(src.pos, dst.pos); copyP(src.right, dst.right); copyP(src.up, dst.up); copyP(src.normal, dst.normal); dst.h = src.h; }

  /** The quad's size for a pose (letters h tall) and the base orientation of a pose. */
  function sizeOf(r, h) {
    const inf = atlas.info[r.row];
    const mpp = atlas.mpp(r.row, h);
    r.qW = inf.wPx * mpp; r.qH = inf.hPx * mpp; r.aspect = inf.aspect;
  }
  function baseQuat(pose, out) {
    va.set(pose.right.x, pose.right.y, pose.right.z); vb.set(pose.up.x, pose.up.y, pose.up.z); vc.set(pose.normal.x, pose.normal.y, pose.normal.z);
    mb.makeBasis(va, vb, vc);
    return out.setFromRotationMatrix(mb);
  }
  function axesOf(r) { r.dR.copy(X).applyQuaternion(r.dquat); r.dU.copy(Y).applyQuaternion(r.dquat); r.dN.copy(Z).applyQuaternion(r.dquat); }

  // ---- the frame -----------------------------------------------------------------------------------------------------
  function begin() {
    subscribe();
    const c = env();
    const t = c ? c.time() : (lastT == null ? 0 : lastT + 1 / 60);
    let dt = lastT == null ? 0 : t - lastT;
    lastT = t;
    if (!(dt > 0) || dt > 2) dt = 0;      // a pause or a seek: the effects hold still
    else if (dt > 0.1) dt = 0.1;          // a slow frame is a slow frame, never a jump
    now += dt;
    frameNo++;
    energy = (c && c.energy) || ZERO_ENERGY;
    mk = motionK();
    frameDt = dt;
    for (const r of ring.items) r.touched = false;
  }

  function put(key, text, strong, pose, opacity, grow = 1, onVideo = false) {
    let r = byKey.get(key);
    if (!r) { r = open(key, text, strong); if (!r) return false; }
    r.touched = true;
    if (r.state === 'broken') return true;
    if (r.state === 'fading') r.state = r.flyT > -99 ? 'fly' : 'new';
    copyPose(pose, r.pose);
    r.opacity = opacity;
    const w = wordOf(key);
    r.rider = !!(w && w.card);
    if (onVideo) {
      r.state = 'print';
      copyPose(pose, r.printPose);
    } else if (r.state === 'print') {
      r.state = 'fly'; r.flyT = now; r.imprintT = now;
    } else if (r.state === 'new') {
      r.state = 'fly'; r.flyT = now - LIFT.s;
    }
    return true;
  }

  /**
   * Shatter a word from where the shot hit it (point, field coordinates; dir the shot's way, onBeat a perfect):
   * its pieces (wedges round the hit, or a hologram's bands) fly outward and away from the player, the material's
   * debris and the impact at the hit point, a trace that stays.
   */
  function shatter(r, point, dir, onBeat) {
    if (r.state === 'broken' || r.row < 0) return;
    if (!r.drawn) { compose(r); }
    r.hit.hw = r.qW * 0.42; r.hit.hh = r.qH * 0.3;
    hitLocal(point, r.hit, pnt);
    const thickMin = (level.materials ? r.look.depth : r.plainLook.depth) * r.pose.h * (r.rider ? DRAW.riderDepthK : 1) * 0.7;
    r.thick = Math.max(r.thick, thickMin);
    const look = level.materials ? r.look : r.plainLook;
    const sh = shatterOf(look.brk);
    const n = shatterPieces(look.brk, pnt, r.hit, onBeat, mk, rnd, pieceRecs);
    const qH = Math.max(1e-6, r.qH);
    // the shot's own way, laid along: the pieces carry a little of it (they go where the shot went)
    if (dir && Number.isFinite(dir.x)) vs.set(dir.x, dir.y, dir.z).normalize(); else vs.copy(r.dN).negate();
    // away from the player only as far as the room before the video allows (behind it, the screen would hide them)
    const room = roomBehind(r.dpos.length());
    r.room = room;
    for (let i = 0; i < n; i++) {
      const p = pieceRecs[i], pc = r.pc[i];
      pc.quat.copy(r.dquat);
      pc.off.set(p.cx, p.cy, 0);
      // the impact: the pieces start a hair apart and burst out fast, then slow (drag) and drift
      const pl = Math.hypot(p.vx, p.vy) || 1, gap = BREAK.gapK * r.qH;
      pc.pos.copy(r.dpos).addScaledVector(r.dR, p.cx + (p.vx / pl) * gap).addScaledVector(r.dU, p.cy + (p.vy / pl) * gap);
      pc.vel.copy(r.dR).multiplyScalar(p.vx * BREAK.burstK).addScaledVector(r.dU, p.vy * BREAK.burstK)
        .addScaledVector(r.dN, p.vz * room + BREAK.offScreenMps * mk * (1 - room)).addScaledVector(vs, BREAK.carryMps * mk * room);
      pc.axis.copy(r.dR).multiplyScalar(p.ax).addScaledVector(r.dU, p.ay);
      if (pc.axis.lengthSq() < 1e-9) pc.axis.copy(r.dR); else pc.axis.normalize();
      pc.spin = p.spin; pc.twist = p.twist; pc.gravity = p.gravity;
      // the shader's clip lines are in letter heights (its vQ), the pieces' in metres
      pc.clip[0] = p.c1[0]; pc.clip[1] = p.c1[1]; pc.clip[2] = p.c1[2] / qH; pc.clip[3] = p.c1[3];
      pc.clip2[0] = p.c2[0]; pc.clip2[1] = p.c2[1]; pc.clip2[2] = p.c2[2] / qH; pc.clip2[3] = p.c2[3];
    }
    r.np = n;
    r.drip = sh.drip; r.heat = sh.heat;
    r.state = 'broken'; r.brokenT = now; r.onBeat = onBeat;
    r.glow = (onBeat ? DRAW.glowBeat : DRAW.glowOff) + sh.heat * 0.5;
    r.flickS = sh.flicker > 0 && mk > 0.75 ? sh.flicker : 0;
    st.breaks++; if (onBeat) st.beatBreaks++;
    debris(r, look, onBeat);
    spawnTrace(r, look);
  }

  function debris(r, look, onBeat) {
    const b = burstOf(look.brk, onBeat, level.spark, mk);
    const inf = atlas.info[r.row];
    const sk = Math.max(1, r.pose.h / DRAW.nearH);
    const col = look.spark, bright = onBeat ? 1.25 : 1;
    const np = inf.np || 0;
    const sv = b.speed * (onBeat ? BREAK.beatK : 1) * (0.6 + 0.4 * mk);
    for (let i = 0; i < b.count; i++) {
      // from the letters, mostly near the hit
      let px = pnt.x, py = pnt.y;
      if (np) {
        const j = (i * 13 + Math.floor(r.seed * 97)) % np;
        const lx = inf.points[j * 2] * r.qW, ly = inf.points[j * 2 + 1] * r.qH;
        const near = 0.35 + 0.5 * rnd();
        px = pnt.x + (lx - pnt.x) * near; py = pnt.y + (ly - pnt.y) * near;
      }
      va.copy(r.dpos).addScaledVector(r.dR, px).addScaledVector(r.dU, py);
      let rx = px - pnt.x, ry = py - pnt.y;
      const rl = Math.hypot(rx, ry);
      if (rl < 1e-5) { const a = rnd() * Math.PI * 2; rx = Math.cos(a); ry = Math.sin(a); } else { rx /= rl; ry /= rl; }
      const j1 = rnd() - 0.5, j2 = rnd() - 0.5, j3 = rnd() - 0.5, u = 0.4 + rnd() * 0.6;
      // outward from the hit in the word's plane, and back, away from the eye
      const ox = r.dR.x * rx + r.dU.x * ry, oy = r.dR.y * rx + r.dU.y * ry, oz = r.dR.z * rx + r.dU.z * ry;
      const back = 0.45 * sv * (r.room == null ? 1 : r.room);
      let vx, vy, vz;
      switch (look.brk) {
        case 'sparks': vx = ox * sv * u + j1 * sv * 0.4; vy = oy * sv * u + j2 * sv * 0.4 + b.up; vz = oz * sv * u + j3 * sv * 0.4; break;
        case 'scan': { const sg = rx >= 0 ? 1 : -1; vx = r.dR.x * sg * sv * u + j1 * 0.05; vy = r.dR.y * sg * sv * u + j2 * 0.05 + b.up; vz = r.dR.z * sg * sv * u + j3 * 0.05; break; }
        case 'drips': vx = ox * sv * 0.4 + j1 * sv * 0.3; vy = -sv * u * 0.5; vz = oz * sv * 0.4 + j3 * sv * 0.3; break;
        default: vx = ox * sv * u + j1 * sv * 0.45; vy = oy * sv * u + j2 * sv * 0.45 + b.up; vz = oz * sv * u + j3 * sv * 0.45;
      }
      vx -= r.dN.x * back; vy -= r.dN.y * back; vz -= r.dN.z * back;
      const sz = b.size * sk * (0.7 + rnd() * 0.6);
      sparks.spawn(va.x, va.y, va.z, vx, vy, vz, sz, b.life * (0.75 + rnd() * 0.5), col[0] * bright, col[1] * bright, col[2] * bright, 0.9,
        b.shape, b.gravity, b.drag, 0, b.flicker * (0.6 + rnd() * 0.4));
    }
    // the impact: a small soft bloom of the material's light where the shot went in, a ring for chrome
    va.copy(r.dpos).addScaledVector(r.dR, pnt.x).addScaledVector(r.dU, pnt.y).addScaledVector(r.dN, 0.01);
    sparks.spawn(va.x, va.y, va.z, 0, 0, 0, r.qH * 0.35, 0.28, col[0], col[1], col[2], 0.45, SHAPE.dot, 0, 0, r.qH * 0.9);
    if (b.ring) sparks.spawn(va.x, va.y, va.z, 0, 0, 0, 0.012 * sk, 0.7, col[0], col[1], col[2], 0.8, SHAPE.ring, 0, 0, r.qW * 0.9 / 0.7);
    if (onBeat && level.spark > 0.3) {
      // the perfect hit: a gold ring opening from the hit, a second one after it, a glint and a soft gold swell
      const g = DRAW.gold;
      sparks.spawn(va.x, va.y, va.z, 0, 0, 0, 0.02 * sk, 0.6, g[0], g[1], g[2], 0.95, SHAPE.ring, 0, 0, r.qW * 0.75 / 0.6);
      sparks.spawn(va.x, va.y, va.z, 0, 0, 0, 0.01 * sk, 0.85, g[0], g[1], g[2], 0.6, SHAPE.ring, 0, 0, r.qW * 0.45 / 0.85);
      sparks.spawn(va.x, va.y, va.z, 0, 0, 0, 0.05 * sk, 0.4, 1, 0.97, 0.85, 0.95, SHAPE.star, 0, 0, 0.06 * sk);
      sparks.spawn(va.x, va.y, va.z, 0, 0, 0, r.qW * 0.3, 0.5, g[0], g[1], g[2], 0.24, SHAPE.dot, 0, 0, r.qW * 0.35);
      for (let i = 0; i < 10; i++) {
        const a = (i / 10) * Math.PI * 2 + rnd() * 0.4, s = sv * (0.9 + rnd() * 0.5);
        const ox = r.dR.x * Math.cos(a) + r.dU.x * Math.sin(a), oy = r.dR.y * Math.cos(a) + r.dU.y * Math.sin(a), oz = r.dR.z * Math.cos(a) + r.dU.z * Math.sin(a);
        sparks.spawn(va.x, va.y, va.z, ox * s, oy * s, oz * s, 0.006 * sk, 0.55, g[0], g[1], g[2], 0.9, SHAPE.streak, 0.3, 1.8, 0, 0);
      }
    }
  }

  function spawnTrace(r, look) {
    if (level.traces <= 0) return;
    let busy = 0, oldest = null;
    for (const t of traces.items) if (t.busy) { busy++; if (!oldest || t.t0 < oldest.t0) oldest = t; }
    if (busy >= level.traces && oldest) { atlas.release(oldest.row); oldest.row = -1; traces.free(oldest); }
    const { item: t, wasBusy } = traces.take();
    if (wasBusy && t.row >= 0) atlas.release(t.row);
    atlas.hold(r.row);
    t.row = r.row; t.h = r.pose.h; t.t0 = now + DRAW.traceDelayS; t.life = level.traceS; t.seed = r.seed;
    t.sink = r.kind === 'glass' || r.kind === 'gel';
    t.from.copy(r.dpos);
    t.dist0 = Math.max(0.2, r.dpos.length());
    if (t.sink) t.to.copy(r.dpos).multiplyScalar(1.35).add(vb.set(0, -DRAW.traceSinkM, 0));
    // back toward the video, never toward the player (a word shot on the video already sits out there)
    else t.to.copy(r.dpos).normalize().multiplyScalar(Math.max(DRAW.traceBackM, t.dist0 + 0.6)).add(vb.set(0, 0.15, 0));
    const tl = level.materials ? look.tint : r.plainLook.tint;
    t.tint[0] = Math.min(1, tl[0] * 0.7 + 0.3); t.tint[1] = Math.min(1, tl[1] * 0.7 + 0.3); t.tint[2] = Math.min(1, tl[2] * 0.7 + 0.3);
    st.traces++;
  }

  /** Where and how a live word is drawn this frame (writes dpos, dquat, the axes, thick, and returns print). */
  function compose(r) {
    const P = r.pose;
    sizeOf(r, P.h);
    baseQuat(P, r.dquat);
    r.dpos.set(P.pos.x, P.pos.y, P.pos.z);
    let print = 0;
    const depth = (level.materials ? r.look.depth : r.plainLook.depth) * P.h * (r.strong ? DRAW.strongDepthK : 1);
    if (r.state === 'print') {
      r.thick = 0; print = 1;
    } else if (r.rider) {
      liftOff(now - r.flyT, mk, lift);
      r.thick = depth * DRAW.riderDepthK * lift.thick; print = lift.print;
      // raised lettering: its back on the card's face, its face toward the eye
      r.dpos.x += P.normal.x * r.thick; r.dpos.y += P.normal.y * r.thick; r.dpos.z += P.normal.z * r.thick;
    } else {
      liftOff(now - r.flyT, mk, lift);
      r.thick = depth * lift.thick; print = lift.print;
      const len = Math.hypot(P.pos.x, P.pos.y, P.pos.z);
      // turns only: the middle stays on the words lane's pose, which is the box a shot must hit
      flightShape(flightU(len, PATH.screenDist, PATH.hangDist), r.side, mk, shp);
      qa.setFromAxisAngle(Y, shp.yaw); r.dquat.multiply(qa);
      qa.setFromAxisAngle(X, shp.pitch + lift.peel); r.dquat.multiply(qa);
      // the peel turns about the lower edge, not the middle
      const half = r.qH * 0.5, ph = lift.peel;
      r.dpos.x += half * ((Math.cos(ph) - 1) * P.up.x + Math.sin(ph) * P.normal.x);
      r.dpos.y += half * ((Math.cos(ph) - 1) * P.up.y + Math.sin(ph) * P.normal.y);
      r.dpos.z += half * ((Math.cos(ph) - 1) * P.up.z + Math.sin(ph) * P.normal.z);
    }
    axesOf(r);
    r.drawn = true;
    return print;
  }

  // ---- drawing -------------------------------------------------------------------------------------------------------
  const items = [];
  for (let i = 0; i < 72; i++) items.push({ kind: 0, r: null, i: 0, t: null, d: 0, print: 0 });
  let nItems = 0;
  function item(kind, r, i, t, d, print) {
    if (nItems >= items.length) return;
    const it = items[nItems++];
    it.kind = kind; it.r = r; it.i = i; it.t = t; it.d = d; it.print = print;
  }

  function emit(row, aspect, pos, quat, qW, qH, thick, slices, clip, matId, alpha, mode, tnt, glow, melt, print, seed, ink, clip2 = NO_CLIP) {
    const inf = atlas.info[row];
    vc.copy(Z).applyQuaternion(quat);
    vs.set(qW, qH, 1);
    const S = thick > 1e-4 ? slices : 1;
    for (let i = 0; i < S; i++) {
      const k = S === 1 ? 0 : (S - 1 - i) / (S - 1);
      va.copy(pos).addScaledVector(vc, -k * thick);
      m4.compose(va, quat, vs);
      if (!body.push(m4, inf.rect, clip, matId, k, alpha, mode, tnt, glow, melt, print, seed, aspect, ink, clip2)) return;
    }
  }

  function end() {
    const dt = frameDt;
    // words the words lane stopped drawing are gone (passed and melted, or their card left)
    for (const r of ring.items) {
      if (!r.busy || r.key == null) continue;
      if (r.state === 'broken') { if (now - r.brokenT > BREAK.lifeS) retire(r); continue; }
      if (r.state === 'fading') { if (now - r.fadeT > DRAW.fadeS) retire(r); continue; }
      if (!r.touched) {
        // the words lane stopped drawing it without a cut (it melted, or its card left): let it go softly
        if (r.drawn && r.state === 'fly' && r.opacity > 0.05) { r.state = 'fading'; r.fadeT = now; r.fadeFrom = r.opacity; }
        else retire(r);
      }
    }
    nItems = 0;
    // live words, their imprints, their atmosphere and halos
    sparks.begin();
    for (const r of ring.items) {
      if (!r.busy || r.key == null) continue;
      if (r.state === 'broken') {
        const t = now - r.brokenT;
        for (let i = 0; i < r.np; i++) {
          const pc = r.pc[i];
          pc.vel.y -= pc.gravity * dt;
          pc.vel.multiplyScalar(Math.max(0, 1 - BREAK.dragPerS * dt));
          pc.pos.addScaledVector(pc.vel, dt);
          qa.setFromAxisAngle(pc.axis, pc.spin * dt); pc.quat.premultiply(qa);
          vb.copy(Z).applyQuaternion(pc.quat);
          qa.setFromAxisAngle(vb, pc.twist * dt); pc.quat.premultiply(qa);
          // it turns about its own middle: the copy of the word sits off that middle by the piece's offset
          pc.ctr.copy(pc.off).applyQuaternion(pc.quat).negate().add(pc.pos);
          item(1, r, i, null, pc.pos.lengthSq(), t);
        }
        continue;
      }
      if (r.state === 'fading') { item(4, r, 0, null, r.dpos.lengthSq(), 0); continue; }
      const print = compose(r);
      item(0, r, 0, null, r.dpos.lengthSq(), print);
      if (now - r.imprintT < LIFT.imprintS) item(2, r, 0, null, r.printPose.pos.x ** 2 + r.printPose.pos.y ** 2 + r.printPose.pos.z ** 2 + 0.01, 0);
      if (r.state !== 'print') {
        const look = level.materials ? r.look : r.plainLook;
        const atmo = level.atmosphere === 'all' || (level.atmosphere === 'strong' && r.strong);
        if (atmo && atlas.info[r.row].np) shed(r, look, dt, print);
        if (level.halo && r.strong) {
          const b = energy.bass || 0;
          sparks.sticky(r.dpos.x - r.dN.x * 0.02, r.dpos.y - r.dN.y * 0.02, r.dpos.z - r.dN.z * 0.02, r.qW * DRAW.haloK * (1 + 0.08 * b),
            look.spark[0], look.spark[1], look.spark[2], (0.13 + 0.15 * b) * r.opacity * (1 - print), SHAPE.dot);
        }
      }
    }
    // traces
    for (const t of traces.items) {
      if (!t.busy) continue;
      const u = (now - t.t0) / t.life;
      if (u > 1) { atlas.release(t.row); t.row = -1; traces.free(t); continue; }
      if (u < 0) continue;
      const e = smooth(u);
      t.pose.pos.x = t.from.x + (t.to.x - t.from.x) * e; t.pose.pos.y = t.from.y + (t.to.y - t.from.y) * e; t.pose.pos.z = t.from.z + (t.to.z - t.from.z) * e;
      facing(t.pose);
      item(3, null, 0, t, t.pose.pos.x ** 2 + t.pose.pos.y ** 2 + t.pose.pos.z ** 2, 0);
    }
    sparks.step(dt);
    // far to near, so the blended edges and the glass lie over what is behind them
    for (let i = 1; i < nItems; i++) {
      const it = items[i];
      let j = i - 1;
      while (j >= 0 && items[j].d < it.d) { const a = items[j]; items[j] = items[j + 1]; items[j + 1] = a; j--; }
    }
    body.begin();
    body.uniforms.uTime.value = now;
    body.uniforms.uHat.value = Math.min(1, energy.hat || 0) * (0.5 + 0.5 * mk);
    const slices = level.slices;
    for (let n = 0; n < nItems; n++) {
      const it = items[n];
      if (it.kind === 3) { drawTrace(it.t); continue; }
      const r = it.r;
      const look = level.materials ? r.look : r.plainLook;
      const matId = level.materials ? MAT_ID[r.kind] : MAT_ID.plain;
      tintCol[0] = look.tint[0]; tintCol[1] = look.tint[1]; tintCol[2] = look.tint[2];
      if (it.kind === 0) {
        const melt = r.passing && !r.rider ? meltOf(r.opacity) : 0;
        emit(r.row, r.aspect, r.dpos, r.dquat, r.qW, r.qH, r.thick, slices, NO_CLIP, matId, r.opacity, 0, tintCol, r.kind === 'ember' ? 0.2 : 0, melt, it.print, r.seed, r.ink);
      } else if (it.kind === 4) {
        const f = Math.min(1, (now - r.fadeT) / DRAW.fadeS);
        emit(r.row, r.aspect, r.dpos, r.dquat, r.qW, r.qH, r.thick, slices, NO_CLIP, matId, r.fadeFrom * (1 - f), 0, tintCol, 0, 0.35 + 0.65 * f, 0, r.seed, r.ink);
      } else if (it.kind === 2) {
        const P = r.printPose;
        sizeOf(r, P.h);
        baseQuat(P, qb);
        vb.set(P.pos.x, P.pos.y, P.pos.z);
        const a = DRAW.imprintAlpha * (1 - (now - r.imprintT) / LIFT.imprintS);
        emit(r.row, r.aspect, vb, qb, r.qW, r.qH, 0, 1, NO_CLIP, matId, a, 0, tintCol, 0, 0, 1, r.seed, r.ink);
        sizeOf(r, r.pose.h);
      } else {
        const pc = r.pc[it.i];
        const t = it.print;
        let alpha = 1 - smooth((t - (BREAK.lifeS - BREAK.meltS)) / BREAK.meltS);
        if (r.flickS > 0 && t < r.flickS) alpha *= 0.55 + 0.45 * (0.5 + 0.5 * Math.sin(t * 34 + it.i * 2));
        // ember keeps its heat longer, gel sags and drips as it falls
        const glow = r.glow * Math.exp(-t * (r.heat > 0.5 ? 1.6 : 3.5)) + (r.kind === 'ember' ? 0.3 : 0);
        const melt = r.drip > 0 ? Math.min(0.7, r.drip * t) : 0;
        const pieceSlices = Math.max(3, Math.round(slices * DRAW.pieceSlicesK));
        emit(r.row, r.aspect, pc.ctr, pc.quat, r.qW, r.qH, r.thick, pieceSlices, pc.clip, matId, alpha, 0, tintCol, glow, melt, 0, r.seed, r.ink, pc.clip2);
      }
    }
    body.end();
    sparks.end();
    st.instances = body.count(); st.particles = sparks.drawn();
  }

  function shed(r, look, dt, print) {
    const a = atmosphereOf(look.kind);
    const inf = atlas.info[r.row];
    const voice = 0.25 + 0.75 * Math.min(1, energy.mid || 0);
    r.atmoAcc += a.rate * voice * level.spark * mk * (1 - print) * dt;
    const sk = Math.max(1, r.pose.h / DRAW.nearH);
    let guard = 0;
    while (r.atmoAcc >= 1 && guard++ < 8) {
      r.atmoAcc -= 1;
      const j = (r.atmoN++ * 7 + Math.floor(r.seed * 53)) % inf.np;
      const px = inf.points[j * 2] * r.qW, py = inf.points[j * 2 + 1] * r.qH;
      va.copy(r.dpos).addScaledVector(r.dR, px).addScaledVector(r.dU, py).addScaledVector(r.dN, 0.004);
      const j1 = rnd() - 0.5, j2 = rnd() - 0.5, j3 = rnd() - 0.5;
      sparks.spawn(va.x, va.y, va.z, j1 * a.speed * 2, j2 * a.speed + a.speed * 0.5, j3 * a.speed, a.size * sk * (0.7 + rnd() * 0.6),
        a.life * (0.7 + rnd() * 0.6), look.spark[0], look.spark[1], look.spark[2], 0.7 * r.opacity, a.shape, a.gravity, 0.6, 0, 0);
    }
    if (r.atmoAcc > 4) r.atmoAcc = 0;
  }

  function drawTrace(t) {
    const u = Math.max(0, (now - t.t0) / t.life);
    const bar = energy.barPhase || 0;
    const alpha = DRAW.traceAlpha * Math.pow(Math.sin(Math.PI * Math.min(1, u)), 1.2) * (0.78 + 0.22 * Math.cos(2 * Math.PI * bar));
    if (alpha < 0.005) return;
    const dist = Math.hypot(t.pose.pos.x, t.pose.pos.y, t.pose.pos.z);
    const h = t.sink ? t.h : t.h * Math.max(1, dist / t.dist0) * 0.8;
    const inf = atlas.info[t.row];
    const mpp = atlas.mpp(t.row, h);
    baseQuat(t.pose, t.quat);
    vb.set(t.pose.pos.x, t.pose.pos.y, t.pose.pos.z);
    emit(t.row, inf.aspect, vb, t.quat, inf.wPx * mpp, inf.hPx * mpp, 0, 1, NO_CLIP, 0, alpha, 2, t.tint, 0.2, 0, 0, t.seed, inkCol);
  }

  return {
    begin, put, end,
    /**
     * Round 8 (lane OVER): break a word by itself, with no shot (cut.overdub: the level's words break on their own time
     * while the owner records over it). point: where (field coordinates; its centre when null). Returns whether it broke.
     */
    breakKey(key, point = null) {
      const r = byKey.get(key);
      if (!r || r.state === 'broken') return false;
      shatter(r, point || r.dpos, null, false);
      return true;
    },
    /** Numbers for the probe. slots, used and drawn keep the plain drawing's meaning. */
    stats() {
      let used = 0, broken = 0, tr = 0;
      for (const r of ring.items) if (r.busy && r.key != null) { used++; if (r.state === 'broken') broken++; }
      for (const t of traces.items) if (t.busy) tr++;
      return { slots, used, drawn: used, look: levelName, broken, traces: tr, instances: st.instances, particles: st.particles,
        atlas: atlas.stats(), opened: st.opened, breaks: st.breaks, beatBreaks: st.beatBreaks, riderBreaks: st.riderBreaks,
        tracesMade: st.traces, melts: st.melts, refused: st.refused, listening: subscribed, drawCalls: (st.instances ? 1 : 0) + (st.particles ? 1 : 0) };
    },
    /** The material a word wears (for the probe). */
    materialOf: (text, strong) => materialFor(text, strong).kind,
    dispose() {
      for (const off of offs) { try { off(); } catch (e) { /* ignore */ } }
      try { offOpt(); } catch (e) { /* ignore */ }
      body.dispose(); sparks.dispose(); atlas.dispose();
      byKey.clear();
    },
  };
}
