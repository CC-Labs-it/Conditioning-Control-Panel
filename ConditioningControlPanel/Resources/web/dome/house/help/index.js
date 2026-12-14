/* ============================================================================
 * dome/house/help/index.js - lane HELP of the house: the four pause cards,
 * the Y options menu, the pause look and the Y chip (contract:
 * dome/house/contract.js; mockup C:/wt-vr-kit/dome/mockup-doors).
 *
 *   const help = mountHelp({ THREE, kit, house, dome, xr, boot, field?, ... });
 *
 * What it does, all through the house contract:
 *   - a card on its moment: house 'moment' { name } -> the card of that moment
 *     (CARD_FOR_MOMENT), once per player (house.seen / markSeen, kept in the
 *     house's storage). The card holds the pause as 'card' until got it, a
 *     press on the card, or any controller button closes it, a press begun
 *     HELP.resistS after the card is fully shown (lane QUIET).
 *     A moment that comes while the options menu or another card is up waits
 *     for it to close (in the same place), and is dropped on a move.
 *   - Y (OPTIONS_BUTTON: the left controller's upper face button; the Y key on
 *     the flat page) opens the options menu from every place, a card included
 *     (the card closes, the menu opens), and closes it again. The menu holds
 *     the pause as 'options'. Rows: close it, show the help card again
 *     (helpCardFor the place), the dome's A menu in Drift (only once its words
 *     are handed in: menuWords), back to the doors (house.go('doors')), exit
 *     the hypnodrome (house.exit()).
 *   - the pause look on the house's own edges: 'pause' greys the room down and
 *     shows the paused pill, 'resume' lifts both.
 *   - the Y chip low on the right of the view in Drift, a Session and Play
 *     (setChip() lets HOUSE force it either way); a press on it opens the menu.
 *   - help.yLine({ x, y, w, h, bar }) is the Y line widget for HOUSE's panels,
 *     already wired to open the menu (look.js yLine for the bare helper).
 *
 * Where things sit: in the headset the pill and the chip ride in the head
 * locked group, the card and the menu are placed in the rig facing the way
 * the head faced when they opened (so the head can look round them, as the
 * welcome card does); on the flat page all of them hang on the flat camera.
 * The headset's rays reach the panels through panel.bindRays(xr); on the flat
 * page the mouse reaches them through the cut's flat pointer
 * (dome/cut/stream/pointer.js), unless HOUSE drives one pointer for every
 * panel (flatPointer: false, and help.panels() for its list).
 * ==========================================================================*/

import * as uiKit from '../../../dtrh/engine/xr/ui/index.js';
import { CARD_IDS, SEEN_IDS, RECAP_ID, CARD_FOR_MOMENT, OPTIONS_BUTTON, helpCardFor } from '../contract.js';
import { yLine as bareYLine, yLineHeight, drawYLine, measureYLine, refreshYLines, HELP_LOOK, Y_DEG } from './look.js';
import { detectDevice, setDevice, device, sigOf } from './device.js';
import { buildCardPanel } from './cards.js';
import { buildOptionsPanel, optionRows, rowsKey } from './options.js';
import { buildGrey, buildPill, buildChip, ORDER, PLACE, GREY } from './hud.js';
import { createFlatPointer } from '../../cut/stream/pointer.js';
import { createHot } from './hot.js';

export { ORDER, PLACE, GREY, HELP_LOOK, Y_DEG, drawYLine, measureYLine, yLineHeight, bareYLine, bareYLine as yLine };
/** The canvas pixels the Y line takes on a kit panel (without the rule above it; yLineHeight(kit, { bar: true }) with it). */
export const Y_LINE_H = yLineHeight(uiKit);

export const HELP = Object.freeze({
  resistS: 1.0,       // lane QUIET: a card takes no close for this long after it is fully shown, then only a press begun after it
  fadeS: 0.3,         // the cards, the menu, the pill and the chip fade in and out over this
  chipModes: Object.freeze(['drift', 'session', 'play']),
  deviceS: 0.5,       // lane ONBOARD: how often the held device is read again (controllers wake, hands take over)
});

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);
const smooth = (u) => { const x = clamp01(u); return x * x * (3 - 2 * x); };

/** The default way into the dome's own A menu: the menu's state machine, as an 'a' press of the right hand would. */
function defaultOpenDomeMenu() {
  const m = typeof window !== 'undefined' ? window.__domeMenu : null;
  if (!m || !m.state || typeof m.state.onButton !== 'function') return false;
  if (m.state.open) return true;
  return !!m.state.onButton({ hand: 'right', name: 'a', pressed: true });
}

export function mountHelp({
  THREE, kit = uiKit, house, dome = null, xr = null, boot = null, field = null,
  camera = null, canvas = null, createCanvas = null,
  now = () => (typeof performance !== 'undefined' ? performance.now() / 1000 : 0),
  onFrame = null, openDomeMenu = defaultOpenDomeMenu, menuWords = null,
  keyboard = true, flatPointer = true, keyTarget = (typeof window !== 'undefined' ? window : null),
  session = (boot && boot.renderer && boot.renderer.xr ? () => boot.renderer.xr.getSession() : null),
  userAgent = (typeof navigator !== 'undefined' && navigator.userAgent) || '',
  tear = null,
  mine = null,
} = {}) {
  if (!house) throw new Error('help: no house');
  const offs = [];
  const flatCam = () => camera || (boot && boot.camera) || null;
  const presenting = () => !!(xr && xr.presenting);
  const mode = () => (presenting() ? 'vr' : 'flat');
  const counts = { cards: 0, cardsByMoment: 0, replays: 0, closedBy: {}, optionsOpened: 0, picks: {}, waited: 0, dropped: 0, devices: 0, gone: 0 };
  // lane TEAR: a button lights on a quad of its own (help/hot.js), so a ray coming onto it never redraws and uploads
  // the whole panel inside a frame; tear.hot false is the old way (the kit's /t0), tear.grey false leaves the grey out
  const useHot = !(tear && tear.hot === false), useGrey = !(tear && tear.grey === false);
  const hotUpload = boot && boot.renderer && typeof boot.renderer.initTexture === 'function' ? (t) => boot.renderer.initTexture(t) : null;
  const hotOf = (panel, widgets, pad) => {
    if (!useHot || !THREE) return null;
    try { return createHot({ THREE, panel, widgets, createCanvas, upload: hotUpload, ...(pad != null ? { pad } : {}) }); } catch (e) { return null; }
  };
  const show = (x, ms) => {
    if (x.hot) x.hot.frame(ms);
    else if (x.panel.update(ms) && useHot && hotUpload) { try { hotUpload(x.panel.mesh.material.map); } catch (e) { /* uploaded on first use */ } }
  };
  const drop = (x) => { counts.gone += x.panel.draws || 0; x.panel.dispose(); };

  // ---- the things it shows ----------------------------------------------------------------------------------------
  const grey = THREE ? buildGrey(THREE) : null;
  const pill = THREE ? buildPill({ THREE, kit, createCanvas }) : null;
  const chip = THREE ? buildChip({ THREE, kit, createCanvas, onPress: () => toggleOptions('chip') }) : null;
  if (pill) pill.panel.setOpacity(0);
  if (chip) { chip.panel.setOpacity(0); chip.hot = hotOf(chip.panel, [chip.widget], Math.round(8 * kit.CSS_PX)); }
  const cardRoot = THREE ? new THREE.Group() : null;
  const optRoot = THREE ? new THREE.Group() : null;
  if (cardRoot) cardRoot.name = 'house-help-card-root';
  if (optRoot) optRoot.name = 'house-help-options-root';
  const cards = new Map();    // id -> built card (built on first show)
  const extra = new Map();    // lane LISTEN: id -> { card, foot }, a card beside the four (never counted as seen)
  let opts = null;            // the built options panel, rebuilt when its rows change
  let optsRowsKey = '', optsKeys = '';
  // lane MINE: the pictures and words rows (core/mine.js createMine), their values as last drawn
  let mineVals = '';
  const mineRowsNow = () => { if (!mine || typeof mine.rows !== 'function') return null; try { return mine.rows({ where: house.where, session: house.session }); } catch (e) { return null; } };
  const valsOf = (rows) => rows.filter((r) => r.kind === 'choice').map((r) => r.key + '=' + r.value).join(',');

  const S = {
    card: null, cardWhy: null, openedAt: 0, options: false, pending: null, chipForced: null,
    a: { grey: 0, pill: 0, chip: 0, card: 0, options: 0 }, shownCard: null, placedIn: null,
  };

  // ---- placing --------------------------------------------------------------------------------------------------
  let hudParent = null;
  /** Pass 32 (lane SHOW): where the chip sits now: HOUSE's own place, else Play's (clear of the waveform), else the
   *  mode's (the doors, Drift, a Session). */
  const chipPlaceOf = () => { const P = PLACE[mode()]; return S.chipPlace || (house.where === 'play' && P.chipPlay) || P.chip; };
  function placeChipNow() {
    const at = chipPlaceOf();
    chip.panel.placeAt(at);
    if (mode() === 'flat') chip.panel.mesh.rotation.set(0, 0, 0);
    S.chipAt = at;
  }
  function placeHud() {
    const m = mode();
    const parent = m === 'vr' ? (xr.headLocked || xr.head) : flatCam();
    if (!parent) return;
    const P = PLACE[m];
    // on the flat page the pill and the chip lie flat on the screen, as a page's own corner would
    const flatten = (p) => { if (m === 'flat') p.mesh.rotation.set(0, 0, 0); };
    if (pill) { pill.panel.placeAt(P.pill); flatten(pill.panel); if (pill.panel.mesh.parent !== parent) parent.add(pill.panel.mesh); }
    if (chip) { placeChipNow(); if (chip.panel.mesh.parent !== parent) parent.add(chip.panel.mesh); }
    const greyParent = m === 'vr' ? xr.head : flatCam();
    if (grey && greyParent && grey.mesh.parent !== greyParent) greyParent.add(grey.mesh);
    hudParent = parent;
    S.placedIn = m;
  }
  /** A card or the menu at its place, at the size of its place (lane ONBOARD: bigger in the headset, PLACE scale). */
  const put = (panel, key) => { const P = PLACE[mode()][key]; panel.placeAt(P); panel.mesh.scale.multiplyScalar(P.scale || 1); };
  /** Put root in front of the view: facing the head's yaw in the rig (headset) or on the flat camera. */
  function placeFront(root) {
    if (!root) return;
    if (mode() === 'vr') {
      const parent = xr.rig || xr.rigLocked;
      if (root.parent !== parent) parent.add(root);
      const h = xr.head;
      const f = new THREE.Vector3(0, 0, -1).applyQuaternion(h.quaternion);
      let yaw = Math.atan2(-f.x, -f.z);
      if (!isFinite(yaw)) yaw = 0;
      root.position.copy(h.position);
      root.rotation.set(0, yaw, 0);
    } else {
      const cam = flatCam();
      if (!cam) return;
      if (root.parent !== cam) cam.add(root);
      root.position.set(0, 0, 0);
      root.rotation.set(0, 0, 0);
    }
  }

  // ---- lane QUIET: the card resists for a second ----------------------------------------------------------------
  // The owner shot as card 4 came up and his trigger closed it at once. No input closes a card until HELP.resistS
  // after it is fully shown (faded in), and then only a press that BEGAN after that: a trigger held or pressed inside
  // the second does nothing when it is let go. Y opens the options at any time.
  const shownAt = () => (S.fullAt != null ? S.fullAt : S.framed ? Infinity : S.openedAt + HELP.fadeS);
  /** Whether a press begun at t closes the open card. */
  const fresh = (t) => !!S.card && t >= shownAt() + HELP.resistS;
  const downAt = new Map();   // pointerId -> when its ray press came down on a card
  let upFrom = null;          // while a card's ray press is let go: when it came down
  const pressFrom = () => (upFrom != null ? upFrom : now());
  /** The card's own buttons (got it, the body) learn when the press that lets go on them came down. */
  function resistRays(panel) {
    const wrap = (fn) => (e) => {
      const id = e && e.pointerId != null ? e.pointerId : 0;
      if (e && e.phase === 'down') downAt.set(id, now());
      if (!e || e.phase !== 'up') return fn(e);
      upFrom = downAt.has(id) ? downAt.get(id) : -Infinity;
      downAt.delete(id);
      try { return fn(e); } finally { upFrom = null; }
    };
    const bind0 = panel.bindRays;
    panel.onRay = wrap(panel.onRay);
    panel.bindRays = (x) => bind0.call(panel, x && typeof x.addRayTarget === 'function' ? { addRayTarget: (t) => x.addRayTarget({ ...t, onRay: wrap(t.onRay) }) } : x);
  }

  // ---- the cards ------------------------------------------------------------------------------------------------
  function cardOf(id) {
    if (!THREE) return null;
    let c = cards.get(id);
    if (!c) {
      c = buildCardPanel({ THREE, kit, id, createCanvas, renderOrder: ORDER.card, ...(extra.get(id) || {}),
        onGotIt: () => { if (fresh(pressFrom())) closeCard('got'); }, onY: () => toggleOptions('card-y'), onBody: () => { if (fresh(pressFrom())) closeCard('card'); } });
      resistRays(c.panel);
      c.panel.setOpacity(0);
      c.hot = hotOf(c.panel, [c.widgets.got, c.widgets.y]);
      cardRoot.add(c.panel.mesh);
      cards.set(id, c);
    }
    return c;
  }
  function showCard(id, why) {
    if (!SEEN_IDS.includes(id) && id !== RECAP_ID && !extra.has(id)) return false;   // pass 22: the power-up cards and the recap too
    if (S.card === id) return true;
    house.pause('card');                    // held for the new card first, so a replaced card never lets the room run
    if (S.card) closeCard('replaced');
    const c = cardOf(id);
    if (c) {
      // a card already fading out of view hands its panel back at once
      for (const [oid, o] of cards) if (oid !== id) { o.panel.setOpacity(0); o.panel.unbindRays(); }
      placeFront(cardRoot);
      put(c.panel, 'card');
      if (presenting()) c.panel.bindRays(xr);
    }
    S.card = id; S.cardWhy = why; S.openedAt = now(); S.shownCard = id; S.fullAt = null; S.framed = false;
    if (why === 'moment') counts.cardsByMoment++;
    if (why === 'help') counts.replays++;
    counts.cards++;
    house.markSeen(id);
    return true;
  }
  function closeCard(by = 'close') {
    if (!S.card) return false;
    const c = cards.get(S.card);
    if (c) c.panel.unbindRays();
    S.card = null;
    counts.closedBy[by] = (counts.closedBy[by] || 0) + 1;
    house.resume('card');
    if (by !== 'replaced' && by !== 'options' && by !== 'move') takePending();
    return true;
  }
  function takePending() {
    if (!S.pending || S.card || S.options) return;
    const p = S.pending; S.pending = null;
    if (house.seen(p.id) || p.where !== house.where) { counts.dropped++; return; }
    showCard(p.id, 'moment');
  }

  // ---- the options menu ---------------------------------------------------------------------------------------------
  function optionsPanel() {
    if (!THREE) return null;
    const rows = optionRows(house.where, { menuWords, mine: mineRowsNow() });
    const key = rowsKey(rows);
    const vals = valsOf(rows);
    if (!opts || key !== optsRowsKey) {
      if (opts) drop(opts);
      const live = new Map(rows.filter((r) => r.kind === 'choice').map((r) => [r.key, r.value]));
      opts = buildOptionsPanel({ THREE, kit, rows, createCanvas, renderOrder: ORDER.options, onPick: (k) => pick(k),
        onChoice: (k, id) => choose(k, id), valueOf: (k) => live.get(k) });
      opts.live = live;
      opts.panel.setOpacity(0);
      opts.hot = hotOf(opts.panel, opts.rows);
      optRoot.add(opts.panel.mesh);
      optsRowsKey = key;
      optsKeys = rows.map((r) => r.key).join(',');
    } else if (vals !== mineVals) {
      // a value changed since the panel was drawn (a pick, the dome's A menu): drawn once more, never rebuilt
      for (const r of rows) if (r.kind === 'choice') opts.live.set(r.key, r.value);
      if (opts.hot) opts.hot.invalidate(); else opts.panel.invalidate();
    }
    mineVals = vals;
    return opts;
  }
  /** Lane MINE: a choice pressed on the pictures or words row. The pick applies at once (core/mine.js); the menu
   *  stays open and shows the new value. */
  function choose(key, id) {
    counts.picks[key + ':' + id] = (counts.picks[key + ':' + id] || 0) + 1;
    if (!mine || typeof mine.pick !== 'function') return false;
    let ok = false;
    try { ok = !!mine.pick(key, id); } catch (e) { ok = false; }
    if (S.options) optionsPanel();
    return ok;
  }
  function openOptions(by = 'y') {
    if (S.options) return true;
    house.pause('options');                 // held before the card lets go, so the room never runs in between
    if (S.card) closeCard('options');
    const o = optionsPanel();
    if (o) {
      placeFront(optRoot);
      put(o.panel, 'options');
      if (presenting()) o.panel.bindRays(xr);
    }
    S.options = true; S.optionsBy = by;
    counts.optionsOpened++;
    house.setOptions(true);
    return true;
  }
  function closeOptions(by = 'y', { thenPending = true } = {}) {
    if (!S.options) return false;
    S.options = false;
    if (opts) opts.panel.unbindRays();
    house.setOptions(false);
    house.resume('options');
    if (thenPending) takePending();
    return true;
  }
  function toggleOptions(by = 'y') { return S.options ? closeOptions(by) : openOptions(by); }
  function pick(key) {
    counts.picks[key] = (counts.picks[key] || 0) + 1;
    if (key === 'close') { closeOptions('row'); return; }
    if (key === 'help') { showCard(helpCardFor(house.where, house.session), 'help'); closeOptions('row', { thenPending: false }); return; }
    if (key === 'menu') { closeOptions('row', { thenPending: false }); try { openDomeMenu(); } catch (e) { /* the menu is the dome's */ } return; }
    if (key === 'doors') { closeOptions('row', { thenPending: false }); S.pending = null; house.go('doors'); return; }
    if (key === 'exit') { closeOptions('row', { thenPending: false }); S.pending = null; house.exit(); return; }
    // lane DOME: any other row is a provider's plain row (the Session screen's reset): it applies, the menu stays open
    if (mine && typeof mine.pick === 'function') { try { mine.pick(key); } catch (e) { /* the provider's own fault */ } if (S.options) optionsPanel(); }
  }

  // ---- the device the player holds (lane ONBOARD) ----
  // Read from the session's input sources every HELP.deviceS; a change redraws every word and glyph for the new
  // device (a card or the menu that is open is rebuilt where it stands). The session's own select (the trigger, a
  // pinch) begun after the card's second closes it wherever the ray points: the card's foot teaches that press, and the card
  // goes on the next frame, after the press was refused by whatever stands behind the card.
  let devT = 0, heard = null;
  const selectAt = new Map();   // lane QUIET: input source -> when its select began
  const onSelectStart = (e) => { selectAt.set((e && e.inputSource) || null, now()); };
  const onSelect = (e) => {
    const k = (e && e.inputSource) || null;
    const t = selectAt.has(k) ? selectAt.get(k) : -Infinity;   // held since before we listened: never fresh
    selectAt.delete(k);
    if (fresh(t)) S.triggered = S.card;
  };
  const hear = (s) => {
    if (s === heard) return;
    if (heard && heard.removeEventListener) { heard.removeEventListener('selectstart', onSelectStart); heard.removeEventListener('selectend', onSelect); }
    if (s && s.addEventListener) { s.addEventListener('selectstart', onSelectStart); s.addEventListener('selectend', onSelect); }
    heard = s; devT = 0; selectAt.clear();
  };
  function watchDevice(step) {
    if (!session) return;
    const s = presenting() ? session() || null : null;
    hear(s);
    if ((devT -= step) > 0) return;
    devT = HELP.deviceS;
    if (!setDevice(detectDevice({ sources: s ? s.inputSources : null, presenting: presenting(), userAgent }))) return;
    counts.devices++;
    refreshYLines();
    if (chip) { chip.panel.invalidate(); if (chip.hot) chip.hot.invalidate(); }
    for (const c of cards.values()) drop(c);
    cards.clear();
    const c = S.card && cardOf(S.card);
    if (c) { put(c.panel, 'card'); if (presenting()) c.panel.bindRays(xr); }
    if (opts) { drop(opts); opts = null; optsRowsKey = ''; }
    const o = S.options && optionsPanel();
    if (o) { put(o.panel, 'options'); if (presenting()) o.panel.bindRays(xr); }
  }
  offs.push(() => hear(null));

  // ---- the house's own events ---------------------------------------------------------------------------------------
  offs.push(house.on('moment', (e) => {
    const id = e && CARD_FOR_MOMENT[e.name];
    if (!id || house.seen(id)) return;
    if (S.card || S.options) { S.pending = { id, where: house.where }; counts.waited++; return; }
    showCard(id, 'moment');
  }));
  offs.push(house.on('go', (e) => {
    S.pending = null;
    if (S.card) closeCard('move');
    if (S.options) closeOptions('move', { thenPending: false });
  }));
  offs.push(house.on('exit', () => {
    S.pending = null;
    if (S.card) closeCard('move');
    if (S.options) closeOptions('move', { thenPending: false });
  }));

  // ---- buttons and keys ---------------------------------------------------------------------------------------------
  const isY = (e) => e && e.hand === OPTIONS_BUTTON.hand && e.name === OPTIONS_BUTTON.name;
  function onButton(e) {
    if (!e || !e.pressed) return;
    if (isY(e)) { toggleOptions('y'); return; }
    if (fresh(now())) closeCard('button');   // a pressed edge: the press begins now
  }
  if (dome && typeof dome.on === 'function') offs.push(dome.on('button', onButton));
  else if (xr && typeof xr.on === 'function') offs.push(xr.on('button', onButton));
  // lane OWNLATE: what the pictures and words rows offer can move while the menu is open (the CCP app's bridge came on
  // or went, house/ownLate.js): the open menu is drawn again with the new rows, as a device change does above
  function refreshOpenOptions() {
    if (!S.options) return false;
    const before = opts;
    const o = optionsPanel();
    if (o && o !== before) { put(o.panel, 'options'); if (presenting()) o.panel.bindRays(xr); }
    return true;
  }

  function onKey(e) {
    if (!e || e.repeat || e.ctrlKey || e.metaKey || e.altKey) return;
    const t = e.target;
    if (t && (t.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(t.tagName || ''))) return;
    if (e.key === 'y' || e.key === 'Y') { e.preventDefault(); toggleOptions('key'); return; }
    if (S.options && e.key === 'Escape') { e.preventDefault(); closeOptions('key'); return; }
    if (S.card && (e.key === 'Enter' || e.key === ' ' || e.key === 'Escape')) {
      if (!fresh(now())) return;   // a held key only repeats (e.repeat, refused above): its first keydown was its start
      e.preventDefault(); closeCard('key');
    }
  }
  if (keyboard && keyTarget && typeof keyTarget.addEventListener === 'function') {
    keyTarget.addEventListener('keydown', onKey);
    offs.push(() => keyTarget.removeEventListener('keydown', onKey));
  }

  // ---- the flat page's mouse ------------------------------------------------------------------------------------
  const livePanels = () => {
    const out = [];
    if (S.options && opts) out.push(opts.panel);
    if (S.card && cards.get(S.card)) out.push(cards.get(S.card).panel);
    if (chip && S.a.chip > 0.5) out.push(chip.panel);
    return out;
  };
  const cv = canvas || (boot && boot.renderer && boot.renderer.domElement) || null;
  if (flatPointer && THREE && cv && typeof cv.addEventListener === 'function') {
    const fp = createFlatPointer({ THREE, canvas: cv, camera: () => flatCam(), xr, panels: livePanels });
    offs.push(() => fp.dispose());
  }

  // ---- the frame ------------------------------------------------------------------------------------------------
  const chipWanted = () => (S.chipForced != null ? S.chipForced : HELP.chipModes.includes(house.where));
  const ease = (k, want, dt) => {
    const a = S.a[k];
    if (a === want) return a;
    const s = dt / HELP.fadeS;
    S.a[k] = want > a ? Math.min(want, a + s) : Math.max(want, a - s);
    return S.a[k];
  };
  let chipBound = false;
  function frame(dt) {
    const step = Math.max(0, Math.min(0.1, Number(dt) || 0));
    watchDevice(step);
    if (S.triggered) { const id = S.triggered; S.triggered = null; if (S.card === id) closeCard('trigger'); }
    if (S.placedIn !== mode()) {
      placeHud();
      // a card or the menu open across a switch between the flat page and the headset is put in front again
      if (S.card) { placeFront(cardRoot); const c = cards.get(S.card); if (c) { put(c.panel, 'card'); if (presenting()) c.panel.bindRays(xr); } }
      if (S.options && opts) { placeFront(optRoot); put(opts.panel, 'options'); if (presenting()) opts.panel.bindRays(xr); }
    }
    const ms = typeof performance !== 'undefined' ? performance.now() : 0;
    // the grey: over GREY.fadeS, on the house's own paused flag
    const gWant = house.paused ? 1 : 0;
    if (S.a.grey !== gWant) S.a.grey = gWant > S.a.grey ? Math.min(1, S.a.grey + step / GREY.fadeS) : Math.max(0, S.a.grey - step / GREY.fadeS);
    if (grey) grey.set(useGrey ? smooth(S.a.grey) : 0);
    if (pill) { pill.panel.setOpacity(smooth(ease('pill', house.paused ? 1 : 0, step))); if (pill.panel.mesh.visible) show(pill, ms); }
    if (chip) {
      // pass 32 (lane SHOW): a new place (Play's, or back) is taken while the chip is faded out, never as a jump in view
      const moving = chipPlaceOf() !== S.chipAt;
      const a = ease('chip', chipWanted() && !moving ? 1 : 0, step);
      if (moving && a <= 0) placeChipNow();
      chip.panel.setOpacity(smooth(a));
      const bind = presenting() && a > 0.5;
      if (bind !== chipBound) { if (bind) chip.panel.bindRays(xr); else chip.panel.unbindRays(); chipBound = bind; }
      if (chip.panel.mesh.visible) show(chip, ms);
    }
    const ca = ease('card', S.card ? 1 : 0, step);
    if (S.card) { S.framed = true; if (ca >= 1 && S.fullAt == null) S.fullAt = now(); }   // lane QUIET: fully shown
    const shown = S.card || S.shownCard;
    for (const [id, c] of cards) {
      const a = id === shown ? ca : 0;
      c.panel.setOpacity(smooth(a));
      if (c.panel.mesh.visible) show(c, ms);
    }
    if (!S.card && ca <= 0) S.shownCard = null;
    if (opts) {
      const oa = ease('options', S.options ? 1 : 0, step);
      opts.panel.setOpacity(smooth(oa));
      if (opts.panel.mesh.visible) show(opts, ms);
    }
  }
  let stopFrame = null;
  if (typeof onFrame === 'function') stopFrame = onFrame(frame);
  else if (boot && typeof boot.onFrame === 'function') stopFrame = boot.onFrame((dt) => frame(dt));
  else if (xr && typeof xr.on === 'function') stopFrame = xr.on('frame', frame);
  if (typeof stopFrame === 'function') offs.push(stopFrame);
  if (THREE) placeHud();

  // ---- the api ----------------------------------------------------------------------------------------------------
  const api = {
    frame,
    showCard: (id, why = 'call') => showCard(id, why),
    closeCard: (by = 'call') => closeCard(by),
    /** Lane LISTEN: a card beside the four in the same look ({ card: { title, lede, rules }, foot }), shown by showCard(id). */
    addCard(id, def) { if (id && !CARD_IDS.includes(id) && def && def.card) extra.set(String(id), { card: def.card, foot: def.foot != null ? def.foot : null }); },
    openOptions: (by = 'call') => openOptions(by),
    closeOptions: (by = 'call') => closeOptions(by),
    toggleOptions: (by = 'call') => toggleOptions(by),
    /** The options row press, as the ray would (key: close | help | menu | doors | exit). */
    pick,
    /** Lane MINE: a choice of the pictures or words row, as the ray would (key: pictures | words). */
    choose,
    /** HOUSE's hook: true or false forces the Y chip, null gives it back to the place (Drift, a Session, Play). */
    setChip(v) { if (v && typeof v === 'object') v = v.visible; S.chipForced = v == null ? null : !!v; },
    /** HOUSE's hook: where the chip sits ({ az, el, distanceM } in the view); null puts it back. */
    placeChip(p) { S.chipPlace = p || null; S.placedIn = null; },
    /** The Y line widget for a panel of the house, wired to the options menu. */
    yLine: (o = {}) => bareYLine({ kit, onPress: () => toggleOptions('yline'), ...o }),
    yLineHeight: (o = {}) => yLineHeight(kit, o),
    /**
     * For the probe: where a button of HELP sits on the flat page, in CSS pixels of the canvas ({ x, y }), or null.
     * what: 'got' (the open card's got it), 'cardY' (its Y line), 'chip', or an options row key ('close', 'exit' ...).
     */
    screenOf(what) {
      const cam = flatCam();
      if (!THREE || !cam || !cv || typeof cv.getBoundingClientRect !== 'function') return null;
      let panel = null, wd = null;
      if (what === 'chip' && chip) { panel = chip.panel; wd = chip.widget; }
      else if ((what === 'got' || what === 'cardY') && S.card) { const c = cards.get(S.card); panel = c.panel; wd = what === 'got' ? c.widgets.got : c.widgets.y; }
      else if (opts) { panel = opts.panel; wd = opts.rows.find((r) => r.key === what) || null; }
      if (!panel || !wd) return null;
      const v = new THREE.Vector3(((wd.x + wd.w / 2) / panel.width - 0.5) * panel.widthM, (0.5 - (wd.y + wd.h / 2) / panel.height) * panel.heightM, 0);
      panel.mesh.updateMatrixWorld(true);
      panel.mesh.localToWorld(v);
      cam.updateMatrixWorld(true);
      v.project(cam);
      const r = cv.getBoundingClientRect();
      return { x: r.left + (v.x + 1) / 2 * r.width, y: r.top + (1 - v.y) / 2 * r.height };
    },
    /** The panels the flat page's mouse may press now (for one shared flat pointer). */
    panels: livePanels,
    get card() { return S.card; },
    get optionsOpen() { return S.options; },
    /** Lane OWNLATE: the open options menu drawn again when its rows' offers moved (nothing when it is closed). */
    refreshOptions: () => { try { return refreshOpenOptions(); } catch (e) { return false; } },
    get pending() { return S.pending ? S.pending.id : null; },
    stats: () => ({
      card: S.card, cardWhy: S.cardWhy, options: S.options, pending: S.pending ? S.pending.id : null, chip: chipWanted(),
      chipAt: S.chipAt ? { az: S.chipAt.az, el: S.chipAt.el, distanceM: S.chipAt.distanceM } : null,   // pass 32 (lane SHOW)
      alpha: Object.fromEntries(Object.entries(S.a).map(([k, v]) => [k, Math.round(v * 100) / 100])),
      paused: house.paused, where: house.where, mode: mode(), field: !!field, ...counts,
      optionRows: optsKeys || null, device: sigOf(device()),
      mine: mine && typeof mine.stats === 'function' ? mine.stats() : null,
      // lane TEAR: how often a help panel's canvas was drawn (and so uploaded) since the mount, and whether buttons light on quads
      draws: counts.gone + [opts, chip, pill, ...cards.values()].reduce((a, x) => a + (x && x.panel ? x.panel.draws || 0 : 0), 0), hot: useHot, grey: useGrey,
      lit: [opts, chip, ...cards.values()].reduce((a, x) => a + (x && x.hot ? x.hot.stats().on : 0), 0),
    }),
    dispose() {
      for (const off of offs) { try { off(); } catch (e) { /* ignore */ } }
      offs.length = 0;
      for (const c of cards.values()) c.panel.dispose();
      cards.clear();
      if (opts) opts.panel.dispose();
      if (pill) pill.panel.dispose();
      if (chip) chip.panel.dispose();
      if (grey) grey.dispose();
      for (const r of [cardRoot, optRoot]) if (r && r.parent) r.parent.remove(r);
    },
  };
  if (typeof window !== 'undefined') window.__houseHelp = api;
  return api;
}
