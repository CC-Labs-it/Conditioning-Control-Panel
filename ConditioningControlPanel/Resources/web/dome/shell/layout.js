/* ============================================================================
 * dome/shell/layout.js - where the dome's tiles sit (lane A, point 3). Pure
 * numbers, no three.js, so node tests import it bare.
 *
 * Taken from the T&C Bambi ending's exposures (fuzz/ui/unlocks/themes-a/
 * bambi-projection.js: eighteen overlapping exposures in three latitude bands
 * of six, staggered lanes, broad feathered edges that meet), rebuilt for a dome
 * around a seated head: latitude bands from about 10 degrees under the horizon
 * to about 70 above, fewer tiles per band toward the top, each band's lanes
 * staggered against the one under it, and every tile wider and taller than its
 * share so neighbours overlap. Each tile has its own radius between
 * ROOM.tileNear and ROOM.tileFar, alternating so two neighbours never share a
 * depth, which is what lets their melting edges slide past each other in stereo.
 * Wave 4: the denser steps cut the same span into four, five or six bands.
 *
 * Angles: az 0 is straight ahead (-Z), positive az turns to the left (toward
 * -X), el 0 is the horizon and positive el is up. dirOf() is the one place the
 * convention lives; the tile shader mirrors it.
 * ==========================================================================*/

export const DEG = Math.PI / 180;
/** Wave 4: the owner found the wave 3 mosaic grainy and wanted "them smaller and more numerous, so we can have a
 *  more dense mosaic". 24 stays as the old look to compare against; 40, 56 and 72 are the denser steps, each
 *  with more and lower bands so a tile is smaller both ways (bottom band about 35, 30 and 26 degrees across). */
export const DENSITY_CHOICES = Object.freeze(['18', '24', '32', '40', '56', '72']);
export const DENSITY_DEFAULT = '56';

// Tiles per band, bottom band first. The bottom band reaches 10 degrees under the horizon. 18 and 32 are the
// wave 1 steps, still laid out for anything that asks for them.
export const BAND_COUNTS = Object.freeze({ 18: [8, 7, 3], 24: [11, 9, 4], 32: [14, 12, 6],
  40: [14, 12, 9, 5], 56: [16, 14, 12, 8, 6], 72: [18, 17, 14, 11, 7, 5] });
// el = band centre, h = band height (degrees); the bands overlap by a few degrees.
export const BANDS = Object.freeze([
  Object.freeze({ el: 12, h: 46 }),     // -11 .. 35
  Object.freeze({ el: 39, h: 36 }),     //  21 .. 57
  Object.freeze({ el: 57, h: 28 }),     //  43 .. 71
]);
// Wave 4: the denser steps' bands, the same -11 .. 71 degrees cut finer, lower bands a little taller and every
// pair overlapping by six to eight degrees, as the three wave 1 bands do by more.
const band = (el, h) => Object.freeze({ el, h });
export const BANDS_BY_DENSITY = Object.freeze({
  40: Object.freeze([band(5.5, 33), band(28, 28), band(46, 24), band(60.5, 21)]),
  56: Object.freeze([band(3, 28), band(22, 25), band(38.5, 22), band(51.5, 19), band(62.5, 17)]),
  72: Object.freeze([band(1, 24), band(17.5, 21.5), band(32, 19.5), band(44.5, 17.5), band(55, 15.5), band(64, 14)]),
});
export const bandsOf = (density) => BANDS_BY_DENSITY[density] || BANDS;
// Bambi lane offsets per band (fractions of a lane), so no two bands line up.
const STAGGER = [0.09, 0.47, 0.25, 0.71, 0.38, 0.6];
export const OVERLAP = 1.36;           // a tile is this much wider than its share of the band
export const EL_JITTER = 3;            // degrees, the Bambi exposures' small latitude wander

/** Unit direction from the dome centre for (az, el) in radians: az 0 = -Z, positive az toward -X, el up. */
export function dirOf(az, el, out = { x: 0, y: 0, z: 0 }) {
  const c = Math.cos(el);
  out.x = -Math.sin(az) * c;
  out.y = Math.sin(el);
  out.z = -Math.cos(az) * c;
  return out;
}

/** (az, el) in radians of a direction (need not be unit). az in (-PI, PI]. */
export function anglesOf(x, y, z, out = { az: 0, el: 0 }) {
  const h = Math.hypot(x, z);
  out.az = Math.atan2(-x, -z);
  out.el = Math.atan2(y, h);
  return out;
}

/** Shortest signed difference a - b of two angles, in (-PI, PI]. */
export function angleDiff(a, b) {
  let d = a - b;
  d = Math.atan2(Math.sin(d), Math.cos(d));
  return d;
}

const frac = (v) => v - Math.floor(v);

/**
 * The layout for a density (18 | 24 | 32 | 40 | 56 | 72, anything else is the default) in a room.
 * Returns [{ index, band, lane, az, el, w, h, r }] with angles in radians and r in metres;
 * w is the patch's span in azimuth and h its span in elevation.
 */
export function computeLayout(density, room) {
  const key = BAND_COUNTS[density] ? density : DENSITY_DEFAULT;
  const counts = BAND_COUNTS[key];
  const bands = bandsOf(key);
  const near = room.tileNear, far = room.tileFar;
  const out = [];
  let index = 0;
  for (let b = 0; b < counts.length; b++) {
    const n = counts[b];
    const band = bands[b];
    const share = 360 / n;
    for (let lane = 0; lane < n; lane++) {
      const azDeg = (lane + STAGGER[b]) * share;
      const el = band.el + EL_JITTER * Math.sin(index * 2.1);
      // alternate near and far round the band, and shift each band so the one above differs too
      const t = frac(0.5 * (lane % 2) + 0.31 * b + 0.17 * Math.sin(index * 1.7));
      out.push({
        index, band: b, lane,
        az: angleDiff(azDeg * DEG, 0),
        el: el * DEG,
        w: share * OVERLAP * DEG,
        h: band.h * DEG,
        r: near + (far - near) * t,
      });
      index++;
    }
  }
  return out;
}

/**
 * Which tile a direction (az, el) rests inside, or -1. `inner` is the part of a tile that counts (0.8 = the
 * middle 80 % of its span each way, so a glance at a melting edge does not catch it). Among overlapping tiles
 * the nearest (smallest r) wins, and `prefer` (the focused tile) wins whenever it still contains the gaze.
 * `tiles` items need { az, el, w, h, r } in the same units as computeLayout.
 */
export function tileAt(tiles, az, el, { inner = 0.8, prefer = -1 } = {}) {
  let best = -1, bestR = Infinity;
  for (let i = 0; i < tiles.length; i++) {
    const t = tiles[i];
    if (!t) continue;
    const dEl = Math.abs(el - t.el);
    if (dEl > t.h * 0.5 * inner) continue;
    const dAz = Math.abs(angleDiff(az, t.az));
    if (dAz > t.w * 0.5 * inner) continue;
    if (i === prefer) return i;
    if (t.r < bestR) { bestR = t.r; best = i; }
  }
  return best;
}

/** The angle in radians between two directions given as (az, el). */
export function angleBetween(az1, el1, az2, el2) {
  const a = dirOf(az1, el1), b = dirOf(az2, el2);
  const d = a.x * b.x + a.y * b.y + a.z * b.z;
  return Math.acos(Math.max(-1, Math.min(1, d)));
}
