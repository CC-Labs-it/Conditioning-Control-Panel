/* ============================================================================
 * dome/house/help/hot.js - the lit look of a help panel's buttons without a
 * redraw of the panel (lane TEAR, 2026-12-10).
 *
 * The owner in the headset: with the options menu or a card up, "pieces of the
 * pov flicker in different position ... shifting for a millisec". Measured in
 * the emulated headset: every time a controller's ray came onto or left a
 * button, the kit panel redrew its whole canvas and uploaded it again with
 * its mipmaps (the options menu 1700 x 1443, a card 1900 x 1733, about 2.5 and
 * 3.3 megapixels), inside the frame. A frame that carries that is late on the
 * headset, and a late frame is filled by the compositor from the one before.
 *
 * createHot draws the panel ONCE, with no button lit, and gives each button a
 * small picture of its lit look (the button's own draw, with hover forced on)
 * on a quad of its own just over the panel, shown while a ray rests on the
 * button or presses it. Coming onto a button is then a visible flag, never an
 * upload. The lit pictures are made one at a time after the panel's first
 * draw (WARM_EVERY frames apart), or at once when a ray gets there first.
 *
 *   const hot = createHot({ THREE, panel, widgets, pad, createCanvas, upload });   upload(texture): renderer.initTexture
 *   hot.frame(ms)        in place of panel.update(ms), every frame the panel shows
 *   hot.invalidate()     the panel's own picture changed (a device change): draw it again
 *   panel.dispose()      also lets the lit pictures go
 *
 * The quads take no ray (mesh.raycast does nothing), so the panel's own hit
 * test and its uv stay as they were.
 * ==========================================================================*/

export const WARM_EVERY = 3;

export function createHot({ THREE, panel, widgets = [], pad = 70, createCanvas = null, upload = null } = {}) {
  const make = createCanvas || ((w, h) => { const cv = document.createElement('canvas'); cv.width = w; cv.height = h; return cv; });
  const items = [];
  const counts = { draws: 0, lit: 0 };
  let drawn = false, stale = false, lighting = false, sinceWarm = 0, disposed = false;
  const mPerPx = panel.widthM / panel.width;

  for (const wd of widgets) {
    if (!wd || typeof wd.draw !== 'function') continue;
    const draw0 = wd.draw;
    // the panel's own picture never shows a button lit: its lit look is the quad's
    wd.draw = (c) => {
      if (lighting) return draw0(c);
      const s = wd.state, h = s.hover, p = s.pressed;
      s.hover = false; s.pressed = false;
      try { return draw0(c); } finally { s.hover = h; s.pressed = p; }
    };
    items.push({ wd, draw0, mesh: null });
  }

  function light(it) {
    const wd = it.wd;
    const cw = Math.max(2, Math.round(wd.w + 2 * pad)), ch = Math.max(2, Math.round(wd.h + 2 * pad));
    const cv = make(cw, ch);
    const ctx = cv.getContext('2d');
    const s = wd.state, h = s.hover, p = s.pressed;
    ctx.save();
    ctx.translate(pad - wd.x, pad - wd.y);
    s.hover = true; lighting = true;
    try { it.draw0(ctx); } finally { lighting = false; s.hover = h; s.pressed = p; ctx.restore(); }
    const tex = new THREE.CanvasTexture(cv);
    if ('colorSpace' in tex && THREE.SRGBColorSpace) tex.colorSpace = THREE.SRGBColorSpace;
    tex.anisotropy = 4;
    // sent to the GPU now, while the picture is made, so the first time the button lights is no upload either
    if (upload) { try { upload(tex); } catch (e) { /* uploaded on first use */ } }
    const mat = new THREE.MeshBasicMaterial({ map: tex, transparent: true, depthWrite: false, depthTest: false, toneMapped: false });
    const mesh = new THREE.Mesh(new THREE.PlaneGeometry(cw * mPerPx, ch * mPerPx), mat);
    mesh.name = 'house-help-hot';
    mesh.position.set(((wd.x + wd.w / 2) / panel.width - 0.5) * panel.widthM, (0.5 - (wd.y + wd.h / 2) / panel.height) * panel.heightM, 0.0004);
    mesh.renderOrder = (panel.mesh.renderOrder || 0) + 0.5;
    mesh.raycast = () => {};
    mesh.visible = false;
    panel.mesh.add(mesh);
    it.mesh = mesh;
    counts.lit++;
  }

  function frame(ms = 0) {
    if (disposed) return;
    if (!drawn || stale) {
      panel.invalidate();
      if (panel.update(ms)) {   // a panel with a draw budget may ask to wait
        drawn = true; stale = false; counts.draws++; sinceWarm = 0;
        // the panel's own picture goes to the GPU here, before render() begins, never in the middle of the frame's drawing
        if (upload) { try { upload(panel.mesh.material.map); } catch (e) { /* uploaded on first use */ } }
      }
      return;
    }
    let warmed = false;
    sinceWarm++;
    for (const it of items) {
      const s = it.wd.state;
      const on = !!it.wd.interactive && it.wd.visible !== false && (s.hover || s.pressed);
      if (!it.mesh && (on || (!warmed && sinceWarm >= WARM_EVERY))) { light(it); warmed = true; sinceWarm = 0; }
      if (it.mesh) { it.mesh.visible = on; it.mesh.material.opacity = panel.opacity; }
    }
  }

  function dispose() {
    if (disposed) return;
    disposed = true;
    for (const it of items) {
      it.wd.draw = it.draw0;
      if (!it.mesh) continue;
      if (it.mesh.parent) it.mesh.parent.remove(it.mesh);
      it.mesh.geometry.dispose(); it.mesh.material.map.dispose(); it.mesh.material.dispose();
      it.mesh = null;
    }
  }
  const dispose0 = panel.dispose;
  panel.dispose = () => { dispose(); return dispose0(); };

  return {
    frame,
    invalidate() { stale = true; for (const it of items) if (it.mesh) { const m = it.mesh; it.mesh = null; if (m.parent) m.parent.remove(m); m.geometry.dispose(); m.material.map.dispose(); m.material.dispose(); } },
    /** Numbers only: the panel's draws, the lit pictures made, the buttons lit now. */
    stats: () => ({ ...counts, on: items.filter((it) => it.mesh && it.mesh.visible).length, buttons: items.length }),
    dispose,
  };
}
