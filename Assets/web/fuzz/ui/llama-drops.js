/* ui/llama-drops.js - llamas for a player who missed the opening ones (owner 2026-11-30, handoff-1129/tc-phone-cockpit/llamas):
 *
 *   golden llama  after GOLD_LLAMA_AFTER_MS of play, and only while the herd is below the Expo number, one Golden Button
 *                 in GOLD_LLAMA_CHANCE is a gold llama. It is the same button in every way (place, path, stay, catch, the
 *                 prize and its pay: ui/unlocks/basics/side.js); catching it also finds a llama. Owner pick: "The llama and
 *                 the gold".
 *   shop llama    a minuscule llama in the shop's corner, there from the first second. A tap finds one llama, once per save
 *                 (life), and shows the owner's line. Then it is gone.
 *
 * A found llama is never a named one picked here: the herd is a count (life.llamas) and its names follow herd order
 * (data/content/llamas.js herdRoster), so the next llama to join is always the next missing one in that order, the same
 * llama the contract's opt-out would have added. Nothing is spoiled and nothing is counted twice.
 * The roll reads the run's own seed (run.seed) hashed with the run clock, so it never draws from ctx.rng: the prize rolls,
 * every harness and every Journey pin see the same numbers as before. Pure rules first, so tests need no page. */

import { TRANSMISSION_AT_LLAMAS } from '../data/editions.js';
import { FATE_BY_ID } from '../data/fate.js';
import { PEN_MAX, llamaSvg } from './llama-pen.js';

/** The golden llama: after this much play (the run clock: pause and suspend do not count), one gold in this many. */
export const GOLD_LLAMA_AFTER_MS = 20 * 60000;
export const GOLD_LLAMA_CHANCE = 0.25;

/** APPROVED AND FROZEN (owner 2026-11-30): the shop llama's line, character for character. */
export const SHOP_LLAMA_LINE = 'Exhibitor badge 0041. Lost, apparently.';
/** Where the shop llama's "found" mark lives: the life save's store (sim/save.js keeps any object there). */
export const SHOP_LLAMA_KEY = 'llama_drops';
export const SHOP_LLAMA_SAY_MS = 4200;

/** The herd that gets a player to the Expo here. Full: the Panel's own number (data/fate.js HERD_SETS llama, 12), the
 *  ending whose wormhole is the Expo's door. Small (the Expo is cut, the pen, the hunt and the transmission stay): the
 *  number that opens the transmission card (data/editions.js TRANSMISSION_AT_LLAMAS, 4). */
export const expoHerd = (ed) => (ed?.edition === 'small' ? TRANSMISSION_AT_LLAMAS : FATE_BY_ID.llama?.herd || PEN_MAX);

/** May a Golden Button be a llama now? Past the play time and below the Expo number. */
export const goldLlamaOpen = ({ clock = 0, herd = 0, ed = null } = {}) =>
  (Number(clock) || 0) >= GOLD_LLAMA_AFTER_MS && (Number(herd) || 0) < Math.min(PEN_MAX, expoHerd(ed));

/** One number in [0, 1) from the run's seed and the second of the run clock the button set off in. Same inputs, same
 *  number, so a reload replays the same answer. */
export function goldLlamaRoll(seed, clock) {
  let h = (Math.floor(Number(seed) || 0) ^ Math.imul(Math.floor((Number(clock) || 0) / 1000) + 1, 0x9e3779b1)) >>> 0;
  h = Math.imul(h ^ (h >>> 16), 0x85ebca6b) >>> 0;
  h = Math.imul(h ^ (h >>> 13), 0xc2b2ae35) >>> 0;
  return ((h ^ (h >>> 16)) >>> 0) / 4294967296;
}

/** Is this Golden Button a llama? run = { clock, herd, seed }. */
export const isGoldLlama = (run, ed = null) =>
  goldLlamaOpen({ clock: run?.clock, herd: run?.herd, ed }) && goldLlamaRoll(run?.seed, run?.clock) < GOLD_LLAMA_CHANCE;

/** The found-llama path for llamas found during a run: one more in the herd, never past the pen. Answers the new herd,
 *  or 0 when the pen was already full (nothing changes). */
export function findLlama(life) {
  if (!life) return 0;
  const n = Math.floor(Number(life.llamas) || 3);
  if (n >= PEN_MAX) return 0;
  life.llamas = n + 1;
  return life.llamas;
}

/** The shop llama is still waiting (never found on this save). */
export const shopLlamaWaiting = (life) => !life?.store?.[SHOP_LLAMA_KEY]?.badge;

/** Tap on the shop llama: marks it found (once per life) and finds a llama. Answers the new herd, 0 when the pen was
 *  full, or -1 when it was already found. */
export function claimShopLlama(life) {
  if (!life || !shopLlamaWaiting(life)) return -1;
  life.store ||= {};
  life.store[SHOP_LLAMA_KEY] = { ...(life.store[SHOP_LLAMA_KEY] || {}), badge: 1 };
  return findLlama(life);
}

/** The gold llama for the Golden Button's face: the pen's own drawing in gold. */
export const GOLD_LLAMA_COLORS = Object.freeze({ ink: '#7a5200', fleece: '#f6cf3a' });
export const goldLlamaSvg = () => llamaSvg(null, GOLD_LLAMA_COLORS);

const CSS = `
.tc-badge { position: absolute; z-index: 3; width: 44px; height: 44px; padding: 0; margin: 0; border: 0; background: none;
  display: grid; place-items: center; cursor: default; pointer-events: auto; -webkit-tap-highlight-color: transparent; opacity: .72; }
.tc-badge svg { width: 11px; height: 12px; pointer-events: none; }
.tc-badge .lp-drop { display: none; }
#shop > .tc-badge { top: 0; right: 0; }
#phone-sheet .ps-head { position: relative; }
#phone-sheet .ps-head > .tc-badge { position: relative; flex: none; margin-left: auto; margin-right: -6px; }
html:not([data-phone-sheet=shop]) #phone-sheet .ps-head > .tc-badge { display: none; }
html[data-phone-shell] #shop > .tc-badge { display: none; }
.tc-badge-say { position: absolute; z-index: 90; pointer-events: none; white-space: nowrap; }
`;

/** Mounts the shop llama in the shop's corner: the desktop shop (#shop) and the phone Shop sheet's head (#phone-sheet:
 *  only while the Shop tab is open). Gone at once on a save that found it. onFind(herd) runs after the tap. */
export function mountShopLlama({ doc = document, life, onFind = () => {}, gentle = () => false } = {}) {
  for (const b of doc.querySelectorAll('.tc-badge, .tc-badge-say')) b.remove();
  if (!shopLlamaWaiting(life)) return null;
  if (!doc.getElementById('tc-badge-css')) {
    const st = doc.createElement('style'); st.id = 'tc-badge-css'; st.textContent = CSS; doc.head.appendChild(st);
  }
  const hosts = [doc.getElementById('shop'), doc.querySelector('#phone-sheet .ps-head')].filter(Boolean);
  const made = hosts.map((host) => {
    const b = doc.createElement('button');
    b.type = 'button';
    b.className = 'tc-badge';
    b.innerHTML = llamaSvg();
    /* No name yet (no new words without the owner): a pointer secret, out of the tab order, like the contract's eggs.
     * Two drafts wait in the notes. */
    b.setAttribute('aria-hidden', 'true');
    b.tabIndex = -1;
    const x = host.querySelector(':scope > .ps-x');
    if (x) host.insertBefore(b, x); else host.appendChild(b);
    b.addEventListener('click', (e) => { e.stopPropagation(); find(b); });
    return b;
  });
  function find(at) {
    const r = at.getBoundingClientRect();
    const herd = claimShopLlama(life);
    for (const b of made) b.remove();
    if (herd < 0) return;
    const say = doc.createElement('div');
    say.className = 'toast tc-badge-say';
    say.setAttribute('role', 'status');
    say.textContent = SHOP_LLAMA_LINE;
    (doc.getElementById('world') || doc.body).appendChild(say);
    const vw = doc.documentElement.clientWidth || 9999;
    say.style.top = `${Math.round(r.bottom + 2)}px`;
    say.style.left = `${Math.round(Math.max(8, Math.min(r.right - say.offsetWidth, vw - say.offsetWidth - 8)))}px`;
    const keys = gentle() ? [{ opacity: 0 }, { opacity: 1, offset: 0.2 }, { opacity: 1, offset: 0.85 }, { opacity: 0 }]
      : [{ opacity: 0 }, { opacity: 1, offset: 0.08 }, { opacity: 1, offset: 0.88 }, { opacity: 0 }];
    const a = say.animate?.(keys, { duration: SHOP_LLAMA_SAY_MS, fill: 'both' });
    if (a?.finished) a.finished.then(() => say.remove(), () => say.remove());
    else setTimeout(() => say.remove(), SHOP_LLAMA_SAY_MS);
    onFind(herd);
  }
  return { els: made, find: () => made[0] && find(made[0]) };
}
