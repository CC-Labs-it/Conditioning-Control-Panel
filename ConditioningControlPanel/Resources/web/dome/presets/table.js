/* ============================================================================
 * dome/presets/table.js - the dome's seven niche presets (wave 5, lane P).
 *
 * The owner: "steal from the DTRH the whole niche preset system ... ideally we
 * pick a niche and we jump right in, having the correct subliminals, scroller
 * images/vids and colors/effects". His survey answer: DtRH's six packs PLUS
 * Censored. So six presets are DtRH's packs (dtrh/webhost/packs.js PACKS,
 * imported where they sit, never copied) with their ids, names, blurbs, words,
 * veil, bouncing text, voice and station as DtRH has them, each widened with:
 *
 *   palette  core/palette.js paletteFor(id), the colour contract (a pack carries
 *            no colour)
 *   niches   the pack's own Scrolller niches first, then the dome's wider list
 *            for variety (the director's proposal, which the owner saw and did
 *            not correct; wave 4 lane A found one or two niches repeat on a dome
 *            of 56 tiles)
 *
 * Censored is new and has no pack in DtRH: the CCP Default words and bouncing
 * text (the trance pack's, which are BuiltInMods.CCPDefault verbatim), no voice,
 * the trance station, and pictures from the censored, beta and hypno rows.
 *
 * Pure: no DOM, no three.js, so node tests import it bare. The resolved preset
 * the lanes read (dome.preset) is built by presetOf() below; its shape is the
 * contract written in BRIEF-W5.md and in core/state.js.
 * ==========================================================================*/

import { PACKS, packById } from '../../dtrh/webhost/packs.js';
import { paletteFor, PALETTE_ROLES } from '../core/palette.js';

export const DEFAULT_PRESET_ID = 'trance';
export const PRESET_IDS = Object.freeze(['trance', 'bimbo', 'sissy', 'drone', 'goon', 'chastity', 'censored']);

/** The dome's niches per preset (catalog ids of feed/niches.js NICHE_IDS), merged after each pack's own. */
export const DOME_NICHES = Object.freeze({
  trance: Object.freeze(['hypno', 'cosplay', 'amateur']),
  bimbo: Object.freeze(['bambisleep', 'bimbo', 'hypno']),
  sissy: Object.freeze(['sissy', 'beta', 'censored']),
  drone: Object.freeze(['hypno', 'censored', 'goon']),
  goon: Object.freeze(['goon', 'relapse', 'hentai']),
  chastity: Object.freeze(['beta', 'censored', 'relapse']),
  censored: Object.freeze(['censored', 'beta', 'hypno']),
});

/** Censored: the one preset DtRH has no pack for. Its words and bouncing text are CCP Default's (the trance pack's). */
function censoredPack() {
  const t = packById('trance');
  return {
    id: 'censored',
    name: 'censored',
    blurb: 'ccp default words, censored pictures, no voice. less to see.',
    niches: ['censored'],
    words: t.words.slice(),
    veil: { ...t.veil },
    thoughts: t.thoughts.slice(),
    drops: {},
    voice: null,
    station: 'trance',
  };
}

const unique = (list) => { const out = []; for (const x of list) if (typeof x === 'string' && x && !out.includes(x)) out.push(x); return out; };
const freezeList = (list) => Object.freeze(list.slice());

/** The DtRH pack (or Censored) behind a preset id; an unknown id gets the default's. */
export function packFor(id) {
  if (id === 'censored') return censoredPack();
  const p = PACKS.find((x) => x.id === id);
  return p || packById(DEFAULT_PRESET_ID);
}

export const isPresetId = (id) => typeof id === 'string' && PRESET_IDS.includes(id);

/**
 * presetOf(id, over?) -> the frozen preset object the lanes read (dome.preset):
 *   { id, name, blurb, niches, words, veil: { spiral, pinkfilter, glitch, flash }, voice, station, palette,
 *     bouncing }
 * `over` (all optional) replaces parts after the table: { niches, words, bouncing, palette (partial roles), voice,
 * station } - core/input.js hands in what the host message, the address and the words option resolved. `bouncing`
 * (the pack's thoughts) is an addition to the contract's shape; nobody is required to read it.
 */
export function presetOf(id, over = {}) {
  const key = isPresetId(id) ? id : DEFAULT_PRESET_ID;
  const pack = packFor(key);
  const o = over || {};
  const basePal = paletteFor(key);
  const palette = {};
  for (const r of PALETTE_ROLES) palette[r] = (o.palette && typeof o.palette[r] === 'string') ? o.palette[r] : basePal[r];
  const niches = Array.isArray(o.niches) && o.niches.length ? unique(o.niches) : unique([...(pack.niches || []), ...(DOME_NICHES[key] || [])]);
  const words = Array.isArray(o.words) && o.words.length ? o.words : pack.words;
  const bouncing = Array.isArray(o.bouncing) && o.bouncing.length ? o.bouncing : (pack.thoughts || []);
  const voice = o.voice !== undefined ? (o.voice === 'sissy' || o.voice === 'circe' ? o.voice : null) : (pack.voice || null);
  const station = o.station !== undefined ? (typeof o.station === 'string' && o.station ? o.station : null) : (pack.station || null);
  return Object.freeze({
    id: key,
    name: String(pack.name || key),
    blurb: String(pack.blurb || ''),
    niches: freezeList(niches),
    words: freezeList(words),
    veil: Object.freeze({ spiral: pack.veil.spiral, pinkfilter: pack.veil.pinkfilter, glitch: pack.veil.glitch, flash: pack.veil.flash }),
    voice,
    station,
    palette: Object.freeze(palette),
    bouncing: freezeList(bouncing),
  });
}

/** The seven, in card order, as the niche card wants them: [{ id, name, blurb }]. */
export function presetList() {
  return PRESET_IDS.map((id) => { const p = packFor(id); return { id, name: p.name, blurb: p.blurb }; });
}

/** The preset id one step from `id` in card order (dir +1 | -1), wrapping. */
export function stepPresetId(id, dir) {
  const i = Math.max(0, PRESET_IDS.indexOf(id));
  const n = PRESET_IDS.length;
  return PRESET_IDS[(((i + (dir < 0 ? -1 : 1)) % n) + n) % n];
}
