/* ============================================================================
 * dome/cut/score/tally.js - what a Play run hit and what it let pass (lane
 * SCORE, pass 15). Pure: it hears the cut contract's events and nothing else.
 *
 * A target is dealt once it is resolved: shot (a hit) or gone unshot. Hits are
 * a bubble popped by a shot ('pop' by 'shot'), a card shot ('cut', a flash
 * bubble's thrown cards included) and a word shot ('wordcut', once per word).
 * Pass 31 (lane RULES): a bubble or a card the player destroyed with a power-up
 * is a hit too (by 'still', 'chain', 'pierce' or 'laser'); before, those
 * counted neither way, so the accuracy of a run that used them was too low.
 * Gone unshot: a bubble that popped itself at the edge ('pop' by 'edge'), a
 * card that passed ('miss') and a word that melted ('wordpass'). What is still
 * in the air when the run ends counts neither way. Only while a Play run plays
 * (recordable, phase 'play'); a new track starts the count again.
 *
 *   const tally = createTally(cut);   tally.read() -> { hits, dealt, passed }   tally.dispose()
 * ==========================================================================*/

import { recordable } from './records.js';

/** What a 'pop' or a 'cut' was destroyed by when the player did it (a shot or a power-up); 'cut' may carry none. */
export const PLAYER_BY = Object.freeze(['shot', 'still', 'chain', 'pierce', 'laser']);
const byPlayer = (by) => PLAYER_BY.includes(by);

export function createTally(cut) {
  const T = { hits: 0, passed: 0 };
  const words = new Set();
  const live = () => cut.phase === 'play' && recordable(cut);
  const reset = () => { T.hits = 0; T.passed = 0; words.clear(); };
  const offs = [
    cut.on('track', reset),
    cut.on('pop', (e) => { if (!live() || !e) return; if (byPlayer(e.by)) T.hits++; else if (e.by === 'edge') T.passed++; }),
    cut.on('cut', (e) => { if (live() && e && (e.by == null || byPlayer(e.by))) T.hits++; }),
    cut.on('wordcut', (e) => {
      if (!live() || !e) return;
      const id = String(e.id != null ? e.id : e.text);
      if (!words.has(id)) { words.add(id); T.hits++; }
    }),
    cut.on('miss', () => { if (live()) T.passed++; }),
    cut.on('wordpass', (e) => { if (live() && !(e && words.has(String(e.id)))) T.passed++; }),
  ];
  return {
    read: () => ({ hits: T.hits, passed: T.passed, dealt: T.hits + T.passed }),
    reset,
    dispose() { for (const off of offs) { try { off(); } catch (e) { /* ignore */ } } },
  };
}
