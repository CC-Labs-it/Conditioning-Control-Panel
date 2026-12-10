/* ============================================================================
 * dome/cut/take/over.js - a take recorded OVER a level that exists, merged
 * into it (lane OVER, round 8). Pure: no three.js, no DOM, so node tests
 * import it bare and the kit's analyze/take/take-to-level.mjs runs it.
 *
 * The owner: "give me the option to actually record over them with the tool
 * we made earlier, so I can tell you where to put bubbles and images". With
 * record=1&over=1&level=track the page deals the catalogue level (each target
 * pops itself, nobody shoots) and records his presses as in any take; the
 * take says which level it was recorded over (take.over, `{ level: 'track',
 * catalogue }`). The level he then plays is the UNION of that level and his
 * presses:
 *   - his presses are made into targets exactly as a plain take's are
 *     (take/level.js takeToHand: the reaction offset taken out, the snap, the
 *     merge of his own bounces, the kinds in turn, the words);
 *   - a press within a sixteenth note (OVER.sameBeats of a beat) of a target
 *     of the level of the same kind (a bubble of any kind, a lone card, a
 *     word) is that target: it stays the level's own (its kind, its cards, its
 *     text), and when he aimed inside the seated window his aim moves it there;
 *     each of the level's targets answers one press at most;
 *   - every other press is a new target, and none of his is ever dropped (the
 *     per bar cap of a catalogue level is not run again);
 *   - everything else of the level is kept as it is: its other targets (the
 *     filled ones too), its words, sections, drops, duration and the author's
 *     line in handInfo, which also says it carries his take and its number.
 * A word press with no heard word near takes the next of the level's own words
 * (the author's, in order), then the trigger pool, so his words speak the
 * level's language. A new take over a level always starts from the catalogue
 * level, never from his last merge (the caller hands in the catalogue file).
 * ==========================================================================*/

import { takeToHand, HAND_FORMAT, TAKE } from './level.js';

export const OVER = Object.freeze({
  sameBeats: TAKE.mergeBeats,   // a press this near (in beats: a sixteenth) a target of its kind is that target
  levels: Object.freeze(['track']),
});

const isNum = (v) => typeof v === 'number' && Number.isFinite(v);

/** What a take says it was recorded over: { level: 'track', catalogue } or null. */
export function overOf(take) {
  const o = take && take.over;
  if (!o || typeof o !== 'object' || !OVER.levels.includes(o.level)) return null;
  return { level: o.level, catalogue: typeof o.catalogue === 'string' && /^[0-9a-zA-Z-]{1,48}$/.test(o.catalogue) ? o.catalogue : null };
}

/** Whether a fetched level can be recorded over: a `cut-hand/1` level made from a catalogue track. */
export function isBase(level) {
  return !!(level && level.format === HAND_FORMAT && Array.isArray(level.plan) && level.handInfo && level.handInfo.from === 'track');
}

const kindOfEntry = (e) => (e.type === 'card' ? 'card' : 'bubble');

/**
 * The union of a base level and the level made from his presses (both `cut-hand/1`). beatS: the length of a beat in
 * seconds (the sixteenth is beatS * OVER.sameBeats). Returns the merged plan and words and the counts { same, moved,
 * added, kept } (kept: the base's targets, all of them).
 */
export function unionTargets(base, mine, beatS) {
  const gap = beatS * OVER.sameBeats + 1e-6;
  const plan = (base.plan || []).map((e) => ({ ...e, cards: Array.isArray(e.cards) ? e.cards.map((c) => ({ ...c })) : [] }));
  const words = (Array.isArray(base.words) ? base.words : []).map((w) => ({ ...w }));
  const taken = new Set();
  const counts = { same: 0, moved: 0, added: 0, kept: plan.length + words.length };
  const nearest = (list, kind, popAt, kindOf) => {
    let best = -1, bd = Infinity;
    for (let i = 0; i < list.length; i++) {
      const x = list[i];
      if (taken.has(x) || kindOf(x) !== kind || !isNum(x.popAt)) continue;
      const d = Math.abs(x.popAt - popAt);
      if (d <= gap && d < bd) { bd = d; best = i; }
    }
    return best;
  };
  const added = [];
  for (const e of mine.plan || []) {
    const kind = kindOfEntry(e);
    const i = nearest(plan, kind, e.popAt, kindOfEntry);
    if (i < 0) { added.push({ ...e, from: 'take' }); counts.added++; continue; }
    const b = plan[i];
    taken.add(b);
    counts.same++;
    if (e.aim) {
      // his aim moves the level's own target there; a lone card's arrival at the edge follows (where his card would)
      b.az = e.az; b.el = e.el; b.aim = { az: e.aim.az, el: e.aim.el }; b.moved = true;
      if (kind === 'card' && b.cards[0] && e.cards && e.cards[0]) { b.cards[0].az = e.cards[0].az; b.cards[0].el = e.cards[0].el; }
      counts.moved++;
    }
  }
  const addedWords = [];
  for (const w of mine.words || []) {
    const i = nearest(words, 'word', w.popAt, () => 'word');
    if (i < 0) { addedWords.push({ ...w, from: 'take' }); counts.added++; continue; }
    const b = words[i];
    taken.add(b);
    counts.same++;
    if (w.aim) { b.aim = { az: w.aim.az, el: w.aim.el }; b.moved = true; counts.moved++; }
  }
  plan.push(...added);
  words.push(...addedWords);
  plan.sort((a, b) => a.at - b.at || a.popAt - b.popAt);
  words.sort((a, b) => a.popAt - b.popAt);
  return { plan, words, counts };
}

/**
 * The hand level of a take recorded over a level. take: `cut-take/1` (with or without over); base: the catalogue
 * level it was recorded over (`cut-hand/1`, isBase) or null; level, heard, pool, n: as takeToHand. With no base the
 * take is made as any take (counts.over 'none' when the take asked for one and it was missing). Returns `cut-hand/1`.
 */
export function overToHand({ take, base = null, level = null, heard = [], pool = [], n = null } = {}) {
  const over = overOf(take);
  if (!over || !isBase(base) || String(base.id) !== String(take.video)) {
    const plain = takeToHand({ take, level, heard, pool, n });
    if (over) plain.counts = { ...plain.counts, over: 'missing' };
    return plain;
  }
  // his words: the level's own (the author's) before the trigger pool
  const own = [];
  for (const w of base.words || []) if (w && typeof w.text === 'string' && !own.includes(w.text)) own.push(w.text);
  const mine = takeToHand({ take, level, heard, pool: [...own, ...(pool || [])], n });
  const bpm = base.grid && isNum(base.grid.bpm) && base.grid.bpm > 0 ? base.grid.bpm : mine.grid.bpm;
  const u = unionTargets(base, mine, 60 / bpm);
  const info = base.handInfo || {};
  return {
    ...base,
    format: HAND_FORMAT, id: String(base.id), take: n, offsetS: mine.offsetS,
    source: { ...(base.source || {}), take: true },
    plan: u.plan, words: u.words, taps: mine.taps,
    handInfo: { ...info, take: n, over: over.level, catalogue: info.catalogue || over.catalogue || null },
    counts: { ...mine.counts, over: over.level, base: { plan: (base.plan || []).length, words: (base.words || []).length },
      merge: u.counts, total: u.plan.length + u.words.length, track: base.counts && base.counts.track ? base.counts.track : undefined },
  };
}
