/* ============================================================================
 * webhost/packApply.js - puts the chosen niche pack's words and pictures in force.
 *
 * Lane P of wave 10 owns this file. webhost/host.js calls the three functions
 * below and their names and arguments are fixed (BRIEF-WAVE10.md):
 *
 *   installPacks({ record, post })  once, when the page says ready and before
 *                                   init goes out; also the place to listen for
 *                                   a later choice (packs.js onPack)
 *   packInit(init)                  the init message on its way out: return it,
 *                                   or a changed copy
 *   packRunConfig(runConfig)        a dealt run config on its way out: return
 *                                   it, or a changed copy (thoughtTexts lives here)
 *
 * WORDS. The pack's words, with the player's own custom words after them, are
 * what subliminal flashes, word cards and the four veil punch-throughs draw
 * from, through the one seam engine/settings.js keeps for this file
 * (setHostWords). The seam is set at install and again on every later choice,
 * so a choice made in the menu shows on the next word with no reload. The
 * desktop app never loads webhost/, so there the seam is never called and the
 * crafted word packs (WORD_PACKS, S.wordPack) rule exactly as before.
 *
 * BOUNCING TEXT. Every dealt run carries the pack in force at deal time as its
 * thoughtTexts (game/chaosRun.js reads them); a choice made mid-run shows from
 * the next run.
 *
 * PICTURES. A choice hands the pack's niche ids to the production host's
 * optional `setNiches(ids)` on window.__dtrhWebHostConfig (the website's
 * dtrh-vr-web-ext.js). That host stores them by the campus provider's own road
 * (`arc-web:niches`, written by the provider itself), drops the drawn set and,
 * only when the player has turned online pictures on, draws a new one and hands
 * it to the game as a later manifest through onManifest. Consent, the relay and
 * every door stay the host's: this file never touches the website's storage,
 * never fetches and never sees a picture address. Choices only: a boot with a
 * pack already chosen sends nothing, so a niche the player later picks in the
 * campus is not overwritten behind their back.
 * On the kit server (no production config) the pictures come from the owner's
 * installed app, which a pack cannot steer: the choice is recorded and that is all.
 * ==========================================================================*/

import { currentPack, onPack, packById } from './packs.js';
import { CONFIG_GLOBAL } from './config.js';

let rec = () => {};
let seam = null;            // engine/settings.js setHostWords, once loaded
let pendingWords = null;    // a pack chosen before the seam module answered
let offPack = null;
let installed = false;

/** The production host's niche door, or null (the kit, or a host without one). */
function nicheDoor() {
  try {
    const raw = typeof window !== 'undefined' ? window[CONFIG_GLOBAL] : null;
    return raw && typeof raw === 'object' && typeof raw.setNiches === 'function' ? raw.setNiches : null;
  } catch (e) { return null; }
}

/** The pack's niche ids as plain strings (the table's test pins them to the catalog, never empty). */
function nichesOf(pack) {
  return (pack && Array.isArray(pack.niches) ? pack.niches : []).filter((s) => typeof s === 'string' && s);
}

/** Puts a pack's words in force; before the seam module has loaded it is remembered and applied on load. */
function applyWords(pack) {
  if (!seam) { pendingWords = pack; return; }
  try { seam(pack); rec('pack-words', { id: pack.id, words: pack.words.length }); }
  catch (e) { rec('pack-words-failed', { id: pack.id, error: String(e && e.message || e) }); }
}

/** Hands a chosen pack's niches to the website's host; the kit only records the choice. */
function applyNiches(pack) {
  const ids = nichesOf(pack);
  const door = nicheDoor();
  if (!door) { rec('pack-niches', { id: pack.id, niches: ids, applied: false, why: 'kit: pictures come from the installed app' }); return; }
  try {
    Promise.resolve(door(ids.slice()))
      .then((echo) => rec('pack-niches', { id: pack.id, niches: ids, applied: true, stored: echo && Array.isArray(echo.value) ? echo.value : null }))
      .catch((e) => rec('pack-niches-failed', { id: pack.id, error: String(e && e.message || e) }));
  } catch (e) {
    rec('pack-niches-failed', { id: pack.id, error: String(e && e.message || e) });
  }
}

export function installPacks(ctx) {
  if (ctx && typeof ctx.record === 'function') rec = ctx.record;
  if (installed) return;
  installed = true;
  const pack = currentPack();
  rec('pack', { id: pack.id });
  applyWords(pack);
  // The seam lives in the engine, which this host shares a window with. It is imported on demand so a host test
  // pulls in nothing of the engine, and it resolves to the very module the game already runs.
  import('../engine/settings.js')
    .then((m) => {
      seam = typeof m.setHostWords === 'function' ? m.setHostWords : null;
      if (!seam) { rec('pack-words-failed', { error: 'no setHostWords seam' }); return; }
      const p = pendingWords;
      pendingWords = null;
      if (p) applyWords(p);
    })
    .catch((e) => rec('pack-words-failed', { error: String(e && e.message || e) }));
  offPack = onPack((p) => {
    const chosen = packById(p && p.id);
    rec('pack-chosen', { id: chosen.id });
    applyWords(chosen);
    applyNiches(chosen);
  });
}

export function packInit(init) { return init; }

export function packRunConfig(runConfig) {
  if (!runConfig || typeof runConfig !== 'object') return runConfig;
  const thoughts = currentPack().thoughts;
  if (!Array.isArray(thoughts) || !thoughts.length) return runConfig;
  return Object.assign({}, runConfig, { thoughtTexts: thoughts.slice() });
}

/** Tests only: forget the install so a fresh one can run. */
export function _resetPacksForTest() {
  if (offPack) { try { offPack(); } catch (e) { /* ignore */ } }
  offPack = null;
  installed = false;
  seam = null;
  pendingWords = null;
  rec = () => {};
}
