/* ============================================================================
 * webhost/packs.js - niche packs for the browser host (the headset build).
 *
 * The owner's ask (2026-12-06): the player picks ONE niche at the start and
 * that one pick sets the Scrolller picture niches, the trigger words, the
 * spoken clips and the music. A pack is the record of that pick. Everything in
 * a pack is content the app already ships somewhere: the word lists are the
 * built-in mods' own (Models/BuiltInMods.cs), the clips are recorded files,
 * the stations are the lo-fi radio's. Nothing here is written fresh.
 *
 * This file is the CONTRACT between three lanes of wave 10:
 *   - lane P (packs) owns the table and applies words, bouncing text and niches;
 *   - lane M (menu) reads PACKS for its list and calls choosePack(id);
 *   - lane S (sound) reads voice, drops and station of the current pack.
 * The names and shapes below are fixed. Lanes add packs and fill fields; they
 * do not rename or reshape them.
 *
 * Only ever imported by webhost/* and the headset modules behind web mode, so
 * the desktop app never runs a line of it.
 * ==========================================================================*/

/** localStorage key of the chosen pack id. Absent = the player has never chosen. */
export const PACK_KEY = 'dtrh.vr.pack.v1';
/** window event fired after a choice: detail = { id, pack }. */
export const PACK_EVENT = 'dtrh:pack';
/** The pack a player who never chose falls back to. */
export const DEFAULT_PACK_ID = 'trance';

/**
 * One pack:
 *   id       stable lower-case id, also the lo-fi station id where one exists
 *   name     the label on the menu row (lower case, a word or two)
 *   blurb    one short line under the label, in the game's dry voice
 *   niches   Scrolller niche ids from the campus provider's catalog (never empty)
 *   words    subliminal words and word cards, as the player reads them
 *   veil     the four punch-through words: { spiral, pinkfilter, glitch, flash }
 *   thoughts the bouncing text pool, upper case
 *   drops    lower-cased word -> url of a RECORDED clip of that word, relative
 *            to the dtrh folder; a word with no entry stays silent (never
 *            synthetic speech)
 *   voice    which recorded bark set speaks during the fall: 'sissy', 'circe',
 *            or null for no voice
 *   station  lo-fi station id for the music, or null for none
 */
export const PACKS = [
  {
    id: 'trance',
    name: 'trance',
    blurb: 'no persona. just the fall and a quiet mind.',
    niches: ['hypno'],
    words: ['Focus', 'Breathe', 'Relax', 'Listen', 'Deeper', 'Obey', 'Submit', 'Quiet mind', 'Empty', 'Drop'],
    veil: { spiral: 'Deeper', pinkfilter: 'Relax', glitch: 'Empty', flash: 'Drop' },
    thoughts: ['DEEPER', 'OBEY', 'SUBMIT', 'BLANK', 'EMPTY', 'MINDLESS', 'OBEDIENT', 'RELAX', 'SINK', 'DROP'],
    drops: {},
    voice: null,
    station: 'trance',
  },
];

/** The pack with this id, or the default pack for an unknown id. */
export function packById(id) {
  return PACKS.find((p) => p.id === id) || PACKS.find((p) => p.id === DEFAULT_PACK_ID) || PACKS[0];
}

function storage() {
  try {
    return typeof window !== 'undefined' && window.localStorage ? window.localStorage : null;
  } catch {
    return null;   // storage blocked
  }
}

/** The id the player chose, or null when they have never chosen (the menu asks then). */
export function chosenPackId() {
  const s = storage();
  if (!s) return null;
  try {
    const id = s.getItem(PACK_KEY);
    return id && PACKS.some((p) => p.id === id) ? id : null;
  } catch {
    return null;
  }
}

/** The pack in force: the chosen one, or the default. */
export function currentPack() {
  return packById(chosenPackId() || DEFAULT_PACK_ID);
}

/** Stores the choice and tells every listener. Returns the pack now in force. */
export function choosePack(id) {
  const pack = packById(id);
  const s = storage();
  if (s) {
    try { s.setItem(PACK_KEY, pack.id); } catch { /* storage full or blocked: the choice lasts this page */ }
  }
  if (typeof window !== 'undefined' && typeof window.dispatchEvent === 'function' && typeof CustomEvent === 'function') {
    window.dispatchEvent(new CustomEvent(PACK_EVENT, { detail: { id: pack.id, pack } }));
  }
  return pack;
}

/** Calls fn(pack) after every choice. Returns the unsubscribe. */
export function onPack(fn) {
  if (typeof window === 'undefined' || typeof window.addEventListener !== 'function') return () => {};
  const h = (e) => fn(e.detail.pack);
  window.addEventListener(PACK_EVENT, h);
  return () => window.removeEventListener(PACK_EVENT, h);
}
