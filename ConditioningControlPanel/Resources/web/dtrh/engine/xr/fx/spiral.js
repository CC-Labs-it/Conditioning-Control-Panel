/* ============================================================================
 * engine/xr/fx/spiral.js - the game's own spirals in the headset.
 *
 * THE SOURCE IS THE LOOM, ALWAYS (wave 9b). game/payloadFx.js picks every
 * spiral through engine/loomSpirals.js (a live Loom wrapper { loom, params, href }
 * while the Descent's book is set, or a plain gif url when the page cannot
 * weave), and the veil's spiral overlay arrives as a url too. Whatever comes in,
 * loomPick.js turns it into Loom params (the wrapper's own, a saved spiral's
 * sidecar, the run's book, or the Loom's dice), and the disc WEAVES them live
 * with shared/loomField.js: the same schema-v2 WebGL field and composeFrame()
 * (field, then the centrepiece) that race/loomSpiralFx.js uses for the DOM hold,
 * on one small GL surface for the whole session (createWeaver), a 256 px square
 * per disc, at most 30 frames a second, and only while a disc is on screen. When
 * the headset cannot get a second WebGL context, or loses it mid-hold, the weaver
 * draws the Loom's own 2D fallback frame (drawFallbackFrame, what the Loom's
 * pane and encoder use without WebGL) at most 15 times a second instead. No
 * stock picture is ever drawn on a disc; window.__dtrhVR.spiral counts it.
 *
 * COMFORT. A woven spiral's own spin is kept, but a pulse or a centrepiece flash
 * that would repeat faster than three times a second has its cycles cut to the
 * most that fit (the params are copied first: the book's id means the spiral as
 * woven). Under motion 'off' the weave draws one still frame. A change of size
 * or distance eases over at least 300 ms and never brings the disc nearer than
 * MIN_DISC_M.
 *
 * THE DISC. A square quad with a soft round mask (a small gradient alpha map),
 * added onto the scene the way the DOM's mix-blend-mode: screen adds light. One
 * draw call whatever its size.
 *
 * WHERE IT HANGS (wave 10, lane Y; the owner, wearing it: "the spirals should
 * follow the pov, atm they stay stuck"). Wave 9b locked the disc to the rig
 * straight down the tube, so a player looking anywhere else saw it off to one
 * side or not at all. Now the discs hang in a gaze anchor (createGazeAnchor): a
 * group at the head's position whose yaw and pitch follow where the head points
 * through a critically damped ease (GAZE_FOLLOW.smoothSec, about a third of a
 * second, never an overshoot), with no roll whatever the head does, so the
 * spiral reads as something in front of the player and not a sticker on the
 * eyes. While no disc shows the anchor sits on the gaze at once, so a spiral
 * that starts comes in centred where the player looks. ?off=spiralfollow brings
 * back the rig lock.
 * ==========================================================================*/

import { normalizeParams2, loopMs2, composeFrame, drawFallbackFrame, createFieldRenderer } from '../../../shared/loomField.js';
import { capCycles, spanAt, createChannel, channelAt, channelTo, channelSet, channelMoving, COMFORT } from './ease.js';
import { loomFor, noteSpiral } from './loomPick.js';

export const WEAVE_PX = 512;           // wave 9b: the disc now fills the view, and 256 showed stair-steps on its bands (owner: sharpen it)
export const WEAVE_FRAME_MS = 33;      // at most ~30 redraws a second on the WebGL field
export const FALLBACK_FRAME_MS = 66;   // at most ~15 a second on the 2D fallback (it fills arcs on the CPU)
export const MIN_DISC_M = 0.9;         // never nearer than this, whatever a placement asks

function defaultCanvas(w, h) {
  if (typeof document !== 'undefined' && document.createElement) {
    const c = document.createElement('canvas');
    c.width = w; c.height = h;
    return c;
  }
  if (typeof OffscreenCanvas !== 'undefined') return new OffscreenCanvas(w, h);
  throw new Error('xr fx: no canvas available');
}

/** A wrapper's params, copied and made comfortable: no pulse or flash faster than COMFORT.maxCycleHz. */
export function comfortParams(params) {
  const q = normalizeParams2(normalizeParams2(params));   // a deep copy through the normalizer
  const loop = loopMs2(q);
  const most = capCycles(99, loop);   // whole cycles per loop that stay at or under COMFORT.maxCycleHz
  // a pulse or wobble needs at least one whole cycle per loop to stay seamless: none fits, so it goes
  if (most < 1) { q.pulse.amp = 0; q.wobble.amp = 0; }
  else {
    q.pulse.cycles = Math.min(q.pulse.cycles, most);
    q.wobble.cycles = Math.min(q.wobble.cycles, most);
  }
  q.centerpiece.flashCycles = Math.min(q.centerpiece.flashCycles, most);
  q.hueCycles = Math.min(q.hueCycles, most);
  return q;
}

/**
 * The one Loom surface for a session: built on the first live weave, freed by dispose().
 * fieldFactory(canvas) defaults to loomField's createFieldRenderer; it may return null (no WebGL),
 * and then the weaver draws the Loom's 2D fallback frame instead (fallback(ctx, q, phase, px)).
 */
export function createWeaver({ createCanvas = defaultCanvas, fieldFactory = createFieldRenderer, fallback = drawFallbackFrame } = {}) {
  let glc = null, field = null, lost = false;
  let onLost = null;
  function ensure() {
    if (field) return field;
    if (lost) return null;
    try {
      glc = createCanvas(WEAVE_PX, WEAVE_PX);
      field = fieldFactory(glc);
    } catch (e) { field = null; }
    if (!field) { lost = true; glc = null; return null; }
    if (glc && glc.addEventListener) {
      onLost = (ev) => { try { if (ev && ev.preventDefault) ev.preventDefault(); } catch (e) { /* ignore */ } lost = true; field = null; };
      glc.addEventListener('webglcontextlost', onLost, false);
    }
    return field;
  }
  const api = {
    /** Always true: without WebGL the Loom still weaves through its 2D fallback. */
    supported() { return true; },
    /** 'gl' while the WebGL field draws, '2d' once it could not be had or was lost. */
    get render() { return lost ? '2d' : 'gl'; },
    /** Draw params q (already comfortParams'd) at loop phase 0..1 into a 2D context of size px. Returns 'gl', '2d' or null. */
    draw(ctx, q, phase, px = WEAVE_PX) {
      const f = ensure();
      if (f) {
        try { composeFrame(ctx, f, q, phase, px, px); return 'gl'; }
        catch (e) { lost = true; field = null; }
      }
      try { fallback(ctx, q, phase, px, px); return '2d'; }
      catch (e) { return null; }
    },
    get live() { return !!field; },
    dispose() {
      if (glc && onLost && glc.removeEventListener) { try { glc.removeEventListener('webglcontextlost', onLost); } catch (e) { /* ignore */ } }
      try {
        const g = field && field.gl;
        const ext = g && g.getExtension ? g.getExtension('WEBGL_lose_context') : null;
        if (ext && ext.loseContext) ext.loseContext();
      } catch (e) { /* ignore */ }
      glc = null; field = null; onLost = null;
    },
  };
  return api;
}

/** A soft round mask (white centre, clear edge) as a canvas, for alpha maps. inner/outer are radius fractions. */
export function drawRoundMask(canvas, inner, outer) {
  const ctx = canvas.getContext('2d');
  const w = canvas.width, h = canvas.height;
  ctx.clearRect(0, 0, w, h);
  const g = ctx.createRadialGradient(w / 2, h / 2, 0, w / 2, h / 2, w / 2);
  g.addColorStop(0, '#ffffff');
  g.addColorStop(Math.max(0, Math.min(1, inner)), '#ffffff');
  g.addColorStop(Math.max(0, Math.min(1, outer)), '#000000');
  g.addColorStop(1, '#000000');
  ctx.fillStyle = g;
  ctx.fillRect(0, 0, w, h);
  return canvas;
}

/**
 * The gaze follow (wave 10, lane Y). smoothSec is the critically damped ease's smoothing time (the SmoothDamp form,
 * omega = 2 / smoothSec): a sudden turn of the head is 59 % made up after a third of a second, 80 % after half a
 * second and 95 % after about 0.78 s, and the anchor never overshoots. maxPitchDeg keeps it off the poles, where yaw
 * means nothing.
 */
export const GAZE_FOLLOW = Object.freeze({ smoothSec: 0.33, maxPitchDeg: 75 });

/**
 * One step of a critically damped ease of `s.v` toward `target` (radians or any unit), `s.vel` its speed, over dt
 * seconds. Stable for any dt (the SmoothDamp approximation of exp(-omega dt)). Returns the new value.
 */
export function dampStep(s, target, smoothSec, dt) {
  const omega = 2 / Math.max(1e-3, smoothSec);
  const x = omega * Math.max(0, dt);
  const e = 1 / (1 + x + 0.48 * x * x + 0.235 * x * x * x);
  const change = s.v - target;
  const temp = (s.vel + omega * change) * dt;
  s.vel = (s.vel - omega * temp) * e;
  s.v = target + (change + temp) * e;
  return s.v;
}

const wrapPi = (a) => Math.atan2(Math.sin(a), Math.cos(a));

/**
 * The gaze anchor: a Group for the spiral discs, put it where the head's parent space is (xr.rigLocked, which sits at
 * the rig's origin). follow(head, dt, snap) moves it to the head's position and eases its yaw and pitch toward where
 * the head points, roll always zero; snap puts it on the gaze at once (call it while nothing in it shows). No
 * allocation per frame. Returns { group, follow(head, dt, snap), yaw, pitch } with yaw/pitch as { v, vel } in radians.
 */
export function createGazeAnchor({ THREE, smoothSec = GAZE_FOLLOW.smoothSec, maxPitchDeg = GAZE_FOLLOW.maxPitchDeg } = {}) {
  const group = new THREE.Group();
  group.name = 'xr-spiral-gaze';
  group.rotation.order = 'YXZ';
  const yaw = { v: 0, vel: 0 }, pitch = { v: 0, vel: 0 };
  const maxPitch = (Math.max(0, Math.min(89, maxPitchDeg)) * Math.PI) / 180;
  let primed = false;
  let smooth = smoothSec;
  return {
    group, yaw, pitch,
    /** Change how long the ease takes (wave 12: the pictures ease slower under reduced motion). */
    setSmooth(sec) { if (sec > 0) smooth = sec; },
    get smoothSec() { return smooth; },
    follow(head, dt, snap = false) {
      const q = head && head.quaternion, p = head && head.position;
      if (!q || !p) return;
      // the head's line of sight, (0, 0, -1) turned by its quaternion
      const fx = -2 * (q.x * q.z + q.w * q.y), fy = -2 * (q.y * q.z - q.w * q.x), fz = -(1 - 2 * (q.x * q.x + q.y * q.y));
      const flat = Math.hypot(fx, fz);
      const wantYaw = flat > 1e-4 ? Math.atan2(-fx, -fz) : yaw.v;
      const wantPitch = Math.max(-maxPitch, Math.min(maxPitch, Math.atan2(fy, flat)));
      if (snap || !primed) {
        yaw.v = wantYaw; yaw.vel = 0; pitch.v = wantPitch; pitch.vel = 0;
        primed = true;
      } else {
        const step = Math.max(0, Math.min(0.1, Number(dt) || 0));
        yaw.v = wrapPi(dampStep(yaw, yaw.v + wrapPi(wantYaw - yaw.v), smooth, step));
        dampStep(pitch, wantPitch, smooth, step);
      }
      group.position.set(p.x, p.y, p.z);
      group.rotation.order = 'YXZ';
      group.rotation.set(pitch.v, yaw.v, 0);
    },
  };
}

/**
 * The pictures follow the gaze too (VR wave 12; an admin: "Flash images and subliminals appear in the middle of the
 * tunnel and not in the center of the player's vision [...] I'd change them to match the spiral, which sits right in
 * your face and moves with you as you turn"). Flash pictures, the whisper's picture and word, and a veil's clips hang
 * on a gaze anchor of their own, the same follow as the spirals: centred where the player looks when one comes in,
 * then eased after the head with no roll. The flat page's scatter is drawn in toward the centre (spreadK, at most
 * maxOffDeg off it), a picture is never wider than maxDeg nor nearer than minDistM, so it never fills the view, and
 * reduced motion eases slower (reducedSec); motion off sets it where the player looks and holds it still.
 */
export const PIC_GAZE = Object.freeze({ spreadK: 0.45, maxOffDeg: 12, maxDeg: 30, minDistM: 1.6,
  smoothSec: GAZE_FOLLOW.smoothSec, reducedSec: 0.75 });
/** A scatter angle (degrees off the centre of the flat page's view) drawn in toward the gaze. */
export function picOffset(deg) {
  const v = (Number(deg) || 0) * PIC_GAZE.spreadK;
  return Math.max(-PIC_GAZE.maxOffDeg, Math.min(PIC_GAZE.maxOffDeg, v));
}
/** createPictureGaze({ THREE }) -> { group, anchor, step(head, dtS, level, showing) }: the pictures' gaze anchor. */
export function createPictureGaze({ THREE, name = 'xr-pic-gaze' } = {}) {
  const anchor = createGazeAnchor({ THREE });
  anchor.group.name = name;
  return {
    group: anchor.group, anchor,
    /** showing = something on it is visible; with nothing showing it sits on the gaze, so the next one comes in there. */
    step(head, dtS, level, showing) {
      anchor.setSmooth(level === 'reduced' ? PIC_GAZE.reducedSec : PIC_GAZE.smoothSec);
      anchor.follow(head, level === 'off' ? 0 : dtS, !showing);
    },
  };
}

/** Degrees of view a square disc of side `side` metres covers at `d` metres (edge to edge). */
export function discDeg(side, d) { return (2 * Math.atan(side / 2 / Math.max(1e-6, d)) * 180) / Math.PI; }

/**
 * createSpiralDisc({ THREE, sizeDeg, distanceM, spinSec, alphaMap, geometry, renderOrder, name, createCanvas, weaver, motion, pick })
 * Returns { mesh, setSource(src), setPlacement(sizeDeg, distanceM, now, easeMs), setOpacity(v), tick(nowMs, dt),
 * release(), dispose(), state, placement }. release() frees the disc's texture when its effect is over (the mesh stays
 * for the session, hidden). `pick` is loomPick's door set (tests inject it). `loadImage` is accepted and unused:
 * a disc never draws a picture.
 */
export function createSpiralDisc({ THREE, sizeDeg = 40, distanceM = 4, spinSec = 14, alphaMap = null, geometry = null,
  renderOrder = 9, name = 'xr-spiral', createCanvas = defaultCanvas, weaver = null,
  motion = () => 'full', pick = undefined } = {}) {
  void spinSec;
  const ownGeo = !geometry;
  const geo = geometry || new THREE.PlaneGeometry(1, 1);
  const material = new THREE.MeshBasicMaterial({
    // no depth test: a bend in the tube must never cut the disc in half (the DOM spiral is an overlay too)
    transparent: true, depthWrite: false, depthTest: false, toneMapped: false, fog: false,
    blending: THREE.AdditiveBlending, alphaMap: alphaMap || null, opacity: 0,
  });
  const mesh = new THREE.Mesh(geo, material);
  mesh.name = name;
  mesh.renderOrder = renderOrder;
  mesh.frustumCulled = false;
  mesh.visible = false;

  // where the disc sits: two eased channels, distance (metres) and size (degrees edge to edge)
  const place = { dist: createChannel(Math.max(MIN_DISC_M, distanceM)), deg: createChannel(sizeDeg), easing: false };
  function applyPlace(now) {
    const d = Math.max(MIN_DISC_M, channelAt(place.dist, now));
    const side = spanAt(channelAt(place.deg, now), d);
    mesh.scale.set(side, side, 1);
    mesh.position.set(0, 0, -d);
  }
  applyPlace(0);

  const state = { src: null, q: null, loop: 1000, mode: 'none', lastDraw: -1e9, gen: 0, ready: false, source: null, render: null };
  let canvas = null, ctx = null, texture = null;

  function ensureTexture() {
    if (texture) return;
    canvas = createCanvas(WEAVE_PX, WEAVE_PX);
    ctx = canvas.getContext('2d');
    texture = new THREE.CanvasTexture(canvas);
    if ('colorSpace' in texture && THREE.SRGBColorSpace) texture.colorSpace = THREE.SRGBColorSpace;
    material.map = texture;
    material.needsUpdate = true;
  }

  function drawWeave(now) {
    if (!weaver || !ctx) return false;
    const phase = motion() === 'off' ? 0 : ((now % state.loop) + state.loop) % state.loop / state.loop;
    const how = weaver.draw(ctx, state.q, phase, WEAVE_PX);
    if (!how) return false;
    state.render = how;
    texture.needsUpdate = true;
    state.ready = true;
    return true;
  }

  const api = {
    mesh, material, state,
    get texture() { return texture; },
    /** Where the disc sits now (eased values): { distanceM, sizeDeg }. */
    get placement() { return { distanceM: Math.max(MIN_DISC_M, place.dist.to), sizeDeg: place.deg.to }; },
    /**
     * Any pick from loomSpirals (a { loom, params, href } wrapper or a url), the veil's picture, or null.
     * Everything that is not null is woven from Loom params (see loomPick.js).
     */
    setSource(src, now = 0) {
      state.src = src || null;
      if (!src) { state.mode = 'none'; state.ready = false; state.gen++; return; }
      ensureTexture();
      const L = loomFor(src, pick || undefined);
      state.mode = 'weave';
      state.gen++;
      state.source = L.source;
      state.q = comfortParams(L.params);
      state.loop = Math.max(400, loopMs2(state.q));
      state.lastDraw = -1e9;
      drawWeave(now);
      noteSpiral(state.source, state.render || (weaver ? weaver.render : null));
    },
    /** Move the disc to a new size and distance, eased over at least the comfort floor, never nearer than MIN_DISC_M. */
    setPlacement(deg, d, now = 0, easeMs = COMFORT.minRiseMs) {
      const ms = Math.max(COMFORT.minRiseMs, Number(easeMs) || 0);
      const dist = Math.max(MIN_DISC_M, Number(d) || MIN_DISC_M);
      const size = Math.max(1, Math.min(170, Number(deg) || 1));
      if (!mesh.visible && !(material.opacity > 0.002)) { channelSet(place.dist, dist); channelSet(place.deg, size); place.easing = false; }
      else { channelTo(place.dist, dist, now, ms); channelTo(place.deg, size, now, ms); place.easing = true; }
      applyPlace(now);
    },
    setOpacity(v) {
      const o = v > 0 ? (v < 1 ? v : 1) : 0;
      material.opacity = o;
      mesh.visible = o > 0.002 && state.ready;
    },
    /** One frame: redraw a live weave (at most ~30 a second, ~15 on the 2D fallback) and ease the placement. No allocation. */
    tick(now, dt) {
      void dt;
      if (place.easing) {
        applyPlace(now);   // the last call lands exactly on the target
        if (!channelMoving(place.dist, now) && !channelMoving(place.deg, now)) place.easing = false;
      }
      if (!mesh.visible && !(material.opacity > 0.002 && state.mode !== 'none')) return;
      if (state.mode === 'weave') {
        const gap = state.render === '2d' ? FALLBACK_FRAME_MS : WEAVE_FRAME_MS;
        if (now - state.lastDraw >= gap && (motion() !== 'off' || state.lastDraw < 0)) {
          state.lastDraw = now;
          drawWeave(now);
        }
      }
      mesh.visible = material.opacity > 0.002 && state.ready;
    },
    /** The effect is over: free the texture (the hidden mesh stays until dispose). */
    release() {
      state.gen++;
      state.src = null; state.mode = 'none'; state.ready = false;
      material.map = null;
      material.needsUpdate = true;
      if (texture) { try { texture.dispose(); } catch (e) { /* ignore */ } }
      texture = null; canvas = null; ctx = null;
      mesh.visible = false;
    },
    dispose() {
      api.release();
      if (mesh.parent) mesh.parent.remove(mesh);
      try { material.dispose(); } catch (e) { /* ignore */ }
      if (ownGeo) { try { geo.dispose(); } catch (e) { /* ignore */ } }
    },
  };
  return api;
}
