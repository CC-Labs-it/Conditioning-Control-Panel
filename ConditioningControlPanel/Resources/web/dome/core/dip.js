/* ============================================================================
 * dome/core/dip.js - the tilt's placement and the dip to dark (lane A, point 1).
 * Pure, no three.js: node tests import it bare. boot.js drives both.
 * ==========================================================================*/

import { ROOM } from './state.js';

export const SURFACE_S = 3;
export const DIP = Object.freeze({ inS: 0.35, holdS: 0.08, outS: 0.45 });
/** Where the world group sits for a tilt of `rad`: turned about the head, which stays at the dome's centre. */
export function worldPlacement(rad, centreY = ROOM.centreY) {
  return { rx: rad, y: -centreY * Math.cos(rad), z: -centreY * Math.sin(rad) };
}

/**
 * The dip to dark that hides a tilt, as a pure step: { level 0..1, phase }. `apply` runs once at full dark.
 * phase: 'idle' | 'in' | 'hold' | 'out' | 'surface' (surface only ever rises and stays dark).
 */
export function createDip() {
  const s = { level: 0, phase: 'idle', t: 0, apply: null };
  return {
    get level() { return s.level; },
    get phase() { return s.phase; },
    start(apply) {
      if (s.phase === 'surface') return;
      s.apply = apply;
      if (s.phase === 'idle' || s.phase === 'out') s.phase = 'in';
      else if (s.phase === 'hold') s.t = 0;
    },
    surface() { s.phase = 'surface'; },
    step(dt) {
      const d = Math.max(0, dt || 0);
      if (s.phase === 'in') {
        s.level = Math.min(1, s.level + d / DIP.inS);
        if (s.level >= 1) { s.phase = 'hold'; s.t = 0; const a = s.apply; s.apply = null; if (a) a(); }
      } else if (s.phase === 'hold') {
        s.t += d;
        if (s.t >= DIP.holdS) s.phase = 'out';
      } else if (s.phase === 'out') {
        s.level = Math.max(0, s.level - d / DIP.outS);
        if (s.level <= 0) s.phase = 'idle';
      } else if (s.phase === 'surface') {
        s.level = Math.min(1, s.level + d / SURFACE_S);
      }
      return s.level;
    },
    reset() { s.level = 0; s.phase = 'idle'; s.t = 0; s.apply = null; },
  };
}

