/* ============================================================================
 * dome/cut/sync/lights.js - the light that moves to the sound (lane SYNC,
 * point 5): the owner's "pulsating light shimmers or highlights", a wave for
 * every bar, the ring on the floor, and the beat mark he checks the beat with.
 *
 * THE LIGHT SHELL. One additive draw: a sphere just inside the tiles, drawn
 * from within, in the field group (so it stays about the heart). It is light
 * only, with no shape of its own to find: it falls to nothing toward the floor
 * and the crown, and everything on it is a soft band or a glow.
 *   - the spill   the picture's colours, read from its smallest copies, laid on
 *                 the dome round the heart: what is left of the picture is on
 *                 the left of the room, what is right is on the right
 *   - shimmers    two soft bands of light travelling across the dome (mids),
 *                 broken into glints so they read as shimmer and not as stripes
 *   - the wave    a ring of light running outward from the heart on every bar,
 *                 wide and bright on a drop
 *   - the beat    a small glow round the heart on every beat
 *   - a ripple    from where a hit on the beat landed (the play lane's 'pop' and
 *                 'cut' events with onBeat)
 *
 * ROUND 2, WAVE 2 (lane HAZE, which owns this file now). The shell and the
 * pink steam (dome/cut/haze/) are one picture: both read one light state
 * (haze/light.js) through haze/bus.js. While the steam runs, the beat's glow
 * round the heart gives way to the steam's own kick pulse, which reaches the
 * shell as the same band of light that has just run through the puffs, the
 * snare's side lights the shell where it lights the steam, the build gathers
 * the spill toward the heart, the drop blooms it, and the bass's dark recovery
 * dims the shimmers a little after a swell. The shell tells the steam where
 * the heart hangs and hands it the picture (setHeart, setVideo). With no
 * steam mounted the shell is exactly as the sync lane left it.
 *
 * THE FLOOR RING. One additive draw on the floor: a ring that runs out from
 * under the player to the wall over one beat (the kick).
 *
 * THE BEAT MARK (?beatmark=1|2). A soft dot low in the play window that swells
 * on every beat of the grid in force and is taller on the one. With 2, CCP's
 * own bubble pop (sounds/bubbles/Pop.mp3, never a generated tone) is played as
 * a tick on each beat, started on the audio clock a little ahead so it lands
 * on the beat: the owner's way to hear whether the detected beat is right.
 * ==========================================================================*/

import { hazeBus } from '../haze/bus.js';
import { PULSE, SECTOR } from '../haze/light.js';

const NOISE = /* glsl */`
vec3 toLinear(vec3 c) { return mix(c / 12.92, pow((c + 0.055) / 1.055, vec3(2.4)), step(0.04045, c)); }`;

export const SHELL_R = 5.3;          // just inside the nearest tiles (5.5 m)

const SHELL_VERT = /* glsl */`
varying vec3 vDir;
void main() {
  vDir = position;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
}`;

const SHELL_FRAG = /* glsl */`
uniform sampler2D uVid;
uniform float uHasVid, uTime, uK, uAmb, uShimmer, uFlow, uWaveR, uWaveA, uBeat, uHeat, uHitR, uHitA;
uniform vec3 uColA, uColB, uColHot, uHeart, uHitDir;
uniform vec2 uHalf;
uniform float uHaze, uHeartR, uSector, uSectorAz, uGather, uBloom, uDark, uPink, uGlow;
uniform vec3 uPulseR, uPulseA;
varying vec3 vDir;
${NOISE}
void main() {
  vec3 d = normalize(vDir);
  // light only between the floor and the crown, fading to nothing at both: no edge of its own
  float band = smoothstep(-0.32, 0.0, d.y) * (1.0 - smoothstep(0.8, 0.99, d.y));
  if (band <= 0.0) discard;
  float az = atan(d.x, -d.z);
  float el = asin(clamp(d.y, -1.0, 1.0));
  float ang = acos(clamp(dot(d, uHeart), -1.0, 1.0));
  vec3 col = vec3(0.0);
  // the spill of the picture round the heart
  if (uHasVid > 0.5 && uAmb > 0.002) {
    float hel = asin(clamp(uHeart.y, -1.0, 1.0));
    vec2 uv = vec2(0.5 + 0.42 * clamp(az / (uHalf.x * 2.6), -1.0, 1.0), 0.5 + 0.42 * clamp((el - hel) / (uHalf.y * 2.2), -1.0, 1.0));
    vec3 pic = toLinear(texture2D(uVid, uv, 7.0).rgb);
    // with the steam: the build gathers the spill toward the heart, the drop opens it
    float spread = 1.0 + uHaze * (0.6 * uBloom - 0.45 * uGather);
    col += pic * uAmb * 0.2 * (1.0 + uHaze * (0.6 * uGather + 0.5 * uBloom)) * exp(-(ang / spread) * (ang / spread));
  }
  // the shimmers: two soft bands travelling across the dome, their paths bent by slow waves, broken into glints
  float w = 0.35 * sin(az * 3.0 + uTime * 0.21) + 0.35 * sin(el * 5.0 - uTime * 0.17 + az);
  float s1 = sin(az * 2.0 + el * 3.0 + w - uFlow);
  float s2 = sin(-az * 3.0 + el * 2.0 + w * 1.3 + uFlow * 0.7 + 1.7);
  float sh = pow(max(0.0, s1), 8.0) + 0.6 * pow(max(0.0, s2), 10.0);
  float gl = 0.62 + 0.38 * sin(az * 23.0 + el * 17.0 + uTime * 1.3) * sin(-az * 13.0 + el * 29.0 - uTime * 0.9);
  vec3 warm = mix(uColA, uColHot, uHeat);
  col += mix(warm, uColB, 0.5 + 0.5 * s2) * sh * gl * uShimmer * 0.34 * (1.0 - 0.3 * uHaze * uDark);
  // the bar's wave from the heart outward
  float wv = (ang - uWaveR) / 0.17;
  col += mix(uColB, uColHot, uHeat) * exp(-wv * wv) * uWaveA * 0.36;
  // the beat: a small glow round the heart; with the steam, the steam's own kick pulse arriving at the shell
  col += warm * uBeat * 0.09 * (1.0 - uHaze) * exp(-(ang / 0.8) * (ang / 0.8));
  if (uHaze > 0.5) {
    float dV = length(d * ${SHELL_R.toFixed(2)} - uHeart * uHeartR);
    vec3 x = (vec3(dV) - uPulseR) / ${PULSE.width.toFixed(3)};
    col += warm * dot(uPulseA, exp(-x * x)) * 0.16;
    float sx = (az - uSectorAz) / ${SECTOR.width.toFixed(3)};
    col += mix(warm, uColB, 0.4) * uSector * exp(-sx * sx) * 0.12 * smoothstep(-0.1, 0.35, d.y);
    col += warm * uBloom * 0.06;
    // round 9 (lane HOUSE): the performance's pink light and the haptic glow, soft over the whole shell
    col += vec3(1.0, 0.026, 0.33) * uPink * 0.1 + warm * uGlow * 0.08;
  }
  // a hit on the beat: a ripple from where it landed
  if (uHitA > 0.002) {
    float ha = (acos(clamp(dot(d, uHitDir), -1.0, 1.0)) - uHitR) / 0.09;
    col += uColB * exp(-ha * ha) * uHitA * 0.4;
  }
  col = min(col, vec3(0.6)) * band * uK;
  gl_FragColor = vec4(col, 0.0);
  #include <colorspace_fragment>
}`;

const RING_VERT = /* glsl */`
varying vec2 vP;
void main() { vP = position.xy; gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0); }`;
const RING_FRAG = /* glsl */`
uniform float uR, uA, uRadius;
uniform vec3 uCol;
varying vec2 vP;
void main() {
  float r = length(vP) / uRadius;
  float x = (r - uR) / 0.055;
  float a = exp(-x * x) * uA * (1.0 - smoothstep(0.75, 1.0, r)) * smoothstep(0.03, 0.14, r);
  if (a < 0.003) discard;
  gl_FragColor = vec4(uCol * a, 0.0);
  #include <colorspace_fragment>
}`;

const MARK_VERT = /* glsl */`
varying vec2 vUv;
void main() { vUv = uv * 2.0 - 1.0; gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0); }`;
const MARK_FRAG = /* glsl */`
uniform float uA, uOne;
uniform vec3 uCol, uColOne;
varying vec2 vUv;
void main() {
  float r2 = dot(vUv, vUv);
  if (r2 > 1.0) discard;
  float a = (exp(-r2 * 5.0) * 0.9 + 0.1 * (1.0 - r2)) * uA;
  gl_FragColor = vec4(mix(uCol, uColOne, uOne) * a, 0.0);
  #include <colorspace_fragment>
}`;

const additive = (THREE) => ({ transparent: true, depthWrite: false, depthTest: true, blending: THREE.CustomBlending, blendSrc: THREE.OneFactor, blendDst: THREE.OneFactor });

export const RIPPLE_S = 0.7;

/**
 * createLights({ THREE, field, world, room, tone }) -> { setVideoUniform(u), setHeart(el, halfAz, halfEl), hit(dir),
 *   frame(dt, drive), dispose(), meshes }
 * tone: the shell's tone objects (accent, steamPale, ...), shared by reference so a palette's ease reaches the light.
 */
export function createLights({ THREE, field, world, room, tone = null }) {
  const col = (o, hex) => (o && o.isColor ? o : new THREE.Color(hex));
  const hot = new THREE.Color('#ff2f8e');
  const U = {
    uVid: { value: null }, uHasVid: { value: 0 }, uTime: { value: 0 }, uK: { value: 1 }, uAmb: { value: 0 }, uShimmer: { value: 0 },
    uFlow: { value: 0 }, uWaveR: { value: 3 }, uWaveA: { value: 0 }, uBeat: { value: 0 }, uHeat: { value: 0.4 },
    uHitR: { value: 0 }, uHitA: { value: 0 }, uHitDir: { value: new THREE.Vector3(0, 0, -1) },
    uColA: { value: col(tone && tone.accent, '#ff69b4') }, uColB: { value: col(tone && tone.steamPale, '#ffc4de') }, uColHot: { value: hot },
    uHeart: { value: new THREE.Vector3(0, 0.19, -0.98) }, uHalf: { value: new THREE.Vector2(0.3, 0.45) },
    // HAZE: the steam's light state, read through haze/bus.js while the steam runs
    uHaze: { value: 0 }, uHeartR: { value: 5 }, uSector: { value: 0 }, uSectorAz: { value: 0 }, uGather: { value: 0 }, uBloom: { value: 0 },
    uDark: { value: 0 }, uPink: { value: 0 }, uGlow: { value: 0 }, uPulseR: { value: new THREE.Vector3(99, 99, 99) }, uPulseA: { value: new THREE.Vector3() },
  };
  const shellGeo = new THREE.SphereGeometry(SHELL_R, 40, 22);
  const shellMat = new THREE.ShaderMaterial({ uniforms: U, vertexShader: SHELL_VERT, fragmentShader: SHELL_FRAG, side: THREE.BackSide, ...additive(THREE) });
  shellMat.toneMapped = false;
  const shell = new THREE.Mesh(shellGeo, shellMat);
  shell.name = 'cut-lights';
  shell.frustumCulled = false;
  shell.renderOrder = -44;         // over the tiles and the dome's near steam, under the heart
  field.add(shell);

  const RU = { uR: { value: 2 }, uA: { value: 0 }, uRadius: { value: room.floorRadius }, uCol: { value: U.uColA.value } };
  const ringGeo = new THREE.CircleGeometry(room.floorRadius, 64);
  const ringMat = new THREE.ShaderMaterial({ uniforms: RU, vertexShader: RING_VERT, fragmentShader: RING_FRAG, ...additive(THREE) });
  ringMat.toneMapped = false;
  const ring = new THREE.Mesh(ringGeo, ringMat);
  ring.name = 'cut-floor-ring';
  ring.rotation.x = -Math.PI / 2;
  ring.position.y = room.floorY + 0.012;
  ring.renderOrder = -1;           // after the floor (-2)
  ring.frustumCulled = false;
  ring.visible = false;
  world.add(ring);

  let hitAt = -1, clock = 0, hazeSeen = -1, hazeStale = 99;

  return {
    meshes: [shell, ring],
    uniforms: U,
    /** The heart's video texture uniform (shared by reference) and whether it holds a picture. */
    setVideo(texUniformValue, has) {
      U.uVid.value = texUniformValue; U.uHasVid.value = has ? 1 : 0;
      hazeBus.video.tex = texUniformValue; hazeBus.video.has = !!has;
    },
    /** r (HAZE, optional): the heart's distance in metres, so the steam's pulse leaves from the picture itself. */
    setHeart(el, halfAz, halfEl, r = null, drop = 0) {
      U.uHeart.value.set(0, Math.sin(el), -Math.cos(el)); U.uHalf.value.set(halfAz, halfEl);
      const h = hazeBus.heart;
      h.el = el; h.halfAz = halfAz; h.halfEl = halfEl; if (Number.isFinite(r) && r > 0) h.r = r; h.set = true;
      h.drop = Number.isFinite(drop) ? drop : 0;   // TUNE: how far a portrait picture was lowered (radians)
      U.uHeartR.value = h.r;
    },
    /** A hit on the beat at a point of the field (the contract's { x, y, z }): a ripple starts from its direction. */
    hit(point) {
      if (!point) return;
      const L = Math.hypot(point.x, point.y, point.z);
      if (!(L > 1e-4)) return;
      U.uHitDir.value.set(point.x / L, point.y / L, point.z / L);
      hitAt = clock;
    },
    frame(dt, drive, gain = 1) {
      const step = Math.max(0, Math.min(0.1, dt || 0));
      clock += step;
      U.uTime.value = (U.uTime.value + step * drive.k) % 4096;
      U.uK.value = gain;
      U.uAmb.value = drive.amb * gain;
      U.uShimmer.value = drive.shimmer;
      U.uFlow.value = drive.flow;
      U.uWaveR.value = drive.waveR;
      U.uWaveA.value = drive.waveA;
      U.uBeat.value = drive.beat;
      U.uHeat.value = drive.heat;
      const age = hitAt < 0 ? 9 : clock - hitAt;
      U.uHitR.value = age * 1.1;
      U.uHitA.value = age < RIPPLE_S && gain > 0 ? (1 - age / RIPPLE_S) * drive.k : 0;
      // HAZE: while the steam runs (its frame count moved within the last few frames) read its light state
      if (hazeBus.tick !== hazeSeen) { hazeSeen = hazeBus.tick; hazeStale = 0; } else hazeStale++;
      const L = hazeStale < 4 ? hazeBus.light : null;
      U.uHaze.value = L ? 1 : 0;
      let pulseOn = 0;
      if (L) {
        const k = L.k * L.gain;
        for (let i = 0; i < 3; i++) {
          const a = L.pulseAge[i], live = a < PULSE.life && L.pulseAmp[i] > 0;
          U.uPulseR.value.setComponent(i, live ? a * PULSE.speed : 99);
          U.uPulseA.value.setComponent(i, live ? L.pulseAmp[i] * (1 - a / PULSE.life) * k : 0);
          if (live) pulseOn = 1;
        }
        U.uSector.value = L.sector * k; U.uSectorAz.value = L.sectorAz;
        U.uGather.value = L.gather * k; U.uBloom.value = L.bloom * k; U.uDark.value = L.dark * k;
        U.uPink.value = (L.pink || 0) * k; U.uGlow.value = (L.glow || 0) * k;   // round 9 (lane HOUSE)
      }
      shell.visible = gain > 0.002 && (drive.amb > 0.002 || drive.shimmer > 0.002 || drive.waveA > 0.002 || drive.beat > 0.002 || U.uHitA.value > 0
        || pulseOn > 0 || U.uSector.value > 0.002 || U.uBloom.value > 0.002 || U.uPink.value > 0.002 || U.uGlow.value > 0.002);
      RU.uR.value = drive.ringR;
      RU.uA.value = drive.ringA * 0.5 * gain;
      ring.visible = RU.uA.value > 0.004 && drive.ringR < 1.05;
    },
    dispose() {
      field.remove(shell); world.remove(ring);
      shellGeo.dispose(); shellMat.dispose(); ringGeo.dispose(); ringMat.dispose();
    },
  };
}

/** Which beat mark the address asks for: 0 none, 1 the dot, 2 the dot and the pop tick. Pure. */
export function beatMarkMode(params) {
  const v = params && params.get ? params.get('beatmark') : null;
  return v === '2' ? 2 : v === '1' ? 1 : 0;
}
export const MARK = Object.freeze({ elDeg: -15, dist: 2.2, size: 0.11, fallS: 0.16, tickAheadS: 0.12, tickGain: 0.5, tickUrl: '/__sounds/bubbles/Pop.mp3' });

/**
 * createBeatMark({ THREE, field, cut, mode }) -> { frame(dt, t), dispose(), stats() }
 * The dot swells on every beat of the grid as the EYE clock crosses it (frame's t is cut.time() less the lag, round 2),
 * so it is drawn when the sound reaches the ear. With mode 2 the tick for the NEXT beat is started on the audio clock
 * MARK.tickAheadS before it, timed on the track clock itself (cut.time()), because the tick goes out through the same
 * sound path as the music and arrives as late as the music does. Tuning the lag until the dot swells as the tick is
 * heard is the owner's way to set it by ear.
 */
export function createBeatMark({ THREE, field, cut, mode, beatTimeOf, beatCountOf }) {
  const U = { uA: { value: 0 }, uOne: { value: 0 }, uCol: { value: new THREE.Color('#ffffff') }, uColOne: { value: new THREE.Color('#ffd24a') } };
  const geo = new THREE.PlaneGeometry(MARK.size * 2, MARK.size * 2);
  const mat = new THREE.ShaderMaterial({ uniforms: U, vertexShader: MARK_VERT, fragmentShader: MARK_FRAG, ...additive(THREE), depthTest: false });
  mat.toneMapped = false;
  const mesh = new THREE.Mesh(geo, mat);
  mesh.name = 'cut-beatmark';
  const el = MARK.elDeg * Math.PI / 180;
  mesh.position.set(0, Math.sin(el) * MARK.dist, -Math.cos(el) * MARK.dist);
  mesh.rotation.x = -el;
  mesh.renderOrder = 50;
  field.add(mesh);
  const st = { beats: 0, ones: 0, ticks: 0, tick: mode === 2 ? 'loading' : 'off' };
  let level = 0, one = 0, buffer = null, scheduledFor = -1, seen = -1;
  const off = () => {};
  if (mode === 2 && cut.audio) {
    fetch(MARK.tickUrl).then((r) => (r.ok ? r.arrayBuffer() : Promise.reject(new Error('status ' + r.status))))
      .then((ab) => { const ctx = cut.audio.ctx; return ctx ? ctx.decodeAudioData(ab) : null; })
      .then((buf) => { buffer = buf; st.tick = buf ? 'ready' : 'no sound context'; })
      .catch((e) => { st.tick = 'failed: ' + (e && e.message); });
  }
  return {
    mesh,
    frame(dt, tEye) {
      level *= Math.exp(-Math.max(0, dt) / MARK.fallS);
      // the dot: a beat of the grid crossed by the eye clock (a jump of more than a beat is a seek: no swell)
      const seenNow = beatCountOf(cut.grid, tEye);
      if (cut.phase === 'play' && seen >= 0 && seenNow > seen && seenNow - seen <= 2) {
        const n = seenNow - 1;
        level = 1; one = n % (cut.grid.beatsPerBar || 4) === 0 ? 1 : 0; st.beats++; if (one) st.ones++;
      }
      seen = seenNow;
      const t = cut.time();
      U.uA.value = 0.12 + 0.88 * level;
      U.uOne.value = one;
      mesh.scale.setScalar(0.8 + 0.5 * level + 0.25 * level * one);
      if (!buffer || cut.phase !== 'play' || !cut.audio || !cut.audio.ready) return;
      // the next beat's tick, once, when it comes within reach
      const n = beatCountOf(cut.grid, t);
      const next = beatTimeOf(cut.grid, n);
      if (next == null || n === scheduledFor) return;
      const ahead = next - t;
      if (ahead > MARK.tickAheadS || ahead < 0) return;
      const ctx = cut.audio.ctx;
      const src = ctx.createBufferSource();
      src.buffer = buffer;
      src.playbackRate.value = n % (cut.grid.beatsPerBar || 4) === 0 ? 1.26 : 1;      // the one is a third higher
      const g = ctx.createGain();
      g.gain.value = MARK.tickGain;
      src.connect(g); g.connect(cut.audio.sfx);
      src.start(ctx.currentTime + ahead);
      scheduledFor = n; st.ticks++;
    },
    stats: () => ({ ...st }),
    dispose() { off(); field.remove(mesh); geo.dispose(); mat.dispose(); },
  };
}
