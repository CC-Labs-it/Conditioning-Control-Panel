/* dev/phone-bench/hectic.js - the hectic run of the phone bench (2026-11-30, handoff-1130/tc-beta-perf PLAN.md lane B
 * point 4). DEV ONLY: nothing in the game links here.
 *
 * Run H builds the full edition's late game the way run R does (the planner's run bought row by row), then taps the
 * bubble 8 times a second and shows a live frame readout big enough to read on a phone, with switches:
 *   - the round's fix levers (ui/perf.js heat-trailSprites, heat-tapPool, heat-layerFit, heat-glassBlur) are chosen on
 *     the bench page BEFORE the run, because the game reads them once at load;
 *   - the page-side toggles (robot taps, Soft Focus, Screen Blur, canvas shadows) flip live inside the game window. Off
 *     takes one WebKit suspect away (PLAN.md "the WebKit suspects"), so the readout says what it cost on this phone.
 * Every flip closes a segment and opens the next, so the result lists the frame rate of each setting tried.
 * Pure helpers first (tests/phone-bench-hectic.test.mjs), then the one function that touches the game window. */

export const HECTIC_TAPS_PER_S = 8;
/** A hectic run stops by itself after this long, so a phone left on it does not run hot for ever. */
export const HECTIC_MAX_S = 600;
/** A segment shorter than this is too short to say anything and is not kept. */
export const SEGMENT_MIN_S = 3;

/** The fix levers, as the game's address carries them (ui/perf.js HEAT_DEFAULTS and BUDGET_DEFAULTS). on = shipped. */
export const HECTIC_LEVERS = Object.freeze([
  Object.freeze({ key: 'trailSprites', label: 'Trail sprites', on: 1, off: 0 }),
  Object.freeze({ key: 'tapPool', label: 'Tap pool', on: 1, off: 0 }),
  Object.freeze({ key: 'layerFit', label: 'Layer fit', on: 1, off: 0 }),
  Object.freeze({ key: 'glassBlur', label: 'Glass blur', on: 10, off: 0 }),
]);
/** The address numbers for a lever state ({ key: false } = off; anything else = as shipped). */
export const leverQs = (state = {}) => Object.fromEntries(HECTIC_LEVERS.map((l) => ['heat-' + l.key, state[l.key] === false ? l.off : l.on]));
/** One short line for a lever state: "levers: all on" or the ones turned off. */
export function leverText(state = {}) {
  const off = HECTIC_LEVERS.filter((l) => state[l.key] === false).map((l) => l.label.toLowerCase());
  return off.length ? 'levers off: ' + off.join(', ') : 'levers: all on';
}

/** The live toggles. on = as the game ships (taps: the robot taps). */
export const HECTIC_TOGGLES = Object.freeze([
  Object.freeze({ key: 'taps', label: 'Taps 8/s' }),
  Object.freeze({ key: 'softFocus', label: 'Soft Focus' }),
  Object.freeze({ key: 'screenBlur', label: 'Screen Blur' }),
  Object.freeze({ key: 'shadows', label: 'Canvas shadows' }),
]);
export const togglesOn = () => Object.fromEntries(HECTIC_TOGGLES.map((t) => [t.key, true]));
/** One short line for a toggle state: "all on" or the ones turned off. */
export function toggleText(state = {}) {
  const off = HECTIC_TOGGLES.filter((t) => state[t.key] === false).map((t) => (t.key === 'taps' ? 'taps' : t.label.toLowerCase()));
  return off.length ? 'off: ' + off.join(', ') : 'all on';
}

/** The readout from the rAF times (ms, ascending) at `now`: frames in the last second, the worst gap in the last five,
 *  and the frame rate since `from` (the segment's start). */
export function readout(times, now, from) {
  let fps1 = 0, worst5 = 0, n = 0, prev = null;
  for (let i = times.length - 1; i >= 0; i--) {
    const t = times[i];
    if (t > now) continue;
    if (t >= now - 1000) fps1++;
    if (prev != null && prev >= now - 5000) worst5 = Math.max(worst5, prev - t);
    if (t >= from) n++;
    prev = t;
    if (t < now - 5000 && t < from) break;
  }
  const secs = Math.max(0, (now - from) / 1000);
  return { fps1, worst5: Math.round(worst5), avg: secs >= 1 ? Math.round((n / secs) * 10) / 10 : null, secs: Math.floor(secs) };
}

/** One result line for a kept segment (the copy block). */
export function segmentLine(seg, i) {
  const f = seg.fps || {};
  const long = seg.long ? ` | longtask ${seg.long.n}/${seg.long.ms}ms` : '';
  return `  seg ${i + 1} ${seg.secs}s ${toggleText(seg.state)}: fps avg ${f.avg} worst-s ${f.worst} 1%low ${f.low1} p99 ${f.p99ms}ms max ${f.maxms}ms >50ms ${f.over50}${long}`;
}

/* ---- the game window ---- */
const SOFT_CSS = '#counter,#btn-zone{filter:none!important;}';
const BLUR_CSS = '[data-fz-owner="drain"],[data-fz-owner="drain"] *{-webkit-backdrop-filter:none!important;backdrop-filter:none!important;}';

/** The page-side toggles inside the game window gw. set(key, on) puts the suspect back (on) or takes it away (off);
 *  undo() puts everything back. Taps are the bench's own (bench.js), so set('taps') does nothing here. */
export function pageToggles(gw) {
  const doc = gw.document, styles = {};
  const css = (key, text, on) => {
    if (on) { styles[key]?.remove(); delete styles[key]; return; }
    if (styles[key]) return;
    const s = doc.createElement('style'); s.setAttribute('data-bench-hectic', key); s.textContent = text;
    doc.head.appendChild(s); styles[key] = s;
  };
  let shadow = null;   // the canvas shadowBlur descriptor while shadows are off
  const P = gw.CanvasRenderingContext2D?.prototype;
  const shadows = (on) => {
    if (!P) return;
    if (on) { if (shadow) { Object.defineProperty(P, 'shadowBlur', shadow); shadow = null; } return; }
    if (shadow) return;
    shadow = Object.getOwnPropertyDescriptor(P, 'shadowBlur');
    if (!shadow) return;
    Object.defineProperty(P, 'shadowBlur', { configurable: true, enumerable: shadow.enumerable, get() { return 0; }, set() {} });
  };
  const api = {
    set(key, on) {
      if (key === 'softFocus') css(key, SOFT_CSS, on);
      else if (key === 'screenBlur') css(key, BLUR_CSS, on);
      else if (key === 'shadows') shadows(on);
    },
    undo() { for (const k of Object.keys(styles)) css(k, '', true); shadows(true); },
  };
  return api;
}
