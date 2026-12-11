/* ============================================================================
 * xrEnds.js - the ends of a run in the headset (VR wave 5, lane H).
 *
 * In an immersive WebXR session only the WebGL canvas reaches the headset, so
 * the DOM that closes a descent is invisible there: the Surfacing white-out,
 * the recap card with its payout, plan row and the Again and Surface buttons,
 * the warm edge bloom on a streak, the caption, reroll and resist the in-tube
 * draft and the draft rooms lay over their 3D cards, and the old draft table
 * the game falls back on when no 3D cards were attached. This module draws each
 * of them in the world, fed by ONE source: the run-ends seam on the live
 * overlays (game/overlays.js onRunEnds: observe / snapshot), which carries the
 * very words the DOM shows, plus momentFeel's bloom (observeMoments) and the
 * draft chrome the seam points at (draftChromes, read as the DOM shows it).
 *
 * A press never copies game logic: it clicks the DOM control itself (the
 * seam's press functions), so the module's own listener runs, and only while
 * that control is really up. A link the headset cannot open (the plan row) is
 * drawn as the DOM draws it but takes no press and says "on your desktop".
 *
 * Where things live: the Surfacing and the bloom are shells round the eyes on
 * xr.head (engine/xr/fx/washShell.js); the recap and the table hang in
 * xr.rigLocked at 1.6 m where the head looked when they opened, facing the
 * player and a little low; the draft chrome sits under the parked cards.
 *
 * Comfort: the Surfacing never passes 72 % cover at 82 % of the CSS white
 * (engine/xr/ends/looks.js SURFACING), the bloom never passes half strength,
 * nothing rises faster than 300 ms, nothing moves toward the face. All timing
 * runs on the session's own frame clock (xr 'frame'), never on window timers
 * or rAF, which the session holds while presenting.
 *
 * Attach: autoInstall() (loaded by overlays.js only on the web page with the
 * browser stand-in host) follows the live seam at once; it mounts on xr
 * 'start', draws on 'frame' and unmounts on 'end', freeing every texture.
 * Inside the desktop app this file is never imported.
 * ==========================================================================*/

import { onRunEnds } from './overlays.js';
import * as E from '../engine/xr/ends/index.js';
import { createWashShell } from '../engine/xr/fx/washShell.js';
import { createChannel, channelAt, channelTo, channelSet } from '../engine/xr/fx/ease.js';
import { createImageLoader } from '../engine/xr/fx/tiles.js';

const DEG = 180 / Math.PI;
const defaultCanvas = (w, h) => {
  if (typeof document !== 'undefined' && document.createElement) {
    const c = document.createElement('canvas');
    c.width = w; c.height = h;
    return c;
  }
  if (typeof OffscreenCanvas !== 'undefined') return new OffscreenCanvas(w, h);
  throw new Error('xr ends: no canvas available');
};

/** Read one .cf-boonpick chrome root the way the DOM shows it (caption text, which buttons are up, their labels). */
export function readChrome(root, cache = null) {
  if (!root || root.hidden || root.isConnected === false) return null;
  let parts = cache ? cache.get(root) : null;
  if (!parts) {
    const find = (sel) => { try { return root.querySelector ? root.querySelector(sel) : null; } catch (e) { return null; } };
    parts = { cap: find('.cf-boonpick-cap'), reroll: find('.cf-boonpick-reroll'), resist: find('.cf-boonpick-resist') };
    if (cache) cache.set(root, parts);
  }
  const btn = (el) => (el ? { el, label: el.textContent || '', shown: !el.hidden, enabled: !el.disabled } : null);
  return { root, caption: parts.cap ? (parts.cap.textContent || '') : '', reroll: btn(parts.reroll), resist: btn(parts.resist) };
}

/**
 * createXrEnds({ THREE, kit, xr, source?, createCanvas?, loadImage?, resolveUrl? })
 * kit = the engine/xr/ui exports. Returns { mount(), unmount(), tick(dt), handle(type, data), setSource(seam), state, world }.
 * The recap and table data are kept from the first event on, mounted or not, so a session that starts at the recap shows it.
 */
export function createXrEnds({ THREE, kit, xr = null, source = null, createCanvas = defaultCanvas,
  loadImage = createImageLoader(), resolveUrl = (u) => u } = {}) {

  // ---------------- state (kept whether or not a session is up) ----------------
  const state = { recap: null, draft: null };
  let src = null, offObs = null, offMoments = null;

  // ---------------- world (only while mounted) ----------------
  let mounted = false;
  let t = 0;                 // ms on the session frame clock
  let W = null;
  const washCh = createChannel(0);
  const bloomCh = createChannel(0);
  let bloomOutAt = Infinity, bloomOutMs = 0;
  let nextPoll = 0;
  const chromeCache = new WeakMap();

  const recapUp = () => !!(src && src.recapUp && src.recapUp() && (!src.alive || src.alive()));
  const draftUp = () => !!(src && src.draftUp && src.draftUp() && (!src.alive || src.alive()));
  const headYawDeg = () => {
    const h = xr && xr.headLocked;
    return h && h.rotation && Number.isFinite(h.rotation.y) ? -h.rotation.y * DEG : 0;
  };

  // ---------------- source ----------------
  function setSource(s) {
    if (s === src) return;
    for (const off of [offObs, offMoments]) { try { if (typeof off === 'function') off(); } catch (e) { /* ignore */ } }
    offObs = null; offMoments = null;
    src = s || null;
    state.recap = null; state.draft = null;
    if (!src) { if (mounted) { dropCard(); dropTable(); } return; }
    try { offObs = src.observe((type, data) => handle(type, data)); } catch (e) { offObs = null; }
    try { offMoments = src.observeMoments ? src.observeMoments((type, data) => onMoment(type, data)) : null; } catch (e) { offMoments = null; }
    catchUp();
  }

  /** Take the seam's snapshot: the recap, its payout and plan, the table, and (mounted) the wash where it stands. */
  function catchUp() {
    if (!src || typeof src.snapshot !== 'function') return;
    let snap = null;
    try { snap = src.snapshot(); } catch (e) { snap = null; }
    if (!snap) return;
    state.recap = snap.recap ? { view: snap.recap, payout: snap.payout || null, plan: snap.plan || null, late: true } : null;
    state.draft = snap.draft || null;
    if (mounted) {
      if (snap.wash) setWashFrom(snap.wash);
      if (state.recap) buildCard(true);
      if (state.draft) syncTable();
    }
  }

  function setWashFrom(w) {
    const since = Math.max(0, Number(w.sinceMs) || 0);
    if (w.phase === 'in') {
      const dur = Math.max(E.SURFACING.minRiseMs, Number(w.inMs) || 0);
      washCh.from = 0; washCh.to = 1; washCh.t0 = t - since; washCh.dur = dur;
    } else if (w.phase === 'out') {
      washCh.from = 1; washCh.to = 0; washCh.t0 = t - since; washCh.dur = Math.max(E.SURFACING.minRiseMs, Number(w.outMs) || 0);
    } else channelSet(washCh, 1);   // at the peak or holding there
  }

  // ---------------- events ----------------
  function handle(type, d) {
    const data = d || {};
    switch (type) {
      case 'wash': {
        if (!mounted) return;
        if (data.phase === 'in') channelTo(washCh, 1, t, Math.max(E.SURFACING.minRiseMs, Number(data.inMs) || 0));
        else if (data.phase === 'peak') { if (channelAt(washCh, t) < 1 && washCh.to !== 1) channelTo(washCh, 1, t, E.SURFACING.minRiseMs); }
        else if (data.phase === 'out') channelTo(washCh, 0, t, Math.max(E.SURFACING.minRiseMs, Number(data.outMs) || 0));
        else if (data.phase === 'done') { if (washCh.to !== 0) channelTo(washCh, 0, t, E.SURFACING.minRiseMs); }
        else if (data.phase === 'cancel') channelTo(washCh, 0, t, E.SURFACING.cancelOutMs);
        return;
      }
      case 'recap':
        state.recap = { view: data, payout: null, plan: null, late: false };
        if (mounted) buildCard(false);
        return;
      case 'payout':
        if (!state.recap) return;
        state.recap.payout = data;
        if (mounted && W && W.card) W.card.card.setPayout(data.rows, t);
        return;
      case 'plan':
        if (!state.recap) return;
        state.recap.plan = data;
        if (mounted && W && W.card) W.card.card.setPlan(data, t);
        return;
      case 'draft':
        state.draft = data;
        if (mounted) syncTable();
        return;
      case 'draft-end':
        state.draft = null;
        if (mounted) fadeTable();
        return;
      default:
    }
  }

  function onMoment(type, d) {
    if (type !== 'bloom' || !mounted || !d) return;
    const top = Math.min(E.BLOOM.maxPeak, Math.max(0, Number(d.peak) || 0));
    if (!(top > 0)) return;
    const inMs = Math.max(E.BLOOM.minRiseMs, Number(d.inMs) || 0);
    channelTo(bloomCh, Math.max(channelAt(bloomCh, t), top), t, inMs);   // a new bloom takes over from where the old one is
    bloomOutAt = t + inMs + Math.max(0, Number(d.holdMs) || 0);
    bloomOutMs = Math.max(E.BLOOM.minRiseMs, Number(d.outMs) || 0);
    if (W && W.bloom && d.rgb) W.bloom.setGradient(E.bloomStops(d.rgb, d.clearPct));
  }

  // ---------------- sheets ----------------
  const sheet = (obj, inMs) => ({ ...obj, fade: channelTo(createChannel(0), 1, t, inMs), dying: false });

  function place(panel, az, p) {
    panel.placeAt({ az, el: p.el, distanceM: p.distanceM });
    const parent = xr && xr.rigLocked;
    if (parent && panel.mesh.parent !== parent) parent.add(panel.mesh);
    panel.bindRays(xr);
  }

  function buildCard(late) {
    dropCard();
    const r = state.recap;
    if (!r || !W) return;
    // presses go to the DOM buttons themselves, and only while the DOM recap is really up
    const guard = (b) => (b ? { label: b.label, press: () => { if (recapUp() && b.press) b.press(); } } : null);
    const view = { ...r.view, again: guard(r.view.again), surface: guard(r.view.surface) };
    const card = E.createRecapCard({ THREE, kit, view, now: t, createCanvas, late: !!(late || r.late), renderOrder: E.ORDER.sheet });
    if (r.payout) card.setPayout(r.payout.rows, t, !!(late || r.late));
    if (r.plan) card.setPlan(r.plan, t, !!(late || r.late));
    E.placePivot(card.object3D, { az: headYawDeg(), el: E.PLACE.recap.el, distanceM: E.PLACE.recap.distanceM });
    if (xr && xr.rigLocked) xr.rigLocked.add(card.object3D);
    card.bindRays(xr);   // its buttons take the ray, and the card keeps every other press off the game
    card.setOpacity(0);
    W.card = sheet({ card }, E.RECAP.inMs);
  }
  function dropCard() {
    if (W && W.card) { W.card.card.dispose(); W.card = null; }
  }

  function syncTable() {
    const d = state.draft;
    if (!W || !d) return;
    const guarded = {
      ...d,
      options: (d.options || []).map((o) => ({ ...o, press: () => { if (draftUp() && o.press) o.press(); } })),
      reroll: d.reroll ? { ...d.reroll, press: () => { if (draftUp() && d.reroll.press) d.reroll.press(); } } : null,
      resist: d.resist ? { ...d.resist, press: () => { if (draftUp() && d.resist.press) d.resist.press(); } } : null,
    };
    if (W.table && !W.table.dying && W.table.table.count === guarded.options.length) { W.table.table.setView(guarded); return; }
    dropTable();
    const table = E.createTableSheet({ THREE, kit, view: guarded, createCanvas, loadImage, resolveUrl, renderOrder: E.ORDER.sheet });
    place(table.panel, headYawDeg(), E.PLACE.table);
    table.panel.setOpacity(0);
    W.table = sheet({ table }, E.TABLE.inMs);
  }
  function fadeTable() {
    if (W && W.table && !W.table.dying) {
      W.table.dying = true;
      W.table.table.panel.unbindRays();
      channelTo(W.table.fade, 0, t, E.TABLE.outMs);
    }
  }
  function dropTable() {
    if (W && W.table) { W.table.table.dispose(); W.table = null; }
  }

  function pollChrome() {
    let seen = null;
    const roots = src && src.draftChromes ? src.draftChromes() : null;
    if (roots) {
      for (let i = 0; i < roots.length; i++) {
        seen = readChrome(roots[i], chromeCache);
        if (seen) break;
      }
    }
    if (seen) {
      if (!W.chrome || W.chrome.dying) {
        if (W.chrome) { W.chrome.sheet.dispose(); W.chrome = null; }
        const live = { root: null, reroll: null, resist: null };
        // a press clicks the DOM button itself, and only while its chrome is up and the button shown
        const click = (k) => () => {
          const cur = readChrome(live.root, chromeCache);
          const b = cur && cur[k];
          if (b && b.shown && b.enabled && b.el && typeof b.el.click === 'function') b.el.click();
        };
        const s = E.createChromeSheet({ THREE, kit, createCanvas, onReroll: click('reroll'), onResist: click('resist'), renderOrder: E.ORDER.sheet });
        place(s.panel, E.PLACE.chrome.az, E.PLACE.chrome);
        s.panel.setOpacity(0);
        W.chrome = { ...sheet({ sheet: s }, E.CHROME.fadeMs), live };
      }
      W.chrome.live.root = seen.root;
      W.chrome.sheet.set({ caption: seen.caption, reroll: seen.reroll, resist: seen.resist });
    } else if (W.chrome && !W.chrome.dying) {
      W.chrome.dying = true;
      W.chrome.sheet.panel.unbindRays();
      channelTo(W.chrome.fade, 0, t, E.CHROME.fadeMs);
    }
  }

  // ---------------- mount / unmount ----------------
  function mount() {
    if (mounted) return;
    mounted = true;
    t = 0;
    channelSet(washCh, 0); channelSet(bloomCh, 0); bloomOutAt = Infinity;
    const geo = new THREE.SphereGeometry(0.5, 32, 16);
    const wash = createWashShell({ THREE, name: 'xr-ends-surfacing', geometry: geo, renderOrder: E.ORDER.wash });
    wash.setGradient(E.surfacingStops());
    const bloom = createWashShell({ THREE, name: 'xr-ends-bloom', geometry: geo, renderOrder: E.ORDER.bloom });
    bloom.setGradient(E.bloomStops());
    const head = xr && xr.head;
    if (head && head.add) { head.add(wash.mesh); head.add(bloom.mesh); }
    W = { geo, wash, bloom, card: null, table: null, chrome: null };
    nextPoll = 0;
    if (src) catchUp();
  }

  function unmount() {
    if (!mounted) return;
    mounted = false;
    if (W) {
      dropCard(); dropTable();
      if (W.chrome) W.chrome.sheet.dispose();
      W.wash.dispose(); W.bloom.dispose();
      try { W.geo.dispose(); } catch (e) { /* ignore */ }
    }
    W = null;
  }

  // ---------------- per frame ----------------
  function stepCard(s, isUp) {
    const card = s.card;
    if (!s.dying && !isUp) {
      s.dying = true;
      card.unbindRays();   // a fading card never takes another press
      channelTo(s.fade, 0, t, Math.max(E.SURFACING.minRiseMs, E.RECAP.outMs));
    }
    const a = channelAt(s.fade, t);
    card.setOpacity(a);
    return s.dying && a <= 0.001;
  }

  function tick(dt) {
    if (!mounted || !W) return;
    t += Math.max(0, Math.min(0.1, Number(dt) || 0)) * 1000;

    W.wash.setOpacity(channelAt(washCh, t) * E.SURFACING.peakOpacity);
    if (t >= bloomOutAt) { channelTo(bloomCh, 0, t, bloomOutMs); bloomOutAt = Infinity; }
    W.bloom.setOpacity(channelAt(bloomCh, t));

    if (W.card) {
      const up = recapUp() && !!state.recap;
      const done = stepCard(W.card, up);
      W.card.card.update(t);
      if (done) { dropCard(); if (!recapUp()) state.recap = null; }
    }
    if (W.table) {
      const up = draftUp() && !!state.draft;
      if (!up && !W.table.dying) fadeTable();
      W.table.table.panel.setOpacity(channelAt(W.table.fade, t));
      W.table.table.update(t);
      if (W.table.dying && channelAt(W.table.fade, t) <= 0.001) dropTable();
    }
    if (t >= nextPoll) { nextPoll = t + E.CHROME.pollMs; pollChrome(); }
    if (W.chrome) {
      W.chrome.sheet.panel.setOpacity(channelAt(W.chrome.fade, t));
      W.chrome.sheet.update(t);
      if (W.chrome.dying && channelAt(W.chrome.fade, t) <= 0.001) { W.chrome.sheet.dispose(); W.chrome = null; }
    }
  }

  if (source) setSource(source);

  return {
    mount, unmount, tick, handle, setSource,
    get mounted() { return mounted; },
    get world() { return W; },
    get clock() { return t; },
    state,
    channels: { wash: washCh, bloom: bloomCh },
  };
}

/**
 * Wire an xr session (the engine/xr/session.js contract) to the live run-ends seam: follow it at once, mount on
 * 'start', draw on 'frame', unmount on 'end'. Returns { presenter, dispose }.
 */
export function installXrEnds({ THREE, kit, xr, onEnds = onRunEnds, ...opts } = {}) {
  if (!xr || typeof xr.on !== 'function') return null;
  const presenter = createXrEnds({ THREE, kit, xr, ...opts });
  let offFrame = null;
  const offEnds = onEnds((seam) => presenter.setSource(seam));
  const onStart = () => {
    presenter.mount();
    if (!offFrame) offFrame = xr.on('frame', (dt) => presenter.tick(dt));
  };
  const onEnd = () => {
    if (offFrame) { try { offFrame(); } catch (e) { /* ignore */ } offFrame = null; }
    presenter.unmount();
  };
  const offStart = xr.on('start', onStart);
  const offEnd = xr.on('end', onEnd);
  if (xr.presenting) onStart();
  return {
    presenter,
    dispose() {
      onEnd();
      presenter.setSource(null);
      for (const off of [offEnds, offStart, offEnd]) { try { if (typeof off === 'function') off(); } catch (e) { /* ignore */ } }
    },
  };
}

let installed = null;
/** Loaded by overlays.js on the web page only: bring in three, the session and the kit, then follow the seam. */
export async function autoInstall() {
  if (installed) return installed;
  installed = (async () => {
    const [THREE, session, kit] = await Promise.all([
      import('three'),
      import('../engine/xr/session.js'),
      import('../engine/xr/ui/index.js'),
    ]);
    const xr = session && session.xr;
    if (!xr) return null;
    return installXrEnds({ THREE, kit, xr });
  })().catch(() => null);
  return installed;
}
