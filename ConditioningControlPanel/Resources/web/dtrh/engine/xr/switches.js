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
 *   optionValue(name) the live value (null if nobody registered it).
 *   onOption(name, fn) hear changes; fn(value, name). Returns an unsubscribe.
 *   cycleOption(name, step = 1)  next choice, saved, listeners told.
 *   setOption(name, value)       a named choice, saved, listeners told.
 *   listOptions()     [{ name, choices, value }] in registration order, for
 *                     the in-headset picker and for devtools.
 *
 * Reads location and localStorage lazily and survives both being absent, so
 * node tests can import it bare. `_reset(search)` is for tests only.
 * ==========================================================================*/

const SAVE_KEY = 'dtrh.xr.options.v1';

let parsed = null;            // { off:Set<string>, opt:Map<string,string> }
let saved = null;             // { [name]: value }
const options = new Map();    // name -> { name, choices, value, listeners:Set }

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

/** Register a named choice and get its live value. Registering twice keeps the first registration's value. */
export function option(name, choices, fallback) {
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
  o = { name: key, choices: list, value, listeners: new Set() };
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
  return [...options.values()].map((o) => ({ name: o.name, choices: o.choices.slice(), value: o.value }));
}

/** Tests only: forget everything and read flags from the given search string. */
export function _reset(search = '') {
  parsed = parse(search);
  saved = {};
  options.clear();
}
