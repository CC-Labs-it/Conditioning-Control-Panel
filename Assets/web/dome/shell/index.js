/* ============================================================================
 * dome/shell/index.js - the dome itself (lane A, point 3): the backdrop shell
 * (family `backdrop`) and the tiles (family `tiles`), with the owner's options
 * `melt` (feather | liquid | film, default liquid) and `density` (18 | 24 | 32,
 * and wave 4's denser 40 | 56 | 72 of smaller tiles; default 56) and, wave 2, `drift` (off | slow | more, default slow: the bands
 * turn slowly and the pictures slide in their frames, drift.js). A density
 * pick rebuilds the tiles and hands the new set to
 * onRebuild so the feed re-deals them. The accent of the watched tile's halo is
 * the preset palette's accent (wave 5; in trance the game's own pink, COLORS.pink).
 * Wave 5: every colour the shell draws is a site of theme.js, read from the
 * current preset's palette and eased to the next one on 'preset'.
 * Wave 3: `fog` (light | medium | thick | off, default medium; family `fog`),
 * the amount of CCP's Steam carried in as a volume of pink puffs (fog.js) and
 * of the steam edge that dissolves every tile into it (tileMaterial.js); the
 * amount's levels ease here and reach the tile shader, the shell and the puffs.
 * ==========================================================================*/

import { ROOM, DEPTH_START } from '../core/state.js';
import { createTileSet, pictureDrift } from './tiles.js';
import { motionK, lowShare } from '../core/motion.js';
import { createBackdrop } from './backdrop.js';
import { MELT_CHOICES, MELT_DEFAULT, meltCode } from './tileMaterial.js';
import { DENSITY_CHOICES, DENSITY_DEFAULT } from './layout.js';
import { DRIFT_CHOICES, DRIFT_DEFAULT, driftLevel } from './drift.js';
import { FOG_CHOICES, FOG_DEFAULT, stepLevels, createFog } from './fog.js';
import { createTheme, SITES, SITE_NAMES } from './theme.js';

export const depthNorm = (d) => Math.max(0, Math.min(1, (d - DEPTH_START) / (1 - DEPTH_START)));

// Wave 3 wore the steam's pinks here as FOG_COLORS (CCP's Steam wears the pink filter's colour, FogLooks' pink
// #FF5FA8, its cores paler, the puffs behind the tiles deeper, the shell a dusky rose behind them). Wave 5 moved them
// to theme.js as the sites steam, steamPale, steamDeep and sky, read from the preset's palette.

/** Wave 5: one three.js object per colour site of theme.js (a Color for a colour uniform, set from sRGB, or a
 *  Vector3 of raw sRGB for the backdrop's lin()), shared by reference with every material that draws it. */
export function makeTones(THREE) {
  const o = {};
  for (const k of SITE_NAMES) o[k] = SITES[k].as === 'color' ? new THREE.Color() : new THREE.Vector3();
  o.iri = { value: 1 };
  return o;
}
/** Wave 5: the theme's current tones written into those objects. */
export function paintTones(THREE, objs, tones) {
  for (const k of SITE_NAMES) {
    const c = tones[k], o = objs[k];
    if (o.isColor) o.setRGB(c[0], c[1], c[2], THREE.SRGBColorSpace); else o.set(c[0], c[1], c[2]);
  }
  objs.iri.value = tones.iri;
}

export function mountShell({ THREE, world, dome, switches, onRebuild = null }) {
  // wave 5: every colour below is a site of the theme (theme.js), read from the current preset's palette (the
  // default, trance, gives exactly the colours the dome had) and eased to the next one on 'preset'
  const theme = createTheme(dome.preset);
  const tone = makeTones(THREE);
  paintTones(THREE, tone, theme.tones);
  const shared = {
    uTime: { value: 0 },
    uMelt: { value: meltCode(switches.option('melt', MELT_CHOICES, MELT_DEFAULT)) },
    uCentre: { value: new THREE.Vector3(0, ROOM.centreY, 0) },
    uAccent: { value: tone.accent },
    uFilmTint: { value: tone.filmTint },
    // wave 5: the film's rainbow (1, the trance palette) or the palette's own two tones (0, any other)
    uIri: tone.iri,
    uIriA: { value: tone.iriA },
    uIriB: { value: tone.iriB },
    uDrift: { value: 1 },
    drift: DRIFT_DEFAULT,
    // wave 3, the steam (fog.js): the tile edge level (tileMaterial steamEdge), the pinks a thinning picture
    // takes on, and how much bigger the resting tiles draw
    uFogHaze: { value: 0 },
    uFogA: { value: tone.steam },
    uFogB: { value: tone.steamPale },
    fogOverlap: 0,
  };
  const setDrift = (v) => { shared.drift = DRIFT_CHOICES.includes(v) ? v : DRIFT_DEFAULT; shared.uDrift.value = driftLevel(shared.drift).pic; };
  setDrift(switches.option('drift', DRIFT_CHOICES, DRIFT_DEFAULT));
  const fogOn = !switches.familyOff('fog');
  let fogLook = switches.option('fog', FOG_CHOICES, FOG_DEFAULT);
  const levels = { count: 0, alpha: 0, rim: 0, edge: 0, overlap: 0, sky: 0 };   // the steam creeps in from nothing
  const offs = [];
  offs.push(switches.onOption('melt', (v) => { shared.uMelt.value = meltCode(v); }));
  offs.push(switches.onOption('drift', setDrift));
  offs.push(switches.onOption('fog', (v) => { fogLook = FOG_CHOICES.includes(v) ? v : FOG_DEFAULT; }));

  // wave 5: the preset's palette, eased over about a second; the first 'preset' (first: true) repeats what was read
  // at mount and changes nothing
  offs.push(dome.on('preset', (p) => { try { theme.set(p); } catch (e) { /* a malformed preset keeps the colours */ } }));

  const backdrop = switches.familyOff('backdrop') ? null : createBackdrop({ THREE, parent: world, room: ROOM, tones: tone });
  const tilesOn = !switches.familyOff('tiles');
  let density = switches.option('density', DENSITY_CHOICES, DENSITY_DEFAULT);
  let tileSet = tilesOn ? createTileSet({ THREE, parent: world, room: ROOM, density, shared }) : null;
  const fog = tileSet && fogOn ? createFog({ THREE, parent: world, tiles: tileSet, centreY: ROOM.centreY,
    colors: { a: tone.steam, b: tone.steamPale, deep: tone.steamDeep } }) : null;
  let release = null;
  offs.push(switches.onOption('density', (v) => {
    if (!tilesOn || v === density) return;
    density = v;
    const old = tileSet;
    tileSet = createTileSet({ THREE, parent: world, room: ROOM, density, shared });
    if (fog) fog.rebind(tileSet);
    if (onRebuild) { try { onRebuild(tileSet, old); } catch (e) { console.error(e); } }
    old.dispose(release);
  }));

  // The cut game's seam (dome/cut/sync, the room moving to the sound): a page may write these each frame. At their
  // defaults (the Hypnodrome never touches them) every number below is what it was: fog and puffs multiply the
  // steam's thickness and count, sky adds to the shell's lift behind it, zoom is a share added to every resting
  // tile's size (tiles.js reads it as shared.zoom).
  const react = { fog: 1, puffs: 1, sky: 0, zoom: 0 };
  const _rl = { count: 0, alpha: 0, rim: 0, edge: 0, overlap: 0, sky: 0 };

  let time = 0;
  // wave 6, the low motion setting (core/motion.js): the steam's billow and the shell's glows and spiral run on a
  // time of their own that advances at the motion share (half in low), so a switch slows them with no jump; the
  // tiles read the share itself (tiles.js). The tiles' own uTime stays the frame's: it also plays the flipbooks.
  let mtime = 0;
  const _pdrift = { drift: 1, still: 1 };
  return {
    get tiles() { return tileSet; },
    get density() { return density; },
    shared,
    /** Numbers for the probe: the steam amount and its eased levels, and the puffs drawn. */
    fogState() { return { amount: fogOn ? fogLook : 'family off', levels: { ...levels }, puffs: fog ? fog.counts() : null }; },
    /** Wave 5: the palette in force, whether it is still easing, and a few of its tones as '#rrggbb' (numbers only). */
    themeState() {
      const h = (c) => '#' + c.map((v) => Math.round(Math.max(0, Math.min(1, v)) * 255).toString(16).padStart(2, '0')).join('');
      const t = theme.tones;
      return { palette: theme.paletteId, easing: theme.easing, iri: Math.round(t.iri * 100) / 100,
        accent: h(t.accent), steam: h(t.steam), sky: h(t.sky), low: h(t.low), top: h(t.top) };
    },
    theme,
    tone,
    /** The cut game's seam: { fog, puffs, sky, zoom }, neutral at 1, 1, 0, 0 (see where it is made). */
    react,
    /** The feed's texture release, used when a rebuild drops textures still on old tiles. */
    setRelease(fn) { release = fn; },
    frame(dt) {
      time += dt;
      shared.uTime.value = time;
      const mk = motionK();
      const mdt = dt * mk;
      mtime += mdt;
      shared.motionK = mk;
      shared.motionLow = lowShare();
      shared.uDrift.value = pictureDrift(mk, driftLevel(shared.drift).pic, _pdrift).drift;
      if (theme.step(dt)) paintTones(THREE, tone, theme.tones);
      const dn = depthNorm(dome.depth);
      stepLevels(levels, fogOn ? fogLook : 'off', dt);
      shared.uFogHaze.value = levels.edge;
      shared.fogOverlap = levels.overlap;
      // the cut game's seam: untouched, `fl` is `levels` itself and the sky is the amount's own
      shared.zoom = react.zoom;
      let fl = levels;
      if (react.fog !== 1 || react.puffs !== 1) {
        _rl.count = Math.min(1, levels.count * react.puffs); _rl.alpha = levels.alpha * react.fog; _rl.rim = levels.rim;
        _rl.edge = levels.edge; _rl.overlap = levels.overlap; _rl.sky = levels.sky;
        fl = _rl;
      }
      if (backdrop) { backdrop.setFog(react.sky ? Math.min(1, levels.sky + react.sky) : levels.sky); backdrop.frame(dt, dome.dim, dn, mtime); }
      if (tileSet) tileSet.frame(dt, dome.dim, time);
      if (fog) fog.frame(mdt, fl, dome.dim, mtime);
    },
    dispose() {
      for (const off of offs) { try { off(); } catch (e) { /* ignore */ } }
      if (fog) fog.dispose();
      if (tileSet) tileSet.dispose(release);
      if (backdrop) backdrop.dispose();
    },
  };
}
