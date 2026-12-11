/* ============================================================================
 * webhost/remoteStop.js - the CCP app's stop reaches the Descent (lane
 * DESCENT-PANIC, 2026-12-11). House rule: panic always works. CCP 7.4.7 lets
 * the desktop panic key (or the stop button on its VR page) post
 * POST /api/vr/stop; the headset's next GET /api/vr/intent answers
 * { mode: 'stop', reason }. The Hypnodrome house listened since lane LISTEN;
 * this file is the Descent's ear, web mode only (webhost/host.js loads it; the
 * desktop-hosted DtRH never does).
 *
 * The rules are the house's, not new ones: engine/xr/remote.js (createRemote,
 * readIntent, intentAction; the house re-exports the same file). Poll every
 * 2 s with the same-origin cookie; the first answer after the page opens marks
 * a stop already waiting as 'note' (nothing of this page ran, nothing stops);
 * 401 or 404 ends the polling silently and the page plays on as before; a
 * refusal or a network error backs off, a 429 waits its retry_after. No
 * heartbeat: POST /api/vr/headset has no Descent place in its `where` list, so
 * the PC's VR page never shows the Descent as inside.
 *
 * A stop (any reason) while the page is open, in this order:
 *   1. the immersive session ends at once (engine/xr/session.js xr.end(), the
 *      session.end() of the session three holds)
 *   2. every sound, voice and video of the page goes silent (createMediaDoor):
 *      each <audio>/<video> that was asked to play is paused, and every
 *      AudioContext that sound went through is suspended; while the hold
 *      lasts a play() or a resume() the game asks for answers at once and
 *      plays nothing, so a lane that restarts its clip does not undo the stop
 *   3. a live descent is paused as a real hold ('dtrh:hold', engine/scene.js)
 *   4. one line on the flat page names what happened (STOP_LINE), faded in
 *      (Gentle Visuals: a fade, never a flash)
 * The player's own next press or key on the page lets the hold go (the
 * contexts this file suspended resume; nothing is played again by this file)
 * and fades the line out. The paused descent waits for the player's resume.
 *
 * createMediaDoor({ mediaProto, ctxProto, nodeProto, doc }) -> { install(), uninstall(), silence(), release(),
 *   get held, playing(), stats() }
 * installRemoteStop({ win, doc, door, fetchFn, storage, setTimer, clearTimer, endSession, record })
 *   -> { remote, stop(reason), get stopped, stats(), dispose() }
 * ==========================================================================*/

import { createRemote, intentAction } from '../engine/xr/remote.js';

/** The flat page's line after a stop: plain player copy, the house's words (dome/house/contract.js COPY.remote.stop). */
export const STOP_LINE = 'the panic key or the stop button in the CCP app on the PC stopped the descent and its sound';
/** The line's fade in and out (ms): Gentle Visuals keeps every rise at 300 ms or longer. */
export const LINE_FADE_MS = 600;
export const LINE_ID = 'dtrh-remote-stop';

/**
 * The one door every sound of the page goes through, held shut while the CCP app's stop lasts. Patches
 * HTMLMediaElement.prototype.play (every element asked to play is remembered, weakly), AudioNode.prototype.connect
 * (every context sound goes through is remembered) and AudioContext.prototype.resume. Open, each patch only forwards.
 */
export function createMediaDoor({
  mediaProto = (typeof HTMLMediaElement === 'function' ? HTMLMediaElement.prototype : null),
  ctxProto = (typeof AudioContext === 'function' ? AudioContext.prototype : (typeof webkitAudioContext === 'function' ? webkitAudioContext.prototype : null)), // eslint-disable-line no-undef
  nodeProto = (typeof AudioNode === 'function' ? AudioNode.prototype : null),
  doc = (typeof document !== 'undefined' ? document : null),
} = {}) {
  const Weak = typeof WeakRef === 'function' ? WeakRef : null;
  const els = new Set();        // WeakRef (or the element itself where WeakRef is missing)
  const seenEl = new WeakSet();
  const ctxs = new Set();
  const ours = new Set();       // the contexts this door suspended
  const S = { held: false, installed: false, silences: 0, paused: 0, suspended: 0, heldPlays: 0, heldResumes: 0, releases: 0 };
  const orig = {};

  const remember = (el) => {
    if (!el || seenEl.has(el)) return;
    seenEl.add(el);
    els.add(Weak ? new Weak(el) : el);
  };
  function eachEl(fn) {
    for (const ref of [...els]) {
      const el = Weak ? ref.deref() : ref;
      if (!el) { els.delete(ref); continue; }
      fn(el);
    }
  }
  const pauseEl = (el) => {
    try {
      if (!el.paused) { (orig.pause || el.pause).call(el); S.paused++; }
    } catch (e) { /* an element that refuses still loses its turn below */ }
  };
  function hushCtx(c) {
    try {
      if (!c || c.state !== 'running' || !orig.suspend) return;
      const p = orig.suspend.call(c);
      if (p && typeof p.catch === 'function') p.catch(() => {});
      ours.add(c); S.suspended++;
    } catch (e) { /* a closed context makes no sound */ }
  }

  return {
    install() {
      if (S.installed) return true;
      if (!mediaProto || typeof mediaProto.play !== 'function') return false;
      S.installed = true;
      orig.play = mediaProto.play;
      orig.pause = mediaProto.pause;
      mediaProto.play = function play(...a) {
        remember(this);
        if (S.held) { S.heldPlays++; pauseEl(this); return Promise.resolve(); }
        return orig.play.apply(this, a);
      };
      if (ctxProto && typeof ctxProto.resume === 'function') {
        orig.resume = ctxProto.resume;
        orig.suspend = ctxProto.suspend;
        ctxProto.resume = function resume(...a) {
          ctxs.add(this);
          if (S.held) { S.heldResumes++; return Promise.resolve(); }
          return orig.resume.apply(this, a);
        };
      }
      if (nodeProto && typeof nodeProto.connect === 'function') {
        orig.connect = nodeProto.connect;
        nodeProto.connect = function connect(...a) {
          const out = orig.connect.apply(this, a);
          try { const c = this.context; if (c) { ctxs.add(c); if (S.held) hushCtx(c); } } catch (e) { /* the connection stands */ }
          return out;
        };
      }
      return true;
    },
    uninstall() {
      if (!S.installed) return;
      mediaProto.play = orig.play;
      if (orig.resume) ctxProto.resume = orig.resume;
      if (orig.connect) nodeProto.connect = orig.connect;
      S.installed = false;
    },
    /** Shut the door: every playing element paused, every running context suspended, until release(). */
    silence() {
      S.held = true; S.silences++;
      try { if (doc && typeof doc.querySelectorAll === 'function') for (const el of doc.querySelectorAll('audio, video')) remember(el); } catch (e) { /* the remembered ones still go */ }
      eachEl(pauseEl);
      for (const c of [...ctxs]) { if (c && c.state === 'closed') { ctxs.delete(c); continue; } hushCtx(c); }
    },
    /** Open the door again: the contexts it suspended resume; no element is played again from here. */
    release() {
      if (!S.held) return false;
      S.held = false; S.releases++;
      for (const c of [...ours]) {
        try { if (c.state === 'suspended' && orig.resume) { const p = orig.resume.call(c); if (p && typeof p.catch === 'function') p.catch(() => {}); } } catch (e) { /* ignore */ }
      }
      ours.clear();
      return true;
    },
    get held() { return S.held; },
    /** How many remembered elements are playing now (0 after silence()). */
    playing() { let n = 0; eachEl((el) => { if (!el.paused) n++; }); return n; },
    stats() {
      let elements = 0; eachEl(() => { elements++; });
      let running = 0; for (const c of ctxs) if (c && c.state === 'running') running++;
      return { installed: S.installed, held: S.held, elements, playing: this.playing(), contexts: ctxs.size, running,
        silences: S.silences, paused: S.paused, suspended: S.suspended, heldPlays: S.heldPlays, heldResumes: S.heldResumes, releases: S.releases };
    },
  };
}

/** The flat page's line: built once, faded in on a stop, faded out on the player's press. */
function createLine(doc) {
  let el = null;
  function build() {
    if (el || !doc || typeof doc.createElement !== 'function' || !doc.body) return el;
    el = doc.createElement('div');
    el.id = LINE_ID;
    el.setAttribute('role', 'status');
    el.setAttribute('aria-live', 'polite');
    el.style.cssText = [
      'position:fixed', 'left:50%', 'top:16%', 'transform:translateX(-50%)', 'max-width:min(86vw,760px)',
      'padding:14px 22px', 'border-radius:12px', 'background:rgba(10,4,16,.88)', 'border:1px solid rgba(255,105,180,.45)',
      'color:#ffe6f3', 'font:600 18px/1.4 system-ui,-apple-system,"Segoe UI",sans-serif', 'text-align:center',
      'z-index:2147483000', 'pointer-events:none', 'opacity:0', `transition:opacity ${LINE_FADE_MS}ms ease`,
    ].join(';');
    doc.body.appendChild(el);
    return el;
  }
  return {
    show(text) {
      const e = build();
      if (!e) return false;
      e.textContent = text;
      e.hidden = false;
      // the next frame starts the fade from 0, so the line never pops in at full strength
      const raf = typeof requestAnimationFrame === 'function' ? requestAnimationFrame : (fn) => setTimeout(fn, 16);
      raf(() => { e.style.opacity = '1'; });
      return true;
    },
    hide() { if (el) el.style.opacity = '0'; },
    get text() { return el ? el.textContent : null; },
    get shown() { return !!(el && el.style.opacity === '1'); },
  };
}

export function installRemoteStop({
  win = (typeof window !== 'undefined' ? window : null),
  doc = (typeof document !== 'undefined' ? document : null),
  door = createMediaDoor({ doc }),
  fetchFn = (typeof fetch === 'function' ? fetch.bind(globalThis) : null),
  storage = null,
  setTimer, clearTimer,
  // the session module is the engine's own (the same instance scene.js installed); loaded once, used at once on a stop
  loadSession = () => import('../engine/xr/session.js'),
  endSession = null,
  line = null,
  record = () => {},
} = {}) {
  const st = { stops: 0, noted: 0, ignored: 0, ended: 0, holds: 0, lastReason: null, stopped: false };
  if (door) { try { door.install(); } catch (e) { record('remote-stop-door-failed', { error: String(e && e.message || e) }); } }
  const flat = line || createLine(doc);

  let xrMod = null;
  if (!endSession && typeof loadSession === 'function') {
    try { Promise.resolve(loadSession()).then((m) => { xrMod = m; }, () => {}); } catch (e) { /* no headset module: nothing to end */ }
  }
  function endNow() {
    if (endSession) return !!endSession();
    const xr = xrMod && xrMod.xr;
    return !!(xr && typeof xr.end === 'function' && xr.end());
  }

  let offPress = null;
  function armRelease() {
    if (offPress || !win || typeof win.addEventListener !== 'function') return;
    const onPress = (e) => {
      if (e && e.isTrusted === false) return;   // only the player's own hand lets the stop go
      if (offPress) { offPress(); offPress = null; }
      st.stopped = false;
      try { if (door) door.release(); } catch (err) { /* ignore */ }
      flat.hide();
      record('remote-stop-released', {});
    };
    win.addEventListener('pointerdown', onPress, true);
    win.addEventListener('keydown', onPress, true);
    offPress = () => { win.removeEventListener('pointerdown', onPress, true); win.removeEventListener('keydown', onPress, true); };
  }

  function stop(reason) {
    st.stops++; st.lastReason = reason || 'user'; st.stopped = true;
    try { if (endNow()) st.ended++; } catch (e) { record('remote-stop-end-failed', { error: String(e && e.message || e) }); }
    try { if (door) door.silence(); } catch (e) { record('remote-stop-silence-failed', { error: String(e && e.message || e) }); }
    try { if (win && typeof win.dispatchEvent === 'function' && typeof CustomEvent === 'function') { win.dispatchEvent(new CustomEvent('dtrh:hold', { detail: { reason: st.lastReason } })); st.holds++; } }
    catch (e) { record('remote-stop-hold-failed', { error: String(e && e.message || e) }); }
    try { flat.show(STOP_LINE); } catch (e) { /* the stop stands without its line */ }
    armRelease();
    record('remote-stop', { reason: st.lastReason });
  }

  function onIntent(it, { first = false } = {}) {
    const what = intentAction(it, { first });
    if (what === 'note') { st.noted++; record('remote-stop-noted', {}); return; }
    if (what === 'stop') { stop(it.reason); return; }
    st.ignored++;   // a pick (drift, session, play) is the house's; the Descent takes none
  }

  const remote = createRemote({ fetchFn, storage, heartbeat: false, onIntent,
    ...(setTimer ? { setTimer } : {}), ...(clearTimer ? { clearTimer } : {}),
    onStatus: (s) => record('remote-status', { status: s }) });
  remote.start();

  return {
    remote,
    stop,
    get stopped() { return st.stopped; },
    stats: () => ({ ...st, line: flat.text, lineShown: flat.shown, remote: remote.stats(), door: door ? door.stats() : null }),
    dispose() {
      remote.stop();
      if (offPress) { offPress(); offPress = null; }
      try { if (door) { door.release(); door.uninstall(); } } catch (e) { /* ignore */ }
    },
  };
}
