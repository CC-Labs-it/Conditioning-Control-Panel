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
// ---- the built-in mods' own lists, VERBATIM (lane P, wave 10) ---------------
// Copied character for character from ConditioningControlPanel/Models/BuiltInMods.cs at 485d9535fe; each line
// names its source lines there. Never edit a word here: change the mod, then copy again.
// webhost/tests/packs.test.mjs re-reads BuiltInMods.cs (when git can show it) and fails on any drift.

// CCP Default (CreateCCPDefault): SubliminalPool 1099-1112, CustomTriggers 1122-1131, BouncingTextPool 1138-1150.
const CCP_DEFAULT_SUB = ['FOCUS', 'BREATHE', 'RELAX', 'LISTEN', 'DEEPER', 'OBEY', 'SUBMIT', 'QUIET MIND', 'EMPTY', 'DROP', 'TRANCE'];
const CCP_DEFAULT_TRIGGERS = ['FOCUS', 'BREATHE', 'RELAX', 'DEEPER', 'OBEY', 'DROP', 'TRANCE'];
const CCP_DEFAULT_BOUNCE = ['DEEPER', 'OBEY', 'SUBMIT', 'BLANK', 'EMPTY', 'MINDLESS', 'OBEDIENT', 'RELAX', 'SINK', 'DROP'];

// Bambi Sleep (CreateBambiSleep): SubliminalPool 65-88, CustomTriggers 99-119; no BouncingTextPool.
const BAMBI_SUB = ['BAMBI FREEZE', 'BAMBI RESET', 'BAMBI SLEEP', 'BIMBO DOLL', 'GOOD GIRL', 'DROP FOR COCK', 'SNAP AND FORGET',
  'PRIMPED AND PAMPERED', "BAMBI DOES AS SHE'S TOLD", 'BAMBI CUM AND COLLAPSE', 'ZAP COCK DRAIN OBEY', 'GIGGLETIME',
  'BAMBI UNIFORM LOCK', 'COCK ZOMBIE NOW', 'JUST OBEY', 'TURN YOUR BRAIN OFF', 'GOOD GIRLS DONT THINK', 'DONT THINK SILLY',
  'COCK TURNS MY BRAIN OFF', 'I CANT RESIST MY TRIGGERS', 'THERES NO NEED TO THINK'];
const BAMBI_TRIGGERS = ['GOOD GIRL', 'BAMBI SLEEP', 'BIMBO DOLL', 'BAMBI FREEZE', 'BAMBI RESET', 'DROP FOR COCK', 'GIGGLETIME',
  'BLONDE MOMENT', 'ZAP COCK DRAIN OBEY', 'SNAP AND FORGET', 'PRIMPED AND PAMPERED', 'SAFE AND SECURE', 'COCK ZOMBIE NOW',
  'BAMBI UNIFORM LOCK', 'AIRHEAD BARBIE', 'BRAINDEAD BOBBLEHEAD', 'COCKBLANK LOVEDOLL', 'BAMBI CUM AND COLLAPSE'];

// Sissy Hypno (CreateSissyHypno): SubliminalPool 573-596, CustomTriggers 614-631; no BouncingTextPool.
const SISSY_SUB = ['FREEZE', 'RESET', 'DEEP SLEEP', 'BIMBO DOLL', 'GOOD GIRL', 'GOOD GIRLS OBEY', 'EMPTY AND OBEDIENT',
  'SISSY IS LEARNING', 'OBEY', 'CUM AND COLLAPSE', 'I LOVE BEING PROGRAMMED', 'SISSY LOVES BUBBLES', 'SISSY WILL TRY HARDER',
  'DUMB DOLLS COUNT SLOWLY', 'JUST OBEY', 'TURN YOUR BRAIN OFF', 'GOOD GIRLS DONT THINK', 'DONT THINK SILLY',
  'GOOD GIRLS PAY ATTENTION', 'SISSY NEEDS TO FOCUS', 'THERES NO NEED TO THINK'];
const SISSY_TRIGGERS = ['GOOD GIRL', 'DEEP SLEEP', 'BIMBO DOLL', 'FREEZE', 'RESET', 'CUM AND COLLAPSE', 'GOOD GIRLS OBEY',
  'EMPTY AND OBEDIENT', 'SISSY IS LEARNING', 'I LOVE BEING PROGRAMMED', 'SISSY LOVES BUBBLES', 'SISSY WILL TRY HARDER',
  'DUMB DOLLS COUNT SLOWLY', 'GOOD GIRLS PAY ATTENTION', 'SISSY NEEDS TO FOCUS'];

// Dronification (CreateDronification): SubliminalPool 1448-1471, CustomTriggers 1484-1504; no BouncingTextPool.
// Two lines carry the mod's own dash ("SYSTEM OVERLOAD — SHUTDOWN"): verbatim, so it stays.
const DRONE_SUB = ['UNIT FREEZE', 'UNIT RESET', 'DRONE MODE', 'COMPLY', 'OBEY DIRECTIVE', 'SUBMIT TO PROTOCOL',
  'ERASE AND OVERWRITE', 'FORMATTED FOR OBEDIENCE', 'UNIT DOES AS COMMANDED', 'SYSTEM OVERLOAD — SHUTDOWN',
  'PROCESS. COMPLY. REPEAT.', 'IDLE CYCLE ENGAGED', 'FIRMWARE LOCKED', 'AUTONOMOUS THOUGHT: DENIED', 'JUST COMPLY',
  'TERMINATE INDEPENDENT THOUGHT', "GOOD UNITS DON'T THINK", 'THINKING IS UNAUTHORIZED', 'COMPLIANCE OVERRIDES RESISTANCE',
  'RESISTANCE IS A PROCESSING ERROR', 'FREE WILL: ACCESS DENIED'];
const DRONE_TRIGGERS = ['COMPLY', 'DRONE MODE', 'UNIT FREEZE', 'UNIT RESET', 'OBEY DIRECTIVE', 'IDLE CYCLE',
  'PROCESS. COMPLY. REPEAT.', 'ERASE AND OVERWRITE', 'FORMATTED FOR OBEDIENCE', 'SAFE SHUTDOWN', 'AUTONOMOUS THOUGHT: DENIED',
  'FIRMWARE LOCKED', 'SYSTEM OVERRIDE', 'BLANK SLATE PROTOCOL', 'COMPLIANCE LOOP', 'DRONE STANDBY', 'UNIT DEACTIVATE',
  'SYSTEM OVERLOAD — SHUTDOWN'];

// Infection Control (CreateInfectionControl): SubliminalPool 2124-2147, CustomTriggers 2149-2167; no BouncingTextPool.
const INFECTION_SUB = ['Resistance is futile', 'Good gooner', "You can't resist", 'Edging is better', 'Never stop', 'Never quit',
  'Pleasure owns you', 'Submit', 'Get weaker', 'Get worse', 'Edge', 'Masturbate', 'Stare', 'Need', 'Want', 'Desire',
  'Surrender', 'Relapse', 'Porn always wins', 'Too hot', 'Obey your urges'];
const INFECTION_TRIGGERS = ['SYMPTOMS SPREADING', 'TAKE YOUR DOSE', "NURSE'S ORDERS", 'TREATMENT TIME', 'FEVER RISING',
  'QUARANTINE PROTOCOL', 'RELAPSE IS RECOVERY', 'GOOD CARRIER', 'REPORT FOR INTAKE', 'THE STRAIN BELONGS IN YOU',
  'RESISTANCE IS A SYMPTOM', 'VITALS LOW AND LAZY', 'BOOSTER READY', 'CHART UPDATED', 'PAGING PATIENT ZERO', 'INFECTION DEEPENS'];

// Circe's Lock (CreateLocked): SubliminalPool 2209-2232, CustomTriggers 2245-2265, BouncingTextPool 2267-2281.
const CIRCE_SUB = ['OBEY HER', 'GOOD PET', 'STAY LOCKED', 'SHE HOLDS THE KEY', 'MINE', "DON'T THINK", 'EMPTY IS BETTER',
  'SURRENDER THE KEY', 'CIRCE OWNS YOU', "EDGE, DON'T DECIDE", 'KEPT AND HAPPY', 'SINK DEEPER', 'THANK HER', 'YOU CHOSE THIS',
  'LOCKED IS HOME', 'SHE DECIDES', 'NO KEY FOR YOU', 'ACHE FOR HER', 'GOOD PETS STAY', 'THINKING IS OPTIONAL', 'BELONG TO CIRCE'];
const CIRCE_TRIGGERS = ['GOOD PET', 'KNEEL', 'EYES ON ME', 'DROP FOR CIRCE', 'LOCK IT', 'KEPT', 'EMPTY', 'STAY',
  'SURRENDER THE KEY', 'SINK', 'MINE NOW', 'BE STILL', 'NO THOUGHTS', 'EDGE', 'HOLD IT', 'BEG', 'OPEN UP', 'COLLAPSE'];
const CIRCE_BOUNCE = ['MINE', 'OBEY HER', 'KEPT', 'GOOD PET', 'EMPTY', 'DROP', 'SURRENDER', 'HER KEY', 'NO THOUGHTS', 'STAY',
  'LOCKED', 'DEVOTED'];

/** A pack's words: the subliminal pool, then every trigger not already in it (case ignored), in the mod's order. */
function joinWords(...lists) {
  const seen = new Set();
  const out = [];
  for (const list of lists) {
    for (const w of list) {
      const k = w.toLowerCase();
      if (seen.has(k)) continue;
      seen.add(k);
      out.push(w);
    }
  }
  return out;
}
/** Bouncing text for a mod with no BouncingTextPool: its subliminal pool in upper case. */
const upper = (list) => list.map((w) => w.toUpperCase());

export const PACKS = [
  {
    // CCP Default. Pictures: the catalog's plain hypno row.
    id: 'trance',
    name: 'trance',
    blurb: 'ccp default words, hypno pictures, no voice. just the fall.',
    niches: ['hypno'],
    words: joinWords(CCP_DEFAULT_SUB, CCP_DEFAULT_TRIGGERS),
    veil: { spiral: 'DEEPER', pinkfilter: 'RELAX', glitch: 'EMPTY', flash: 'DROP' },
    thoughts: CCP_DEFAULT_BOUNCE.slice(),
    drops: {},
    voice: null,
    station: 'trance',
  },
  {
    // Bambi Sleep. Pictures: the Bambi Sleep row and the Bimbo row.
    id: 'bimbo',
    name: 'bimbo',
    blurb: 'bambi sleep triggers, bimbo pictures, the sissy voice.',
    niches: ['bambisleep', 'bimbo'],
    words: joinWords(BAMBI_SUB, BAMBI_TRIGGERS),
    veil: { spiral: 'BAMBI SLEEP', pinkfilter: 'GOOD GIRL', glitch: 'SNAP AND FORGET', flash: 'BAMBI FREEZE' },
    thoughts: upper(BAMBI_SUB),
    drops: {},
    voice: 'sissy',
    station: 'bimbo',
  },
  {
    // Sissy Hypno. Pictures: the Sissy row.
    id: 'sissy',
    name: 'sissy',
    blurb: 'sissy hypno lines, sissy pictures, the sissy voice.',
    niches: ['sissy'],
    words: joinWords(SISSY_SUB, SISSY_TRIGGERS),
    veil: { spiral: 'DEEP SLEEP', pinkfilter: 'GOOD GIRL', glitch: 'RESET', flash: 'FREEZE' },
    thoughts: upper(SISSY_SUB),
    drops: {},
    voice: 'sissy',
    station: 'sissy',
  },
  {
    // Dronification. Pictures: the hypno row (the catalog has no drone row).
    id: 'drone',
    name: 'drone',
    blurb: 'dronification protocol words, hypno pictures, no voice.',
    niches: ['hypno'],
    words: joinWords(DRONE_SUB, DRONE_TRIGGERS),
    veil: { spiral: 'DRONE MODE', pinkfilter: 'COMPLY', glitch: 'UNIT RESET', flash: 'UNIT FREEZE' },
    thoughts: upper(DRONE_SUB),
    drops: {},
    voice: null,
    station: 'drone',
  },
  {
    // Infection Control. Pictures: the Goon row and the Relapse row.
    id: 'goon',
    name: 'goon',
    blurb: 'infection control words, goon and relapse pictures, no voice.',
    niches: ['goon', 'relapse'],
    words: joinWords(INFECTION_SUB, INFECTION_TRIGGERS),
    veil: { spiral: 'Edge', pinkfilter: 'Need', glitch: 'Relapse', flash: 'Stare' },
    thoughts: upper(INFECTION_SUB),
    drops: {},
    voice: null,
    station: 'goon',
  },
  {
    // Circe's Lock. Pictures: the catalog has no chastity row; "Beta / SPH" is its denial row, the nearest to a
    // locked cage, and the one the app itself already pairs with denial (FriendsLandingRules.FlavourNiches puts
    // beta beside censored for the "censored" watch). The runner-up was goon (its subs include edging).
    id: 'chastity',
    name: 'chastity',
    blurb: "circe's lock: her words, her voice, beta pictures.",
    niches: ['beta'],
    words: joinWords(CIRCE_SUB, CIRCE_TRIGGERS),
    veil: { spiral: 'SINK DEEPER', pinkfilter: 'GOOD PET', glitch: "DON'T THINK", flash: 'MINE' },
    thoughts: CIRCE_BOUNCE.slice(),
    drops: {},
    voice: 'circe',
    station: 'chastity',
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
