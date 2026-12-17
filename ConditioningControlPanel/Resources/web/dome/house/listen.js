/* ============================================================================
 * dome/house/listen.js - what the house does with the CCP app's picks (lane
 * LISTEN, 2026-12-10): remote.js hears them, this file moves the player with
 * the house's own moves (the same ones the doors and the pickers call), never
 * a page load (a load ends the immersive session).
 *
 *   inside the headset  drift -> Drift (the niche first, when one is sent);
 *                       session / play -> that picker with the show or the
 *                       difficulty, then the video started as its card would
 *                       be; a short line in the room names what arrived
 *   the flat page       the pick only renames the enter button and waits: the
 *                       player's own press enters VR, and the session's start
 *                       lands them there
 *   stop                from every place and while paused: everything stops
 *                       and the page goes back to the doors with the stop card
 *                       (the house's own card look); a pick waiting on the
 *                       enter button is dropped
 *   gentle              every pick carries Gentle Visuals onto the dome's one
 *                       motion setting (remote.js gentlePlan)
 * A first-timer still gets card 1: a pick that lands them before the doors
 * card came says the doors moment once they are there (HELP shows each card
 * once per player).
 *
 * installListen({ house, xr, presets, motion, storage, remote, actions, line, button })
 *   actions = { toDoors(), enterDrift(), openPicker(kind, { session, difficulty }) -> Promise, playId(id) -> bool, stop(reason),
 *     bridge({ url, token }) (lane PAGE: the pairing with the CCP app's bridge, from any pick that carries one),
 *     hasShow(id) -> true | false | null (round 14: false = the video has no Deeper show, a deeper pick plays plain) }
 *   line = { say(text) } (createSentLine below), button = { set(text | null) } (enterButton below)
 *   -> { onIntent(intent, { first }), restore() (preview bug 2: the pick kept across a page load), pending, stats(), dispose() }
 * ==========================================================================*/

import { MOMENTS } from './contract.js';
import { REMOTE, intentAction, sentLine, enterLabel, missingLine, noShowLine, gentlePlan, staleIntent, readIntent } from './remote.js';
import { buildPill } from './help/hud.js';

export const LINE = Object.freeze({ holdS: 4, fadeS: 0.3, layout: Object.freeze({ az: 0, el: -14, distanceM: 1.0 }), opacity: 0.9 });

/**
 * Preview bug 2 (12 Dec, ccp-bugs #1861): the pick waiting on the Enter button is also kept in storage, so a page load
 * between the PC's send and the press (the headset browser loading the page again: a black window and a second Enter VR)
 * still lands it. The remote never hears that pick again after a load, because its id is stored as taken. Kept at most
 * keepMs from the first time it armed (the website keeps an intent ten minutes); dropped when it lands, on a stop, and
 * when a newer pick arrives.
 */
export const ARMED = Object.freeze({ key: 'vr-remote:armed', keepMs: 10 * 60 * 1000 });

export function installListen({ house, xr, presets = null, motion = null, storage = null, actions, line = null, button = null, now = () => Date.now() } = {}) {
  const st = { pending: null, seq: 0, got: 0, stops: 0, noted: 0, armed: 0, landed: 0, missing: 0, plain: 0, said: null, restored: 0 };
  // preview bug 2: the armed pick in storage ({ it, at }); at is when it first armed, so a load never makes it younger
  let keptAt = null;
  const drop = () => { if (typeof storage.removeItem === 'function') storage.removeItem(ARMED.key); else storage.setItem(ARMED.key, ''); };
  function keep(it) {
    if (!storage) return;
    try {
      if (it) {
        if (keptAt == null) keptAt = now();
        storage.setItem(ARMED.key, JSON.stringify({ it, at: keptAt }));
      } else { keptAt = null; drop(); }
    } catch (e) { /* private mode: this page keeps it in memory only */ }
  }
  const offs = [];
  const nicheName = (id) => {
    const list = presets && typeof presets.list === 'function' ? presets.list() : presets && Array.isArray(presets.list) ? presets.list : [];
    const p = (list || []).find((x) => x && x.id === id);
    return p ? p.name : null;
  };
  const say = (text) => { st.said = text; if (line) { try { line.say(text); } catch (e) { /* the move happens anyway */ } } };
  // lane PICKER: the pick rides along, so the button can show its video's thumbnail beside the words
  const label = (text, it = null) => { if (button) { try { button.set(text, it); } catch (e) { /* ignore */ } } };

  function gentle(on) {
    if (!motion || typeof motion.set !== 'function') return;
    let lowered = false;
    try { lowered = !!(storage && storage.getItem(REMOTE.loweredKey) === '1'); } catch (e) { lowered = false; }
    const plan = gentlePlan(on, motion.level, lowered);
    if (plan.set) { try { motion.set(plan.set, 'ccp'); } catch (e) { /* the setting is best effort */ } }
    try { if (storage) storage.setItem(REMOTE.loweredKey, plan.lowered ? '1' : '0'); } catch (e) { /* private mode */ }
  }

  async function land(it) {
    const my = ++st.seq;
    if (it.niche && presets && typeof presets.pick === 'function' && nicheName(it.niche)) { try { presets.pick(it.niche, 'ccp'); } catch (e) { /* ignore */ } }
    say(sentLine(it, { nicheName: it.niche ? nicheName(it.niche) : null }));
    if (it.mode === 'drift') await actions.enterDrift();
    else {
      const ok = await actions.openPicker(it.mode === 'play' ? 'play' : 'session', it.mode === 'play' ? { difficulty: it.difficulty } : { session: it.show });
      if (ok === false || my !== st.seq) return;
      if (!actions.playId(it.track)) { st.missing++; say(missingLine(it)); }
      // round 14 (lane POOL-A): the Deeper show asked for on a video with none: the session plays plain, and the line says so
      else if (it.mode === 'session' && it.show === 'deeper' && typeof actions.hasShow === 'function' && actions.hasShow(it.track) === false) { st.plain++; say(noShowLine(it)); }
    }
    if (my !== st.seq) return;
    st.landed++;
    if (!house.seen('c1')) house.moment(MOMENTS.c1);
  }

  function onIntent(it, { first = false } = {}) {
    if (!it) return;
    st.got++;
    const what = intentAction(it, { inside: !!(xr && xr.presenting), first });
    if (what === 'note') { st.noted++; return; }
    // lane PAGE: the pairing with the CCP app's bridge rides in every pick (house/bridgeDoor.js takes it)
    if (it.bridge && typeof actions.bridge === 'function') { st.bridged = (st.bridged || 0) + 1; try { actions.bridge(it.bridge); } catch (e) { /* the pick goes on */ } }
    if (what === 'stop') {
      st.stops++; st.seq++;
      st.pending = null;
      keep(null);
      label(null);
      actions.stop(it.reason);
      return;
    }
    gentle(it.gentle);
    if (what === 'arm') {
      if (st.pending && st.pending.id !== it.id) keptAt = null;   // a newer pick: its own ten minutes
      st.armed++; st.pending = it; keep(it);
      st.label = enterLabel(it, { nicheName: it.niche ? nicheName(it.niche) : null }); label(st.label, it); return;
    }
    st.pending = null;
    keep(null);
    land(it);
  }

  /** Preview bug 2: the pick kept from before this page loaded, armed again (once, while fresh); returns it, else null. */
  function restore() {
    if (!storage) return null;
    let j = null;
    try { j = JSON.parse(storage.getItem(ARMED.key) || 'null'); } catch (e) { j = null; }
    try { drop(); } catch (e) { /* ignore */ }
    if (!j || typeof j !== 'object' || !(now() - Number(j.at) < ARMED.keepMs)) return null;
    const it = readIntent(j.it);
    if (!it || it.mode === 'stop' || staleIntent(it, now())) return null;
    st.restored++;
    keptAt = Number(j.at);
    onIntent(it, { first: false });
    return it;
  }

  if (xr && typeof xr.on === 'function') {
    // lane LINK: a pick that waited on the button past ten minutes is dropped, not landed
    offs.push(xr.on('start', () => { const it = st.pending; st.pending = null; if (it) keep(null); if (it && staleIntent(it, now())) { st.stale = (st.stale || 0) + 1; label(null); return; } if (it) land(it); }));
    offs.push(xr.on('end', () => { if (st.pending) label(st.label, st.pending); }));
  }
  return {
    onIntent,
    restore,
    get pending() { return st.pending; },
    stats: () => ({ pending: st.pending ? st.pending.mode : null, got: st.got, stops: st.stops, noted: st.noted, armed: st.armed, landed: st.landed, missing: st.missing, plain: st.plain, said: st.said, bridged: st.bridged || 0, restored: st.restored }),
    dispose() { for (const o of offs) { try { o(); } catch (e) { /* ignore */ } } },
  };
}

/**
 * The enter button (the session's #enter-vr): a pick's name while one waits, the session's own word otherwise.
 * Lane PICKER (2026-12-10, the owner: "we show the thumbnail too"): with thumbOf(pick) -> an image address or null, a
 * waiting Session or Play pick shows its video's thumbnail at the left of the words (THUMB). A picture that does not load
 * (the PC not trusted yet, no CCP app) leaves the words alone; refresh() asks again (the bridge just came on).
 */
export const THUMB = Object.freeze({ w: 96, h: 54 });
export function enterButton({ doc = (typeof document !== 'undefined' ? document : null), presenting = () => false, thumbOf = null } = {}) {
  let text = null, pick = null, drawn = null;
  const thumb = () => {
    if (!text || !pick || typeof thumbOf !== 'function') return null;
    try { const u = thumbOf(pick); return typeof u === 'string' && u ? u : null; } catch (e) { return null; }
  };
  function render() {
    const b = doc && doc.getElementById('enter-vr');
    if (!b || presenting()) return;
    const src = thumb();
    const sig = (text || '') + '|' + (src || '');
    if (src && drawn === sig && typeof b.querySelector === 'function' && b.querySelector('#enter-vr-thumb')) return;   // the same picture: never loaded twice
    drawn = sig;
    if (!src) { b.textContent = text || 'Enter VR'; if (b.style) { b.style.display = ''; b.style.alignItems = ''; b.style.gap = ''; } return; }
    const img = doc.createElement('img');
    img.id = 'enter-vr-thumb';
    img.alt = '';
    img.decoding = 'async';
    img.style.cssText = `width:${THUMB.w}px;height:${THUMB.h}px;object-fit:cover;border-radius:6px;flex:none;background:rgba(255,105,180,.12)`;
    img.onerror = () => { if (img.parentNode) img.parentNode.removeChild(img); };
    img.src = src;
    const words = doc.createElement('span');
    words.textContent = text;
    b.replaceChildren(img, words);
    if (b.style) { b.style.display = 'inline-flex'; b.style.alignItems = 'center'; b.style.gap = '14px'; }
  }
  return {
    set(t, it = null) { text = t || null; pick = text ? it : null; render(); },
    /** Lane PICKER: draw again (a thumbnail that could not be reached before may be now). */
    refresh() { render(); },
    get text() { return text; },
    get thumb() { return thumb(); },
  };
}

/** The short line in the room (head locked, low in the view, the away line's look): shown LINE.holdS, faded in and out. */
export function createSentLine({ THREE, kit, xr, createCanvas = null }) {
  let panel = null, text = null, left = 0, a = 0, shown = 0;
  function build() {
    if (panel) { panel.dispose(); panel = null; }
    // lane ONBOARD (director's note): the line was too small to read; drawn as the help lane's pill, 2.4 degree words that shrink to 1.5 for a long title
    panel = buildPill({ THREE, kit, createCanvas, text, icon: false, deg: Math.max(1.5, Math.min(2.4, 110 / Math.max(1, text.length))), name: 'house-remote-line' }).panel;
    panel.placeAt(LINE.layout);
    panel.setOpacity(0);
    panel.update(0);
  }
  const offs = [];
  offs.push(xr.on('frame', (dt) => {
    if (!panel) return;
    const parent = xr.headLocked || xr.head;
    if (xr.presenting && parent && panel.mesh.parent !== parent) parent.add(panel.mesh);
    left = Math.max(0, left - (Number(dt) || 0));
    const want = left > 0 && xr.presenting ? LINE.opacity : 0;
    const step = ((Number(dt) || 0) / LINE.fadeS) * LINE.opacity;
    a = want > a ? Math.min(want, a + step) : Math.max(want, a - step);
    panel.setOpacity(a);
    if (a > 0) shown++;
  }));
  offs.push(xr.on('end', () => { left = 0; a = 0; if (panel) panel.setOpacity(0); }));
  return {
    say(t) { text = String(t || ''); build(); left = LINE.holdS; },
    state: () => ({ text, left: +left.toFixed(2), opacity: +a.toFixed(2), shown }),
    dispose() { for (const o of offs) { try { o(); } catch (e) { /* ignore */ } } if (panel) { panel.dispose(); panel = null; } },
  };
}
