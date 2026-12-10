/* ============================================================================
 * dome/cut/words/cursor.js - the words lane's clock cursor, each word's path
 * and its target box (lane WORDS, round 2; lane WORDSHOT, round 4). Pure: no
 * three.js, no DOM.
 *
 * The cursor walks cut.words on cut.time() and says when the clock crosses a
 * word's showAt ('wordshow') and flyAt ('wordfly'), like the contract's beat
 * tick: nothing is said across a seek (the clock going back, or jumping ahead
 * by more than SEEK_S), the cursor only moves to the new place.
 *
 * The path is where a lone word is at a time, and it is the ONE truth for
 * both the drawing (draw.js adds only turns about the centre) and the box a
 * shot must hit (cut.live.words, written by writeLive):
 *   show   printed flat on the video picture from showAt, rising out of it;
 *   fly    from flyAt (PLAY.leadS before its kick) it lifts off and drifts
 *          slowly out toward the player, growing, to the place it hangs
 *          (about two and a half metres) by cutAt;
 *   hang   it floats there, still growing a little and still coming a little
 *          nearer, for WORDPLAN.hangS;
 *   melt   then it melts over WORDPLAN.meltS ('wordpass' is said as it
 *          begins), and is gone.
 * THE RULE ABOVE ALL RULES (round 4): the word is a target in every one of
 * those frames, from the frame it shows to the last frame of its melt. Its box
 * is generous (PATH.pad and padK around the letters), so a hand that is never
 * steady still hits it.
 * ==========================================================================*/

import { PLAY } from '../core/contract.js';
import { pointAt, hashString, seeded, WORDPLAN } from './plan.js';

export const SEEK_S = 2;   // a clock jump longer than this is a seek: nothing is emitted across it

export const PATH = Object.freeze({
  screenDist: 4.3,              // the video picture's words hang just in front of it (it sits at 4.4 m or more)
  screenAz: 9,                  // ... within this much of its middle, left or right
  screenEl: [4, 20],            // ... and between these elevations (the picture's middle is about 12 degrees up)
  hangDist: 2.5,                // where a word drifts to and hangs: big and readable, well out of arm's reach
  hFar: 0.3, hHang: 0.24,       // a word's letter height on the video and where it hangs (metres): the angle grows
  hangGrow: 0.1,                // it grows by this share more while it hangs
  hangNearM: 0.25,              // and comes this much nearer
  showFadeS: 0.35,              // it rises out of the video over this (never a flash)
  liftS: PLAY.leadS,            // the lift-off: from flyAt it is fully formed on its kick
  hangS: WORDPLAN.hangS,
  meltS: WORDPLAN.meltS,
  cutFadeS: 0.3,                // a shot word's own record goes over this (the drawing shatters it)
  pad: 0.03, padK: 0.22,        // the target box is this much (plus this share of the letter height) larger than the letters
  maxHalfW: 0.58,               // a long word is drawn smaller so it is never wider than about 1.2 m where it hangs
  maxHalfWVideo: 0.85,          // ... nor than about 1.7 m printed on the video
  // round 2 names kept for older readers
  strikeDist: 2.5, hNear: 0.24, passS: WORDPLAN.hangS,
});

/** The cursor: step(words, t, onShow, onFly) calls back for each word whose showAt or flyAt the clock crossed. */
export function createWordCursor() {
  let last = null, words = null;
  const c = {
    /** Forget where the clock was (after new words or a seek): the next step from t emits nothing before t. */
    reset(t) { last = Number.isFinite(t) ? t : null; },
    get last() { return last; },
    step(list, t, onShow, onFly) {
      if (list !== words) { words = list; last = t; return 0; }
      if (!Array.isArray(list) || !Number.isFinite(t)) { last = t; return 0; }
      if (last == null || t < last - 0.05 || t - last > SEEK_S) { last = t; return -1; }
      let told = 0;
      if (t > last) {
        for (const w of list) {
          if (w.showAt > last && w.showAt <= t) { if (onShow) onShow(w); told++; }
          if (w.flyAt > last && w.flyAt <= t) { if (onFly) onFly(w); told++; }
        }
      }
      last = t;
      return told;
    },
  };
  return c;
}

/** Where on the video a word shows (degrees), seeded by its id so it is the same at every replay. */
export function screenSpot(word) {
  const r = seeded(hashString('spot:' + word.id + ':' + word.text));
  return { az: (r() * 2 - 1) * PATH.screenAz, el: PATH.screenEl[0] + r() * (PATH.screenEl[1] - PATH.screenEl[0]) };
}

const ease = (u) => (u <= 0 ? 0 : u >= 1 ? 1 : u * u * (3 - 2 * u));
const DEG = Math.PI / 180;

/** A fresh pose record (allocate once per slot, write in place every frame). */
export function makePose() {
  return { phase: 'hidden', pos: { x: 0, y: 0, z: 0 }, right: { x: 1, y: 0, z: 0 }, up: { x: 0, y: 1, z: 0 }, normal: { x: 0, y: 0, z: 1 },
    yaw: 0, pitch: 0, h: PATH.hFar, hw: 0, hh: 0, opacity: 0, u: 0 };
}

const _a = { x: 0, y: 0, z: 0 }, _b = { x: 0, y: 0, z: 0 };

/** The letter-box half width of a text of height h (metres): bold capitals, about 0.62 of h a letter. */
export function textHalfWidth(text, h) { return h * (0.31 * Math.max(1, String(text).length) + 0.1); }

/** When a lone word is gone: the end of its melt. */
export function goneAt(word) { return word.cutAt + PATH.hangS + PATH.meltS; }
/** When its melt begins ('wordpass'). */
export function meltAt(word) { return word.cutAt + PATH.hangS; }

/**
 * A lone word's pose at t: phase 'hidden' | 'show' | 'fly' | 'hang' | 'melt' | 'gone', the centre, the facing axes,
 * the letter height, the target box half sizes and the opacity. The spot is screenSpot(word) (pass it in to avoid the
 * allocation). Writes into out. A word is a target in every phase but 'hidden' and 'gone'.
 */
export function wordPose(word, t, spot, out = makePose()) {
  const sp = spot || screenSpot(word);
  if (t < word.showAt) { out.phase = 'hidden'; out.opacity = 0; return out; }
  if (t >= goneAt(word)) { out.phase = 'gone'; out.opacity = 0; return out; }
  pointAt(sp.az, sp.el, PATH.screenDist, _a);
  pointAt(word.az, word.el, PATH.hangDist, _b);
  // a long word is drawn smaller, each place by its own room: on the video, and where it hangs
  const fitHang = Math.min(1, PATH.maxHalfW / textHalfWidth(word.text, PATH.hHang * (1 + PATH.hangGrow)));
  const fitVideo = Math.min(1, PATH.maxHalfWVideo / textHalfWidth(word.text, PATH.hFar));
  let x, y, z, h, op = 1, u = 0, fit = fitHang;
  if (t < word.flyAt) {
    out.phase = 'show';
    x = _a.x; y = _a.y; z = _a.z;
    h = PATH.hFar; fit = fitVideo;
    op = Math.min(1, (t - word.showAt) / PATH.showFadeS);
  } else if (t < word.cutAt) {
    out.phase = 'fly';
    u = ease((t - word.flyAt) / Math.max(1e-3, word.cutAt - word.flyAt));
    x = _a.x + (_b.x - _a.x) * u; y = _a.y + (_b.y - _a.y) * u; z = _a.z + (_b.z - _a.z) * u;
    h = PATH.hFar + (PATH.hHang - PATH.hFar) * u;
    fit = fitVideo + (fitHang - fitVideo) * u;
  } else {
    const past = t - word.cutAt;
    const k = Math.min(1, past / (PATH.hangS + PATH.meltS));
    out.phase = past < PATH.hangS ? 'hang' : 'melt';
    const L = Math.hypot(_b.x, _b.y, _b.z) || 1;
    const near = PATH.hangNearM * Math.sin(k * Math.PI / 2);
    // a slow breath up and down, and on toward the player a little
    const bob = 0.02 * Math.sin(past * 1.7 + (word.az || 0));
    x = _b.x - (_b.x / L) * near; y = _b.y - (_b.y / L) * near + bob; z = _b.z - (_b.z / L) * near;
    h = PATH.hHang * (1 + PATH.hangGrow * k);
    op = past < PATH.hangS ? 1 : 1 - (past - PATH.hangS) / PATH.meltS;
    u = 1;
  }
  out.u = u;
  out.pos.x = x; out.pos.y = y; out.pos.z = z;
  out.h = h * fit;
  facing(out);
  const pad = PATH.pad + PATH.padK * out.h;
  out.hh = out.h * 0.5 + pad;
  out.hw = textHalfWidth(word.text, out.h) + pad;
  out.opacity = Math.max(0, Math.min(1, op));
  return out;
}

/** Turn a pose to face the eye (the field's origin): yaw and pitch (order YXZ) and the right, up and normal axes. */
export function facing(out) {
  const p = out.pos;
  const len = Math.hypot(p.x, p.y, p.z) || 1;
  const yaw = Math.atan2(-p.x, -p.z), pitch = Math.asin(Math.max(-1, Math.min(1, p.y / len)));
  out.yaw = yaw; out.pitch = pitch;
  const cy = Math.cos(yaw), sy = Math.sin(yaw), cp = Math.cos(pitch), sp = Math.sin(pitch);
  out.right.x = cy; out.right.y = 0; out.right.z = -sy;
  out.up.x = sp * sy; out.up.y = cp; out.up.z = sp * cy;
  out.normal.x = cp * sy; out.normal.y = -sp; out.normal.z = cp * cy;
  return out;
}

const P3 = (a, b) => { b.x = a.x; b.y = a.y; b.z = a.z; };

/**
 * Write one entry of cut.live.words in place: { id, pos, right, up, hw, hh } from a pose. Returns the next index.
 */
export function putLive(live, i, id, pose) {
  if (!live || !live.list || i >= live.list.length) return i;
  const e = live.list[i];
  e.id = id; P3(pose.pos, e.pos); P3(pose.right, e.right); P3(pose.up, e.up); e.hw = pose.hw; e.hh = pose.hh;
  return i + 1;
}

/**
 * Where a ray from origin along dir (unit) meets a word's box, as the distance along the ray, or -1. cone (degrees) is
 * an extra margin round the box that grows with distance, as a shooter's forgiving aim does. A test helper and the
 * dev stand-in's resolver; the play lane resolves real shots its own way.
 */
export function rayHitsBox(origin, dir, box, coneDeg = 0) {
  const n = { x: box.right.y * box.up.z - box.right.z * box.up.y, y: box.right.z * box.up.x - box.right.x * box.up.z, z: box.right.x * box.up.y - box.right.y * box.up.x };
  const dn = dir.x * n.x + dir.y * n.y + dir.z * n.z;
  if (Math.abs(dn) < 1e-9) return -1;
  const s = ((box.pos.x - origin.x) * n.x + (box.pos.y - origin.y) * n.y + (box.pos.z - origin.z) * n.z) / dn;
  if (!(s > 0)) return -1;
  const px = origin.x + dir.x * s - box.pos.x, py = origin.y + dir.y * s - box.pos.y, pz = origin.z + dir.z * s - box.pos.z;
  const lx = px * box.right.x + py * box.right.y + pz * box.right.z, ly = px * box.up.x + py * box.up.y + pz * box.up.z;
  const m = s * Math.tan(coneDeg * DEG);
  return Math.abs(lx) <= box.hw + m && Math.abs(ly) <= box.hh + m ? s : -1;
}

export { DEG };
