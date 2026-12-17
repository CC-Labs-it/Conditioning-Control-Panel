/* ============================================================================
 * dome/cut/sync/air.js - the room's ambient air on the game page (lane SYNC,
 * point 5). The cut page mounts none of the Hypnodrome's air, so this file
 * builds the four ambient families straight from the dome's own factories
 * (dome/air/floor.js, mist.js, dust.js, breath.js: imported, never copied, and
 * not one line of them changed), without its bubbles, effects and trails, and
 * steps them every frame, on the flat page and in the headset alike.
 *
 * Each family is first stepped exactly as the Hypnodrome steps it (depth, dim,
 * the motion share), then the sound is laid over what its own update wrote:
 *   floor    its threads brighten a touch with the kick (its own `pulse`)
 *   mist     denser with the bass
 *   dust     brighter and a little larger with the highs
 *   breath   the crown halos swell with the bars instead of every ten seconds
 * The colours follow the preset's palette, moved by the section's heat
 * (react.js heatPalette), with each family's own one second ease.
 * ==========================================================================*/

import { createFloor } from '../../air/floor.js';
import { createMist } from '../../air/mist.js';
import { createDust, MOTE } from '../../air/dust.js';
import { createBreath } from '../../air/breath.js';
import { FLOOR_LOOKS } from '../../air/curves.js';
import { motionK } from '../../core/motion.js';

export const AIR_FAMILIES = Object.freeze(['floor', 'mist', 'dust', 'breath']);

/**
 * createAir({ THREE, world, xr, dome, switches, palette, activeCamera }) -> { frame(dt, drive, rate), setPalette(pal, instant),
 *   stats(), dispose(), parts }. rate (pass 20, lane ROOM): the Stillness slows the motes, the mist and the floor's turn
 *   through their motion share, while their colours still ease on real time, so the cool tone crosses in its own time
 */
export function createAir({ THREE, world, xr, dome, switches, palette, activeCamera = null }) {
  const off = (name) => !!(switches && switches.familyOff && switches.familyOff(name));
  const look = switches && switches.option ? switches.option('floor', FLOOR_LOOKS, 'weave') : 'weave';
  const p = {};
  // wave 2 (lane COLLAGE): the floor is built with its morph seam on, so the field spiral's arms, turns, thickness,
  // turn, swell and bloom follow drive.spiral (react.js, show/spiral.js); with no drive.spiral it is the dome's floor
  if (!off('floor')) { p.floor = createFloor({ THREE, look, palette, morph: true }); world.add(p.floor.mesh); }
  if (!off('mist')) { p.mist = createMist({ THREE, palette }); world.add(p.mist.mesh); }
  if (!off('dust')) { p.dust = createDust({ THREE, palette }); world.add(p.dust.mesh); }
  if (!off('breath')) { p.breath = createBreath({ THREE, palette }); world.add(p.breath.mesh); }
  const offFloor = switches && switches.onOption ? switches.onOption('floor', (v) => { if (p.floor) p.floor.setLook(v); }) : null;
  const head = new THREE.Vector3();
  const s = { depth: dome.depth, dim: dome.dim, pulse: 0, fade: 1, head, t: 0, quiet: false, motion: 1 };
  const b = { depth: 0, dim: 0, fade: 1, t: 0 };       // the breath's own state: its time is the bars'
  let clock = 0;

  return {
    parts: p,
    frame(dt, drive, rate = 1) {
      const step = Math.max(0, Math.min(0.1, Number(dt) || 0));
      const slow = Math.max(0, Math.min(1, rate));
      clock += step * slow;
      const cam = activeCamera ? activeCamera() : (xr && xr.head);
      if (cam && cam.getWorldPosition) { cam.getWorldPosition(head); world.worldToLocal(head); } else head.set(0, 1.2, 0);
      s.depth = dome.depth; s.dim = dome.dim; s.t = clock; s.motion = motionK() * slow;
      s.pulse = Math.min(1, drive.beat * 1.4);
      if (p.floor) {
        p.floor.update(step, s);
        const sp = drive.spiral, U = p.floor.uniforms;
        if (sp && U.uArmA) { for (const k in sp) if (U[k]) U[k].value = sp[k]; }
      }
      if (p.mist) { p.mist.update(step, s); p.mist.uniforms.density.value *= 1 + drive.mist; }
      if (p.dust) {
        p.dust.setHands(null, null);
        p.dust.update(step, s);
        p.dust.uniforms.uAlpha.value *= 1 + 0.9 * drive.dust;
        p.dust.uniforms.uSize.value = MOTE.size * (1 + 0.7 * drive.dust);
      }
      if (p.breath) { b.depth = dome.depth; b.dim = dome.dim; b.t = drive.breathT; p.breath.update(step, b); }
    },
    setPalette(pal, instant = false) {
      for (const k of AIR_FAMILIES) { try { if (p[k] && p[k].setPalette) p[k].setPalette(pal, instant); } catch (e) { /* one family never stops the others */ } }
    },
    stats() {
      const U = p.floor && p.floor.uniforms, r = (v) => Math.round(v * 1000) / 1000;
      const spiral = U && U.uArmA ? { arms: [U.uArmA.value, U.uArmB.value, r(U.uArmMix.value)], turns: r(U.uTurns.value), duty: r(U.uDuty.value),
        spinDeg: r((U.uSpin.value * 180) / Math.PI), swell: r(U.uSwell.value), bloom: r(U.uBloom.value), bloomR: r(U.uBloomR.value) } : null;
      return { families: AIR_FAMILIES.filter((k) => !!p[k]), dust: p.dust ? p.dust.stats() : null, floor: p.floor ? p.floor.stats() : null, spiral };
    },
    dispose() {
      if (offFloor) offFloor();
      for (const k of AIR_FAMILIES) { try { if (p[k]) p[k].dispose(); } catch (e) { /* ignore */ } }
    },
  };
}
