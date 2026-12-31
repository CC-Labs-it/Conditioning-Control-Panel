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

/* HELD CANVASES (follow-up of fix round five, 2026-11-29): a prop the cockpit shows whole must never show a blank where
 * its drawing was. A canvas without a seat that belongs to an object in one of these states keeps its last painted frame
 * on screen (data-seat-hold beside data-seat-off) and stops being repainted: its 2D drawing calls turn into no-ops on that
 * one context until a seat comes back, so a painter that never asks seatOff() (the Lo-fi Radio's desk) costs nothing
 * either. Only a canvas whose 2D context this module saw being made is frozen that way; a WebGL canvas or one of unknown
 * kind is hidden as before, since nothing here can stop its painter. Canvases anywhere else keep today's behaviour. */
export const SEAT_HOLD = 'data-seat-hold';
export const WHOLE_STATES = Object.freeze(['prop', 'small', 'open', 'grown', 'big', 'free']);
export const EXPANDED_STATES = Object.freeze(['open', 'grown', 'big']);
/** The cockpit state of the dock object a surface belongs to ('' when it is not in one). */
export const phoneStateOf = (el) => el?.closest?.('.dk[data-phone-state]')?.dataset?.phoneState || '';
/** True: a held canvas there keeps its last frame instead of being hidden. */
export const holdsFrame = (state) => WHOLE_STATES.includes(state);
/** Seat order inside the touch class: the object the player opened or grew first (a wheel mid-spin must not freeze),
 *  then the props standing whole in the cockpit's places, then everything else the player can touch. */
export const touchRank = (state) => (EXPANDED_STATES.includes(state) ? 0 : WHOLE_STATES.includes(state) ? 1 : 2);

/** The drawing calls a held 2D context ignores. Path building and state changes stay (they paint nothing). */
export const FREEZE_CALLS = Object.freeze(['clearRect', 'fillRect', 'strokeRect', 'fillText', 'strokeText', 'drawImage', 'putImageData', 'fill', 'stroke', 'drawFocusIfNeeded', 'reset']);
const noop = () => {};
function shadow(g, on) {
  for (const m of FREEZE_CALLS) {
    if (on) { if (typeof g[m] === 'function' || m in g) g[m] = noop; }
    else if (Object.prototype.hasOwnProperty.call(g, m) && g[m] === noop) delete g[m];
  }
}
/* A RESIZE WIPES THE FRAME (owner on his iPhone, 2026-11-30: "after unlocking the theme (picker trance) the spiral is not
 * visible anymore (i see a deep blue bg)"). Setting a canvas's width or height clears it, and that is not a drawing call, so
 * a frozen context let the clear through and dropped the paint after it. The spiral backdrop rests (one frame in two) and
 * paints its still frame exactly once, right after it changes size at the end of a palette fade: when that paint fell on a
 * frozen frame, the spiral stayed black for good, a dark sheet at 55% over the theme's deep blue page. A frozen canvas
 * that is resized has no last frame left to keep, so the resize thaws its context until the next frame, and the painter's
 * own repaint lands; then the freeze comes back if the budget still wants it. Only the size setters of a canvas this
 * module froze are wrapped, once, on that element. */
const wanted = new WeakSet();          // contexts the budget wants frozen right now
const guarded = new WeakSet();         // canvases whose width and height setters thaw their frozen context
function sizeSetter(el, prop) {
  for (let p = Object.getPrototypeOf(el); p; p = Object.getPrototypeOf(p)) {
    const d = Object.getOwnPropertyDescriptor(p, prop);
    if (d) return d.set && d.get ? d : null;
  }
  return null;
}
function nextFrame(el, fn) {
  const w = el.ownerDocument?.defaultView || globalThis;
  if (typeof w.requestAnimationFrame === 'function') w.requestAnimationFrame(fn); else setTimeout(fn, 16);
}
function guardResize(g) {
  const el = g.canvas;
  if (!el || typeof el !== 'object' || guarded.has(el)) return;
  const ds = ['width', 'height'].map((prop) => [prop, sizeSetter(el, prop)]).filter(([, d]) => d);
  if (!ds.length) return;
  guarded.add(el);
  for (const [prop, d] of ds) {
    Object.defineProperty(el, prop, {
      configurable: true,
      enumerable: d.enumerable,
      get() { return d.get.call(this); },
      set(v) {
        d.set.call(this, v);
        gates.get(g)?.reopen();   // a resting canvas: open until the slow tick decides again (RESTING CANVASES below)
        if (!wanted.has(g)) return;
        shadow(g, false);
        nextFrame(el, () => { if (wanted.has(g)) shadow(g, true); });
      },
    });
  }
}
/** Freezes (on = true) or thaws one 2D context in place: own no-op properties shadow the prototype's methods. A frozen
 *  context's canvas that changes size paints again until the next frame (see A RESIZE WIPES THE FRAME above). */
export function freezeContext(g, on) {
  if (!g) return false;
  shadow(g, on);
  if (on) { wanted.add(g); guardResize(g); } else wanted.delete(g);
  return true;
}

/* RESTING CANVASES (owner call 2026-11-30, handoff-1130/tc-beta-perf): a resting 2D canvas used to be frozen on every
 * other frame by the frame's parity. A painter that draws 30 times a second on a 60 Hz screen draws on the same parity
 * every time, so per run it got every paint through or none at all: the palette fade at a theme pick stood still and
 * jumped to its end colour, and the Spiral Colours drift on a resting spiral could freeze. Now the gate follows the
 * painter: a paint that gets through closes the gate, and it opens again once the painter has lost `every - 1` paints
 * to it (or after `REST_HOLD_MAX` frames per lost paint, so a painter that paints now and then is never made to wait
 * long). Every painter at any rate gets about one paint in `every` through, never none, and a painter at full rate
 * keeps the old saving. The gate turns over at frame edges (the budget's own rAF), so a paint is never cut in half. */
export const REST_HOLD_MAX = 4;
/** One frame edge of a resting canvas's gate. st: { closed, land, drop, held, lost } where land and drop count the
 *  drawing calls that got through or were dropped since the last edge. Returns st, changed in place. */
export function restStep(st, every = 2, holdMax = REST_HOLD_MAX * Math.max(1, every - 1)) {
  if (!(every > 1)) st.closed = false;
  else if (st.closed) {
    st.held++;
    if (st.drop > 0) st.lost++;
    if (st.lost >= every - 1 || st.held >= holdMax) st.closed = false;
  } else if (st.land > 0) { st.closed = true; st.held = 0; st.lost = 0; }
  st.land = st.drop = 0;
  return st;
}
/** A new gate. phase spreads the resting canvases over the frames as before: phase 0 starts open, phase k > 0 starts
 *  closed and opens after every - k lost paints, so painters at full rate land on different frames. */
export const restGate = (phase = 0, every = 2) => {
  const k = every > 1 ? ((phase % every) + every) % every : 0;
  return { closed: k > 0, land: 0, drop: 0, held: 0, lost: k > 0 ? k - 1 : 0 };
};
const gates = new WeakMap();   // context -> { st, own: Map(method -> gate function), reopen() }
/** Puts a resting gate on a 2D context (own properties that count and pass or drop each drawing call); returns its state. */
export function gateContext(g, phase = 0, every = 2) {
  if (!g) return null;
  let r = gates.get(g);
  if (!r) {
    const st = restGate(phase, every), own = new Map();
    for (const m of FREEZE_CALLS) {
      if (!(typeof g[m] === 'function' || m in g)) continue;
      own.set(m, function (...a) {
        if (st.closed) { st.drop++; return undefined; }
        st.land++;
        return Object.getPrototypeOf(this)[m].apply(this, a);
      });
    }
    r = { st, own, reopen() { st.closed = false; } };
    gates.set(g, r);
    guardResize(g);
  }
  for (const [m, fn] of r.own) g[m] = fn;
  return r.st;
}
/** Takes the gate off: the context draws through its prototype again (a hold's own no-ops are left alone). */
export function ungateContext(g) {
  const r = g && gates.get(g);
  if (!r) return;
  gates.delete(g);
  for (const [m, fn] of r.own) if (Object.prototype.hasOwnProperty.call(g, m) && g[m] === fn) delete g[m];
}

/* Which kind of context each canvas made, recorded as it happens, so freezing never makes a context itself (a 2D one
 * made on a canvas meant for WebGL would break it). Installed once when this module loads, before any toy mounts. */
const kinds = new WeakMap();
export const contextKindOf = (c) => kinds.get(c) || null;
export function watchContexts(proto) {
  if (!proto || proto.getContext?.__seatWatch) return;
  const orig = proto.getContext;
  const wrapped = function getContext(type, ...rest) {
    const g = orig.call(this, type, ...rest);
    if (g && !kinds.has(this)) kinds.set(this, String(type));
    return g;
  };
  wrapped.__seatWatch = true;
  proto.getContext = wrapped;
}
if (typeof HTMLCanvasElement !== 'undefined') watchContexts(HTMLCanvasElement.prototype);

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
  const touch = items.filter((it) => it.cls === CLASS.touch);
  if (touch.some((it) => it.rank != null)) touch.sort((a, b) => (a.rank ?? 2) - (b.rank ?? 2));   // stable: page order within a rank
  for (const it of touch) if (used < cap) { seated.add(it); used++; }
  for (const it of items) if (it.cls === CLASS.ambient && it.owner === turn && used < cap) { seated.add(it); used++; }
  return seated;
}

/* ---- round nine: the budget counted in what things cost (owner on his iPhone: "the racing thoughts was still and not
 * moving", "i couldnt see the spiral on my run"). Two seats for every canvas on the page meant that a bought thing he could
 * see stood still for a whole late run. Now every surface on screen gets a share of a budget counted in its cost:
 *   - the frame, an open sheet and the counter as before; then what the player opened or grew, at full rate;
 *   - then everything else on screen (props resting in their slots, backdrops such as the spiral), each OWNER as one
 *     group, at a reduced rate (a 2D canvas paints every `restEvery`th frame) while the budget lasts;
 *   - past the budget the resting groups take turns on a short clock (`rotateS`), so none stands still for longer;
 *   - a surface waiting its turn keeps its last frame on screen (2D frozen, WebGL left as it was), never a blank.
 * Canvases are counted in backing megapixels painted per frame, videos in decoded megapixels, loops in count. ---- */

/** One plan: items { cls, rank, owner, cost, rest } -> Map(item -> 'full' | 'rest' | 'held'). cost: what it costs at
 *  full rate; rest: what it costs resting (the same when it cannot be slowed). budget 0 = no limit (everything full).
 *  The frame and an open sheet are never held and always counted; while a sheet is open the page behind it waits. The
 *  player's opened toy (touch rank 0) always plays, even past the budget. Resting groups go in a stable owner order
 *  turned by `now / rotateMs`, so the group that missed out this turn comes first next turn. The group whose turn it is
 *  always plays, even one that is bigger than the whole budget on its own (a portrait clip), so nothing on screen waits for
 *  ever: at most one turn per resting owner. */
export function planCost(items, { budget = 0, now = 0, rotateMs = 0, sheetOpen = false } = {}) {
  const plan = new Map();
  let used = 0;
  if (!(budget > 0)) { for (const it of items) plan.set(it, 'full'); return { plan, used: items.reduce((a, it) => a + (it.cost || 0), 0) }; }
  for (const it of items) if (it.cls <= CLASS.sheet) { plan.set(it, 'full'); used += it.cost || 0; }
  const rest = items.filter((it) => it.cls > CLASS.sheet);
  if (sheetOpen) { for (const it of rest) plan.set(it, 'held'); return { plan, used }; }
  for (const it of rest) if (it.cls === CLASS.touch && it.rank === 0) { plan.set(it, 'full'); used += it.cost || 0; }
  const groups = new Map();
  for (const it of rest) if (!plan.has(it)) { const k = String(it.owner); if (!groups.has(k)) groups.set(k, []); groups.get(k).push(it); }
  const owners = [...groups.keys()].sort();
  const start = owners.length && rotateMs > 0 ? Math.floor(now / rotateMs) % owners.length : 0;
  for (let i = 0; i < owners.length; i++) {
    const g = groups.get(owners[(start + i) % owners.length]);
    const gc = g.reduce((a, it) => a + (it.rest ?? it.cost ?? 0), 0);
    const fits = i === 0 || used + gc <= budget + 1e-9;
    for (const it of g) plan.set(it, fits ? ((it.rest ?? it.cost) < (it.cost ?? 0) ? 'rest' : 'full') : 'held');
    if (fits) used += gc;
  }
  return { plan, used };
}

/** Backing megapixels of a canvas. */
export const canvasMp = (c) => ((c?.width || 0) * (c?.height || 0)) / 1e6;
/** What a canvas costs per frame: full, and resting (a 2D one is slowed to every Nth frame; any other kind cannot be). */
export const canvasCost = (mp, kind, restEvery = 2) => ({ cost: mp, rest: kind === '2d' && restEvery > 1 ? mp / restEvery : mp });

/** An animation the budget may hold: it loops for ever (same rule as ui/loop-sweep.js sweepable). */
export const holdable = (a) => !!a && a.effect?.getTiming?.().iterations === Infinity;

/* round eight: #tip is the shop's buy card (ui/shop-tip.js, the strip tile's card on the phone): its preview plays while it is open */
const FRAME_SEL = '#stage,#game-controls,#phone-tabs,#phone-sheet,#cards,.backdrop,#l-toast,#l-ending,#pause,#llama-pen,#home-tip,.endfade,#tip';
/* A canvas on the stage (the score flame) is an ambient effect like any other: only cards, endings and the pause card
 * keep theirs whatever happens. */
const FRAME_CANVAS_SEL = '#phone-sheet,#cards,.backdrop,#l-ending,#pause,.endfade,#tip';
const TOUCH_SEL = '#l-over,#l-banner,[data-pile-on],#ck-boxes';   // round sixteen: the Mystery Boxes lying on the cockpit
/** Round eight (owner on his iPhone: "The score heat diesnt show on phone apparently"): a canvas on the counter (Score Heat's
 *  fire behind the digits) has a seat of its own, outside the canvas cap. It is the one thing every player watches and a look
 *  bought for it must show; a late run's two dock canvases (Lo-fi Radio) used to take both seats and it never painted. It is
 *  small (about 0.2 megapixels at the phone's 2x, ui/unlocks/basics/score-heat.js) and paints only while the counter runs hot. */
export const OWN_SEAT_SEL = '#counter';
export const ownSeat = (el) => !!el?.closest?.(OWN_SEAT_SEL);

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
  const stats = { canvases: 0, kept: 0, own: 0, loops: 0, videos: 0, turn: null, held: { canvases: 0, loops: 0, videos: 0 }, cost: null };
  /* round nine: the cost budget (heat-seatCost=0 brings back the two-seat rule) */
  const costMode = budget.seatCost > 0;
  const every = Math.max(1, Math.round(budget.restEvery || 1)), rotateMs = (budget.rotateS || 0) * 1000, videoTurnMs = (budget.videoTurnS || 0) * 1000;
  /* resting 2D canvases get about one paint in `every` through: a gate on each context that closes after a paint lands
     and opens once the painter has lost a paint to it (RESTING CANVASES above), each canvas on its own starting phase */
  const slowed = new Map();   // canvas -> its gate's state
  let raf = 0, slowTimer = 0, phaseNext = 0;
  const slowMs = budget === DESKTOP_LIGHTER_BUDGET ? 66 : (budget.slowMs || 0);
  const g2 = (c) => (contextKindOf(c) === '2d' ? c.getContext('2d') : null);
  function scheduleSlowTick() {
    if (slowMs > 0 && typeof win.setTimeout === 'function') {
      if (!slowTimer) slowTimer = win.setTimeout(slowTick, slowMs);
    } else if (!raf) {
      raf = win.requestAnimationFrame(slowTick);
    }
  }
  function slowTick() {
    raf = 0;
    slowTimer = 0;
    if (!slowed.size) return;
    for (const st of slowed.values()) restStep(st, every);
    scheduleSlowTick();
  }
  const slow = (c) => {
    const g = slowed.has(c) ? null : g2(c);
    if (!g) return;
    freezeContext(g, false);   // a held frame's no-ops give way to the gate
    slowed.set(c, gateContext(g, phaseNext++ % every, every));
    if (!c.hasAttribute('data-seat-rest')) c.setAttribute('data-seat-rest', '');
    scheduleSlowTick();
  };
    const unslow = (c) => { if (!slowed.has(c)) return; slowed.delete(c); if (c.hasAttribute('data-seat-rest')) c.removeAttribute('data-seat-rest'); ungateContext(g2(c)); freezeContext(g2(c), false); };
    const thaw = (c) => { if (contextKindOf(c) === '2d') freezeContext(c.getContext('2d'), false); if (c.hasAttribute(SEAT_HOLD)) c.removeAttribute(SEAT_HOLD); };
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
    /* a counter canvas sits outside the cap: always seated, never counted (OWN_SEAT_SEL) */
    let own = 0;
    for (const c of doc.querySelectorAll(`${OWN_SEAT_SEL} canvas`)) { if (c.hasAttribute(SEAT_HOLD)) thaw(c); if (c.hasAttribute(SEAT_OFF)) c.removeAttribute(SEAT_OFF); own++; }
    const cvs = [...doc.querySelectorAll('canvas')].filter((c) => c.isConnected && !seatFree(c) && !ownSeat(c) && (c.hasAttribute(SEAT_OFF) || shown(c)));
    const cItems = cvs.map((el) => { const cls = classOf(where(el, sh, FRAME_CANVAS_SEL)), state = phoneStateOf(el), kind = contextKindOf(el), mp = shown(el) ? canvasMp(el) : 0;   // one not drawn (a folded toy) costs nothing
      return { el, cls, owner: ownerOf(el), state, kind, mp, rank: cls === CLASS.touch ? touchRank(state) : null, ...canvasCost(mp, kind, every) }; });
    const turn = turnOf(cItems.filter((i) => i.cls === CLASS.ambient).map((i) => i.owner), t, turnMs);
    stats.turn = turn;
    const cost = costMode ? planCost(cItems, { budget: budget.liveMp, now: t, rotateMs, sheetOpen: sh.open }) : null;
    const cSeat = cost ? new Set(cItems.filter((it) => cost.plan.get(it) !== 'held')) : planSeats(cItems, { cap: budget.canvases, turn, sheetOpen: sh.open });
    if (cost) stats.cost = { budget: budget.liveMp, used: Math.round(cost.used * 1000) / 1000, items: cItems.map((it) => ({ owner: it.owner, state: it.state, kind: it.kind, mp: Math.round(it.mp * 1000) / 1000, mode: cost.plan.get(it) })) };
    let n = 0, kept = 0;
    for (const it of cItems) {
      const on = cSeat.has(it);
      if (cost && on && cost.plan.get(it) === 'rest') slow(it.el); else unslow(it.el);
      if (on) {
        if (it.el.hasAttribute(SEAT_HOLD)) { thaw(it.el); }
        if (it.el.hasAttribute(SEAT_OFF)) it.el.removeAttribute(SEAT_OFF);
        n++;
        continue;
      }
      // no seat: a whole prop's 2D canvas keeps its last frame, frozen; anything else is hidden as before
      // round nine: in the cost budget every 2D canvas keeps its last frame while it waits (it comes back within a turn),
      // and a WebGL one in a whole prop stays shown as it was; anything else is hidden as before
      const hold = costMode ? (it.kind === '2d' || holdsFrame(it.state)) : holdsFrame(it.state) && contextKindOf(it.el) === '2d';
      if (hold && it.kind !== '2d') { if (!it.el.hasAttribute(SEAT_HOLD)) it.el.setAttribute(SEAT_HOLD, ''); if (!it.el.hasAttribute(SEAT_OFF)) it.el.setAttribute(SEAT_OFF, ''); kept++; continue; }
      if (hold && !it.el.hasAttribute(SEAT_HOLD)) { freezeContext(it.el.getContext('2d'), true); it.el.setAttribute(SEAT_HOLD, ''); }
      else if (!hold && it.el.hasAttribute(SEAT_HOLD)) thaw(it.el);
      if (hold) kept++;
      if (!it.el.hasAttribute(SEAT_OFF)) it.el.setAttribute(SEAT_OFF, '');
    }
    stats.canvases = n; stats.held.canvases = cItems.length - n; stats.kept = kept; stats.own = own;
    /* videos */
    const vids = [...doc.querySelectorAll('video')].filter((v) => v.isConnected);
    const vItems = vids.map((el) => { const cls = classOf(where(el, sh)), mp = ((el.videoWidth || 0) * (el.videoHeight || 0)) / 1e6 || 0.3;
      return { el, cls, owner: ownerOf(el), rank: cls === CLASS.touch ? touchRank(phoneStateOf(el)) : null, cost: mp, rest: mp }; })
      .filter((it) => !it.el.paused || mineVideos.has(it.el));
    const vCost = costMode ? planCost(vItems, { budget: budget.videoMp, now: t, rotateMs: videoTurnMs, sheetOpen: sh.open }) : null;
    const vSeat = vCost ? new Set(vItems.filter((it) => vCost.plan.get(it) !== 'held')) : planSeats(vItems, { cap: budget.videos, turn, sheetOpen: sh.open });
    let nv = 0;
    for (const it of vItems) {
      holdVideo(it.el);
      if (vSeat.has(it)) {
        if (it.el.hasAttribute(SEAT_OFF)) { it.el.removeAttribute(SEAT_OFF); if (mineVideos.has(it.el) && !held()) it.el.play?.()?.catch?.(() => {}); }
        mineVideos.delete(it.el); nv++;
      } else if (!it.el.paused || !it.el.hasAttribute(SEAT_OFF)) {
        if (!it.el.hasAttribute(SEAT_OFF)) it.el.setAttribute(SEAT_OFF, '');
        mineVideos.add(it.el); try { it.el.pause(); } catch { /* gone */ }
      }
    }
    stats.videos = nv; stats.held.videos = vItems.length - nv;
    if (vCost) stats.videoCost = vItems.map((it) => ({ owner: it.owner, mp: Math.round(it.cost * 1000) / 1000, mode: vCost.plan.get(it) }));
    /* endless loops: the ones running plus the ones this budget holds (DESKTOP_LIGHTER_BUDGET.anims=0 pauses all) */
    let anims = [];
    try { anims = doc.getAnimations(); } catch { anims = []; }
    for (const a of [...mineLoops]) if (a.playState !== 'paused' || !a.effect?.target?.isConnected) mineLoops.delete(a);
    const loops = anims.filter((a) => holdable(a) && (a.playState === 'running' || mineLoops.has(a)) && a.effect?.target && !seatFree(a.effect.target) && !a.effect.target.closest?.(`[${SEAT_FREE}]`));
    // hectic-run round (2026-11-30): each loop's play state is read here, with the others, before any play or pause below
    // (a pause dirties style, and a CSS animation's play state read after it paid for a fresh style pass)
    const lItems = loops.map((a) => { const cls = classOf(where(a.effect.target, sh)); return { a, cls, owner: ownerOf(a.effect.target), rank: cls === CLASS.touch ? touchRank(phoneStateOf(a.effect.target)) : null, cost: 1, rest: 1, running: a.playState === 'running' }; });
    // touch and turn loops fill what the frame and the sheet leave, never past the cap (round nine: resting owners take turns)
    const noAnims = budget === DESKTOP_LIGHTER_BUDGET && !(budget.anims > 0);
    const lCost = !noAnims && costMode ? planCost(lItems, { budget: budget.anims, now: t, rotateMs, sheetOpen: sh.open }) : null;
    const lSeat = noAnims ? new Set() : lCost ? new Set(lItems.filter((it) => lCost.plan.get(it) !== 'held')) : planSeats(lItems, { cap: budget.anims, turn, sheetOpen: sh.open });
    let nl = 0;
    for (const it of lItems) {
      if (lSeat.has(it)) {
        if (mineLoops.has(it.a)) { mineLoops.delete(it.a); if (!held()) it.a.play(); }
        nl++;
      } else if (it.running) { it.a.pause(); mineLoops.add(it.a); }
    }
    stats.loops = nl; stats.held.loops = lItems.length - nl;
  }
  const id = win.setInterval(sweep, budget.seatMs);
  sweep();
  return {
    sweep, stats,
    stop() {
      win.clearInterval(id);
      if (raf) { win.cancelAnimationFrame(raf); raf = 0; }
      if (slowTimer) { win.clearTimeout?.(slowTimer); slowTimer = 0; }
      for (const c of [...slowed.keys()]) unslow(c);
      for (const a of mineLoops) if (a.playState === 'paused') a.play();
      mineLoops.clear();
      for (const c of doc.querySelectorAll(`canvas[${SEAT_HOLD}]`)) thaw(c);
      for (const c of doc.querySelectorAll(`[${SEAT_OFF}]`)) c.removeAttribute(SEAT_OFF);
    },
  };
}

/** A canvas without a seat keeps its box (nothing shifts when a seat moves); a held video keeps showing its frame. */
export const LIVE_BUDGET_CSS = `canvas[${SEAT_OFF}]:not([${SEAT_HOLD}]) { visibility: hidden !important; }`;

export const DESKTOP_LIGHTER_BUDGET = Object.freeze({
  canvases: 2,
  anims: 0,
  videos: 1,
  turnS: 20,
  seatMs: 2500,
  seatCost: 1,
  liveMp: 1.5,
  restEvery: 3,
  rotateS: 3,
  videoMp: 0.5,
  videoTurnS: 6,
});

export function startLighterBudget({ doc, win = doc.defaultView, held = () => false, now = () => win.performance.now() }) {
  return startLiveBudget({ doc, win, budget: DESKTOP_LIGHTER_BUDGET, held, now });
}
