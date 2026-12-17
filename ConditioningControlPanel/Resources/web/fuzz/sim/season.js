/* sim/season.js - the one switch for the Christmas update (owner 2026-12-16: a small Christmas update that turns itself
 * off after 6 January, like the winter playlist on the CCP radio). Pure: no DOM, no rng. Everything seasonal asks here,
 * once, when it mounts; nothing seasonal reads a date of its own. The dates are the player's own clock, the same as the
 * CCP winter look, and they name the year on purpose: next winter is a new decision, not a repeat.
 *
 * Preview: `?season=christmas` turns it on and `?season=off` turns it off, only on a local or preview address
 * (ui/perf.js tuneHost), never on the live site. */

import { tuneHost } from '../ui/perf.js';

/** First moment in, first moment out (month is 0-based): 15 Dec 2026 to the end of 6 Jan 2027. */
export const CHRISTMAS_FROM = Object.freeze([2026, 11, 15]);
export const CHRISTMAS_UNTIL = Object.freeze([2027, 0, 7]);

export function isChristmas({ now = new Date(), hostname = globalThis.location?.hostname || '', search = globalThis.location?.search || '' } = {}) {
  if (tuneHost(hostname)) {
    let q = null;
    try { q = new URLSearchParams(search).get('season'); } catch { /* an odd query changes nothing */ }
    if (q === 'christmas') return true;
    if (q === 'off') return false;
  }
  const t = now.getTime();
  return t >= new Date(...CHRISTMAS_FROM).getTime() && t < new Date(...CHRISTMAS_UNTIL).getTime();
}

/* ---- lane UPGRADES (Christmas round 2, owner survey 2026-12-16): the four Christmas things the owner picked ----
 * Every number they use lives here, in one place, so the owner can tune them; none of them changes another row's price,
 * pay or pacing. Prices are fixed and shown as written (like the Button Shop's), not scaled by CONFIG.PRICE_SCALE. */
export const SEASON_UPS = Object.freeze({
  /** Snow Shovel, a chip in the Looks row: about a mid-run toy (the shop shows The Deep End at 13,500, Mini Slots at 18,750). */
  shovelPrice: 15000,
  /** What one full pile of knocked-off snow pays, in taps: one tap's worth (rates().manualClick, the pay of a hand tap). */
  shovelTapsPerPile: 1,
  /** One press pays for at most this many full piles, whatever it hit at once. */
  shovelMaxPiles: 3,
  /** Fairy Lights, a chip in the Looks row: priced like the look beside it (Page Colour shows 7,500). */
  lightsPrice: 7500,
  /** Bauble, a Button Shop style: priced like Human Check, the other still face there. */
  baublePrice: 1500,
  /** Sleigh Bell, a chip in the Looks row (owner 2026-12-17: a Christmas bell on the button press, "an early unlock for
   *  the santa season"): cheap, so it shows in the first minutes of a run (Click Sound is 40, Colour is 60). */
  bellPrice: 250,
  /** The second Christmas sticker (x_snow): presses that knocked snow off, in a lifetime. data/content/stickers.js
   *  writes the same number in its `when` ('life.snow:50'); tests/season-ups.test.mjs keeps the two equal. */
  stickerClears: 50,
  /** A press counts toward the sticker only if it knocked off at least this share of one full pile. */
  clearMin: 0.1,
});
/** The ids of the bought things, as the lifetime mark writes them. The sticker is not bought, so it has no mark. */
export const SEASON_UP_IDS = Object.freeze(['shovel', 'lights', 'bauble', 'bell']);
/** Where the lifetime mark lives: life.store.season_ups.own = { [id]: 1 }. Both save parsers keep life.store as it is. */
export const SEASON_UPS_KEY = 'season_ups';

/** The ids this player ever bought in a season (the lifetime mark), unknown ids included: a later winter's id survives a
 *  save read by this year's game. Never throws. */
export function seasonMarks(life) {
  const own = life?.store?.[SEASON_UPS_KEY]?.own;
  return own && typeof own === 'object' && !Array.isArray(own) ? Object.keys(own).filter((id) => own[id]) : [];
}
/** A row shows in season for everyone, and off season only for a player who bought that thing in a season. */
export const seasonRowShows = (id, { on = false, life = null } = {}) => !!on || seasonMarks(life).includes(id);
/** Writes the mark for one id; keeps every other key, known or not. Answers true when the mark is new. */
export function markSeasonUp(life, id) {
  if (!life || typeof id !== 'string' || !id) return false;
  life.store ||= {};
  const bag = life.store[SEASON_UPS_KEY] && typeof life.store[SEASON_UPS_KEY] === 'object' ? life.store[SEASON_UPS_KEY] : (life.store[SEASON_UPS_KEY] = {});
  if (!bag.own || typeof bag.own !== 'object' || Array.isArray(bag.own)) bag.own = {};
  if (bag.own[id]) return false;
  bag.own[id] = 1;
  return true;
}

/* ---- buy once, keep forever (owner survey 2026-12-17: "Buy once, keep forever") ----
 * A Christmas thing bought once in a season is owned from the start of every later run, free, all year. The lifetime mark
 * above is the proof of the purchase; keepSeasonUps copies it into the run's own bags, so every reader of a run (the two
 * chips, the Button Shop, the wardrobe) finds an owned thing and nothing asks for its price again. */
const isBag = (o) => !!o && typeof o === 'object' && !Array.isArray(o);
/** Remembers a kept Look's switch for later runs: a Look the player switched off starts the next run switched off. */
export function setSeasonSwitch(life, id, on) {
  if (!life || typeof id !== 'string' || !id) return;
  life.store ||= {};
  const bag = isBag(life.store[SEASON_UPS_KEY]) ? life.store[SEASON_UPS_KEY] : (life.store[SEASON_UPS_KEY] = {});
  if (!isBag(bag.off)) bag.off = {};
  if (on) delete bag.off[id]; else bag.off[id] = 1;
}
/** Hands this run what the player bought in a season: the two Looks into run.store.season_ups (owned, and switched the way
 *  the player left them), the Bauble into the Button Shop's run.store.bubble.faces. A run that already owns a thing keeps
 *  its own switch, and ids this game does not know are left alone. Answers true when the run changed. Never throws. */
export function keepSeasonUps(run, life) {
  if (!isBag(run)) return false;
  const marks = seasonMarks(life);
  if (!marks.length) return false;
  const off = life.store[SEASON_UPS_KEY].off;
  const store = isBag(run.store) ? run.store : (run.store = {});
  let changed = false;
  for (const id of marks) {
    if (id === 'bauble') {
      const bubble = isBag(store.bubble) ? store.bubble : (store.bubble = {});
      if (bubble.faces?.bauble === true) continue;
      bubble.faces = { ...(isBag(bubble.faces) ? bubble.faces : {}), bauble: true };
      changed = true;
    } else if (SEASON_UP_IDS.includes(id)) {
      const mine = isBag(store[SEASON_UPS_KEY]) ? store[SEASON_UPS_KEY] : (store[SEASON_UPS_KEY] = {});
      if (!isBag(mine.own)) mine.own = {};
      if (mine.own[id]) continue;
      mine.own[id] = 1;
      if (!isBag(mine.on)) mine.on = {};
      mine.on[id] = !(isBag(off) && off[id]);
      changed = true;
    }
  }
  return changed;
}

/* ---- the Sleigh Bell (owner survey 2026-12-17: "Early Christmas buy", "Jingle Bells, note by note") ----
 * One bell file, re-pitched by the audio kit's playback rate. Every hand press of the main button rings the next note of
 * the Jingle Bells chorus (a tune from 1857, free to use), so pressing in time plays the tune. The file's own note is
 * sung as the tune's E, the note the chorus starts on and returns to most: most presses play the file as it was recorded
 * and no press moves it by more than four semitones. */
const BELL_LINE = [0, 0, 0, 0, 0, 0, 0, 3, -4, -2, 0];                 // E E E, E E E, E G C D E
export const BELL_TUNE = Object.freeze([
  ...BELL_LINE, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, -2, -2, 0, -2, 3,          // F F F F F E E E E E D D E D G
  ...BELL_LINE, 1, 1, 1, 1, 1, 0, 0, 0, 0, 3, 3, 1, -2, -4,              // F F F F F E E E E G G F D C
]);
export const BELL = Object.freeze({
  file: 'assets/audio/sfx/sleigh_bell.wav',
  /** Beside the plain click (0.18 on the same bus) and a little over the buy chime (0.45). */
  gain: 0.5,
  /** A pause this long starts the tune from its first note again. */
  idleMs: 2500,
  /** Presses closer together than this ring once (the plain click's own floor is 40 ms). */
  gapMs: 60,
});
/** Is the Sleigh Bell owned and switched on in this run. Click Sound reads it: while the bell rings, the small wooden
 *  notes of the plain click stay out, so two tunes never play over each other. */
export function seasonBellOn(run) {
  const s = run?.store?.[SEASON_UPS_KEY];
  return !!s?.own?.bell && s?.on?.bell !== false;
}
/** The tune's place for one player: press(now, in ms) answers the note to ring, or null for a press inside the floor. */
export function createBellTune({ tune = BELL_TUNE, idleMs = BELL.idleMs, gapMs = BELL.gapMs } = {}) {
  let step = 0, last = -Infinity;
  return {
    press(now) {
      const t = Number(now);
      if (!Number.isFinite(t)) return null;
      if (t < last) last = -Infinity;          // a clock that went back never silences the bell
      if (t - last < gapMs) return null;
      if (t - last > idleMs) step = 0;
      last = t;
      const index = step++ % tune.length;
      return { index, semis: tune[index], rate: 2 ** (tune[index] / 12) };
    },
    reset() { step = 0; last = -Infinity; },
  };
}
