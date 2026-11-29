/* ui/live-budget.js - the live budget on a phone (2026-11-29, handoff-1129/tc-phone-ux direction A, step 1). The numbers
 * live in ui/perf.js BUDGET; a desktop and every iPad have them all at 0 and never start this.
 *
 * His iPhone held 11 canvases painting, 57 running animations and 3 videos at once in the late game and fell from 48 to
 * under 8 fps over ten minutes. Seats are handed out the way ui/phone-caps.js seatPool hands out picture frames: a
 * surface without a seat holds its place and costs nothing until it gets one.
 *   - Canvases: a seat paints, a canvas without one is hidden (data-seat-off, visibility only, so its size and layout
 *     stay put) and its painter skips the draw when it asks seatOff(). A toy folded into its tab is not on screen at all.
 *   - Endless loops (CSS or WAAPI): a loop without a seat is paused where it is; finite animations are never touched,
 *     so nothing that waits on `finished` is ever held.
 *   - Videos: a video without a seat pauses on its frame; one that tries to play again is paused again at once.
 * Who gets a seat, in order: the frame (button, counter, controls, tabs, cards, endings: never held), then the object
 * open in the phone sheet, then what the player can touch on the page (EMI, her quiz, ads), then ONE ambient effect at a
 * time, which takes turns with the others every `turnS` seconds. While a sheet is open the page behind it waits.
 * Nothing here touches the sim: everything owned keeps paying while it waits, as the phone caps already do.
 * Pure rules first, so tests need no page. */

export const SEAT_OFF = 'data-seat-off';
/** A painter asks this before it draws: true = no seat, skip the draw. Cheap (one attribute). */
export const seatOff = (el) => !!el?.hasAttribute?.(SEAT_OFF);
/** A surface that costs nothing at rest never takes a seat and is never held (fix round three, 2026-11-29): a canvas
 *  that paints only when its text changes (EMI's face), or an element whose one loop is a slight transform pulse (the
 *  cockpit's red badge). It carries this attribute on itself; nothing inside it is exempt by that. */
export const SEAT_FREE = 'data-seat-free';
export const seatFree = (el) => !!el?.hasAttribute?.(SEAT_FREE);

/** Classes, best first. frame and sheet are never held. */
export const CLASS = Object.freeze({ frame: 0, sheet: 1, touch: 2, ambient: 3 });

/** Which class a surface is in, from where it sits. `at` = { frame, sheet, touch } booleans read from the page. */
export const classOf = (at) => (at.frame ? CLASS.frame : at.sheet ? CLASS.sheet : at.touch ? CLASS.touch : CLASS.ambient);

/** The ambient owner whose turn it is: owners in a stable order, one turn of `turnMs` each. */
export function turnOf(owners, now, turnMs) {
  const list = [...new Set(owners)].sort();
  if (!list.length) return null;
  if (!(turnMs > 0)) return list[0];
  return list[Math.floor(now / turnMs) % list.length];
}

/** Hands out `cap` seats to items { cls, owner, ... }: frame and sheet always sit (they count), then touch, then the
 *  ambient owner whose turn it is (`turn`), while seats remain. cap 0 = no limit. sheetOpen: the page behind a sheet
 *  gets no seat at all (touch and ambient wait). Returns a Set of the seated items. */
export function planSeats(items, { cap = 0, turn = null, sheetOpen = false } = {}) {
  const seated = new Set();
  if (!(cap > 0)) { for (const it of items) seated.add(it); return seated; }
  let used = 0;
  for (const it of items) if (it.cls <= CLASS.sheet) { seated.add(it); used++; }
  if (sheetOpen) return seated;
  for (const it of items) if (it.cls === CLASS.touch && used < cap) { seated.add(it); used++; }
  for (const it of items) if (it.cls === CLASS.ambient && it.owner === turn && used < cap) { seated.add(it); used++; }
  return seated;
}

/** An animation the budget may hold: it loops for ever (same rule as ui/loop-sweep.js sweepable). */
export const holdable = (a) => !!a && a.effect?.getTiming?.().iterations === Infinity;

const FRAME_SEL = '#stage,#game-controls,#phone-tabs,#phone-sheet,#cards,.backdrop,#l-toast,#l-ending,#pause,#llama-pen,#home-tip,.endfade';
/* A canvas on the stage (the score flame) is an ambient effect like any other: only cards, endings and the pause card
 * keep theirs whatever happens. */
const FRAME_CANVAS_SEL = '#phone-sheet,#cards,.backdrop,#l-ending,#pause,.endfade';
const TOUCH_SEL = '#l-over,#l-banner,[data-pile-on]';

/** Starts the seat sweep. budget = ui/perf.js BUDGET; sheet() answers the dock root open in the phone sheet (or null)
 *  and whether a sheet is open at all. held(): the game holds itself (pause), nothing is woken then. */
export function startLiveBudget({ doc, win = doc.defaultView, budget, sheet = () => ({ open: false, root: null }), held = () => false, now = () => win.performance.now() }) {
  if (!budget || !(budget.seatMs > 0)) return null;
  const mineLoops = new Set(), mineVideos = new WeakSet(), watched = new WeakSet();
  const turnMs = (budget.turnS || 0) * 1000;
  const ownerOf = (el) => el.closest?.('[data-fz-owner]')?.dataset?.fzOwner || el.id || 'page';
  const where = (el, sh, frameSel = FRAME_SEL) => {
    if (!el?.closest) return { frame: true };
    if (sh.root && sh.root.contains(el)) return { sheet: true };
    /* the open toy's own elements outside its casing (a flash canvas in #l-fx) are the toy too: never held */
    if (sh.owner && el.closest('[data-fz-owner]')?.dataset?.fzOwner === sh.owner) return { sheet: true };
    if (el.closest(frameSel)) return { frame: true };
    if (el.closest('.dk')) return { touch: true };   // a dock object on the page (the picture strip, an anchored quiz)
    if (el.closest(TOUCH_SEL)) return { touch: true };
    return {};
  };
  const shown = (el) => { const r = el.getBoundingClientRect(); return r.width > 0 && r.height > 0; };
  const stats = { canvases: 0, loops: 0, videos: 0, turn: null, held: { canvases: 0, loops: 0, videos: 0 } };
  const holdVideo = (v) => {
    if (watched.has(v)) return;
    watched.add(v);
    v.addEventListener('play', () => { if (v.hasAttribute(SEAT_OFF)) { try { v.pause(); } catch { /* gone */ } } });
  };

  function sweep() {
    if (doc.hidden) return;
    const sh = sheet() || { open: false, root: null };
    const t = now();
    /* canvases: every connected canvas with a size or one we hid */
    for (const c of doc.querySelectorAll(`canvas[${SEAT_FREE}][${SEAT_OFF}]`)) c.removeAttribute(SEAT_OFF);
    const cvs = [...doc.querySelectorAll('canvas')].filter((c) => c.isConnected && !seatFree(c) && (c.hasAttribute(SEAT_OFF) || shown(c)));
    const cItems = cvs.map((el) => ({ el, cls: classOf(where(el, sh, FRAME_CANVAS_SEL)), owner: ownerOf(el) }));
    const turn = turnOf(cItems.filter((i) => i.cls === CLASS.ambient).map((i) => i.owner), t, turnMs);
    stats.turn = turn;
    const cSeat = planSeats(cItems, { cap: budget.canvases, turn, sheetOpen: sh.open });
    let n = 0;
    for (const it of cItems) {
      const on = cSeat.has(it);
      if (on) { if (it.el.hasAttribute(SEAT_OFF)) it.el.removeAttribute(SEAT_OFF); n++; }
      else if (!it.el.hasAttribute(SEAT_OFF)) it.el.setAttribute(SEAT_OFF, '');
    }
    stats.canvases = n; stats.held.canvases = cItems.length - n;
    /* videos */
    const vids = [...doc.querySelectorAll('video')].filter((v) => v.isConnected);
    const vItems = vids.map((el) => ({ el, cls: classOf(where(el, sh)), owner: ownerOf(el) }))
      .filter((it) => !it.el.paused || mineVideos.has(it.el));
    const vSeat = planSeats(vItems, { cap: budget.videos, turn, sheetOpen: sh.open });
    let nv = 0;
    for (const it of vItems) {
      holdVideo(it.el);
      if (vSeat.has(it)) {
        if (it.el.hasAttribute(SEAT_OFF)) { it.el.removeAttribute(SEAT_OFF); if (mineVideos.has(it.el) && !held()) it.el.play?.()?.catch?.(() => {}); }
        mineVideos.delete(it.el); nv++;
      } else if (!it.el.paused || !it.el.hasAttribute(SEAT_OFF)) {
        it.el.setAttribute(SEAT_OFF, ''); mineVideos.add(it.el); try { it.el.pause(); } catch { /* gone */ }
      }
    }
    stats.videos = nv; stats.held.videos = vItems.length - nv;
    /* endless loops: the ones running plus the ones this budget holds */
    let anims = [];
    try { anims = doc.getAnimations(); } catch { anims = []; }
    for (const a of [...mineLoops]) if (a.playState !== 'paused' || !a.effect?.target?.isConnected) mineLoops.delete(a);
    const loops = anims.filter((a) => holdable(a) && (a.playState === 'running' || mineLoops.has(a)) && a.effect?.target && !seatFree(a.effect.target));
    const lItems = loops.map((a) => ({ a, cls: classOf(where(a.effect.target, sh)), owner: ownerOf(a.effect.target) }));
    // touch and turn loops fill what the frame and the sheet leave, never past the cap
    const lSeat = planSeats(lItems, { cap: budget.anims, turn, sheetOpen: sh.open });
    let nl = 0;
    for (const it of lItems) {
      if (lSeat.has(it)) {
        if (mineLoops.has(it.a)) { mineLoops.delete(it.a); if (!held()) it.a.play(); }
        nl++;
      } else if (it.a.playState === 'running') { it.a.pause(); mineLoops.add(it.a); }
    }
    stats.loops = nl; stats.held.loops = lItems.length - nl;
  }
  const id = win.setInterval(sweep, budget.seatMs);
  sweep();
  return {
    sweep, stats,
    stop() {
      win.clearInterval(id);
      for (const a of mineLoops) if (a.playState === 'paused') a.play();
      mineLoops.clear();
      for (const c of doc.querySelectorAll(`[${SEAT_OFF}]`)) c.removeAttribute(SEAT_OFF);
    },
  };
}

/** A canvas without a seat keeps its box (nothing shifts when a seat moves); a held video keeps showing its frame. */
export const LIVE_BUDGET_CSS = `canvas[${SEAT_OFF}] { visibility: hidden !important; }`;
