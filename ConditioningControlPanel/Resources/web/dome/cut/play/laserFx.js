/* ============================================================================
 * dome/cut/play/laserFx.js - the Laser's look (pass 22 lane BLADE; pass 23 lane
 * FLAIR). The beam itself rides the aim lines' draw (index.js LINE, uBeam for
 * hand 1); its fragment maths lives here (BEAM_FRAG) so the look has one home:
 *   - the beam: a thin white core in a sheath that changes colour along its
 *     length (the preset's second colour at the hand, its accent at the tip),
 *     runs hot with the swing's speed, cools and beats in its last bar, and is
 *     white gold in a Rush; a spiral wound round it scrolls toward the tip, in
 *     the same shader (no draw of its own);
 *   - the trail (pass 23, in place of the three afterimages): ONE ribbon swept
 *     between the beam's own poses, one column per XR frame, each column left
 *     where the beam was and fading with its age and with the angle swept since.
 *     The afterimages were copies of the beam drawn at fixed delays (90, 180,
 *     270 ms) from the newest pose at least that old: on frames of uneven
 *     length the pose picked is up to a frame older than asked, so a copy stood
 *     still for a frame and then leapt (measured: 0 to 1.67 times the beam's own
 *     step), which is the stutter the owner saw. Nothing here looks a pose up
 *     by time, so there is nothing to wander;
 *   - the fizz where the beam ends (the picture, the wall or the floor, found
 *     by closed form in laser.js beamEnd): a small hot spot and sparks with
 *     size and colour over their life, a little drag and gravity;
 *   - the ring at the right hand, the pilot beam and the motes, as pass 22.
 * The ring, the pilot, the motes and the fizz go on the sprite layer that
 * already draws, so they cost no draw; the trail is the laser's only draw of
 * its own (+1 while a swing leaves one, none at rest), compiled at mount.
 * Motion low drops the trail, the motes, the sparks, the scroll and the beat.
 * ==========================================================================*/

import { BEAM, pilotBreath, beamEnd } from './laser.js';

export const LASER_RING = Object.freeze({
  ticks: 10,            // one per picture card or word (LASER.chargeCuts)
  r: 0.028,             // as the Stillness ring at the other hand (still.js CHARGE.r)
  rFlat: 0.016,
  tickR: 0.0048,
  offA: 0.3,            // an unlit tick
  trackA: 0.3,
  readyA: 0.2,
  forward: 0.025,
  flatM: 0.6,
  flatOff: 0.02,        // the flat page: left of and below the pointer (the Stillness ring is right of it)
});

/** The trail: columns kept (one per frame), rows along the beam, how long a column lives, the widest angle it trails. */
export const TRAIL = Object.freeze({ cols: 20, rows: 3, lifeS: 0.22, maxDeg: 32, minDeg: 0.3, a: 0.85 });
/** The spiral round the beam: turns along it, turns a second toward the tip, its radius across the beam, strength. */
export const SPIRAL = Object.freeze({ turns: 10, perS: 0.9, r: 0.62, a: 1 });
/** The beam's heat: the swing speed that is fully hot (degrees a second), how slowly the heat follows (s). */
export const HEAT = Object.freeze({ fullDegS: 240, easeS: 0.3, mix: 0.6 });
/** The last bar: how far the beam cools toward the ember, how deep its beat dips (never faster than 3 Hz). */
export const ENDING = Object.freeze({ cool: 0.7, dip: 0.3, minBeatS: 0.34 });
/** The fizz where the beam ends. */
export const FIZZ = Object.freeze({
  sparks: 28, perS: 34, life0: 0.22, life1: 0.5, out0: 0.5, out1: 1.5, side: 1.1, along: 0.25, alongMax: 2.5,
  drag: 2.2, g: 1.8, sizeM: 0.017, coreM: 0.028, glowM: 0.1, tailS: 0.03, breathHz: 0.8,
  spotM: 0.075, spotMax: 0.45, spotOut: 0.04, dark: 0.6, spitS: 0.9,   // the hot spot's quad on the surface: half size per metre from the seat (one size to the eye), its cap, lift, its scorch, its spits' turn (rad/s)
  trailDark: 0.5,   // the trail shades the room under its colour by this share of its strength (it reads on a bright picture)
});
const GOLD_DEEP = [255, 190, 84], GOLD_CORE = [255, 246, 222], EMBER = [255, 122, 84];

/** The beam's part of the aim lines' fragment shader: its uniforms. */
export const BEAM_FRAG_PARS = /* glsl */`
uniform vec3 uBeamTip;   // pass 23 (FLAIR): the beam's colour at its tip (uBeamCol is its colour at the hand)
uniform vec3 uBeamCore;  // its core (white, warm gold white in a Rush)
uniform vec4 uBeamFx;    // x the spiral's scroll (turns), y the spiral's strength, z the beat's dip (0..1), w turns along it
`;
/**
 * The beam's part of the aim lines' fragment shader (reads x, along, vA, vB, vS, vX; writes a and col). The spiral's
 * pitch grows with the beam's width (both by 11 from hand to tip), so the winding keeps one shape all the way out.
 */
export const BEAM_FRAG = /* glsl */`
  // pass 23 (FLAIR): a thin core, a sheath whose colour runs from uBeamCol to uBeamTip, a spiral wound round it
  float bCore = exp(-x * x * 7.0), bGlow = exp(-x * x * 1.6) * 0.6;   // pass 22's core and sheath
  float bPh = 6.2831853 * (uBeamFx.w * log(1.0 + 11.0 * vS) * 0.4024 - uBeamFx.x);
  // a barber's pole: a band of the beam's colour wound round the white core (the near face of a helix: the band
  // sits where the angle across the beam, asin(x), meets the phase along it), fading where a turn is a few pixels long
  float bBand = 0.5 + 0.5 * cos(asin(clamp(vX, -1.0, 1.0)) * 2.0 - bPh);
  float bSp = smoothstep(0.55, 0.85, bBand) * uBeamFx.y * smoothstep(0.015, 0.1, vS) * (1.0 - smoothstep(0.6, 1.6, fwidth(bPh)));
  vec3 bCol = mix(uBeamCol, uBeamTip, smoothstep(0.08, 0.85, vS));
  a = mix(a, (bCore + bGlow) * (1.0 - 0.3 * bSp) * along * vA * (1.0 - uBeamFx.z), vB);
  col = mix(col, mix(bCol, uBeamCore, clamp(bCore * 1.25, 0.0, 1.0) * (1.0 - 0.9 * bSp)), vB);
`;
/** The uniforms BEAM_FRAG reads (beside the aim lines' own). */
export function beamUniforms(THREE) {
  return {
    uBeamTip: { value: new THREE.Color(1, 0.41, 0.7) }, uBeamCore: { value: new THREE.Color(1, 0.98, 0.96) },
    uBeamFx: { value: new THREE.Vector4(0, 0, 0, SPIRAL.turns) },
  };
}

const TRAIL_VERT = /* glsl */`
attribute float aS;
attribute float aK;
attribute vec3 aQ;
varying float vS; varying float vK; varying vec3 vQ;
void main() {
  vS = aS; vK = aK; vQ = aQ;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
}`;
const TRAIL_FRAG = /* glsl */`
uniform vec3 uCol;
uniform vec3 uTip;
uniform vec3 uCore;
uniform float uA;
uniform float uT;
varying float vS; varying float vK; varying vec3 vQ;
void main() {
  vec3 c; float a; float dark = 0.0;
  if (vQ.z > 0.5) {
    // the hot spot (the mesh's last quad, lying on the surface): a white heart, the tip's colour round it, slow
    // spits, all inside a scorch that darkens the surface so the light reads on a bright picture too
    float r = length(vQ.xy), an = atan(vQ.y, vQ.x);
    float core = exp(-r * r * 40.0), glow = exp(-r * r * 7.0) * 0.8;
    float spit = pow(abs(sin(an * 3.5 + uT)), 12.0) * exp(-r * 3.5) * (1.0 - smoothstep(0.7, 1.0, r));
    c = mix(uTip, uCore, clamp(core * 1.4, 0.0, 1.0));
    a = clamp(core + glow + spit * 0.8, 0.0, 1.0) * vK;
    dark = ${FIZZ.dark.toFixed(2)} * (1.0 - smoothstep(0.25, 1.0, r)) * vK;
  } else {
    float k = vK * vK * (3.0 - 2.0 * vK);
    float body = smoothstep(0.04, 0.45, vS) * (1.0 - smoothstep(0.94, 1.0, vS));
    float rim = (vS - 0.93) / 0.04; rim = exp(-rim * rim);
    a = clamp((body * 0.55 + rim * 0.9) * k * uA, 0.0, 1.0);
    c = mix(uCol, uTip, smoothstep(0.08, 0.85, vS)) * (0.55 + 0.45 * k);
    dark = a * ${FIZZ.trailDark.toFixed(2)};
  }
  gl_FragColor = vec4(c, 1.0);
  #include <colorspace_fragment>
  gl_FragColor = vec4(gl_FragColor.rgb * a, dark);   // premultiplied: light where dark is 0, shade where it is not
}`;

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : (v === v ? v : 0));
const V3 = () => ({ x: 0, y: 0, z: 0 });

export function createLaserFx({ THREE }) {
  const COLS = TRAIL.cols, ROWS = TRAIL.rows, per = ROWS + 1, n = COLS * per, NV = n + 4;   // + the hot spot's quad
  let mesh = null, geo = null, mat = null, U = null, pos = null, aK = null, aPos = null, aKK = null;
  if (THREE) {
    const aS = new Float32Array(NV), aQ = new Float32Array(NV * 3);
    pos = new Float32Array(NV * 3); aK = new Float32Array(NV);
    const index = [];
    for (let c = 0; c < COLS; c++) {
      for (let r = 0; r <= ROWS; r++) {
        const v = c * per + r;
        aS[v] = r / ROWS;
        if (c < COLS - 1 && r < ROWS) index.push(v, v + per, v + 1, v + 1, v + per, v + per + 1);
      }
    }
    const QX = [-1, 1, 1, -1], QY = [-1, -1, 1, 1];
    for (let q = 0; q < 4; q++) { aQ[(n + q) * 3] = QX[q]; aQ[(n + q) * 3 + 1] = QY[q]; aQ[(n + q) * 3 + 2] = 1; }
    index.push(n, n + 1, n + 2, n, n + 2, n + 3);
    geo = new THREE.BufferGeometry();
    aPos = new THREE.BufferAttribute(pos, 3); aKK = new THREE.BufferAttribute(aK, 1);
    if (THREE.DynamicDrawUsage) { aPos.setUsage(THREE.DynamicDrawUsage); aKK.setUsage(THREE.DynamicDrawUsage); }
    geo.setAttribute('position', aPos);
    geo.setAttribute('aS', new THREE.BufferAttribute(aS, 1));
    geo.setAttribute('aK', aKK);
    geo.setAttribute('aQ', new THREE.BufferAttribute(aQ, 3));
    geo.setIndex(index);
    U = { uCol: { value: new THREE.Color(0.62, 0.36, 1) }, uTip: { value: new THREE.Color(1, 0.41, 0.7) }, uCore: { value: new THREE.Color(1, 0.98, 0.96) },
      uA: { value: 0 }, uT: { value: 0 } };
    // premultiplied: the trail adds light (alpha 0), the hot spot's scorch takes some away (alpha above 0), in one draw
    mat = new THREE.ShaderMaterial({ uniforms: U, vertexShader: TRAIL_VERT, fragmentShader: TRAIL_FRAG, transparent: true,
      depthTest: true, depthWrite: false, side: THREE.DoubleSide, blending: THREE.CustomBlending, blendEquation: THREE.AddEquation,
      blendSrc: THREE.OneFactor, blendDst: THREE.OneMinusSrcAlphaFactor });
    mat.toneMapped = false;
    mesh = new THREE.Mesh(geo, mat);
    mesh.name = 'cut-laser-trail';
    mesh.frustumCulled = false;
    mesh.renderOrder = 9;
    mesh.visible = false;
  }

  // the beam's poses, newest at head: one per frame, each left where the beam was (no allocation in a frame)
  const HN = COLS;
  const hist = [];
  for (let i = 0; i < HN; i++) hist.push({ t: -1e9, b: V3(), e: V3() });
  let head = 0, cols = 0, peakCols = 0, maxDeg = 0, calls = 0, lastT = -1e9;
  const st = { trailFrames: 0, motes: 0, pilots: 0, rings: 0, sparks: 0, fizzFrames: 0 };
  // the beam's end this frame, its drawn tip, its heat, its colours
  const end = { kind: '', s: 0, p: V3(), n: { x: 0, y: 1, z: 0 } };
  const tip = V3(), _o = V3(), _d = V3(), _pd = V3(), endV = V3(), endWas = V3();
  let endOn = false, endHad = false, heat = 0, degS = 0, hadDir = false, phase = 0, dip = 0;
  const beam = { col: [158, 92, 255], tip: [255, 105, 180], core: [255, 250, 244], fx: [0, 0, 0, SPIRAL.turns], kind: '' };
  const ember = [0, 0, 0];

  const ang = (a, b) => {
    const la = Math.hypot(a.x, a.y, a.z) || 1, lb = Math.hypot(b.x, b.y, b.z) || 1;
    const c = (a.x * b.x + a.y * b.y + a.z * b.z) / (la * lb);
    return Math.acos(Math.max(-1, Math.min(1, c))) * 180 / Math.PI;
  };

  /**
   * Each frame the beam shows: its pose (b the hand end, e where the touch rules end it), the frame's step, the
   * picture as the haze bus has it and the beam's grown share. Finds where the beam ends in the room (the drawn tip),
   * its heat from the swing, and keeps the pose for the trail.
   */
  function note(t, b, e, dt = 0, heart = null, grow = 1) {
    _d.x = e.x - b.x; _d.y = e.y - b.y; _d.z = e.z - b.z;
    const len = Math.hypot(_d.x, _d.y, _d.z) || 1;
    _d.x /= len; _d.y /= len; _d.z /= len;
    _o.x = b.x; _o.y = b.y; _o.z = b.z;
    // the end: on a surface when the beam, grown this far, reaches it (the wall lies a little past the touch length)
    beamEnd(_o, _d, heart, end);
    const g = clamp01(grow), reach = len * (1 + 0.27 * g * g);   // drawn up to 7.6 m when grown, with no step on the way
    endOn = !!end.kind && end.s <= reach;
    const s = endOn ? end.s : reach;
    tip.x = b.x + _d.x * s; tip.y = b.y + _d.y * s; tip.z = b.z + _d.z * s;
    // the heat: the swing's speed, eased
    if (hadDir && dt > 1e-4) degS = ang(_d, _pd) / dt; else degS = 0;
    _pd.x = _d.x; _pd.y = _d.y; _pd.z = _d.z; hadDir = true;
    if (dt > 0) heat += (clamp01(degS / HEAT.fullDegS) - heat) * (1 - Math.exp(-dt / HEAT.easeS));
    // where the end moved, for the sparks dragged along a scrape
    if (endOn && endHad && dt > 1e-4) { endV.x = (tip.x - endWas.x) / dt; endV.y = (tip.y - endWas.y) / dt; endV.z = (tip.z - endWas.z) / dt; }
    else { endV.x = 0; endV.y = 0; endV.z = 0; }
    endWas.x = tip.x; endWas.y = tip.y; endWas.z = tip.z; endHad = endOn;
    head = (head + 1) % HN;
    const h = hist[head];
    h.t = t; h.b.x = b.x; h.b.y = b.y; h.b.z = b.z; h.e.x = tip.x; h.e.y = tip.y; h.e.z = tip.z;
    lastT = t;
  }
  let spotK = 0;
  function hideTrail() { if (mesh) mesh.visible = false; if (U) U.uA.value = 0; cols = 0; spotK = 0; }
  /** The hot spot's quad: on the surface at the beam's end, strength k (0 hides it: its four corners meet). */
  const _q1 = V3(), _q2 = V3();
  function spot(k) {
    spotK = endOn && k > 0.02 ? k : 0;
    if (!mesh) return;
    const nn = end.n, R = spotK > 0 ? Math.min(FIZZ.spotMax, FIZZ.spotM * Math.hypot(tip.x, tip.y, tip.z)) : 0;
    const ax = Math.abs(nn.y) < 0.9 ? 0 : 1, ay = 1 - ax;
    _q1.x = ay * nn.z; _q1.y = -ax * nn.z; _q1.z = ax * nn.y - ay * nn.x;
    const L = Math.hypot(_q1.x, _q1.y, _q1.z) || 1; _q1.x /= L; _q1.y /= L; _q1.z /= L;
    _q2.x = nn.y * _q1.z - nn.z * _q1.y; _q2.y = nn.z * _q1.x - nn.x * _q1.z; _q2.z = nn.x * _q1.y - nn.y * _q1.x;
    const cx = tip.x + nn.x * FIZZ.spotOut, cy = tip.y + nn.y * FIZZ.spotOut, cz = tip.z + nn.z * FIZZ.spotOut;
    for (let q = 0; q < 4; q++) {
      const u = (q === 1 || q === 2 ? 1 : -1) * R, w = (q >= 2 ? 1 : -1) * R, v = n + q;
      pos[v * 3] = cx + _q1.x * u + _q2.x * w; pos[v * 3 + 1] = cy + _q1.y * u + _q2.y * w; pos[v * 3 + 2] = cz + _q1.z * u + _q2.z * w;
      aK[v] = spotK;
    }
    aPos.needsUpdate = true; aKK.needsUpdate = true;
  }
  function forget() {
    for (const h of hist) h.t = -1e9;
    hideTrail(); hadDir = false; endHad = false; endOn = false; heat = 0; degS = 0;
    for (const p of sparks) p.live = false;
  }

  const _a = V3(), _b = V3();
  /**
   * The trail this frame, k the beam's strength now (0..1): every kept pose is a column of the ribbon, left where the
   * beam was, fading with its age and with the angle the beam has swept since. The newest column is the beam itself.
   */
  function trail(t, k, low) {
    if (!mesh) return;
    calls++;
    const off = low || !(k > 0.01);   // no trail: every column lies on the beam (no area, nothing to fill)
    let live = 0, swept = 0, src = hist[head];
    for (let j = 0; j < COLS; j++) {
      const h = hist[(head - j + HN) % HN];
      let kk = 0;
      if (!off && live === j && h.t > -1e8) {
        if (j > 0) {
          const g = hist[(head - j + 1 + HN) % HN];
          _a.x = g.e.x - g.b.x; _a.y = g.e.y - g.b.y; _a.z = g.e.z - g.b.z;
          _b.x = h.e.x - h.b.x; _b.y = h.e.y - h.b.y; _b.z = h.e.z - h.b.z;
          swept += ang(_a, _b);
        }
        kk = clamp01(1 - (t - h.t) / TRAIL.lifeS) * clamp01(1 - swept / TRAIL.maxDeg);
        if (j === 0 || kk > 0) { live = j + 1; src = h; }
      }
      const on = live === j + 1;
      for (let r = 0; r <= ROWS; r++) {
        const v = j * per + r, s = r / ROWS;
        pos[v * 3] = src.b.x + (src.e.x - src.b.x) * s; pos[v * 3 + 1] = src.b.y + (src.e.y - src.b.y) * s; pos[v * 3 + 2] = src.b.z + (src.e.z - src.b.z) * s;
        aK[v] = on ? kk : 0;
      }
    }
    if (swept > maxDeg) maxDeg = swept;
    const show = live >= 2 && swept > TRAIL.minDeg;
    mesh.visible = show || spotK > 0;   // the one draw: the trail behind a swing, the hot spot while the beam meets a surface
    U.uA.value = show ? TRAIL.a * k : 0;
    cols = show ? live : 0;
    aPos.needsUpdate = true; aKK.needsUpdate = true;
    if (show) { st.trailFrames++; if (live > peakCols) peakCols = live; }
  }

  // ---- the beam's colours and the fizz at its end --------------------------------------------------------------
  const mix3 = (out, a, b, k) => { out[0] = a[0] + (b[0] - a[0]) * k; out[1] = a[1] + (b[1] - a[1]) * k; out[2] = a[2] + (b[2] - a[2]) * k; return out; };
  let seed = 0x51a5;
  const rnd = () => { seed = (seed * 1664525 + 1013904223) >>> 0; return seed / 4294967296; };
  const sparks = [];
  for (let i = 0; i < FIZZ.sparks; i++) sparks.push({ live: false, x: 0, y: 0, z: 0, vx: 0, vy: 0, vz: 0, age: 0, life: 1, size: 0 });
  let owed = 0, spitT = 0;
  const _sc = [0, 0, 0], _t1 = V3(), _t2 = V3();
  function spawn() {
    let p = null;
    for (let i = 0; i < sparks.length; i++) if (!sparks[i].live) { p = sparks[i]; break; }
    if (!p) return;
    const nn = end.n;
    // two directions along the surface
    const ax = Math.abs(nn.y) < 0.9 ? 0 : 1, ay = Math.abs(nn.y) < 0.9 ? 1 : 0;
    _t1.x = ay * nn.z - 0 * nn.y; _t1.y = 0 * nn.x - ax * nn.z; _t1.z = ax * nn.y - ay * nn.x;
    const L = Math.hypot(_t1.x, _t1.y, _t1.z) || 1; _t1.x /= L; _t1.y /= L; _t1.z /= L;
    _t2.x = nn.y * _t1.z - nn.z * _t1.y; _t2.y = nn.z * _t1.x - nn.x * _t1.z; _t2.z = nn.x * _t1.y - nn.y * _t1.x;
    const out = FIZZ.out0 + (FIZZ.out1 - FIZZ.out0) * rnd(), an = rnd() * Math.PI * 2, sd = FIZZ.side * Math.sqrt(rnd());
    const ca = Math.cos(an) * sd, sa = Math.sin(an) * sd;
    let dx = endV.x * FIZZ.along, dy = endV.y * FIZZ.along, dz = endV.z * FIZZ.along;
    const dl = Math.hypot(dx, dy, dz);
    if (dl > FIZZ.alongMax) { dx *= FIZZ.alongMax / dl; dy *= FIZZ.alongMax / dl; dz *= FIZZ.alongMax / dl; }
    p.live = true; p.age = 0; p.life = FIZZ.life0 + (FIZZ.life1 - FIZZ.life0) * rnd(); p.size = FIZZ.sizeM * (0.6 + 0.8 * rnd());
    p.x = tip.x + nn.x * 0.02; p.y = tip.y + nn.y * 0.02; p.z = tip.z + nn.z * 0.02;
    p.vx = nn.x * out + _t1.x * ca + _t2.x * sa + dx; p.vy = nn.y * out + _t1.y * ca + _t2.y * sa + dy; p.vz = nn.z * out + _t1.z * ca + _t2.z * sa + dz;
    st.sparks++;
  }
  /**
   * The beam's look this frame, after note(): its colours (into .beam, 0..255) for the palette C { second, accent,
   * hot, soft, white, gold }, the Rush look rk (0..1), the seconds left of its time (left, below a bar it reads as
   * ending; below 0 it draws back) and a beat (beatS); the spiral's scroll; then the fizz at its end on the sprite
   * layer, at the beam's strength k. Motion low: no scroll, no beat, no sparks (the hot spot stays, steady).
   */
  function look(sprites, dt, t, k, C, rk, left, beatS, low) {
    const bs = beatS > 0 ? beatS : 0.5, barS = 4 * bs;
    const endK = clamp01(1 - left / barS);
    const hk = heat * HEAT.mix;
    // the hand end and the tip: second to accent, hot with the swing, an ember in the last bar, white gold in a Rush
    mix3(beam.col, C.second, C.hot, hk); mix3(beam.tip, C.accent, C.hot, hk);
    mix3(ember, EMBER, C.soft, 0.35);
    mix3(beam.col, beam.col, ember, endK * ENDING.cool); mix3(beam.tip, beam.tip, C.soft, endK * ENDING.cool);
    mix3(beam.col, beam.col, GOLD_DEEP, rk); mix3(beam.tip, beam.tip, C.gold, rk);
    mix3(beam.core, C.white, GOLD_CORE, rk);
    if (!low) phase = (phase + dt * SPIRAL.perS * (1 + 0.8 * heat)) % 64;
    // the last bar's beat: bright on the beat, dimmer between (two beats a dip when the song is fast)
    const pb = bs < ENDING.minBeatS ? bs * 2 : bs;
    const fr = left > 0 ? ((left / pb) % 1 + 1) % 1 : 0;
    dip = low ? 0 : ENDING.dip * endK * (left > 0 ? 0.5 - 0.5 * Math.cos(Math.PI * 2 * fr) : 1);
    beam.fx[0] = phase; beam.fx[1] = SPIRAL.a * (1 - 0.6 * endK); beam.fx[2] = dip; beam.fx[3] = SPIRAL.turns;
    beam.kind = endOn ? end.kind : '';
    if (U) {
      U.uCol.value.setRGB(beam.col[0] / 255, beam.col[1] / 255, beam.col[2] / 255, THREE.SRGBColorSpace);
      U.uTip.value.setRGB(beam.tip[0] / 255, beam.tip[1] / 255, beam.tip[2] / 255, THREE.SRGBColorSpace);
      U.uCore.value.setRGB(beam.core[0] / 255, beam.core[1] / 255, beam.core[2] / 255, THREE.SRGBColorSpace);
      if (!low) spitT = (spitT + dt * FIZZ.spitS) % (Math.PI * 2);
      U.uT.value = spitT;
    }
    spot(k * (1 - dip));
    fizz(sprites, dt, k * (1 - dip), C.white, low);
  }
  function fizz(sprites, dt, k, white, low) {
    if (!sprites) return;
    const on = endOn && k > 0.05;
    if (on) {
      // the hot spot: a white heart in a soft glow of the tip's colour, breathing slowly
      const br = low ? 1 : 0.88 + 0.12 * Math.sin(lastT * Math.PI * 2 * FIZZ.breathHz);
      const px = tip.x + end.n.x * 0.015, py = tip.y + end.n.y * 0.015, pz = tip.z + end.n.z * 0.015;
      sprites.dot(px, py, pz, FIZZ.glowM * br, beam.tip[0], beam.tip[1], beam.tip[2], 0.5 * k);
      sprites.dot(px, py, pz, FIZZ.coreM * br, white[0], white[1], white[2], 0.9 * k);
      st.fizzFrames++;
      if (!low) {
        owed += dt * FIZZ.perS * (1 + Math.min(1.5, Math.hypot(endV.x, endV.y, endV.z) * 0.3));
        let made = 0;
        while (owed >= 1 && made < 4) { owed -= 1; made++; spawn(); }
        if (owed > 4) owed = 4;
      }
    } else owed = 0;
    for (let i = 0; i < sparks.length; i++) {
      const p = sparks[i];
      if (!p.live) continue;
      p.age += dt;
      const u = p.age / p.life;
      if (u >= 1 || low) { p.live = false; continue; }
      const dr = Math.max(0, 1 - FIZZ.drag * dt);
      p.vx *= dr; p.vy = p.vy * dr - FIZZ.g * dt; p.vz *= dr;
      p.x += p.vx * dt; p.y += p.vy * dt; p.z += p.vz * dt;
      // white hot, then the tip's colour, then an ember; smaller and fainter as it dies
      if (u < 0.35) mix3(_sc, white, beam.tip, u / 0.35); else mix3(_sc, beam.tip, ember, (u - 0.35) / 0.65);
      const al = (1 - u) * (1 - u), sz = p.size * (1 - 0.6 * u);
      sprites.dot(p.x, p.y, p.z, sz, _sc[0], _sc[1], _sc[2], 0.95 * al);
      sprites.dot(p.x - p.vx * FIZZ.tailS, p.y - p.vy * FIZZ.tailS, p.z - p.vz * FIZZ.tailS, sz * 0.7, _sc[0], _sc[1], _sc[2], 0.45 * al);
    }
  }
  /** No beam this frame: the trail is hidden and the sparks still flying finish their fall. */
  function rest(sprites, dt, white, low) { hideTrail(); endOn = false; endHad = false; hadDir = false; heat = 0; fizz(sprites, dt, 0, white || beam.core, low); }

  // ---- the sprite parts ------------------------------------------------------------------------------------------
  const R_ = { x: 1, y: 0, z: 0 }, U_ = { x: 0, y: 1, z: 0 };
  function faceAxes(p, eye) {
    let fx = eye.x - p.x, fz = eye.z - p.z;
    const L = Math.hypot(fx, fz) || 1; fx /= L; fz /= L;
    R_.x = -fz; R_.y = 0; R_.z = fx;
    U_.x = 0; U_.y = 1; U_.z = 0;
  }
  /**
   * The ring at p (facing the eye): ten ticks, lit by k (0..1), a steady glow and a stronger tick colour when ready
   * (g 0..1), all times a. cols { tick, ready, track } 0..255.
   */
  function ring(sprites, p, eye, r, k, g, cols, a = 1) {
    if (!sprites || !(a > 0.003)) return;
    faceAxes(p, eye);
    st.rings++;
    sprites.ring(p.x, p.y, p.z, r, r * 0.06, cols.track[0], cols.track[1], cols.track[2], LASER_RING.trackA * a);
    if (g > 0.003) sprites.dot(p.x, p.y, p.z, r * 1.8, cols.ready[0], cols.ready[1], cols.ready[2], LASER_RING.readyA * g * a);
    const T = LASER_RING.ticks, lit = k * T, tr = LASER_RING.tickR * (r / LASER_RING.r);
    for (let q = 0; q < T; q++) {
      const an = Math.PI / 2 + (q / T) * Math.PI * 2;   // from the top, the other way round from the Stillness ring
      const ca = Math.cos(an) * r, sa = Math.sin(an) * r;
      const on = Math.max(0, Math.min(1, lit - q));
      const al = (LASER_RING.offA + (0.9 - LASER_RING.offA) * on) * a;
      sprites.dot(p.x + R_.x * ca + U_.x * sa, p.y + U_.y * sa, p.z + R_.z * ca + U_.z * sa, tr * (0.6 + 0.6 * on), cols.tick[0], cols.tick[1], cols.tick[2], al);
      if (on > 0.5) sprites.dot(p.x + R_.x * ca + U_.x * sa, p.y + U_.y * sa, p.z + R_.z * ca + U_.z * sa, tr * 0.45, 255, 250, 245, 0.8 * on * a);   // a lit tick's white heart
    }
  }
  /** The pilot beam: a short breathing line of light out of the hand along its aim (o, d), strength a. */
  function pilot(sprites, o, d, t, a, col, white) {
    if (!sprites || !(a > 0.003)) return;
    st.pilots++;
    const br = pilotBreath(t) * a, N = 7;
    for (let i = 1; i <= N; i++) {
      const s = (i / N) * BEAM.pilotM;
      sprites.dot(o.x + d.x * s, o.y + d.y * s, o.z + d.z * s, 0.006, col[0], col[1], col[2], 0.5 * br);
      sprites.dot(o.x + d.x * s, o.y + d.y * s, o.z + d.z * s, 0.002, white[0], white[1], white[2], 0.75 * br);
    }
  }
  /**
   * Motes drifting out along the beam b -> e, strength k: each grows as it travels, turns from the hand's colour to
   * the tip's (pass 23) and circles the beam a little, the way the spiral winds.
   */
  function motes(sprites, b, e, t, k, col, low, col2 = null) {
    if (!sprites || low || !(k > 0.01)) return;
    const c2 = col2 || col;
    for (let i = 0; i < BEAM.motes; i++) {
      const s = ((t * 0.35 + i / BEAM.motes) % 1);
      const w = Math.sin(t * 1.7 + i * 2.1) * (0.006 + 0.03 * s);
      const x = b.x + (e.x - b.x) * s, y = b.y + (e.y - b.y) * s + w, z = b.z + (e.z - b.z) * s;
      sprites.dot(x, y, z, 0.006 + 0.018 * s, col[0] + (c2[0] - col[0]) * s, col[1] + (c2[1] - col[1]) * s, col[2] + (c2[2] - col[2]) * s, 0.55 * k * Math.sin(Math.PI * s));
      st.motes++;
    }
  }

  return {
    mesh, note, forget, trail, look, rest, ring, pilot, motes,
    /** Where the beam is drawn to this frame (the surface it meets, or its own length). */
    tip,
    /** The swing's heat this frame, 0..1 (pass 24, director: the hum follows it). */
    get heat() { return heat; },
    /** The beam's colours and shader numbers this frame (0..255; fx: scroll, spiral, dip, turns). */
    beam,
    /** Link the trail's program now, so the first laser never compiles in a frame. */
    compile(renderer, camera, scene) {
      if (!mesh || !renderer || typeof renderer.compile !== 'function' || !camera) return false;
      const v = mesh.visible; mesh.visible = true;
      try { renderer.compile(mesh, camera, scene || null); return true; } catch (e) { return false; } finally { mesh.visible = v; }
    },
    stats: () => ({ ...st, cols, peakCols, spot: Math.round(spotK * 1000) / 1000, maxDeg: Math.round(maxDeg * 100) / 100, calls, visible: !!(mesh && mesh.visible), tris: geo ? geo.index.count / 3 : 0,
      end: endOn ? end.kind : '', endS: Math.round(end.s * 100) / 100, heat: Math.round(heat * 1000) / 1000, dip: Math.round(dip * 1000) / 1000,
      liveSparks: sparks.reduce((m, p) => m + (p.live ? 1 : 0), 0), col: beam.col.map(Math.round), tipCol: beam.tip.map(Math.round), core: beam.core.map(Math.round) }),
    dispose() { if (mesh) { if (mesh.parent) mesh.parent.remove(mesh); geo.dispose(); mat.dispose(); } },
  };
}
