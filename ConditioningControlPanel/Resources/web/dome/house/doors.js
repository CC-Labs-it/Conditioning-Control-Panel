/* ============================================================================
 * dome/house/doors.js - the house's own screens in the headset (lane HOUSE):
 * the doors, the watch choice and the niche list, drawn as the approved mockup
 * (C:/wt-vr-kit/dome/mockup-doors/index.html) draws them, in the DtRH headset
 * UI kit (dtrh/engine/xr/ui/, imported by the caller and handed in).
 *
 *   doors   the title, "look at a door, press the trigger", the niche row (the
 *           niche in force and "change"), two arched doors, Watch and Play, each
 *           with a real Scrolller picture, and the Y line
 *   watch   its title and sub line, two cards, Drift and A session, the Y line
 *           and "back to the doors"
 *   niche   "pick your niche", its sub line, the seven niches with the dome's
 *           own blurbs (dome/presets list()), the one in force lit, the Y line
 * Every word is the contract's COPY, verbatim. One canvas quad per screen for
 * what never changes; a door, a card, the niche row, a niche, back and the Y
 * line are kit buttons on that quad whose art is on small quads of their own,
 * at rest and lit (ownquads.js, lane DOORS), so the trigger (the kit's ray
 * targets) and the flat page's mouse press the same widget and lighting one
 * never redraws the screen. Looking at a door lights it violet, lifts it and
 * fills the line under it.
 *
 * The panels hang in the field group (the body: never the world, so neither the
 * tilt nor the turn moves them), straight ahead where the cut picker stands.
 *
 * Lane LINKDOOR (owner 2026-12-10, "a button over the two doors to link the VR and show the code"): a band between
 * the niche row and the doors holds the headset's link state, the first thing a player sees: 'offer' draws the button
 * "Link with the CCP app" (house/link.js LINK_COPY), 'linked' a small quiet mark, null nothing (before the website
 * answered, or a page with nothing to link to). setLink(state) changes it on its own quad, never a redraw of the screen.
 *
 * mountDoors({ THREE, kit, xr, field, canvasFn, yLine, presets, on }) -> { show(screen),
 *   screen, frame(dt), setPicture(i, src), refresh(), setLink(state), panels(), where(what, i), dispose() }
 * on = { door(name), watch(name), backToDoors(), niche(id), nicheOpen(), link() }.
 * yLine(panel, x, y, w, h) draws the Y line (the help lane's helper, or the house's stand-in).
 * ==========================================================================*/

import { COPY } from './contract.js';
import { createOwnQuads } from './ownquads.js';
import { LINK_COPY } from './link.js';

export const LOOK = Object.freeze({
  panelFill: 'rgba(24, 17, 44, 0.93)', edge: '#e2589e', edgeGlow: 'rgba(226, 88, 158, 0.35)',
  doorRing: 'rgba(226, 88, 158, 0.55)', violet: '#a77bff', violetGlow: 'rgba(167, 123, 255, 0.55)',
  pink: '#ff6fb5', ink: '#ffffff', line: '#eadcf2', sub: '#e8dcef', lede: '#ffd6ea', mute: '#d8c8e2',
  pillOn: ['#c94fa6', '#9a3f9d'], shade: 'rgba(14, 8, 26, 0.95)', nicheBg: 'rgba(40, 25, 64, 0.6)', nicheOn: 'rgba(120, 40, 110, 0.55)',
});
export const PLACE = Object.freeze({
  // the doors and the watch screen are drawn twice the kit's legible size (scale), so the pair of doors is clearly wider
  // than the video picker (2100 px at 1.45 m) and each door's line reads at headset distance, as in the approved mockup;
  // centred at eye height for a seated player
  doors: { az: 0, el: 0, d: 1.45, scale: 2 },
  watch: { az: 0, el: 0, d: 1.45, scale: 2 },
  niche: { az: 0, el: 2, d: 1.35 },
  fadeS: 0.3,
  linkBand: 150,   // lane LINKDOOR: the doors screen's band between the niche row and the doors (canvas px)
  linkStates: Object.freeze([null, 'offer', 'linked']),
  ringS: 0.9,
  renderOrder: 1012,
});

/** Lane GIFDOORS: a door's picture quad: just under the door's art quads (ownquads.js sits at +0.5 and z 0.0003), its
 *  outline mask's long side in pixels. */
export const PICQ = Object.freeze({ order: 0.25, z: 0.00015, maskPx: 256 });

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);
const smooth = (u) => { const x = clamp01(u); return x * x * (3 - 2 * x); };

/** Words of text into lines no wider than maxW at the font in force (ctx.font set by the caller). Pure but for ctx. */
export function wrapLines(ctx, text, maxW) {
  const words = String(text || '').split(/\s+/).filter(Boolean);
  const out = [];
  let line = '';
  for (const w of words) {
    const next = line ? line + ' ' + w : w;
    if (line && ctx.measureText(next).width > maxW) { out.push(line); line = w; } else line = next;
  }
  if (line) out.push(line);
  return out;
}

/** The arched door outline (round top, small round bottom corners) or a rounded card. */
function shapePath(c, x, y, w, h, arch, r) {
  c.beginPath();
  if (arch) {
    const R = w / 2;
    c.moveTo(x, y + R);
    c.arc(x + R, y + R, R, Math.PI, 0);
    c.lineTo(x + w, y + h - r);
    c.arcTo(x + w, y + h, x + w - r, y + h, r);
    c.lineTo(x + r, y + h);
    c.arcTo(x, y + h, x, y + h - r, r);
    c.closePath();
    return;
  }
  c.moveTo(x + r, y);
  c.lineTo(x + w - r, y);
  c.arcTo(x + w, y, x + w, y + r, r);
  c.lineTo(x + w, y + h - r);
  c.arcTo(x + w, y + h, x + w - r, y + h, r);
  c.lineTo(x + r, y + h);
  c.arcTo(x, y + h, x, y + h - r, r);
  c.lineTo(x, y + r);
  c.arcTo(x, y, x + r, y, r);
  c.closePath();
}

export function mountDoors({ THREE, kit, xr, field, canvasFn = null, yLine = null, presets = null, on = {}, renderOrder = PLACE.renderOrder, upload = null } = {}) {
  const { createPanel, button, paint, textPx, CSS_PX, drawText, fontOf } = kit;
  const mk = canvasFn || ((w, h) => { const c = document.createElement('canvas'); c.width = w; c.height = h; return c; });
  const root = new THREE.Group();
  root.name = 'house-doors';
  field.add(root);
  const hoverT = new Map();                // a door or card button -> 0..1 of its look line
  const call = (fn, ...a) => { if (typeof fn === 'function') { try { fn(...a); } catch (e) { /* a handler never breaks the panel */ } } };
  const clear = { bg: 'rgba(0, 0, 0, 0)', ring: 'rgba(0, 0, 0, 0)', hoverBg: 'rgba(0, 0, 0, 0)', hoverRing: 'rgba(0, 0, 0, 0)' };
  const YH = Math.round(textPx('body') * 1.3);
  const own = createOwnQuads({ THREE, createCanvas: mk, upload });

  // ---- the look line's fill: a small quad on the panel's own quad, scaled across as the door is looked at ----
  // Polish round (lane DOME, the owner's tearing): drawing the fill into the canvas redrew and re-uploaded the whole
  // screen (2100 x 1347, with mipmaps) every frame for 0.9 s whenever a ray crossed a door; the emulator counted 35
  // such uploads in 10 s of pointer sweeps. The quad wears the same violet over the painted track (lane DOORS: the
  // door's glow and edge are its own lit quad, so the canvas no longer redraws at all). lookBar(panel) -> { at(x, y, w, h), set(t,
  // opacity), mesh }; x, y, w, h in the panel's canvas pixels, as the painter knows them.
  const bars = new Map();   // a door or card button -> its look bar
  function lookBar(panel) {
    const mat = new THREE.MeshBasicMaterial({ color: LOOK.violet, transparent: true, depthWrite: false, depthTest: false, toneMapped: false });
    const mesh = new THREE.Mesh(new THREE.PlaneGeometry(1, 1), mat);
    mesh.name = 'house-door-look';
    mesh.renderOrder = (panel.mesh.renderOrder || 0) + 1;
    mesh.visible = false;
    panel.mesh.add(mesh);
    const box = { x: 0, y: 0, w: 0, h: 0, known: false };
    return {
      mesh,
      at(x, y, w, h) { box.x = x; box.y = y; box.w = w; box.h = h; box.known = true; },
      set(t, opacity) {
        const on = box.known && t > 0.001 && opacity > 0.001;
        mesh.visible = on;
        if (!on) return;
        const kx = panel.widthM / panel.width, ky = panel.heightM / panel.height;
        const fw = box.w * t;
        mesh.scale.set(Math.max(1e-4, fw * kx), box.h * ky, 1);
        mesh.position.set((box.x + fw / 2 - panel.width / 2) * kx, (panel.height / 2 - (box.y + box.h / 2)) * ky, 0.0005);
        if (mat.opacity !== opacity) mat.opacity = opacity;
      },
      dispose() { if (mesh.parent) mesh.parent.remove(mesh); mesh.geometry.dispose(); mat.dispose(); },
    };
  }

  // ---- a door or a card: an invisible kit button, its art on quads of its own (ownquads.js) ----
  // Lane DOORS (pass 15): the art used to be painted into the screen's canvas, so a door that lit drew and uploaded
  // the whole 2100 x 1347 screen; now the door at rest and the door lit are two small pictures, and the lit one is
  // raised by the lift, the same picture the screen drew lifted
  const LIFT = Math.round(12 * CSS_PX / 2);
  function doorArt({ x, y, w, h, arch, pic, name, line, bar }) {
    return (c, hot) => {
      const yy = y;
      const r = arch ? 26 : 38;
      // the glow round a lit door (lane GIFDOORS: the inside is left clear, the door's picture is its own quad behind
      // this one, picQuad below, so a picture that arrives or a GIF that plays never draws this art again)
      if (hot) {
        c.save();
        c.shadowColor = LOOK.violetGlow;
        c.shadowBlur = 60;
        shapePath(c, x, yy, w, h, arch, r);
        c.fillStyle = 'rgba(20, 12, 34, 1)';
        c.fill();
        c.restore();
        c.save();
        c.globalCompositeOperation = 'destination-out';
        shapePath(c, x, yy, w, h, arch, r);
        c.fillStyle = '#000';
        c.fill();
        c.restore();
      }
      c.save();
      shapePath(c, x, yy, w, h, arch, r);
      c.clip();
      const g = c.createLinearGradient(0, yy, 0, yy + h);
      g.addColorStop(0, 'rgba(14, 8, 26, 0)');
      g.addColorStop(0.4, 'rgba(14, 8, 26, 0)');
      g.addColorStop(0.78, LOOK.shade);
      g.addColorStop(1, LOOK.shade);
      c.fillStyle = g;
      c.fillRect(x, yy, w, h);
      c.restore();
      // the words: the name, then its line wrapped under it, at the foot of the door
      const namePx = Math.round(textPx('title') * 1.15), linePx = Math.round(textPx('small') * 0.92);
      c.save();
      c.font = fontOf(linePx, 500);
      const lines = wrapLines(c, line, w - 70);
      c.restore();
      const lineH = Math.round(linePx * 1.3);
      const foot = yy + h - 42;
      const firstLine = foot - (lines.length - 1) * lineH - lineH / 2;
      lines.forEach((t, i) => drawText(c, t, x + w / 2, firstLine + i * lineH, { px: linePx, weight: 500, color: LOOK.line, align: 'center', maxW: w - 50 }));
      drawText(c, name, x + w / 2, firstLine - lineH / 2 - namePx * 0.62, { px: namePx, weight: 800, color: LOOK.ink, align: 'center', maxW: w - 40 });
      // the look line's track (its violet fill is the look bar's quad)
      c.fillStyle = 'rgba(255, 255, 255, 0.15)';
      c.fillRect(bar.x, yy + h - 16, bar.w, 6);
      // the edge
      c.save();
      shapePath(c, x, yy, w, h, arch, r);
      c.lineWidth = 2 * CSS_PX;
      c.strokeStyle = hot ? LOOK.violet : LOOK.doorRing;
      c.stroke();
      c.restore();
    };
  }
  const doorItems = [];   // by picture: the Watch door, the Play door, the Drift card, the session card
  const picQuads = [];    // lane GIFDOORS: the same four, each picture's own quad (picQuad below)
  const counts = { pictureSets: 0 };
  function addDoor(panel, { x, y, w, h, arch, pic, name, line, onPress }) {
    const b = panel.add(button({ x, y, w, h, label: '', radius: 0, ...clear, onPress }));
    const look = lookBar(panel);
    // the fill shows only while the door is looked at, so lit and lifted: its box is where the lifted door draws the track
    const bar = { x: x + w * 0.12, y: y + h - 16 - LIFT, w: w * 0.76 };
    look.at(bar.x, bar.y, bar.w, 6);
    bars.set(b, look);
    doorItems[pic] = own.add(panel, { x, y, w, h, pad: 64, lift: LIFT, hot: () => !!(b.state.hover || b.state.pressed),
      art: doorArt({ x, y, w, h, arch, pic, name, line, bar }) });
    picQuads[pic] = picQuad(panel, { x, y, w, h, arch, r: arch ? 26 : 38, item: doorItems[pic] });
    return { b };
  }

  // ---- lane GIFDOORS: each door's picture on a quad of its own, inside the door's frame, behind its art ----
  // The owner's headset showed the same spiral on both doors: they took stills only. A door now wears a playing GIF
  // or a still (house/doorPics.js picks and loads them); the GIF's frames go to this quad's texture alone, never into
  // the door's art or the screen's canvas (a panel redraw every frame brought the menu tearing back). The quad is
  // clipped to the door's outline by a small mask (alphaMap) drawn once per outline, sits just under the door's art
  // quads (the art's shade, words and edge lie over it) and rises with the lit door.
  const masks = new Map();
  function maskOf(arch, w, h, r) {
    const key = arch + ':' + w + 'x' + h;
    if (masks.has(key)) return masks.get(key);
    const k = PICQ.maskPx / Math.max(w, h);
    const cw = Math.max(2, Math.round(w * k)), ch = Math.max(2, Math.round(h * k));
    const c = mk(cw, ch);
    const g = c.getContext('2d');
    // opaque black round a white outline: the alpha map reads one colour channel, so the edge's softness is in it
    g.fillStyle = '#000';
    g.fillRect(0, 0, cw, ch);
    g.save();
    if (g.scale) g.scale(cw / w, ch / h);
    shapePath(g, 0, 0, w, h, arch, r);
    g.fillStyle = '#fff';
    g.fill();
    g.restore();
    const tex = new THREE.CanvasTexture(c);
    tex.generateMipmaps = false;
    if (THREE.LinearFilter != null) { tex.minFilter = THREE.LinearFilter; tex.magFilter = THREE.LinearFilter; }
    masks.set(key, tex);
    // not sent ahead: the doors show on the flat page from the load, so this small mask is on the GPU long before a headset
    return tex;
  }
  // the picture a door shows before its own arrives: the door's dark fill, as the art used to paint it
  let blank = null;
  function blankTex() {
    if (blank) return blank;
    const c = mk(2, 2);
    const g = c.getContext('2d');
    g.fillStyle = 'rgb(20, 12, 34)';
    g.fillRect(0, 0, 2, 2);
    blank = new THREE.CanvasTexture(c);
    if (THREE.SRGBColorSpace) blank.colorSpace = THREE.SRGBColorSpace;
    blank.generateMipmaps = false;
    return blank;
  }
  function picQuad(panel, { x, y, w, h, arch, r, item }) {
    const kx = panel.widthM / panel.width;
    const mat = new THREE.MeshBasicMaterial({ map: blankTex(), alphaMap: maskOf(arch, w, h, r), transparent: true, depthWrite: false,
      depthTest: !!(panel.material && panel.material.depthTest), toneMapped: false, opacity: panel.opacity });
    const mesh = new THREE.Mesh(new THREE.PlaneGeometry(w * kx, h * kx), mat);
    mesh.name = 'house-door-picture';
    const x0 = ((x + w / 2) / panel.width - 0.5) * panel.widthM, y0 = (0.5 - (y + h / 2) / panel.height) * panel.heightM;
    mesh.position.set(x0, y0, PICQ.z);
    mesh.renderOrder = (panel.mesh.renderOrder || 0) + PICQ.order;
    mesh.raycast = () => {};
    mesh.visible = false;
    panel.mesh.add(mesh);
    return { panel, mesh, mat, w, h, item, x0, y0, lift: LIFT * kx, src: null };
  }
  /** The window of a picture's texture that covers the door (the art's old cover fit), as repeat and offset. */
  function cover(q, src) {
    const tex = src.tex;
    const win = Array.isArray(src.crop) && src.crop.length === 4 ? src.crop : [0, 0, 1, 1];
    const a = Number(src.innerAspect || src.aspect) || 1, A = q.w / q.h;
    let rx = win[2], ry = win[3], ox = win[0], oy = win[1];
    if (a > A) { const k = A / a; ox += (rx - rx * k) / 2; rx *= k; } else { const k = a / A; oy += (ry - ry * k) / 2; ry *= k; }
    if (tex.repeat && typeof tex.repeat.set === 'function') tex.repeat.set(rx, ry);
    if (tex.offset && typeof tex.offset.set === 'function') tex.offset.set(ox, oy);
    return [ox, oy, rx, ry];
  }
  function setPicture(i, src) {
    const q = picQuads[i];
    if (!q) return false;
    const next = src && src.tex ? src : null;
    if (next === q.src) return false;
    q.src = next;
    q.window = next ? cover(q, next) : null;
    q.mat.map = next ? next.tex : blankTex();
    if (next && upload) { try { upload(next.tex); } catch (e) { /* uploaded on first use */ } }
    counts.pictureSets++;
    return true;
  }
  function placePictures() {
    for (const q of picQuads) {
      if (!q) continue;
      const rest = q.item && q.item.pics[0], lit = q.item && q.item.pics[1];
      // shown once its door's art is (never a picture without its frame); risen with the lit door
      q.mesh.visible = !!(rest && rest.ready);
      const up = lit && lit.mesh.visible ? q.lift : 0;
      if (q.mesh.position.y !== q.y0 + up) q.mesh.position.set(q.x0, q.y0 + up, PICQ.z);
      const op = q.panel.opacity;
      if (q.mat.opacity !== op) q.mat.opacity = op;
    }
  }

  // ---- the doors screen ----
  const DW = 2100, PAD = 40;
  const logoPx = textPx('hero'), subPx = textPx('small');
  const doorW = 600, doorH = 820, doorGap = 140, doorsTop = 350;
  const yTop = doorsTop + doorH + 50;
  const DH = yTop + YH + PAD;
  // lane LINKDOOR: the doors screen alone is taller by the link band (the watch screen keeps its size)
  const doorsTopD = doorsTop + PLACE.linkBand, yTopD = yTop + PLACE.linkBand, DHD = DH + PLACE.linkBand;
  const doorsP = createPanel({ THREE, createCanvas: mk, width: DW, height: DHD, background: null, name: 'house-doors', renderOrder });
  doorsP.add(paint({ x: 0, y: 0, w: DW, h: 220, key: 'doors-head', draw: (c) => {
    drawText(c, COPY.title, DW / 2, 80, { px: logoPx, weight: 800, color: LOOK.ink, align: 'center', glow: LOOK.pink, glowBlur: 36, letterSpacing: 0.06 });
    drawText(c, COPY.doorsSub, DW / 2, 172, { px: subPx, weight: 500, color: LOOK.sub, align: 'center', maxW: DW - PAD * 2 });
  } })).hit = () => null;
  // the niche row: "niche <the niche> change", one press opens the list
  const nicheName = () => (presets && presets.preset ? presets.preset.name || presets.preset.id : '');
  const rowPx = Math.round(textPx('small') * 1.05), rowBold = Math.round(textPx('body') * 0.95);
  const rowH = Math.round(textPx('body') * 1.35), rowW = 760, rowX = (DW - rowW) / 2, rowY = 228;
  const nicheBtn = doorsP.add(button({ x: rowX, y: rowY, w: rowW, h: rowH, label: '', radius: 999, ...clear, onPress: () => call(on.nicheOpen) }));
  const rowItem = own.add(doorsP, { x: rowX, y: rowY, w: rowW, h: rowH, pad: 44, hot: () => !!(nicheBtn.state.hover || nicheBtn.state.pressed), art: (c, hot) => {
    c.save();
    shapePath(c, rowX, rowY, rowW, rowH, false, rowH / 2);
    c.shadowColor = hot ? LOOK.violetGlow : 'rgba(0, 0, 0, 0)';
    c.shadowBlur = hot ? 40 : 0;
    c.fillStyle = 'rgba(24, 17, 44, 0.85)';
    c.fill();
    c.shadowBlur = 0;
    c.lineWidth = 1.5 * CSS_PX;
    c.strokeStyle = hot ? LOOK.violet : 'rgba(226, 88, 158, 0.7)';
    c.stroke();
    c.restore();
    // left: "niche", the niche in bold; right: the "change" pill
    const cy = rowY + rowH / 2;
    c.save(); c.font = fontOf(rowPx, 500); const w1 = c.measureText(COPY.nicheRow).width; c.font = fontOf(rowBold, 800); const w2 = c.measureText(nicheName()).width; c.font = fontOf(rowPx, 700); const w3 = c.measureText(COPY.nicheChange).width; c.restore();
    const pillW = w3 + 60, gap = 26, total = w1 + gap + w2 + gap + pillW;
    let x = rowX + (rowW - total) / 2;
    drawText(c, COPY.nicheRow, x, cy, { px: rowPx, weight: 500, color: LOOK.sub });
    x += w1 + gap;
    drawText(c, nicheName(), x, cy, { px: rowBold, weight: 800, color: LOOK.ink });
    x += w2 + gap;
    c.save();
    shapePath(c, x, cy - rowH * 0.34, pillW, rowH * 0.68, false, rowH * 0.34);
    const g = c.createLinearGradient(0, cy - rowH * 0.34, 0, cy + rowH * 0.34);
    g.addColorStop(0, LOOK.pillOn[0]); g.addColorStop(1, LOOK.pillOn[1]);
    c.fillStyle = g; c.fill();
    c.restore();
    drawText(c, COPY.nicheChange, x + pillW / 2, cy, { px: rowPx, weight: 700, color: LOOK.ink, align: 'center' });
  } });
  // ---- lane LINKDOOR: the link band, between the niche row and the doors ----
  let linkState = null;
  const linkW = 1000, linkH = 104, linkX = (DW - linkW) / 2, linkY = rowY + rowH + Math.round((doorsTopD - rowY - rowH - linkH) / 2);
  const linkBtn = doorsP.add(button({ x: linkX, y: linkY, w: linkW, h: linkH, label: '', radius: 999, ...clear, visible: false, onPress: () => call(on.link) }));
  const linkPx = Math.round(textPx('body') * 1.05), markPx = Math.round(textPx('small') * 0.95);
  const linkItem = own.add(doorsP, { x: linkX, y: linkY, w: linkW, h: linkH, pad: 48, hot: () => linkState === 'offer' && !!(linkBtn.state.hover || linkBtn.state.pressed), art: (c, hot) => {
    const cy = linkY + linkH / 2;
    if (linkState === 'linked') {
      // the quiet mark: a small violet dot and the words, no plate, nothing to press
      c.save(); c.font = fontOf(markPx, 600); const tw = c.measureText(LINK_COPY.linkedMark).width; c.restore();
      const x0 = linkX + (linkW - tw - 34) / 2;
      c.save(); c.beginPath(); c.arc(x0 + 8, cy, 8, 0, Math.PI * 2); c.fillStyle = LOOK.violet; c.fill(); c.restore();
      drawText(c, LINK_COPY.linkedMark, x0 + 34, cy, { px: markPx, weight: 600, color: LOOK.mute });
      return;
    }
    if (linkState !== 'offer') return;
    // the button: the house's pink pill (the niche row's "change" pill), calm, with two linked rings drawn before the words
    c.save();
    shapePath(c, linkX, linkY, linkW, linkH, false, linkH / 2);
    c.shadowColor = hot ? LOOK.violetGlow : LOOK.edgeGlow;
    c.shadowBlur = hot ? 50 : 26;
    const g = c.createLinearGradient(0, linkY, 0, linkY + linkH);
    g.addColorStop(0, LOOK.pillOn[0]); g.addColorStop(1, LOOK.pillOn[1]);
    c.fillStyle = g; c.fill();
    c.shadowBlur = 0;
    c.lineWidth = 1.5 * CSS_PX;
    c.strokeStyle = hot ? LOOK.violet : 'rgba(255, 214, 234, 0.75)';
    c.stroke();
    c.restore();
    c.save(); c.font = fontOf(linkPx, 800); const tw = c.measureText(LINK_COPY.button).width; c.restore();
    const ringW = 30, ringH = 20, glyphW = ringW * 1.6, gap = 22;
    const x0 = linkX + (linkW - glyphW - gap - tw) / 2;
    c.save();
    c.lineWidth = 5; c.strokeStyle = LOOK.ink;
    shapePath(c, x0, cy - ringH / 2 - 5, ringW, ringH, false, ringH / 2); c.stroke();
    shapePath(c, x0 + ringW * 0.6, cy - ringH / 2 + 5, ringW, ringH, false, ringH / 2); c.stroke();
    c.restore();
    drawText(c, LINK_COPY.button, x0 + glyphW + gap, cy, { px: linkPx, weight: 800, color: LOOK.ink, maxW: linkW - glyphW - gap - 60 });
  } });
  function setLink(state) {
    const s = PLACE.linkStates.includes(state) ? state : null;
    if (s === linkState) return false;
    linkState = s;
    linkBtn.set({ visible: s === 'offer' });
    own.stale(linkItem);
    return true;
  }

  const dx0 = (DW - doorW * 2 - doorGap) / 2;
  const watchDoor = addDoor(doorsP, { x: dx0, y: doorsTopD, w: doorW, h: doorH, arch: true, pic: 0, name: COPY.doors.watch.name, line: COPY.doors.watch.line, onPress: () => call(on.door, 'watch') });
  const playDoor = addDoor(doorsP, { x: dx0 + doorW + doorGap, y: doorsTopD, w: doorW, h: doorH, arch: true, pic: 1, name: COPY.doors.play.name, line: COPY.doors.play.line, onPress: () => call(on.door, 'play') });
  const doorsY = yLine ? yLine(doorsP, PAD + 300, yTopD, DW - (PAD + 300) * 2, YH) : null;
  const ownY = (panel, r) => { const wd = r && r.widget ? r.widget : r; if (wd && wd.kind === 'yline') own.widget(panel, wd, 36); };
  ownY(doorsP, doorsY);

  // ---- the watch screen ----
  const watchP = createPanel({ THREE, createCanvas: mk, width: DW, height: DH, background: null, name: 'house-watch', renderOrder });
  watchP.add(paint({ x: 0, y: 0, w: DW, h: 220, key: 'watch-head', draw: (c) => {
    drawText(c, COPY.watchTitle, DW / 2, 80, { px: logoPx, weight: 800, color: LOOK.ink, align: 'center', glow: LOOK.pink, glowBlur: 36, letterSpacing: 0.06 });
    drawText(c, COPY.watchSub, DW / 2, 172, { px: subPx, weight: 500, color: LOOK.sub, align: 'center', maxW: DW - PAD * 2 });
  } })).hit = () => null;
  const optW = 580, optH = 820, wx0 = (DW - optW * 2 - doorGap) / 2;
  const driftCard = addDoor(watchP, { x: wx0, y: doorsTop - 40, w: optW, h: optH, arch: false, pic: 2, name: COPY.watch.drift.name, line: COPY.watch.drift.line, onPress: () => call(on.watch, 'drift') });
  const sessionCard = addDoor(watchP, { x: wx0 + optW + doorGap, y: doorsTop - 40, w: optW, h: optH, arch: false, pic: 3, name: COPY.watch.session.name, line: COPY.watch.session.line, onPress: () => call(on.watch, 'session') });
  const backW = Math.round(textPx('small') * 11);
  const backBtn = watchP.add(button({ x: PAD, y: yTop, w: backW, h: YH, size: 'small', label: COPY.backToDoors, onPress: () => call(on.backToDoors) }));
  own.widget(watchP, backBtn, 16);
  const watchY = yLine ? yLine(watchP, PAD + backW + 60, yTop, DW - (PAD + backW + 60) * 2, YH) : null;
  ownY(watchP, watchY);

  // ---- the niche list ----
  const NW = 1700, NP = 60, colGap = 30, rowGap = 24, cellH = 170;
  const gridTop = 220, cols = 2, colW = Math.floor((NW - NP * 2 - colGap) / cols);
  const ids = presets && typeof presets.list === 'function' ? presets.list() : [];
  const rows = Math.ceil(ids.length / cols);
  const nyTop = gridTop + rows * cellH + Math.max(0, rows - 1) * rowGap + 36;
  const NH = nyTop + YH + 50;
  const nicheP = createPanel({ THREE, createCanvas: mk, width: NW, height: NH, background: null, name: 'house-niche', renderOrder: renderOrder + 2 });
  nicheP.add(paint({ x: 0, y: 0, w: NW, h: NH, key: 'niche-plate', draw: (c) => {
    c.save();
    shapePath(c, 6, 6, NW - 12, NH - 12, false, 38);
    c.shadowColor = LOOK.edgeGlow; c.shadowBlur = 40;
    c.fillStyle = LOOK.panelFill; c.fill();
    c.shadowBlur = 0; c.lineWidth = 2 * CSS_PX; c.strokeStyle = LOOK.edge; c.stroke();
    c.restore();
    drawText(c, COPY.nicheTitle, NW / 2, 82, { px: textPx('title'), weight: 800, color: LOOK.ink, align: 'center', glow: 'rgba(255, 111, 181, 0.6)', glowBlur: 24 });
    drawText(c, COPY.nicheSub, NW / 2, 160, { px: textPx('small'), weight: 500, color: LOOK.lede, align: 'center', maxW: NW - NP * 2 });
  } })).hit = () => null;
  const cells = ids.map((p, i) => {
    const x = NP + (i % cols) * (colW + colGap), y = gridTop + Math.floor(i / cols) * (cellH + rowGap);
    const b = nicheP.add(button({ x, y, w: colW, h: cellH, label: '', radius: 0, ...clear, onPress: () => call(on.niche, p.id) }));
    const item = own.add(nicheP, { x, y, w: colW, h: cellH, pad: 8, hot: () => !!(b.state.hover || b.state.pressed), art: (c, hot) => {
      const lit = presets && presets.preset && presets.preset.id === p.id;
      c.save();
      shapePath(c, x, y, colW, cellH, false, 26);
      c.fillStyle = lit ? LOOK.nicheOn : LOOK.nicheBg; c.fill();
      c.lineWidth = (lit ? 2 : 1.2) * CSS_PX;
      c.strokeStyle = hot ? LOOK.violet : lit ? '#f08ac6' : 'rgba(226, 88, 158, 0.55)';
      c.stroke();
      c.restore();
      drawText(c, p.name || p.id, x + 30, y + 46, { px: Math.round(textPx('body') * 0.95), weight: 800, color: LOOK.ink, maxW: colW - 60 });
      const bp = Math.round(textPx('small') * 0.8);
      c.save(); c.font = fontOf(bp, 500); const lines = wrapLines(c, p.blurb || '', colW - 60).slice(0, 2); c.restore();
      lines.forEach((t, k) => drawText(c, t, x + 30, y + 100 + k * Math.round(bp * 1.3), { px: bp, weight: 500, color: LOOK.mute, maxW: colW - 60 }));
    } });
    return { id: p.id, b, item };
  });
  const nicheY = yLine ? yLine(nicheP, NP + 200, nyTop, NW - (NP + 200) * 2, YH) : null;
  ownY(nicheP, nicheY);

  // ---- placing, showing ----
  const all = [doorsP, watchP, nicheP];
  const grow = (p, k) => { const sc = p.mesh.scale; sc.set(sc.x * k, sc.y * k, sc.z * k); };
  doorsP.placeAt({ az: PLACE.doors.az, el: PLACE.doors.el, distanceM: PLACE.doors.d });
  grow(doorsP, PLACE.doors.scale || 1);
  watchP.placeAt({ az: PLACE.watch.az, el: PLACE.watch.el, distanceM: PLACE.watch.d });
  grow(watchP, PLACE.watch.scale || 1);
  nicheP.placeAt({ az: PLACE.niche.az, el: PLACE.niche.el, distanceM: PLACE.niche.d });
  const shown = new Map(all.map((p) => [p, { want: false, a: 0 }]));
  for (const p of all) { p.setOpacity(0); root.add(p.mesh); p.bindRays(xr); own.screen(p); }
  const byScreen = { doors: doorsP, watch: watchP, niche: nicheP };
  let screen = null;
  const looked = [watchDoor.b, playDoor.b, driftCard.b, sessionCard.b];

  function show(s) {
    screen = byScreen[s] ? s : null;
    for (const p of all) shown.get(p).want = p === byScreen[screen];
  }

  function frame(dt) {
    const s = Math.max(0, Math.min(0.1, Number(dt) || 0));
    const now = typeof performance !== 'undefined' ? performance.now() : 0;
    for (const b of looked) {
      const was = hoverT.get(b) || 0;
      const to = b.state.hover ? Math.min(1, was + s / PLACE.ringS) : 0;
      if (to !== was) hoverT.set(b, to);
      // the fill is its quad (lookBar), never a redraw of the screen
      const bar = bars.get(b);
      if (bar && b.panel) bar.set(to, b.panel.mesh.visible ? b.panel.opacity : 0);
    }
    for (const p of all) {
      const st = shown.get(p);
      const to = st.want ? 1 : 0;
      if (st.a !== to) { st.a = clamp01(st.a + (to ? 1 : -1) * s / PLACE.fadeS); p.setOpacity(smooth(st.a)); }
    }
    // lane DOORS: the screens' pictures and their items' quads, drawn and sent to the GPU here, before render() begins,
    // a few a frame (ownquads.js); a door that lights shows its own lit quad, never a redraw of the screen
    own.frame(now, (p) => shown.get(p).want || p.mesh.visible);
    placePictures();
  }

  function widgetOf(what, i) {
    const map = { watch: [doorsP, watchDoor.b], play: [doorsP, playDoor.b], niche: [doorsP, nicheBtn], link: [doorsP, linkBtn], drift: [watchP, driftCard.b], session: [watchP, sessionCard.b],
      back: [watchP, backBtn], cell: [nicheP, cells[i] && cells[i].b],
      y: [byScreen[screen] || doorsP, (screen === 'watch' ? watchY : screen === 'niche' ? nicheY : doorsY)] };
    const [p, w0] = map[what] || [];
    const w = w0 && w0.widget ? w0.widget : w0;
    return p && w ? [p, w] : null;
  }

  return {
    show,
    get screen() { return screen; },
    frame,
    /** Lane GIFDOORS: picture i (0 the Watch door, 1 the Play door, 2 the Drift card, 3 the session card) wears src,
     *  { tex, aspect, crop?, innerAspect? } (a still or a GIF of feed/media.js), or null for the door's dark fill. Only
     *  that door's picture quad changes: no art is drawn again. The caller owns src (and disposes it). */
    setPicture,
    /** Which screen picture i is on: 'doors' or 'watch'. */
    screenOf: (i) => (i < 2 ? 'doors' : 'watch'),
    get pictures() { return picQuads.filter((q) => q && q.src).length; },
    /** Probes and tests: each picture quad as it stands. */
    pictureQuads: () => picQuads.map((q) => ({ mesh: q.mesh, src: q.src, window: q.window, visible: q.mesh.visible })),
    /** The niche in force changed: the row and the list follow it. */
    refresh() { own.stale([rowItem, ...cells.map((c) => c.item)]); },
    /** Lane LINKDOOR: the band over the doors: 'offer' (the link button), 'linked' (the quiet mark) or null. */
    setLink,
    get link() { return linkState; },
    panels: () => all.filter((p) => shown.get(p).want),
    /** Probes: a widget's centre in the panel's local metres, for where() in main.js. */
    widget: widgetOf,
    state: () => ({ screen, alpha: Object.fromEntries(all.map((p) => [p.name, +shown.get(p).a.toFixed(2)])), pictures: picQuads.filter((q) => q && q.src).length,
      niche: presets && presets.preset ? presets.preset.id : null, yLine: !!(doorsY || watchY || nicheY), own: own.stats(), link: linkState,
      pictureSets: counts.pictureSets }),
    /** Probes and tests: how far each look bar is filled (0..1) and whether it shows. */
    looks: () => looked.map((b) => ({ t: +(hoverT.get(b) || 0).toFixed(3), shown: !!(bars.get(b) && bars.get(b).mesh.visible) })),
    dispose() {
      for (const bar of bars.values()) bar.dispose();
      own.dispose();
      for (const q of picQuads) { if (!q) continue; if (q.mesh.parent) q.mesh.parent.remove(q.mesh); q.mesh.geometry.dispose(); q.mat.dispose(); }
      for (const t of masks.values()) t.dispose();
      masks.clear();
      if (blank) { blank.dispose(); blank = null; }
      for (const p of all) p.dispose();
      if (root.parent) root.parent.remove(root);
    },
  };
}
