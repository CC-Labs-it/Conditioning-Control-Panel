/* ============================================================================
 * engine/xr/switches.js - the headset's family switches and owner options
 * (VR wave 9, the shared contract every wave 9 lane imports).
 *
 * Two small things, headset tier only (nothing inside the desktop app imports
 * this file):
 *
 *   familyOff(name)   true when the page was opened with ?off=<name>,<name>...
 *                     Every new family of world dressing (ribs, dust, lure,
 *                     slabs, wobble, placed sound, haptics ...) asks this once
 *                     when it mounts, so a device run can switch any of them
 *                     off and see what it costs.
 *
 *   option(name, choices, fallback)
 *                     registers a named choice the owner cycles in the headset
 *                     (near-field dust: stream / drift / rush, card finish,
 *                     spring feel ...) and returns the live value. The start
 *                     value comes from ?opt=<name>:<choice>,<name>:<choice>,
 *                     then from the last pick saved on this device, then from
 *                     `fallback` (else the first choice).
 *                     Wave 10: option(name, choices, fallback, { label }) gives
 *                     the picker a few words to show instead of the name.
 *   optionValue(name) the live value (null if nobody registered it).
 *   onOption(name, fn) hear changes; fn(value, name). Returns an unsubscribe.
 *   cycleOption(name, step = 1)  next choice, saved, listeners told.
 *   setOption(name, value)       a named choice, saved, listeners told.
 *   listOptions()     [{ name, choices, value }] in registration order, for
 *                     the in-headset picker and for devtools.
 *
 * Sliders (wave 9b, additive; nothing above changed): a named number the owner
 * moves in the headset (the fall speed), kept apart from the options so the
 * picker can tell a slider row from a choice row.
 *
 *   range(name, { min, max, step, fallback, label })
 *                     registers a slider and returns its live value. The start
 *                     value comes from ?opt=<name>:<number> (so ?opt=speed:1.5),
 *                     then from the last value saved on this device, then from
 *                     `fallback` (else min), always clamped to min..max. `step`
 *                     is one stop of the slider; label is what the picker shows.
 *   rangeValue(name)  the live value (null if nobody registered it).
 *   setRange(name, value, { save = true })  a new value, clamped, saved unless
 *                     save is false, listeners told. Returns the live value.
 *   stepRange(name, dir = 1)  to the next stop up (or down), saved, told.
 *   onRange(name, fn) hear changes; fn(value, name). Returns an unsubscribe.
 *   listRanges()      [{ name, label, min, max, step, stops, value, fallback }]
 *                     in registration order.
 *
 * Reads location and localStorage lazily and survives both being absent, so
 * node tests can import it bare. `_reset(search)` is for tests only.
 * ==========================================================================*/

const SAVE_KEY = 'dtrh.xr.options.v1';
const RANGE_KEY = 'dtrh.xr.ranges.v1';

let parsed = null;            // { off:Set<string>, opt:Map<string,string> }
let saved = null;             // { [name]: value }
const options = new Map();    // name -> { name, choices, value, listeners:Set }
let savedRanges = null;       // { [name]: number }
const ranges = new Map();     // name -> { name, label, min, max, step, fallback, value, listeners:Set }

function readSearch() {
  try { return (typeof location !== 'undefined' && location.search) || ''; } catch (e) { return ''; }
}

function parse(search) {
  const off = new Set();
  const opt = new Map();
  let params = null;
  try { params = new URLSearchParams(search); } catch (e) { params = null; }
  if (params) {
    for (const part of String(params.get('off') || '').split(',')) {
      const k = part.trim().toLowerCase();
      if (k) off.add(k);
    }
    for (const part of String(params.get('opt') || '').split(',')) {
      const i = part.indexOf(':');
      if (i <= 0) continue;
      const k = part.slice(0, i).trim().toLowerCase();
      const v = part.slice(i + 1).trim().toLowerCase();
      if (k && v) opt.set(k, v);
    }
  }
  return { off, opt };
}

function flags() {
  if (!parsed) parsed = parse(readSearch());
  return parsed;
}

function loadSaved() {
  if (saved) return saved;
  saved = {};
  try {
    const raw = typeof localStorage !== 'undefined' ? localStorage.getItem(SAVE_KEY) : null;
    const o = raw ? JSON.parse(raw) : null;
    if (o && typeof o === 'object') saved = o;
  } catch (e) { saved = {}; }
  return saved;
}

function store() {
  try { if (typeof localStorage !== 'undefined') localStorage.setItem(SAVE_KEY, JSON.stringify(saved || {})); } catch (e) { /* private mode: the pick lasts the session */ }
}

/** True when ?off= names this family. */
export function familyOff(name) {
  return flags().off.has(String(name).toLowerCase());
}

/**
 * Register a named choice and get its live value. Registering twice keeps the first registration's value.
 * `label` (wave 10, optional) is what the picker shows instead of the name (listOptions carries it only when given).
 */
export function option(name, choices, fallback, { label = null } = {}) {
  const key = String(name).toLowerCase();
  const list = (choices || []).map((c) => String(c).toLowerCase());
  let o = options.get(key);
  if (o) return o.value;
  const fromUrl = flags().opt.get(key);
  const fromSave = loadSaved()[key];
  let value = list[0] || null;
  const fb = fallback == null ? null : String(fallback).toLowerCase();
  if (fb && list.includes(fb)) value = fb;
  if (typeof fromSave === 'string' && list.includes(fromSave)) value = fromSave;
  if (fromUrl && list.includes(fromUrl)) value = fromUrl;
  o = { name: key, choices: list, value, listeners: new Set(), label: label == null ? null : String(label) };
  options.set(key, o);
  return o.value;
}

/** The live value of a registered option, or null. */
export function optionValue(name) {
  const o = options.get(String(name).toLowerCase());
  return o ? o.value : null;
}

/** Hear changes of one option; returns an unsubscribe. */
export function onOption(name, fn) {
  const key = String(name).toLowerCase();
  const o = options.get(key);
  if (!o) return () => {};
  o.listeners.add(fn);
  return () => o.listeners.delete(fn);
}

/** Pick a named choice. Returns the live value (unchanged when the choice is unknown). */
export function setOption(name, value) {
  const o = options.get(String(name).toLowerCase());
  if (!o) return null;
  const v = String(value).toLowerCase();
  if (!o.choices.includes(v) || v === o.value) return o.value;
  o.value = v;
  loadSaved()[o.name] = v;
  store();
  for (const fn of o.listeners) { try { fn(v, o.name); } catch (e) { /* a listener must never break the picker */ } }
  return v;
}

/** Step to the next (or previous) choice. Returns the live value. */
export function cycleOption(name, step = 1) {
  const o = options.get(String(name).toLowerCase());
  if (!o || !o.choices.length) return null;
  const n = o.choices.length;
  const i = o.choices.indexOf(o.value);
  return setOption(o.name, o.choices[(((i < 0 ? 0 : i) + (step < 0 ? -1 : 1)) % n + n) % n]);
}

/** Every registered option, in registration order. */
export function listOptions() {
  return [...options.values()].map((o) => (o.label != null
    ? { name: o.name, choices: o.choices.slice(), value: o.value, label: o.label }
    : { name: o.name, choices: o.choices.slice(), value: o.value }));
}

// ---- sliders ----------------------------------------------------------------

function loadRanges() {
  if (savedRanges) return savedRanges;
  savedRanges = {};
  try {
    const raw = typeof localStorage !== 'undefined' ? localStorage.getItem(RANGE_KEY) : null;
    const o = raw ? JSON.parse(raw) : null;
    if (o && typeof o === 'object') savedRanges = o;
  } catch (e) { savedRanges = {}; }
  return savedRanges;
}

function storeRanges() {
  try { if (typeof localStorage !== 'undefined') localStorage.setItem(RANGE_KEY, JSON.stringify(savedRanges || {})); } catch (e) { /* private mode: the value lasts the session */ }
}

function clampTo(r, v) {
  return Math.round(Math.min(r.max, Math.max(r.min, v)) * 1000) / 1000;
}

function numberOf(v) {
  if (v == null || v === '') return null;
  const n = Number(v);
  return Number.isFinite(n) ? n : null;
}

/** Register a slider and get its live value. Registering twice keeps the first registration's value. */
export function range(name, { min = 0, max = 1, step = 0, fallback = null, label = null } = {}) {
  const key = String(name).toLowerCase();
  let r = ranges.get(key);
  if (r) return r.value;
  let lo = numberOf(min), hi = numberOf(max);
  if (lo == null) lo = 0;
  if (hi == null) hi = lo;
  if (hi < lo) { const t = lo; lo = hi; hi = t; }
  const st = numberOf(step) > 0 ? numberOf(step) : ((hi - lo) / 10 || 1);
  r = { name: key, label: label == null ? key : String(label), min: lo, max: hi, step: st, fallback: lo, value: lo,
    listeners: new Set() };
  const fb = numberOf(fallback);
  if (fb != null) r.fallback = clampTo(r, fb);
  let v = r.fallback;
  const fromSave = loadRanges()[key];
  if (typeof fromSave === 'number' && Number.isFinite(fromSave)) v = clampTo(r, fromSave);
  const fromUrl = numberOf(flags().opt.get(key));
  if (fromUrl != null) v = clampTo(r, fromUrl);
  r.value = v;
  ranges.set(key, r);
  return r.value;
}

/** The live value of a registered slider, or null. */
export function rangeValue(name) {
  const r = ranges.get(String(name).toLowerCase());
  return r ? r.value : null;
}

/** Hear changes of one slider; returns an unsubscribe. */
export function onRange(name, fn) {
  const r = ranges.get(String(name).toLowerCase());
  if (!r) return () => {};
  r.listeners.add(fn);
  return () => r.listeners.delete(fn);
}

/** Move a slider to a value (clamped). Returns the live value (unchanged when the value is not a number). */
export function setRange(name, value, { save = true } = {}) {
  const r = ranges.get(String(name).toLowerCase());
  if (!r) return null;
  const n = numberOf(value);
  if (n == null) return r.value;
  const v = clampTo(r, n);
  if (v === r.value) return r.value;
  r.value = v;
  if (save) { loadRanges()[r.name] = v; storeRanges(); }
  for (const fn of r.listeners) { try { fn(v, r.name); } catch (e) { /* a listener must never break the picker */ } }
  return v;
}

/** One stop up (dir > 0) or down: a value between stops goes to the next stop in that direction. */
export function stepRange(name, dir = 1) {
  const r = ranges.get(String(name).toLowerCase());
  if (!r) return null;
  const k = (r.value - r.min) / r.step;
  const i = dir < 0 ? Math.ceil(k - 1e-6) - 1 : Math.floor(k + 1e-6) + 1;
  return setRange(r.name, r.min + i * r.step);
}

function stopsOf(r) {
  const n = Math.floor((r.max - r.min) / r.step + 1e-6);
  return n + 1 + (r.min + n * r.step < r.max - 1e-9 ? 1 : 0);
}

/** Every registered slider, in registration order. */
export function listRanges() {
  return [...ranges.values()].map((r) => ({ name: r.name, label: r.label, min: r.min, max: r.max, step: r.step,
    stops: stopsOf(r), value: r.value, fallback: r.fallback }));
}

/** Tests only: forget everything and read flags from the given search string (reload: read the device's saved values again, as a fresh page would). */
export function _reset(search = '', { reload = false } = {}) {
  parsed = parse(search);
  saved = reload ? null : {};
  options.clear();
  savedRanges = reload ? null : {};
  ranges.clear();
}
