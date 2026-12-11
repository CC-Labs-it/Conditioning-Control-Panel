/* render/materials/road.js - the glass ribbon. uv: u = lateral metres, v = s metres (CONTRACT.md MeshData).
 *
 * Polish 3 (SPECTRUM lane): the pattern runs ALONG the road and streams toward the player. Colour is the
 * full-spectrum ramp (pal.ramp, render/spectrum.js); the pattern coordinate is a = v + pal.flow, and
 * pal.flow grows with kart speed, so the floor rushes past faster the faster you go. Each section runs
 * its own pattern list (spectrum.js SECTION_PATTERNS: streaming lanes, flowing chevrons, a warped
 * checker, scrolling spiral rings, a kaleidoscope weave); one zone morphs into the next with a V sweep
 * (the edges lead: an arrow pointing up the road) read from a per-metre table (spectrum.js patternBytes). Every along-the-road period is
 * fitted to the lap (fitPeriod) so nothing jumps at the line or when the flow wraps.
 * Readability: a steady centre line and a steady bright edge lane frame every pattern; lines that cross
 * the road fade in from nearCalmM so nothing big strobes right under the kart; the road reads the
 * road-levelled ramp (pal.rampRoad: every hue inside a narrow luminance band, spectrum.js roadLevel), so
 * a chevron, checker or weave block streaming past at any speed is a hue change, never a flash. Gentle: contrast (0.5) flattens toward the palette and
 * pal.motion halves the flow and hue clock.
 *
 * Kept from polish 2, scaled by `sheen` so Gentle halves them: the glass sheen (road-glass-normal), a
 * Schlick sky reflection (now spectrum tinted), glitter glints, the edge rim and a static depth layer
 * under the surface (road-bands-mask turned to run along the road when the art is in).
 */
import { MeshBasicNodeMaterial, DoubleSide, DataTexture, RGBAFormat, UnsignedByteType, LinearFilter, NearestFilter, RepeatWrapping, ClampToEdgeWrapping } from 'three/webgpu';
import { Fn, If, uniform, uv, sin, fract, mix, smoothstep, float, vec2, vec3, vec4, texture, normalWorld, positionWorld, cameraPosition,
  normalize, dot, pow, abs, clamp, max, min, reflect, floor, hash, length, atan, step, exp, select, fwidth, attribute } from 'three/tsl';
import { LOOK } from '../look.js';
import { SPECTRUM_LOOK, patternZones, patternBytes, fitPeriod, trackTableWidth, trackTableMax } from '../spectrum.js';
import { ROAD_AA } from '../roadAaMath.js';
import { createMusicTiles } from './musicTiles.js';
import { ROAD_HALF_WIDTH_RANGE, encodeRoadHalfWidth } from '../musicTilesMath.js';
import { createMusicBands } from './musicBands.js';
import { createWaterSurface, waterAttributes } from './water.js';
import { machineSurface, coolantCaustics } from '../mainframeMaterials.js';
import { mainframeFloor } from '../mainframeFloor.js';
import { createBoudoirRoadSurface } from '../boudoirMaterials.js';
import { createBoudoirWaterPalette } from '../boudoirWater.js';
import { createAudioReactiveUniforms, reactiveRoadLight, reactiveTint, mainframeTileLight } from '../audioReactive.js';
import { thresholdGlassFinish } from '../thresholdFinish.js';
import { reliefNormal, reliefFootprint } from '../surfaceRelief.js';
import { boudoirMusicFloor } from './boudoirMusicFloor.js';

/** Road polish numbers; LOOK.roadPolish overrides any key. */
export const ROAD_POLISH = Object.freeze({
  depthTile: 2.2, depthGain: 0.14, depthLaneM: 4,
  reflGain: 0.35, reflF0: 0.04, reflBump: 0.12,
  glintCellM: 0.38, glintDensity: 0.07, glintSizeM: 0.03, glintTwinkle: 4, glintPow: 6, glintGain: 0.45,
  glintNearM: [3, 7], glintFarM: [22, 34],
  rimInM: 1.4, rimGain: 0.3, halfWidthM: 7,
});

const TAU = Math.PI * 2;

// widen-and-melt (render/roadAaMath.js has the same shapes as numbers, tested): px is always fwidth of the
// coordinate a shape is drawn in, so every hard step and thin line is about a pixel soft and melts to its
// average once its cells pass a pixel. Near the kart (px tiny) each shape is what it was.
const AA = ROAD_AA;
const meltN = (px) => smoothstep(AA.meltFrom, AA.meltTo, px);
/** Line coverage: d distance from the centre, w the half width, px fwidth of d, cell the repeat period (0: none). */
function aaLineN(d, w, px, cell = 0) {
  const wN = float(w), wE = max(max(wN, px.mul(AA.lineMul)), 1e-6);
  const cov = float(1).sub(smoothstep(float(0), wE, d)).mul(wN.div(wE));
  return cell > 0 ? mix(cov, Math.min(1, w / cell), meltN(px.div(cell))) : cov;
}
/** floor(x) with each step blended over about a pixel; m melts it to the ramp x - 0.5. */
function aaFloorN(x, px, m) {
  const n = floor(x.add(0.5)), h = clamp(px.mul(AA.stepMul), 1e-4, 0.5);
  return mix(n.sub(1).add(smoothstep(h.negate(), h, x.sub(n))), x.sub(0.5), m);
}
/** floor(x) mod 2 blended the same way (0.5 once melted). */
function aaParityN(x, px) {
  const m = meltN(px);
  return aaFloorN(x, px, m).sub(aaFloorN(x.mul(0.5), px.mul(0.5), m).mul(2));
}
const xorN = (p, q) => p.add(q).sub(p.mul(q).mul(2));
const cellD = (f) => min(f, float(1).sub(f));

/** Music road shader numbers (the per-frame amounts come from render/musicRoadMath.js). */
export const MUSIC_ROAD = Object.freeze({
  nearM: [4, 14], vibLambdaM: 7, vibHz: 2.2,
  edgeMps: 30, melodyLambdaM: 9, melodyHz: 1.5,
  shardM: 2.8, crackW: [0.02, 0.1], shardHue: 0.45,
  rippleMps: 16, rippleW: 0.7, waveW: 6, waveLight: 0.35,
  calmFlatten: 0.55, calmLines: 0.6, calmSheen: 0.6, bigContrast: 0.12, bigLines: 0.4, bassGlow: 0.5,
});

/** The road edge (owner, pass 2: "make the edges of the track clearer"): a crisp line on the true edge,
 * a dark gutter inside it, the lane colour held on the outer laneHoldM whatever the music does. */
export const ROAD_EDGE = Object.freeze({
  lineM: 0.28, aaPx: 1.5, aaCapMul: 4, lineTint: 0.18, lineGain: 1.15,
  gutterSoftM: 0.06, gutterM: 0.55, gutterDark: 0.5, gutterAlpha: 0.15,
  laneHoldM: [0.35, 0.55],
});

/** The music road's uniforms, every one at rest (no song = the road as it always was). */
function musicUniforms() {
  return { t: uniform(0), kartS: uniform(0), vib: uniform(0), melody: uniform(0), bassW: uniform(0),
    ripAge: uniform(9), ripAmp: uniform(0), waveD: uniform(0), waveAmp: uniform(0), shatter: uniform(0), flash: uniform(0),
    echoL: uniform(0), echoR: uniform(0), calm: uniform(0), big: uniform(0), eFps: uniform(25), eW: uniform(1),
    tileBeat: uniform(0), tileBar: uniform(0), tileOn: uniform(0), tileGentle: uniform(0) };
}

// one silent texel until a song arrives
const ENERGY_REST = (() => {
  const t = new DataTexture(new Uint8Array(4), 1, 1, RGBAFormat, UnsignedByteType);
  t.magFilter = t.minFilter = LinearFilter; t.needsUpdate = true;
  return t;
})();

/** A song's energy curves as one RGBA row (R mix, G drums, B bass, A vocals), at most the GPU's table limit. eFps and eW follow its width. */
export function energyTexture(song) {
  const e = song.energy, n = Math.max(e.mix.length, e.vocals.length, 1), w = Math.min(n, trackTableMax()), data = new Uint8Array(w * 4);
  const at = (a, i) => (a.length ? a[Math.min(a.length - 1, Math.floor(i * n / w))] : 0);
  for (let i = 0; i < w; i++) { data[i * 4] = at(e.mix, i); data[i * 4 + 1] = at(e.drums, i); data[i * 4 + 2] = at(e.bass, i); data[i * 4 + 3] = at(e.vocals, i); }
  const t = new DataTexture(data, w, 1, RGBAFormat, UnsignedByteType);
  t.wrapS = t.wrapT = ClampToEdgeWrapping; t.magFilter = t.minFilter = LinearFilter; t.generateMipmaps = false; t.needsUpdate = true;
  return { texture: t, width: w, fps: e.fps * w / n };
}

/** Half road width per metre of s, sharing one range with the shader decoder. */
function widthTexture(track) {
  const n = trackTableWidth(track.lengthM), data = new Uint8Array(n * 4);
  const f = { p: [0, 0, 0], t: [0, 0, 0], n: [0, 0, 0], b: [0, 0, 0] };
  for (let i = 0; i < n; i++) {
    const fr = track.frameAt((i + 0.5) * track.lengthM / n, f);
    data[i * 4] = encodeRoadHalfWidth(fr.w / 2); data[i * 4 + 3] = 255;
  }
  const t = new DataTexture(data, n, 1, RGBAFormat, UnsignedByteType);
  t.wrapS = RepeatWrapping; t.wrapT = ClampToEdgeWrapping; t.magFilter = t.minFilter = LinearFilter; t.needsUpdate = true;
  return t;
}

/** The per-metre pattern table (spectrum.js patternBytes), nearest sampled. */
function patternTexture(track, S) {
  const n = trackTableWidth(track.lengthM);
  const t = new DataTexture(patternBytes(patternZones(track.sections), track.lengthM, S.morphM), n, 1, RGBAFormat, UnsignedByteType);
  t.wrapS = RepeatWrapping; t.wrapT = ClampToEdgeWrapping; t.magFilter = t.minFilter = NearestFilter; t.generateMipmaps = false; t.needsUpdate = true;
  return t;
}

/**
 * Evaluate pattern index (0..4) at lateral u, stream coordinate a (both metres). Returns { x, l }:
 * x a ramp coordinate (wraps), l a line / glow share 0..1. calm fades lines that cross the road.
 */
const edgeLine = (f, w, px) => aaLineN(cellD(f), w, px, 1);
function patternDerivs(u, a, per, S, spin) {
  const au = abs(u);
  const lu = u.div(S.laneW).toVar(), luPx = fwidth(lu).toVar();
  const pa = a.div(per.packet).toVar(), paPx = fwidth(pa).toVar();
  const cv = a.add(au.mul(S.chevronSlope)).div(per.chevron).toVar(), cvPx = fwidth(cv).toVar();
  const uw = u.add(sin(a.mul(TAU / per.warpA).add(u.mul(0.3))).mul(0.9));
  const aw = a.add(sin(u.mul(0.55).add(a.mul(TAU / per.warpB))).mul(1.4));
  const cx = uw.div(S.checkerM).toVar(), cy = aw.div(per.checker).toVar();
  const cxPx = fwidth(cx).toVar(), cyPx = fwidth(cy).toVar();
  const cc = fract(a.div(per.ring)).toVar(), cvr = cc.sub(0.5).mul(per.ring);
  const r = length(vec2(u, cvr)).toVar(), ang = atan(u, cvr).toVar();
  const sp = r.div(S.ringW).sub(ang.mul(S.ringArms / TAU)).add(spin).toVar(), spPx = fwidth(sp).toVar();
  const q1 = au.add(a).div(per.weave).toVar(), q2 = a.sub(au).div(per.weave).toVar();
  const qPx = max(fwidth(q1), fwidth(q2)).toVar();
  return { lu, luPx, pa, paPx, cv, cvPx, cx, cy, cxPx, cyPx, cc, r, ang, sp, spPx, q1, q2, qPx };
}
function patternAt(index, u, a, per, S, calm, spin, d = null) {
  const au = abs(u);
  if (index === 0) {
    // 0 streaming lanes: hue flows down each lane; steady lane lines; light packets run toward you
    const lu = d ? d.lu : u.div(S.laneW), k = floor(lu), e = fract(lu), luPx = d ? d.luPx : fwidth(lu);
    const line0 = aaLineN(cellD(e).mul(S.laneW), S.laneLineW, luPx.mul(S.laneW), S.laneW);
    const pa = d ? d.pa : a.div(per.packet), pf = fract(pa.add(hash(k.add(11.3)))), pk = float(1).sub(pf);
    const paPx = d ? d.paPx : fwidth(pa);
    const head = smoothstep(0, max(paPx.mul(AA.lineMul * 1.5), 1e-4), pf);
    const packet = pow(smoothstep(1 - S.packetLen, 1, pk), 2).mul(head).mul(float(1).sub(smoothstep(0.18, 0.42, abs(e.sub(0.5)))))
      .mul(step(1 - S.packetShare, hash(k.add(3.7))));
    return { x: aaFloorN(lu, luPx, meltN(luPx)).mul(S.laneHueStep).add(a.div(per.ramp)), l: max(line0.mul(0.8), packet.mul(S.packetGain / S.lineGain)) };
  }
  if (index === 1) {
    // 1 chevrons pointing up the road
    const cv = d ? d.cv : a.add(au.mul(S.chevronSlope)).div(per.chevron), cf = fract(cv), cm = cf.mul(per.chevron);
    const cvPx = d ? d.cvPx : fwidth(cv), cvMelt = meltN(cvPx), cvF = aaFloorN(cv, cvPx, cvMelt);
    const ahead = float(1).sub(smoothstep(0, max(cvPx.mul(AA.lineMul), 1e-4), float(1).sub(cf)));
    const chev = max(max(float(1).sub(smoothstep(0, S.chevronEdgeM, cm)), float(1).sub(smoothstep(0, per.chevron * 0.5, cm)).mul(0.3)), ahead);
    return { x: cvF.add(smoothstep(0, 1, clamp(cv.sub(cvF), 0, 1)).mul(0.4)).mul(S.chevronHueSteps * per.chevron / per.ramp).add(au.mul(0.01)),
      l: mix(chev, Math.min(1, (S.chevronEdgeM * 0.5 + per.chevron * 0.075) / per.chevron), cvMelt).mul(calm) };
  }
  if (index === 2) {
    // 2 warped checker: two hue families half a ramp apart, swapping cell by cell
    let cx, cy, cxPx, cyPx;
    if (d) { ({ cx, cy, cxPx, cyPx } = d); }
    else {
      const uw = u.add(sin(a.mul(TAU / per.warpA).add(u.mul(0.3))).mul(0.9));
      const aw = a.add(sin(u.mul(0.55).add(a.mul(TAU / per.warpB))).mul(1.4));
      cx = uw.div(S.checkerM); cy = aw.div(per.checker); cxPx = fwidth(cx); cyPx = fwidth(cy);
    }
    const par = xorN(aaParityN(cx, cxPx), aaParityN(cy, cyPx));
    return { x: par.mul(0.5).add(aaFloorN(cy, cyPx, meltN(cyPx)).mul(per.checker / per.ramp)),
      l: max(edgeLine(fract(cx), 0.03, cxPx), edgeLine(fract(cy), 0.03, cyPx).mul(calm)) };
  }
  if (index === 3) {
    // 3 spiral rings: a two-armed spiral every ring cell, turning inward (clockwise from above)
    let cc, r, ang, sp, spPx;
    if (d) { ({ cc, r, ang, sp, spPx } = d); }
    else {
      cc = fract(a.div(per.ring));
      const cvr = cc.sub(0.5).mul(per.ring);
      r = length(vec2(u, cvr)); ang = atan(u, cvr);
      sp = r.div(S.ringW).sub(ang.mul(S.ringArms / TAU)).add(spin);
      spPx = fwidth(sp);
    }
    const seamFade = float(1).sub(smoothstep(0.3, 0.48, abs(cc.sub(0.5))));
    const swing = sin(r.mul(TAU / S.ringHueM).sub(ang)).mul(S.ringSwing).mul(seamFade);
    return { x: a.div(per.ramp).add(au.mul(0.05)).add(swing), l: edgeLine(fract(sp), 0.09, spPx).mul(smoothstep(0.3, 1, r)).mul(smoothstep(S.ringLineR[0], S.ringLineR[1], r)).mul(seamFade).mul(calm) };
  }
  // 4 kaleidoscope weave: mirrored across the centre, two diagonal strand sets going over and under
  let q1, q2, qPx;
  if (d) { ({ q1, q2, qPx } = d); }
  else {
    q1 = au.add(a).div(per.weave); q2 = a.sub(au).div(per.weave); qPx = max(fwidth(q1), fwidth(q2));
  }
  const over = xorN(aaParityN(q1, qPx), aaParityN(q2, qPx));
  const strand = mix(fract(q2), fract(q1), over);
  return { x: over.mul(0.33).add(a.div(per.ramp)).add(au.mul(0.02)), l: edgeLine(strand, 0.08, qPx).mul(calm) };
}

export function createRoadMaterial(pal, art = null, track = null) {
  const P = { ...ROAD_POLISH, ...(LOOK.roadPolish || {}) };
  const S = { ...SPECTRUM_LOOK, ...(LOOK.roadSpectrum || {}) };
  const u = { phase: uniform(0), contrast: uniform(1), bright: uniform(0), sheen: uniform(1), music: musicUniforms(), energyNode: null,
    water: { t: uniform(0), coverage: uniform(1) }, reactive: createAudioReactiveUniforms() };   // Standalone roads retain their water; a reactive volume owns its own skin.
  const lapM = track && track.lengthM > 0 ? track.lengthM : 0;
  const fit = (b) => (lapM ? fitPeriod(lapM, b) : b);
  const per = { ramp: fit(S.rampM), packet: fit(S.packetM), chevron: fit(S.chevronM), checker: fit(S.checkerM),
    ring: fit(S.ringCellM), weave: fit(S.weaveM), warpA: fit(30), warpB: fit(54), spin: fit(12) };
  if (pal.flow) { if (lapM) pal.flowWrap = lapM; pal.motionSource = u.contrast; }
  const flow = pal.flow || u.phase;
  const p = uv(), uRaw = p.x;
  const castGlass = track?.id === 'threshold' ? thresholdGlassFinish(p) : null;
  const a = p.y.add(flow);
  const toCam = cameraPosition.sub(positionWorld), dist = toCam.length(), V = normalize(toCam);
  const calm = smoothstep(S.nearCalmM[0], S.nearCalmM[1], dist);

  // music road (render/musicRoad.js sets these from the song clock; all at rest = the road as before).
  // Paint only: the lines shake and the edges draw, the surface the kart drives on never moves.
  const M = MUSIC_ROAD, mu = u.music, E = { ...ROAD_EDGE, ...(LOOK.roadEdge || {}) };
  const near = smoothstep(M.nearM[0], M.nearM[1], dist);   // right under the kart the lines move least
  const dAhead = lapM ? fract(p.y.sub(mu.kartS).div(lapM).add(0.5)).sub(0.5).mul(lapM) : p.y.sub(mu.kartS);
  const vib = sin(p.y.mul(TAU / M.vibLambdaM).sub(mu.t.mul(TAU * M.vibHz))).mul(mu.vib).mul(near.mul(0.65).add(0.35));
  const uL = uRaw.add(vib), au = abs(uL);
  // the edge lines draw the melody: a wave whose height is the vocals (and the mix) at the song time
  // that will reach the kart from that far ahead
  const fr = mu.t.add(dAhead.div(M.edgeMps)).mul(mu.eFps);
  const env = texture(ENERGY_REST, vec2(max(fr, 0).add(0.5).div(mu.eW), 0.5));
  u.energyNode = env;   // musicRoad.setSong swaps its .value for the song's energy row
  const melody = sin(dAhead.mul(TAU / M.melodyLambdaM).sub(mu.t.mul(TAU * M.melodyHz))).mul(env.a)
    .add(sin(dAhead.mul(TAU / (M.melodyLambdaM * 0.37))).mul(env.r).mul(0.5)).mul(mu.melody);
  // the trigger shatter: glass shards fixed to the road (a cell grid in road metres), hue shifted apart
  const shatterOut = Fn(() => {
    const res = vec2(0, 0).toVar();
    If(mu.shatter.greaterThan(0.001), () => {
      const cp = vec2(uRaw, p.y).div(M.shardM), ci = floor(cp), cf = fract(cp);
      const F1 = float(9).toVar(), F2 = float(9).toVar(), shardId = float(0).toVar();
      for (let ox = -1; ox <= 1; ox++) for (let oy = -1; oy <= 1; oy++) {
        const cid = ci.add(vec2(ox, oy));
        const h1 = hash(cid.x.add(cid.y.mul(113.1))), h2 = hash(cid.x.mul(17.3).add(cid.y.mul(29.7)).add(5.1));
        const d = length(vec2(ox, oy).add(vec2(h1, h2)).sub(cf));
        If(d.lessThan(F1), () => { F2.assign(F1); F1.assign(d); shardId.assign(h1); }).ElseIf(d.lessThan(F2), () => { F2.assign(d); });
      }
      res.x.assign(float(1).sub(smoothstep(M.crackW[0], M.crackW[1], F2.sub(F1))).mul(mu.shatter).mul(near));
      res.y.assign(shardId.sub(0.5).mul(M.shardHue).mul(mu.shatter));
    });
    return res;
  })();
  const crack = shatterOut.x, shardHue = shatterOut.y;
  const ramp = pal.rampRoad ? (x) => pal.rampRoad(x) : pal.ramp ? (x) => pal.ramp(x) : (x) => mix(pal.col(0), pal.col(1), sin(x.mul(TAU)).mul(0.5).add(0.5));
  const skyRamp = pal.ramp ? (x) => pal.ramp(x) : ramp;

  // which pattern (a before the boundary, b after) and the V sweep between them, uniform/branch gated per active pattern
  const spin = flow.div(per.spin);
  let xa = float(0), xb = float(0), la = float(0), lb = float(0), tB = float(0);
  if (track) {
    const n = Math.max(2, Math.ceil(lapM)), step1 = lapM / n;
    const row = texture(patternTexture(track, S), vec2(p.y.div(lapM), 0.5));
    const ia = floor(row.r.mul(255 / 40).add(0.5)), ib = floor(row.g.mul(255 / 40).add(0.5));
    const centre = floor(p.y.div(step1)).add(0.5).mul(step1);
    const edgeS = centre.add(row.b.mul(255).sub(128).mul(0.5));
    tB = smoothstep(0, 1, clamp(p.y.sub(edgeS).add(au.mul(S.sweepSlope)).div(S.sweepSoftM).mul(0.5).add(0.5), 0, 1));
    const pat = Fn(() => {
      // Precompute fwidth derivatives in uniform control flow before non-uniform pattern branches (WGSL requirement).
      const d = patternDerivs(uL, a, per, S, spin);
      const res = vec4(0, 0, 0, 0).toVar();
      for (let i = 0; i < 5; i++) {
        const wa = clamp(float(1).sub(abs(ia.sub(i))), 0, 1), wb = clamp(float(1).sub(abs(ib.sub(i))), 0, 1);
        If(max(wa, wb).greaterThan(0.001), () => {
          const q = patternAt(i, uL, a, per, S, calm, spin, d);
          res.x.addAssign(q.x.mul(wa)); res.y.addAssign(q.x.mul(wb));
          res.z.addAssign(q.l.mul(wa)); res.w.addAssign(q.l.mul(wb));
        });
      }
      return res;
    })();
    xa = pat.x; xb = pat.y; la = pat.z; lb = pat.w;
  } else {
    const p0 = patternAt(0, uL, a, per, S, calm, spin);
    xa = xb = p0.x; la = lb = p0.l;
  }
  xa = xa.add(shardHue); xb = xb.add(shardHue);

  // edges and centre: a steady bright edge lane and a calm centre line frame the racing line; the music
  // breathes the edge lanes with the bass and moves the edge lines with the melody
  const mainHalf = track ? texture(widthTexture(track), vec2(p.y.div(lapM), 0.5)).r.mul(ROAD_HALF_WIDTH_RANGE) : float(P.halfWidthM);
  const forkHalf = attribute('forkWidth', 'float');
  const half = select(forkHalf.greaterThan(0), forkHalf, mainHalf);
  // A shared fork apron has no exposed border where another deck supports its edge.
  const edgeVisible = clamp(attribute('roadEdge', 'float'), 0, 1);
  const toEdge = half.sub(au).sub(melody);
  const laneM = float(S.edgeLaneM).mul(mu.bassW.add(1));
  // the true edge never moves (no vibration, no melody): the lane's outer stretch stays lane colour there
  const trueEdge = half.sub(abs(uRaw));
  const tiles = createMusicTiles({ track, p, trueEdge, music: mu, view: V, distance: dist });
  const edgeW = max(float(1).sub(smoothstep(laneM.mul(0.6), laneM, toEdge)), float(1).sub(smoothstep(E.laneHoldM[0], E.laneHoldM[1], trueEdge))).mul(edgeVisible);
  // the edge line: a crisp bright line ON the true edge with a dark gutter inside it, the same in every palette
  // and music mode; its width grows to at least a pixel and its light shrinks to match, so far off it never
  // shimmers (fwidth keeps the energy per pixel even)
  // capped: over a crest neighbouring pixels jump from the near road to the far road, fwidth explodes and an
  // uncapped line lit the whole strip white across the screen; past the cap the line fades out instead
  const px = fwidth(trueEdge).mul(E.aaPx), cap = E.lineM * E.aaCapMul;
  const lineW = max(float(E.lineM), min(px, cap));
  const crestFade = clamp(float(cap).div(max(px, 1e-4)), 0, 1).pow(2);
  const edgeLine = float(1).sub(smoothstep(lineW.mul(0.55), lineW, trueEdge)).mul(float(E.lineM).div(lineW).min(1).mul(0.6).add(0.4)).mul(crestFade).mul(edgeVisible);
  const gutter = smoothstep(lineW, lineW.add(E.gutterSoftM), trueEdge).mul(float(1).sub(smoothstep(lineW.add(E.gutterSoftM), lineW.add(E.gutterM), trueEdge))).mul(crestFade).mul(edgeVisible);
  // the centre line widens to a pixel and dims to match (same light per pixel), so far off it never crawls
  const cW = max(float(S.centreLineW), fwidth(au).mul(AA.lineMul * 1.5));
  const centre = float(1).sub(smoothstep(cW.mul(0.5), cW, au)).mul(float(S.centreLineW).div(cW));

  // modes: calm (a break) flattens toward clear glass, big (a drop, a peak) lifts the contrast and lines
  const con = u.contrast.mul(float(1).sub(mu.calm.mul(M.calmFlatten))).mul(mu.big.mul(M.bigContrast).add(1)).min(1.15);
  const patCol = mix(ramp(xa), ramp(xb), tB);
  const edgeCol = ramp(a.div(per.ramp).add(0.5));
  const avg = pal.col(0).mul(0.5).add(pal.col(1).mul(0.3)).add(pal.col(2).mul(0.2));
  const body = mix(avg, mix(patCol, edgeCol.mul(float(1 + S.edgeGain).add(mu.bassW.mul(M.bassGlow))), edgeW), con);
  // events as light in the lines: a kick ring running out to the edges, the drop's pressure wave down the
  // road, the shatter's cracks, an echo's shimmer on the edge of its side
  const ring = exp(au.sub(mu.ripAge.mul(M.rippleMps)).div(M.rippleW).pow(2).negate()).mul(mu.ripAmp);
  const wave = exp(dAhead.sub(mu.waveD).div(M.waveW).pow(2).negate()).mul(mu.waveAmp);
  const beatBands = createMusicBands({ p, halfWidth: half, trueEdge, distance: dist, ahead: dAhead, music: mu, energy: env, tileMask: tiles.mask, wave });
  const echo = mix(mu.echoR, mu.echoL, step(uL, float(0)));
  const shimmer = echo.mul(edgeW).mul(sin(p.y.mul(1.9).sub(mu.t.mul(11))).mul(0.5).add(0.5));
  const music = ring.mul(float(1).sub(edgeW)).add(wave).add(crack).add(shimmer);
  const lineV = mix(la, lb, tB).mul(float(1).sub(edgeW)).mul(con)
    .mul(float(1).sub(mu.calm.mul(M.calmLines))).mul(mu.big.mul(M.bigLines).add(1)).add(music);
  const hot = mix(vec3(1, 0.97, 0.99), body, 0.35);

  const bands = art && art.tex('road-bands-mask'), rough = art && art.tex('road-glass-roughness');
  const [tu, tv] = LOOK.artRoadTileM;
  const haze = rough ? mix(float(1 - LOOK.artHaze), float(1 + LOOK.artHaze), texture(rough, p.div(LOOK.artHazeTileM)).r) : float(1);
  const nrm = art && art.tex('road-glass-normal');
  const finishNormal = castGlass ? reliefNormal(normalWorld, castGlass.height, reliefFootprint(p), { slope: .18 }) : normalWorld;
  let sheen = float(0), nt = vec2(0, 0);
  if (nrm) {
    nt = texture(nrm, p.div(LOOK.artHazeTileM)).xy.mul(2).sub(1);
    const H = normalize(normalize(vec3(...LOOK.sheenDir)).add(V));
    const ndh = clamp(dot(finishNormal, H).add(nt.x.add(nt.y).mul(LOOK.sheenBump * 0.5)), 0, 1);
    const fres = pow(float(1).sub(abs(dot(normalWorld, V))), 4).mul(LOOK.sheenFresnel);
    sheen = pow(ndh, LOOK.sheenPow).mul(LOOK.sheenGain).add(fres).mul(u.sheen);
  }

  // depth: a static, broad lane layer under the surface; the streaming top layer slides over it
  const deepF = bands
    ? fract(texture(bands, vec2(uL.div(tu * P.depthTile).add(0.37), p.y.div(tv * P.depthTile))).r.mul(LOOK.artBandSpan).add(0.33))
    : fract(floor(uL.div(P.depthLaneM)).mul(0.29).add(p.y.div(per.ramp * 2)));
  const deepCol = ramp(deepF).mul(P.depthGain).mul(u.contrast);

  // sky reflection along the bumped reflected ray, spectrum tinted
  const N = normalize(finishNormal.add(vec3(nt.x, 0, nt.y).mul(P.reflBump)));
  const R = reflect(V.negate(), N);
  const skyRef = skyRamp(R.y.mul(0.35).add(R.x.mul(0.2)).add(0.5)).mul(LOOK.skyDim);
  const schlick = float(P.reflF0).add(pow(float(1).sub(abs(dot(normalWorld, V))), 5).mul(1 - P.reflF0));
  const refl = skyRef.mul(schlick).mul(P.reflGain);

  // glitter: one candidate glint per cell, a few lit; each catches over a band of view angles
  const cell = floor(p.div(P.glintCellM));
  const h1 = hash(cell.x.add(cell.y.mul(157.31))), h2 = hash(cell.x.mul(7.13).add(cell.y.mul(311.7)).add(19.1));
  const jit = vec2(h1, h2).sub(0.5).mul(0.5);
  const inCell = fract(p.div(P.glintCellM)).sub(0.5).sub(jit).mul(P.glintCellM);
  // Preserve glitter in the foreground while covering subpixel flecks at steep viewing angles.
  const glintPixel = max(max(fwidth(p.x), fwidth(p.y)), P.glintSizeM);
  const spot = float(1).sub(smoothstep(0, glintPixel, length(inCell)))
    .mul(float(P.glintSizeM).div(glintPixel).pow(2));
  const lit = smoothstep(1 - P.glintDensity, 1, h1);
  const seed = vec3(h2.sub(0.5), h1.mul(0.7), float(0.5).sub(h1));
  const catchA = pow(max(sin(dot(V, seed).mul(P.glintTwinkle * TAU).add(h2.mul(TAU))), 0), P.glintPow);
  const range = smoothstep(P.glintNearM[0], P.glintNearM[1], dist).mul(float(1).sub(smoothstep(P.glintFarM[0], P.glintFarM[1], dist)));
  const glint = spot.mul(lit).mul(catchA).mul(range).mul(P.glintGain).mul(u.sheen);

  const rim = float(1).sub(smoothstep(0, P.rimInM, trueEdge)).mul(P.rimGain).mul(edgeVisible);
  const polish = refl.add(edgeCol.mul(0.6).add(0.4).mul(rim)).mul(u.sheen).mul(mu.calm.mul(M.calmSheen).add(1)).add(vec3(1, 0.97, 0.99).mul(glint));
  // u.bright carries the beat breath; the drop wave and the shatter add their own light (mu.flash is
  // photosafe gated by the caller, 0 when refused or under Gentle)
  let surface = body.mul(S.baseGain).add(hot.mul(lineV.mul(S.lineGain))).add(vec3(1, 0.95, 0.98).mul(centre.mul(S.centreGain).mul(u.contrast)))
    .mul(u.bright.add(1).add(wave.mul(M.waveLight)).add(mu.flash.mul(crack.add(0.25)))).mul(haze).mul(LOOK.roadGain);
  // Mainframe departments own their opaque deck finishes. Shared navigation marks are restrained
  // so the control tiles, grating, cable channels and black service deck retain their own identity.
  if (track?.id === 'mainframe') {
    const plates = mainframeFloor(track, p, machineSurface(p, vec3(0.085, 0.105, 0.12), null, null, { flush: true }), {
      halfWidth: half, wear: art?.detail?.('detail-gold-wear'), roughness: art?.detail?.('detail-porcelain-roughness'),
    });
    const dash = smoothstep(.2,.35,fract(p.y.div(12))).mul(float(1).sub(smoothstep(.65,.8,fract(p.y.div(12)))));
    surface = plates.add(body.mul(0.008)).add(pal.col(0).mul(edgeW.mul(0.035)))
      .add(vec3(0.32, 0.38, 0.35).mul(centre.mul(dash).mul(S.centreGain * 0.45).mul(u.contrast)))
      .mul(u.bright.add(1).add(wave.mul(M.waveLight)).add(mu.flash.mul(crack.add(0.25)))).mul(haze);
  }
  const boudoir = track?.id === 'boudoir' ? createBoudoirRoadSurface({ track, p, trueEdge: mix(float(8), trueEdge, edgeVisible), distance: dist, view: V, normal: normalWorld }) : null;
  if (boudoir) {
    // The finish stays attached to the deck. Music contributes light above the material,
    // while each district keeps its wood, cloth, stone or porcelain identity.
    surface = boudoir.colour.mul(u.bright.mul(.4).add(1).add(wave.mul(M.waveLight)).add(mu.flash.mul(crack.add(.25))))
      .add(vec3(1, .88, .7).mul(music).mul(.16).mul(u.contrast));
  }
  const m = new MeshBasicNodeMaterial({ transparent: true, side: DoubleSide });
  if (track?.id === 'mainframe') m.transparent = false;
  // the edge line sits over everything; the gutter darkens what is inside it, so the line reads against any hue
  // A broad quiet shoulder gives the clear edge a darker neighbour. The music and glitter remain
  // above it; there are no extra stripes or time-driven luminance changes near the kart.
  const shoulder = smoothstep(0.28, 0.6, trueEdge).mul(float(1).sub(smoothstep(1.15, 1.85, trueEdge))).mul(edgeVisible);
  // Solid panes keep their joints and colour when the surrounding ribbon streams or flashes.
  // The steady centre and all separate word/pad markings remain above this restrained surface.
  let tileBody = tiles.colour.mul(tiles.relief).mul(haze).mul(LOOK.roadGain)
    .add(vec3(1, 0.96, 0.98).mul(tiles.glaze).mul(u.sheen))
    .add(vec3(1, 0.95, 0.98).mul(centre.mul(S.centreGain).mul(u.contrast)).mul(LOOK.roadGain));
  if (track?.id === 'mainframe') tileBody = surface.mul(tiles.relief)
    .add(vec3(0.36, 0.72, 0.56).mul(tiles.glaze).mul(u.sheen).mul(0.5));
  if (boudoir) tileBody = surface.mul(tiles.relief).add(boudoir.sheen.mul(tiles.glaze).mul(u.sheen));
  if (castGlass) tileBody = tileBody.mul(castGlass.body);
  // WATER (wave 1): stream and pool vertices (attribute `surface` 3 / 4, `flow` m/s) swap the glass body
  // for the water surface (materials/water.js) BEFORE the tiles and bands, so both keep working on water;
  // the glass sheen and polish thin out over it. The clock u.water.t is the caller's (Gentle halves it).
  const wa = waterAttributes();
  const waterPal = boudoir ? createBoudoirWaterPalette(pal) : pal;
  const waterSky = boudoir ? x => mix(waterPal.col(2), waterPal.col(0), clamp(x, 0, 1)) : skyRamp;
  const water = createWaterSurface({ surface: wa.surface, flow: wa.flow, p, trueEdge, V, N0: normalWorld, pal: waterPal, u: u.water, skyRamp: waterSky, reactive: u.reactive });
  const wet = water.w.mul(u.water.coverage);
  let dryBody = boudoir ? surface : surface.add(track?.id === 'mainframe' ? deepCol.mul(0.15) : deepCol);
  if (castGlass) dryBody = dryBody.mul(castGlass.body);
  const glassBody = mix(mix(dryBody, water.colour, wet), tileBody, tiles.mask).mul(float(1).sub(shoulder.mul(0.17)));
  // Song-beat geometry stays legible on both surfaces. Its constant colour and dark backing do not
  // brighten the full road; the true edge, centre line and separate pad/word meshes remain clear.
  const reactiveLight = reactiveRoadLight({ p, trueEdge, distance: dist, u: u.reactive, tint: reactiveTint(pal, track?.id) });
  let musicBody = beatBands.apply(glassBody).add(reactiveLight.mul(float(1).sub(wet)));
  if (boudoir) musicBody = boudoirMusicFloor({ p, base: glassBody, trueEdge: mix(float(8), trueEdge, edgeVisible),
    distance: dist, wet, reactive: u.reactive, music: mu, lapM });
  if (track?.id === 'mainframe') musicBody = mix(musicBody,mainframeTileLight(p, u.reactive, mu, trueEdge, musicBody),float(1).sub(wet));
  const dry = float(1).sub(wet.mul(0.75));
  const finishSheen = boudoir ? boudoir.sheen.mul(u.sheen) : vec3(1, 0.96, 0.98).mul(sheen).mul(castGlass ? castGlass.glaze : 1);
  const litCol = musicBody.add(finishSheen.mul(dry)).add(polish.mul(dry).mul(boudoir ? .08 : track?.id === 'mainframe' ? 0.3 : 1)).mul(float(1).sub(gutter.mul(E.gutterDark)));
  const lineCol = boudoir ? vec3(.92, .78, .57) : mix(vec3(1, 0.97, 0.99), edgeCol, E.lineTint).mul(E.lineGain);
  m.colorNode = mix(litCol, lineCol, edgeLine);
  const submerged = track?.id === 'mainframe' && track.sections.find(s => s.id === 'submerged');
  if (submerged) {
    const emerge = track.sections.find(s => s.id === 'emerge');
    const inside = smoothstep(submerged.fromS, submerged.fromS + 8, p.y)
      .mul(float(1).sub(smoothstep((emerge?.toS ?? submerged.toS) - 8, emerge?.toS ?? submerged.toS, p.y)))
      .mul(smoothstep(-0.3, 1.8, float(track.reservoir?.waterY ?? 4).sub(positionWorld.y)));
    const tankFloor = m.colorNode.mul(vec3(0.36, 0.8, 1.25))
      .add(vec3(0.09, 0.34, 0.43).mul(coolantCaustics(positionWorld.xz, u.water.t)).mul(u.contrast));
    m.colorNode = mix(m.colorNode, tankFloor, inside);
  }
  const ribbonAlpha = clamp(float(LOOK.roadAlpha).add(lineV.mul(0.25)).add(edgeW.mul(0.2)).add(centre.mul(0.2)).add(sheen.mul(0.5))
    .add(schlick.mul(0.25)).add(rim.mul(0.4)).add(glint.mul(0.5)).add(gutter.mul(E.gutterAlpha)), 0, 1);
  const bodyAlpha = mix(boudoir ? float(1) : ribbonAlpha, water.alpha, wet);
  m.opacityNode = max(mix(bodyAlpha, max(tiles.opacity, schlick.mul(0.08).add(tiles.opacity)), tiles.mask), edgeLine);
  if (track?.id === 'mainframe') m.opacityNode = float(1);
  return { material: m, uniforms: u };
}
