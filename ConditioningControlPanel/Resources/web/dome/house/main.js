/* ============================================================================
 * dome/house/main.js - the Hypnodrome house: one headset page for the doors,
 * Drift, a Session and Play (lane HOUSE, the doors fold-in, 2026-12-10).
 *
 * Owner: "the hypnodrome and the Deep cut are, imo the same thing, just
 * different modes ... shrink this into 2 doors". A page load ends the immersive
 * session, so this page boots the room ONCE (dome/core/boot.js: the renderer,
 * the world, the DtRH session) and moves between the places with no load:
 *
 *   doors    the doors screen (title, the niche row, Watch and Play, the Y line),
 *            the watch screen (Drift or A session), the niche list, and the two
 *            pickers (the cut game's stream lane with the house's knob); the
 *            room is held dim behind them (the mockup's lobby)
 *   drift    house/drift.js: the dome's own lanes (the old /vr/dome page's body)
 *   session  house/cutMode.js: one Deeper catalogue video, plain or deeper
 *   play     house/cutMode.js: the video as a level, easy / medium / hard
 *
 * The room (the shell, the dealer, the feed, the media, the niche preset) is
 * built here once and every mode shares it. Each mode is mounted the first time
 * it is wanted and then kept, asleep while another place is up (sleep and wake,
 * never dispose and remount: the director's note; keeper.js hides what a
 * sleeping mode put in the room, scope.js stops its frames, events, rays and
 * buttons, hush.js holds its media). The video decoders stay inside the gate
 * (dtrh videoGate): the cut game's stream holds its one slot from its first
 * mount, and the room's tiles take at most the rest.
 *
 * The house contract (./contract.js, the director's) carries the place, the
 * counted pause, the pausables and the four card moments; the help lane
 * (./help/, mounted by dynamic import, skipped when missing) draws the cards,
 * the options panel, the pause look and the Y chip, and its yLine helper draws
 * the Y line on the house's panels (./yline.js falls back to a stand-in).
 *
 * While the house is paused (lane SMOOTH: the room first slows to a stop over
 * a second and the sound ducks, house/still.js): the room's tiles and the
 * awake mode's lanes stand still, every playing <video> and <audio> is paused
 * where it is, the depth arc stops, the mode's sound context is suspended, the
 * session's own pointer lines stand in for the lanes' still drawings of the
 * controllers' rays (so a card and the options stay aimable), and no door, niche (unless the
 * niche list itself holds the pause) or picker press is taken. The press that
 * closes a card is swallowed: it never reaches the dome's A menu. Both grips
 * held for a second in Drift, a Session or Play go back to the doors (no word
 * mentions it: Y is the taught way). HELP's exit row ends the session gently
 * (the dome's own surface()).
 *
 * Pass 19 (lane COMET, ./menuShots.js): a trigger press on a pointable panel's
 * button fires Play's ball and comet trail from that controller to the button,
 * which is picked when the ball lands, with a small soft hit and a pop.
 *
 * The flat page (no headset) works too: the mouse presses the panels, the
 * keyboard's Y is the help lane's. window.__house is the probe's window:
 * numbers and states only, never an address.
 * ==========================================================================*/

import { boot } from '../core/boot.js';
import { createMedia } from '../feed/media.js';
import { createDomeFeed, mergeStats, STATS_KEY } from '../feed/domeFeed.js';
import { createDealer } from '../feed/dealer.js';
import { mountShell, depthNorm } from '../shell/index.js';
import { installPresets } from '../presets/index.js';
import { domeHost } from '../core/webhost.js';
import { installAwayLine } from '../onboard/away.js';
import { sourceCredit } from '../../dtrh/shared/sourceCredit.js';
import { createAudio } from '../cut/core/audio.js';
import { createGripHold } from '../cut/stream/flow.js';
import { createFlatPointer } from '../cut/stream/pointer.js';
import { createHouse, COPY } from './contract.js';
import { createMoments, pickerKnob, screenAfterGo, LOBBY, GRIPS_S, gripsGoHome } from './flow.js';
import { installHush } from './hush.js';
import { createPauseClock, createPointerKeeper } from './still.js';
import { createKeeper } from './keeper.js';
import { mountDoors } from './doors.js';
import { createDoorPictures } from './doorPics.js';
import { yLineFor } from './yline.js';
import { mountDrift } from './drift.js';
import { mountCutMode } from './cutMode.js';
import { STILL } from '../cut/core/contract.js';
import { createRemote, openedFromSearch, searchWithoutIntent } from './remote.js';
import { installListen, enterButton, createSentLine } from './listen.js';
import { tearFlags, createFrameLog } from './framelog.js';
import { warmRayLine } from './warm.js';
import { createHum } from './hum.js';
import { createMine } from '../core/mine.js';
import { fitStore, withFitRows } from '../cut/sync/screenFit.js';   // lane DOME: the Session screen's rows in the options menu
import { createMenuShots } from './menuShots.js';
import { createBridge, pairFromSearch, searchWithoutPair, okFromSearch, BRIDGE } from '../core/bridge.js';
import { installBridgeDoor, BRIDGE_COPY } from './bridgeDoor.js';
import { followOwn } from './ownLate.js';
import { createLinkFlow, PAIR } from './link.js';
import { mountLinkPanel } from './linkPanel.js';
import { levelTileStep, tileRateFull } from './tileRate.js';
import { createGovernor, govKnob, rungEffects } from './governor.js';

/** dome.focus while the gaze turn is parked (the doors, a Session, Play): pinned, so core/boot.js turns by gaze no more. */
/** Lane PAGE: how long the page waits at load for the CCP app's bridge before the room goes on without it. */
const BOOT_TRY_MS = 3000;
const TURN_PARK = Object.freeze({ id: null, kind: null, dir: { x: 0, y: 0, z: -1 }, distance: 0, pinned: true, media: null, park: true });

async function readStats() {
  let desktop = null, local = null;
  const statsUrl = domeHost().statsUrl;
  if (statsUrl) { try { const r = await fetch(statsUrl, { cache: 'no-store' }); if (r.ok) desktop = await r.json(); } catch (e) { desktop = null; } }
  try { local = JSON.parse(localStorage.getItem(STATS_KEY) || 'null'); } catch (e) { local = null; }
  return mergeStats(desktop, local);
}
function saveStats(s) { try { localStorage.setItem(STATS_KEY, JSON.stringify(s)); } catch (e) { /* private mode */ } }
const store = (() => { try { return window.localStorage; } catch (e) { return null; } })();

/** Who holds the house's pause now, counted beside the contract's own count (the contract keeps its holders inside). */
function countHolders(house) {
  const holds = new Map();
  const pause0 = house.pause, resume0 = house.resume;
  house.pause = (by = 'any') => { holds.set(by, (holds.get(by) || 0) + 1); return pause0(by); };
  house.resume = (by = 'any') => { const n = holds.get(by) || 0; if (n <= 1) holds.delete(by); else holds.set(by, n - 1); return resume0(by); };
  return { holders: () => [...holds.keys()], others: (mine) => [...holds.keys()].some((k) => k !== mine) };
}

async function main() {
  const canvas = document.getElementById('dome');
  const fill = { boot: null, media: null, allTiles: null };
  const mark = (k) => { if (fill[k] == null) fill[k] = Math.round(performance.now()); };
  const b = await boot({ canvas });
  mark('boot');
  const { THREE, renderer, scene, world, xr, dome, switches, kit } = b;
  // lane LINK (2026-12-11, Mort's report): the Enter button is live from boot (session.js), but on the website the page
  // only knows whether the CCP app is there once the lobby below is up and the website first answered. A press before
  // that entered VR with no bridge, and inside VR the one-time steps cannot run, so a Session then read "need the CCP
  // app". Until house/bridgeDoor.js takes the press, it waits here, with the lobby's own line.
  const earlyHold = domeHost().base === 'kit' ? null : (() => {
    const box = document.getElementById('bridge-door') || document.body.appendChild(Object.assign(document.createElement('div'), { id: 'bridge-door' }));
    box.style.cssText = 'position:fixed;left:50%;top:16px;transform:translateX(-50%);z-index:60;box-sizing:border-box;width:min(560px,calc(100vw - 32px));'
      + 'padding:12px 16px;border-radius:8px;text-align:center;color:rgb(255,236,244);background:rgba(10,4,14,.72);border:1px solid rgba(255,255,255,.22);font:15px system-ui,sans-serif';
    box.textContent = BRIDGE_COPY.trying;
    const hold = (e) => { const t = e && e.target; if (t && (t.id === 'enter-vr' || (t.closest && t.closest('#enter-vr')))) { e.stopImmediatePropagation(); e.preventDefault(); } };
    document.addEventListener('click', hold, true);
    return { off: () => document.removeEventListener('click', hold, true) };
  })();
  // the pick the lobby opened this page for (its id in the address), read once; the address is cleaned at once
  const openedId = openedFromSearch(location.search);
  if (openedId) { try { history.replaceState(history.state, '', location.pathname + searchWithoutIntent(location.search) + location.hash); } catch (e) { /* ignore */ } }
  const dbg = { error: null, helped: null, swaps: 0, mounts: { drift: 0, cut: 0 } };
  // lane TEAR: the kit's test switches and its headset frame log (framelog.js); all off on the website
  const tear = tearFlags(typeof location !== 'undefined' ? location.search : '', { site: domeHost().base === 'site' });

  const house = createHouse({ storage: store });
  const holding = countHolders(house);
  /** No door, picker or (unless the niche list holds the pause) niche press while a card or the options hold the room. */
  const blocked = () => !!house.paused && holding.others('niche');
  const keeper = createKeeper();
  for (const c of [scene, world, xr.rig, xr.rigLocked, xr.headLocked, xr.head, b.camera]) keeper.watch(c);
  const hush = installHush({ owner: () => keeper.owner() });
  // lane SMOOTH: the pause clock. Every pausable registered from here on pauses once the room has slowed to a stop and
  // resumes at once on the resume edge (still.js); the room's speed scales every dt the house hands out.
  const still = createPauseClock({ house, hush, now: () => (xr && typeof xr.now === 'function' ? xr.now() : performance.now()) });
  const addPausable0 = house.addPausable;
  house.addPausable = (p) => addPausable0(still.wrap(p));
  const pointers = createPointerKeeper({ renderer, scene });
  // the room's own pausable (never given back): every playing video and sound element held where it is
  house.addPausable({ pause: () => hush.freeze(), resume: () => hush.thaw() });
  // pass 19 (lane COMET): the trigger shoots the menus. Installed before any panel binds its rays; which panel and which
  // button a ray pressed is looked up when it presses (the doors, the help lane's options, the cut mode's stream lane)
  const yWidgets = new WeakSet();
  const panelOf = (mesh) => {
    const s = modes.cut && modes.cut.api && modes.cut.api.stream;
    const lists = [doors.panels(), linkCard ? linkCard.panels() : [], help && typeof help.panels === 'function' ? help.panels() : [], s && typeof s.panels === 'function' ? s.panels() : []];
    for (const l of lists) for (const p of l || []) if (p && p.mesh === mesh) return p;
    return null;
  };
  const menuShots = createMenuShots({ THREE, scene, renderer, hush, camera: () => b.activeCamera(), panelOf, skip: (w) => yWidgets.has(w),
    low: () => !!(b.motion && b.motion.level === 'low') });
  menuShots.install(xr);
  let shotSpeed = 1;   // the probe's slow motion for the menu shots (window.__house.shotSpeed), 1 always on the page

  // the press that closes a card (or lands while the room is held) is swallowed: the modes' dome buttons never see it.
  // Registered before the help lane, so it hears each press first.
  let linkCard = null, remote = null;   // lane LINKDOOR: made further down, reached by the closures above
  const swallowedKeys = new Set();
  const keyOf = (e) => (e ? e.hand + ':' + e.name : '');
  dome.on('button', (e) => {
    if (!e) return;
    const k = keyOf(e);
    if (e.pressed) { if (house.paused) swallowedKeys.add(k); else swallowedKeys.delete(k); }
    else if (swallowedKeys.has(k)) queueMicrotask(() => swallowedKeys.delete(k));   // after every listener heard the release
  });
  const swallowed = (e) => swallowedKeys.has(keyOf(e));

  // ---- lane PAGE: the CCP home bridge (core/bridge.js), before the words, the pictures and the stats are read ----
  // A pairing from the address (taken out of it at once) or this headset's storage; the page asks the PC by itself only
  // when the browser already allows it, for at most BOOT_TRY_MS, else the flat page's connect step waits for a press.
  const loopback = /^(127\.\d+\.\d+\.\d+|localhost)$/.test(location.hostname);
  const bridge = createBridge({ storage: store, loopback });
  domeHost().setBridge(bridge);
  // lane HSUX: ?bridgeok=1 is the bridge's accept page sending the player back by itself (the certificate is accepted)
  const backFromPc = okFromSearch(location.search);
  const q0 = new URLSearchParams(location.search);
  const tileFull = tileRateFull(location.search);   // pass 23 (lane PERF): ?tilerate=full keeps the tiles at 30 in a level
  if (q0.has(BRIDGE.urlParam) || q0.has(BRIDGE.okParam)) {
    const fromAddr = pairFromSearch(location.search, { loopback });
    if (fromAddr) bridge.set(fromAddr, 'address');
    try { history.replaceState(history.state, '', location.pathname + searchWithoutPair(location.search) + location.hash); } catch (e) { /* ignore */ }
  }
  if (!bridge.pair) bridge.restore();
  if (bridge.pair && await bridge.mayTryAlone()) await Promise.race([bridge.connect(), new Promise((r) => setTimeout(r, BOOT_TRY_MS))]);
  // lane HSUX: the lobby takes the Enter press while a pick waits on the CCP app (house/bridgeDoor.js); listen comes later
  let listenRef = null;
  const bridgeDoor = installBridgeDoor({ bridge, base: domeHost().base, xr, storage: store, pick: () => (listenRef ? listenRef.pending : null) });
  if (earlyHold) earlyHold.off();   // lane LINK: the lobby holds the press from here (it waits on the website's first answer)
  domeHost().setBlocked(() => bridgeDoor.blocked());   // preview bug 2: the in-VR load card's Windows line
  if (backFromPc) bridgeDoor.returned();
  window.addEventListener('pageshow', (e) => { if (e && e.persisted) bridgeDoor.back(); });

  // ---- the room, once: the niche preset, the media, the shell and the dealer ----
  let presets = null;
  const wordsOnAtStart = bridge.on;   // lane OWNLATE: whether the words below are read through the CCP app's bridge
  try { presets = await installPresets({ dome, switches }); } catch (e) { dbg.error = 'presets: ' + (e && e.message); }
  dome.on('preset', (p) => {
    if (!p || !p.palette) return;
    document.documentElement.style.setProperty('--dome-ink', p.palette.ink);
    document.documentElement.style.setProperty('--dome-pale', p.palette.pale);
  });
  const media = createMedia({ THREE, renderer, dome });
  if (dome.preset && typeof media.setNiches === 'function') media.setNiches(dome.preset.niches);
  try { await media.load(); } catch (e) { dbg.error = 'manifest: ' + (e && e.message); }
  mark('media');
  const dfeed = createDomeFeed({ items: media.items, count: 24, statsSeed: await readStats(), save: saveStats });
  let dealer = null;
  const dealerRef = {
    swap: (...a) => (dealer ? dealer.swap(...a) : null), turnPage: (...a) => (dealer ? dealer.turnPage(...a) : null),
    setFocused: (i) => { if (dealer) dealer.setFocused(i); }, setWarm: (i) => { if (dealer) dealer.setWarm(i); },
    setGaze: (az, el) => { if (dealer) dealer.setGaze(az, el); }, slot: (i) => (dealer ? dealer.slot(i) : null),
    videoOf: (i) => (dealer ? dealer.videoOf(i) : null),
  };
  const modes = { drift: null, cut: null };
  function wire(tileSet) {
    dealer = createDealer({ media, dfeed, shell, dome });
    dealer.bind(tileSet);
    dfeed.setCount(tileSet.tiles.length);
    dealer.dealPage(dfeed.turn('next'), 0, 0.2);
  }
  const warmTiles = (set) => { if (set && set.warm) set.warm(renderer, b.activeCamera(), scene); };
  const shell = mountShell({ THREE, world, dome, switches, onRebuild: (tileSet) => {
    if (modes.drift) modes.drift.focusReset();
    if (dealer) dealer.dispose();
    warmTiles(tileSet);
    wire(tileSet);
  } });
  warmTiles(shell.tiles);
  if (shell.tiles && media.items.length) wire(shell.tiles);

  // the play field (dome/cut/main.js): in the rig in the headset, origin at the seated eye, -Z ahead; in the scene off it
  const field = new THREE.Group();
  field.name = 'house-field';
  keeper.watch(field);
  const seatField = () => { const host = xr.presenting && xr.rig ? xr.rig : scene; if (field.parent !== host) host.add(field); };
  seatField();
  xr.on('start', seatField);
  xr.on('end', seatField);

  // the cut game's sound bus, once for the page (the cut mode's contract plays on it)
  const audio = createAudio();
  // lane RAYHUM: the quiet hum under every house screen (./hum.js), on its own context, through the hush
  const hum = createHum({ hush, xr, house, dome });
  const wake = () => { audio.resume(); hum.resume(); menuShots.resume(); };
  window.addEventListener('pointerdown', wake);
  window.addEventListener('keydown', wake);
  xr.on('start', wake);

  // the depth arc runs in the modes only, and stands still while the house is paused
  const tick0 = dome.tick;
  dome.tick = (dt) => tick0(house.where === 'doors' ? 0 : dt * still.rate());

  // ---- the help lane (./help/, by dynamic import; skipped when missing) ----
  let helpMod = null, help = null;
  try { helpMod = await import('./help/index.js'); } catch (e) { helpMod = null; dbg.helped = 'missing'; }
  const yLine0 = yLineFor({ kit, helpModule: helpMod, onPress: () => {
    if (help && typeof help.toggleOptions === 'function') help.toggleOptions();
    else if (help && typeof help.openOptions === 'function') help.openOptions();
  } });
  // pass 19: the Y line is the Y press, never shot at (its widgets are marked as they are drawn)
  const yLine = (...a) => { const r = yLine0(...a); if (r && r.widget) yWidgets.add(r.widget); return r; };

  // ---- the doors' screens ----
  let screen = 'doors';
  // lane LINK: on the flat page no door is taken while the page still waits on the website's first answer about the CCP app
  // preview bug 25: and a door pressed on the flat page goes through the lobby like the Enter VR press (the one-time steps)
  const refuse = (fn) => (...a) => { if (blocked() || (!xr.presenting && (bridgeDoor.waiting() || bridgeDoor.door()))) { dbg.refused = (dbg.refused || 0) + 1; return; } fn(...a); };
  const doors = mountDoors({ THREE, kit, xr, field, yLine, presets, upload: tear.old ? null : (t) => renderer.initTexture(t), on: {
    door: refuse((name) => { if (name === 'watch') setScreen('watch'); else if (name === 'play') openPicker('play'); }),
    watch: refuse((name) => { if (name === 'drift') enterDrift(); else if (name === 'session') openPicker('session'); }),
    backToDoors: refuse(() => setScreen('doors')),
    nicheOpen: refuse(() => setScreen('niche')),
    niche: refuse((id) => { if (presets && presets.preset && presets.preset.id !== id) presets.pick(id, 'card'); doors.refresh(); setScreen('doors'); }),
    link: refuse(() => setScreen('link')),
  } });
  // ---- lane LINKDOOR: "Link with the CCP app" over the doors, and its code card (./link.js, ./linkPanel.js) ----
  // The website's own typed-code sign-in from this page: the code card shows the code, the CCP app on the PC claims it,
  // the poll signs this browser in, and the remote below listens again with no reload (in VR the session never drops).
  linkCard = mountLinkPanel({ THREE, kit, xr, field, upload: tear.old ? null : (t) => renderer.initTexture(t), on: {
    back: refuse(() => setScreen('doors')),
    retry: refuse(() => linkFlow.retry()),
  } });
  let linkedT = null;
  const linkFlow = createLinkFlow({ storage: store, onChange: (v) => linkCard.set(v),
    onLinked: () => {
      if (remote) remote.revive();
      doors.setLink('linked');
      if (linkedT != null) clearTimeout(linkedT);
      // "Linked with the CCP app on your PC" for a moment, then the doors
      linkedT = setTimeout(() => { linkedT = null; if (screen === 'link') setScreen('doors'); }, PAIR.linkedMs);
    } });
  linkCard.set(linkFlow.view());
  const flat = createFlatPointer({ THREE, canvas: renderer.domElement, camera: () => b.activeCamera(), xr, panels: () => [...doors.panels(), ...linkCard.panels()] });
  dome.on('preset', () => doors.refresh());

  // the doors' pictures: four from the pool, credited while a screen shows a Scrolller one; lane MINE: from what the
  // player's pictures pick lets through (Scrolller, the player's own, or both), dealt again on a pick; lane GIFDOORS:
  // GIFs that play and stills, each on its door's own quad, a screen's two never the same while another exists
  const doorPics = createDoorPictures({ media, doors, onChange: () => credit() });
  doorPics.deal();
  dome.on('pictures', () => { try { doorPics.deal(); } catch (e) { /* the doors keep their pictures */ } });

  if (helpMod && typeof helpMod.mountHelp === 'function') {
    try {
      help = await helpMod.mountHelp({ THREE, kit, house, dome, field, xr, boot: b, tear: { hot: !tear.old, grey: tear.grey },
        mine: withFitRows(createMine({ media, presets }), fitStore()) }); dbg.helped = 'mounted';
      if (help.addCard) help.addCard('stop', { card: COPY.remote.stop, foot: COPY.remote.stop.foot });   // lane LISTEN: the PC's stop
    }
    catch (e) { help = null; dbg.helped = 'threw: ' + String(e && e.message || e).slice(0, 80); console.error('[house] help failed to mount', e); }
  }
  if (presets) presets.start();
  // ---- lane OWNLATE: the player's own pictures and words when the CCP app's bridge comes on after the load ----
  // (./ownLate.js) On the website the bridge mostly turns on at the Enter press or after the trust step, after the
  // manifest and the words were read: each change to on asks the PC once, each drop takes the PC's pictures away.
  let ownLate = null;
  if (domeHost().base === 'site') {
    ownLate = followOwn({ bridge, media, presets, wordsOnAtStart,
      onPictures: () => {
        // a dome that had no picture at the load (no Scrolller consent on the site) is dealt now
        if (!dealer && shell.tiles && media.items.length) { dfeed.append(media.items); wire(shell.tiles); }
      },
      onOffer: () => { if (help && typeof help.refreshOptions === 'function') help.refreshOptions(); } });
    ownLate.check();
  }
  let away = null;
  try { away = installAwayLine({ THREE, kit, xr, dome }); } catch (e) { away = null; }

  // ---- the places ----
  const moments = createMoments({ moment: (name) => house.moment(name), seen: (id) => house.seen(id) });
  let awake = null;          // 'drift' | 'cut' | null (the doors)
  let gen = 0;
  let selfGo = false;
  const mounting = { drift: null, cut: null };
  const go = (where, opts) => { selfGo = true; try { house.go(where, opts); } finally { selfGo = false; } };

  function parkTurn(on) {
    if (on) { if (!dome.focus) dome.focus = TURN_PARK; }
    else if (dome.focus === TURN_PARK) dome.focus = null;
  }
  function lobby(on) { b.setHold(on ? LOBBY.hold : 0, false, LOBBY.key); }
  function credit() {
    const want = (screen === 'doors' || screen === 'watch') && doors.pictures > 0 && doorPics.remote;
    if (want) sourceCredit.hold('house:doors'); else sourceCredit.drop('house:doors');
  }
  function setScreen(s) {
    const was = screen;
    screen = s;
    if (s === 'niche' && was !== 'niche') house.pause('niche');
    if (was === 'niche' && s !== 'niche') house.resume('niche');
    doors.show(s === 'doors' || s === 'watch' || s === 'niche' ? s : null);
    // lane LINKDOOR: the code card in the doors' place; leaving it stops its clock (a code out keeps being polled)
    if (linkCard) linkCard.show(s === 'link');
    if (s === 'link' && was !== 'link') linkFlow.open();
    if (was === 'link' && s !== 'link') linkFlow.close();
    lobby(s != null);
    if (s != null) parkTurn(true);
    credit();
  }
  /** Every mode to sleep (the doors' screens and pickers come up over the room). */
  function sleepModes(except = null) {
    for (const k of ['drift', 'cut']) if (k !== except && modes[k] && !modes[k].asleep) { modes[k].sleep(); dbg.swaps++; }
    if (awake !== except) awake = except;
    if (except !== 'drift') parkTurn(true);
  }
  function ensure(kind) {
    if (modes[kind]) return Promise.resolve(modes[kind]);
    if (!mounting[kind]) {
      dbg.mounts[kind]++;
      const p = kind === 'drift'
        ? mountDrift({ THREE, renderer, scene, world, xr, dome, media, boot: b, house, switches, getTiles: () => shell.tiles, dealer: dealerRef, dfeed, keeper, hush, swallowed, still })
        : mountCutMode({ THREE, renderer, scene, world, field, xr, dome, media, boot: b, shell, audio, house, knob, moments, keeper, swallowed, still });
      mounting[kind] = p.then((h) => { modes[kind] = h; if (kind === 'cut') window.__cut = { cut: h.cut, boot: b, dome, state: h.stats, lanes: h.api, frames: () => b.frames() }; return h; });
    }
    return mounting[kind];
  }
  function toDoors(s = 'doors') {
    gen++;
    sleepModes();
    if (house.where !== 'doors') go('doors');
    setScreen(s);
  }
  // one knob for the cut mode's stream lane, refilled for each door (the stream reads its kind, words and pills live)
  const knob = {};
  // round 14 (lane POOL-A): a deeper pick of a video with no Deeper show is a plain session (house.session 'plain' while
  // it runs, so the help card and the moments follow it); the switch the player left on comes back with the next picker
  let heldSwitch = null;
  const switchBack = () => { const s = heldSwitch; heldSwitch = null; return s ? { session: s } : {}; };
  const knobHandlers = {
    yLine, blocked,
    onPick: (p) => {
      heldSwitch = knob.kind !== 'play' && p.asked && p.asked !== p.session ? p.asked : null;
      if (knob.kind === 'play') go('play', { track: p.id, difficulty: p.difficulty });
      else go('session', { track: p.id, session: p.session });
      moments.enter(house.where);
      setScreen(null);
    },
    onBack: () => { if (knob.kind === 'session') { gen++; sleepModes(); setScreen('watch'); } else toDoors(); },
    onPicker: () => { go('doors', { picker: knob.kind, ...switchBack() }); setScreen('pick-' + knob.kind); },
  };
  const setKnob = (kind) => Object.assign(knob, pickerKnob(kind, { session: house.session, difficulty: house.difficulty }, knobHandlers));
  setKnob('session');

  /** choice ({ session } or { difficulty }, lane LISTEN: the CCP app's pick) is set on the house before the picker opens. */
  async function openPicker(kind, choice = null) {
    const my = ++gen;
    sleepModes('cut');
    awake = 'cut';
    const back = switchBack();
    if (choice || house.where !== 'doors' || back.session) go('doors', { picker: kind, ...back, ...(choice || {}) });
    setKnob(kind);
    setScreen('pick-' + kind);
    const fresh = !modes.cut;
    const h = await ensure('cut');
    if (gen !== my) { h.sleep(); return false; }
    if (!fresh) h.wake();
    return true;
  }
  async function enterDrift() {
    const my = ++gen;
    sleepModes('drift');
    awake = 'drift';
    go('drift');
    moments.enter('drift');
    setScreen(null);
    parkTurn(false);
    const h = await ensure('drift');
    if (gen !== my) { h.sleep(); return; }
    h.wake();
  }
  // a move asked for by someone else (the help lane's "back to the doors")
  house.on('go', (e) => {
    if (selfGo || !e) return;
    if (e.to === 'doors') toDoors(screenAfterGo('doors', {}));
    else if (e.to === 'drift') enterDrift();
  });
  house.on('exit', () => { try { dome.surface(); } catch (e) { /* ignore */ } });

  // ---- lane LISTEN: the CCP app's picks and its stop (./remote.js hears them, ./listen.js moves with the moves above) ----
  let sent = null;
  try { sent = createSentLine({ THREE, kit, xr }); } catch (e) { sent = null; }
  // lane PICKER: a waiting Session or Play pick shows its video's thumbnail beside the words: the CCP app's poster through
  // the bridge, or the kit's (the levels ship no picture of their own); asked again when the bridge comes on
  const enterB = enterButton({ presenting: () => !!xr.presenting,
    thumbOf: (it) => (it && it.mode !== 'drift' && it.track ? domeHost().cut.poster(it.track) : null) });
  try { bridge.onChange(() => enterB.refresh()); } catch (e) { /* the words alone */ }
  const listen = installListen({ house, xr, presets, motion: b.motion, storage: store, line: sent,
    button: { set: (t, it) => { enterB.set(t, it); bridgeDoor.render(); }, get text() { return enterB.text; } },
    actions: {
      toDoors: () => toDoors(),
      enterDrift: () => enterDrift(),
      openPicker: (kind, choice) => openPicker(kind, choice),
      bridge: (raw) => { bridgeDoor.offer(raw); },
      playId: (id) => { const s = modes.cut && modes.cut.api && modes.cut.api.stream; return !!(s && s.playId && s.playId(id)); },
      // round 14 (lane POOL-A): whether the video's level has a Deeper show (false: a session on it plays plain)
      hasShow: (id) => { const s = modes.cut && modes.cut.api && modes.cut.api.stream; return s && s.showOf ? s.showOf(id) : null; },
      // from every place and while paused: the options and any card let go, every mode asleep (its video, clips and
      // sound let go), the doors, then the stop card holds the room still until the player closes it
      stop: () => {
        hum.stop();
        if (help) { try { help.closeOptions('remote'); } catch (e) { /* ignore */ } }
        toDoors();
        if (help) { try { help.showCard('stop', 'remote'); } catch (e) { /* ignore */ } }
      },
    } });
  listenRef = listen;
  // lane HSUX: the pick that waited on the Enter button while the player accepted the PC's certificate comes back
  // preview bug 2: else the pick that waited on the Enter button when the page loaded again (listen.js ARMED)
  { const kept = bridgeDoor.takePick(); if (kept) listen.onIntent(kept, { first: false }); else listen.restore(); }
  // lane LOBBY2: the account's live bridge rides on every intent answer, so the PC is found with no send at all
  remote = createRemote({ storage: store, opened: openedId, onIntent: (it, o) => listen.onIntent(it, o),
    onBridge: (br, o) => { bridgeDoor.live(br, o); },
    // lane LINKDOOR: signed out (a 401) puts "Link with the CCP app" over the doors; linked, a quiet mark
    onStatus: (st) => {
      if (st !== 'unknown') bridgeDoor.heard();   // lane LINK: the website answered
      doors.setLink(st === 'signed-out' ? 'offer' : st === 'linked' ? 'linked' : st === 'unknown' && linkFlow.view().phase === 'linked' ? 'linked' : null);
      if (st === 'signed-out') linkFlow.reset();
      else if (st === 'linked' && linkFlow.view().phase !== 'linked') { linkFlow.forget(); if (screen === 'link') setScreen('doors'); }
    },
    getState: () => ({ state: xr.presenting ? 'inside' : 'idle', where: house.where }) });
  house.on('go', () => remote.nudge());
  xr.on('start', () => remote.nudge());
  xr.on('end', () => remote.nudge());
  remote.start();
  bridgeDoor.listening();   // lane LINK: the press waits on the first answer from now, a few seconds at most

  // both grips held in a mode: back to the doors (never while the room is held)
  const grips = { left: false, right: false, hold: createGripHold(GRIPS_S) };
  xr.on('button', (e) => { if (e && e.name === 'grip' && (e.hand === 'left' || e.hand === 'right')) grips[e.hand] = !!e.pressed && !house.paused; });
  xr.on('end', () => { grips.left = false; grips.right = false; });

  setScreen('doors');

  // lane TEAR: the frame log (numbers to the kit while a session presents) and its pose check, drawn-frame matrices
  const flog = createFrameLog({ flags: tear, boot: b, help: () => (help ? help.stats() : null), governor: () => (gov ? gov.state() : null),   // pass 23 (lane PERF)
    state: () => ({ where: house.where, screen, paused: house.paused, options: house.options, card: help ? help.card : null, speed: still.rate() }) });
  // lane PCVR: a failed VR start goes home as its own line (it never presents, so no frame line would carry it)
  if (flog.on && typeof b.onStartRecord === 'function') b.onStartRecord((rec) => { if (rec) flog.startError(rec); });
  if (flog.on) {
    const named = {};
    let looks = 0;
    // the help lane mounts late: an object not there yet is looked for again once a second or so, never every frame
    const find = (name) => named[name] || (looks % 72 === 0 ? (named[name] = scene.getObjectByName(name) || null) : null);
    const before = scene.onBeforeRender;
    scene.onBeforeRender = (r, sc, cam, target) => {
      before.call(scene, r, sc, cam, target);
      if (!xr.presenting || !cam || !cam.isArrayCamera) return;
      looks++;
      flog.pose.check({ xrCam: cam, head: xr.head, grey: find('house-help-grey'), world, held: house.paused && still.rate() <= 0, roots: [
        { key: 'card', o: find('house-help-card-root'), open: !!(help && help.card) }, { key: 'options', o: find('house-help-options-root'), open: !!(help && help.optionsOpen) }] });
    };
  }

  // pass 23 (lane PERF): the frame governor, on in the headset (it reads only presenting frames), gov=off leaves it out
  const govK = govKnob(location.search);
  const gov = govK.off ? null : createGovernor({ pin: govK.pin });
  let govHz = 72, govHzAt = -1, govFov = false, govMip = 1;
  function govFrame(dt, presenting) {
    if (!gov) return null;
    const game = awake === 'cut' && modes.cut ? modes.cut.cut : null;
    const inLevel = presenting && !!game && house.where === 'play' && game.mode === 'play' && game.phase === 'play';
    const eligible = inLevel && !house.paused && !(game.still && game.still.on) && !(help && help.card);
    if (presenting && (govHzAt < 0 || (govHzAt += dt) > 1)) { govHzAt = 0; try { const r = b.xrInfo().rate; if (r > 0) govHz = r; } catch (e) { /* keep */ } }
    const rung = gov.frame(dt * 1000, govHz, eligible);
    const eff = inLevel ? rungEffects(rung) : rungEffects(0);
    if (eff.foveate !== govFov) { govFov = eff.foveate; try { if (eff.foveate && b.renderer.xr.setFoveation) b.renderer.xr.setFoveation(1); } catch (e) { /* ignore */ } }
    if (eff.mipEvery !== govMip) { govMip = eff.mipEvery; try { const s = modes.cut && modes.cut.api && modes.cut.api.sync; if (s && s.setMipEvery) s.setMipEvery(govMip); } catch (e) { /* ignore */ } }
    return eff;
  }
  b.onFrame((dt, presenting) => {
    flog.frame(dt, presenting);
    // lane TEAR: a held room is never turned by the gaze (the card and the menu stand in the rig, the room must not slide behind them)
    if (!tear.old) b.holdGaze(house.paused);
    // the field and the flat camera (dome/cut/main.js): straight ahead from the field's origin, except in Drift, where
    // the flat page keeps the dome's slow look round
    const home = presenting ? (xr.rig || scene) : scene;
    if (field.parent !== home) home.add(field);
    if (!presenting && awake !== 'drift') { b.camera.rotation.set(0, 0, 0); b.camera.updateMatrixWorld(true); }
    const run = house.paused ? 0 : dt;
    // lane SMOOTH: the room's speed (1 runs, 0 still), the sound and the video pictures eased with it
    const speed = still.frame();
    // pass 23 (lane PERF): the frame governor (house/governor.js) reads this frame's period and, in a level, applies its rung
    const govEff = govFrame(dt, presenting);
    if (fill.allTiles == null && dealer && shell.tiles && ((dealer.counts && dealer.counts.dealt) || 0) >= shell.tiles.tiles.length) mark('allTiles');
    if (speed > 0) {
      // pass 20 (director): in a Stillness the room slows with the play field and catches up after the release, as on
      // the cut page (dome/cut/main.js); at rest the rate is 1 and nothing changes
      const game = awake === 'cut' && modes.cut ? modes.cut.cut : null;
      const roomK = game && game.still && game.still.rate > 0 ? Math.min(STILL.roomMax, game.still.rate) : 1;
      // pass 23 (lane PERF): the room's live tile clips upload 15 a second while a Play level runs (house/tileRate.js)
      if (dealer && dealer.setLiveStep) dealer.setLiveStep(govEff && govEff.tileStepS ? govEff.tileStepS : levelTileStep({ awake, where: house.where, phase: game && game.phase, mode: game && game.mode, paused: house.paused, full: tileFull }));
      if (dealer && dealer.setLiveHeld) dealer.setLiveHeld(!!(govEff && govEff.tilesHeld));
      if (dealer) dealer.frame(dt * speed * roomK, depthNorm(dome.depth));
      shell.frame(dt * speed * roomK);
    }
    doorPics.frame(dt, speed);
    doors.frame(dt);
    linkCard.frame(dt);
    if (house.where === 'doors') moments.doors(run, { screen, filled: fill.allTiles != null });
    const m = awake && modes[awake];
    if (m && !m.asleep) {
      m.frame(dt);
      if (awake === 'drift' && house.where === 'drift') moments.drift(run, { bubbles: m.bubbles() });
      else if (house.where === 'session' || house.where === 'play') moments.run(run);
    }
    // pass 22 (lane CARDS): a card up in a run keeps the next power-up card POWER.gapS of running time away
    if (help && help.card && (house.where === 'session' || house.where === 'play')) moments.card();
    // pass 22 (director): never while a level plays, where each grip starts a power-up (flow.js gripsGoHome)
    if (gripsGoHome(house.where) && !house.paused && grips.hold.step(dt, grips.left, grips.right)) toDoors();
    else if (!gripsGoHome(house.where)) grips.hold.step(0, false, false);
    // the controllers' rays while the room is held: the session's own lines, at full speed (the owner: "the lasers got stuck")
    pointers.frame(presenting && house.paused);
    hum.frame(dt);
    menuShots.frame(dt * shotSpeed);
  });

  // lane DOORS: the controllers' ray lines are made in the headset's first frame; a hidden twin links their program here
  scene.add(warmRayLine(THREE));
  const warmScene = () => { try { renderer.compile(scene, b.activeCamera()); } catch (e) { /* compiled on first use */ } };
  xr.on('start', warmScene);
  warmScene();

  window.addEventListener('pagehide', () => {
    try { dfeed.flush(); } catch (e) { /* ignore */ }
    remote.stop();
    for (const h of [modes.drift, modes.cut, doorPics, doors, linkCard, linkFlow, away, help, listen, sent, bridgeDoor, ownLate]) { try { if (h && h.dispose) h.dispose(); } catch (e) { /* ignore */ } }
    flat.dispose();
    audio.dispose();
    hum.dispose();
    menuShots.dispose();
    still.dispose();
    pointers.dispose();
    hush.dispose();
    keeper.dispose();
  });

  // ---- the probe's window: numbers and states only ----
  const widgetOf = (what, i = 0) => (String(what).startsWith('card-') ? linkCard.widget(String(what).slice(5)) : doors.widget(what, i));
  const where2d = (what, i = 0) => {
    const got = widgetOf(what, i);
    if (!got) return null;
    const [p, w] = got;
    if (!p.mesh.visible) return null;
    const v = new THREE.Vector3(((w.x + w.w / 2) / p.width - 0.5) * p.widthM, (0.5 - (w.y + w.h / 2) / p.height) * p.heightM, 0);
    p.mesh.updateMatrixWorld(true);
    p.mesh.localToWorld(v);
    const cam = b.activeCamera();
    cam.updateMatrixWorld(true);
    v.project(cam);
    const r = renderer.domElement.getBoundingClientRect();
    return { x: Math.round(r.left + (v.x + 1) / 2 * r.width), y: Math.round(r.top + (1 - v.y) / 2 * r.height) };
  };
  window.__house = {
    house, dome, boot: b,
    state() {
      const mem = renderer.info && renderer.info.memory ? renderer.info.memory : {};
      return {
        presenting: !!xr.presenting, where: house.where, screen, awake, paused: house.paused, holders: holding.holders(), options: house.options,
        session: house.session, difficulty: house.difficulty, swaps: dbg.swaps, mounts: { ...dbg.mounts }, refused: dbg.refused || 0,
        doors: doors.state(), doorPics: doorPics.stats(), menuShots: menuShots.stats(), moments: moments.stats(), hush: hush.stats(), hum: hum.stats(), still: still.stats(), pointers: pointers.stats(), keeper: keeper.stats(), help: dbg.helped, error: dbg.error,
        preset: dome.preset ? dome.preset.id : null, needCard: presets ? presets.needCard : null,
        drift: modes.drift ? modes.drift.stats() : null, cut: modes.cut ? modes.cut.stats() : null,
        gpu: { textures: mem.textures | 0, geometries: mem.geometries | 0 }, video: media.stats ? { live: media.video ? media.video.live : null, max: media.maxDecoders } : null,
        fill: { ...fill }, hold: +b.holdLevel.toFixed(3), holds: b.holds(), depth: +dome.depth.toFixed(3),
        turn: { gaze: b.turnState().gazeOk, parked: dome.focus === TURN_PARK }, grips: +grips.hold.held.toFixed(2),
        tiles: shell.tiles ? shell.tiles.tiles.length : 0, dealt: dealer && dealer.counts ? dealer.counts.dealt : 0,
        seen: ['c1', 'c2', 'c3', 'c4', 'c5', 'c6', 'c7'].filter((id) => house.seen(id)),
        remote: remote.stats(), listen: listen.stats(), sent: sent ? sent.state() : null,
        host: domeHost().mode, bridge: bridge.stats(), bridgeDoor: bridgeDoor.state(), ownLate: ownLate ? ownLate.stats() : null,
        link: { band: doors.link, flow: linkFlow.stats(), card: linkCard.state() },
        tear: { ...tear, log: flog.stats() },
        // lane MINE: the pictures and words picks, counts only (never a phrase, a file name or an address)
        mine: (() => { try {
          const p = media.pictures ? media.pictures() : null, w = presets && presets.words ? presets.words() : null, d = dealer && dealer.switchStats ? dealer.switchStats() : null;
          return { pictures: p ? p.value : null, own: p ? p.own : null, remote: p ? p.remote : null, app: p ? p.appSource : null, words: w ? w.value : null, ownWords: w ? w.own : null,
            items: media.items.length, ownShown: media.items.filter((it) => !it.remote).length, turns: d ? d.pictures : null, onDome: d ? d.wantedOnDome : null, fullMs: d ? d.fullMs : null };
        } catch (e) { return null; } })(),
        screenFit: fitStore().stats(),   // lane DOME
        motion: b.motion ? b.motion.level : null, enter: (() => { const e = document.getElementById('enter-vr'); return e ? e.textContent : null; })(),
      };
    },
    /** Where a doors widget sits on the flat page (CSS px): watch, play, niche, link, drift, session, back, cell (i), y; the
     *  code card's as card-back, card-retry, card-code. */
    where: where2d,
    /** Pass 19: where a doors widget's middle is in the world (numbers only), for a probe aiming a ray at it. */
    world(what, i = 0) {
      const got = widgetOf(what, i);
      if (!got) return null;
      const [p, w] = got;
      const v = new THREE.Vector3(((w.x + w.w / 2) / p.width - 0.5) * p.widthM, (0.5 - (w.y + w.h / 2) / p.height) * p.heightM, 0);
      p.mesh.updateMatrixWorld(true);
      p.mesh.localToWorld(v);
      return { x: v.x, y: v.y, z: v.z };
    },
    /** Pass 19: the menu shots' clock at k of the frame time (a probe holds a ball in flight for a still). */
    shotSpeed(k) { shotSpeed = Math.max(0, Math.min(1, Number(k) || 0)); return shotSpeed; },
    /** Press a doors widget as the trigger would. */
    press(what, i = 0) { const got = widgetOf(what, i); if (!got || !got[1].press) return false; got[1].press(-1); return true; },
    /** Probes: the places, as the presses would reach them (the presses' own refusals apply). */
    enterDrift: () => enterDrift(),
    openPicker: (kind) => openPicker(kind === 'play' ? 'play' : 'session'),
    screen: (s) => setScreen(s),
    toDoors: () => toDoors(),
    grips(on) { grips.left = !!on; grips.right = !!on; },
    frames: () => b.frames(),
  };
}

main().catch((e) => { console.error(e); window.__houseBootError = String(e && e.message || e); });
