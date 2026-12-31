/* ============================================================================
 * dome/shell/tileMaterial.js - one tile of the dome as a shader (lane A, point 3;
 * wave 2: alive, seamless, drifting).
 *
 * The geometry is a plain subdivided square; the vertex shader bends it onto a
 * sphere round the dome centre at the tile's own radius, from its (az, el) and
 * its spans, so a tile can breathe, drift, come forward to the hero distance,
 * grow and slide without a new geometry and without allocating. The fragment
 * shader holds two pictures (A going, B coming) with a crossfade and a sideways
 * slide, a cover fit per picture, and the melt: the Bambi ending's feather curve
 * (stops 0:1, .44:1, .59:.86, .81:.37, 1:0 from bambi-projection.js MASK) read
 * along the tile's radius, pushed about by slow noise for `liquid`, or
 * dissolving into an iridescent soap film for `film`.
 *
 * Wave 2. A picture is either a plain texture (a still, a GIF, a poster, a live
 * clip) or a FLIPBOOK, an atlas of frames of a clip (feed/flipbook.js) played as
 * a loop with a cross-blend between neighbouring frames, so a video tile moves
 * without holding a decoder. Every picture drifts slowly inside its frame (a pan
 * and a small zoom of its uv), stills the most, and the watched tile holds still.
 * No picture surface is ever cut by its square: the whole alpha (melt, film and
 * halo together) is multiplied by a round guard that reaches zero before the
 * patch's border, so the border, corners included, is transparent in every melt
 * style and on the watched tile; tileAlpha() is the same sum in JS for the
 * tests. The watched tile draws its depth through a second, colourless copy
 * (DEPTH_ONLY) that keeps only the solid middle, so nothing behind it is cut out
 * in the shape of its square.
 *
 * Wave 3. With the steam on (shell/fog.js) a tile's edge cannot be found: no
 * halo ring, and the alpha falls away over a wide, noise-warped band that is
 * different on every tile and slowly moves (EDGE, steamEdge), with the steam's
 * puffs drawn over it; the watched tile is drawn bigger so its clear middle
 * keeps its size, and its depth copy keeps only the all but opaque middle.
 * ==========================================================================*/

export const MELT_CHOICES = Object.freeze(['feather', 'liquid', 'film']);
export const MELT_DEFAULT = 'liquid';
export const meltCode = (v) => Math.max(0, MELT_CHOICES.indexOf(v));

/** The round guard on the patch radius: 1 inside GUARD_IN, 0 from GUARD_OUT outward (the border is r >= 1).
 *  Polish round 2026-12-10: GUARD_IN 0.78 -> 0.8, so the pushed-out steam edge (EDGE below) is not cut early. */
export const GUARD_IN = 0.8;
export const GUARD_OUT = 0.97;
/** How far the liquid and film noise push the melt radius (n runs from -0.5 to 0.5). */
export const NOISE_LIQUID = 0.42;
export const NOISE_FILM = 0.16;
/** The watched tile's depth copy keeps the pixels at least this solid. */
export const DEPTH_ALPHA = 0.55;
/** Wave 3: with the steam on, the depth copy keeps only what is this solid, so its cut can never be seen. */
export const DEPTH_ALPHA_STEAM = 0.985;

/** The Bambi feather curve along a normalised radius (0 centre, 1 edge): the same stops as the T&C ending. */
export function bambiFeather(r) {
  if (r < 0.44) return 1;
  if (r < 0.59) return 1 + (0.86 - 1) * (r - 0.44) / 0.15;
  if (r < 0.81) return 0.86 + (0.37 - 0.86) * (r - 0.59) / 0.22;
  if (r < 1) return 0.37 * (1 - (r - 0.81) / 0.19);
  return 0;
}

/** Cover fit of a picture of aspect `ta` (w/h) into a patch of aspect `pa`: [scaleX, scaleY, offX, offY] in uv. */
export function coverFit(ta, pa, out = [1, 1, 0, 0]) {
  if (!(ta > 0) || !(pa > 0)) { out[0] = 1; out[1] = 1; out[2] = 0; out[3] = 0; return out; }
  if (ta > pa) { const s = pa / ta; out[0] = s; out[1] = 1; out[2] = (1 - s) / 2; out[3] = 0; }
  else { const s = ta / pa; out[0] = 1; out[1] = s; out[2] = 0; out[3] = (1 - s) / 2; }
  return out;
}

const sstep = (a, b, x) => { const t = Math.max(0, Math.min(1, (x - a) / (b - a))); return t * t * (3 - 2 * t); };

/**
 * Wave 3, the steam (shell/fog.js): with the fog on, a tile's edge cannot be found. The picture's alpha falls
 * away over a wide band that starts near the middle (EDGE.in0) and ends at the round guard, its radius warped
 * by a slow noise n2 that is different on every tile and moves, and torn by a finer noise n3 deeper in the
 * band, so the picture thins into the fog puffs that sit over that band. No ring, no rim: the wave 2 halo is
 * cut by the same amount. The watched tile gets the most of it but its middle stays clear (EDGE.heroIn0): it is
 * drawn bigger by HERO_STEAM_GROW (tiles.js), so its clear middle is as large as before the steam (0.42 x 1.35
 * against the wave 2 0.55) and the band reaches out past where its old edge was, into the fog, not into the picture.
 * fog = the amount's edge level (0..1, eased), near = closeness to the watched tile (0..1).
 *
 * Polish round (owner 2026-12-10, his first look at the house in the headset: "The images on the dome are cut on
 * the edges too much, I can barely tell most of the image couse of the pink fog around, we should push the pink fog
 * out a bit, keep it tho"): the band now starts at 0.45 of the radius (was 0.16) and ends at the guard (0.97, was
 * 0.9), tears less (0.4, was 0.6), and the watched tile's clear middle runs to 0.58 (was 0.42). At the default
 * amount a resting tile's picture is at least half solid over 0.385 of its square (was 0.254) and at least 0.8 solid
 * over 0.27 (was 0.11); the steam, its pink and its puffs stay, over less of each picture. The watched tile no longer
 * needs to be drawn a third bigger to keep its middle (HERO_STEAM_GROW 0.35 -> 0.18), which with HERO.widthDeg 54
 * (tiles.js) makes it 10 % smaller as seen (heroSeenDeg).
 */
export const EDGE = Object.freeze({ warp: 0.4, in0: 0.45, out: 0.97, heroIn0: 0.58, heroOut: 1.02, tear: 0.4,
  nearBoost: 0.2, haloCut: 1.6, tint: 0.32 });
export const HERO_STEAM_GROW = 0.18;

/**
 * How wide the watched tile's picture reads, as seen from the dome centre (the player's eye): the drawn span in
 * degrees times the radius share where its alpha is still at least half (on its middle line, the noise at rest).
 * spanDeg = the tile's drawn span before the steam's grow, fog = the eased edge level (0..1). Pure.
 */
export function heroSeenDeg(spanDeg, fog = 0.88) {
  let r50 = 0;
  for (let k = 0; k <= 400; k++) { const r = k / 400; if (tileAlpha(r, 0, { melt: 1, hero: 1, n: 0, cover: 1, fog, near: 1 }) >= 0.5) r50 = r; }
  return spanDeg * (1 + HERO_STEAM_GROW * Math.max(0, Math.min(1, fog))) * r50;
}
export function edgeAmount(fog, near = 0) {
  const f = Math.max(0, Math.min(1, fog));
  return Math.min(1, f * (1 - EDGE.nearBoost + EDGE.nearBoost * Math.max(0, Math.min(1, near))));
}
/** The steam edge's own alpha at radius r (0..1, before the guard): 1 in the middle, 0 past the band. */
export function steamEdge(r, n2 = 0, n3 = 0, hero = 0) {
  const rw = r * (1 + EDGE.warp * n2);
  const r0 = EDGE.in0 + (EDGE.heroIn0 - EDGE.in0) * hero, r1 = EDGE.out + (EDGE.heroOut - EDGE.out) * hero;
  const k = Math.max(0, Math.min(1, (rw - r0) / (r1 - r0)));
  const s = k * k * (3 - 2 * k);
  return (1 - s) * (1 - EDGE.tear * k * Math.max(0, Math.min(1, 0.5 + n3)));
}

/**
 * The tile's alpha at patch point (px, py) in [-1, 1]^2, the JS mirror of tileMask() in TILE_FRAG.
 * melt 0 | 1 | 2, hero 0..1, n, n2, n3 the noise values (-0.5..0.5), cover the pictures' weight (0..1),
 * halo 0..1; wave 3: fog the steam edge level and near the closeness to the watched tile (edgeAmount).
 * With parts = true it returns { alpha, pic } (the picture's own alpha, guard applied).
 */
export function tileAlpha(px, py, { melt = 1, hero = 0, n = 0, n2 = 0, n3 = 0, cover = 1, halo = 0, fog = 0, near = 0 } = {}, parts = false) {
  const r = Math.hypot(px, py);
  let rl = r;
  if (melt === 1) rl = r * (1 + NOISE_LIQUID * n);
  else if (melt === 2) rl = r * (1 + NOISE_FILM * n);
  const rh = rl < 0.75 ? rl * 0.8 : 0.6 + (rl - 0.75) * 1.6;
  rl = rl + (rh - rl) * hero;
  let mask = bambiFeather(rl);
  if (melt === 2) {
    const edge = sstep(0.42, 0.92, r + 0.14 * n);
    mask *= 1 - sstep(0.78, 1.0, r + 0.22 * n);
    mask = Math.max(mask, edge * (1 - sstep(0.9, 1.05, r)) * 0.35 * cover);
  }
  const amt = edgeAmount(fog, near);
  mask = mask + (steamEdge(r, n2, n3, hero) - mask) * amt;
  const ring = sstep(0.5, 0.78, rl) * (1 - sstep(0.82, 1.0, rl)) * (1 - Math.min(1, EDGE.haloCut * Math.max(0, Math.min(1, fog))));
  const pic = mask * Math.min(1, cover);
  const alpha = pic + ring * halo * 0.35;
  const guard = 1 - sstep(GUARD_IN, GUARD_OUT, r);
  const a = Math.max(0, Math.min(1, alpha * guard));
  return parts ? { alpha: a, pic: pic * guard } : a;
}

/** Uniform values of a picture with no flipbook (cols, rows, frames, fps). */
export const NO_BOOK = Object.freeze([1, 1, 0, 0]);

export const TILE_VERT = /* glsl */`
uniform float uAz, uEl, uW, uH, uR, uScale;
uniform vec3 uCentre;
varying vec2 vUv;
void main() {
  vUv = uv;
  float az = uAz - (uv.x - 0.5) * uW * uScale;
  float el = uEl + (uv.y - 0.5) * uH * uScale;
  float c = cos(el);
  vec3 d = vec3(-sin(az) * c, sin(el), -cos(az) * c);
  vec3 p = uCentre + d * uR;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(p, 1.0);
}`;

export const TILE_FRAG = /* glsl */`
uniform sampler2D uTexA, uTexB;
uniform vec4 uFitA, uFitB, uBookA, uBookB;
uniform float uHasA, uHasB, uLinA, uLinB, uStillA, uStillB;
uniform float uMix, uSlideA, uSlideB;
uniform float uMelt, uTime, uSeed, uBright, uHalo, uHero, uOpacity, uDrift;
uniform vec3 uAccent, uFilmTint, uIriA, uIriB;
uniform float uIri;
uniform float uFogHaze, uFogNear;
uniform vec3 uFogA, uFogB;
varying vec2 vUv;

float hash(vec2 p) { return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453); }
float vnoise(vec2 p) {
  vec2 i = floor(p), f = fract(p);
  vec2 u = f * f * (3.0 - 2.0 * f);
  return mix(mix(hash(i), hash(i + vec2(1.0, 0.0)), u.x), mix(hash(i + vec2(0.0, 1.0)), hash(i + vec2(1.0, 1.0)), u.x), u.y);
}
float bambi(float r) {
  if (r < 0.44) return 1.0;
  if (r < 0.59) return mix(1.0, 0.86, (r - 0.44) / 0.15);
  if (r < 0.81) return mix(0.86, 0.37, (r - 0.59) / 0.22);
  if (r < 1.0) return mix(0.37, 0.0, (r - 0.81) / 0.19);
  return 0.0;
}
vec3 toLinear(vec3 c) { return mix(c / 12.92, pow((c + 0.055) / 1.055, vec3(2.4)), step(0.04045, c)); }
// a picture slid sideways fades out over a wide soft band, never along a hard line
float inside(vec2 u) {
  return smoothstep(-0.05, 0.22, u.x) * (1.0 - smoothstep(0.78, 1.05, u.x));
}
// the slow drift of a picture inside its frame: a small zoom and a pan that never shows past the picture
vec2 drift(vec2 uv, float still, float ph) {
  float amp = (0.55 * still + uDrift * (0.35 + 0.45 * still)) * (1.0 - uHero);
  float z = 1.0 + amp * (0.1 + 0.03 * sin(uTime * 0.09 + ph * 5.0));
  vec2 pan = (1.0 - 1.0 / z) * 0.42 * vec2(sin(uTime * 0.11 + ph * 6.3), sin(uTime * 0.083 + ph * 2.9));
  return 0.5 + (uv - 0.5) / z + pan;
}
vec2 cellUv(float i, vec2 cu, vec4 book) {
  float col = mod(i, book.x);
  float row = floor(i / book.x);
  return vec2((col + cu.x) / book.x, 1.0 - (row + 1.0 - cu.y) / book.y);
}
// a plain picture, or a flipbook (book = cols, rows, frames, fps) played as a loop with a cross-blend
vec4 picture(sampler2D tex, vec2 uv, vec4 book, float ph) {
  if (book.z < 1.5) return texture2D(tex, uv);
  float f = mod(uTime * book.w + ph * book.z, book.z);
  float i0 = floor(f);
  float i1 = mod(i0 + 1.0, book.z);
  float k = smoothstep(0.0, 1.0, f - i0);
  vec2 cu = clamp(uv, vec2(0.008), vec2(0.992));
  return mix(texture2D(tex, cellUv(i0, cu, book)), texture2D(tex, cellUv(i1, cu, book)), k);
}
// the melt: alpha of the patch point p (-1..1 each way), mirrored in JS by tileAlpha(). Wave 3: with the steam
// on (uFogHaze), the edge is the steam edge instead: a wide band from near the middle to the guard, its radius
// warped by n2 (slow, its own on every tile) and torn by n3 deeper in, so there is no line to find; the halo
// ring is cut by the same amount. picA is the picture's own alpha (the depth copy keeps only its solid middle).
float tileMask(vec2 p, float n, float n2, float n3, float cover, out float ring, out float picA, out float edgeA) {
  float r = length(p);
  float rl = r;
  if (uMelt > 0.5 && uMelt < 1.5) rl = r * (1.0 + ${NOISE_LIQUID.toFixed(3)} * n);    // liquid: the edge runs
  else if (uMelt > 1.5) rl = r * (1.0 + ${NOISE_FILM.toFixed(3)} * n);                // film: a gentler wander
  float rh = rl < 0.75 ? rl * 0.8 : 0.6 + (rl - 0.75) * 1.6;                          // the watched tile shows more
  rl = mix(rl, rh, uHero);
  float mask = bambi(rl);
  if (uMelt > 1.5) {
    float edge = smoothstep(0.42, 0.92, r + 0.14 * n);
    mask *= 1.0 - smoothstep(0.78, 1.0, r + 0.22 * n);
    mask = max(mask, edge * (1.0 - smoothstep(0.9, 1.05, r)) * 0.35 * cover);
  }
  float amt = min(1.0, clamp(uFogHaze, 0.0, 1.0) * (${(1 - EDGE.nearBoost).toFixed(3)} + ${EDGE.nearBoost.toFixed(3)} * uFogNear));
  edgeA = 1.0;
  if (amt > 0.0005) {
    float rw = r * (1.0 + ${EDGE.warp.toFixed(3)} * n2);
    float r0 = mix(${EDGE.in0.toFixed(3)}, ${EDGE.heroIn0.toFixed(3)}, uHero), r1 = mix(${EDGE.out.toFixed(3)}, ${EDGE.heroOut.toFixed(3)}, uHero);
    float k = clamp((rw - r0) / (r1 - r0), 0.0, 1.0);
    edgeA = (1.0 - k * k * (3.0 - 2.0 * k)) * (1.0 - ${EDGE.tear.toFixed(3)} * k * clamp(0.5 + n3, 0.0, 1.0));
    mask = mix(mask, edgeA, amt);
  }
  ring = smoothstep(0.5, 0.78, rl) * (1.0 - smoothstep(0.82, 1.0, rl)) * (1.0 - min(1.0, ${EDGE.haloCut.toFixed(3)} * clamp(uFogHaze, 0.0, 1.0)));
  float guard = 1.0 - smoothstep(${GUARD_IN.toFixed(3)}, ${GUARD_OUT.toFixed(3)}, r);
  picA = mask * min(1.0, cover);
  float alpha = picA + ring * uHalo * 0.35;
  picA *= guard;
  edgeA = mix(1.0, edgeA, amt);
  // the round guard: whatever the melt, the noise, the steam or the halo, nothing reaches the square's border
  return clamp(alpha * guard, 0.0, 1.0);
}

void main() {
  vec2 p = (vUv - 0.5) * 2.0;
  float r = length(p);
  // past the round guard the alpha is exactly zero in every look: skip the shading and the blend (a quarter of
  // the square), which pays for the steam edge's two noises where it is on
  if (r >= ${GUARD_OUT.toFixed(3)}) discard;
  float n = vnoise(p * 1.6 + vec2(uSeed * 7.13, uTime * 0.045)) + 0.5 * vnoise(p * 3.4 - vec2(uTime * 0.061, uSeed * 3.7));
  n = n / 1.5 - 0.5;
  // the steam edge's own noises (only read while the steam is on): n2 large and slow, which warps the band's
  // radius differently on every tile, and n3 finer, which tears the band into wisps
  float n2 = 0.0, n3 = 0.0;
  if (uFogHaze > 0.0005) {
    n2 = vnoise(p * 1.3 + vec2(uTime * 0.031 + uSeed * 4.1, -uTime * 0.023 + uSeed * 1.7)) + 0.6 * vnoise(p * 2.7 + vec2(-uTime * 0.047, uTime * 0.038 + uSeed));
    n2 = n2 / 1.6 - 0.5;
    n3 = vnoise(p * 4.6 + vec2(uSeed * 2.3 - uTime * 0.07, uTime * 0.052)) + 0.5 * vnoise(p * 9.1 + vec2(uTime * 0.09, uSeed * 5.1));
    n3 = n3 / 1.5 - 0.5;
  }

  vec2 ua = vUv + vec2(uSlideA, 0.0);
  vec2 ub = vUv + vec2(uSlideB, 0.0);
  float wa = (1.0 - uMix) * uHasA * inside(ua);
  float wb = uMix * uHasB * inside(ub);
  float cover = wa + wb;
  float ring, picA, edgeA;
  float alpha = tileMask(p, n, n2, n3, cover, ring, picA, edgeA) * uOpacity;
#ifdef DEPTH_ONLY
  // with the steam on, only the all but opaque middle: the copy cuts what lies behind the watched tile, and a cut
  // where the picture is still half see-through would show as a dark oval round it
  if (picA * uOpacity < mix(${DEPTH_ALPHA.toFixed(3)}, ${DEPTH_ALPHA_STEAM.toFixed(3)}, clamp(uFogHaze, 0.0, 1.0))) discard;
  gl_FragColor = vec4(0.0);
#else
  vec4 ca = picture(uTexA, drift(ua, uStillA, uSeed) * uFitA.xy + uFitA.zw, uBookA, uSeed);
  vec4 cb = picture(uTexB, drift(ub, uStillB, uSeed + 0.37) * uFitB.xy + uFitB.zw, uBookB, uSeed + 0.37);
  vec3 la = uLinA > 0.5 ? toLinear(ca.rgb) : ca.rgb;
  vec3 lb = uLinB > 0.5 ? toLinear(cb.rgb) : cb.rgb;
  vec3 col = (la * wa + lb * wb) / max(cover, 1e-4);
  if (uFogHaze > 0.0005) {
    // where the picture thins it takes on the steam's pink, so it meets the puffs over it in their own colour
    vec3 fog = mix(uFogA, uFogB, clamp(0.5 + n2, 0.0, 1.0));
    col = mix(col, fog, ${EDGE.tint.toFixed(3)} * clamp(uFogHaze, 0.0, 1.0) * (1.0 - edgeA));
  }
  if (uMelt > 1.5) {
    // film: the skirt turns to a thin soap film whose colour runs round the edge, then thins away
    float edge = smoothstep(0.42, 0.92, r + 0.14 * n);
    vec3 iri = 0.5 + 0.5 * cos(6.2831853 * (vec3(0.0, 0.33, 0.67) + r * 2.3 + n * 1.4 + uTime * 0.03));
    // wave 5: the rainbow in the trance palette (uIri 1), the palette's own two tones in any other
    iri = mix(mix(uIriA, uIriB, 0.5 + 0.5 * cos(6.2831853 * (r * 2.3 + n * 1.4 + uTime * 0.03))), iri, uIri);
    iri = mix(uFilmTint, iri, 0.5);
    col = mix(col, iri * 0.85, edge * 0.8);
  }
  col *= uBright;
  col += uAccent * uHalo * ring * 0.55;
  gl_FragColor = vec4(col, alpha);
  #include <colorspace_fragment>
#endif
}`;
