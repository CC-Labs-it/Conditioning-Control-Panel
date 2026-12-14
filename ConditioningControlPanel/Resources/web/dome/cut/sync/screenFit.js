/* ============================================================================
 * dome/cut/sync/screenFit.js - where the Session screen hangs, the player's
 * own pick (lane DOME, 2026-12-11; tester report: "the Deeper session screen
 * feels like front row at a cinema, no way to move, tilt or resize it").
 *
 * Three rows in the house's options menu (Y), shown only in a Session (plain
 * and Deeper, the cut game's theater modes): the screen's distance, its size
 * and its tilt, a few steps each, and one row that puts all three back. The
 * pick is remembered on this headset (localStorage FIT_KEY) and read again at
 * every visit. Play wears only the tilt row (pass 22, playFit): its targets
 * are spread over the screen's own size and distance (sync/plan.js faceDeg),
 * turned with the tilt (tiltFace); a Session wears all three rows.
 *
 * The picture is a patch of a sphere round the head (sync/heart.js), so it
 * always faces the eye. Distance moves the patch and shrinks or grows it as a
 * real screen would look from there (its physical size kept); the patch never
 * goes past R_MAX, in front of the dome's tiles (state.js ROOM.tileNear 5.5),
 * and a step beyond that is drawn at R_MAX at the angle it would have from
 * further back. Size scales it about its foot, so the foot stays where the
 * floor lets it show. Tilt raises or lowers the whole screen round the head,
 * so it still faces the eye: "lying back" puts it overhead for a player who
 * leans back.
 *
 * Pure but for the page's one store (fitStore), which the house's options
 * menu and the look share (one page, one module).
 * ==========================================================================*/

const DEG = Math.PI / 180;

export const FIT_KEY = 'dome.screen.v1';
/** Nearest a patch may sit and farthest (in front of the tiles at 5.5 m). */
export const R_MIN = 2.5;
export const R_MAX = 5.3;
/** Largest half spans a fit may reach (degrees) and the highest its top may go. */
export const MAX_HALF_AZ = 80;
export const MAX_HALF_EL = 55;
export const MAX_TOP_EL = 88;

/** The steps. 'standard' is today's screen in each row. */
export const FIT = Object.freeze({
  distance: Object.freeze([
    Object.freeze({ id: 'near', m: 3.5 }),
    Object.freeze({ id: 'standard', m: 0 }),     // 0: the screen choice's own distance
    Object.freeze({ id: 'back', m: 6.5 }),
    Object.freeze({ id: 'far', m: 8.5 }),
  ]),
  size: Object.freeze([
    Object.freeze({ id: 'smaller', k: 0.65 }),
    Object.freeze({ id: 'small', k: 0.8 }),
    Object.freeze({ id: 'standard', k: 1 }),
    Object.freeze({ id: 'bigger', k: 1.15 }),
  ]),
  tilt: Object.freeze([
    Object.freeze({ id: 'lower', deg: -8 }),
    Object.freeze({ id: 'standard', deg: 0 }),
    Object.freeze({ id: 'higher', deg: 14 }),
    Object.freeze({ id: 'lying', deg: 34 }),
  ]),
});
export const FIT_ROWS = Object.freeze(['distance', 'size', 'tilt']);
/* Pass 22 (lane READY; the owner, seated: "atm the screen is quite high so i keep my neck raised ... make it more down
 * by default"): the screen a player has not moved hangs one tilt step lower than it used to, the Y menu's own 'lower'
 * (8 degrees round the head), in a Session and in Play alike. A height the player picked in the menu is kept (readFit:
 * a record whose tilt was picked, or is anything but the old 'standard', keeps it). */
export const FIT_DEFAULT = Object.freeze({ distance: 'standard', size: 'standard', tilt: 'lower' });

/** The menu's words (no dashes, lower case as the rest of the menu). */
export const FIT_COPY = Object.freeze({
  distance: Object.freeze({ label: 'distance', near: 'nearer', standard: 'usual', back: 'further', far: 'far back' }),
  size: Object.freeze({ label: 'size', smaller: 'smaller', small: 'small', standard: 'usual', bigger: 'bigger' }),
  tilt: Object.freeze({ label: 'tilt', lower: 'lower', standard: 'usual', higher: 'higher', lying: 'overhead' }),
  hint: 'these rows move the video screen, and the headset remembers the place you choose for the video screen',
  reset: 'put the video screen back in the starting place',
});

/** Row key in the options menu -> fit row. */
export const ROW_OF = Object.freeze({ screenDistance: 'distance', screenSize: 'size', screenTilt: 'tilt' });
export const RESET_KEY = 'screenReset';

const stepOf = (row, id) => (FIT[row] || []).find((s) => s.id === id) || null;

/** A fit with every row a known step (anything else is 'standard'). Pure. */
export function cleanFit(v) {
  const o = v && typeof v === 'object' ? v : {};
  const out = {};
  for (const row of FIT_ROWS) out[row] = stepOf(row, o[row]) ? o[row] : 'standard';
  return out;
}
export const isStandard = (fit) => FIT_ROWS.every((row) => cleanFit(fit)[row] === 'standard');
/** Pass 22: the fit a player who moved nothing has (the reset row puts it back). */
export const isDefault = (fit) => FIT_ROWS.every((row) => cleanFit(fit)[row] === FIT_DEFAULT[row]);
/** Pass 22: what Play wears of a fit, the tilt row alone (its targets are spread over the screen's own size and
 *  distance); one frozen object per step, so a frame allocates nothing. */
const PLAY_FITS = Object.freeze(Object.fromEntries(FIT.tilt.map((s) => [s.id, Object.freeze({ distance: 'standard', size: 'standard', tilt: s.id })])));
export function playFit(fit) { return PLAY_FITS[cleanFit(fit).tilt] || PLAY_FITS.standard; }
/** Pass 22: a face in degrees ({ halfAz, halfEl, el, lo, hi, drop }, sync/heart.js faceDeg) turned by a fit's tilt
 *  row, as the screen hangs (the plan's spread follows the screen down). Pure; a new object. */
export function tiltFace(face, fit) {
  if (!face) return face;
  const d = stepOf('tilt', cleanFit(fit).tilt).deg;
  if (!d) return face;
  return { ...face, el: face.el + d, lo: face.lo + d, hi: face.hi + d, drop: (Number(face.drop) || 0) - d };
}
export const fitKey = (fit) => { const f = cleanFit(fit); return `${f.distance}|${f.size}|${f.tilt}`; };

/**
 * The spans a fit makes of the screen choice's own spans ({ halfAz, halfEl, r, el, drop }, radians, from
 * heart.js pictureSpans). The standard fit returns the same numbers. Pure.
 */
export function fitSpans(spans, fit) {
  const f = cleanFit(fit);
  if (!spans || isStandard(f)) return spans;
  const r0 = spans.r > 0 ? spans.r : 5;
  const d = stepOf('distance', f.distance).m || r0;
  const k = stepOf('size', f.size).k;
  const tilt = stepOf('tilt', f.tilt).deg * DEG;
  // as a screen of the same physical size seen from d, scaled by k
  const grow = (h, max) => Math.min(max * DEG, Math.atan(Math.tan(h) * k * (r0 / d)));
  const halfAz = grow(spans.halfAz, MAX_HALF_AZ);
  const halfEl = grow(spans.halfEl, MAX_HALF_EL);
  // the foot stays where it was, then the whole screen turns up or down round the head
  const foot = spans.el - spans.halfEl;
  let el = foot + halfEl + tilt;
  if (el + halfEl > MAX_TOP_EL * DEG) el = MAX_TOP_EL * DEG - halfEl;
  const r = Math.max(R_MIN, Math.min(R_MAX, d));
  // pass 22: the tilt joins the drop, so what hangs at the picture's foot (the instrument, the words, the take's count,
  // the streak's vanishing point; haze/bus.js heartDropDeg) comes down or up with the screen
  return { ...spans, halfAz, halfEl, el, r, drop: (Number(spans.drop) || 0) - tilt };
}

/** The options menu rows for a place: only in a Session. Pure. */
export function fitRows(where, fit) {
  if (where !== 'session') return [];
  const f = cleanFit(fit);
  const rows = FIT_ROWS.map((row, i) => ({
    key: Object.keys(ROW_OF)[i], kind: 'choice', label: FIT_COPY[row].label, value: f[row],
    choices: FIT[row].map((s) => ({ id: s.id, label: FIT_COPY[row][s.id], on: true })),
    hint: row === 'distance' ? FIT_COPY.hint : '',
  }));
  rows.push({ key: RESET_KEY, kind: 'action', label: FIT_COPY.reset, on: !isDefault(f) });
  return rows;
}

/** Pass 22: whether a stored record's tilt was the player's own pick (the flag, or any tilt but the old 'standard',
 *  which every record before pass 22 carried by default). Pure. */
export function tiltPicked(raw) {
  if (!raw || typeof raw !== 'object') return false;
  if (raw.tiltPicked === true) return true;
  if (raw.tiltPicked === false) return false;
  return !!stepOf('tilt', raw.tilt) && raw.tilt !== 'standard';
}
export function readFit(storage) {
  try {
    const raw = storage && storage.getItem(FIT_KEY);
    if (!raw) return { ...FIT_DEFAULT };
    const o = JSON.parse(raw);
    const f = cleanFit(o);
    if (!tiltPicked(o)) f.tilt = FIT_DEFAULT.tilt;   // pass 22: a height nobody picked is the seated default
    return f;
  } catch (e) { return { ...FIT_DEFAULT }; }
}
export function writeFit(storage, fit, picked = null) {
  const f = cleanFit(fit);
  const tp = picked == null ? f.tilt !== FIT_DEFAULT.tilt : !!picked;
  try { if (storage) storage.setItem(FIT_KEY, JSON.stringify({ ...f, tiltPicked: tp })); return true; } catch (e) { return false; }
}

/**
 * createFitStore({ storage }) -> { get(), pick(key, id), reset(), rows(where), on(fn) -> off, stats() }
 * pick takes an options-menu row key (screenDistance, screenSize, screenTilt, or screenReset with no id).
 */
export function createFitStore({ storage = null } = {}) {
  let fit = readFit(storage);
  let picked = false;   // pass 22: the tilt is the player's own pick
  try { const raw = storage && storage.getItem(FIT_KEY); picked = raw ? tiltPicked(JSON.parse(raw)) : false; } catch (e) { picked = false; }
  const fns = new Set();
  const counts = { picks: 0, resets: 0 };
  const tell = () => { for (const fn of fns) { try { fn(fit); } catch (e) { /* a listener's own fault */ } } };
  return {
    get: () => fit,
    rows: (where) => fitRows(where, fit),
    pick(key, id) {
      if (key === RESET_KEY) { fit = { ...FIT_DEFAULT }; picked = false; writeFit(storage, fit, false); counts.resets++; tell(); return true; }
      const row = ROW_OF[key];
      if (!row || !stepOf(row, id)) return false;
      fit = { ...fit, [row]: id };
      if (row === 'tilt') picked = true;
      writeFit(storage, fit, picked); counts.picks++; tell();
      return true;
    },
    reset() { return this.pick(RESET_KEY); },
    on(fn) { fns.add(fn); return () => fns.delete(fn); },
    stats: () => ({ ...fit, ...counts, tiltPicked: picked }),
  };
}

let one = null;
/** The page's one store, on the page's localStorage when there is one. */
export function fitStore() {
  if (!one) {
    let storage = null;
    try { storage = typeof localStorage !== 'undefined' ? localStorage : null; } catch (e) { storage = null; }
    one = createFitStore({ storage });
  }
  return one;
}

/**
 * The options menu's provider (house/help: rows({ where, session }), pick(key, id), stats()) with the screen rows put
 * after another provider's rows (core/mine.js createMine), and their keys sent here. Either may be null.
 */
export function withFitRows(base, store) {
  const mine = (k) => k === RESET_KEY || Object.prototype.hasOwnProperty.call(ROW_OF, k);
  return {
    rows(ctx = {}) {
      let a = [];
      try { a = base && typeof base.rows === 'function' ? base.rows(ctx) || [] : []; } catch (e) { a = []; }
      return a.concat(store ? store.rows(ctx && ctx.where) : []);
    },
    pick(key, id) {
      if (mine(key)) return store ? store.pick(key, id) : false;
      return base && typeof base.pick === 'function' ? base.pick(key, id) : false;
    },
    stats() { return { ...(base && typeof base.stats === 'function' ? base.stats() : {}), screen: store ? store.stats() : null }; },
  };
}
