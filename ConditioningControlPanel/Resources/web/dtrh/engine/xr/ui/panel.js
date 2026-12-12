/* ============================================================================
 * engine/xr/ui/panel.js - a flat in-world panel: a 2D canvas drawn into a
 * CanvasTexture on a quad, holding widgets (widgets.js).
 *
 * - Size is given in canvas pixels; the quad's size in metres follows from
 *   theme.js PX_PER_M, so text keeps its designed angle (theme.js LEGIBILITY).
 * - The canvas redraws only when a widget's value changed (invalidate), and at
 *   most maxHz times a second when maxHz is set, so a HUD fed every frame
 *   uploads a texture only on a visible change.
 * - bindRays(xr) registers the quad through the ray-target contract
 *   (xr.addRayTarget({ object3D, onRay })): onRay turns the hit's uv into a
 *   widget, tracks hover and pressed per pointer, captures a press that lands
 *   on an interactive widget (returns true from 'down') and fires it on 'up'
 *   over the same widget. A press on an empty part of a panel is not captured,
 *   so it goes on into the game as if the panel were not there.
 *
 * THREE is passed in (the page's vendored three.js, or a fake in node tests),
 * and so is the canvas factory, so this file imports nothing from three.
 * ==========================================================================*/

import { PX_PER_M, LEGIBILITY, CSS_PX, COLORS, RADII, scaleForDistance } from './theme.js';
import { plate } from './draw.js';

const DEG = Math.PI / 180;

/* Lane quest2 (2026-12-12): the canvas density. A panel is laid out, hit-tested and sized in design pixels (48
 * texels a degree); its canvas is backed at `density` times that and drawn through one scale transform, so a
 * density of 0.5 holds a quarter of the texels and nothing moves. The Descent sets 0.5 on a Quest 2 only
 * (engine/deviceProfile.js panelDensityFor); every other page and device keeps 1, the canvas they always had. */
let density = 1;
/** Set the density for the panels made from now on (0.25 to 1; anything else means 1). */
export function setPanelDensity(k) {
  const v = Number(k);
  density = Number.isFinite(v) && v > 0 ? Math.max(0.25, Math.min(1, v)) : 1;
  return density;
}
/** The density new panels are made at. */
export function panelDensity() { return density; }

function defaultCanvas(w, h) {
  if (typeof document !== 'undefined' && document.createElement) {
    const c = document.createElement('canvas');
    c.width = w; c.height = h;
    return c;
  }
  if (typeof OffscreenCanvas !== 'undefined') return new OffscreenCanvas(w, h);
  throw new Error('xr ui: no canvas available');
}

/**
 * createPanel({ THREE, width, height, name?, background?, radius?, overlay?, maxHz?, createCanvas? })
 * width/height in canvas pixels. background: 'card' (the dark tooltip card), 'plate' (a quiet plate),
 * or null (transparent: floating text). overlay: draw over the world (no depth test), true for HUD panels.
 */
export function createPanel({ THREE, width, height, name = 'xr-panel', background = null, radius = RADII.card,
  overlay = true, maxHz = 0, createCanvas = defaultCanvas, renderOrder = 20 } = {}) {
  const W = Math.max(2, Math.round(width));
  const H = Math.max(2, Math.round(height));
  const k = density;
  const canvas = k === 1 ? createCanvas(W, H) : createCanvas(Math.max(2, Math.round(W * k)), Math.max(2, Math.round(H * k)));
  const ctx = canvas.getContext('2d');

  const texture = new THREE.CanvasTexture(canvas);
  if ('colorSpace' in texture && THREE.SRGBColorSpace) texture.colorSpace = THREE.SRGBColorSpace;
  if (THREE.LinearMipmapLinearFilter != null) texture.minFilter = THREE.LinearMipmapLinearFilter;
  texture.generateMipmaps = true;
  texture.anisotropy = 4;

  const material = new THREE.MeshBasicMaterial({
    map: texture, transparent: true, depthWrite: false, depthTest: !overlay, toneMapped: false,
  });
  const geometry = new THREE.PlaneGeometry(W / PX_PER_M, H / PX_PER_M);
  const mesh = new THREE.Mesh(geometry, material);
  mesh.name = name;
  mesh.renderOrder = overlay ? renderOrder : 0;
  mesh.userData.xrPanel = true;

  const widgets = [];
  let dirty = true;
  let lastDrawAt = -Infinity;
  let draws = 0;
  let opacity = 1;
  let shown = true;
  let removeRay = null;
  const hoverBy = new Map();    // pointerId -> { widget, row }
  const pressBy = new Map();    // pointerId -> { widget, row }

  function invalidate() { dirty = true; }

  function redraw() {
    // below full density the widgets still draw in design pixels; set on every redraw so no widget can undo it
    if (k !== 1) ctx.setTransform(canvas.width / W, 0, 0, canvas.height / H, 0, 0);
    ctx.clearRect(0, 0, W, H);
    if (background === 'card') plate(ctx, 0, 0, W, H, { radius: radius * CSS_PX, fill: COLORS.cardBg, ring: COLORS.cardRing });
    else if (background === 'plate') plate(ctx, 0, 0, W, H, { radius: radius * CSS_PX, fill: COLORS.plateBg });
    for (const w of widgets) w.draw(ctx);
    texture.needsUpdate = true;
    dirty = false;
    draws++;
  }

  /** Redraw if something changed (and the maxHz budget allows). nowMs is any monotonic clock. */
  function update(nowMs = 0) {
    if (!dirty) return false;
    if (maxHz > 0 && nowMs - lastDrawAt < 1000 / maxHz) return false;
    lastDrawAt = nowMs;
    redraw();
    return true;
  }

  function add(widget) {
    widget.panel = api;
    widgets.push(widget);
    invalidate();
    return widget;
  }

  function remove(widget) {
    const i = widgets.indexOf(widget);
    if (i >= 0) { widgets.splice(i, 1); widget.panel = null; invalidate(); }
  }

  /** uv (three.js: origin bottom-left) -> the topmost visible widget under it, or null. */
  function widgetAt(uv) {
    if (!uv) return null;
    const px = uv.x * W, py = (1 - uv.y) * H;
    for (let i = widgets.length - 1; i >= 0; i--) {
      const r = widgets[i].hit(px, py);
      if (r) return { widget: widgets[i], row: r.row };
    }
    return null;
  }

  function syncFlags() {
    for (const w of widgets) {
      let hover = false, hoverRow = -1, pressed = false, pressedRow = -1;
      for (const h of hoverBy.values()) if (h.widget === w) { hover = true; hoverRow = h.row; }
      for (const p of pressBy.values()) if (p.widget === w) { pressed = true; pressedRow = p.row; }
      const s = w.state;
      if (s.hover !== hover || s.hoverRow !== hoverRow || s.pressed !== pressed || s.pressedRow !== pressedRow) {
        s.hover = hover; s.hoverRow = hoverRow; s.pressed = pressed; s.pressedRow = pressedRow;
        if (w.interactive) invalidate();
      }
    }
  }

  /** The ray-target callback (contract: phase hover | down | up | leave, uv, pointerId). */
  function onRay(evt) {
    if (!evt || !mesh.visible) return false;
    const id = evt.pointerId == null ? 0 : evt.pointerId;
    const hit = widgetAt(evt.uv);
    const live = hit && hit.widget.interactive ? hit : null;
    switch (evt.phase) {
      case 'hover':
        if (live) hoverBy.set(id, live); else hoverBy.delete(id);
        syncFlags();
        return false;
      case 'down':
        if (!live) return false;
        pressBy.set(id, live);
        hoverBy.set(id, live);
        syncFlags();
        return true;
      case 'up': {
        const p = pressBy.get(id);
        if (!p) return false;
        pressBy.delete(id);
        syncFlags();
        if (live && live.widget === p.widget && live.row === p.row) p.widget.press(p.row);
        return true;
      }
      case 'leave':
        hoverBy.delete(id);
        if (!pressBy.has(id)) { syncFlags(); return false; }
        // a captured press that leaves stays pressed until its 'up' (the contract's capture)
        syncFlags();
        return false;
      default:
        return false;
    }
  }

  /** Register the quad as a ray target; returns (and remembers) the remove function. */
  function bindRays(xr) {
    unbindRays();
    if (xr && typeof xr.addRayTarget === 'function') {
      removeRay = xr.addRayTarget({ object3D: mesh, onRay });
    }
    return removeRay;
  }
  function unbindRays() {
    if (removeRay) { try { removeRay(); } catch (e) { /* ignore */ } }
    removeRay = null;
    hoverBy.clear(); pressBy.clear();
    syncFlags();
  }

  /**
   * Place the quad on a sphere round its parent's origin, facing it: az (degrees, + is right),
   * el (degrees, + is up), at distanceM (never nearer than the HUD's 0.6 m floor), scaled so the
   * designed angle holds at that distance.
   */
  function placeAt({ az = 0, el = 0, distanceM = LEGIBILITY.designDistanceM } = {}) {
    const d = Math.max(0.6, distanceM);
    const a = az * DEG, e = el * DEG;
    mesh.position.set(d * Math.cos(e) * Math.sin(a), d * Math.sin(e), -d * Math.cos(e) * Math.cos(a));
    mesh.rotation.order = 'YXZ';
    mesh.rotation.set(e, -a, 0);
    const s = scaleForDistance(d);
    mesh.scale.set(s, s, s);
    return api;
  }

  function setOpacity(a) {
    const v = Math.max(0, Math.min(1, Number(a) || 0));
    if (v === opacity) return;
    opacity = v;
    material.opacity = v;
    mesh.visible = v > 0.001 && shown;
  }
  function setVisible(v) {
    shown = !!v;
    mesh.visible = shown && opacity > 0.001;
  }

  function dispose() {
    unbindRays();
    if (mesh.parent) mesh.parent.remove(mesh);
    try { texture.dispose(); } catch (e) { /* ignore */ }
    try { material.dispose(); } catch (e) { /* ignore */ }
    try { geometry.dispose(); } catch (e) { /* ignore */ }
    widgets.length = 0;
  }

  const api = {
    name, mesh, canvas, ctx, texture, material, widgets,
    width: W, height: H, density: k,
    get widthM() { return W / PX_PER_M; },
    get heightM() { return H / PX_PER_M; },
    get draws() { return draws; },
    get dirty() { return dirty; },
    get opacity() { return opacity; },
    add, remove, invalidate, redraw, update, widgetAt, onRay, bindRays, unbindRays, placeAt,
    setOpacity, setVisible, dispose,
  };
  return api;
}
