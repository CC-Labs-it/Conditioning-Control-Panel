/* ============================================================================
 * dome/cut/sync/heart.js - the track's picture as the heart of the room (lane
 * SYNC, point 6): large, curved, behind the play window.
 *
 * ROUND 2 (lane MUSIC; the owner after playing: "way too faded on the edges,
 * lets make it a bit more big and visible, so it dominates the screen"). The
 * picture is now SOLID and BIG: about 60 degrees tall for a portrait video at
 * 5 m (the seated player's whole centre), sharp and fully opaque out to about
 * nine tenths of its half spans, with a short soft rim (EDGE: in0 to out of
 * its own rounded-box radius, about 3 degrees on a 60 degree picture) instead
 * of the long fade below. The rim still has a little slow noise so it is never
 * a ruled line, the spill and the steam still sit round it, and it still
 * breathes on the kick, but only by about one per cent (a picture this large
 * moves nothing on its own: no drift, no zoom of the frame, no tilt). What
 * follows is the round 1 text, true except for the sizes and the fade.
 *
 * The owner turned down visible tile edges three times and said what fog means
 * to him: "a real fog, particles, like the steam eff we got in the CCP", and
 * "not really seeing when an image border ends, should blend with the fog
 * around". So the picture is never a rectangle on a wall. Three things, two
 * draws:
 *
 *   1. THE PICTURE, a patch of a sphere round the seated eye (the field group),
 *      far wider than the picture itself. Only the middle of the picture is
 *      sharp. Outward its alpha falls over a wide band whose radius is pushed
 *      about by slow noise and torn by a finer one (the tiles' own steam edge,
 *      shell/tileMaterial.js), it is read from blurrier and blurrier copies of
 *      itself (the video texture's own mip levels, a free blur), and it takes
 *      on the fog's colour, so it has gone long before its own border and the
 *      eye cannot say where. A round guard keeps the patch's square out of it
 *      in every case. The source is small (the test video is 360 by 640), so
 *      soft is made the look on purpose: a share of the blurred copy is laid
 *      over the sharp one as a bloom, and the whole of it breathes.
 *   2. THE SPILL, the same patch's outer part: the picture's colours, read from
 *      its smallest copies, as a wide glow of light with no shape of its own.
 *   3. THE STEAM, a volume of puffs (one instanced draw) standing in the band
 *      where the picture thins, most of them in front of it at their own
 *      depths, so a turn of the head slides them over the picture. Each puff
 *      wears the colour of the picture beside it (read in the vertex shader),
 *      mixed with the room's steam, so the picture is seen to come apart into
 *      coloured fog. They swell with the bass and thin out in a break.
 *
 * Round 9 (lane HOUSE): the Deeper performance's brain drain and melt. While
 * a drain or melt band runs, the picture's own pixels soften toward a much
 * blurrier copy of themselves (its mip levels again, so no new draw and no new
 * texture), by setCue's soften, which the sync lane holds under
 * THEATER.bandCap times the band's strength, so the picture always ghosts
 * through; melt adds a slow flowing warp of the picture's own uv
 * (MELT). Both ease back to sharp after the band.
 *
 * Options (`screen`): far (default, 5 m), near (4.4 m and larger in view, still
 * behind the farthest bubble), off. `glow` (soft | bright | off) is the spill.
 * Everything is in the field group: it stays in front of the body when the
 * room is turned or tilted, as the play window does.
 * ==========================================================================*/

import { fitSpans, fitKey, isStandard } from './screenFit.js';   // lane DOME: the player's Session screen fit

export const SCREEN_CHOICES = Object.freeze(['far', 'near', 'off']);
export const SCREEN_DEFAULT = 'far';
export const GLOW_CHOICES = Object.freeze(['soft', 'bright', 'off']);
export const GLOW_DEFAULT = 'soft';

const DEG = Math.PI / 180;
/** Each choice: distance (m), the box the picture is fitted in (degrees wide, high), where its middle sits (el).
 *  Round 2: the floor is 1.2 m under the seated eye (ROOM.centreY), so at 5 m it hides everything lower than about
 *  13.5 degrees down (15 at 4.4 m); each picture's lower edge stays at 12 degrees down and the rest rises above it.
 *  Round 6: a portrait picture then comes down PORTRAIT_DROP_DEG more (below), its foot at 17 down at 5 m. */
export const FLOOR_EL_DEG = -12;
export const SCREENS = Object.freeze({
  far: Object.freeze({ r: 5.0, boxDeg: [100, 60], elDeg: 18 }),     // a portrait video 60 degrees tall, -12 to 48
  near: Object.freeze({ r: 4.4, boxDeg: [112, 66], elDeg: 21 }),     // still behind the farthest bubble (4.2 m), -12 to 54
});
export const GLOWS = Object.freeze({ off: 0, soft: 0.3, bright: 0.55 });
/** The patch is this many times the picture's own spans, so the fade and the spill have room. */
export const GROW = 1.5;
/** The picture's edge band on its own normalised radius (1 = its border): solid inside in0, gone by out. Round 2: a
 *  short rim (was in0 0.46 with a 0.42 warp and a 0.72 tear: the long fade the owner called "way too faded"). */
export const EDGE = Object.freeze({ in0: 0.86, out: 0.995, warp: 0.035, tear: 0.2, tint: 0.12, blur: 1.6, round: 8, box: [0.94, 0.998] });
/** The patch's own guard, on a rounded-box radius of the patch (so neither its square nor a circle shows). */
export const GUARD = Object.freeze({ in: 0.86, out: 0.985, round: 4 });
/** The steam stands at and beyond the rim now, never over the middle of the picture. */
export const PUFFS = Object.freeze({ count: 84, k: [1.08, 1.7], depth: [-0.15, 0.9], size: [0.4, 0.85], alpha: 0.2 });
/** The picture's breath on the kick, as a share of the room's swell (round 2: half, about one per cent). */
export const BREATH = 0.5;
/** Round 9 (lane HOUSE): the drain's blurry copy (a mip bias) and the melt's warp (uv share at full melt, its flow speed). */
export const DRAIN = Object.freeze({ bias: 4.2 });
export const MELT = Object.freeze({ warp: 0.022, scale: 1.4, speed: 0.22 });

/** Round 9 (lane HOUSE): the share of the picture that stays sharp under a soften s (0..1). Pure, the shader's mirror. */
export const sharpShare = (s) => 1 - Math.max(0, Math.min(1, Number(s) || 0));

const sstep = (a, b, x) => { const t = Math.max(0, Math.min(1, (x - a) / (b - a))); return t * t * (3 - 2 * t); };

/** Round 6 (lane TUNE; the owner: "the vertical videos might wanna be adjusted slightly down"): a portrait picture's
 *  middle sits this many degrees under its choice's elDeg (far: 13 up, its foot 17 down, so the floor at 5 m covers
 *  the last few degrees of its soft rim); a landscape picture stays where it was. Whatever hangs on the picture
 *  (the hud at its foot, the words printed on it, the take lane's count, the streak mode's vanishing point) reads
 *  the drop through haze/bus.js (hazeBus.heart.drop), which the light shell writes every frame. */
export const PORTRAIT_DROP_DEG = 5;

/** Round 10 (lane LEVELS; the owner: "we should prob shrink by about 10 the screen of the video"): every picture is
 *  drawn at this share of what its screen choice's box fits, in both spans, about the same middle (a portrait one keeps
 *  its PORTRAIT_DROP_DEG). Far portrait: 54 degrees tall, -14 to 40 (its foot 3 degrees higher than the 17 down of
 *  round 6); far landscape: 90 by about 51, -7.3 to 43.3. Whatever hangs on the picture reads its spans through
 *  haze/bus.js and follows by itself. */
export const SHRINK = 0.9;

/** Pass 26 (the owner: "the video player for standup videos is too big"): a portrait picture is drawn at this share
 *  again, in both spans, from its top down: its foot stays where it was and its middle comes lower (the drop grows by
 *  half the height given up). Far portrait: 40.5 degrees tall and about 23 wide, from 14 down to 26.5 up. */
export const PORTRAIT_SHRINK = 0.7875;   // pass 28 (the owner: "the screen is too small , make it about 5% bigger"): 0.75 before

/** Pass 27 (the owner: "the width of the landscape videos smaller, make the whole video smaller if needed"): a landscape
 *  picture (and a square or 4:3 one, any aspect of 1 or more) is drawn at this share again, in both spans, from its top
 *  down as PORTRAIT_SHRINK does: its foot stays where it was. Far 16:9: 63 by about 35.4 degrees, 7.3 down to 28.1 up. */
export const LANDSCAPE_SHRINK = 0.735;   // pass 28: 0.7 before, 5 % bigger with the portrait one

/** Pass 27: the share a picture of this aspect is drawn at after SHRINK (PORTRAIT_SHRINK under 1, else LANDSCAPE_SHRINK). */
export function shapeShrink(aspect) { const a = aspect > 0 ? aspect : 16 / 9; return a < 1 ? PORTRAIT_SHRINK : LANDSCAPE_SHRINK; }

/** The picture's half spans (radians) for an aspect (w / h), fitted inside a choice's box and drawn at SHRINK of it, its middle (el) and how far
 *  that middle was lowered (drop, radians: a portrait picture's PORTRAIT_DROP_DEG and, pass 26 and 27, half the height
 *  either shape gave up to its own shrink k, shapeShrink by default; k 1 is the size before). Pure. */
export function pictureSpans(aspect, choice = SCREEN_DEFAULT, k = null) {
  const s = SCREENS[choice] || SCREENS[SCREEN_DEFAULT];
  const a = aspect > 0 ? aspect : 16 / 9;
  let w = s.boxDeg[0], h = w / a;
  if (h > s.boxDeg[1]) { h = s.boxDeg[1]; w = h * a; }
  w *= SHRINK; h *= SHRINK;
  let drop = a < 1 ? PORTRAIT_DROP_DEG : 0;
  const kk = Number.isFinite(k) && k > 0 ? k : shapeShrink(a);
  { const h0 = h; w *= kk; h *= kk; drop += (h0 - h) / 2; }   // pass 26 and 27: shrunk from its top, so its foot stays where it was
  return { halfAz: (w / 2) * DEG, halfEl: (h / 2) * DEG, r: s.r, el: (s.elDeg - drop) * DEG, drop: drop * DEG };
}

/** The picture's face as the seat sees it, in degrees: { halfAz, halfEl, el (its middle), lo, hi (its foot and top),
 *  drop }. Pure (sync/plan.js spreads the targets over it). */
export function faceDeg(aspect, choice = SCREEN_DEFAULT, k = null) {
  const s = pictureSpans(aspect, choice, k);
  const halfAz = s.halfAz / DEG, halfEl = s.halfEl / DEG, el = s.el / DEG;
  return { halfAz, halfEl, el, lo: el - halfEl, hi: el + halfEl, drop: s.drop / DEG };
}

/** Pass 26: the play field, in degrees as faceDeg. The targets keep spreading over the face a picture had before
 *  PORTRAIT_SHRINK and (pass 27) LANDSCAPE_SHRINK, so a smaller player never crowds the level. */
export function playFaceDeg(aspect, choice = SCREEN_DEFAULT) { return faceDeg(aspect, choice, 1); }

/** Pass 27: the whole share a picture is drawn at against its box (SHRINK times its shape's own), from its half spans
 *  (halfAz / halfEl is its aspect): what hud/ui.js footRiseDeg wants for the picture on the bus. */
export function drawnShare(halfAz, halfEl) { return SHRINK * shapeShrink(halfEl > 0 ? halfAz / halfEl : 16 / 9); }

/**
 * The picture's own alpha at a point of the patch, the JS mirror of the shader (tests): p = [x, y] in -1..1 over the
 * patch, n1 and n2 the two noises (-0.5..0.5). 0 at and beyond the picture's border and at the patch's border.
 */
export function heartAlpha(px, py, n1 = 0, n2 = 0) {
  const qx = px * GROW, qy = py * GROW;
  const rr = Math.pow(Math.pow(Math.abs(qx), EDGE.round) + Math.pow(Math.abs(qy), EDGE.round), 1 / EDGE.round);   // a rounded box, not a circle
  const rw = rr * (1 + EDGE.warp * n1);
  const k = Math.max(0, Math.min(1, (rw - EDGE.in0) / (EDGE.out - EDGE.in0)));
  const core = (1 - k * k * (3 - 2 * k)) * (1 - EDGE.tear * k * Math.max(0, Math.min(1, 0.5 + n2)));
  // the picture's own rectangle is never reached: its alpha is forced to zero on the way to it
  const box = (1 - sstep(EDGE.box[0], EDGE.box[1], Math.abs(qx))) * (1 - sstep(EDGE.box[0], EDGE.box[1], Math.abs(qy)));
  const gp = Math.pow(Math.pow(Math.abs(px), GUARD.round) + Math.pow(Math.abs(py), GUARD.round), 1 / GUARD.round);
  const guard = 1 - sstep(GUARD.in, GUARD.out, gp);
  return Math.max(0, Math.min(1, core * box * guard));
}

const NOISE = /* glsl */`
float hash(vec2 p) { return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453); }
float vnoise(vec2 p) {
  vec2 i = floor(p), f = fract(p);
  vec2 u = f * f * (3.0 - 2.0 * f);
  return mix(mix(hash(i), hash(i + vec2(1.0, 0.0)), u.x), mix(hash(i + vec2(0.0, 1.0)), hash(i + vec2(1.0, 1.0)), u.x), u.y);
}
vec3 toLinear(vec3 c) { return mix(c / 12.92, pow((c + 0.055) / 1.055, vec3(2.4)), step(0.04045, c)); }`;

// the patch: a plain square bent onto a sphere round the field's origin, from its centre (0, uEl) and half spans
const PIC_VERT = /* glsl */`
uniform float uEl, uHalfAz, uHalfEl, uR, uScale;
varying vec2 vUv;
void main() {
  vUv = uv;
  float az = -(uv.x - 0.5) * 2.0 * uHalfAz * uScale;
  float el = uEl + (uv.y - 0.5) * 2.0 * uHalfEl * uScale;
  float c = cos(el);
  vec3 p = vec3(-sin(az) * c, sin(el), -cos(az) * c) * uR;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(p, 1.0);
}`;

const PIC_FRAG = /* glsl */`
uniform sampler2D uVid;
uniform float uTime, uOpacity, uGlow, uSpill, uSwell, uSeed, uSoften, uMelt;
uniform vec3 uFogA, uFogB;
varying vec2 vUv;
${NOISE}
void main() {
  vec2 p = (vUv - 0.5) * 2.0;
  float pr = length(p);
  vec2 ap = abs(p);
  float gp = pow(pow(ap.x, ${GUARD.round.toFixed(1)}) + pow(ap.y, ${GUARD.round.toFixed(1)}), ${(1 / GUARD.round).toFixed(4)});
  if (gp >= ${GUARD.out.toFixed(3)}) discard;
  float guard = 1.0 - smoothstep(${GUARD.in.toFixed(3)}, ${GUARD.out.toFixed(3)}, gp);
  vec2 q = p * ${GROW.toFixed(3)};                       // 1 at the picture's own border
  float n1 = vnoise(q * 0.95 + vec2(uTime * 0.031 + uSeed, -uTime * 0.023)) + 0.6 * vnoise(q * 2.3 + vec2(-uTime * 0.047, uTime * 0.038 + uSeed));
  n1 = n1 / 1.6 - 0.5;
  float n2 = vnoise(q * 4.4 + vec2(uSeed * 2.3 - uTime * 0.07, uTime * 0.052)) + 0.5 * vnoise(q * 8.7 + vec2(uTime * 0.09, uSeed * 5.1));
  n2 = n2 / 1.5 - 0.5;
  // the picture's own radius is a rounded box's (so most of the frame is clear), never a circle's or a square's
  vec2 aq = abs(q);
  float rr = pow(pow(aq.x, ${EDGE.round.toFixed(1)}) + pow(aq.y, ${EDGE.round.toFixed(1)}), ${(1 / EDGE.round).toFixed(4)});
  float rw = rr * (1.0 + ${EDGE.warp.toFixed(3)} * n1);
  float k = clamp((rw - ${EDGE.in0.toFixed(3)}) / ${(EDGE.out - EDGE.in0).toFixed(3)}, 0.0, 1.0);
  float ks = k * k * (3.0 - 2.0 * k);
  float core = (1.0 - ks) * (1.0 - ${EDGE.tear.toFixed(3)} * k * clamp(0.5 + n2, 0.0, 1.0));
  core *= (1.0 - smoothstep(${EDGE.box[0].toFixed(3)}, ${EDGE.box[1].toFixed(3)}, abs(q.x))) * (1.0 - smoothstep(${EDGE.box[0].toFixed(3)}, ${EDGE.box[1].toFixed(3)}, abs(q.y)));
  // the picture, breathing a little, sharp in the middle and read from blurrier copies of itself toward the edge;
  // in the band it also runs a little, like the tiles' liquid melt
  vec2 uv = q / (1.0 + uSwell) * 0.5 + 0.5 + ks * 0.008 * vec2(n1, n2);
  // round 9 (lane HOUSE): melt, a slow flowing warp of the picture's own uv
  if (uMelt > 0.001) {
    vec2 fq = q * ${MELT.scale.toFixed(2)};
    float ft = uTime * ${MELT.speed.toFixed(3)};
    uv += uMelt * ${MELT.warp.toFixed(4)} * vec2(vnoise(fq + vec2(0.0, ft)) - 0.5, vnoise(fq * 1.3 + vec2(ft * 0.8, 4.1)) - 0.5) * 2.0;
  }
  uv = clamp(uv, 0.004, 0.996);
  vec3 sharp = toLinear(texture2D(uVid, uv, ${EDGE.blur.toFixed(2)} * ks).rgb);
  // round 9 (lane HOUSE): drain and melt, the picture softens toward a much blurrier copy of itself, never all the way
  if (uSoften > 0.001) sharp = mix(sharp, toLinear(texture2D(uVid, uv, ${DRAIN.bias.toFixed(2)}).rgb), uSoften);
  vec3 soft = toLinear(texture2D(uVid, uv, 3.2).rgb);
  vec3 pic = mix(sharp, soft, 0.1) + soft * 0.08 * uGlow;
  vec3 fog = mix(uFogA, uFogB, clamp(0.5 + n1, 0.0, 1.0));
  pic = mix(pic, fog, ${EDGE.tint.toFixed(3)} * ks);
  pic *= 0.8 + 0.2 * uGlow;
  float a = clamp(core * guard * uOpacity, 0.0, 1.0);
  // the spill: the picture's colours from its smallest copies, a light with no shape of its own
  vec3 halo = toLinear(texture2D(uVid, clamp(q * 0.36 + 0.5 + 0.05 * vec2(n1, n2), 0.03, 0.97), 6.5).rgb);
  float ha = exp(-pr * pr * 2.2) * guard * (0.6 + 0.5 * clamp(0.5 + n1, 0.0, 1.0));
  vec3 col = pic * a + halo * ha * uSpill * uOpacity * (1.0 - a);
  gl_FragColor = vec4(col, a);
  #include <colorspace_fragment>
}`;

// the steam round the picture: each puff's place is an angle round the picture, a share of its half spans and a
// depth in front of it; it wears the picture's colour beside it
const PUFF_VERT = /* glsl */`
attribute vec4 home;     // angle round the picture, share of the half spans, depth in front (m), seed
attribute vec2 info;     // size (m), rank 0..1
uniform sampler2D uVid;
uniform float uEl, uHalfAz, uHalfEl, uR, uClock, uAmount, uSwell, uBass, uHasVid;
varying vec2 vSheet;
varying float vSeed, vAlpha;
varying vec3 vTint;
${NOISE}
void main() {
  vSeed = home.w;
  float th = home.x + uClock * 0.014 * (fract(home.w) > 0.5 ? 1.0 : -1.0);
  float k = (home.y + 0.07 * sin(uClock * 0.06 + home.w)) * (1.0 + 0.6 * uSwell);
  vec2 e = vec2(cos(th), sin(th)) * k;                    // on the picture's own normalised frame
  float az = -e.x * uHalfAz, el = uEl + e.y * uHalfEl;
  float c = cos(el);
  float r = uR - home.z - 0.1 * sin(uClock * 0.05 + home.w * 1.7);
  vec3 p = vec3(-sin(az) * c, sin(el), -cos(az) * c) * r;
  // the low ranks come first as the amount rises (the creep), like the dome's own steam
  float w = clamp((uAmount * 1.2 - info.y) / 0.2, 0.0, 1.0);
  w = w * w * (3.0 - 2.0 * w);
  float a = ${PUFFS.alpha.toFixed(3)} * w * min(1.3, uAmount);
  if (a < 0.003) { gl_Position = vec4(0.0, 0.0, 2.0, 1.0); vSheet = vec2(0.0); vAlpha = 0.0; vTint = vec3(0.0); return; }
  vec2 puv = clamp(e * 0.5 * 0.86 + 0.5, 0.04, 0.96);
  vTint = uHasVid > 0.5 ? toLinear(texture2DLodEXT_or(uVid, puv)) : vec3(0.0);
  float size = info.x * (1.0 + 0.12 * sin(uClock * 0.07 + home.w * 3.1)) * (1.0 + 0.28 * uBass);
  vec4 eye = modelViewMatrix * vec4(p, 1.0);
  vAlpha = a * smoothstep(0.6, 1.8, -eye.z);
  vSheet = uv * 2.0 - 1.0;
  eye.xy += position.xy * size;
  gl_Position = projectionMatrix * eye;
}`.replace('texture2DLodEXT_or(uVid, puv)', 'textureLod(uVid, puv, 5.5).rgb');

const PUFF_FRAG = /* glsl */`
uniform float uClock, uTintShare;
uniform vec3 uFogA, uFogB;
varying vec2 vSheet;
varying float vSeed, vAlpha;
varying vec3 vTint;
${NOISE}
void main() {
  float r2 = dot(vSheet, vSheet);
  if (r2 > 1.0 || vAlpha < 0.002) discard;
  float t = uClock;
  float ang = vSeed * 2.4 + t * 0.012 * (fract(vSeed) > 0.5 ? 1.0 : -1.0);
  vec2 q = mat2(cos(ang), -sin(ang), sin(ang), cos(ang)) * vSheet * 1.7 + vec2(vSeed * 3.1, vSeed * 1.3);
  float bank = vnoise(q * 0.8 + vec2(t * 0.036, -t * 0.022));
  float bend = (bank - 0.5) * 1.2;
  float mid = vnoise(vec2(q.x * 0.788 - q.y * 0.616 + bend, q.y * 0.788 + q.x * 0.616 - bend * 0.6) * 1.9 + vec2(-t * 0.11, t * 0.06));
  float cloud = 0.6 + 0.3 * bank + 0.42 * mid;
  float fall = exp(-r2 * 2.6) * (1.0 - smoothstep(0.55, 1.0, r2));
  cloud += (mid - 0.5) * 0.9 * (1.0 - fall);
  float a = vAlpha * fall * max(0.0, cloud);
  vec3 steam = mix(uFogA, uFogB, clamp((cloud - 0.75) * 0.9 + vSheet.y * 0.1, 0.0, 0.6));
  vec3 col = mix(steam, vTint * 0.9 + steam * 0.15, uTintShare);
  gl_FragColor = vec4(col, a);
  #include <colorspace_fragment>
}`;

/** Where the puffs stand (pure, seeded): Float32Arrays home (angle, share, depth, seed) and info (size, rank). */
export function puffHomes(count = PUFFS.count, seed = 0xc07) {
  let a = seed >>> 0;
  const rnd = () => { a = (a + 0x6d2b79f5) >>> 0; let t = a; t = Math.imul(t ^ (t >>> 15), t | 1); t ^= t + Math.imul(t ^ (t >>> 7), t | 61); return ((t ^ (t >>> 14)) >>> 0) / 4294967296; };
  const home = new Float32Array(count * 4), info = new Float32Array(count * 2);
  const lerp = ([lo, hi], u) => lo + (hi - lo) * u;
  for (let i = 0; i < count; i++) {
    const u = i / count;
    // unevenly round the picture, in a few banks, never an even ring
    home[i * 4] = u * 2 * Math.PI + 0.5 * Math.sin(3 * u * 2 * Math.PI + 1.3) + rnd() * 0.6;
    home[i * 4 + 1] = lerp(PUFFS.k, Math.pow(rnd(), 0.8));
    home[i * 4 + 2] = lerp(PUFFS.depth, rnd());
    home[i * 4 + 3] = rnd() * 100;
    info[i * 2] = lerp(PUFFS.size, rnd());
    info[i * 2 + 1] = ((i * 37) % count) / count;
  }
  return { home, info };
}

/**
 * createHeart({ THREE, parent, tone, screen, glow }) -> { setVideo(video | null), setScreen(choice), setGlow(choice),
 *   frame(dt, drive, fade), stats(), dispose(), meshes }
 * parent: the field group. tone: the shell's tone objects (steam, steamPale: THREE.Color, shared by reference).
 */
export function createHeart({ THREE, parent, tone = null, screen = SCREEN_DEFAULT, glow = GLOW_DEFAULT }) {
  const blank = new THREE.DataTexture(new Uint8Array([0, 0, 0, 255]), 1, 1);
  blank.needsUpdate = true;
  const fogA = tone && tone.steam && tone.steam.isColor ? tone.steam : new THREE.Color('#ff5fa8');
  const fogB = tone && tone.steamPale && tone.steamPale.isColor ? tone.steamPale : new THREE.Color('#ffc4de');
  let choice = SCREEN_CHOICES.includes(screen) ? screen : SCREEN_DEFAULT;
  let glowChoice = GLOW_CHOICES.includes(glow) ? glow : GLOW_DEFAULT;
  let spans = pictureSpans(16 / 9, choice === 'off' ? SCREEN_DEFAULT : choice);
  let fit = null, fitK = '';      // lane DOME: the player's Session screen fit (screenFit.js), null in Play
  let tex = null, video = null, opacity = 0, clock = 0, frames = 0;
  // pass 23 (lane PERF, the house's governor): the mip levels (the blur) rebuilt on every mipEvery-th video upload, 1 = all
  let mipEvery = 1, ups = 0;
  const onUp = (t) => { ups++; t.generateMipmaps = mipEvery <= 1 || ups % mipEvery === 0; };

  const U = {
    uVid: { value: blank }, uTime: { value: 0 }, uOpacity: { value: 0 }, uGlow: { value: 0.6 }, uSpill: { value: GLOWS[glowChoice] },
    uSwell: { value: 0 }, uSeed: { value: 3.7 }, uFogA: { value: fogA }, uFogB: { value: fogB }, uSoften: { value: 0 }, uMelt: { value: 0 },
    uEl: { value: spans.el }, uHalfAz: { value: spans.halfAz }, uHalfEl: { value: spans.halfEl }, uR: { value: spans.r }, uScale: { value: GROW },
  };
  const picMat = new THREE.ShaderMaterial({ uniforms: U, vertexShader: PIC_VERT, fragmentShader: PIC_FRAG, transparent: true,
    depthWrite: false, depthTest: true, side: THREE.DoubleSide, blending: THREE.CustomBlending,
    blendSrc: THREE.OneFactor, blendDst: THREE.OneMinusSrcAlphaFactor });     // premultiplied: the spill adds, the picture covers
  picMat.toneMapped = false;
  const picGeo = new THREE.PlaneGeometry(1, 1, 28, 20);
  const pic = new THREE.Mesh(picGeo, picMat);
  pic.name = 'cut-heart';
  pic.frustumCulled = false;       // placed in the shader
  pic.renderOrder = -43;           // after the tiles (to -46), the dome's near steam (-45) and this lane's lights (-44)
  pic.visible = false;
  parent.add(pic);

  const homes = puffHomes();
  const quad = new THREE.PlaneGeometry(1, 1);
  const puffGeo = new THREE.InstancedBufferGeometry().copy(quad);
  quad.dispose();
  puffGeo.setAttribute('home', new THREE.InstancedBufferAttribute(homes.home, 4));
  puffGeo.setAttribute('info', new THREE.InstancedBufferAttribute(homes.info, 2));
  puffGeo.instanceCount = PUFFS.count;
  const PU = {
    uVid: U.uVid, uEl: U.uEl, uHalfAz: U.uHalfAz, uHalfEl: U.uHalfEl, uR: U.uR, uClock: { value: 0 }, uAmount: { value: 0 },
    uSwell: U.uSwell, uBass: { value: 0 }, uHasVid: { value: 0 }, uTintShare: { value: 0.55 }, uFogA: U.uFogA, uFogB: U.uFogB,
  };
  const puffMat = new THREE.ShaderMaterial({ uniforms: PU, vertexShader: PUFF_VERT, fragmentShader: PUFF_FRAG, transparent: true,
    depthWrite: false, depthTest: true, side: THREE.FrontSide });
  puffMat.toneMapped = false;
  const puffs = new THREE.Mesh(puffGeo, puffMat);
  puffs.name = 'cut-heart-steam';
  puffs.frustumCulled = false;
  puffs.renderOrder = -42;         // over the picture, under everything of the game
  puffs.visible = false;
  parent.add(puffs);

  function applySpans() {
    const aspect = video && video.videoWidth > 0 ? video.videoWidth / Math.max(1, video.videoHeight) : 16 / 9;
    spans = pictureSpans(aspect, choice === 'off' ? SCREEN_DEFAULT : choice);
    if (fit) spans = fitSpans(spans, fit);
    U.uEl.value = spans.el; U.uHalfAz.value = spans.halfAz; U.uHalfEl.value = spans.halfEl; U.uR.value = spans.r;
  }

  function dropTexture() {
    if (tex) { tex.dispose(); tex = null; }
    U.uVid.value = blank; PU.uHasVid.value = 0;
  }

  return {
    meshes: [pic, puffs],
    get spans() { return spans; },
    /** The picture as a texture (the blank one with no track) and whether it holds a frame, for the lights' spill. */
    get texture() { return U.uVid.value; },
    get live() { return !!tex && frames > 0; },
    /** The playing video element of the track (CORS-clean), or null. Its own mip levels are the blur. */
    setVideo(v) {
      if (v === video) return;
      dropTexture();
      video = v || null;
      if (!video) return;
      tex = new THREE.VideoTexture(video);
      tex.colorSpace = THREE.NoColorSpace;          // read raw and made linear in the shader, as the tiles do
      tex.generateMipmaps = true;
      tex.minFilter = THREE.LinearMipmapLinearFilter;
      tex.magFilter = THREE.LinearFilter;
      tex.wrapS = tex.wrapT = THREE.ClampToEdgeWrapping;
      tex.onUpdate = onUp;   // pass 23 (lane PERF): the governor's mip pacing (setMipEvery)
      U.uVid.value = tex; PU.uHasVid.value = 1;
      applySpans();
    },
    setScreen(v) { choice = SCREEN_CHOICES.includes(v) ? v : SCREEN_DEFAULT; applySpans(); },
    /** Pass 23 (lane PERF): rebuild the video's mip levels on every n-th upload (1 = every one, today's). */
    setMipEvery(n) { const k = Math.max(1, Math.min(4, Math.floor(Number(n) || 1))); if (k !== mipEvery) { mipEvery = k; if (tex && k === 1) tex.generateMipmaps = true; } },
    get mipEvery() { return mipEvery; },
    /** Lane DOME: the player's screen fit (screenFit.js: distance, size, tilt), or null for the standard screen.
     *  Cheap to call every frame: the spans are worked out again only when the fit changes. */
    setFit(f) {
      const k = f && !isStandard(f) ? fitKey(f) : '';
      if (k === fitK) return;
      fitK = k; fit = k ? f : null;
      applySpans();
    },
    get fit() { return fitK || 'standard'; },
    /** Round 9 (lane HOUSE): the drain's soften (0..1, already held under the cap) and the melt's warp (0..1). */
    setCue(soften, melt) { U.uSoften.value = Math.max(0, Math.min(1, Number(soften) || 0)); U.uMelt.value = Math.max(0, Math.min(1, Number(melt) || 0)); },
    get cue() { return { soften: U.uSoften.value, melt: U.uMelt.value }; },
    setGlow(v) { glowChoice = GLOW_CHOICES.includes(v) ? v : GLOW_DEFAULT; },
    /** drive: react.js's; fade 0..1 (the picture shows only while a track has a frame to show). */
    frame(dt, drive, fade = 1) {
      const step = Math.max(0, Math.min(0.1, dt || 0));
      const k = drive.k == null ? 1 : drive.k;
      clock += step * k;
      const has = !!(video && tex && video.readyState >= 2 && video.videoWidth > 0);
      if (has && frames === 0) applySpans();
      if (has) frames++;
      const want = has && choice !== 'off' ? fade : 0;
      opacity += (want - opacity) * (1 - Math.exp(-step / 0.8));      // it comes out of the fog, never switches on
      if (opacity < 0.003 && want === 0) opacity = 0;
      const show = opacity > 0;
      pic.visible = show; puffs.visible = show;
      if (!show) return;
      U.uTime.value = clock % 4096;
      U.uOpacity.value = opacity;
      U.uGlow.value = drive.glow;
      U.uSwell.value = drive.swell * BREATH;
      const spillWant = GLOWS[glowChoice] * drive.amb;
      U.uSpill.value += (spillWant - U.uSpill.value) * (1 - Math.exp(-step / 0.3));
      PU.uClock.value = clock % 4096;
      PU.uAmount.value = opacity * Math.min(1.3, 0.25 + 0.75 * drive.fog) * drive.puffs;
      PU.uBass.value = Math.max(0, drive.fog - 0.8);
    },
    stats() {
      return { screen: choice, fit: fitK || 'standard', glow: glowChoice, opacity: Math.round(opacity * 100) / 100, frames, shown: pic.visible,
        spansDeg: { w: Math.round((2 * spans.halfAz) / DEG), h: Math.round((2 * spans.halfEl) / DEG) }, r: spans.r,
        video: video ? { w: video.videoWidth, h: video.videoHeight } : null, puffs: PUFFS.count };
    },
    dispose() {
      dropTexture();
      parent.remove(pic); parent.remove(puffs);
      picGeo.dispose(); picMat.dispose(); puffGeo.dispose(); puffMat.dispose(); blank.dispose();
    },
  };
}
