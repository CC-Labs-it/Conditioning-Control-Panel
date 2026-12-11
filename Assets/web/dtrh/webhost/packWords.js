/* ============================================================================
 * webhost/packWords.js - which recorded clip speaks which word, per niche pack
 * (VR wave 10, lane S).
 *
 * When a subliminal word flashes (engine/bubbles.js flashWords, and the veil
 * crossings' flashDrop), the game plays SUBLIMINAL_DROPS[slug(word)] from
 * assets/bubbles/drops/. In web mode webhost/packSound.js fills that same table
 * from the map below for the pack in force, so a pack's word is spoken by a
 * RECORDED clip of exactly that phrase, or not at all. Never synthetic speech.
 *
 * Who may speak for whom (Services/ModAudioPolicy.cs and the owner's rule):
 *   bimbo, sissy   the recorded Bambi trigger phrases, Resources/sub_audio/
 *                  (allowed for the Bambi Sleep and Sissy Hypno mods only)
 *   trance, chastity  the nine neutral Circe words, Resources/Audio/backroom/words/
 *                  (words.json; the clips CCP Default and Circe's Lock may use)
 *   drone, goon    none: their words flash silently
 *
 * Each list below is every phrase of the pack's source mod (Models/BuiltInMods.cs,
 * the same lists lane P copies into webhost/packs.js) that has a clip of exactly
 * that phrase; a clip of a different phrase never stands in ("FREEZE" is not
 * "BAMBI FREEZE"). The clips are copies with their tags stripped, under
 * assets/packs/<pack id>/words/<file>, named by the phrase's slug. Keys are the
 * phrase key: lower case, apostrophes dropped, every other run of non-letters a
 * single space (so "DON'T THINK" and "dont think" meet).
 *
 * Only ever imported by webhost/packSound.js and its tests, so the desktop app
 * never runs a line of it.
 * ==========================================================================*/

export const WORD_CLIPS = Object.freeze({
  // CCP Default: SubliminalPool (BuiltInMods.cs:1099) and CustomTriggers (:1122); the Circe words.
  trance: Object.freeze({
    relax: 'relax.mp3',
    deeper: 'deeper.mp3',
    obey: 'obey.mp3',
    empty: 'empty.mp3',
    drop: 'drop.mp3',
  }),
  // Bambi Sleep: SubliminalPool (BuiltInMods.cs:65), whose 21 phrases are the 21 sub_audio files, and
  // CustomTriggers (:99), whose phrases with a clip are all in the pool too.
  bimbo: Object.freeze({
    'bambi freeze': 'bambi-freeze.mp3',
    'bambi reset': 'bambi-reset.mp3',
    'bambi sleep': 'bambi-sleep.mp3',
    'bimbo doll': 'bimbo-doll.mp3',
    'good girl': 'good-girl.mp3',
    'drop for cock': 'drop-for-cock.mp3',
    'snap and forget': 'snap-and-forget.mp3',
    'primped and pampered': 'primped-and-pampered.mp3',
    'bambi does as shes told': 'bambi-does-as-shes-told.mp3',
    'bambi cum and collapse': 'bambi-cum-and-collapse.mp3',
    'zap cock drain obey': 'zap-cock-drain-obey.mp3',
    giggletime: 'giggletime.mp3',
    'bambi uniform lock': 'bambi-uniform-lock.mp3',
    'cock zombie now': 'cock-zombie-now.mp3',
    'just obey': 'just-obey.mp3',
    'turn your brain off': 'turn-your-brain-off.mp3',
    'good girls dont think': 'good-girls-dont-think.mp3',
    'dont think silly': 'dont-think-silly.mp3',
    'cock turns my brain off': 'cock-turns-my-brain-off.mp3',
    'i cant resist my triggers': 'i-cant-resist-my-triggers.mp3',
    'theres no need to think': 'theres-no-need-to-think.mp3',
  }),
  // Sissy Hypno: SubliminalPool (BuiltInMods.cs:573) and CustomTriggers (:614); the seven pool phrases that
  // are also sub_audio phrases.
  sissy: Object.freeze({
    'bimbo doll': 'bimbo-doll.mp3',
    'good girl': 'good-girl.mp3',
    'just obey': 'just-obey.mp3',
    'turn your brain off': 'turn-your-brain-off.mp3',
    'good girls dont think': 'good-girls-dont-think.mp3',
    'dont think silly': 'dont-think-silly.mp3',
    'theres no need to think': 'theres-no-need-to-think.mp3',
  }),
  // Dronification (BuiltInMods.cs:1448, :1484): no recorded clip may speak for it.
  drone: Object.freeze({}),
  // Infection Control (BuiltInMods.cs:2124, :2149): no recorded clip may speak for it.
  goon: Object.freeze({}),
  // Circe's Lock: CustomTriggers (BuiltInMods.cs:2245) "EMPTY" and "SINK"; no SubliminalPool phrase (:2209) is a
  // Circe word on its own ("SINK DEEPER" is not "sink").
  chastity: Object.freeze({
    empty: 'empty.mp3',
    sink: 'sink.mp3',
  }),
});

/** The phrase key: lower case, apostrophes dropped, every other run of non-letters and non-digits one space. */
export function phraseKey(word) {
  return String(word == null ? '' : word).toLowerCase()
    .replace(/['’]/g, '')
    .replace(/[^a-z0-9]+/g, ' ')
    .trim();
}

/** engine/bubbles.js's own slug for SUBLIMINAL_DROPS (lowercase, runs of non-alphanumerics '_', trimmed). */
export function dropSlug(word) {
  return String(word).toLowerCase().replace(/[^a-z0-9]+/g, '_').replace(/^_|_$/g, '');
}

/** Where a pack's word clip lives, relative to the dtrh folder. */
export function wordClipPath(packId, file) {
  return `assets/packs/${packId}/words/${file}`;
}

/** The same file as engine/bubbles.js reaches it: its DROP_BASE is assets/bubbles/drops/. */
const FROM_DROPS = '../../';

/** Every word the pack flashes: its words and its four veil words. */
export function packWordsOf(pack) {
  const out = [];
  if (!pack) return out;
  for (const w of Array.isArray(pack.words) ? pack.words : []) out.push(w);
  if (pack.veil && typeof pack.veil === 'object') for (const w of Object.values(pack.veil)) out.push(w);
  return out.filter((w) => typeof w === 'string' && w.trim());
}

/**
 * The SUBLIMINAL_DROPS entries for one pack: { [dropSlug(word)]: path from assets/bubbles/drops/ }, one per word of
 * the pack that has a clip of exactly that phrase. A pack id with no row gets none.
 */
export function dropsForPack(pack) {
  const row = pack && Object.prototype.hasOwnProperty.call(WORD_CLIPS, pack.id) ? WORD_CLIPS[pack.id] : null;
  const out = {};
  if (!row) return out;
  for (const w of packWordsOf(pack)) {
    const file = row[phraseKey(w)];
    if (file) out[dropSlug(w)] = FROM_DROPS + wordClipPath(pack.id, file).slice('assets/'.length);
  }
  return out;
}
