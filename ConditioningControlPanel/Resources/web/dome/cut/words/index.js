/* ============================================================================
 * dome/cut/words/index.js - the words lane of the cut game (lane WORDS, round
 * 2; lane WORDSHOT, round 4: the 3D words are shooting targets): the words a
 * video says, or trigger words placed on its kicks, planned, printed on the
 * video, lifted off a little before a kick, drifting out toward the player,
 * and broken when the play lane says a shot hit one.
 *
 *   mount({ THREE, renderer, scene, world, field, xr, dome, media, cut, boot, shell, params })
 *     -> { api, frame(dt), dispose() }
 *
 * On 'track' it loads levels/<id>.words.json (`cut-words/1`, the heard words
 * with their times) when there is one. Whenever the words, the grid, the
 * level, the bubble plan or the preset's words change it makes the word plan
 * (plan.js) and hands it to cut.setWords. While the phase is 'play' it walks
 * the plan on cut.time() (cursor.js): 'wordshow' when a word appears flat on
 * the video, 'wordfly' when it lifts off, 'wordpass' when nobody shot it and
 * it begins to melt.
 *
 * Round 4. The play lane resolves every shot; this lane only publishes its
 * targets and breaks what was hit:
 *   - every frame it writes cut.live.words (id, pos, right, up, hw, hh): every
 *     word on screen, from the frame it is printed on the video to the last
 *     frame of its melt, wherever it is (THE RULE ABOVE ALL RULES); a rider
 *     word is listed while it is printed on the video, and is part of its card
 *     once the card carries it;
 *   - on 'wordcut' (the play lane's: a shot hit a word) the word leaves the
 *     list at once and the drawing (draw.js) shatters it from the hit point;
 *     the word need not be in the list this frame (a shot judged on the list
 *     the player saw last frame still breaks it);
 *   - a word riding a card breaks with the card (the play lane's 'cut' carries
 *     the word).
 * Round 9 (lane STAGE, theater mode): no theater mode places the shooter's words; in 'deeper' the
 * performance's long texts, labels and says are printed flat on the video for their span (print.js), stacked,
 * never flying and never targets.
 * Round 5 (lane TAKE): while cut.recording is true (the owner records a take)
 * it plans and deals nothing; on a hand-made level (cut.level.hand) it places
 * exactly that level's words (plan.js planHandWords) and no others.
 * It never emits 'wordcut' and tests no blade. `?wordshot=dev|ghost` mounts a
 * stand-in for the play lane's shot (devshot.js), for this lane's own probes
 * only; it is off on the real page.
 * ==========================================================================*/

import { planWords, planHandWords, cleanPool, wordStats, pointAt, mergeTitleWords } from './plan.js';
import { titleWords, titleOf } from './title.js';   // pass 30 (FRAMES): words from the video's title
import { createWordCursor, wordPose, makePose, screenSpot, putLive, meltAt, goneAt, PATH } from './cursor.js';
import { CCP_DEFAULT_POOL } from '../../air/words.js';
import { heartDropDeg, heartFaceDeg } from '../haze/bus.js';
import { pictureK, towardMiddle } from '../play/birth.js';   // round 10 (lane BIRTH): a word's first print follows the picture's size (pure)
import { printsHere, freeRow, rowSpot, printOpacity, printPose, PRINT } from './print.js';   // round 9 (STAGE): the performance's prints

const RIDE_FACE = 0.006;     // a carried word floats this far in front of its card's face
const RIDE_LOST_S = 6;       // a rider whose card never came is let go this long after its card was due
/** Round 8 (lane OVER): when a word breaks by itself under overdub, the kick it is fully formed on (its popAt). */
export const selfBreakAt = (w) => w.flyAt + PATH.liftS;

export async function mount({ THREE, field, dome, cut, boot, renderer, params }) {
  if (!cut) throw new Error('cut words: mount needs cut');

  const st = { file: 'none', heard: 0, sure: 0, poolFrom: 'ccp-default', planned: 0, shown: 0, flown: 0, shot: 0, shotOnVideo: 0, shotFar: 0,
    passed: 0, riderCuts: 0, replans: 0, seeks: 0, draw: 'none', live: 0, liveMax: 0, firstFrames: 0, mode: 'plan', overdub: false, selfBroken: 0,
    printed: 0, printSkipped: 0, titleWords: 0, titlePlaced: 0 };
  const offs = [];
  let heard = [];
  let pool = CCP_DEFAULT_POOL.slice();
  let words = null;
  let recs = [];
  const recById = new Map();
  let dirty = true;
  let disposed = false;
  let trackNo = 0;
  let titleNow = [];   // pass 30 (FRAMES): the title words of the last plan
  const cursor = createWordCursor();
  const live = cut.live && cut.live.words ? cut.live.words : null;
  // pass 20 (lane STILL, contract ROUND 12): the words fly on the field's clock (equal to cut.time() but in a Stillness
  // and its catch-up); a word the play lane marked in a hold is held, never melting nor leaving, until its pop
  const fieldNow = () => (typeof cut.fieldTime === 'function' ? cut.fieldTime() : cut.time());
  const isMarked = (w) => !!(typeof cut.marked === 'function' && cut.marked('word', String(w.id)));
  /** The time a word is posed at: t, or held at `limit` (or where it was marked, if later) while it is marked. */
  function heldT(r, t, limit) {
    if (!isMarked(r.w)) { r.holdT = null; return t; }
    if (r.holdT == null) r.holdT = t < limit ? limit : t;
    return Math.min(t, r.holdT);
  }

  function readPool(preset) {
    const list = cleanPool(preset && Array.isArray(preset.words) ? preset.words : []);
    if (list.length) { pool = list; st.poolFrom = 'preset:' + (preset.id || '?'); } else { pool = CCP_DEFAULT_POOL.slice(); st.poolFrom = 'ccp-default'; }
  }
  readPool(dome && dome.preset);
  if (dome && typeof dome.on === 'function') {
    try { offs.push(dome.on('preset', (raw) => { readPool(raw || dome.preset); dirty = true; })); } catch (e) { /* no preset events */ }
  }

  async function onTrack(t) {
    const mine = ++trackNo;
    heard = []; st.file = 'none'; st.heard = 0; st.sure = 0; dirty = true;
    if (!t || !t.id) return;
    try {
      const url = new URL('../levels/' + encodeURIComponent(String(t.id)) + '.words.json', import.meta.url);
      const r = await fetch(url, { cache: 'no-store' });
      if (mine !== trackNo) return;
      if (!r.ok) { st.file = r.status === 404 ? 'none' : 'http ' + r.status; return; }
      const j = await r.json();
      if (mine !== trackNo) return;
      if (!j || j.format !== 'cut-words/1' || !Array.isArray(j.heard)) { st.file = 'bad format'; return; }
      heard = j.heard; st.file = 'loaded'; st.heard = heard.length; st.sure = heard.filter((h) => h && h.sure).length;
      dirty = true;
    } catch (e) {
      if (mine === trackNo) st.file = 'error';
    }
  }
  offs.push(cut.on('track', (t) => { onTrack(t); }));
  for (const ev of ['grid', 'plan', 'level']) offs.push(cut.on(ev, () => { dirty = true; }));
  if (cut.track) onTrack(cut.track);

  // a shot hit a word (the play lane resolved it on cut.live.words): it leaves the list now, the drawing shatters it
  offs.push(cut.on('wordcut', (ev) => {
    const r = ev && recById.get(String(ev.id));
    if (!r || r.state !== 'live') return;
    r.state = 'cut'; r.cutT = fieldNow(); st.shot++;
    if (r.pose.phase === 'show') st.shotOnVideo++;
    if (r.pose.pos && Math.hypot(r.pose.pos.x, r.pose.pos.y, r.pose.pos.z) > 2) st.shotFar++;
    unlist(r);
  }));

  // a carried word is cut with its card: the play lane's 'cut' names the word it carried
  offs.push(cut.on('cut', (ev) => {
    if (!ev || !ev.word) return;
    const t = fieldNow();
    for (const r of recs) {
      if (r.state !== 'live' || !r.w.card || r.w.text !== ev.word || t < r.w.flyAt - 0.2) continue;
      r.state = 'cut'; r.cutT = t; st.riderCuts++;
      break;
    }
  }));

  let draw = null;
  if (THREE && field && typeof document !== 'undefined') {
    try {
      const m = await import('./draw.js');
      draw = m.createWordDraw({ THREE, parent: field, slots: 4, cut, dome });
      st.draw = '3d';
    } catch (e) {
      st.draw = 'failed'; st.drawWhy = String(e && e.message || e);
      console.error('[cut words] the drawing failed to mount', e);
    }
  }

  // the play lane's shot, stood in for this lane's own probes only (off unless the address asks)
  let dev = null;
  const devMode = params && typeof params.get === 'function' ? params.get('wordshot') : null;
  if (devMode === 'dev' || devMode === 'ghost') {
    try {
      const m = await import('./devshot.js');
      dev = m.createDevShot({ THREE, cut, field, boot, renderer, mode: devMode });
    } catch (e) { console.error('[cut words] the dev shot failed', e); }
  }

  function runLength() {
    const tr = cut.track;
    if (!tr) return null;
    const d = Number.isFinite(tr.duration) ? tr.duration : null;
    const c = Number.isFinite(tr.capS) ? tr.capS : null;
    return d != null && c != null ? Math.min(d, c) : (d ?? c);
  }

  function replan() {
    dirty = false;
    // round 5 (lane TAKE): while the owner records a take nothing is dealt; a hand-made level places exactly its
    // own words (the take's word presses) and no others
    let list;
    titleNow = [];
    // round 8 (lane OVER): recording OVER a level (cut.overdub) places its words as in play; they break by themselves
    if (cut.recording && !cut.overdub) { list = []; st.mode = 'recording'; }
    // round 9 (STAGE): the shooter's own words are placed in no theater mode (the performance prints its own, below)
    else if (cut.theater && !cut.recording) { list = []; st.mode = 'theater'; }
    else if (cut.level && cut.level.hand) {
      list = planHandWords({ words: cut.level.handWords, grid: cut.grid, plan: cut.plan, duration: runLength() });
      st.mode = 'hand';
      // pass 30 (FRAMES): a catalogue track level (never his own take) also flies the title's words where its own leave room
      const fromTrack = !!(cut.level.handInfo && cut.level.handInfo.from === 'track');
      const tw = fromTrack ? titleWords(titleOf(cut.track, cut.level), new Set(list.map((w) => w.text))) : [];
      st.titleWords = tw.length; titleNow = tw;
      if (tw.length) {
        const extra = planWords({ heard: [], pool: [], extra: tw, grid: cut.grid, level: cut.level, plan: cut.plan, duration: runLength(), seed: cut.track ? cut.track.id : 0 });
        list = mergeTitleWords(list, extra, cut.grid);
      }
    } else {
      // pass 30 (FRAMES): the title's words join the pool behind the trigger words
      const tw = titleWords(titleOf(cut.track, cut.level), new Set(cleanPool(pool)));
      st.titleWords = tw.length; titleNow = tw;
      list = planWords({ heard, pool, extra: tw, grid: cut.grid, level: cut.level, plan: cut.plan, duration: runLength(), seed: cut.track ? cut.track.id : 0 });
      st.mode = 'plan';
    }
    st.titlePlaced = list.filter((w) => titleNow.includes(w.text)).length;
    st.overdub = !!(cut.overdub && cut.recording);
    st.replans++;
    st.planned = list.length;
    const t = fieldNow();
    cut.setWords(list);
    words = cut.words;
    const midRun = cut.phase === 'play';
    recById.clear();
    recs = (words || []).map((w) => {
      const spot = screenSpot(w);
      const r = { w, spot, az0: spot.az, el0: spot.el, pose: makePose(), state: midRun && w.showAt < t - 0.05 ? 'gone' : 'live', cutT: 0, passed: false, seen: false, listed: false };
      recById.set(String(w.id), r);
      return r;
    });
    cursor.reset(t);
  }

  function reseek(t) {
    st.seeks++;
    for (const r of recs) { r.state = r.w.showAt >= t ? 'live' : 'gone'; r.passed = false; r.seen = false; r.listed = false; }
  }

  const P = () => ({ x: 0, y: 0, z: 0 });
  const ridePose = makePose();
  // round 6 (lane TUNE): a portrait video hangs lower (haze/bus.js); a word printed on it, and so where it lifts off,
  // comes down as much (the spot's own seeded place is kept in el0)
  let dropNow = 0;
  // round 10 (lane BIRTH): the video a tenth smaller (lane LEVELS), the spot is drawn in toward the picture's middle by
  // the picture's own size (play/birth.js pictureK), so a word still prints on it; on a picture as big as before, as before
  let faceNow = null;
  const kNow = { az: 1, el: 1 };
  function spotOf(r) { r.spot.el = r.el0 - dropNow; return r.spot; }
  function spotOn(r) {
    const s = spotOf(r);
    s.az = r.az0;
    if (faceNow) towardMiddle(r.az0, s.el, faceNow.el, kNow, s);
    return s;
  }

  function onShow(w) { st.shown++; cut.emit('wordshow', { id: w.id, text: w.text }); }
  function onFly(w) {
    st.flown++;
    let point;
    if (w.card && cut.plan) {
      const b = cut.plan[parseInt(String(w.card).split('.')[0], 10)];
      point = b ? pointAt(b.az, b.el, 3.7) : P();
    } else {
      const r = recById.get(String(w.id));
      point = r ? { ...wordPose(w, w.flyAt, spotOn(r), makePose()).pos } : P();
    }
    cut.emit('wordfly', { id: w.id, text: w.text, point });
  }

  function cardFor(text) {
    const L = cut.live && cut.live.cards;
    if (!L) return null;
    for (let i = 0; i < L.n; i++) if (L.list[i] && L.list[i].word === text) return L.list[i];
    return null;
  }

  // ---- the live list: rebuilt in place every frame ----------------------------------------------------------------
  let nLive = 0;
  // round 8 (lane OVER): under overdub nobody shoots, so no word is listed as a target (the play lane resolves no shot)
  const overdub = () => !!(cut.overdub && cut.recording);
  function list(r) {
    if (!live || overdub()) return;
    if (!r.listed) st.firstFrames++;
    r.listed = true;
    nLive = putLive(live, nLive, String(r.w.id), r.pose);
  }
  function unlist(r) {
    if (!live) return;
    r.listed = false;
    const id = String(r.w.id);
    // the entry stays where it is (the play lane may be walking the list as it emits) but can no longer be hit;
    // the next frame's list leaves it out
    for (let i = 0; i < live.n; i++) {
      if (live.list[i].id !== id) continue;
      live.list[i].hw = 0; live.list[i].hh = 0;
      return;
    }
  }

  function soloFrame(r, t0) {
    const w = r.w;
    if (r.state === 'cut') { if (t0 - r.cutT >= PATH.cutFadeS || t0 < r.cutT) r.state = 'gone'; return; }
    const t = heldT(r, t0, meltAt(w) - 1e-3);   // pass 20 (STILL): a marked word waits where it hangs for its pop
    const pose = wordPose(w, t, spotOn(r), r.pose);
    if (pose.phase === 'gone') { r.state = 'gone'; return; }
    if (pose.phase === 'hidden') return;
    // round 8 (lane OVER): recording over the level, a word breaks by itself at its own time (the kick it is fully
    // formed on, flyAt + PATH.liftS, the moment it should be shot), unshot and unscored: no 'wordcut', no 'wordpass'
    if (overdub() && t >= selfBreakAt(w)) {
      if (draw) { draw.put(w.id, w.text, w.strong, pose, pose.opacity, 1, pose.phase === 'show'); draw.breakKey(w.id, pose.pos); }
      r.state = 'cut'; r.cutT = t; st.selfBroken++;
      return;
    }
    if (!r.passed && t >= meltAt(w)) {
      r.passed = true; st.passed++;
      cut.emit('wordpass', { id: w.id, text: w.text, point: { ...pose.pos } });
    }
    list(r);
    if (draw) draw.put(w.id, w.text, w.strong, pose, pose.opacity, 1, pose.phase === 'show');
  }

  function riderFrame(r, t0) {
    const w = r.w;
    if (r.state === 'cut') { r.state = 'gone'; return; }   // shot on the video, or its card's own shot carries it away
    const t = t0 < w.flyAt ? heldT(r, t0, w.flyAt - 1e-3) : t0;   // pass 20 (STILL): marked on the video, it stays printed there
    if (t < w.flyAt) {
      const pose = wordPose(w, t, spotOn(r), r.pose);
      if (pose.phase === 'show') {
        list(r);   // printed on the video it is a target like any word
        if (draw) draw.put(w.id, w.text, w.strong, pose, pose.opacity, 1, true);
      }
      return;
    }
    const c = cardFor(w.text);
    if (c) {
      r.seen = true;
      const nx = c.right.y * c.up.z - c.right.z * c.up.y, ny = c.right.z * c.up.x - c.right.x * c.up.z, nz = c.right.x * c.up.y - c.right.y * c.up.x;
      const nl = Math.hypot(nx, ny, nz) || 1;
      const p = ridePose;
      p.pos.x = c.pos.x + (nx / nl) * RIDE_FACE; p.pos.y = c.pos.y + (ny / nl) * RIDE_FACE; p.pos.z = c.pos.z + (nz / nl) * RIDE_FACE;
      p.right.x = c.right.x; p.right.y = c.right.y; p.right.z = c.right.z;
      p.up.x = c.up.x; p.up.y = c.up.y; p.up.z = c.up.z;
      p.normal.x = nx / nl; p.normal.y = ny / nl; p.normal.z = nz / nl;
      const fitH = (2 * c.hw * 0.86) / (0.62 * Math.max(1, w.text.length) + 0.2);
      p.h = Math.max(0.008, Math.min(c.hh * 0.42, fitH));
      if (draw) draw.put(w.id, w.text, w.strong, p, 1, 1, false);
    }
    // its card left without a shot (it dissolved at the edge), or never came: it passed (under overdub its card broke
    // by itself, and the word goes with it quietly)
    if ((r.seen && !c) || t > w.cutAt + RIDE_LOST_S) {
      if (!r.passed && !overdub()) { r.passed = true; st.passed++; cut.emit('wordpass', { id: w.id, text: w.text, point: c ? { ...c.pos } : P() }); }
      r.state = 'gone';
    }
  }

  // ---- round 9 (lane STAGE): the performance's printed words ('deeper': long texts, labels, says) ---------------------
  // Printed flat on the video for their span, never flying, never a target; stacked one row each, never overlapping.
  const prints = [];   // { id, text, at, end, row, pose }
  const rowsUsed = new Array(PRINT.rows).fill(false);
  function printStart(c) {
    if (!printsHere(c)) return;
    // round 9b: a span rejoined (its 'cue' again, t in the past) takes back its own print if it is still going, never a second
    const had = prints.find((p) => p.cueId === c.id);
    if (had) { had.end = c.end; return; }
    const row = freeRow(rowsUsed);
    if (row < 0) { st.printSkipped++; return; }
    rowsUsed[row] = true;
    // it rises in from now even when its span began earlier (a rejoin), for what is left of the span
    const now = cut.time();
    prints.push({ id: 'show:' + c.id, cueId: c.id, text: String(c.text).slice(0, 80), at: Math.max(c.t, Math.min(now, c.end)), end: c.end, row, pose: makePose() });
    st.printed++;
  }
  function printEnd(c, t) {
    for (const p of prints) if (p.cueId === c.id) p.end = Math.min(p.end, t);
  }
  function printsClear() { prints.length = 0; rowsUsed.fill(false); }
  const performing = () => cut.mode === 'deeper' && !cut.recording && cut.phase === 'play';
  offs.push(cut.on('cue', (c) => { if (c && performing()) printStart({ ...c, at: c.t }); }));
  offs.push(cut.on('cueend', (c) => { if (c) printEnd(c, cut.time()); }));
  offs.push(cut.on('mode', () => { printsClear(); dirty = true; }));
  // round 9b: the contract rejoins a span at the start of play just before 'phase' is heard, so only leaving play clears
  offs.push(cut.on('phase', (p) => { if (p !== 'play') printsClear(); }));
  function printFrame(t) {
    const face = heartFaceDeg();
    for (let i = prints.length - 1; i >= 0; i--) {
      const p = prints[i];
      if (t < p.at - 0.5 || t > p.end + PRINT.fadeS) { rowsUsed[p.row] = false; prints.splice(i, 1); continue; }
      const op = printOpacity(t, p.at, p.end);
      printPose(p.text, rowSpot(p.row, face), p.pose);
      p.pose.opacity = op;
      if (draw && op > 0.001) draw.put(p.id, p.text, false, p.pose, op, 1, true);
    }
  }

  function frame() {
    if (disposed) return;
    if (dirty) replan();
    dropNow = heartDropDeg();
    faceNow = heartFaceDeg();
    pictureK(faceNow, kNow);
    const playing = cut.phase === 'play' && words;
    // the stand-in shoots on the list the player saw last frame, as the play lane does (it runs before this lane)
    if (dev && playing) { try { dev.step(cut.time()); } catch (e) { /* a probe aid never stops the lane */ } }
    nLive = 0;
    if (draw) draw.begin();
    if (cut.phase === 'play' && prints.length) printFrame(cut.time());
    if (playing) {
      const t = fieldNow();
      if (cursor.step(words, t, onShow, onFly) === -1) reseek(t);
      for (const r of recs) {
        if (r.state === 'gone' || t < r.w.showAt) { r.listed = false; continue; }
        const before = nLive;
        if (r.w.card) riderFrame(r, t); else soloFrame(r, t);
        if (nLive === before) r.listed = false;
      }
    }
    if (live) {
      for (let i = nLive; i < live.n; i++) live.list[i].id = '';
      live.n = nLive;
      st.live = nLive; if (nLive > st.liveMax) st.liveMax = nLive;
    }
    if (draw) draw.end();
  }

  const api = {
    /** Numbers and states for the probe. */
    state() {
      const t = cut.time();
      return { ...st, pool: pool.length, stats: words ? wordStats(words, cut.grid) : null,
        live: recs.filter((r) => r.state === 'live' && t >= r.w.showAt && t < goneAt(r.w)).map((r) => ({ id: r.w.id, text: r.w.text, phase: r.w.card ? (t < r.w.flyAt ? 'show' : 'ride') : r.pose.phase })),
        prints: prints.map((p) => ({ id: p.cueId, text: p.text, row: p.row, at: p.at, end: p.end, opacity: Math.round(p.pose.opacity * 1000) / 1000, y: p.pose.pos.y, z: p.pose.pos.z, hh: p.pose.hh })),
        listed: live ? live.n : 0, drawn: draw ? draw.stats() : null, dev: dev ? dev.stats() : null };
    },
    /** The plan, for a probe. */
    words: () => words,
  };

  return {
    api, frame,
    dispose() {
      disposed = true;
      for (const off of offs) { try { off(); } catch (e) { /* ignore */ } }
      if (draw) { try { draw.dispose(); } catch (e) { /* ignore */ } }
      if (dev) { try { dev.dispose(); } catch (e) { /* ignore */ } }
      if (live) { live.n = 0; }
    },
  };
}
