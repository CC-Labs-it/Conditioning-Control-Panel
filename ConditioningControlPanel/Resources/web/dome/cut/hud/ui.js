/* ============================================================================
 * dome/cut/hud/ui.js - the game's UI in the scene (lane HUD, round 3; laid
 * out again by lane WAVE in round 4), in two draws: the SCORE as a kit panel
 * (one canvas quad that redraws only when the shown number changes), and one
 * shader STRIP for everything that moves every frame without a texture
 * upload: the streak meter and the song line with its sections.
 *
 * Round 4: the UI and the waveform (hud/waveLook.js) are ONE calm instrument
 * at the foot of the video. The waveform is its centre; the score stands to
 * its left and the streak meter to its right, both on the waveform's middle
 * line; the song line runs beneath it, as wide as it. The two beat diamonds of
 * round 3 are gone: the waveform's now line answers a shot on the beat.
 *
 * Where: in the field (never head-locked), straight ahead, its middle (the
 * waveform's middle line) LAYOUT.el degrees down at LAYOUT.dist metres. The
 * video's lower edge is 12 degrees down at 5 m (the sync lane's heart.js), so
 * the tallest peaks reach up to the picture's foot and the song line stays
 * well above the floor (which at 2.2 m hides only what is lower than about
 * 28 degrees down). Both draws test depth, so a card flying in front covers
 * the UI as a real object would, and they draw after the fog.
 *
 *   SCORE  the number, calm, counting up to a new score over a moment rather
 *          than jumping.
 *   STREAK a capsule that fills from its middle outward, one notch a hit in a
 *          row; it warms from the preset's accent to gold as it charges, and
 *          when full (the streak mode) a sheen runs outward on every beat.
 *   SONG   a thin line across, the played part brighter, a soft head where
 *          the clock is, each section's start a small tick, a build a rising
 *          tint, a break dimmer, a drop gold with a small diamond at its
 *          start that glows as the head comes near it.
 * It breathes lightly with the music (cut.energy.kick: a one per cent swell and
 * a little more glow) and gets out of the way in the streak mode (fainter and a
 * little lower). Option `ui`: full, small (the same at about seven tenths, a
 * little fainter), off.
 *
 * THREE and the kit are handed in. Nothing allocates per frame.
 * ==========================================================================*/

import { MAX_MARKS } from './song.js';

export const UI_CHOICES = Object.freeze(['full', 'small', 'off']);
export const UI_DEFAULT = 'full';
export const UI_SCALE = Object.freeze({ full: 1, small: 0.72, off: 0 });

/** Degrees about the instrument's own middle (x right, y up), and where it hangs. */
export const LAYOUT = Object.freeze({
  el: -15.5, dist: 2.2,           // its middle, the waveform's middle line: 15.5 degrees down, 2.2 m out
  wDeg: 64, hDeg: 12,             // the strip's quad
  waveHalf: 17,                   // the waveform's half width (hud/wave.js WAVE.halfW): the score and meter stand beyond it
  scoreX: -23, scoreY: 0, scoreDeg: 2.5,
  meterX: 23, meterY: 0, meterHalf: 3.6, meterR: 0.32,
  songY: -4.7, songHalf: 17, songR: 0.1, tickH: 0.42,
  headR: 0.3, dropR: 0.46,
  rushSinkDeg: 1.2,               // how far it sinks in the streak mode
  rushFade: 0.55,                 // and how much fainter it gets
  aheadS: 8,                      // a drop this near ahead glows on its mark
  chargeGap: 1.05, chargeR: 0.5,  // pass 20 (lane ROOM): the Stillness charge arc's radius (degrees)
  // pass 22 (lane READY): the Stillness mark sits at the waveform's lower left end, where the eyes already are (the
  // left grip's side); the same place mirrored at the lower right end (x = -markX) is kept free for the right grip's
  // power-up mark, which is not built yet
  markX: -18.1, markY: -2.6,
  totalY: 2.4, totalDeg: 2.1,     // pass 20 (lane ROOM): the set's total, above the waveform's middle, under the picture
});

const DEG = Math.PI / 180;

/**
 * Round 10 (lane LEVELS): how many degrees the picture's foot rose when the picture was drawn at SHRINK (sync/heart.js)
 * about its own middle, from its half height as drawn now (degrees). The instrument rises as much, so it keeps the
 * place under the foot it had (3.5 degrees under a portrait picture's foot, 5.4 under a landscape one's). Pure.
 */
export function footRiseDeg(halfElDeg, shrink) {
  const h = Number(halfElDeg), k = Number(shrink);
  if (!(h > 0) || !(k > 0) || k >= 1) return 0;
  return h * (1 / k - 1);
}
const nowMs = () => (typeof performance !== 'undefined' ? performance.now() : Date.now());

const VERT = /* glsl */`
varying vec2 vUv;
void main() {
  vUv = uv;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
}`;

const FRAG = /* glsl */`
uniform vec2 uSize;
uniform float uAlpha, uFill, uFull, uProg, uKick, uBeat, uAhead, uSongOn, uMeterOn;
uniform vec4 uCharge;   // pass 20 (lane ROOM): the Stillness charge 0..1, ready 0..1, shown 0..1; pass 22: the breath 0..1
uniform vec4 uSec[${MAX_MARKS}];
uniform float uSecN;
uniform vec3 uTrack, uAcc, uHot, uPale, uGold, uSecond, uInk;
uniform vec4 uL1;   // meterX, meterY, meterHalf, meterR
uniform vec4 uL2;   // songY, songHalf, songR, tickH
uniform vec4 uL3;   // headR, dropR, 0, 0
varying vec2 vUv;

vec3 C = vec3(0.0);
float A = 0.0;
void over(vec3 c, float k) { k = clamp(k, 0.0, 1.0); C = C * (1.0 - k) + c * k; A = A * (1.0 - k) + k; }
float sdCap(vec2 p, float hl, float r) { p.x = max(abs(p.x) - hl, 0.0); return length(p) - r; }
float inside(float d, float soft) { return 1.0 - smoothstep(-soft, soft, d); }

void main() {
  vec2 p = (vUv - 0.5) * uSize;
  vec2 MC = uL1.xy;
  float MH = uL1.z, MR = uL1.w;
  float SY = uL2.x, SH = uL2.y, SR = uL2.z, TH = uL2.w;
  // a soft dark underlay under the meter and the line, so both read over the bright floor and the fog
  float under = max(uMeterOn * exp(-max(sdCap(p - MC, MH, MR), 0.0) / 0.45),
                    uSongOn * exp(-max(sdCap(p - vec2(0.0, SY), SH, SR), 0.0) / 0.4));
  over(uInk, under * 0.42);

  // ---- the streak meter: a capsule that fills from its middle outward, one notch a hit
  vec2 q = p - MC;
  float dm = sdCap(q, MH, MR);
  float mIn = inside(dm, 0.05) * uMeterOn;   // round 9 (lane HOUSE): no meter in a theater run
  float span = MH + MR;
  float ext = uFill * span;
  float fx = 1.0 - smoothstep(ext - 0.07, ext + 0.07, abs(q.x));
  float seg = span / 4.0;
  float cf = fract(abs(q.x) / seg);
  float gap = min(cf, 1.0 - cf) * seg;
  float notch = 0.72 + 0.28 * smoothstep(0.03, 0.12, gap);   // the notches are a soft dip, not a dashed bar
  vec3 warm = mix(uAcc, uGold, smoothstep(0.45, 1.0, uFill));
  float sheen = uFull * exp(-pow(abs(q.x) / span - uBeat, 2.0) * 70.0);
  vec3 fc = mix(warm, uPale, sheen * 0.75);
  float halo = uMeterOn * exp(-max(dm, 0.0) / 0.32) * (1.0 - mIn) * (0.22 * uFill + 0.3 * uFull) * (1.0 + 0.8 * uKick);
  over(warm, halo * 0.55);
  over(uTrack, mIn * 0.24);
  over(fc, mIn * fx * notch * (0.85 + 0.15 * uKick));

  // ---- pass 20 (lane ROOM): the Stillness charge, a small arc, filling clockwise from the top; pass 22 (lane READY):
  // beside the waveform's lower left end, and when ready a soft glow that breathes with the hand's ring (one swell a bar)
  float cOn = uCharge.z * uMeterOn;
  if (cOn > 0.001) {
    vec2 cq = p - vec2(${LAYOUT.markX.toFixed(2)}, ${LAYOUT.markY.toFixed(2)});
    float br = uCharge.y * uCharge.w;
    float cr = length(cq), cd = abs(cr - ${LAYOUT.chargeR.toFixed(2)} * (1.0 + 0.08 * br)) - 0.07;
    float ring = inside(cd, 0.04) * cOn;
    float ang = fract(atan(cq.x, cq.y) / 6.2831853 + 1.0);
    float filled = 1.0 - smoothstep(uCharge.x - 0.012, uCharge.x + 0.012, ang);
    vec3 cc = mix(uAcc, uPale, uCharge.y);
    over(uInk, cOn * exp(-max(cd, 0.0) / 0.3) * 0.3);
    over(uTrack, ring * 0.22);
    over(cc, ring * filled * (0.75 + 0.25 * uCharge.y));
    over(cc, cOn * uCharge.y * exp(-max(cd, 0.0) / (0.25 + 0.1 * br)) * (1.0 - ring) * 0.35 * (0.7 + 0.6 * uCharge.w));
  }

  // ---- the song line: played brighter, sections along it, the head where the clock is
  if (uSongOn > 0.5) {
    float HR = uL3.x;
    vec2 s = p - vec2(0.0, SY);
    float ds = sdCap(s, SH, SR);
    float lIn = inside(ds, 0.035);
    float u = clamp(s.x / SH * 0.5 + 0.5, 0.0, 1.0);
    float code = 0.0, sa = 0.0, sb = 1.0;
    for (int i = 0; i < ${MAX_MARKS}; i++) {
      if (float(i) >= uSecN) break;
      vec4 m = uSec[i];
      if (u >= m.x && u < m.y) { code = m.z; sa = m.x; sb = m.y; }
    }
    vec3 sc = mix(uPale, uSecond, 0.3);
    float sk = 0.36;
    if (code > 1.5 && code < 2.5) { sc = uGold; sk = 0.8; }
    else if (code > 0.5 && code < 1.5) { float r = clamp((u - sa) / max(1e-4, sb - sa), 0.0, 1.0); sc = mix(uAcc, uHot, r); sk = 0.34 + 0.42 * r; }
    else if (code > 2.5) { sc = uSecond; sk = 0.24; }
    float played = 1.0 - smoothstep(uProg - 0.0015, uProg + 0.0015, u);
    over(sc, lIn * mix(sk * 0.5, min(1.0, sk + 0.3), played));
    // ticks at the section starts, a diamond at each drop's start (glowing as the head nears it)
    for (int i = 0; i < ${MAX_MARKS}; i++) {
      if (float(i) >= uSecN) break;
      vec4 m = uSec[i];
      if (m.x < 0.003) continue;
      float dx = s.x - (m.x * 2.0 - 1.0) * SH;
      if (m.z > 1.5 && m.z < 2.5) {
        float dd = abs(dx) + abs(s.y);
        float R = uL3.y;
        float near = clamp(1.0 - (m.x - uProg) / max(1e-4, uAhead), 0.0, 1.0) * step(uProg, m.x);
        float glow = exp(-max(dd - R, 0.0) / 0.35) * (0.15 + 0.6 * near * (0.6 + 0.4 * uKick));
        over(uGold, glow * (1.0 - inside(dd - R, 0.04)) * 0.7);
        over(mix(uGold, uPale, 0.25 * near), inside(dd - R, 0.04) * (0.75 + 0.25 * near));
      } else {
        float t = (1.0 - smoothstep(0.025, 0.06, abs(dx))) * (1.0 - smoothstep(TH - 0.04, TH + 0.04, abs(s.y)));
        over(uPale, t * 0.42);
      }
    }
    // the head
    float hx = (uProg * 2.0 - 1.0) * SH;
    float dh = length(s - vec2(hx, 0.0)) - HR * (1.0 + 0.3 * uKick);
    over(uAcc, exp(-max(dh, 0.0) / 0.3) * (1.0 - inside(dh, 0.04)) * (0.35 + 0.35 * uKick));
    over(uPale, inside(dh, 0.04) * 0.95);
  }

  float a = A * uAlpha;
  if (a < 0.003) discard;
  gl_FragColor = vec4(C / max(A, 1e-4), a);
  #include <colorspace_fragment>
}`;

const hexOk = (h) => typeof h === 'string' && /^#[0-9a-f]{6}$/i.test(h);
function rgba(hex, a) {
  const h = hexOk(hex) ? hex : '#ff69b4';
  return `rgba(${parseInt(h.slice(1, 3), 16)}, ${parseInt(h.slice(3, 5), 16)}, ${parseInt(h.slice(5, 7), 16)}, ${a})`;
}

/** A score as the readout writes it: whole points, thousands parted by a thin space. Pure. */
export function scoreText(v) {
  const n = Math.max(0, Math.floor(Number(v) || 0));
  return String(n).replace(/\B(?=(\d{3})+(?!\d))/g, ' ');
}

/** Metres one degree spans at d (for laying degrees out on a flat quad that faces the eye). */
export const mPerDeg = (d) => d * Math.tan(DEG);

/** Place an object on the sphere round its parent's origin, facing it (the kit panel's own placeAt rule). */
export function placeFacing(obj, azDeg, elDeg, d) {
  const a = azDeg * DEG, e = elDeg * DEG;
  obj.position.set(d * Math.cos(e) * Math.sin(a), d * Math.sin(e), -d * Math.cos(e) * Math.cos(a));
  obj.rotation.order = 'YXZ';
  obj.rotation.set(e, -a, 0);
}

/**
 * The instrument's pieces as boxes in its own degrees, { wave, score, meter, song } each { x0, x1, y0, y1 }: what
 * a test checks for overlaps and for staying inside the strip and under the video. Pure.
 */
/** Pass 22: the Stillness mark's box (side -1, its place) and the free place mirrored (side 1), degrees. Pure. */
export function markBox(side = -1, L = LAYOUT) {
  const r = L.chargeR + 0.07 + 0.08 * L.chargeR, x = side < 0 ? L.markX : -L.markX;
  return { x0: x - r, x1: x + r, y0: L.markY - r, y1: L.markY + r };
}

export function layoutBoxes(L = LAYOUT, waveHalfH = 2.3, scoreW = 5.2) {
  const sw = (L.scoreDeg * scoreW) / 2.6;   // the number's own width at most (seven characters), not its panel's
  return {
    wave: { x0: -L.waveHalf, x1: L.waveHalf, y0: -waveHalfH, y1: waveHalfH },
    score: { x0: L.scoreX - sw, x1: L.scoreX + sw, y0: L.scoreY - L.scoreDeg / 2, y1: L.scoreY + L.scoreDeg / 2 },
    meter: { x0: L.meterX - L.meterHalf - L.meterR, x1: L.meterX + L.meterHalf + L.meterR, y0: L.meterY - L.meterR, y1: L.meterY + L.meterR },
    song: { x0: -L.songHalf - L.songR, x1: L.songHalf + L.songR, y0: L.songY - L.tickH, y1: L.songY + L.tickH },
  };
}

/**
 * createUi({ THREE, kit, parent, createCanvas }) -> { group, frame(dt, v), setPalette(pal), setChoice(c), dispose(),
 * stats() }. v (read, never kept): { show 0..1, score, fill, full, progress, songOn, marks (Float32Array), markN,
 * ahead, kick, beat, rush 0..1, quiet (round 9: a theater run, no score and no meter) }. group is the instrument's frame: hud/index.js hangs the waveform in it too.
 */
export function createUi({ THREE, kit, parent, createCanvas, renderOrder = 60 }) {
  const L = LAYOUT;
  const group = new THREE.Group();
  group.name = 'cut-hud';
  parent.add(group);
  const mpd = mPerDeg(L.dist);
  const own = new THREE.Group();   // the UI's own two draws (the waveform hangs beside them in group)
  own.name = 'cut-hud-ui';
  group.add(own);

  // ---- the strip (one draw)
  const U = {
    uSize: { value: new THREE.Vector2(L.wDeg, L.hDeg) },
    uAlpha: { value: 0 }, uFill: { value: 0 }, uFull: { value: 0 }, uProg: { value: 0 },
    uKick: { value: 0 }, uBeat: { value: 0 }, uAhead: { value: 0.05 }, uSongOn: { value: 0 }, uMeterOn: { value: 1 },
    uSec: { value: Array.from({ length: MAX_MARKS }, () => new THREE.Vector4(2, 2, 0, 0)) }, uSecN: { value: 0 },
    uTrack: { value: new THREE.Color('#ffe4f1') }, uAcc: { value: new THREE.Color('#ff69b4') }, uHot: { value: new THREE.Color('#ff1493') },
    uPale: { value: new THREE.Color('#ffe4f1') }, uGold: { value: new THREE.Color('#ffd27a') }, uSecond: { value: new THREE.Color('#8a5cff') },
    uInk: { value: new THREE.Color('#140a18') },
    uL1: { value: new THREE.Vector4(L.meterX, L.meterY, L.meterHalf, L.meterR) },
    uL2: { value: new THREE.Vector4(L.songY, L.songHalf, L.songR, L.tickH) },
    uL3: { value: new THREE.Vector4(L.headR, L.dropR, 0, 0) },
    uCharge: { value: new THREE.Vector4() },   // pass 20 (lane ROOM); pass 22: w the breath
  };
  const stripGeo = new THREE.PlaneGeometry(L.wDeg * mpd, L.hDeg * mpd);
  const stripMat = new THREE.ShaderMaterial({ uniforms: U, vertexShader: VERT, fragmentShader: FRAG, transparent: true, depthWrite: false, depthTest: true });
  stripMat.toneMapped = false;
  const strip = new THREE.Mesh(stripGeo, stripMat);
  strip.name = 'cut-hud-strip';
  strip.renderOrder = renderOrder;
  strip.frustumCulled = false;
  own.add(strip);

  // ---- the score (one draw: a kit panel, redrawn only when the shown number changes)
  const px = kit.textPx(L.scoreDeg);
  const PW = Math.round(px * 4.4), PH = Math.round(px * 1.5);
  const panel = kit.createPanel({ THREE, createCanvas, width: PW, height: PH, background: null, name: 'cut-hud-score', overlay: false, maxHz: 24 });
  panel.mesh.renderOrder = renderOrder + 1;
  panel.mesh.position.set(L.scoreX * mpd, L.scoreY * mpd, 0.002);
  const pscale = kit.scaleForDistance(L.dist);
  panel.mesh.scale.set(pscale, pscale, pscale);
  own.add(panel.mesh);
  const st = { shown: 0, drawn: -1, glow: rgba('#ff69b4', 0.85), gold: false, drawnGold: false, choice: UI_DEFAULT, pulse: 0, last: 0 };
  panel.add(kit.paint({ x: 0, y: 0, w: PW, h: PH, key: '', draw: (c) => {
    kit.drawText(c, scoreText(st.drawn), PW / 2, PH / 2, { px, weight: 800, color: kit.COLORS.hudText, align: 'center',
      glow: st.drawnGold ? rgba('#ffd27a', 0.9) : st.glow, glowBlur: px * 0.22, maxW: PW - 8 });
  } }));
  const scoreWidget = panel.widgets[0];
  scoreWidget.hit = () => null;

  // ---- pass 20 (lane ROOM): the set's total after a Stillness (one draw while it shows, none otherwise)
  const tpx = kit.textPx(L.totalDeg);
  const TW = Math.round(tpx * 4.4), TH = Math.round(tpx * 1.5);
  const tpanel = kit.createPanel({ THREE, createCanvas, width: TW, height: TH, background: null, name: 'cut-hud-total', overlay: false, maxHz: 24 });
  tpanel.mesh.renderOrder = renderOrder + 1;
  tpanel.mesh.position.set(0, L.totalY * mpd, 0.004);
  tpanel.mesh.scale.setScalar(kit.scaleForDistance(L.dist));
  tpanel.mesh.visible = false;
  group.add(tpanel.mesh);
  const tst = { drawn: -1, alpha: 0 };
  tpanel.add(kit.paint({ x: 0, y: 0, w: TW, h: TH, key: '', draw: (c) => {
    kit.drawText(c, '+' + scoreText(tst.drawn), TW / 2, TH / 2, { px: tpx, weight: 700, color: kit.COLORS.hudText, align: 'center',
      glow: rgba('#ffd27a', 0.85), glowBlur: tpx * 0.2, maxW: TW - 8 });
  } }));
  const totalWidget = tpanel.widgets[0];
  totalWidget.hit = () => null;
  /** The set's total (a number) at alpha 0..1 (hud/index.js, sync/room.js createSetTotal); null or 0 hides it. */
  function total(n, alpha) {
    const a = n != null && st.choice !== 'off' ? Math.max(0, Math.min(1, alpha || 0)) : 0;
    tst.alpha = a;
    tpanel.mesh.visible = a > 0.003;
    if (!tpanel.mesh.visible) return;
    const k = Math.max(0, Math.floor(n));
    if (k !== tst.drawn) { tst.drawn = k; totalWidget.set({ key: 't' + k }); }
    tpanel.update(nowMs());
    tpanel.material.opacity = a;
  }

  function setPalette(pal) {
    if (!pal) return;
    const set = (c, h) => { if (hexOk(h)) c.set(h); };
    set(U.uAcc.value, pal.accent); set(U.uHot.value, pal.hot); set(U.uPale.value, pal.pale); set(U.uTrack.value, pal.pale);
    set(U.uSecond.value, pal.second); set(U.uInk.value, pal.ink);
    st.glow = rgba(pal.hot || pal.accent, 0.85);
    st.drawn = -1;   // redraw with the new glow
  }
  function setChoice(c) { st.choice = UI_CHOICES.includes(c) ? c : UI_DEFAULT; }

  /** Round 6 (lane TUNE): degrees the video was lowered (a portrait one, haze/bus.js heartDropDeg); the instrument at
   *  its foot comes down as much. */
  let drop = 0;
  function setDrop(deg) { drop = Number.isFinite(deg) ? deg : 0; }

  /** Where the instrument hangs this frame (the waveform shares it): a little lower in the streak mode. */
  function place(rush, kick, scaleK = 1) {
    placeFacing(group, 0, L.el - drop - L.rushSinkDeg * rush, L.dist);
    group.scale.setScalar(scaleK * (1 + 0.012 * kick));
  }

  function frame(dt, v) {
    const size = UI_SCALE[st.choice] || 0;
    const alpha = v.show * (st.choice === 'small' ? 0.85 : 1) * (1 - L.rushFade * v.rush);
    const on = size > 0 && alpha > 0.003;
    own.visible = on;
    if (!on) return;
    // the score counts up to a new value over a moment, then pulses a little
    if (dt > 0) {
      const target = Math.max(0, v.score || 0);
      if (target < st.shown) st.shown = target;
      else st.shown += (target - st.shown) * (1 - Math.exp(-dt / 0.11));
      if (target - st.shown < 0.5) st.shown = target;
      st.pulse = Math.max(0, st.pulse - dt / 0.35);
    }
    const n = Math.round(st.shown);
    // pass 31 (lane HUD): a quiet foot (the board's, or a theater run) never shows the number, so its canvas is not
    // redrawn either (it was, up to 24 a second through every count-up); the first frame it shows again draws it
    if (!v.quiet && (n !== st.drawn || v.full !== st.drawnGold)) {
      if (n > st.drawn && st.drawn >= 0) st.pulse = 1;
      st.drawn = n; st.drawnGold = v.full;
      scoreWidget.set({ key: n + (v.full ? 'g' : '') + st.glow });
    }
    if (!v.quiet) panel.update(nowMs());   // the redraw budget only (maxHz), never gameplay timing
    panel.material.opacity = alpha;
    // round 9 (lane HOUSE): the quiet hud of a theater run: no score (its draw is skipped) and no streak meter
    panel.mesh.visible = !v.quiet;
    U.uMeterOn.value = v.quiet ? 0 : 1;
    own.scale.setScalar(size);
    panel.mesh.scale.setScalar(pscale * (1 + 0.05 * st.pulse * st.pulse));
    U.uAlpha.value = alpha;
    U.uFill.value = v.fill; U.uFull.value = v.full ? 1 : 0; U.uProg.value = v.progress;
    U.uKick.value = v.kick; U.uBeat.value = v.beat; U.uAhead.value = v.ahead; U.uSongOn.value = v.songOn ? 1 : 0;
    U.uCharge.value.set(v.charge || 0, v.ready || 0, v.chargeOn || 0, v.breath || 0);   // pass 20 (lane ROOM); pass 22: the breath
    if (v.marks) {
      const arr = U.uSec.value;
      for (let i = 0; i < MAX_MARKS; i++) arr[i].set(v.marks[i * 4], v.marks[i * 4 + 1], v.marks[i * 4 + 2], v.marks[i * 4 + 3]);
      U.uSecN.value = v.markN;
    }
  }

  return {
    group, own, strip, panel, tpanel, frame, place, setDrop, setPalette, setChoice, total,
    get choice() { return st.choice; },
    stats() { return { choice: st.choice, visible: own.visible, shown: st.drawn, draws: own.visible ? 1 + (panel.mesh.visible ? 1 : 0) : 0, panelDraws: panel.draws, quiet: U.uMeterOn.value === 0,
      total: tpanel.mesh.visible ? tst.drawn : null, charge: +U.uCharge.value.x.toFixed(3) }; },
    dispose() { parent.remove(group); stripGeo.dispose(); stripMat.dispose(); panel.dispose(); tpanel.dispose(); },
  };
}
