/* ============================================================================
 * dome/cut/words/devshot.js - a stand-in for the play lane's shot, for the
 * words lane's own probes only (lane WORDSHOT, round 4). OFF on the real page:
 * words/index.js mounts it only for `?wordshot=dev` or `?wordshot=ghost`.
 *
 * In round 4 the play lane resolves every shot and emits 'wordcut'; while the
 * lanes are built apart, this lane's tree still runs the round 3 play lane,
 * which shoots nothing. So that a probe can see a word shatter here, this
 * resolves shots exactly on the contract's terms: on cut.live.words as the
 * player saw it last frame, the nearest box on the aim wins with a cone of
 * PLAY.aimConeDeg, and the event is the contract's 'wordcut'.
 *   dev     a click on the flat page fires at the pointer
 *   ghost   fires by itself, every word with its own intent in turn: in its
 *           FIRST frame, on its kick (a perfect), mid drift, while it hangs, in
 *           its LAST frame, and one in six left alone to melt
 * At the merge the play lane's own shot replaces it; delete it or leave it off.
 * ==========================================================================*/

import { PLAY } from '../core/contract.js';
import { rayHitsBox, goneAt } from './cursor.js';

export const GHOST_INTENTS = Object.freeze(['first', 'kick', 'drift', 'hang', 'last', 'leave']);

/** Which intent the ghost has for the i-th word of the plan. */
export function ghostIntent(i) { return GHOST_INTENTS[((i % GHOST_INTENTS.length) + GHOST_INTENTS.length) % GHOST_INTENTS.length]; }

/**
 * Resolve a shot from origin along dir (unit) on a live list ({ n, list }): the nearest box hit, as
 * { index, dist, point }, or null.
 */
export function resolveWordShot(live, origin, dir, coneDeg = PLAY.aimConeDeg) {
  if (!live) return null;
  let best = null;
  for (let i = 0; i < live.n; i++) {
    const e = live.list[i];
    if (!e || !e.id || !(e.hw > 0)) continue;
    const s = rayHitsBox(origin, dir, e, coneDeg);
    if (s < 0 || (best && s >= best.dist)) continue;
    best = { index: i, dist: s, point: { x: origin.x + dir.x * s, y: origin.y + dir.y * s, z: origin.z + dir.z * s } };
  }
  return best;
}

/**
 * Should the ghost shoot this word now? w the word, intent its intent, t the clock, firstSeen true when the live
 * list shows it for the first time.
 */
export function ghostWants(w, intent, t, firstSeen) {
  switch (intent) {
    case 'first': return firstSeen;
    case 'kick': return t >= w.flyAt + PLAY.leadS;
    case 'drift': return t >= (w.flyAt + PLAY.leadS + w.cutAt) / 2;
    case 'hang': return t >= w.cutAt + 1;
    case 'last': return t >= goneAt(w);   // the list still holds what the player saw in its last frame
    default: return false;
  }
}

export function createDevShot({ THREE, cut, field, boot, renderer, mode }) {
  const st = { mode, fired: 0, hits: 0, byIntent: {} };
  const seen = new Set();
  const done = new Set();
  const O = { x: 0, y: 0, z: 0 };

  function fire(origin, dir, hand, intent) {
    st.fired++;
    const live = cut.live && cut.live.words;
    const hit = resolveWordShot(live, origin, dir);
    if (!hit) return false;
    const e = live.list[hit.index];
    const w = (cut.words || []).find((x) => String(x.id) === e.id);
    const t = cut.time();
    const j = cut.judge(t);
    st.hits++;
    if (intent) st.byIntent[intent] = (st.byIntent[intent] || 0) + 1;
    done.add(e.id);
    cut.emit('wordcut', { id: e.id, text: w ? w.text : '', t, err: j.err, onBeat: j.onBeat, point: hit.point, dir: { ...dir }, speed: 0, hand, strong: !!(w && w.strong) });
    return true;
  }

  // the flat page: a click fires at the pointer
  const offs = [];
  if (mode === 'dev' && THREE && renderer && renderer.domElement && boot) {
    const ray = new THREE.Raycaster(), ndc = new THREE.Vector2(), inv = new THREE.Matrix4(), o = new THREE.Vector3(), d = new THREE.Vector3();
    const onDown = (ev) => {
      if (cut.phase !== 'play') return;
      const el = renderer.domElement, rc = el.getBoundingClientRect();
      ndc.set(((ev.clientX - rc.left) / rc.width) * 2 - 1, -((ev.clientY - rc.top) / rc.height) * 2 + 1);
      const cam = typeof boot.activeCamera === 'function' ? boot.activeCamera() : boot.camera;
      ray.setFromCamera(ndc, cam);
      field.updateMatrixWorld(true);
      inv.copy(field.matrixWorld).invert();
      o.copy(ray.ray.origin).applyMatrix4(inv);
      d.copy(ray.ray.direction).transformDirection(inv);
      fire({ x: o.x, y: o.y, z: o.z }, { x: d.x, y: d.y, z: d.z }, 'mouse', 'click');
    };
    renderer.domElement.addEventListener('pointerdown', onDown);
    offs.push(() => renderer.domElement.removeEventListener('pointerdown', onDown));
  }

  return {
    /** Called by the words lane before it writes this frame's list: shoots on last frame's list. */
    step(t) {
      if (mode !== 'ghost') return;
      const live = cut.live && cut.live.words;
      if (!live || !cut.words) return;
      for (let i = 0; i < live.n; i++) {
        const e = live.list[i];
        if (!e.id || !(e.hw > 0) || done.has(e.id)) continue;
        const firstSeen = !seen.has(e.id);
        seen.add(e.id);
        const idx = cut.words.findIndex((x) => String(x.id) === e.id);
        if (idx < 0) continue;
        const w = cut.words[idx];
        const intent = ghostIntent(idx);
        if (!ghostWants(w, intent, t, firstSeen)) continue;
        // aim straight at the box's middle from the seated eye
        const L = Math.hypot(e.pos.x, e.pos.y, e.pos.z) || 1;
        fire(O, { x: e.pos.x / L, y: e.pos.y / L, z: e.pos.z / L }, idx % 2 ? 'left' : 'right', intent);
      }
    },
    stats() { return { ...st, byIntent: { ...st.byIntent } }; },
    dispose() { for (const f of offs) { try { f(); } catch (e) { /* ignore */ } } },
  };
}
