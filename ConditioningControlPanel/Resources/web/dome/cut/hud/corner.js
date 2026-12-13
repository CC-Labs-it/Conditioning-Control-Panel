/* ============================================================================
 * dome/cut/hud/corner.js - the quiet score at the video's top left corner
 * (round 8, lane FAR).
 *
 * The owner, after playing round 7 in the headset: "also add a score on the
 * HUD (top left might work, visible but not too much so that doesnt distract
 * them". In the headset nothing is glued to the head (that makes people
 * sick), so the score hangs in the room, at the TOP LEFT CORNER OF THE VIDEO,
 * just outside its rim: the number's right end a little left of the picture's
 * left edge, its top level with the picture's top. It follows the picture's
 * real place (haze/bus.js heartFaceDeg, written every frame by the sync lane's
 * light shell): a portrait video's corner is near the middle and lowered with
 * it, a landscape one's far out to the left. It hangs a little in front of the
 * picture's face (CORNER.inM), so it sits on the picture's own plane to the
 * eye and anything flying nearer covers it as a real object would.
 *
 * Quiet on purpose: thin digits (CORNER.weight), about the room's tone
 * (cut.tone, the section's neon gradient) at low strength (CORNER.base), and a
 * small tick of light when the score grows (brighter and whiter for
 * CORNER.tickS, then back). Nothing pulses on its own: no beat, no kick, no
 * breath. It shows only while the level plays, never while the owner records a
 * take (nothing is scored then), and the `ui` option sizes it as it sizes the
 * instrument at the foot (small, off).
 *
 * One draw (a kit panel, its canvas redrawn only when the number changes, the
 * tone and the tick are the material's colour and opacity).
 * ==========================================================================*/

import { scoreText, placeFacing } from './ui.js';

export const CORNER = Object.freeze({
  deg: 2.6,          // the digits' height, degrees (about the kit's hero step: read at a glance, never loud)
  padAz: 1.3,        // the number's right end this many degrees left of the picture's left edge
  padEl: 0.2,        // and its top this many under the picture's top
  inM: 0.3,          // metres in front of the picture's face
  weight: 400,       // thin digits (300 blurred into its own dark edge in the emulator at this size)
  base: 0.5,         // its strength at rest (a first look in the emulator: 0.4 was lost over the bright fog)
  tickA: 0.4,       // how much stronger for a moment when it grows
  tickS: 0.55,       // how long the tick takes to fade back
  white: 0.5,       // its colour: the tone's first end, this much toward white (legible over the fog)
  chars: 7,          // the widest number it lays out for
  multChars: 2.6,    // pass 20 (lane ROOM): room left of the number for the multiplier ("x3")
  multK: 0.62,       // its digits' height as a share of the score's
  multSteps: 12,     // the line under it moves in this many steps (each a canvas redraw, never one a frame)
  multTop: 8,        // at the top step (MULT.top) there is no next step: no line
});

/** The picture's face the seat sees before the light shell has said (haze/bus.js HEART_DEFAULT, in degrees). */
export const FACE_FALLBACK = Object.freeze({ halfAz: 15.3, halfEl: 27, el: 18, lo: -9, hi: 45 });   // round 10: at SHRINK

/**
 * Where the score hangs for a picture face (degrees: { halfAz, el, hi }, as haze/bus.js heartFaceDeg) at r metres,
 * for a panel wDeg degrees wide and hDeg high: { az, el, dist, right, top } in degrees and metres; az and el are the
 * panel's middle, right the number's right end, top its top. Pure.
 */
export function cornerPlace(face, r, wDeg, hDeg = CORNER.deg * 1.5, out = { az: 0, el: 0, dist: 0, right: 0, top: 0 }) {
  const f = face && Number.isFinite(face.halfAz) && Number.isFinite(face.hi) ? face : FACE_FALLBACK;
  const R = Number(r) > 1 ? Number(r) : 5;
  out.right = -(f.halfAz + CORNER.padAz);
  out.top = f.hi - CORNER.padEl;
  out.az = out.right - wDeg / 2;
  out.el = out.top - hDeg / 2;
  out.dist = R - CORNER.inM;
  return out;
}

/**
 * createCorner({ THREE, kit, parent, createCanvas }) -> { mesh, frame(dt, v), stats(), dispose() }. v (read, never
 * kept): { show 0..1, size (the ui option's scale, 0 hides it), score, face (degrees or null), r (metres), tone
 * (cut.tone: its `a` in linear rgb) }.
 */
export function createCorner({ THREE, kit, parent, createCanvas, renderOrder = 62 }) {
  const px = kit.textPx(CORNER.deg);
  // pass 20 (lane ROOM): the panel reaches CORNER.multChars further left for the multiplier ("x3", a thin line under it)
  const SW = Math.round(px * 0.62 * CORNER.chars), XW = Math.round(px * 0.62 * CORNER.multChars);
  const PW = SW + XW, PH = Math.round(px * 1.5);
  const panel = kit.createPanel({ THREE, createCanvas, width: PW, height: PH, background: null, name: 'cut-hud-corner', overlay: false, maxHz: 24 });
  const mesh = panel.mesh;
  mesh.renderOrder = renderOrder;
  mesh.visible = false;
  parent.add(mesh);
  // the panel's size in degrees (its canvas is laid out at kit's texels per degree at any distance)
  const wDeg = PW / px * CORNER.deg, hDeg = PH / px * CORNER.deg;
  const st = { x: 1, k: 0, drawn: -1, target: 0, tick: 0, grows: 0, place: { az: 0, el: 0, dist: 0, right: 0, top: 0 }, shown: false, alpha: 0 };
  panel.add(kit.paint({ x: 0, y: 0, w: PW, h: PH, key: '', draw: (c) => {
    // white digits (the material's colour tints them to the tone), a soft dark edge so they read over a bright fog
    kit.drawText(c, scoreText(st.drawn), PW - 4, PH / 2, { px, weight: CORNER.weight, color: '#ffffff', align: 'right',
      glow: 'rgba(10, 4, 16, 0.6)', glowBlur: px * 0.12, shadow: null, maxW: SW - 8 });
    // pass 20 (lane ROOM): the multiplier in force, small, left of the number, from x2; the way to the next step a line
    if (st.x >= 2 || st.k > 0) {
      const mx = XW * 0.5, my = PH * 0.46;
      if (st.x >= 2) kit.drawText(c, 'x' + st.x, mx, my, { px: px * CORNER.multK, weight: 600, color: '#ffffff', align: 'center',
        glow: 'rgba(10, 4, 16, 0.6)', glowBlur: px * 0.1, shadow: null, maxW: XW - 6 });
      if (st.k > 0 && c.fillRect) {
        const lw = XW * 0.6, ly = my + px * 0.42;
        c.save(); c.fillStyle = 'rgba(255, 255, 255, 0.25)'; c.fillRect(mx - lw / 2, ly, lw, Math.max(2, px * 0.05));
        c.fillStyle = 'rgba(255, 255, 255, 0.9)'; c.fillRect(mx - lw / 2, ly, lw * st.k, Math.max(2, px * 0.05)); c.restore();
      }
    }
  } }));
  const widget = panel.widgets[0];
  widget.hit = () => null;
  const col = new THREE.Color();

  function frame(dt, v) {
    const size = Math.max(0, Number(v.size) || 0);
    const show = Math.max(0, Math.min(1, Number(v.show) || 0));
    const target = Math.max(0, Math.floor(Number(v.score) || 0));
    // the tick: only when the score grows (a new run's zero just shows)
    if (target > st.target && st.target >= 0 && st.drawn >= 0) { st.tick = 1; st.grows++; }
    st.target = target;
    if (dt > 0) st.tick = Math.max(0, st.tick - dt / CORNER.tickS);
    st.alpha = show * (CORNER.base + CORNER.tickA * st.tick * st.tick);
    st.shown = size > 0 && show > 0.003;
    mesh.visible = st.shown;
    if (!st.shown) return;
    // pass 20 (lane ROOM): v.mult { x, k } (cut.mult; absent or x1 with no way made: nothing beside the number)
    const mx = v.mult ? Math.max(1, Math.floor(Number(v.mult.x) || 1)) : 1;
    const mk = v.mult && mx < CORNER.multTop ? Math.round(Math.max(0, Math.min(1, Number(v.mult.k) || 0)) * CORNER.multSteps) / CORNER.multSteps : 0;
    if (target !== st.drawn || mx !== st.x || mk !== st.k) { st.drawn = target; st.x = mx; st.k = mk; widget.set({ key: target + '|' + mx + '|' + mk }); }
    panel.update(typeof performance !== 'undefined' ? performance.now() : Date.now());   // the redraw budget only
    // where: the picture's top left corner, as it hangs now
    cornerPlace(v.face, v.r, wDeg * size, hDeg * size, st.place);
    placeFacing(mesh, st.place.az, st.place.el, st.place.dist);
    mesh.scale.setScalar(kit.scaleForDistance(st.place.dist) * size);
    // the colour: the room's tone, toward white by CORNER.white, and whiter for a moment on the tick
    const a = (v.tone && v.tone.a) || { r: 1, g: 0.41, b: 0.71 };
    const w = CORNER.white + (1 - CORNER.white) * 0.5 * st.tick;
    col.setRGB(a.r + (1 - a.r) * w, a.g + (1 - a.g) * w, a.b + (1 - a.b) * w);
    panel.material.color.copy(col);
    panel.material.opacity = Math.min(1, st.alpha);
  }

  return {
    mesh, panel, frame,
    stats() {
      const p = st.place;
      return { visible: st.shown, draws: st.shown ? 1 : 0, shown: st.drawn, grows: st.grows, tick: Math.round(st.tick * 100) / 100,
        alpha: Math.round(st.alpha * 100) / 100, place: { az: +p.az.toFixed(2), el: +p.el.toFixed(2), dist: +p.dist.toFixed(2), right: +p.right.toFixed(2), top: +p.top.toFixed(2) },
        panelDraws: panel.draws, mult: st.x, multK: st.k };
    },
    dispose() { if (mesh.parent) mesh.parent.remove(mesh); panel.dispose(); },
  };
}
