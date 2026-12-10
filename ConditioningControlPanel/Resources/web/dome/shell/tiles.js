/* ============================================================================
 * dome/shell/tiles.js - the dome's tiles as meshes (lane A, point 3; wave 2).
 *
 * One mesh per tile, all sharing one subdivided square geometry and one shader
 * program (tileMaterial.js); a tile is one draw call. Each holds two pictures
 * and crossfades between them; the caller hands a texture in with show() and
 * gets the one it replaced back in onDone once nothing samples it any more. A
 * picture carries a `look`: { book: [cols, rows, frames, fps] } for a flipbook
 * (an atlas of a clip's frames, played as a loop), { still: true } for a
 * still, which drifts the most inside its frame, and { crop: [u0, v0, du, dv] }
 * for a clip padded with bars: only that window is fitted (feed/bars.js), and
 * the aspect handed in is the window's.
 *
 * The tile that is watched eases forward to ROOM.heroDistance, grows to about
 * 54 degrees wide (60 until the polish round), takes the halo and never dims. Its depth is drawn by one
 * colourless companion mesh that keeps only its solid middle (the colour pass
 * writes no depth at all), so the air behind it stays behind it and is never cut
 * out in the shape of its square. Every other tile is multiplied by 1 - dim
 * (k = 1, the desktop Lights Down curve), breathes slowly in scale, six breaths
 * a minute, and drifts (drift.js): its band turns slowly and it bobs, except the
 * watched or pinned tile, which holds still and rejoins the drift when let go.
 * t.cur always holds where a tile is now, so the gaze, the rays, the swap and
 * the page turn follow it. Nothing here allocates per frame.
 *
 * Wave 6, the low motion setting (core/motion.js, through shared.motionK and
 * shared.motionLow, which shell/index.js sets each frame): the bands turn and
 * the tiles bob and breathe at half, the pictures drift in their frames at half
 * (pictureDrift), the watched tile comes half the way forward and grows half
 * the way, 1.4 times as slowly (HERO_LOW), and a swap begun in low is a
 * cross-fade in place. Every one of them eases with the setting.
 * ==========================================================================*/

import { computeLayout, dirOf, DEG } from './layout.js';
import { TILE_VERT, TILE_FRAG, coverFit, NO_BOOK, HERO_STEAM_GROW } from './tileMaterial.js';
import { createDrift, driftLevel } from './drift.js';
import { cropUv } from '../feed/bars.js';
import { fogNear } from './fog.js';
import { isLow } from '../core/motion.js';

/** Polish round (owner 2026-12-10: "the images that come closer when we look be slightly smaller (lets say 10%),
 *  atm they are too close to the pov"): the watched tile's spans are nine tenths of what they were (60, 38, 70 ->
 *  54, 34.2, 63 degrees), and with the steam edge pushed out (tileMaterial.js EDGE, HERO_STEAM_GROW) the part of it
 *  that reads is 10 % smaller as seen from the seat (heroSeenDeg). It still comes forward to ROOM.heroDistance. */
export const HERO = Object.freeze({ widthDeg: 54, minHDeg: 34.2, maxHDeg: 63, minElDeg: -4, maxElDeg: 36, inS: 0.9, outS: 0.6 });
export const BREATH_S = 10;           // six swells a minute
export const BREATH_AMP = 0.022;
export const SLIDE = 0.65;            // how far a swap slides, in tile widths
/**
 * Wave 6, the low motion setting (core/motion.js): the watched tile still becomes the watched tile, but comes
 * `reach` of the way forward and grows `reach` of the way (half), reached by an ease `slower` times as long; a swap
 * started in low is a cross-fade in place (no slide). shared.motionLow (0 full .. 1 low, eased) carries it.
 */
export const HERO_LOW = Object.freeze({ reach: 0.5, slower: 1.4 });

/**
 * Wave 6: the picture drift's two shader knobs (the shared uDrift and each layer's uStill) for a motion share m
 * (1 full .. 0.5 low) and the drift level's `pic`, so that the drift's amplitude, 0.55 still + drift (0.35 + 0.45
 * still) in TILE_FRAG, comes out at m times its full value for a still and for any other picture alike. Pure.
 */
export function pictureDrift(m, pic = 1, out = { drift: 1, still: 1 }) {
  const mm = m > 0 ? (m < 1 ? m : 1) : 0;
  if (mm === 1) { out.drift = pic; out.still = 1; return out; }   // full: exactly the knobs it always had
  const drift = pic * mm;
  const full = 0.55 + 0.8 * pic;
  const still = (mm * full - 0.35 * drift) / (0.55 + 0.45 * drift);
  out.drift = drift; out.still = still < 0 ? 0 : still > 1 ? 1 : still;
  return out;
}

const smooth = (u) => (u <= 0 ? 0 : u >= 1 ? 1 : u * u * (3 - 2 * u));
const clamp = (v, a, b) => (v < a ? a : v > b ? b : v);
const wrap = (a) => Math.atan2(Math.sin(a), Math.cos(a));
// the uniforms the depth companion copies from the watched tile each frame (everything its mask reads)
const DEPTH_KEYS = Object.freeze(['uAz', 'uEl', 'uW', 'uH', 'uR', 'uScale', 'uHasA', 'uHasB', 'uMix', 'uSlideA', 'uSlideB',
  'uSeed', 'uHalo', 'uHero', 'uOpacity', 'uFogNear']);
/** Wave 3: how much bigger the thickest steam draws each resting tile, so neighbours meet in fog, not in a gap. */
export const FOG_OVERLAP = 0.16;
/** Wave 3: with the steam on, the lights going down for the watched tile dim the others this much less. */
export const STEAM_DIM_EASE = 0.4;
/** Wave 6: the draw order of the resting tiles (far first, from..to) and of the watched tile. The steam behind them
 *  draws at -110, among them at -45 and round the watched tile at -20 (fog.js); the depth copy at -41. */
export const REST_ORDER = Object.freeze({ from: -100, to: -46 });
export const HERO_ORDER = -40;
/** The renderOrder of the k-th tile from the back of n: far to near inside REST_ORDER, never past its end. Pure. */
export function restOrder(k, n) {
  if (!(n > 1)) return REST_ORDER.from;
  const u = Math.max(0, Math.min(1, k / (n - 1)));
  return REST_ORDER.from + (REST_ORDER.to - REST_ORDER.from) * u;
}

export function createTileSet({ THREE, parent, room, density, shared }) {
  const layout = computeLayout(density, room);
  const group = new THREE.Group();
  group.name = 'tiles';            // the census books every tile under the family name
  parent.add(group);
  const geo = new THREE.PlaneGeometry(1, 1, 20, 14);
  const blank = new THREE.DataTexture(new Uint8Array([0, 0, 0, 255]), 1, 1);
  blank.needsUpdate = true;
  const byFar = layout.map((l) => l.index).sort((a, b) => layout[b].r - layout[a].r);
  const rank = new Array(layout.length);
  // wave 6 (lane FRAMES): the far-to-near order is kept but squeezed into REST_ORDER, so at every density the resting
  // tiles draw before the near steam (-45) and the watched tile (-40); at 72 tiles the nearest reached -29 and drew
  // over the watched tile's soft edge, and at 56 the nearest tied the near steam at -45
  byFar.forEach((idx, k) => { rank[idx] = restOrder(k, layout.length); });
  const _fit = [1, 1, 0, 0];
  const drift = createDrift(layout);
  const lvl = { rate: 1, bob: 1, pic: 1 };   // wave 6: the drift level at the motion share (no allocation per frame)
  const _pd = { drift: 1, still: 1 };
  // wave 3: where the watched tile is now (or the tile easing in or out), for the fog
  const watched = { tile: -1, hold: 0, az: 0, el: 0, w: 0, h: 0, r: room.tileFar, scale: 1 };
  const _hd = { x: 0, y: 0, z: -1 }, _td = { x: 0, y: 0, z: -1 };

  function uniformsFor(L) {
    return {
      uTime: shared.uTime, uMelt: shared.uMelt, uCentre: shared.uCentre, uAccent: shared.uAccent, uFilmTint: shared.uFilmTint,
      // wave 5: the film melt's rainbow or the palette's two tones (shell/theme.js)
      uIri: shared.uIri || { value: 1 }, uIriA: shared.uIriA || { value: new THREE.Color('#e8c9ff') }, uIriB: shared.uIriB || { value: new THREE.Color('#ff1493') },
      uDrift: shared.uDrift, uFogHaze: shared.uFogHaze, uFogA: shared.uFogA, uFogB: shared.uFogB, uFogNear: { value: 0 },
      uAz: { value: L.az }, uEl: { value: L.el }, uW: { value: L.w }, uH: { value: L.h }, uR: { value: L.r }, uScale: { value: 1 },
      uTexA: { value: blank }, uTexB: { value: blank },
      uFitA: { value: new THREE.Vector4(1, 1, 0, 0) }, uFitB: { value: new THREE.Vector4(1, 1, 0, 0) },
      uBookA: { value: new THREE.Vector4(...NO_BOOK) }, uBookB: { value: new THREE.Vector4(...NO_BOOK) },
      uHasA: { value: 0 }, uHasB: { value: 0 }, uLinA: { value: 0 }, uLinB: { value: 0 }, uStillA: { value: 0 }, uStillB: { value: 0 },
      uMix: { value: 0 }, uSlideA: { value: 0 }, uSlideB: { value: 0 },
      uSeed: { value: (L.index * 0.6180339) % 1 }, uBright: { value: 1 }, uHalo: { value: 0 }, uHero: { value: 0 }, uOpacity: { value: 1 },
    };
  }

  const tiles = layout.map((L) => {
    const u = uniformsFor(L);
    const mat = new THREE.ShaderMaterial({
      uniforms: u, vertexShader: TILE_VERT, fragmentShader: TILE_FRAG,
      transparent: true, depthWrite: false, side: THREE.DoubleSide, forceSinglePass: true,
    });
    const mesh = new THREE.Mesh(geo, mat);
    mesh.frustumCulled = false;      // the vertex shader places it; the square's own bounds mean nothing
    mesh.renderOrder = rank[L.index];
    mesh.userData.tile = L.index;
    group.add(mesh);
    return {
      index: L.index, base: L, mesh, u,
      dir: dirOf(L.az, L.el),
      cur: { az: L.az, el: L.el, w: L.w, h: L.h, r: L.r },
      texA: null, texB: null, aspectA: 1, aspectB: 1, lookA: null, lookB: null,
      fade: null, heroOn: false, heroT: 0, hold: 0, phase: L.index * 1.37,
    };
  });

  // ---- the watched tile's depth: a colourless copy keeping only its solid middle ----------------------
  const du = uniformsFor(layout[0] || { az: 0, el: 0, w: 0.1, h: 0.1, r: room.tileFar, index: 0 });
  const depthMat = new THREE.ShaderMaterial({
    uniforms: du, vertexShader: TILE_VERT, fragmentShader: TILE_FRAG, defines: { DEPTH_ONLY: '' },
    transparent: false, depthWrite: true, colorWrite: false, side: THREE.DoubleSide,
    polygonOffset: true, polygonOffsetFactor: 1, polygonOffsetUnits: 1,   // a hair behind the colour pass, which then passes
  });
  const depthMesh = new THREE.Mesh(geo, depthMat);
  depthMesh.name = 'tile-depth';
  depthMesh.frustumCulled = false;
  depthMesh.renderOrder = -41;
  depthMesh.visible = false;
  group.add(depthMesh);

  const holdOf = (i) => tiles[i].hold;
  const isVideoTex = (tex) => !!(tex && tex.isVideoTexture);

  function setLook(u, layer, look) {
    const book = look && look.book;
    const v = layer === 'A' ? u.uBookA.value : u.uBookB.value;
    if (book) v.set(book[0], book[1], book[2], book[3]); else v.set(NO_BOOK[0], NO_BOOK[1], NO_BOOK[2], NO_BOOK[3]);
    (layer === 'A' ? u.uStillA : u.uStillB).value = look && look.still ? 1 : 0;
  }
  function setLayer(t, layer, tex, look) {
    const u = t.u;
    if (layer === 'A') { u.uTexA.value = tex || blank; u.uHasA.value = tex ? 1 : 0; u.uLinA.value = isVideoTex(tex) ? 1 : 0; }
    else { u.uTexB.value = tex || blank; u.uHasB.value = tex ? 1 : 0; u.uLinB.value = isVideoTex(tex) ? 1 : 0; }
    setLook(u, layer, look);
  }

  function finishFade(t) {
    const f = t.fade;
    if (!f) return;
    t.fade = null;
    const old = t.texA;
    t.texA = t.texB; t.aspectA = t.aspectB; t.lookA = t.lookB;
    t.texB = null; t.lookB = null;
    setLayer(t, 'A', t.texA, t.lookA);
    setLayer(t, 'B', null, null);
    t.u.uMix.value = 0; t.u.uSlideA.value = 0; t.u.uSlideB.value = 0;
    if (f.onDone) { try { f.onDone(old); } catch (e) { /* the caller's problem */ } }
  }

  /** Crossfade tile i to `tex` (aspect w/h) over dur seconds; slide -1 | 0 | 1 slides it in sideways;
   *  look = { book?, still? } (see the header). */
  function show(i, tex, aspect, { dur = 1.6, slide = 0, onDone = null, look = null } = {}) {
    const t = tiles[i];
    if (!t) { if (onDone) onDone(tex); return; }
    if (t.fade) finishFade(t);
    t.texB = tex; t.aspectB = aspect > 0 ? aspect : 1; t.lookB = look;
    setLayer(t, 'B', tex, look);
    t.u.uMix.value = 0;
    // wave 6: a swap begun in low motion is a cross-fade in place; one under way finishes as it began
    const slid = isLow() ? 0 : slide;
    t.fade = { t: 0, dur: Math.max(0.05, dur), slide: slid, onDone };
  }

  /** Change the picture tile i shows now without a fade (a sharper copy of the same still).
   *  Returns the texture it replaced, or null. */
  function replaceCurrent(i, tex, aspect, look) {
    const t = tiles[i];
    if (!t) return null;
    if (t.fade) {
      const old = t.texB;
      t.texB = tex; if (aspect > 0) t.aspectB = aspect;
      if (look !== undefined) t.lookB = look;
      setLayer(t, 'B', tex, t.lookB);
      return old;
    }
    const old = t.texA;
    t.texA = tex; if (aspect > 0) t.aspectA = aspect;
    if (look !== undefined) t.lookA = look;
    setLayer(t, 'A', tex, t.lookA);
    return old;
  }

  /** The texture tile i is showing (or fading to). */
  const current = (i) => { const t = tiles[i]; return t ? (t.fade ? t.texB : t.texA) : null; };
  const fading = (i) => !!(tiles[i] && tiles[i].fade);

  function setHero(i, on) { const t = tiles[i]; if (t) t.heroOn = !!on; }

  /** One frame: fades, hero easing, drift, breathing, brightness. dim = dome.dim, time in seconds. */
  function frame(dt, dim, time) {
    // wave 6: the motion share (1 full .. 0.5 low) scales the bands' turn and the bob; lowU (0 .. 1) the watched tile
    const mk = shared.motionK == null ? 1 : shared.motionK;
    const lowU = shared.motionLow == null ? 0 : shared.motionLow;
    const base = driftLevel(shared.drift);
    lvl.rate = base.rate * mk; lvl.bob = base.bob * mk; lvl.pic = base.pic;
    const level = lvl;
    const slower = 1 + (HERO_LOW.slower - 1) * lowU;
    const reach = 1 - (1 - HERO_LOW.reach) * lowU;
    const stillK = pictureDrift(mk, base.pic, _pd).still;
    for (let k = 0; k < tiles.length; k++) {
      const t = tiles[k];
      const target = t.heroOn ? 1 : 0;
      if (t.heroT !== target) {
        const step = dt / ((t.heroOn ? HERO.inS : HERO.outS) * slower);
        t.heroT = t.heroOn ? Math.min(1, t.heroT + step) : Math.max(0, t.heroT - step);
      }
      t.hold = smooth(t.heroT);
    }
    drift.step(dt, level, holdOf);
    const fogOverlap = shared.fogOverlap || 0;
    // wave 3: with the steam on the watched tile is drawn bigger, so its band reaches past its old edge into the
    // fog while its clear middle keeps its size (tileMaterial EDGE); and the lights going down for the watched
    // tile dim the others less, so the steam blends them instead of the dark swallowing them
    const steam = Math.max(0, Math.min(1, shared.uFogHaze ? shared.uFogHaze.value : 0));
    let hero = -1, heroS = 0.5, fogHero = -1, fogS = 0.01;
    for (let k = 0; k < tiles.length; k++) {
      const t = tiles[k];
      const L = t.base, u = t.u;
      if (t.fade) {
        const f = t.fade;
        f.t += dt;
        const s = smooth(f.t / f.dur);
        u.uMix.value = s;
        u.uSlideA.value = f.slide * SLIDE * s;
        u.uSlideB.value = -f.slide * SLIDE * (1 - s);
        if (f.t >= f.dur) finishFade(t);
      }
      const s = t.hold;
      const sr = s * reach;   // wave 6: how far it has come forward and grown (half the way in low motion)
      // wave 4: a book holding only its tile's window says the whole picture's aspect as its `shape`, so the
      // watched tile's height does not jump when its live clip takes over from the book
      const aspect = t.fade ? ((t.lookB && t.lookB.shape > 0) ? t.lookB.shape : t.aspectB) : ((t.lookA && t.lookA.shape > 0) ? t.lookA.shape : t.aspectA);
      const elRest = L.el + drift.elOff(k, time, level, s);
      const elH = clamp(L.el, HERO.minElDeg * DEG, HERO.maxElDeg * DEG);
      const hW = (HERO.widthDeg * DEG) / Math.max(0.5, Math.cos(elH));
      const hH = clamp(HERO.widthDeg / Math.max(0.2, aspect), HERO.minHDeg, HERO.maxHDeg) * DEG;
      const c = t.cur;
      c.az = wrap(L.az + drift.azOff(k));
      c.el = elRest + (elH - elRest) * sr;
      c.w = L.w + (hW - L.w) * sr;
      c.h = L.h + (hH - L.h) * sr;
      c.r = L.r + (room.heroDistance - L.r) * sr;
      u.uAz.value = c.az; u.uEl.value = c.el; u.uW.value = c.w; u.uH.value = c.h; u.uR.value = c.r;
      u.uScale.value = (1 + BREATH_AMP * mk * (1 - s) * Math.sin((time * 2 * Math.PI) / BREATH_S + t.phase)) * (1 + FOG_OVERLAP * fogOverlap * (1 - s))
        * (1 + HERO_STEAM_GROW * steam * sr);
      // the cut game's seam (shell/index.js react.zoom): a share added to a resting tile's size; 0 or unset changes nothing
      if (shared.zoom) u.uScale.value *= 1 + shared.zoom * (1 - s);
      // wave 6: the picture's drift in its frame at the motion share (pictureDrift: stills and clips alike)
      const sa = t.lookA && t.lookA.still ? stillK : 0, sb = t.lookB && t.lookB.still ? stillK : 0;
      if (u.uStillA.value !== sa) u.uStillA.value = sa;
      if (u.uStillB.value !== sb) u.uStillB.value = sb;
      u.uHero.value = s;
      u.uHalo.value = s * (0.75 + 0.25 * Math.sin((time * 2 * Math.PI) / BREATH_S));
      u.uBright.value = Math.pow(1 - dim * (1 - s) * (1 - STEAM_DIM_EASE * steam), 2.2);   // the desktop dims in sRGB: the same look in linear light
      const pa = (c.w * Math.cos(c.el)) / Math.max(1e-3, c.h);
      coverFit(t.aspectA, pa, _fit); cropUv(_fit, t.lookA && t.lookA.crop); u.uFitA.value.set(_fit[0], _fit[1], _fit[2], _fit[3]);
      coverFit(t.aspectB, pa, _fit); cropUv(_fit, t.lookB && t.lookB.crop); u.uFitB.value.set(_fit[0], _fit[1], _fit[2], _fit[3]);
      t.mesh.renderOrder = s > 0.02 ? HERO_ORDER : rank[k];
      if (s > heroS) { heroS = s; hero = k; }
      if (s > fogS) { fogS = s; fogHero = k; }
    }
    // wave 3: the steam edge works hardest round the watched tile (shell/fog.js fogNear), by angle from it
    watched.tile = fogHero; watched.hold = fogHero >= 0 ? tiles[fogHero].hold : 0;
    if (fogHero >= 0) {
      const h = tiles[fogHero].cur;
      dirOf(h.az, h.el, _hd);
      watched.az = h.az; watched.el = h.el; watched.w = h.w; watched.h = h.h; watched.r = h.r;
      watched.scale = tiles[fogHero].u.uScale.value;
    }
    for (let k = 0; k < tiles.length; k++) {
      const t = tiles[k];
      if (k === fogHero) { t.u.uFogNear.value = 1; continue; }
      if (fogHero < 0) { t.u.uFogNear.value = 0; continue; }
      dirOf(t.cur.az, t.cur.el, _td);
      const a = Math.acos(Math.max(-1, Math.min(1, _hd.x * _td.x + _hd.y * _td.y + _hd.z * _td.z)));
      t.u.uFogNear.value = fogNear(a, watched.hold);
    }
    if (hero >= 0) {
      const src = tiles[hero].u;
      for (let j = 0; j < DEPTH_KEYS.length; j++) du[DEPTH_KEYS[j]].value = src[DEPTH_KEYS[j]].value;
      depthMesh.visible = true;
    } else depthMesh.visible = false;
  }

  function dispose(release) {
    for (const t of tiles) {
      if (release) { if (t.texA) release(t.texA); if (t.texB) release(t.texB); }
      t.mesh.material.dispose();
      group.remove(t.mesh);
    }
    group.remove(depthMesh);
    depthMat.dispose();
    geo.dispose(); blank.dispose();
    parent.remove(group);
  }

  /** Wave 4: tile i's resting patch in degrees, as its pictures should be sized: { wDeg, hDeg, pa } (pa = w / h on
   *  the sphere, the aspect its cover fit fills), with the steam's overlap at its thickest included. */
  function patchOf(i) {
    const L = layout[i];
    if (!L) return null;
    const grow = 1 + FOG_OVERLAP;
    const wDeg = (L.w * Math.cos(L.el) * grow) / DEG, hDeg = (L.h * grow) / DEG;
    return { wDeg, hDeg, pa: wDeg / Math.max(1e-3, hDeg) };
  }

  /** Wave 6 (lane FRAMES): compile the watched tile's depth copy now. It is hidden until a tile is first watched, so
   *  three compiled its program in that very frame, as the tile started to come forward (seen in the emulated
   *  headset: the one program linked after the session's first seconds). renderer.compile walks hidden objects too. */
  function warm(renderer, camera, scene) {
    if (!renderer || typeof renderer.compile !== 'function' || !camera) return false;
    try { renderer.compile(depthMesh, camera, scene || parent); return true; } catch (e) { return false; }
  }

  return { group, tiles, layout, drift, watched, show, replaceCurrent, current, fading, setHero, frame, dispose, patchOf, warm,
    get depthShown() { return depthMesh.visible; } };
}
