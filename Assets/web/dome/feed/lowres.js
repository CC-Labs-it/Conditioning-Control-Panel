/* ============================================================================
 * dome/feed/lowres.js - which tiles a small picture may go on (wave 12, item 5).
 *
 * An admin on a Quest 3S: "lower resolution images look *really* bad when
 * placed on the back wall, but okay when they're up front as flash images".
 * A tile at the default density spans 35 to 48 degrees (its fog overlap in),
 * and a still was decoded to cover it whatever its own size, so a 300 px
 * picture was stretched three times and more over the wall.
 *
 * The rule, in numbers: a still goes on a resting tile only when its own pixels,
 * cut to the tile's shape the way the tile's cover fit cuts them, give at least
 * LOWRES.minTpd texels a degree of that tile, which is at most about twice
 * stretched against the 14 pixels a degree the headset draws at the dome's
 * default sharpness (SIZE.stillTpd loads at 12). A picture that falls short is
 * passed over on that tile (the next cut is dealt there instead, nothing is
 * counted failed or used up), stays in the pool for a smaller tile, where it
 * fits, and for the flash batch and the pop pictures, which draw it 30 degrees
 * or less across from a 512 px cell. After LOWRES.triesPerDeal such pass-overs
 * in a row on one tile the next picture is taken whatever its size, so a pool
 * of nothing but small pictures still fills the dome. The watched tile is not
 * held to it: it is the picture he chose to look at.
 *
 * Pure: the node tests read every number.
 * ==========================================================================*/

export const LOWRES = Object.freeze({ minTpd: 7, triesPerDeal: 4 });

/** The part of a srcW x srcH picture a tile of aspect pa (width over height) shows under cover fit: { sw, sh }. */
export function coverWindow(srcW, srcH, pa) {
  const a = srcW / srcH;
  if (!(pa > 0)) return { sw: srcW, sh: srcH };
  return a > pa ? { sw: srcH * pa, sh: srcH } : { sw: srcW, sh: srcW / pa };
}

/**
 * Texels a degree a picture of srcW x srcH gives on a tile patch { wDeg, hDeg } (shell/tiles.js patchOf): the
 * fewer of its two sides, after the cover cut. 0 when anything is unknown.
 */
export function sourceTpd(srcW, srcH, patch) {
  if (!(srcW > 0) || !(srcH > 0) || !patch || !(patch.wDeg > 0) || !(patch.hDeg > 0)) return 0;
  const w = coverWindow(srcW, srcH, patch.wDeg / patch.hDeg);
  return Math.min(w.sw / patch.wDeg, w.sh / patch.hDeg);
}

/** True when a picture of srcW x srcH may rest on this patch; true too when its size or the patch is not known. */
export function fitsTile(srcW, srcH, patch, minTpd = LOWRES.minTpd) {
  if (!(srcW > 0) || !(srcH > 0) || !patch) return true;
  return sourceTpd(srcW, srcH, patch) >= minTpd - 1e-9;
}

/** The smallest long side (px) a square picture needs to rest on a patch: what the rule asks of the wall, in pixels. */
export function leastLongPx(patch, minTpd = LOWRES.minTpd) {
  if (!patch) return 0;
  return Math.ceil(Math.max(patch.wDeg, patch.hDeg) * minTpd);
}
