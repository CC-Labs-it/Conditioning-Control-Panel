/* ============================================================================
 * dome/house/menuShots.js - the trigger shoots the house's menus (pass 19,
 * lane COMET, 2026-12-10).
 *
 * The owner, after playing pass 18: "meaby we could even have them shoot at
 * the cards whne they point in the hud - that would be cool". So a trigger
 * press on a button of a pointable panel of the house fires Play's own ball
 * and comet trail (cut/play/shotFx.js, the same FEEL table) from that
 * controller to the point the ray met, and the button is picked in the frame
 * the ball lands: a small soft hit there (a few trail sparks and one soft
 * swell, a fraction of Play's impact) and one of CCP's pops (Pop, Pop2, Pop3,
 * through Play's own player, cut/play/sound.js, never Burst.mp3).
 *
 * How the pick waits for the ball. The kit's panels (dtrh/engine/xr/ui/
 * panel.js, shared with the Descent and left untouched) take a press on 'down'
 * and pick on 'up' over the same button. Every ray target the house binds
 * passes the session's xr.addRayTarget; install(xr) wraps the onRay of the
 * targets named in MENU_SHOT.panels: on 'down' the panel takes the press as
 * ever (its pressed look), the ball leaves; an 'up' that comes while the ball
 * flies is held and handed to the panel when it lands, so the pick happens
 * there; an 'up' after the landing goes through at once, as before. A press on
 * an item a ball already flies to is taken and dropped (with its 'up'). The
 * same hand pressing the same panel again lands its last ball at once first.
 * The flight is MENU_SHOT.flightS, short, so the menu never waits longer than
 * a quick press already did by much.
 *
 * Never: the help and pause cards and the Y chip (their names are not in the
 * list; they close on any button and keep their 1 s resist), the Y line on a
 * panel (skip(widget): the house marks the Y line widgets) and the Y button
 * itself (a button, never a ray). The flat page's mouse picks at once as ever
 * (it calls the panels without the session). Hover and the rays are untouched;
 * no panel is drawn again for it (the pressed look is the panel's own).
 *
 * The meshes (the balls, one instanced draw, and the trail, one more) sit in
 * the scene at world positions, drawn after the panels (the panels are drawn
 * over the world with no depth test, so the ball goes in the transparent list
 * with a higher renderOrder), visible only while something flies or hangs.
 * The pops play on a context of their own that the hush leaves out of its
 * duck (hush.keep), so they sound in the options and the niche list, where the
 * room is held; nobody has heard them.
 *
 * createMenuShots({ THREE, scene, renderer, camera, low, panelOf, skip, hush, originOf, rand, fetchFn, AudioContextCtor })
 *   -> { install(xr), wrap(target), frame(dt), resume(), stats(), dispose(), shots }
 * ==========================================================================*/

import { createShots } from '../cut/play/shotFx.js';
import { createSound } from '../cut/play/sound.js';
import { createAudio } from '../cut/core/audio.js';

export const MENU_SHOT = Object.freeze({
  flightS: 0.12,        // the ball from the hand to the item, s; the pick waits for it (Play: 0.08 to 0.3 s at 20 m/s)
  // the soft hit where it lands: a fraction of Play's (8 sparks at 0.6 of pass 15, a ring, a 0.04 m-per-m swell at 0.22)
  hitSparks: 5,         // trail sparks thrown off the item
  hitSparkR: 0.0035,    // their radius, m
  hitSparkMps: 0.22,    // how fast they leave, m/s (the trail's drag slows them)
  hitSparkLifeS: 0.2,
  hitSwellR: 0.014,     // one soft swell of the shot's colour, m (Play's at a menu's distance: about 0.058)
  hitSwellA: 0.55,
  hitSwellLifeS: 0.16,
  popGain: 0.45,        // the pop, a share of Play's bubble pop level
  popRate: 1.1,         // a little brighter than Play's first pop
  renderOrder: 1030,    // over the house's panels (1012 to 1016)
  // the pointable panels: the doors, the watch choice, the niche list, the level and video picker (its difficulty and
  // mode pills), the start card, the results and end cards, the options menu, the link code card (lane LINKDOOR)
  panels: Object.freeze(['house-doors', 'house-watch', 'house-niche', 'cut-pick', 'cut-load', 'cut-done', 'cut-result', 'house-help-options', 'house-link']),
  colour: Object.freeze({ accent: [255, 111, 181], hot: [255, 60, 120], gold: [255, 226, 150], white: [255, 250, 244] }),
});

export function createMenuShots({ THREE = null, scene = null, renderer = null, camera = () => null, low = () => false,
  panelOf = () => null, skip = () => false, hush = null, originOf = null, rand = Math.random,
  fetchFn = (typeof fetch === 'function' ? fetch.bind(globalThis) : null),
  AudioContextCtor = (typeof window !== 'undefined' ? (window.AudioContext || window.webkitAudioContext) : null) } = {}) {
  const shots = createShots({ mote: () => {}, rand, C: MENU_SHOT.colour, THREE });
  if (shots.mesh) {
    // drawn after the overlay panels: the transparent list, ordered over them
    shots.mesh.material.transparent = true;
    shots.mesh.renderOrder = MENU_SHOT.renderOrder;
    shots.mesh.name = 'house-menu-shot-heads';
  }
  if (shots.trailMesh) { shots.trailMesh.renderOrder = MENU_SHOT.renderOrder + 1; shots.trailMesh.name = 'house-menu-shot-trail'; }
  if (scene) { if (shots.mesh) scene.add(shots.mesh); if (shots.trailMesh) scene.add(shots.trailMesh); }

  // the pops: Play's own player on a bus of its own, kept out of the hush's duck
  let ctor = null;
  if (AudioContextCtor) {
    ctor = function KeptContext(o) { const c = new AudioContextCtor(o); if (hush && typeof hush.keep === 'function') hush.keep(c); return c; };
  }
  const bus = createAudio({ AudioContextCtor: ctor });
  const sound = createSound({ cut: { audio: bus }, fetchFn });

  const wanted = new Set(MENU_SHOT.panels);
  const recs = [];                 // balls in the air (or landed, waiting for their press to be let go)
  const eaten = new Set();         // 'mesh uuid:pointer' whose press was dropped (its 'up' is dropped too)
  const counts = { fired: 0, landed: 0, held: 0, ignored: 0, early: 0, popped: 0, skipped: 0, noOrigin: 0 };
  const sprites = { dot() {} };
  const V = THREE ? () => new THREE.Vector3() : () => ({ x: 0, y: 0, z: 0, set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; } });
  const eye = V(), tmp = V();
  const keyOf = (mesh, id) => (mesh && mesh.uuid ? mesh.uuid : 'm') + ':' + id;

  const defaultOrigin = (id) => {
    const c = renderer && renderer.xr && typeof renderer.xr.getController === 'function' ? renderer.xr.getController(id) : null;
    if (!c || !c.matrixWorld || !c.parent || c.visible === false) return null;
    const v = V().setFromMatrixPosition(c.matrixWorld);
    return { x: v.x, y: v.y, z: v.z };
  };
  const origin = typeof originOf === 'function' ? originOf : defaultOrigin;

  /** Where a ball aims now: the point the ray met, kept on the panel as it was (so it lands on the item if the panel moves). */
  function worldOf(r, out) {
    if (r.local && r.mesh && typeof r.mesh.localToWorld === 'function') {
      out.set(r.local.x, r.local.y, r.local.z);
      r.mesh.updateWorldMatrix && r.mesh.updateWorldMatrix(true, false);
      r.mesh.localToWorld(out);
      return out;
    }
    return out.set(r.point.x, r.point.y, r.point.z);
  }

  function eyeNow() {
    const cam = camera();
    if (cam && cam.matrixWorld && typeof eye.setFromMatrixPosition === 'function') eye.setFromMatrixPosition(cam.matrixWorld);
    return eye;
  }

  /** The soft hit where a ball lands: a few trail sparks thrown off the item and one soft swell, and a pop. */
  function hitAt(p, k) {
    const e = eyeNow();
    const de = Math.max(0.3, Math.hypot(p.x - e.x, p.y - e.y, p.z - e.z));
    const tr = shots.trail, c = k ? k.gc : MENU_SHOT.colour.accent, steady = low() ? 2 : 0;
    // toward the eye a little, so the sparks stay in front of the panel
    const tx = (e.x - p.x) / de, ty = (e.y - p.y) / de, tz = (e.z - p.z) / de;
    for (let i = 0; i < MENU_SHOT.hitSparks; i++) {
      const a = rand() * Math.PI * 2, sp = MENU_SHOT.hitSparkMps * (0.5 + 0.5 * rand());
      const vx = Math.cos(a) * sp + tx * sp * 0.4, vy = Math.sin(a) * sp + ty * sp * 0.4, vz = (rand() - 0.5) * sp * 0.6 + tz * sp * 0.4;
      tr.emit(p.x + tx * 0.01, p.y + ty * 0.01, p.z + tz * 0.01, vx, vy, vz, MENU_SHOT.hitSparkLifeS * (0.7 + 0.6 * rand()),
        c[0], c[1], c[2], MENU_SHOT.hitSparkR * (0.7 + 0.6 * rand()) * Math.min(1.5, de / 1.4), i === 0 ? (steady || 1) : 0, 0.9, rand());
    }
    tr.emit(p.x + tx * 0.012, p.y + ty * 0.012, p.z + tz * 0.012, 0, 0, 0, MENU_SHOT.hitSwellLifeS, c[0], c[1], c[2],
      MENU_SHOT.hitSwellR * Math.min(1.5, de / 1.4), 0, MENU_SHOT.hitSwellA, 0.5);
    if (sound.hit('pop', { rate: MENU_SHOT.popRate, gain: MENU_SHOT.popGain, pan: Math.max(-1, Math.min(1, (p.x - e.x) / 0.7)) })) counts.popped++;
  }

  function drop(r) { const i = recs.indexOf(r); if (i >= 0) recs.splice(i, 1); }

  /** A ball lands: the hit, then the press it carries (when it was let go in flight) reaches the panel now. */
  function land(r, early = false) {
    if (r.landed) return;
    r.landed = true;
    counts.landed++;
    if (early) counts.early++;
    hitAt(worldOf(r, tmp), r.k && r.k.seq === r.seq ? r.k : null);
    if (r.up) { const up = r.up; r.up = null; drop(r); try { r.inner(up); } catch (e) { /* a handler never breaks the menu */ } }
  }

  /** The onRay for one target: the panel's own, with the ball between the press and the pick. */
  function wrapOnRay(mesh, inner) {
    return function onRay(evt) {
      if (!evt) return inner(evt);
      const id = evt.pointerId == null ? 0 : evt.pointerId;
      const key = keyOf(mesh, id);
      if (evt.phase === 'down') {
        const panel = panelOf(mesh);
        const at = panel && evt.uv && typeof panel.widgetAt === 'function' ? panel.widgetAt(evt.uv) : null;
        const w = at && at.widget && at.widget.interactive ? at.widget : null, row = at ? at.row : -1;
        if (w && recs.some((r) => !r.landed && r.widget === w && r.row === row)) { eaten.add(key); counts.ignored++; return true; }
        for (const r of recs.slice()) if (r.key === key) { if (!r.landed) land(r, true); else drop(r); }
        const took = inner(evt);
        if (!took) return took;
        if (!evt.point || (w && skip(w))) { counts.skipped++; return took; }
        const o = origin(id);
        if (!o) { counts.noOrigin++; return took; }
        bus.resume();
        const r = { key, id, mesh, inner, widget: w, row, up: null, landed: false, age: 0, flight: MENU_SHOT.flightS,
          point: { x: evt.point.x, y: evt.point.y, z: evt.point.z }, local: null, k: null, seq: 0 };
        if (mesh && typeof mesh.worldToLocal === 'function' && THREE) {
          mesh.updateWorldMatrix && mesh.updateWorldMatrix(true, false);
          const l = mesh.worldToLocal(V().set(r.point.x, r.point.y, r.point.z));
          r.local = { x: l.x, y: l.y, z: l.z };
        }
        r.k = shots.fire(o, r.point, { hit: true, low: !!low(), flight: r.flight });
        r.seq = r.k.seq;
        recs.push(r);
        counts.fired++;
        return true;
      }
      if (evt.phase === 'up') {
        if (eaten.delete(key)) return true;
        const r = recs.find((q) => q.key === key);
        if (r && !r.landed) { r.up = evt; counts.held++; return true; }
        if (r) drop(r);
        return inner(evt);
      }
      return inner(evt);
    };
  }

  function wrap(target) {
    const mesh = target && target.object3D;
    if (!mesh || typeof target.onRay !== 'function' || !wanted.has(mesh.name)) return target;
    return { ...target, onRay: wrapOnRay(mesh, target.onRay) };
  }

  let undo = null;
  function install(xr) {
    if (!xr || typeof xr.addRayTarget !== 'function' || undo) return;
    const add0 = xr.addRayTarget;
    xr.addRayTarget = function addRayTarget(t) { return add0.call(this, wrap(t)); };
    undo = () => { if (xr.addRayTarget !== add0) xr.addRayTarget = add0; };
  }

  /** Each frame, at the real frame time (the balls fly while the room is held). */
  function frame(dt) {
    const d = Math.max(0, Number(dt) || 0);
    for (const r of recs.slice()) {
      if (r.landed) continue;
      r.age += d;
      if (r.k && r.k.seq === r.seq) { worldOf(r, tmp); shots.aim(r.k, tmp.x, tmp.y, tmp.z); }
      if (r.age >= r.flight) land(r);
    }
    shots.draw(sprites, eyeNow(), d);
  }

  return {
    install, wrap, frame, shots, sound,
    resume() { bus.resume(); sound.warm(); },
    flying: () => recs.filter((r) => !r.landed).length,
    stats: () => ({ ...counts, flying: recs.filter((r) => !r.landed).length, waiting: recs.length, shots: shots.stats(), sound: sound.stats(),
      ages: recs.filter((r) => !r.landed).map((r) => Math.round(r.age * 1000) / 1000) }),
    dispose() {
      if (undo) undo();
      recs.length = 0;
      shots.dispose();
      sound.dispose();
      bus.dispose();
    },
  };
}
