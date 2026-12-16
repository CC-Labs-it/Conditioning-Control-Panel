/* Trails under a finger (owner 2026-11-29, after a play on his iPhone: "Starburst doesnt do anything"). A finger has
 * no cursor to follow, so a tap becomes the trail's stage: the equipped trail's own particles are laid on the tap's
 * circle and burst out of it, and the trail words stand in a ring around it, wobbling and turning, then let go.
 * A mouse or a pen keeps the ordinary trail; a finger that drags still leaves it too.
 * Everything here is pure (layout, caps, the choice of form) so it is tested without a page; the drawing stays in
 * trail-renderer.js, dust and collection-trail.js, which paint the ring with each trail's own art.
 * The numbers the owner may want to tune sit together in TOUCH_TRAIL. */

export const TOUCH_TRAIL = Object.freeze({
  ringRadius: 22,       // px: the circle the particles sit on (the Pink Cursor's tap ring ends at about 24 px)
  dust: Object.freeze({ trail: 26, starburst: 34, word_comet: 28 }),   // particles one tap lays on the ring, per dust trail
  dustSpeed: 46,        // px a second: how fast dust leaves the ring
  sampleStep: 5,        // px between collection-trail samples on the ring (the trail's own spacing behind a cursor)
  accents: 3,           // collection trails: the bursts each family draws at a turn, spread round the ring
  particleGap: 150,     // ms: taps closer than this add no new particle ring
  particleRings: 4,     // particle rings alive at once; a tap past that is skipped until one fades
  particleLife: 1000,   // ms a particle ring counts as alive for that cap (the longest dust life)
  wordRadius: 56,       // px: the word ring around a bare tap
  wordPad: 8,           // px kept clear around the main button when the tap lands on it
  wordsPerRing: 4,      // words standing in one ring
  wordIn: 170,          // ms: words grow out to the ring
  wordHold: 650,        // ms: words hold, wobbling and turning
  wordOut: 430,         // ms: words drift out and fade
  release: 200,         // ms: a ring pushed out by a newer one fades over this, never cut
  wobble: 3.2,          // px of radial wobble
  wobbleHz: 2.1,        // wobbles a second
  tilt: .09,            // rad each word rocks either side
  spin: .55,            // rad a second the ring turns
  wordGap: 280,         // ms: taps closer than this add no new word ring (about 3.5 rings a second at most)
  wordRings: 2,         // word rings alive; a third lets the oldest go
  labelDim: .22,        // a word over the button's label is drawn at this share of its alpha
  edge: Object.freeze({ x: 34, y: 18 }),   // px a word ring keeps from the screen's edges (about half a word)
});

const TAU = Math.PI * 2;

/** Which form a pointer gets: a finger plays the tap form, a mouse or pen the cursor trail. Per event, so a laptop
 *  with a touch screen gets each form from its own input. */
export const trailForm = (pointerType) => (pointerType === 'touch' ? 'touch' : 'cursor');

/** True when a touch should play its form now: not paused, not calm (gentle or reduced motion), no sheet or card. */
export function touchWanted({ pointerType, paused = false, calm = false, hidden = false, covered = false } = {}) {
  return trailForm(pointerType) === 'touch' && !paused && !calm && !hidden && !covered;
}

/** n points spread round a circle of radius r from angle phase, each with its outward normal. */
export function ringPoints(cx, cy, r, n, phase = 0) {
  const out = [];
  for (let k = 0; k < n; k++) {
    const a = phase + (k * TAU) / n, nx = Math.cos(a), ny = Math.sin(a);
    out.push({ x: cx + nx * r, y: cy + ny * r, nx, ny, a });
  }
  return out;
}

/** Samples a collection trail lays on a ring of radius r, at its own spacing behind a cursor. */
export const ringSamples = (r, step = TOUCH_TRAIL.sampleStep) => Math.max(8, Math.round((TAU * r) / step));

/** A rate and population cap: a tap is taken when `gap` ms have passed since the last one taken and fewer than
 *  `alive` taken taps are younger than `life` ms. */
export function tapGate({ gap, alive = Infinity, life = Infinity }) {
  let taken = [];
  return {
    accept(now) {
      taken = taken.filter((t) => now - t < life);
      const last = taken.length ? taken[taken.length - 1] : -Infinity;
      if (now - last < gap || taken.length >= alive) return false;
      taken.push(now);
      return true;
    },
    reset() { taken = []; },
    get alive() { return taken.length; },
  };
}

/** The word ring's radii. A bare tap gets a circle; a tap on the main button gets an ellipse round the whole button,
 *  so the words stand clear of its label. rect = {left, top, width, height} or null. */
export function wordRadii(x, y, rect, cfg = TOUCH_TRAIL) {
  const r = cfg.wordRadius;
  if (!rect || !inRect(x, y, rect, cfg.wordPad)) return { rx: r, ry: r };
  // half extents from the tap to the far edges of the button, padded; an ellipse of sqrt(2) times those holds the box
  const dx = Math.max(x - rect.left, rect.left + rect.width - x) + cfg.wordPad;
  const dy = Math.max(y - rect.top, rect.top + rect.height - y) + cfg.wordPad;
  return { rx: Math.max(r, dx * Math.SQRT2), ry: Math.max(r * .8, dy * Math.SQRT2) };
}

/** A word ring kept on screen: radii no wider than the view allows, and the centre moved in just enough that no word
 *  is cut by an edge. view = {width, height} or null (no limit). */
export function fitRing(x, y, rx, ry, view, cfg = TOUCH_TRAIL) {
  if (!view || !(view.width > 0) || !(view.height > 0)) return { x, y, rx, ry };
  const { x: mx, y: my } = cfg.edge;
  const fx = Math.max(8, Math.min(rx, view.width / 2 - mx)), fy = Math.max(8, Math.min(ry, view.height / 2 - my));
  const clamp = (v, lo, hi) => (lo > hi ? (lo + hi) / 2 : Math.max(lo, Math.min(hi, v)));
  return { x: clamp(x, mx + fx, view.width - mx - fx), y: clamp(y, my + fy, view.height - my - fy), rx: fx, ry: fy };
}

export function inRect(x, y, rect, pad = 0) {
  return !!rect && x >= rect.left - pad && x <= rect.left + rect.width + pad && y >= rect.top - pad && y <= rect.top + rect.height + pad;
}

/** Envelope of one word ring at `now`: 0..1, IN then hold then OUT, and a quick fade once released. */
export function ringAlpha(ring, now, cfg = TOUCH_TRAIL) {
  const age = now - ring.at;
  if (age < 0) return 0;
  let a;
  if (age < cfg.wordIn) a = age / cfg.wordIn;
  else if (age < cfg.wordIn + cfg.wordHold) a = 1;
  else a = Math.max(0, 1 - (age - cfg.wordIn - cfg.wordHold) / cfg.wordOut);
  if (ring.releasedAt != null) a *= Math.max(0, 1 - (now - ring.releasedAt) / cfg.release);
  return a;
}

export const ringDone = (ring, now, cfg = TOUCH_TRAIL) =>
  now - ring.at >= cfg.wordIn + cfg.wordHold + cfg.wordOut || (ring.releasedAt != null && now - ring.releasedAt >= cfg.release);

/** Where each word of a ring stands at `now`: {slot, x, y, tilt, alpha, grow}. Words start pulled in and small, grow
 *  out to the ring, wobble on it while it turns, and drift a little further out as they fade. */
export function wordRingLayout(ring, now, cfg = TOUCH_TRAIL) {
  const alpha = ringAlpha(ring, now, cfg);
  if (alpha <= 0) return [];
  const age = Math.max(0, now - ring.at), s = age / 1000;
  const inT = Math.min(1, age / cfg.wordIn), easeIn = 1 - (1 - inT) ** 3;
  const outT = Math.max(0, (age - cfg.wordIn - cfg.wordHold) / cfg.wordOut);
  const reach = .62 + .38 * easeIn + .14 * Math.min(1, outT);
  const out = [];
  for (let j = 0; j < ring.count; j++) {
    const a = ring.phase + (j * TAU) / ring.count + s * cfg.spin * ring.turn;
    const wob = cfg.wobble * Math.sin(TAU * cfg.wobbleHz * s + j * 1.9);
    const x = ring.x + Math.cos(a) * (ring.rx * reach + wob), y = ring.y + Math.sin(a) * (ring.ry * reach + wob);
    let wa = alpha;
    if (ring.label && inRect(x, y, ring.label, 4)) wa *= cfg.labelDim;
    out.push({ slot: j, x, y, tilt: cfg.tilt * Math.sin(TAU * cfg.wobbleHz * .5 * s + j * 2.3), alpha: wa, grow: .7 + .3 * easeIn });
  }
  return out;
}

/** The word rings alive: add() makes one when the gate allows it (the oldest past the cap is let go, not cut). */
export function createWordRings(cfg = TOUCH_TRAIL) {
  const gate = tapGate({ gap: cfg.wordGap });
  let rings = [], serial = 0;
  return {
    add(x, y, now, { button = null, label = null, words = 6, view = null } = {}) {
      if (!gate.accept(now)) return null;
      rings = rings.filter((r) => !ringDone(r, now, cfg));
      const live = rings.filter((r) => r.releasedAt == null);
      for (let k = 0; k <= live.length - cfg.wordRings; k++) live[k].releasedAt = now;
      const { rx, ry } = wordRadii(x, y, button, cfg), fit = fitRing(x, y, rx, ry, view, cfg);
      const n = serial++;
      const ring = { x: fit.x, y: fit.y, rx: fit.rx, ry: fit.ry, at: now, releasedAt: null, count: Math.min(cfg.wordsPerRing, words),
        first: (n * cfg.wordsPerRing) % Math.max(1, words), phase: -Math.PI / 2 + n * .61, turn: n % 2 ? -1 : 1, label };
      rings.push(ring);
      return ring;
    },
    /** The rings still drawing at `now` (finished ones are dropped). */
    live(now) { rings = rings.filter((r) => !ringDone(r, now, cfg)); return rings; },
    clear() { rings = []; gate.reset(); },
    get size() { return rings.length; },
  };
}
