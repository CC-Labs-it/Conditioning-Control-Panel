/* ============================================================================
 * engine/xr/ui/words.js - the headset's words for a mouse gesture (VR wave 12,
 * lane A).
 *
 * The game's copy (game/catalog.js, game/warren.js, game/happyPath.js and the
 * rest) is written for a mouse: "right-click · the ripple", "a quick click",
 * "from your cursor". In the headset there is no mouse: the trigger is the
 * press (domPointer.js), the grip or the lower face button is the ripple
 * (engine/xr/hands/ripple.js), and the controller's ray is the cursor. An admin
 * on a Quest 3S read "right-click" on the ripple's tutorial card and could not
 * do it.
 *
 * headsetWords(text) rewrites those words where the HEADSET draws a line of
 * copy (game/xrVoice.js cards, game/xrHud.js announcer and toasts,
 * game/xrWarren.js how-to-play rules and hint). The copy itself is never
 * changed, so the desktop app and the flat page keep their words; this file is
 * only ever imported by headset modules. Case follows the original word
 * (RIGHT-CLICK -> GRIP, Right-click -> Grip). Pure; node tested.
 * ==========================================================================*/

/** What each gesture is called in the headset. */
export const HEADSET_GESTURE = Object.freeze({ press: 'trigger', ripple: 'grip', pointer: 'ray', device: 'controller' });

// Order matters: whole phrases first, then the plain words. Each entry: [pattern, replacement].
const RULES = [
  [/\bright[- ]?click (the|a|an)\b/gi, (m, art) => `squeeze grip at ${art}`],
  [/\bright[- ]?click(?:ing|ed|s)?\b/gi, 'grip'],
  [/\bleft[- ]?click(?:ing|ed|s)?\b/gi, 'trigger'],
  [/\bclick and hold\b/gi, 'holding the trigger'],
  [/\bpress[- ]and[- ]drag\b/gi, 'hold the trigger and sweep'],
  [/\b(a|one|each) (quick )?click\b/gi, (m, a, q) => `${a} ${q || ''}trigger pull`],
  [/\bclicked\b/gi, 'triggered'],
  [/\bclicking\b/gi, 'triggering'],
  [/\bclick\b/gi, 'trigger'],
  [/\bcursor\b/gi, 'ray'],
  [/\bmouse\b/gi, 'controller'],
];

/** The replacement in the case of the word it replaces: all caps, a capital first letter, or as written. */
export function matchCase(src, rep) {
  const s = String(src || '');
  const letters = s.replace(/[^A-Za-z]/g, '');
  if (letters.length > 1 && letters === letters.toUpperCase()) return rep.toUpperCase();
  if (/^[A-Z]/.test(s)) return rep.charAt(0).toUpperCase() + rep.slice(1);
  return rep;
}

/** A line of the game's copy, with every mouse gesture named as the headset's. Non-strings pass through. */
export function headsetWords(text) {
  if (typeof text !== 'string' || !text) return text;
  let out = text;
  for (const [re, rep] of RULES) {
    out = out.replace(re, (...a) => matchCase(a[0], typeof rep === 'function' ? rep(...a) : rep));
  }
  return out;
}
