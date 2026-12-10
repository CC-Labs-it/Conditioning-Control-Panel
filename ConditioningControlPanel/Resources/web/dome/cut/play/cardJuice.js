/* ============================================================================
 * dome/cut/play/cardJuice.js - the numbers and curves behind the cards' flair
 * and the hit (round 3, lane CARDS; round 4, lane TARGETS: the slice became a
 * shot, so the card now shatters from the hit point, targetShatter.js).
 * Pure: no three.js, no DOM, so the node tests import it bare and cardFx.js /
 * cards.js only read it.
 *
 * The owner, after wave 1 in his headset: "we have to work on the look of
 * those cards, they can be better, have more flair and juice". A trance game:
 * the juice is richer, warmer and deeper, never louder. Every effect has an in
 * and an out, a hit on the beat (a PERFECT) is clearly richer than one off it,
 * a run of hits escalates gently and is capped, and the low motion setting
 * halves what moves and how much of it there is.
 *
 * Units: metres, seconds, colours 0..1 unless a name says 255.
 * ==========================================================================*/

export const JUICE = Object.freeze({
  // the hit (round 4): the cracks of light from the hit point, the ring, the sparks
  seamS: 0.14,              // the cracks of light along the break shine this long
  crackDots: 18,            // dots along each crack at most
  sparks: Object.freeze({ off: 14, on: 26, cap: 44 }),
  ringR: Object.freeze({ off: 0.75, on: 1.05 }),       // the ring's reach, as a share of the card's half height
  embersPerS: 30,           // embers each piece lets go, per second at full motion, while it burns
  streakFull: 12,           // hits in a row that bring the escalation to its top (the hud's streak meter, director's pick)
  escalateTop: 0.5,         // at the top a hit throws half as much again
  // the card in flight
  trailN: 8,                // points kept behind each flying card
  trailStepS: 0.035,
  birthS: 0.45,             // a new card's trail and aura shine brighter for this long (the launch, seen from far)
  // the edge pop
  popS: 0.5,                // the length the play lane is asked to give it (u runs 0..1 over it)
  popSwell: 0.28,           // the card grows by this much as it pops
  popToward: 0.35,          // and comes toward the eye by this share of its half height
  popRise: 0.6,             // its glow rises over this share of the pop (0.6 of 0.5 s = 0.3 s, the gentle-visuals floor)
  popMotesPerS: 150,
  // the bubble's pop
  puffMotes: 16,
});

export const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);
export const smooth = (a, b, x) => { const t = clamp01((x - a) / (b - a)); return t * t * (3 - 2 * t); };
const easeOut = (u) => 1 - (1 - u) * (1 - u) * (1 - u);

/**
 * Where the cut line nx * X + ny * Y = d crosses the card's unit square (|X|, |Y| <= 1, the face in its own
 * half sizes): { x0, y0, x1, y1 } in unit coordinates, or null when the line misses the card.
 */
export function chordOf(clip, out = { x0: 0, y0: 0, x1: 0, y1: 0 }) {
  let nx = clip[0], ny = clip[1];
  const L = Math.hypot(nx, ny);
  if (!(L > 1e-9)) return null;
  nx /= L; ny /= L;
  const d = clip[2] / L;
  const px = nx * d, py = ny * d, tx = -ny, ty = nx;
  let s0 = -4, s1 = 4;
  // Liang-Barsky against the unit square
  const edges = [[-tx, px + 1], [tx, 1 - px], [-ty, py + 1], [ty, 1 - py]];
  for (const [p, q] of edges) {
    if (Math.abs(p) < 1e-12) { if (q < 0) return null; continue; }
    const r = q / p;
    if (p < 0) { if (r > s1) return null; if (r > s0) s0 = r; }
    else { if (r < s0) return null; if (r < s1) s1 = r; }
  }
  if (s1 - s0 < 1e-6) return null;
  out.x0 = px + tx * s0; out.y0 = py + ty * s0; out.x1 = px + tx * s1; out.y1 = py + ty * s1;
  return out;
}

/**
 * The picture's own colour for the sparks and the ring, from a tiny copy (16 RGBA pixels, 0..255): the most vivid
 * cell, weighed by how bright it is, a quarter mixed with the mean; a grey picture falls back to its mean. The
 * answer is lifted to full brightness (sparks are light) and kept a little off white. [r, g, b] 0..1.
 */
export function dominantOf(px) {
  let mr = 0, mg = 0, mb = 0, best = -1, br = 0, bg = 0, bb = 0, bs = 0;
  const n = Math.floor(px.length / 4);
  for (let i = 0; i < n; i++) {
    const r = px[i * 4] / 255, g = px[i * 4 + 1] / 255, b = px[i * 4 + 2] / 255;
    mr += r; mg += g; mb += b;
    const mx = Math.max(r, g, b), mn = Math.min(r, g, b);
    const sat = mx > 1e-6 ? (mx - mn) / mx : 0;
    const score = sat * Math.pow(mx, 0.7);
    if (score > best) { best = score; br = r; bg = g; bb = b; bs = sat; }
  }
  if (!n) return [1, 0.75, 0.88];
  mr /= n; mg /= n; mb /= n;
  let r, g, b;
  if (bs < 0.15) { r = mr; g = mg; b = mb; } else { r = br * 0.75 + mr * 0.25; g = bg * 0.75 + mg * 0.25; b = bb * 0.75 + mb * 0.25; }
  return sparkColour([r, g, b]);
}

/** A colour lifted for light: its brightest channel to 1, then 12 percent toward white. */
export function sparkColour(c) {
  const mx = Math.max(c[0], c[1], c[2], 1e-3);
  return [0.88 * c[0] / mx + 0.12, 0.88 * c[1] / mx + 0.12, 0.88 * c[2] / mx + 0.12];
}

/** How far up the gentle escalation a run of hits is: 0 for none, 1 at JUICE.streakFull and beyond. */
export function escalation(streak) { return clamp01((Number(streak) || 0) / JUICE.streakFull); }

/**
 * What one card hit throws: { sparks, rings, ringR, gold, crackW } for a hit on or off the beat, a run of `streak`
 * hits, at motion share m (1 full, 0.5 low). A PERFECT (on the beat): gold, more sparks, a second ring, brighter
 * cracks. Capped, so a long run stays warm and never turns loud.
 */
export function hitPlan(onBeat, streak, m = 1) {
  const k = 1 + JUICE.escalateTop * escalation(streak);
  const mk = m > 0 ? Math.min(1, m) : 0;
  const base = onBeat ? JUICE.sparks.on : JUICE.sparks.off;
  return {
    sparks: Math.min(JUICE.sparks.cap, Math.round(base * k * mk)),
    rings: onBeat ? 2 : 1,
    ringR: (onBeat ? JUICE.ringR.on : JUICE.ringR.off) * (1 + 0.25 * escalation(streak)),
    gold: !!onBeat,
    crackW: (onBeat ? 1.35 : 1) * (1 + 0.2 * escalation(streak)),
  };
}

/** The cracks of light's strength at `age` s: a quick rise (about a frame and a half), then a fall over JUICE.seamS. */
export function seamGlow(age) {
  if (!(age >= 0) || age >= JUICE.seamS) return 0;
  const rise = clamp01(age / 0.02);
  const u = age / JUICE.seamS;
  return rise * (1 - u * u);
}

/**
 * The edge pop at u (0..1 over JUICE.popS): { swell, toward, front, glow, motes }. swell scales the card, toward
 * moves it at the eye (a share of its half height), front is the radius (unit coordinates) inside which it has
 * already dissolved, from the middle outward, glow the soft light along that front: it rises over JUICE.popRise of
 * the pop, so a card filling much of the view never brightens faster than the gentle-visuals floor of 300 ms.
 */
export function edgePopLook(u, m = 1, out = { swell: 1, toward: 0, front: 0, glow: 0, motes: 0 }) {
  const x = clamp01(u);
  const mk = Math.min(1, Math.max(0, m));
  const e = easeOut(x);
  out.swell = 1 + JUICE.popSwell * mk * e;
  out.toward = JUICE.popToward * mk * e;
  out.front = x <= 0 ? 0 : 1.55 * Math.pow(x, 1.15);
  out.glow = x <= 0 ? 0 : smooth(0, JUICE.popRise, x) * (1 - smooth(0.72, 1, x));
  out.motes = x <= 0 || x >= 1 ? 0 : JUICE.popMotesPerS * (0.4 + 0.6 * mk);
  return out;
}

/** The share of a card's trail and aura given to its launch: 1 as it leaves the bubble, 0 by JUICE.birthS. */
export function birthShine(age) {
  if (!(age >= 0) || age >= JUICE.birthS) return 0;
  const u = age / JUICE.birthS;
  return (1 - u) * (1 - u);
}

/**
 * The aura of a flying card (a soft glowing edge in the preset's accent): its alpha from how near the card is
 * (0 far, 1 at arm's length), the play lane's glow, the music's level and the launch shine. Never past 0.9.
 */
export function auraAlpha(near, glow, music, birth) {
  const a = 0.16 + 0.38 * clamp01(near) + 0.2 * clamp01(glow) + 0.16 * clamp01(music) + 0.3 * clamp01(birth);
  return a > 0.9 ? 0.9 : a;
}

/**
 * How much bigger light must be drawn at distance `dist` to read as it does at arm's length: 1 up to 0.7 m, then
 * growing a little slower than the distance (so a far cut is smaller in the eye, as it should be, but never lost).
 */
export function viewScale(dist) { const d = Number(dist) || 0; return d <= 0.7 ? 1 : Math.min(4, Math.pow(d / 0.7, 0.75)); }

/** How near a card is, 0 at 4.5 m or more, 1 at 0.6 m or less (the shader reads the same). */
export function nearOf(dist) { return smooth(4.5, 0.6, dist); }

/** Embers a half lets go this frame: a rate that grows as it dissolves, fewer in low motion; acc carries the rest. */
export function embersDue(fade, dt, m, acc) {
  if (!(fade < 1) || !(fade > 0)) return { n: 0, acc: 0 };
  const rate = JUICE.embersPerS * (0.35 + 0.65 * (1 - fade)) * (m > 0 ? Math.min(1, m) : 0);
  const v = acc + rate * dt;
  const n = Math.floor(v);
  return { n, acc: v - n };
}
