/* render/mediaAtlas.js - Racing Thoughts' door to the shared GPU Media Atlas (shared/mediaAtlas.js), kept on /ccp.race-atlas/. */
import { createMediaAtlas as createSharedMediaAtlas, RACE_ATLAS_ROUTE } from '../../shared/mediaAtlas.js';

export * from '../../shared/mediaAtlas.js';

export function createMediaAtlas(opts = {}) {
  return createSharedMediaAtlas({ atlasRoute: RACE_ATLAS_ROUTE, ...opts });
}
