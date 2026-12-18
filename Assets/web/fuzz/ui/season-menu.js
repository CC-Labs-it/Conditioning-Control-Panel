/* ui/season-menu.js - Christmas on the opening menu (lane TC-MENU, owner 2026-12-17: "do we have some christmas spirit on
 * the opening menu"). main.js loads this file ONLY in season (sim/season.js isChristmas, asked when the menu opens), so off
 * season the menu is what it always was: no element, no timer, no download.
 *
 * Two things, nothing else (no fairy lights, they are bought in a run; no Santa hat, the mascot is not on the menu; no words,
 * no sound, no new picture, no request beyond these files):
 *   falling snow  the update's own falling snow (ui/season-snow.js mountMenuSnow), in the menu's layer over the paper and
 *                 the spiral, under the stickers, the logo and the rows, taking no presses. It starts with the menu and on
 *                 every return from a visit, and stops when the menu hides for the Expo and when the menu is gone
 *                 (ui/main-menu.js wear()).
 *   the logo      the two candy canes and the mistletoe of the run's dressing, the same drawings loaded the same way as
 *                 ui/season-dress.js (DRESS_SPOTS): a cane hooked over each end of the logo, the sprig hanging over its
 *                 middle. They sit in a box that takes over the logo's motion, so they pop in, wiggle and leave with it
 *                 (and only fade with it under Gentle and reduced motion). Sized in percent of the logo, so they follow it
 *                 from a 390 px phone to a wide desktop; they stay inside the logo's own height, clear of the rows, the
 *                 version chip and the small edition's tag under the title. */

import { DRESS_SPOTS } from './season-dress.js';
import { mountMenuSnow } from './season-snow.js';

const ART = Object.fromEntries(DRESS_SPOTS.map((s) => [s.id, s.art]));
/** The pieces on the logo, the same art as the run's dressing. */
export const MENU_DRESS = Object.freeze([
  Object.freeze({ id: 'cane-left', art: ART['cane-left'] }),
  Object.freeze({ id: 'cane-right', art: ART['cane-right'] }),
  Object.freeze({ id: 'mistletoe', art: ART.mistletoe }),
]);

/* Spots in percent of the logo box (the logo art is 904 x 240, its box 15:4). The left cane hooks over the tall T's top
   corner; the right one over the end of the sticker outline, which sits lower; the sprig hangs over the middle. */
export const MENU_DRESS_CSS = `
/* lane TC-MENU (ui/season-menu.js): the logo's Christmas dressing on the main menu, in season only */
#main-menu .tc-mlogo { position: relative; display: block; width: min(440px, 88%); aspect-ratio: 15 / 4; margin: 0 auto; zoom: var(--mm-k); animation: mm-wig 4.6s ease-in-out infinite; }
#main-menu .tc-mlogo > .mm-logo { width: 100%; height: 100%; margin: 0; zoom: 1; animation: none; }
#main-menu .tc-mdress { position: absolute; z-index: 1; display: block; margin: 0; padding: 0; border: 0; max-width: none; pointer-events: none; user-select: none; -webkit-user-select: none; -webkit-user-drag: none; }
#main-menu .tc-mdress[data-dress^="cane"] { width: 8.6%; height: auto; aspect-ratio: 26 / 50; }
#main-menu .tc-mdress[data-dress="cane-left"] { left: -5.4%; top: -6%; }
#main-menu .tc-mdress[data-dress="cane-right"] { right: -5.6%; top: 19%; transform: scaleX(-1); }
#main-menu .tc-mdress[data-dress="mistletoe"] { left: 50%; bottom: 86%; width: 12.4%; height: auto; aspect-ratio: 60 / 50; transform: translateX(-50%); }
@media (prefers-reduced-motion: reduce) { #main-menu .tc-mlogo { animation: none !important; } }
body.gentle #main-menu .tc-mlogo { animation: none !important; }
`;

/**
 * Dresses an open menu (ui/main-menu.js openMainMenu's answer). gentle(): the game's gentle visuals, for the snow. Answers
 * { box, pieces } once the menu took it, or null (no document, or the menu already closed).
 */
export function dressMenu({ menu, doc = globalThis.document, win = doc?.defaultView, gentle = () => false } = {}) {
  if (!doc?.body || !menu?.open || !menu.el?.isConnected) return null;
  if (!doc.getElementById('tc-mdress-css')) {
    const style = doc.createElement('style');
    style.id = 'tc-mdress-css';
    style.textContent = MENU_DRESS_CSS;
    doc.head.appendChild(style);
  }
  const box = doc.createElement('span');
  box.className = 'tc-mlogo';
  const pieces = MENU_DRESS.map((spot) => {
    const img = doc.createElement('img');
    img.className = 'tc-mdress';
    img.dataset.dress = spot.id;
    img.alt = '';
    img.setAttribute('aria-hidden', 'true');
    img.draggable = false;
    img.decoding = 'async';
    img.src = spot.art;
    box.appendChild(img);
    return img;
  });
  const root = menu.el;
  const layer = () => mountMenuSnow({ doc, win, host: root, before: root.querySelector('.mm-flock'), z: 1, gentle })?.stop;
  return menu.wear({ box, layer }) ? { box, pieces } : null;
}
