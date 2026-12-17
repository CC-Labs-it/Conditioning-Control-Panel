/* ============================================================================
 * dome/house/tileRate.js - how often the room's live tile clips reach their
 * textures while a Play level runs (pass 23, lane PERF).
 *
 * The owner's Quest 3 drops to two and three refresh periods a frame in a
 * level and holds its rate in the pause, with the same draw calls. The bench
 * (C:/wt-vr-kit/deepcut/tmp-perf/probe-perf.mjs) found the room's live tile
 * clips (dome/feed/dealer.js through feed/media.js and the video gate) still
 * uploading 23 to 26 canvas frames a second behind the level's own video while
 * a level runs: a 2D copy of the clip and a texture upload each time, on the
 * main thread and the GPU, for tiles at the edge of the view behind the
 * picture. In a running Play level they reach their textures 15 times a
 * second instead of 30 (the clips still play; only the copy to the texture is
 * rarer). The doors, Drift, a Session, the picker, a held room and the end of
 * a level keep 30. ?tilerate=full keeps 30 in a level too (the comparison).
 *
 * levelTileStep({ awake, where, phase, mode, paused, full }) -> seconds between uploads at most. Pure.
 * ==========================================================================*/

export const TILE_RATE = Object.freeze({ restS: 1 / 30, levelS: 1 / 15 });

export function tileRateFull(search) {
  try { return new URLSearchParams(search || '').get('tilerate') === 'full'; } catch (e) { return false; }
}

export function levelTileStep({ awake = null, where = null, phase = null, mode = null, paused = false, full = false } = {}) {
  if (full) return TILE_RATE.restS;
  const level = awake === 'cut' && where === 'play' && phase === 'play' && (mode == null || mode === 'play') && !paused;
  return level ? TILE_RATE.levelS : TILE_RATE.restS;
}
