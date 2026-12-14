/* ============================================================================
 * dome/cut/stream/index.js - lane STREAM of the cut game: the HypnoTube video,
 * the picker, the countdown, the track and its clock, the result.
 *
 *   mount({ THREE, renderer, scene, world, field, xr, dome, media, cut, boot, shell, params })
 *     -> { api, frame(dt), dispose() }
 *
 * It calls cut.claimFlow() at mount and owns the phases from then on:
 *   'pick'      an in-scene card in front of the player: three videos rolled
 *               from the pool (/__cut/pool.json), "roll again", and a length
 *               row (5 min, 10 min, 20 min, full; the last choice remembered).
 *               ONE press on a card picks it and starts.
 *   'loading'   /__cut/resolve (fresh at every start), a <video> on
 *               /__cut/media/<id> (crossOrigin, playsInline, not looped), its
 *               sound through createMediaElementSource into cut.audio.music,
 *               until it can play through the first seconds; then
 *               cut.setTrack({ id, title, pageUrl, duration, capS, video, audio }).
 *   'countdown' 3, 2, 1 in the scene (COUNTDOWN_S).
 *   'play'      video.play() and cut.setClock(the smooth track clock,
 *               stream/clock.js). The sound fades over the last FADE_S of a cap.
 *   'done'      at the cap or the video's end: the result card, "again" (the
 *               same video and length, resolved again) or "another" (a fresh roll).
 * ?v=<page address or id>&len=<300|600|1200|full> skips the picker; with no
 * user gesture yet the browser may refuse to play, and the loading card then
 * asks for one press. ?streamdebug=1 adds a plain flat screen of the video
 * far behind the play window (the dome's own video screen is the sync lane's).
 *
 * The Quest has three video decoders: the track holds one of the page's
 * decoder slots (dtrh/engine/xr/video/videoGate.js reserveSlot, the slot a clip
 * the game itself asks for) from mount to dispose, so the dome's tiles get at
 * most the other two and the track always has its own.
 *
 * Panels hang in the field (in the rig in the headset, never the world group,
 * so the room's turn never moves them), straight ahead. The kit's ray targets
 * take the trigger; stream/pointer.js takes the flat page's mouse.
 * window.__cut.lanes.stream (api) is numbers and states only: no address.
 *
 * Doors fold-in (lane HOUSE, 2026-12-10), additive: mount(..., house) where house is the Hypnodrome house's picker
 * knob (dome/house/cutMode.js), { kind: 'session' | 'play', session: 'plain' | 'deeper', difficulty, copy, pills,
 * yLine?, blocked?(), onPick({ id, title, session, difficulty }), onBack(), onPicker() }. With it: the cards are the catalogue
 * levels (the deeper cards, in both kinds), every video plays whole, the picker has the house's own row (show:
 * plain / deeper, or difficulty) in place of the length and mode rows (stream/panels.js), the address's ?v= is not
 * read, a pick tells the house before it starts, "another" tells it the picker is back, and both grips are the house's
 * (they lead back to the doors), so this lane's own grip end is off; while blocked() answers true no press on
 * this lane's panels is taken (a card or the options hold the room). Without house nothing here changes.
 *
 * Lane PICKER (2026-12-10): the house's picker lists every level, a page of six (flow.js PAGE) at a time, shortest
 * first; the arrows beside the cards and the stick (dome 'stick', up or down, from either hand) turn the page, which is
 * kept between visits and moves to the page of the video a run played (a pick from the CCP app too).
 *
 * Pass 30 (lane LIVE, stream/livelevel.js): a card whose video has no level yet (no catalogue track, no level file)
 * waits for the kit server's build of one (/__cut/level/<id>.json) on the loading card, which then names the real
 * step and fills its bar; the run starts when the level is ready, or after LIVE_WAIT.maxS or a failed build on the
 * live plan (the built level is used from the next play). The house's picker shows the videos sent from the PC's
 * /send page first (/__cut/sent.json, asked again every LIVE_WAIT.sentPollMs while the picker shows).
 * ==========================================================================*/

import * as kit from '../../../dtrh/engine/xr/ui/index.js';
import { reserveSlot } from '../../../dtrh/engine/xr/video/videoGate.js';
import { COUNTDOWN_S } from '../core/contract.js';
import { readAsk, capFor, lengthsOffered, lengthInForce, recallLen, storeLen, rollCards, DEFAULT_LEN, showsResult, trackCards, canRoll,
  levelKnobFor, setLevelKnob, modeSearch, readMode, recallMode, storeMode, modeInForce, modeLit, tracksOnly, cardsFor, canRollIn, createGripHold, MODE_PILLS,
  readDiff, recallDiff, storeDiff, diffShown, diffForRun, DIFF_PILLS, hasShow, cardShow, showCount, runModeFor,
  allLevels, pageCount, clampPage, pageOf, pageOfId, stickStep } from './flow.js';   // lane PICKER: every level, a page at a time
import { createTrackClock } from './clock.js';
import { runOf, aheadOf, stopOf, cardOf } from './stretch.js';   // round 14 (lane POOL-B): a level that is one stretch of a longer video
import { createPickPanel, createLoadPanel, createCountPanel, createDonePanel, COPY } from './panels.js';
import { createFlatPointer } from './pointer.js';
// pass 15 (lane SCORE): the run's result, the records on the device, the results card, the picker lit the cheap way
import { createRecords, levelKey, recordable } from '../score/records.js';
import { createTally } from '../score/tally.js';
import { createResultPanel } from '../score/card.js';
import { createPickHot } from '../score/pickHot.js';
import { WORDS as SCORE_WORDS, playedLabel } from '../score/look.js';
// lane PAGE (the CCP home bridge): the routes come from the host seam (the kit's, the static levels, the PC's video)
import { domeHost } from '../../core/webhost.js';
import { waitForLevel, sentFirst, sentKey, LIVE_WAIT, WAIT_COPY, lineHoldLeft } from './livelevel.js';   // pass 30 (lane LIVE); pass 31 lineHoldLeft

export const LAYOUT = Object.freeze({
  pick: { el: 2, d: 1.45 },
  load: { el: 4, d: 1.5 },
  count: { el: 6, d: 1.8 },
  done: { el: 4, d: 1.5 },
  result: { el: 2, d: 1.6 },
  fadeS: 0.3,
});
export const READY_AHEAD_S = 4;     // seconds buffered before the countdown starts
export const LOAD_TIMEOUT_MS = 30000;
export const FADE_S = 1.5;          // the sound fades over the last seconds of a cap
// lane PICKER: the house's picker posters that land close together are handed to the picker in one change (one draw
// of its canvas, not one per poster), and at most POSTER_KEEP are kept (the page shown, the next one, a page back)
export const POSTER_BATCH_MS = 150;
export const POSTER_KEEP = 24;

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);
const smooth = (u) => { const x = clamp01(u); return x * x * (3 - 2 * x); };

export async function mount({ THREE, renderer, scene, field, xr, cut, boot, params, house = null, dome = null }) {
  cut.claimFlow();
  // lane PICKER: the stick pages the house's picker; dome.on is read now, while the house's scope stands in for it
  const domeOn = house && dome && typeof dome.on === 'function' ? dome.on.bind(dome) : null;
  const ask = house ? readAsk('') : readAsk(typeof location !== 'undefined' ? location.search : (params ? '?' + params.toString() : ''));
  // doors fold-in: the house's session switch as a cut mode (plain is today's watch), and back again for its pills
  const houseMode = (session) => (house.kind === 'play' ? 'play' : session === 'deeper' ? 'deeper' : 'watch');
  const houseValue = () => (house.kind === 'play' ? S.diff : S.mode === 'deeper' ? 'deeper' : 'plain');
  // doors fold-in: while the house holds the room (a card or the options are up) no press on these panels is taken
  const gate = (fn) => (house && typeof house.blocked === 'function' ? (...a) => { if (house.blocked()) return undefined; return fn(...a); } : fn);
  const storage = (() => { try { return window.localStorage; } catch (e) { return null; } })();
  const routes = domeHost().cut;
  const nowMs = () => (xr && typeof xr.now === 'function' ? xr.now() : performance.now());
  const slot = reserveSlot(true);
  const canvasFn = (w, h) => { const c = document.createElement('canvas'); c.width = w; c.height = h; return c; };

  const root = new THREE.Group();
  root.name = 'cut-stream';
  (field || scene).add(root);

  // ---------------------------------------------------------------- state ----
  const S = {
    pool: null, poolError: null, cards: [], lastRoll: [], len: undefined, tracks: [],
    mode: readMode(params && typeof params.get === 'function' ? params.get('mode') : null) || recallMode(storage) || 'play',   // round 9 (lane HOUSE)
    diff: readDiff(params && typeof params.get === 'function' ? params.get('diff') : null) || recallDiff(storage) || 'easy',   // round 10 (lane LEVELS)
    target: null, lenAsked: undefined, title: '', run: 0, runMode: null,
    video: null, audio: null, clock: null, capS: null, countLeft: 0, endedBy: null, waitStart: false,
    span: null,   // round 14 (lane POOL-B): the run's { startS, lenS, stretch } (stream/stretch.js runOf), null between runs
    all: [], page: 0,   // lane PICKER: the house's every level as cards, and the page shown (kept between visits)
    sent: [], sentKey: '', levelId: null,   // pass 30 (lane LIVE): the videos sent from the PC, the picked video with no level
    m: {},   // measurements of the current run (ms, numbers only)
    history: [],
  };
  if (house) {
    S.mode = houseMode(house.session);
    S.diff = readDiff(house.difficulty) || 'easy';
    S.len = null;   // the house plays every video whole
  }
  const shown = new Map();   // panel -> { want, a }

  // ---------------------------------------------------------------- panels ---
  const pick = createPickPanel({ THREE, kit, createCanvas: canvasFn,
    // round 8 (lane OVER): the card's level knob (flow.js levelKnobFor): his take on the video (hand=1), its catalogue
    // level (level=track, also what a take over the level records over), or neither
    // round 9 (lane HOUSE): in deeper the card plays its catalogue level (the show list is in it)
    onPick: gate((i) => { const v = S.cards[i]; if (v) pickVideo(v, 'card'); }),
    onLen: (len) => { S.len = len; storeLen(storage, len); showPick(false); },
    onRoll: () => { roll(); showPick(false); },
    onFree: () => freePlay(),
    // round 5 (lane TAKE): record mode is read once at load (main.js, record=1), so the switch opens the page again;
    // round 8 (lane OVER): into record mode over the level by default (over=1), and the over pill the same way, since
    // cut.overdub is read once at load as well
    onRecord: () => { if (typeof location === 'undefined') return; location.assign(location.pathname + modeSearch(location.search, { record: !cut.recording, over: true })); },
    onOver: (on) => { if (typeof location === 'undefined') return; location.assign(location.pathname + modeSearch(location.search, { record: true, over: !!on })); },
    recording: !!cut.recording,
    // round 9 (lane HOUSE): the mode pills; no reload (that would drop the owner out of the headset): the mode is set on
    // the contract at the next start. Moving between the track-only modes and the pool modes rolls new cards.
    // round 14 (lane POOL-A): deeper lights on the levels with a Deeper show, and offers only those, so moving into or out
    // of deeper rolls new cards when some levels have none
    onMode: (m) => { const was = tracksOnly(S.mode), wasDeeper = S.mode === 'deeper'; S.mode = modeInForce(m, showCount(S.tracks)); storeMode(storage, S.mode);
      showPick(was !== tracksOnly(S.mode) || (wasDeeper !== (S.mode === 'deeper') && showCount(S.tracks) !== S.tracks.length)); },
    // round 10 (lane LEVELS): the difficulty pills; no reload: set on the contract at the next start, remembered as the length is
    onDiff: (d) => { S.diff = readDiff(d) || 'easy'; storeDiff(storage, S.diff); showPick(false); },
    // doors fold-in: the house's own row (show or difficulty), back, and the Y line; no reroll, no storage
    house: house ? { get kind() { return house.kind; }, get copy() { return house.copy; }, get pills() { return house.pills; }, maxPills: 3, yLine: house.yLine,
      onHouse: gate((v) => { if (house.kind === 'play') S.diff = readDiff(v) || S.diff; else S.mode = modeInForce(houseMode(v), showCount(S.tracks)); showPick(false); }),
      onPage: gate((step) => turnPage(step)),   // lane PICKER: the arrows
      onBack: gate(() => { if (typeof house.onBack === 'function') house.onBack(); }) } : null });
  const load = createLoadPanel({ THREE, kit, createCanvas: canvasFn,
    onRetry: gate(() => start(S.target, S.lenAsked, S.title, 'retry')),
    onAnother: gate(() => toPick()),
    onStart: gate(() => { S.waitStart = false; if (cut.audio) cut.audio.resume(); beginPlay(); }) });
  const count = createCountPanel({ THREE, kit, createCanvas: canvasFn });
  const done = createDonePanel({ THREE, kit, createCanvas: canvasFn,
    onAgain: gate(() => start(S.target, S.lenAsked, S.title, 'again')),
    onAnother: gate(() => toPick()) });
  // pass 15 (lane SCORE): a Play run ends on the results card (the plain done card stays for the theater modes and a run
  // with nothing to record); the records live on the device; the picker lights its cards and buttons on their own quads
  const records = createRecords(storage);
  const tally = createTally(cut);
  const result = createResultPanel({ THREE, kit, createCanvas: canvasFn,
    onAgain: gate(() => start(S.target, S.lenAsked, S.title, 'again')),
    onBack: gate(() => toPick()) });
  const upload = (t) => { if (t && renderer && typeof renderer.initTexture === 'function') renderer.initTexture(t); };
  const pickHot = createPickHot({ THREE, pick, createCanvas: canvasFn, upload });
  const all = [pick.panel, load.panel, count.panel, done.panel, result.panel];
  pick.panel.placeAt({ az: 0, el: LAYOUT.pick.el, distanceM: LAYOUT.pick.d });
  load.panel.placeAt({ az: 0, el: LAYOUT.load.el, distanceM: LAYOUT.load.d });
  count.panel.placeAt({ az: 0, el: LAYOUT.count.el, distanceM: LAYOUT.count.d });
  done.panel.placeAt({ az: 0, el: LAYOUT.done.el, distanceM: LAYOUT.done.d });
  result.panel.placeAt({ az: 0, el: LAYOUT.result.el, distanceM: LAYOUT.result.d });
  for (const p of all) { p.setOpacity(0); root.add(p.mesh); shown.set(p, { want: false, a: 0 }); p.bindRays(xr); }
  const show = (p) => { for (const q of all) shown.get(q).want = q === p; };
  const flat = createFlatPointer({ THREE, canvas: renderer.domElement, camera: () => boot.activeCamera(), xr, panels: () => all.filter((p) => shown.get(p).want) });

  // the debug screen (?streamdebug=1): a plain quad far behind the play window, nothing more
  let debug = null;
  if (ask.debug) {
    const mat = new THREE.MeshBasicMaterial({ color: 0xffffff, toneMapped: false });
    const quad = new THREE.Mesh(new THREE.PlaneGeometry(3.2, 1.8), mat);
    quad.name = 'cut-stream-debug';
    quad.position.set(0, 0.6, -6);
    quad.visible = false;
    root.add(quad);
    debug = { quad, mat, tex: null };
  }

  // ---------------------------------------------------------------- pool -----
  async function loadPool() {
    try {
      const url = routes.pool();
      if (!url) { S.pool = []; return; }   // lane PAGE: no pool beside a site, the cards are the levels
      const r = await fetch(url, { cache: 'no-store' });
      if (!r.ok) throw new Error('pool ' + r.status);
      const j = await r.json();
      S.pool = Array.isArray(j.videos) ? j.videos : [];
    } catch (e) { S.pool = []; S.poolError = String(e && e.message || e); }
  }
  // round 6 (lane TRACKS): in play mode, while levels made from catalogue tracks exist (/__cut/tracks.json), the cards
  // are those videos and nothing else; a press on one starts its track level. The sync lane reads the address knob
  // level=track at every track from the page's shared params, so the knob is set (or cleared) here before a start.
  // round 8 (lane OVER): in record mode too, so a card can record over its catalogue level; each row also says whether he
  // has a take on that video (take: { n, over })
  async function loadTracks() {
    try {
      const r = await fetch(routes.tracks(), { cache: 'no-store' });
      const j = r.ok ? await r.json() : null;
      S.tracks = j && Array.isArray(j.tracks) ? j.tracks : [];
    } catch (e) { S.tracks = []; }
  }
  function useTracks() { return S.tracks.length > 0; }
  // pass 30 (lane LIVE): the videos sent from the PC's /send page (the kit server only), newest first
  const kitHere = () => { try { return domeHost().mode === 'kit'; } catch (e) { return false; } };
  async function loadSent() {
    if (!house || !kitHere()) return false;
    try {
      const r = await fetch('/__cut/sent.json', { cache: 'no-store' });
      const j = r.ok ? await r.json() : null;
      const list = j && Array.isArray(j.videos) ? j.videos : [];
      const key = sentKey(list);
      if (key === S.sentKey) return false;
      const newest = list.length && (!S.sent.length || String(S.sent[0].id) !== String(list[0].id));
      S.sent = list; S.sentKey = key;
      return newest ? 'newest' : true;
    } catch (e) { return false; }
  }

  // lane PICKER: the house's picker is a page of every level; its posters are kept by id, so a page shown before shows
  // its pictures at once, and the ones that land later reach the picker together
  const posters = new Map();   // id -> { img, ready }
  let posterTimer = null;
  function posterOf(id) {
    const key = String(id);
    let p = posters.get(key);
    if (!p) {
      const src = routes.poster(id);   // lane PAGE: none on a site with no CCP app connected
      if (!src || typeof Image === 'undefined') return null;
      const img = new Image();
      img.crossOrigin = 'anonymous';
      img.decoding = 'async';
      p = { img, ready: false };
      img.onload = () => { p.ready = true; if (!posterTimer) posterTimer = setTimeout(givePosters, POSTER_BATCH_MS); };
      img.onerror = () => { if (posters.get(key) === p) posters.delete(key); };   // asked for again the next time its page shows
      posters.set(key, p);
      img.src = src;
      if (posters.size > POSTER_KEEP) {
        const near = new Set([...pageOf(S.all, S.page - 1), ...S.cards, ...pageOf(S.all, S.page + 1)].map((v) => String(v.id)));
        for (const k of posters.keys()) { if (posters.size <= POSTER_KEEP) break; if (!near.has(k)) posters.delete(k); }
      }
    }
    return p.ready ? p.img : null;
  }
  function givePosters() {
    posterTimer = null;
    const pairs = [];
    S.cards.forEach((v, i) => { const p = posters.get(String(v.id)); if (p && p.ready && pick.state.posters[i] !== p.img) pairs.push([i, p.img]); });
    if (pairs.length) pick.setPosters(pairs);
  }
  function turnPage(step) {
    if (!house || !step) return S.page;
    const to = clampPage(S.page + step, S.all.length);
    if (to !== S.page) { S.page = to; S.cards = pageOf(S.all, S.page); showPick(false); }
    return S.page;
  }

  function roll() {
    if (house) {
      // every level (round 14: a session on one with no Deeper show plays it plain), the page kept where it was
      S.all = sentFirst(S.sent, allLevels(S.tracks, S.pool || [])).map((v) => cardOf(v));   // pass 30: the sent videos first
      S.page = clampPage(S.page, S.all.length);
      S.cards = pageOf(S.all, S.page);
      return;
    }
    S.cards = cut.recording ? (useTracks() ? trackCards(S.tracks, S.pool || [], S.lastRoll) : rollCards(S.pool || [], S.lastRoll))
      : cardsFor(house ? 'play' : S.mode, S.tracks, S.pool || [], S.lastRoll);   // the house: always the levels (round 14: every level, a session on one with no Deeper show plays it plain)
    S.cards = S.cards.map((v) => cardOf(v));   // round 14 (lane POOL-B): a stretch's card shows the stretch's length
    S.lastRoll = S.cards.map((v) => v.id);
    S.cards.forEach((v, i) => {
      const img = new Image();
      img.crossOrigin = 'anonymous';
      img.decoding = 'async';
      const id = v.id;
      img.onload = () => { if (S.cards[i] && S.cards[i].id === id) pick.setPoster(i, img); };
      const src = routes.poster(id);   // lane PAGE: none on a site with no CCP app connected
      if (src) img.src = src;
    });
  }
  function showPick(reroll) {
    if (reroll) roll();
    const offered = lengthsOffered(S.cards.map((v) => v.duration));
    S.len = lengthInForce(S.len === undefined ? recallLen(storage) : S.len, offered);
    // round 8 (lane OVER): in record mode with catalogue levels, the over pill and each card's line say what it records
    const overPill = cut.recording && useTracks() ? !!cut.overdub : null;
    const lineMode = overPill == null ? 'play' : overPill ? 'over' : 'blank';
    const rollable = cut.recording ? (useTracks() ? canRoll(S.tracks) : true) : canRollIn(S.mode, S.tracks);
    // pass 15 (lane SCORE): in Play each card carries its stars and its best score on the difficulty in force, and the
    // house's Play picker the totals line (once a run is on record)
    const playing = house ? house.kind === 'play' : S.mode === 'play' && !cut.recording;
    const withRec = (v) => { const k = levelKey(v.id, v.part); return k ? { ...v, rec: { stars: records.stars(k), best: records.best(k, S.diff) } } : v; };
    let totals = null;
    if (house && playing && S.tracks.length) {
      const t = records.totals(S.tracks.map((x) => { const c = cardOf(x); return levelKey(c.id, c.part); }));
      if (t.runs > 0) totals = { stars: SCORE_WORDS.totalStars(t.stars, t.of), played: SCORE_WORDS.totalPlayed(playedLabel(t.timeS)) };
    }
    // lane PICKER: the house's page, with the posters already here; the rest are asked for, and the next page's too
    const paging = house ? { page: S.page, pages: pageCount(S.all.length), posters: S.cards.map((v) => posterOf(v.id)) } : {};
    pick.show({ cards: playing ? S.cards.map(withRec) : S.cards, totals, lengths: offered, len: S.len, noPool: !S.cards.length, canRoll: rollable, over: overPill, lineMode,
      mode: S.mode, lit: { deeper: modeLit('deeper', showCount(S.tracks)) }, diff: S.diff, diffOn: diffShown(S.mode, !!cut.recording),
      houseValue: house ? houseValue() : null, houseLit: house && house.kind !== 'play' ? { deeper: modeLit('deeper', showCount(S.tracks)) } : null, ...paging });
    if (house) for (const v of pageOf(S.all, S.page + 1)) posterOf(v.id);
    show(pick.panel);
  }
  // a card's video started: its level knob (round 8), the house told first (it moves the player), then the run
  // round 14 (lane POOL-A): the run's own mode (runModeFor): a deeper pick of a video with no Deeper show plays it plain,
  // and the house hears the session it really is (session 'plain') beside the switch the player left on (asked)
  function pickVideo(v, by) {
    // lane PICKER: back at the picker after the run, the page holding this video (a pick from the CCP app too)
    if (house) { const p = pageOfId(S.all, v.id); if (p >= 0) S.page = p; }
    S.runMode = cut.recording ? null : runModeFor(S.mode, v);
    S.levelId = v.track || cut.recording ? null : String(v.id);   // pass 30 (lane LIVE): no catalogue level: maybe a built one
    S.knob = levelKnobFor(v, { recording: !!cut.recording, over: !!cut.overdub, mode: S.runMode || S.mode });
    setLevelKnob(params, S.knob);
    if (house && typeof house.onPick === 'function') {
      const asked = house.kind === 'play' ? null : houseValue();
      const session = asked && S.runMode === 'watch' ? 'plain' : asked;
      try { house.onPick({ id: v.id, title: v.title, session, asked, difficulty: house.kind === 'play' ? S.diff : null }); } catch (e) { /* the run starts anyway */ }
    }
    start(v.pageUrl, S.len, v.title, by);
  }
  function toPick() {
    teardown();
    cut.setPhase('pick');
    showPick(true);
    if (house && typeof house.onPicker === 'function') { try { house.onPicker(); } catch (e) { /* the picker shows anyway */ } }
  }
  function freePlay() {
    teardown();
    show(null);
    cut.reset();
    cut.setPhase('play');
  }

  // ---------------------------------------------------------------- loading --
  function teardown() {
    const v = S.video;
    S.run++;
    if (v) {
      try { v.pause(); } catch (e) { /* ignore */ }
      try { if (S.audio) S.audio.disconnect(); } catch (e) { /* ignore */ }
      try { v.removeAttribute('src'); v.load(); } catch (e) { /* ignore */ }
    }
    if (debug) { debug.quad.visible = false; if (debug.tex) { debug.tex.dispose(); debug.tex = null; debug.mat.map = null; debug.mat.needsUpdate = true; } }
    S.video = null; S.audio = null; S.clock = null; S.capS = null; S.endedBy = null; S.waitStart = false; S.span = null;
    if (cut.track) cut.setTrack(null);
    cut.setClock(null);
  }

  async function start(target, len, title, by) {
    if (!target) return;
    teardown();
    // round 9 (lane HOUSE): the mode of this run, on the contract before anything of the run starts (a take is always play)
    cut.setMode(cut.recording ? 'play' : (S.runMode || S.mode));
    // round 10 (lane LEVELS): the difficulty of this run, before its track (a take is always easy)
    cut.setDifficulty(diffForRun(S.diff, !!cut.recording));
    const run = S.run;
    const m = S.m = { by, pickAt: performance.now() };
    S.target = target; S.lenAsked = len === undefined ? DEFAULT_LEN : len; S.title = title || '';
    if (cut.audio) cut.audio.resume();
    cut.setPhase('loading');
    load.set({ title: S.title, line: COPY.fetching, progress: 0, failed: false, waitStart: false });
    show(load.panel);
    const fail = (why) => { if (run !== S.run) return; m.failed = why; load.set({ failed: true, line: why }); };
    let info;
    let lineAt = null;   // pass 31 (lane HOUSE): when the late or failed line showed, so it stays readable
    // lane PAGE: on the site the video comes from the CCP app on the PC (the bridge); with none connected, say so
    await routes.ready();
    if (run !== S.run) return;
    // pass 30 (lane LIVE): a video with no level yet waits here for the kit's build (the card names the step)
    if (S.levelId && by !== 'address' && kitHere()) {
      const w = await waitForLevel({ id: S.levelId, alive: () => run === S.run, startedAt: Date.now(), onState: (x) => {
        if (run !== S.run) return;
        m.levelStep = x.step; m.levelShare = x.share;
        load.set({ heading: x.state === 'building' ? WAIT_COPY.heading : '', line: x.line, progress: x.share });
      } });
      if (run !== S.run) return;
      m.level = w.state; m.levelMs = w.ms;
      if (w.state === 'ready' || w.state === 'none') load.set({ heading: '', line: COPY.fetching, progress: 0 });
      else { load.set({ heading: '', progress: 0 }); lineAt = performance.now(); }   // late or failed: the line says the run follows the live beat
    }
    const resolveUrl = routes.resolve(target);
    // preview bug 2: when the website says the CCP app runs, the line names the Windows network in place of "open CCP"
    if (!resolveUrl) { m.needApp = true; m.blocked = typeof routes.blocked === 'function' && routes.blocked(); return fail(m.blocked ? COPY.blocked : COPY.needApp); }
    try {
      const r = await fetch(resolveUrl, { cache: 'no-store', headers: routes.headers() });
      info = await r.json();
      if (!r.ok) throw new Error(info && info.error ? info.error : 'resolve ' + r.status);
      info.media = routes.media(info.media);
      if (!info.media) throw new Error('resolve: no video address');
    } catch (e) { return fail(String(e && e.message || e).slice(0, 80)); }
    if (run !== S.run) return;
    m.resolvedMs = Math.round(performance.now() - m.pickAt);
    S.title = info.title || S.title;
    // pass 31 (lane HOUSE): a late or failed line is kept while the first seconds fill (the bar still shows them)
    load.set(lineAt == null ? { title: S.title, line: COPY.buffering } : { title: S.title });

    const v = document.createElement('video');
    v.crossOrigin = 'anonymous';
    v.playsInline = true;
    v.setAttribute('playsinline', '');
    v.preload = 'auto';
    v.loop = false;
    v.addEventListener('loadeddata', () => { if (m.firstFrameMs == null) m.firstFrameMs = Math.round(performance.now() - m.pickAt); }, { once: true });
    v.addEventListener('ended', () => { if (run === S.run && cut.phase === 'play') finish('end'); });
    v.addEventListener('error', () => { if (run !== S.run) return; if (cut.phase === 'play') finish('error'); else fail(COPY.failed); });
    // round 14 (lane POOL-B): a video whose level is one stretch of it is put at the stretch's start before the countdown
    const from = runOf(info.id, info.duration).startS;
    if (from > 0) v.addEventListener('loadedmetadata', () => { try { if (run === S.run) v.currentTime = from; } catch (e) { /* the wait below sees it */ } }, { once: true });
    v.src = info.media;
    S.video = v;
    let audio = null;
    try {
      const ctx = cut.audio ? cut.audio.ctx : null;
      if (ctx && cut.audio.music) { audio = ctx.createMediaElementSource(v); audio.connect(cut.audio.music); }
    } catch (e) { audio = null; m.audioError = String(e && e.message || e).slice(0, 60); }
    S.audio = audio;

    // until it can play through the first seconds
    const ok = await new Promise((resolve) => {
      const t0 = performance.now();
      const tick = () => {
        if (run !== S.run) return resolve(false);
        if (v.error) return resolve(false);
        const dur = Number.isFinite(v.duration) && v.duration > 0 ? v.duration : (info.duration || 0);
        const span = runOf(info.id, dur);
        const len = span.lenS > 0 ? span.lenS : dur;
        const need = Math.min(READY_AHEAD_S, len > 0 ? Math.max(0.5, len - 0.5) : READY_AHEAD_S);
        let ahead = 0;
        try { ahead = aheadOf(v.buffered, span.startS); } catch (e) { ahead = 0; }
        // a stretch: only once the video sits at its start (the seek done)
        const placed = !(span.startS > 0) || (v.readyState >= 1 && !v.seeking && Math.abs((Number(v.currentTime) || 0) - span.startS) < 0.5);
        load.set({ progress: need > 0 ? ahead / need : 0 });
        if (placed && ((v.readyState >= 4) || (v.readyState >= 3 && ahead >= need))) return resolve(true);
        if (performance.now() - t0 > LOAD_TIMEOUT_MS) return resolve(false);
        setTimeout(tick, 100);
      };
      tick();
    });
    if (run !== S.run) return;
    if (!ok) return fail(COPY.failed);
    m.readyMs = Math.round(performance.now() - m.pickAt);
    // pass 31 (lane HOUSE): the late or failed line stays up LIVE_WAIT.lineHoldMs before the countdown takes the card
    const holdMs = lineHoldLeft(lineAt, performance.now());
    if (holdMs > 0) { m.lineHoldMs = holdMs; await new Promise((r) => setTimeout(r, holdMs)); if (run !== S.run) return; }
    const videoS = Number.isFinite(v.duration) && v.duration > 0 ? v.duration : info.duration;
    // round 14 (lane POOL-B): the run's own length: the whole video, or the stretch its level is (cut.track.stretch says
    // where it sits in the video; the duration, the cap and the clock are the stretch's own)
    S.span = runOf(info.id, videoS);
    const duration = S.span.lenS > 0 ? S.span.lenS : videoS;
    S.capS = capFor(S.lenAsked, duration);
    cut.reset();
    cut.setTrack({ id: String(info.id), title: S.title, pageUrl: info.pageUrl || null, duration, capS: S.capS, video: v, audio, stretch: S.span.stretch });
    if (debug) {
      debug.tex = new THREE.VideoTexture(v);
      if ('colorSpace' in debug.tex && THREE.SRGBColorSpace) debug.tex.colorSpace = THREE.SRGBColorSpace;
      debug.mat.map = debug.tex; debug.mat.needsUpdate = true; debug.quad.visible = true;
    }
    S.countLeft = COUNTDOWN_S;
    count.set({ n: COUNTDOWN_S, title: S.title });
    cut.setPhase('countdown');
    show(count.panel);
  }

  // ---------------------------------------------------------------- play -----
  async function beginPlay() {
    const v = S.video, run = S.run;
    if (!v) return;
    show(null);
    const m = S.m;
    m.playAt = performance.now();
    try { v.volume = 1; await v.play(); }
    catch (e) {
      if (run !== S.run) return;
      // no gesture yet (a ?v= start on the flat page): one press, then the same start
      S.waitStart = true;
      cut.setPhase('loading');
      load.set({ waitStart: true, line: COPY.startWhy });
      show(load.panel);
      return;
    }
    if (run !== S.run) return;
    if (typeof v.requestVideoFrameCallback === 'function') {
      v.requestVideoFrameCallback(() => { if (m.firstPlayedMs == null) m.firstPlayedMs = Math.round(performance.now() - m.playAt); });
    }
    S.clock = createTrackClock({ video: v, now: nowMs, startS: S.span ? S.span.startS : 0 });
    cut.setClock(S.clock.time);
    cut.setPhase('play');
  }

  function finish(by) {
    if (cut.phase !== 'play') return;
    if (typeof cut.settle === 'function') cut.settle();   // pass 32 (PLAY): a running hold's marks pop and pay before the score is read
    const v = S.video;
    S.endedBy = by;
    if (v) { try { v.pause(); } catch (e) { /* ignore */ } }
    const sc = cut.score || {};
    S.m.played = Math.round(cut.time() * 10) / 10;
    if (S.clock) S.m.clock = S.clock.stats();
    S.history.push({ id: cut.track ? cut.track.id : null, capS: S.capS, by, ...S.m });
    if (S.history.length > 8) S.history.shift();
    // round 9 (lane HOUSE): a theater run's card has no score, only what was watched and for how long
    done.set({ title: S.title, score: sc.score | 0, best: sc.best | 0, pops: sc.pops | 0, cuts: sc.cuts | 0, misses: sc.misses | 0, played: cut.time(),
      theater: cut.theater ? (house && cut.mode === 'watch' ? 'plain' : cut.mode) : null, difficulty: cut.theater || cut.recording ? null : cut.difficulty });
    // pass 15 (lane SCORE): a Play run is booked on the device and ends on the results card (a Session, a take and an
    // overdub record nothing); a run that failed is booked as played, never as passed
    const booked = recordable(cut) ? records.book({ key: levelKey(cut.track.id, cut.track.stretch), difficulty: cut.difficulty, score: sc.score | 0,
      ...tally.read(), streak: sc.best | 0, timeS: cut.time(), finished: by !== 'error' }) : null;
    S.result = booked;
    if (booked) result.set({ ...booked, title: S.title, backLabel: house || useTracks() ? SCORE_WORDS.back : COPY.another });
    cut.setPhase('done');
    // round 6 (lane TUNE): while the owner records a take the take lane's card answers the end, so this one stays away
    show(showsResult(cut.recording) ? (booked ? result.panel : done.panel) : null);
  }

  // ---------------------------------------------------------------- frame ----
  function frame(dt) {
    const s = Math.max(0, Math.min(0.1, Number(dt) || 0));
    const now = performance.now();
    for (const p of all) {
      const st = shown.get(p);
      const to = st.want ? 1 : 0;
      if (st.a !== to) { st.a = clamp01(st.a + (to ? 1 : -1) * s / LAYOUT.fadeS); p.setOpacity(smooth(st.a)); }
      if (p.mesh.visible) { if (p === pick.panel) pickHot.frame(now); else p.update(now); }   // pass 15: the picker through its lit quads
    }
    if (cut.phase === 'countdown') {
      S.countLeft -= s;
      const n = Math.max(1, Math.ceil(S.countLeft));
      if (count.state.n !== n) count.set({ n });
      if (S.countLeft <= 0 && !S.starting) { S.countLeft = 0; S.starting = true; beginPlay().finally(() => { S.starting = false; }); }
    } else if (cut.phase === 'play' && S.video) {
      // round 9 (lane HOUSE): both grips held leave a theater run (record mode's own gesture, its take lane's while recording)
      if (!house && cut.theater && !cut.recording && grips.hold.step(s, grips.left, grips.right)) { finish('grips'); return; }
      const t = cut.time();
      // round 14 (lane POOL-B): a stretch ends at its own end, as a cap does (the video goes on past it)
      const stop = stopOf(S.capS, S.span);
      if (stop) {
        const left = stop.stopS - t;
        S.video.volume = left < FADE_S ? clamp01(left / FADE_S) : 1;
        if (left <= 0) finish(stop.by);
      }
    }
  }

  // ---------------------------------------------------------------- grips ----
  // round 9 (lane HOUSE): the session's grip buttons, as the take lane hears them
  const grips = { left: false, right: false, hold: createGripHold() };
  const offs = [];
  if (xr && typeof xr.on === 'function') {
    offs.push(xr.on('button', (e) => { if (e && e.name === 'grip' && (e.hand === 'left' || e.hand === 'right')) grips[e.hand] = !!e.pressed; }));
    offs.push(xr.on('end', () => { grips.left = false; grips.right = false; }));
  }
  // lane PICKER: the stick pushed down shows the house picker's next page, up the one before; only while the picker is
  // what shows and the house does not hold the room (a push kept while this mode slept never turns a page at its wake)
  if (domeOn) {
    offs.push(domeOn('stick', (e) => {
      const step = stickStep(e && e.dir);
      if (!step || cut.phase !== 'pick' || !shown.get(pick.panel).want) return;
      if (typeof house.blocked === 'function' && house.blocked()) return;
      S.sticks = (S.sticks || 0) + 1;
      turnPage(step);
    }));
  }

  // ---------------------------------------------------------------- start ----
  await loadPool();
  await loadTracks();
  await loadSent();
  S.mode = modeInForce(S.mode, showCount(S.tracks));
  if (ask.v) { S.levelId = null; start(ask.v, ask.len === undefined ? (recallLen(storage) === undefined ? DEFAULT_LEN : recallLen(storage)) : ask.len, '', 'address'); }
  else { cut.setPhase('pick'); showPick(true); }
  // pass 30 (lane LIVE): a video sent from the PC while the picker shows becomes its first card (the first page shown)
  let sentTimer = null;
  if (house && kitHere()) {
    sentTimer = setInterval(async () => {
      if (cut.phase !== 'pick' || !shown.get(pick.panel).want) return;
      const changed = await loadSent();
      if (!changed || cut.phase !== 'pick' || !shown.get(pick.panel).want) return;
      if (changed === 'newest') S.page = 0;
      roll();
      showPick(false);
    }, LIVE_WAIT.sentPollMs);
  }

  // pass 15 (lane SCORE): the end card shown now, the results card or the plain one
  const endCard = () => (shown.get(result.panel).want ? result : done);
  function worldOf(what, i) {
    const map = { card: [pick, pick.cells[i] && pick.cells[i].b], len: [pick, pick.pills[i]], roll: [pick, pick.roll], over: [pick, pick.overPill], rec: [pick, pick.rec],
      arrow: [pick, pick.arrows[i] && pick.arrows[i].b],   // lane PICKER: 0 the page before, 1 the next
      mode: [pick, pick.modePills[i]], diff: [pick, pick.diffPills[i]],
      again: [endCard(), endCard().again], another: [endCard(), endCard().other], start: [load, load.start] };
    const [owner, w] = map[what] || [];
    if (!owner || !w || !w.visible || !owner.panel.mesh.visible) return null;
    const p = owner.panel;
    const v = new THREE.Vector3(((w.x + w.w / 2) / p.width - 0.5) * p.widthM, (0.5 - (w.y + w.h / 2) / p.height) * p.heightM, 0);
    p.mesh.updateMatrixWorld(true);
    return p.mesh.localToWorld(v);
  }

  const api = {
    state() {
      const v = S.video;
      return {
        phase: cut.phase, cards: S.cards.map((c) => ({ id: c.id, duration: c.duration, mark: c.mark, picked: !!c.picked, track: !!c.track, show: cardShow(c.track), take: c.take ? { ...c.take } : null })),
        tracks: S.tracks.length, roll: pick.roll.visible, levelKnob: params && typeof params.get === 'function' ? params.get('level') : null,
        handKnob: params && typeof params.get === 'function' ? params.get('hand') : null, knob: S.knob || null,
        overPill: pick.overPill.visible ? pick.state.over : null, lineMode: pick.state.lineMode,
        mode: S.mode, runMode: S.runMode || null, cutMode: cut.mode, diff: S.diff, cutDiff: cut.difficulty, diffRow: pick.diffPills.some((b) => b.visible), theater: !!cut.theater, modeLit: { ...pick.state.lit }, grips: +grips.hold.held.toFixed(2),
        len: S.len === undefined ? null : S.len, capS: S.capS, pool: S.pool ? S.pool.length : 0, poolError: S.poolError ? 'yes' : null,
        waitStart: S.waitStart, endedBy: S.endedBy, slot: !!slot, stretch: S.span && S.span.stretch ? { ...S.span.stretch } : null,
        video: v ? { t: +(v.currentTime || 0).toFixed(3), readyState: v.readyState, paused: v.paused, w: v.videoWidth, h: v.videoHeight, duration: v.duration } : null,
        clock: S.clock ? S.clock.stats() : null, m: { ...S.m }, history: S.history.slice(),
        // pass 15 (lane SCORE): the last run's result (null when it recorded nothing), the totals on the device, the picker's lit quads
        result: S.result ? { ...S.result, newBest: { ...S.result.newBest }, stars: { ...S.result.stars } } : null, records: records.totals(), tally: tally.read(), pickHot: pickHot.stats(),
        panels: Object.fromEntries(all.map((p) => [p.name, +shown.get(p).a.toFixed(2)])),
        // lane PICKER: the house picker's page, how many pages and levels, stick turns, posters on the page shown
        paging: house ? { page: S.page, pages: pageCount(S.all.length), levels: S.all.length, sticks: S.sticks || 0, shown: S.cards.length,
          posters: pick.state.posters.filter(Boolean).length, kept: posters.size } : null,
        // pass 30 (lane LIVE): the sent videos, the first card's id, the picked video's level wait (m.level, m.levelMs)
        sent: S.sent.map((x) => ({ id: String(x.id), state: x.state || null })), first: S.all.length ? String(S.all[0].id) : null, levelId: S.levelId,
      };
    },
    /** Lane PICKER, probes: turn the house picker's page by step (an arrow's press, as the trigger would); the page now. */
    turn(step) { const a = pick.arrows[step < 0 ? 0 : 1]; if (a && a.b.visible && a.b.interactive) a.b.press(-1); return S.page; },
    /** Probes: the clock's drift samples [[currentTime, ms off]], one a second. */
    drift() { return S.clock ? S.clock.samples() : []; },
    /** Pass 19 (lane COMET): this lane's panels, so the house can tell which button a ray pressed. */
    panels: () => all.slice(),
    /** Probes: press a card, a length, roll again, again, another, as the trigger would. */
    pick(i) { const c = pick.cells[i]; if (c && c.b.visible && c.b.interactive) c.b.press(-1); return !!c; },
    setLen(len) { const k = [300, 600, 1200, null].indexOf(len); const p = pick.pills[k]; if (p && p.visible) p.press(-1); return S.len; },
    roll() { pick.roll.press(-1); return S.cards.map((c) => c.id); },
    /** Probes: press a mode pill ('play' | 'watch' | 'deeper', round 11), as the trigger would; the mode in force. */
    setMode(m) { const k = MODE_PILLS.indexOf(m); const p = pick.modePills[k]; if (p && p.visible) p.press(-1); return S.mode; },
    /** Probes: press a difficulty pill ('easy' | 'medium' | 'hard', round 10), as the trigger would; the pick in force. */
    setDiff(d) { const k = DIFF_PILLS.indexOf(d); const p = pick.diffPills[k]; if (p && p.visible) p.press(-1); return S.diff; },
    /** Probes: hold both grips (on) or let go, as the session's 'button' events would. */
    grips(on) { grips.left = !!on; grips.right = !!on; },
    again() { if (cut.phase === 'done') endCard().again.press(-1); },
    another() { if (cut.phase === 'done') endCard().other.press(-1); },
    press() { if (S.waitStart) load.start.press(-1); },
    /** Probes: seek the playing track to t seconds of the run (of a stretch, from its start); resolves { ms to 'seeked', ms
     *  to the next presented frame }. */
    seek(t) {
      const v = S.video;
      if (!v) return Promise.resolve(null);
      const t0 = performance.now();
      return new Promise((resolve) => {
        const out = {};
        v.addEventListener('seeked', () => {
          out.seekedMs = Math.round(performance.now() - t0);
          if (typeof v.requestVideoFrameCallback === 'function') v.requestVideoFrameCallback(() => { out.frameMs = Math.round(performance.now() - t0); out.at = +v.currentTime.toFixed(2); resolve(out); });
          else resolve(out);
        }, { once: true });
        v.currentTime = (S.span ? S.span.startS : 0) + Math.max(0, Number(t) || 0);
        setTimeout(() => resolve({ ...out, timeout: true }), 15000);
      });
    },
    /** Probes: where a button sits on the flat page, in CSS pixels of the canvas: what = 'card' (i 0..2), 'len'
     *  (i 0..3), 'roll', 'again', 'another', 'start'. Numbers only, null when it is not shown. */
    where(what, i = 0) {
      const v = worldOf(what, i);
      if (!v) return null;
      const cam = boot.activeCamera();
      cam.updateMatrixWorld(true);
      v.project(cam);
      const r = renderer.domElement.getBoundingClientRect();
      return { x: Math.round(r.left + (v.x + 1) / 2 * r.width), y: Math.round(r.top + (1 - v.y) / 2 * r.height) };
    },
    /** Probes: the same button's centre in world metres { x, y, z }, for aiming a controller ray at it. */
    world(what, i = 0) { const v = worldOf(what, i); return v ? { x: v.x, y: v.y, z: v.z } : null; },
    /** Probes: end the run now, as the cap would. */
    finish() { finish('probe'); },
  };

  // doors fold-in: the house keeps this lane alive between visits (sleep and wake, never a second mount). Asleep: the
  // run is torn down (its video lets its decoder go), no panel is shown and the picker is what waits. Awake: the picker
  // of the door in force (house.kind, read again), its pill from the house's last choice, fresh cards.
  if (house) {
    api.sleep = () => {
      teardown();
      show(null);
      for (const p of all) { const st = shown.get(p); st.a = 0; p.setOpacity(0); }
      cut.setPhase('pick');
    };
    api.wake = () => {
      S.mode = house.kind === 'play' ? 'play' : modeInForce(houseMode(house.session), showCount(S.tracks));
      S.diff = readDiff(house.difficulty) || S.diff;
      teardown();
      cut.setPhase('pick');
      showPick(true);
    };
    // lane LISTEN: the CCP app's pick, a catalogue video by id, started as its card would be (every level, not only the
    // three cards shown; the pool when no level exists). False when this headset has no such video.
    // round 14 (lane POOL-A): whether a level has a Deeper show (true / false), null when this headset has no level for it
    api.showOf = (id) => {
      const t = S.tracks.find((x) => x && String(x.id) === String(id == null ? '' : id));
      return t ? hasShow(t) : null;
    };
    api.playId = (id) => {
      const want = String(id == null ? '' : id);
      const list = S.tracks.length ? trackCards(S.tracks, S.pool || [], [], Math.random, Infinity) : (S.pool || []);
      const v = list.find((c) => c && String(c.id) === want) || S.all.find((c) => c && String(c.id) === want);   // pass 30: a sent video too
      if (!want || !v) return false;
      pickVideo(v, 'remote');
      return true;
    };
  }

  return {
    api,
    frame,
    dispose() {
      for (const off of offs) { try { off(); } catch (e) { /* ignore */ } }
      tally.dispose();
      if (posterTimer) { clearTimeout(posterTimer); posterTimer = null; }
      if (sentTimer) { clearInterval(sentTimer); sentTimer = null; }
      posters.clear();
      teardown();
      flat.dispose();
      for (const p of all) p.dispose();
      if (debug) { debug.quad.geometry.dispose(); debug.mat.dispose(); }
      if (root.parent) root.parent.remove(root);
      if (slot) slot.free();
    },
  };
}
