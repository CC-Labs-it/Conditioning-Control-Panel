/* ============================================================================
 * dome/presets/index.js - the niche preset in force, and every way it changes
 * (wave 5, lane P). The one writer of dome.preset and the one emitter of the
 * dome's 'preset' event (core/state.js has the contract).
 *
 *   const presets = await installPresets({ dome, switches })   before any lane
 *       mounts: resolves the input (core/input.js), sets dome.preset, registers
 *       the picker option `words` (preset | mine), hears the host bridge.
 *   presets.start()        after every lane mounted: emits 'preset' once with
 *                          { first: true, pick: false, by: <the source> }.
 *   presets.pick(id, by)   one pick (the card, the menu, a host message): stores
 *                          it under dome.preset.v1 (never DtRH's key), emits
 *                          'preset' with { first: false, pick: true, by } and
 *                          tells the host { type: 'dome-preset', id, by }.
 *   presets.step(dir)      the menu's Niche row: the next or previous preset is
 *                          shown at once and picked after STEP_SETTLE_S of quiet
 *                          (or at commit()), so walking past three presets asks
 *                          the picture pool for one niche change, not three.
 *   presets.openCard()     asks the headset card (dome/presets/card.js) to open.
 *
 * getPresets(dome) finds the api from any lane (the menu), mount order free.
 * ==========================================================================*/

import { resolveInput, readStored, foldHost, listenHost, hostBridge, PRESET_KEY, WORDS_CHOICES, WORDS_DEFAULT,
  OWN_WORDS_ROUTE, cleanPhrases } from '../core/input.js';
import { isPresetId, stepPresetId, presetList, PRESET_IDS } from './table.js';
import { domeHost } from '../core/webhost.js';
import { wordsOffer, pickValue } from '../core/mine.js';

export const STEP_SETTLE_S = 0.9;
export const OWN_WORDS_TIMEOUT_MS = 1500;

const registry = new WeakMap();
export function getPresets(dome) { return (dome && typeof dome === 'object' && registry.get(dome)) || null; }

/** The owner's active set from the kit route, or null (404, no server, a timeout). Never logged. */
export async function fetchOwnWords(fetchFn = (typeof fetch === 'function' ? fetch : null), timeoutMs = OWN_WORDS_TIMEOUT_MS, route = domeHost().wordsUrl) {
  // ship wave: the owner's own words exist only beside the kit server (core/webhost.js wordsUrl; null on the site)
  if (!fetchFn || !route) return null;
  try {
    const got = await Promise.race([
      (async () => {
        const r = await fetchFn(route, { cache: 'no-store' });
        if (!r || !r.ok) return null;
        const j = await r.json();
        return j && Array.isArray(j.phrases) ? cleanPhrases(j.phrases) : null;
      })(),
      new Promise((res) => setTimeout(() => res(null), timeoutMs)),
    ]);
    return got && got.length ? got : null;
  } catch (e) { return null; }
}

/**
 * installPresets({ dome, switches, search?, storage?, fetchFn?, bridge?, timers? }) -> Promise<api>
 * switches: dtrh/engine/xr/switches.js (option, optionValue, onOption). bridge: window.chrome.webview or a fake.
 */
export async function installPresets({ dome, switches, search = (typeof location !== 'undefined' ? location.search : ''),
  storage = (typeof localStorage !== 'undefined' ? localStorage : null), fetchFn = (typeof fetch === 'function' ? fetch : null),
  bridge = hostBridge(), setTimer = (f, ms) => setTimeout(f, ms), clearTimer = (id) => clearTimeout(id) } = {}) {
  if (!dome) throw new Error('presets: no dome');
  // lane MINE (pass 17): the owner's own active set is read at the start (counts decide the words row's default and
  // what it offers: my words when at least one phrase is on), never logged; the site has none (wordsUrl null)
  let ownWords = await fetchOwnWords(fetchFn);
  let ownAsked = true;
  const wordsFallback = ownWords && ownWords.length ? 'mine' : WORDS_DEFAULT;
  let wordsMode = switches ? switches.option('words', WORDS_CHOICES, wordsFallback, { label: 'words' }) : wordsFallback;
  let host = null;
  let picked = null;           // a pick made in this page, newest word until the host picks again
  let started = false;
  let pending = null, pendingTimer = null;
  let input = null;
  const offs = [];
  const cardWants = new Set();
  const counts = { picks: 0, emits: 0, hostMessages: 0, wordsChanges: 0, steps: 0, ownWordsReads: 0 };
  let wordsGen = 0;   // lane OWNLATE: bumped by every refreshOwnWords, so an older answer is not used

  function resolve() {
    input = resolveInput({ host, search, stored: readStored(storage), picked, wordsMode, ownWords });
    dome.preset = input.preset;
    return input;
  }
  function emit(meta) {
    counts.emits++;
    dome.emit('preset', dome.preset, meta);
  }

  resolve();
  const startedCard = input.card;

  function store(id) { try { if (storage) storage.setItem(PRESET_KEY, id); } catch (e) { /* private mode: the page keeps it */ } }

  function pick(id, by = 'menu') {
    if (!isPresetId(id)) return dome.preset;
    cancelPending();
    picked = id;
    store(id);
    resolve();
    counts.picks++;
    if (started) emit({ first: false, pick: true, by });
    if (hostLink && by !== 'host') hostLink.post({ type: 'dome-preset', id, by });
    return dome.preset;
  }

  function cancelPending() { if (pendingTimer != null) { clearTimer(pendingTimer); pendingTimer = null; } pending = null; }
  function commit() { if (pending) { const id = pending; cancelPending(); if (id !== dome.preset.id) pick(id, 'menu'); else pending = null; } }
  function step(dir) {
    counts.steps++;
    const from = pending || dome.preset.id;
    pending = stepPresetId(from, dir);
    if (pendingTimer != null) clearTimer(pendingTimer);
    pendingTimer = setTimer(() => { pendingTimer = null; commit(); }, STEP_SETTLE_S * 1000);
    return pending;
  }

  // ---- the host bridge (core/input.js has the message shape) ----
  const hostLink = listenHost({ bridge, onMessage: (msg) => {
    counts.hostMessages++;
    host = foldHost(host, msg);
    const hostPick = !!(host.dome && host.dome.preset && (msg.type === 'init' || (msg.dome && msg.dome.preset)));
    if (hostPick) { picked = null; cancelPending(); }
    resolve();
    if (!started) return;   // folded into the first emit
    emit({ first: false, pick: hostPick, by: 'host' });
  } });
  if (hostLink) offs.push(() => hostLink.dispose());

  // ---- the `words` option ----
  if (switches && typeof switches.onOption === 'function') {
    offs.push(switches.onOption('words', async (v) => {
      wordsMode = v;
      if (v === 'mine' && !ownAsked) { ownAsked = true; ownWords = await fetchOwnWords(fetchFn); }
      counts.wordsChanges++;
      resolve();
      if (started) emit({ first: false, pick: false, by: 'words' });
    }));
  }

  const api = {
    get preset() { return dome.preset; },
    get input() { return input; },
    /** True when the first entry should show the card: nothing chose a preset and nothing has been picked since. */
    get needCard() { return startedCard && picked == null && !(host && host.dome && host.dome.preset); },
    get pending() { return pending; },
    get started() { return started; },
    list: presetList,
    ids: PRESET_IDS,
    start() {
      if (started) return;
      started = true;
      emit({ first: true, pick: false, by: input.sources.preset });
    },
    pick, step, commit,
    /** Lane MINE: the words row's state: { value, offer, own } (the phrase count only). value is what shows: a stored
     *  "mine" with no phrase on reads as the preset's words, as resolveInput then gives them. */
    words() {
      const offer = wordsOffer({ own: ownWords ? ownWords.length : 0, site: !domeHost().ownFiles });
      return { value: pickValue(wordsMode, offer), offer, own: ownWords ? ownWords.length : 0 };
    },
    /** Lane MINE: the player's words pick (preset | mine), saved on this headset through the `words` option, so every
     *  lane hears it as the 'preset' event (by: 'words'). Refused when not offered. */
    setWords(v) {
      const w = api.words();
      if (!w.offer.choices[v] || !w.offer.choices[v].on) return false;
      if (switches && typeof switches.setOption === 'function') { switches.setOption('words', v); return true; }
      if (switches && typeof switches.set === 'function') { switches.set('words', v); return true; }
      wordsMode = v; counts.wordsChanges++; resolve(); if (started) emit({ first: false, pick: false, by: 'words' });
      return true;
    },
    /**
     * Lane OWNLATE: read the player's own words again (core/webhost.js wordsUrl: the CCP app's bridge while it is on,
     * none on the website without it), as when the bridge comes on or goes after the start. The words row offers my
     * words by the new count, and a pick of my words takes effect (or falls back to the preset's words); every lane
     * hears a change as the 'preset' event (by: 'words'). Resolves { own } (the phrase count only), or { superseded }.
     */
    async refreshOwnWords() {
      const g = ++wordsGen;
      const next = await fetchOwnWords(fetchFn);
      if (g !== wordsGen) return { superseded: true };
      const was = ownWords ? ownWords.join('\n') : '';
      ownWords = next; ownAsked = true;
      if ((next ? next.join('\n') : '') !== was) {
        counts.ownWordsReads++;
        resolve();
        if (started) emit({ first: false, pick: false, by: 'words' });
      }
      return { own: ownWords ? ownWords.length : 0 };
    },
    /** The card (dome/presets/card.js) registers here; the menu's Niche row asks through openCard(). */
    onCardWanted(fn) { cardWants.add(fn); return () => cardWants.delete(fn); },
    openCard(why = 'menu') { commit(); let n = 0; for (const fn of cardWants) { try { fn(why); n++; } catch (e) { /* ignore */ } } return n > 0; },
    stats() {
      return { id: dome.preset.id, sources: { ...input.sources }, card: api.needCard, pending, words: dome.preset.words.length,
        wordsMode, ownWords: ownWords ? ownWords.length : null, niches: dome.preset.niches.slice(), host: !!hostLink, hostSeen: host ? host.seen : 0,
        assets: input.assets ? input.assets.length : null, ...counts };
    },
    dispose() {
      cancelPending();
      for (const off of offs) { try { off(); } catch (e) { /* ignore */ } }
      offs.length = 0;
      registry.delete(dome);
    },
  };
  registry.set(dome, api);
  return api;
}
