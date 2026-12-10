/* ============================================================================
 * dome/core/motion.js - the dome's one motion setting (wave 6, lane MOTION).
 * Pure apart from the shared level it sets: no three.js and no DOM of its own
 * (the address, the storage and the system's setting are handed in, so node
 * tests drive it bare).
 *
 * The owner, after wearing the dome: "we need a low motion setting, without the
 * auto camera move and in general less motion (as an option)". Two choices:
 *   full   everything as it was;
 *   low    nothing turns or moves the whole view on its own (the gaze turn is
 *          off, the stick turns in steps behind the tilt's dip to dark), nothing
 *          pulls him in or rushes at him, and everything ambient runs at about
 *          half. Words, pictures, sound, popping and every control are as in
 *          full.
 *
 * It reuses the page's ONE motion level, dtrh/shared/motion.js, imported where
 * it sits and never edited: `full` sets the level `full`, `low` sets `reduced`
 * (half speed and half amplitude, no flash brighter than a soft pulse), which
 * the dome's spiral, subliminal, flash and flash pictures already read. This
 * file is the only place in the dome that sets that level.
 *
 * Where the choice comes from, strongest first: the address `?motion=low|full`,
 * the stored choice (localStorage `dome.motion.v1`, written the moment the menu
 * changes it; the address is never stored), the system's reduced-motion setting
 * (then `low`), else `full`. Every change is told as
 * dome.emit('motion', { level, first, by }), once at install with first: true
 * and by naming the source ('address' | 'stored' | 'system' | 'default'), then
 * by 'menu' (or whoever called set()).
 *
 * A switch never jumps: motionK() is the eased share of full movement, 1 in
 * full and LOW_SCALE (one half) in low, moving between them over MOTION_EASE_S
 * with an S-curve, and every family that scales a speed or a distance reads it
 * each frame. lowShare() is the same ease as 0 (full) .. 1 (low), for the
 * families whose low value is not a plain half (nothing at all, a step).
 * Things that happen once (a dip, a swap, a page turn, a spiral's plan, a batch
 * of flash pictures) read the choice when they start and finish in that mode.
 * ==========================================================================*/

import { setMotionLevel } from '../../dtrh/shared/motion.js';

export const MOTION_CHOICES = Object.freeze(['full', 'low']);
export const MOTION_DEFAULT = 'full';
export const MOTION_KEY = 'dome.motion.v1';
export const MOTION_EASE_S = 1;
/** "Less" is about half, never a fifth: the share of full movement every ambient family keeps in low. */
export const LOW_SCALE = 0.5;
/** A page turned in low motion: every tile cross-fades in place at once over this long (no wave across the dome). */
export const LOW_PAGE_FADE_S = 1.2;
/** The shared level (dtrh/shared/motion.js) each choice sets. */
export const LEVEL_OF = Object.freeze({ full: 'full', low: 'reduced' });

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);
const smooth = (u) => { const x = clamp01(u); return x * x * (3 - 2 * x); };
const valid = (v) => (typeof v === 'string' && MOTION_CHOICES.includes(v.trim().toLowerCase()) ? v.trim().toLowerCase() : null);

/**
 * The choice in force and where it came from: { level, by }. search = the address's query string, stored = the
 * stored value (or null), systemReduced = the system asks for reduced motion. Pure.
 */
export function resolveMotion({ search = '', stored = null, systemReduced = false } = {}) {
  let fromAddress = null;
  try { fromAddress = valid(new URLSearchParams(search || '').get('motion')); } catch (e) { fromAddress = null; }
  if (fromAddress) return { level: fromAddress, by: 'address' };
  const s = valid(stored);
  if (s) return { level: s, by: 'stored' };
  if (systemReduced) return { level: 'low', by: 'system' };
  return { level: MOTION_DEFAULT, by: 'default' };
}

function defaultStorage() {
  try { return typeof localStorage !== 'undefined' ? localStorage : null; } catch (e) { return null; }
}
function defaultSystemReduced() {
  try { return !!(typeof window !== 'undefined' && window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches); }
  catch (e) { return false; }
}
const defaultNow = () => (typeof performance !== 'undefined' ? performance.now() : Date.now());

/**
 * createMotion({ dome?, search?, storage?, systemReduced?, now?, setLevel? }) -> {
 *   level 'full' | 'low', by, k(t?) 1 .. LOW_SCALE eased, low(t?) 0 .. 1 eased, set(level, by), toggle(by),
 *   step(dir, by), easing(t?), stats() }
 * Sets the shared level at once and emits the first 'motion' (when a dome is given).
 */
export function createMotion({ dome = null, search = (typeof location !== 'undefined' ? location.search : ''),
  storage = defaultStorage(), systemReduced = defaultSystemReduced(), now = defaultNow, setLevel = setMotionLevel } = {}) {
  let stored = null;
  try { stored = storage ? storage.getItem(MOTION_KEY) : null; } catch (e) { stored = null; }
  const first = resolveMotion({ search, stored, systemReduced });
  const st = { level: first.level, by: first.by, from: first.level === 'low' ? 1 : 0, to: first.level === 'low' ? 1 : 0,
    at: -1e9, changes: 0, saved: 0 };

  const apply = () => { try { setLevel(LEVEL_OF[st.level]); } catch (e) { /* the shared level is best effort */ } };
  /** 0 (full) .. 1 (low), eased over MOTION_EASE_S from wherever it was when the choice changed. */
  function lowAt(t = now()) {
    if (st.from === st.to) return st.to;
    const u = smooth((t - st.at) / (MOTION_EASE_S * 1000));
    if (u >= 1) { st.from = st.to; return st.to; }
    return st.from + (st.to - st.from) * u;
  }
  function set(level, by = 'menu') {
    const v = valid(level);
    if (!v) return false;
    try { if (storage) { storage.setItem(MOTION_KEY, v); st.saved++; } } catch (e) { /* private mode: this session's own */ }
    if (v === st.level) return false;
    const t = now();
    st.from = lowAt(t); st.to = v === 'low' ? 1 : 0; st.at = t;
    st.level = v; st.by = by; st.changes++;
    apply();
    if (dome) dome.emit('motion', { level: v, first: false, by });
    return true;
  }

  apply();
  if (dome) dome.emit('motion', { level: st.level, first: true, by: st.by });

  return {
    get level() { return st.level; },
    get by() { return st.by; },
    /** The share of full movement now: 1 in full, LOW_SCALE in low, eased between. */
    k(t) { return 1 - (1 - LOW_SCALE) * lowAt(t); },
    /** How far into low now: 0 full .. 1 low, eased. */
    low(t) { return lowAt(t); },
    easing(t) { lowAt(t); return st.from !== st.to; },
    set,
    toggle(by = 'menu') { return set(st.level === 'low' ? 'full' : 'low', by); },
    /** The menu's stick: the two choices in a ring, so either way changes it. */
    step(dir, by = 'menu') { void dir; return set(st.level === 'low' ? 'full' : 'low', by); },
    stats: () => ({ level: st.level, by: st.by, low: Math.round(lowAt() * 1000) / 1000, changes: st.changes }),
  };
}

// ---- the page's one instance ---------------------------------------------------------------------------------
// boot.js installs it before any lane mounts; every family reads it through the functions below, which answer
// `full` when nothing is installed (node tests, the dev pages), so a family never needs it to exist.
let current = null;

export function installMotion(opts = {}) {
  current = createMotion(opts);
  return current;
}
/** The installed instance, or null. */
export function domeMotion() { return current; }
/** The share of full movement now (1 full .. LOW_SCALE low, eased). 1 when nothing is installed. */
export function motionK(t) { return current ? current.k(t) : 1; }
/** How far into low now (0 .. 1, eased). 0 when nothing is installed. */
export function lowShare(t) { return current ? current.low(t) : 0; }
/** The choice in force now (what something that starts now starts in). */
export function motionChoice() { return current ? current.level : MOTION_DEFAULT; }
export const isLow = () => motionChoice() === 'low';
/**
 * How a page is dealt now (feed/dealer.js dealPage): in full, the wave spreading from where he looks with each tile's
 * own fade (`fullFadeS`); in low, no wave: every tile cross-fades in place at once over LOW_PAGE_FADE_S.
 */
export function pageDeal(fullFadeS, choice = motionChoice()) {
  return choice === 'low' ? { wave: false, dur: LOW_PAGE_FADE_S } : { wave: true, dur: fullFadeS };
}
/** For tests: forget the installed instance. */
export function uninstallMotion() { current = null; }
