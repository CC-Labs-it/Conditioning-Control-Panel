/* ============================================================================
 * dome/focus/index.js - the watched tile (lane A, point 5; family `focus`).
 *
 * Every frame the head's line of sight is followed out to the dome (from the
 * head's real place, so leaning is honoured) and the tile it rests in is handed
 * to the focus model (model.js). The watched tile eases forward to
 * ROOM.heroDistance, grows to about 60 degrees wide, takes its 1024 px picture
 * and the halo, and becomes dome.focus; dome.dim follows the Lights Down curve.
 * A trigger press with a ray on any tile focuses and pins it, a second press
 * unpins it (one invisible sphere is the ray target, so the tiles cost no
 * raycast geometry of their own).
 *
 * Thumbsticks (dome 'stick', the hand holding the menu is ignored): left and
 * right swap the watched tile with a sideways slide and keep its history (right
 * deals the next, left goes back), up and down emit 'page' and turn the whole
 * dome over from the watched direction (up the next page, down the one before).
 *
 * Watch time on the watched tile is scored through the feed (domeFeed.report).
 * The `media` of dome.focus is the tile's live <video> once it is live, made
 * muted and never unmuted here (the sound lane unmutes the one it routes);
 * when it arrives after the focus did, 'focus' is told again with the same id.
 * Wave 3: the watched tile always ends up playing a real clip (feed/dealer.js
 * melts one in when it shows anything else), so the id and the element change
 * as the clip melts in, and 'focus' is told each time.
 * ==========================================================================*/

import { ROOM, DEPTH_START } from '../core/state.js';
import { anglesOf, tileAt } from '../shell/layout.js';
import { createFocusModel, dimCeiling, stepDim } from './model.js';

const AIM_R = 6.1;   // the sphere the line of sight is followed out to (between tileNear and tileFar)

export function mountFocus({ THREE, xr, dome, world, boot, getTiles, dealer, dfeed }) {
  const model = createFocusModel();
  const centre = new THREE.Vector3(0, ROOM.centreY, 0);
  const _o = new THREE.Vector3(), _d = new THREE.Vector3(), _p = new THREE.Vector3(), _q = new THREE.Quaternion();
  const ang = { az: 0, el: 0 };
  let dim = 0, gaze = -1, lastFocus = -1, lastPinned = false, lastMedia = null;
  let watchCut = null, watchMs = 0;
  const state = { gazeAz: 0, gazeEl: 0, gaze: -1, focused: -1, pinned: false, warm: -1, presses: 0, swaps: 0, pages: 0, reports: 0, pushedAway: 0, pushed: -1 };
  const offs = [];
  let cursFor = null, curs = [];
  const cursOf = (tiles) => { if (tiles !== cursFor) { cursFor = tiles; curs = tiles.tiles.map((t) => t.cur); } return curs; };

  // ---- the ray target: one invisible sphere ------------------------------------------
  const proxy = new THREE.Mesh(new THREE.SphereGeometry(AIM_R, 24, 16),
    new THREE.MeshBasicMaterial({ side: THREE.DoubleSide, visible: false }));
  proxy.name = 'focus-ray';
  proxy.position.copy(centre);
  world.add(proxy);
  const tileUnder = (pointWorld) => {
    const tiles = getTiles();
    if (!tiles || !pointWorld) return -1;
    _p.copy(pointWorld);
    world.worldToLocal(_p);
    _p.sub(centre);
    anglesOf(_p.x, _p.y, _p.z, ang);
    return tileAt(cursOf(tiles), ang.az, ang.el, { inner: 1, prefer: model.focused });
  };
  if (xr && typeof xr.addRayTarget === 'function') {
    offs.push(xr.addRayTarget({
      object3D: proxy,
      onRay(evt) {
        if (evt.phase !== 'down') return false;
        const i = tileUnder(evt.point);
        if (i < 0) return false;
        state.presses++;
        model.press(i);
        return true;
      },
    }));
  }

  // ---- the line of sight -------------------------------------------------------------------
  function sight() {
    const cam = boot.activeCamera();
    cam.getWorldPosition(_o);
    cam.getWorldDirection(_d);
    world.worldToLocal(_o);
    world.getWorldQuaternion(_q).invert();
    _d.applyQuaternion(_q).normalize();
    // follow the ray from the head to the sphere of radius AIM_R round the dome centre
    _o.sub(centre);
    const b = _o.dot(_d), c = _o.lengthSq() - AIM_R * AIM_R;
    const t = -b + Math.sqrt(Math.max(0, b * b - c));
    _p.copy(_o).addScaledVector(_d, t);
    anglesOf(_p.x, _p.y, _p.z, ang);
    state.gazeAz = ang.az; state.gazeEl = ang.el;
  }

  function report() {
    if (watchCut && watchMs > 0 && dfeed.report(watchCut, watchMs)) state.reports++;
    watchCut = null; watchMs = 0;
  }

  // ---- sticks -------------------------------------------------------------------------------
  offs.push(dome.on('stick', (e) => {
    if (!e || (e.hand && e.hand === dome.menuHand)) return;
    const f = model.focused;
    if (e.dir === 'left' || e.dir === 'right') {
      if (f < 0) return;
      report();
      const cut = dealer.swap(f, e.dir === 'right' ? 'next' : 'back');
      if (cut) { state.swaps++; dome.emit('swap', { id: cut.asset.id, dir: e.dir }); }
      return;
    }
    if (e.dir === 'up' || e.dir === 'down') {
      report();
      const tiles = getTiles();
      if (f >= 0 && tiles) tiles.setHero(f, false);
      // wave 12: pushed away, so the gaze still resting there does not pull the same tile straight back
      // (focus/model.js pushAway; a trigger press still pulls it at once)
      model.pushAway();
      state.pushedAway++;
      sight();
      const o = { x: _p.x, y: _p.y, z: _p.z };
      const l = Math.hypot(o.x, o.y, o.z) || 1;
      o.x /= l; o.y /= l; o.z /= l;
      state.pages++;
      dome.emit('page', { origin: o });
      dealer.turnPage(e.dir === 'up' ? 'next' : 'prev', state.gazeAz, state.gazeEl);
    }
  }));
  offs.push(dome.on('surface', () => { report(); }));

  // ---- per frame ------------------------------------------------------------------------------
  function frame(dt) {
    const tiles = getTiles();
    if (!tiles) { dome.setDim(stepDim(dome.dim, 0, dt)); return; }
    sight();
    gaze = tileAt(cursOf(tiles), state.gazeAz, state.gazeEl, { inner: 0.8, prefer: model.focused });
    model.update(dt, gaze);
    const f = model.focused;
    if (f !== lastFocus) {
      if (lastFocus >= 0) tiles.setHero(lastFocus, false);
      if (f >= 0) tiles.setHero(f, true);
      report();
      dealer.setFocused(f);
      lastFocus = f;
    }
    dealer.setWarm(model.warm);
    dealer.setGaze(state.gazeAz, state.gazeEl);

    // dome.focus, its media and the watch time
    if (f >= 0) {
      const t = tiles.tiles[f];
      const slot = dealer.slot(f);
      const cut = slot && slot.cut;
      if (cut !== watchCut) { report(); watchCut = cut; }
      watchMs += dt * 1000;
      // The element is made muted (feed/media.js) and never unmuted here: the sound lane unmutes the one it routes
      // and mutes it again on release. Wave 3: muting it here every frame silenced the routed clip.
      const media = dealer.videoOf(f);
      const c = t.cur;
      const ce = Math.cos(c.el);
      dome.setFocus({
        id: cut ? cut.asset.id : 'tile-' + f,
        kind: cut ? cut.asset.domeKind : 'still',
        dir: { x: -Math.sin(c.az) * ce, y: Math.sin(c.el), z: -Math.cos(c.az) * ce },
        distance: c.r,
        pinned: model.pinned,
        media,
        tile: f,
      });
      if (media !== lastMedia) { lastMedia = media; if (lastFocus === f && media) dome.emit('focus', dome.focus); }
    } else if (dome.focus) {
      dome.setFocus(null);
      lastMedia = null;
    }
    lastPinned = model.pinned;

    const depthN = Math.max(0, Math.min(1, (dome.depth - DEPTH_START) / (1 - DEPTH_START)));
    dim = stepDim(dim, f >= 0 ? dimCeiling(depthN) : 0, dt);
    dome.setDim(dim);
    state.gaze = gaze; state.focused = f; state.pinned = model.pinned; state.warm = model.warm; state.pushed = model.pushed;
  }

  return {
    frame, state, model,
    /** A rebuild of the tiles (density): everything is let go. */
    reset() { report(); model.release(); lastFocus = -1; dealer.setFocused(-1); dome.setFocus(null); },
    dispose() {
      report();
      for (const off of offs) { try { off(); } catch (e) { /* ignore */ } }
      world.remove(proxy);
      proxy.geometry.dispose(); proxy.material.dispose();
      dome.setFocus(null);
      dome.setDim(0);
    },
  };
}
