/* ============================================================================
 * domPointer.js - a headset controller ray played into the page as a mouse.
 *
 * The game's input is pointer events: the canvas routes presses into the 3D
 * world (scene.js grabPointerDown: hub stations, boon cards, junction doors,
 * power-up cards, wall posters, falling cards), the bubble field is DOM
 * (game/chaosField.js: tap on pointerdown, the HOLD channel ends on pointerup or
 * pointerleave, the Brittle shatters on pointerenter), and window-level
 * listeners read the cursor (the card paddle, the field's cursor physics, the
 * rabbit call). So a ray press goes in exactly as a mouse press would: the ray
 * is mapped to a point on the flat screen (session.js), the element under that
 * point gets pointerdown / pointerup / click with the usual enter / leave / over
 * / out boundary events, and every event carries `dtrhXr` = { ray, pointerCam,
 * pointerId }. Listeners that turn the screen point back into a 3D ray
 * (scene.js, fallNav.js) use the controller's own ray instead, so 3D picks are
 * exact rather than reprojected.
 *
 * Only ever constructed by session.js, which only runs when the page is NOT
 * inside the desktop app.
 * ==========================================================================*/

const POINTER_ID_BASE = 7100;   // synthetic pointer ids, well clear of real mouse/touch ids

export function createDomPointer({ canvas, onError = null }) {
  const ptrs = new Map();   // controller index -> { over, down, x, y, payload }

  function rec(i) {
    let p = ptrs.get(i);
    if (!p) { p = { over: null, down: null, x: 0, y: 0, payload: null }; ptrs.set(i, p); }
    return p;
  }

  function fire(type, el, p, i, { bubbles = true, button = 0, buttons = 0 } = {}) {
    if (!el || (el.isConnected === false)) return;
    try {
      const Ctor = type === 'click' ? MouseEvent : PointerEvent;
      const ev = new Ctor(type, {
        bubbles, cancelable: true, composed: true, view: window,
        clientX: p.x, clientY: p.y, screenX: p.x, screenY: p.y,
        button, buttons, detail: type === 'click' ? 1 : 0,
        pointerId: POINTER_ID_BASE + i, pointerType: 'mouse', isPrimary: true,
        width: 1, height: 1, pressure: buttons ? 0.5 : 0,
      });
      ev.dtrhXr = p.payload;
      el.dispatchEvent(ev);
    } catch (err) { if (onError) onError(err); }
  }

  // The element a mouse at (x, y) would hit. Off screen (the ray points outside
  // the view the flat page maps to) there is no DOM there, so the press goes to
  // the canvas: the 3D world still takes it along the true controller ray.
  function hitAt(x, y) {
    const w = window.innerWidth, h = window.innerHeight;
    if (!(x >= 0 && y >= 0 && x < w && y < h)) return canvas;
    let el = null;
    try { el = document.elementFromPoint(x, y); } catch (e) { el = null; }
    return el || canvas;
  }

  function setOver(p, i, el) {
    const old = (p.over && p.over.isConnected) ? p.over : null;
    if (old === el) { p.over = el; return; }
    if (old) {
      fire('pointerout', old, p, i);
      for (let n = old; n && !(el && n.contains(el)); n = n.parentElement) fire('pointerleave', n, p, i, { bubbles: false });
    }
    if (el) {
      fire('pointerover', el, p, i);
      const chain = [];
      for (let n = el; n && !(old && n.contains(old)); n = n.parentElement) chain.push(n);
      for (let k = chain.length - 1; k >= 0; k--) fire('pointerenter', chain[k], p, i, { bubbles: false });
    }
    p.over = el;
  }

  function place(i, x, y, payload) {
    const p = rec(i);
    p.x = x; p.y = y; p.payload = payload;
    return p;
  }

  return {
    /** The ray moved (every frame for the active pointer): hover follows it. */
    move(i, x, y, payload) {
      const p = place(i, x, y, payload);
      const el = hitAt(x, y);
      setOver(p, i, el);
      fire('pointermove', el, p, i, { buttons: p.down ? 1 : 0 });
    },
    /** The ray left the game (it points at an in-world panel instead): boundary events only. */
    away(i) {
      const p = ptrs.get(i);
      if (p && p.over) setOver(p, i, null);
    },
    down(i, x, y, payload) {
      const p = place(i, x, y, payload);
      const el = hitAt(x, y);
      setOver(p, i, el);
      p.down = el;
      fire('pointerdown', el, p, i, { buttons: 1 });
    },
    up(i, x, y, payload) {
      const p = place(i, x, y, payload);
      const el = hitAt(x, y);
      setOver(p, i, el);
      const downEl = p.down;
      p.down = null;
      // a real release with the cursor off the page still reaches window listeners
      fire('pointerup', el && el.isConnected ? el : document.documentElement, p, i);
      if (downEl && downEl.isConnected && el) {
        let common = downEl;
        while (common && !common.contains(el)) common = common.parentElement;
        if (common) fire('click', common, p, i);
      }
    },
    isDown: (i) => !!(ptrs.get(i) && ptrs.get(i).down),
    /** Session over: release anything still pressed and leave whatever is hovered. */
    releaseAll() {
      for (const [i, p] of ptrs) {
        if (p.down) { p.down = null; fire('pointerup', (p.over && p.over.isConnected) ? p.over : document.documentElement, p, i); }
        if (p.over) setOver(p, i, null);
      }
      ptrs.clear();
    },
  };
}
