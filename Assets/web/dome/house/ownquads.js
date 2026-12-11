/* ============================================================================
 * dome/house/ownquads.js - every lit thing of the doors, watch and niche
 * screens on quads of its own, so a door that lights is never a redraw of the
 * screen (lane DOORS, pass 15, 2026-12-10).
 *
 * The owner, after the final preview: "still some tearing on the first menu
 * when i put it on". Lane TEAR counted 18 redraws of the 2100 x 1347 doors
 * screen (2.8 megapixels, uploaded with its mipmaps) in a 9 s ray sweep, one
 * each time a door or a button lit or went dark, and the first frame in the
 * headset carried one more: the Y key's picture changes from the keyboard's to
 * the controller's, and the whole screen was drawn again for it.
 *
 * Here a screen's canvas holds only what never changes (titles, lines, the
 * niche list's plate) and is drawn once. Each door, card, row, button and Y
 * line is an item with two small pictures of its own, at rest and lit, each
 * on a quad over the screen: lighting shows one quad and hides the other, and
 * a door that lifts when lit is its lit quad raised by `lift` canvas pixels,
 * the same picture the screen used to draw lifted. The pictures are drawn
 * and sent to the GPU before render (upload: renderer.initTexture) at most
 * OWN.perFrame a frame: a lit picture a ray waits on first, then the shown
 * screen's, rest before lit. A real change (a door's
 * picture arrives, the niche changes, the Y key's device changes through the
 * panel's own invalidate) draws only the items it touches again.
 *
 *   const own = createOwnQuads({ THREE, createCanvas, upload });
 *   own.screen(panel)                      the panel's own picture: drawn once by own.frame, never on a hover
 *   own.add(panel, { x, y, w, h, pad, lift, art(ctx, hot), hot(), widget })   -> item
 *   own.widget(panel, wd, pad)             a kit widget that draws itself (a button, the help lane's Y line)
 *                                          made an item: the screen no longer draws it
 *   own.stale(item | items)                draw again (keeps showing the old picture until then)
 *   own.frame(ms, shown)                   once a frame before render; shown(panel) says which screens show
 *   own.stats(), own.dispose()
 * Quads take no ray (raycast does nothing): the screen's hit test and uv are as they were.
 * ==========================================================================*/

export const OWN = Object.freeze({ perFrame: 1, pad: 40, z: 0.0003 });

export function createOwnQuads({ THREE, createCanvas = null, upload = null, perFrame = OWN.perFrame } = {}) {
  const make = createCanvas || ((w, h) => { const c = document.createElement('canvas'); c.width = w; c.height = h; return c; });
  const screens = new Map();   // panel -> { drawn, items, invalidate0 }
  const counts = { screenDraws: 0, drawn: 0, atOnce: 0 };
  let disposed = false;
  const send = (tex) => { if (upload) { try { upload(tex); } catch (e) { /* uploaded on first use */ } } };

  function screen(panel) {
    let s = screens.get(panel);
    if (s) return s;
    s = { drawn: false, items: [], invalidate0: panel.invalidate };
    // the panel's own invalidate (the help lane's refreshYLines on a device change, a widget's set()) draws the items
    // made from widgets again, never the whole screen
    panel.invalidate = () => { for (const it of s.items) if (it.widget) it.stale[0] = it.stale[1] = true; };
    screens.set(panel, s);
    return s;
  }

  function pic(it, k) {
    if (it.pics[k]) return it.pics[k];
    const p = it.panel, kx = p.widthM / p.width;
    const cw = Math.max(2, Math.round(it.w + 2 * it.pad)), ch = Math.max(2, Math.round(it.h + 2 * it.pad));
    const canvas = make(cw, ch);
    const tex = new THREE.CanvasTexture(canvas);
    if ('colorSpace' in tex && THREE.SRGBColorSpace) tex.colorSpace = THREE.SRGBColorSpace;
    if (THREE.LinearMipmapLinearFilter != null) tex.minFilter = THREE.LinearMipmapLinearFilter;
    tex.generateMipmaps = true;
    tex.anisotropy = 4;
    const mat = new THREE.MeshBasicMaterial({ map: tex, transparent: true, depthWrite: false, depthTest: !!(p.material && p.material.depthTest), toneMapped: false, opacity: p.opacity });
    const mesh = new THREE.Mesh(new THREE.PlaneGeometry(cw * kx, ch * kx), mat);
    mesh.name = 'house-own';
    mesh.position.set(((it.x + it.w / 2) / p.width - 0.5) * p.widthM, (0.5 - (it.y + it.h / 2) / p.height) * p.heightM + (k ? it.lift * kx : 0), OWN.z);
    mesh.renderOrder = (p.mesh.renderOrder || 0) + 0.5;
    mesh.raycast = () => {};
    mesh.visible = false;
    mesh.userData.ownCanvas = canvas;
    mesh.userData.ownLit = !!k;   // probes: which quads are the lit pictures
    p.mesh.add(mesh);
    return (it.pics[k] = { canvas, tex, mesh, ready: false });
  }

  function draw(it, k) {
    const q = pic(it, k);
    const ctx = q.canvas.getContext('2d');
    ctx.clearRect(0, 0, q.canvas.width, q.canvas.height);
    ctx.save();
    ctx.translate(it.pad - it.x, it.pad - it.y);
    try { it.art(ctx, k === 1); } catch (e) { /* a picture that throws stays empty */ } finally { ctx.restore(); }
    q.tex.needsUpdate = true;
    send(q.tex);
    q.ready = true;
    it.stale[k] = false;
    counts.drawn++;
  }

  function add(panel, { x, y, w, h, pad = OWN.pad, lift = 0, art, hot = () => false, widget = null } = {}) {
    const s = screen(panel);
    const it = { panel, x, y, w, h, pad, lift, art, hot, widget, pics: [null, null], stale: [true, true] };
    s.items.push(it);
    return it;
  }

  function widget(panel, wd, pad = 12) {
    if (!wd || typeof wd.draw !== 'function') return null;
    const draw0 = wd.draw;
    wd.draw = () => {};   // the screen's picture leaves it out: its quads show it
    const it = add(panel, { x: wd.x, y: wd.y, w: wd.w, h: wd.h, pad, widget: wd,
      hot: () => !!wd.interactive && wd.visible !== false && !!(wd.state.hover || wd.state.pressed),
      art: (c, lit) => {
        const st = wd.state, h0 = st.hover, p0 = st.pressed;
        st.hover = lit; st.pressed = false;
        try { draw0.call(wd, c); } finally { st.hover = h0; st.pressed = p0; }
      } });
    it.draw0 = draw0;
    return it;
  }

  function frame(ms = 0, shown = () => true) {
    if (disposed) return;
    let budget = perFrame;
    const order = [...screens].sort((a, b) => (shown(b[0]) ? 1 : 0) - (shown(a[0]) ? 1 : 0));
    const drawScreens = (only) => {
      for (const [p, s] of order) {
        if (s.drawn || budget <= 0 || (only && !shown(p))) continue;
        p.redraw();
        s.drawn = true; counts.screenDraws++; budget--;
        send(p.mesh.material.map);
      }
    };
    drawScreens(true);
    // a lit picture a ray waits on goes first (inside the budget: the item shows at rest a frame or two meanwhile)
    for (const [p, s] of order) {
      for (const it of s.items) if (budget > 0 && it.stale[1] && shown(p) && it.hot()) { draw(it, 1); counts.atOnce++; budget--; }
    }
    for (const [p, s] of order) {
      const op = p.opacity;
      for (const it of s.items) {
        const on = !!it.hot();
        const lit = on && !!(it.pics[1] && it.pics[1].ready);
        const [r, l] = it.pics;
        if (r) { r.mesh.visible = r.ready && !lit; if (r.mesh.material.opacity !== op) r.mesh.material.opacity = op; }
        if (l) { l.mesh.visible = lit; if (l.mesh.material.opacity !== op) l.mesh.material.opacity = op; }
      }
    }
    // the warm work: the hidden screens' own pictures, then the items', the shown screens' first, rest before lit
    drawScreens(false);
    for (const k of [0, 1]) {
      for (const [, s] of order) {
        for (const it of s.items) {
          if (budget <= 0) return;
          if (it.stale[k]) { draw(it, k); budget--; }
        }
      }
    }
  }

  function stale(x) { for (const it of Array.isArray(x) ? x : [x]) if (it) { it.stale[0] = true; it.stale[1] = true; } }

  function dispose() {
    if (disposed) return;
    disposed = true;
    for (const [p, s] of screens) {
      p.invalidate = s.invalidate0;
      for (const it of s.items) {
        if (it.widget && it.draw0) it.widget.draw = it.draw0;
        for (const q of it.pics) {
          if (!q) continue;
          if (q.mesh.parent) q.mesh.parent.remove(q.mesh);
          q.mesh.geometry.dispose(); q.tex.dispose(); q.mesh.material.dispose();
        }
        it.pics = [null, null];
      }
    }
    screens.clear();
  }

  return {
    screen, add, widget, stale, frame, dispose,
    /** Numbers only: screen draws, pictures drawn (at once for a ray), items, pictures waiting, items lit now. */
    stats() {
      let items = 0, waiting = 0, lit = 0;
      for (const s of screens.values()) for (const it of s.items) {
        items++; waiting += (it.stale[0] ? 1 : 0) + (it.stale[1] ? 1 : 0);
        if (it.pics[1] && it.pics[1].mesh.visible) lit++;
      }
      return { ...counts, items, waiting, lit };
    },
  };
}
